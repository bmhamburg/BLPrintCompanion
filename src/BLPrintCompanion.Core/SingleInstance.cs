using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BLPrintCompanion.Core
{
    public enum StartRole
    {
        /// <summary>Dieser Prozess ist die (einzige) laufende Instanz.</summary>
        Primary,
        /// <summary>Eine laufende Instanz hat den Aufruf uebernommen; dieser Prozess beendet sich.</summary>
        Forwarded,
        /// <summary>Eine andere Instanz laeuft, antwortet aber nicht und gibt die Sperre nicht frei.</summary>
        Unavailable,
    }

    /// <summary>
    /// Einzelinstanz-Sperre: pro Windows-Sitzung laeuft nur ein BL Print Companion.
    ///
    ///  - Ein benannter Mutex entscheidet, wer die laufende Instanz ist.
    ///  - Jeder weitere Start reicht seinen Aufruf (den Pfad der .jnlp-Datei, oder leer) ueber eine
    ///    Named Pipe an die laufende Instanz weiter und beendet sich, sobald diese bestaetigt hat.
    ///  - Nimmt die laufende Instanz nichts mehr an (sie wird gerade geschlossen oder installiert beim
    ///    Schliessen ein Update), wartet der neue Start auf die Freigabe der Sperre und uebernimmt dann selbst.
    ///
    /// Mutex und Pipe sind auf den angemeldeten Benutzer beschraenkt. Ein Mutex gehoert dem Thread, der
    /// ihn erworben hat; deshalb haelt ihn ein eigener Hintergrund-Thread, und <see cref="Start"/> und
    /// <see cref="Dispose"/> duerfen aus beliebigen Threads kommen (auch nach einem await).
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        /// <summary>Obergrenze fuer eine weitergereichte Nachricht (ein Dateipfad).</summary>
        public const int MaxMessageBytes = 64 * 1024;

        private const byte Accepted = 1;
        private const byte Declined = 0;
        private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

        private readonly MutexOwner _owner;
        private readonly string _name;
        private readonly CancellationTokenSource _stop = new();
        private bool _listening;
        private bool _disposed;

        /// <summary>
        /// Die Sperre war beim Start noch von einer anderen Instanz belegt, die sich gerade beendet hat
        /// (z.B. nach einem Update beim Schliessen).
        /// </summary>
        public bool WaitedForPrevious { get; }

        private SingleInstance(MutexOwner owner, string name, bool waited)
        {
            _owner = owner;
            _name = name;
            WaitedForPrevious = waited;
        }

        /// <summary>Name von Mutex und Pipe: je Windows-Sitzung eindeutig (Pipes gelten sonst rechnerweit).</summary>
        public static string DefaultName()
        {
            using var self = Process.GetCurrentProcess();
            return $"BLPrintCompanion-{InstallInfo.AppGuid}-s{self.SessionId}";
        }

        /// <summary>
        /// Wird dieser Prozess die laufende Instanz, oder uebernimmt eine andere den Aufruf?
        /// </summary>
        /// <param name="message">Was an eine laufende Instanz weitergereicht wird (Dateipfad oder leer).</param>
        /// <param name="patience">So lange wird auf eine Instanz gewartet, die nichts annimmt und die Sperre haelt.</param>
        /// <param name="beforeSend">Laeuft vor jedem Weiterreichen (z.B. der anderen Instanz den Vordergrund erlauben).</param>
        public static (StartRole Role, SingleInstance? Instance) Start(string name, string message, TimeSpan patience,
            Action? beforeSend = null)
        {
            var owner = new MutexOwner(name);
            try
            {
                var clock = Stopwatch.StartNew();
                var waited = false;
                while (true)
                {
                    if (owner.Acquire(waited ? RetryInterval : TimeSpan.Zero))
                        return (StartRole.Primary, new SingleInstance(owner, name, waited));
                    waited = true;

                    beforeSend?.Invoke();
                    if (TrySend(name, message, ConnectTimeout))
                    {
                        owner.Dispose();
                        return (StartRole.Forwarded, null);
                    }
                    if (clock.Elapsed >= patience)
                    {
                        owner.Dispose();
                        return (StartRole.Unavailable, null);
                    }
                }
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        /// <summary>Thread, der den Mutex erwirbt, haelt und wieder freigibt.</summary>
        private sealed class MutexOwner : IDisposable
        {
            private readonly BlockingCollection<Action> _work = new();
            private readonly string _name;
            private Mutex? _mutex;
            private bool _held;

            public MutexOwner(string name)
            {
                _name = name;
                // Hintergrund-Thread: endet der Prozess ohne Dispose, gilt der Mutex als verlassen und ist frei
                new Thread(() => { foreach (var action in _work.GetConsumingEnumerable()) action(); })
                {
                    IsBackground = true,
                    Name = "SingleInstance mutex",
                }.Start();
            }

            public bool Acquire(TimeSpan timeout) => Run(() =>
            {
                _mutex ??= new Mutex(false, _name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
                try { _held = _mutex.WaitOne(timeout); }
                // Die vorherige Instanz wurde hart beendet (Absturz, Task-Manager): Sperre gehoert jetzt uns
                catch (AbandonedMutexException) { _held = true; }
                return _held;
            });

            private T Run<T>(Func<T> action)
            {
                var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                _work.Add(() =>
                {
                    try { done.SetResult(action()); }
                    catch (Exception ex) { done.SetException(ex); }
                });
                return done.Task.GetAwaiter().GetResult();
            }

            public void Dispose()
            {
                if (_work.IsAddingCompleted) return;
                Run(() =>
                {
                    if (_held) _mutex!.ReleaseMutex();
                    _held = false;
                    _mutex?.Dispose();
                    return true;
                });
                _work.CompleteAdding();
            }
        }

        /// <summary>
        /// Nimmt ab jetzt weitergereichte Aufrufe an. <paramref name="handler"/> laeuft in einem
        /// Hintergrund-Thread und gibt zurueck, ob der Aufruf uebernommen wurde.
        /// </summary>
        public void Listen(Func<string, bool> handler)
        {
            if (_listening) throw new InvalidOperationException("Already listening.");
            _listening = true;
            _ = Task.Run(() => ServeAsync(handler, _stop.Token));
        }

        /// <summary>
        /// Nimmt keine Aufrufe mehr an, haelt die Sperre aber weiter (waehrend des Schliessens).
        /// Neue Starts warten dann, bis die Sperre frei ist.
        /// </summary>
        public void StopListening()
        {
            try { _stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private async Task ServeAsync(Func<string, bool> handler, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(IoTimeout);
                    var message = await ReadMessageAsync(pipe, timeout.Token).ConfigureAwait(false);
                    // Nach StopListening nichts mehr bestaetigen: der Absender uebernimmt dann selbst
                    var accepted = message != null && !stop.IsCancellationRequested && handler(message);
                    await pipe.WriteAsync(new[] { accepted && !stop.IsCancellationRequested ? Accepted : Declined }, timeout.Token)
                        .ConfigureAwait(false);
                    await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Beendet (stop) oder ein Absender hat nicht zu Ende gesendet (timeout): weiter bzw. Schluss
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    // Absender abgebrochen oder Pipe nicht anlegbar: kurz warten, dann erneut bereitstellen
                    try { await Task.Delay(RetryInterval, stop).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
            }
        }

        private static async Task<string?> ReadMessageAsync(Stream pipe, CancellationToken ct)
        {
            var header = new byte[4];
            if (!await ReadExactAsync(pipe, header, ct).ConfigureAwait(false)) return null;
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length < 0 || length > MaxMessageBytes) return null;
            var body = new byte[length];
            if (!await ReadExactAsync(pipe, body, ct).ConfigureAwait(false)) return null;
            return Encoding.UTF8.GetString(body);
        }

        private static async Task<bool> ReadExactAsync(Stream pipe, byte[] buffer, CancellationToken ct)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await pipe.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }

        /// <summary>Reicht eine Nachricht an die laufende Instanz weiter. true = sie hat uebernommen.</summary>
        public static bool TrySend(string name, string message, TimeSpan connectTimeout)
        {
            var body = Encoding.UTF8.GetBytes(message);
            if (body.Length > MaxMessageBytes) return false;
            // Eigener Thread-Pool-Task: darf nicht am Synchronisierungskontext der Oberflaeche haengen
            return Task.Run(async () =>
            {
                try
                {
                    await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    using var timeout = new CancellationTokenSource();
                    await pipe.ConnectAsync((int)connectTimeout.TotalMilliseconds, timeout.Token).ConfigureAwait(false);
                    timeout.CancelAfter(IoTimeout);

                    var header = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
                    await pipe.WriteAsync(header, timeout.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(body, timeout.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);

                    var answer = new byte[1];
                    return await ReadExactAsync(pipe, answer, timeout.Token).ConfigureAwait(false) && answer[0] == Accepted;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
                                               or OperationCanceledException or InvalidOperationException)
                {
                    return false;
                }
            }).GetAwaiter().GetResult();
        }

        /// <summary>Gibt die Sperre frei, z.B. unmittelbar bevor sich die App nach einem Update neu startet.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopListening();
            _owner.Dispose();
        }
    }
}
