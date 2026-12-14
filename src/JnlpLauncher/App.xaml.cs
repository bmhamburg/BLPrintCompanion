using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using BLPrintCompanion.Core;
using BLPrintCompanion.Core.Updates;
using Microsoft.Win32;

namespace JnlpLauncher
{
    public partial class App : Application
    {
        /// <summary>Ordner der EXE (portabel, ggf. schreibgeschuetzt z.B. auf ISO).</summary>
        public static readonly string AppDir = AppContext.BaseDirectory;

        /// <summary>Beschreibbares, privates Benutzerverzeichnis fuer Konfiguration, Cache und Logs.</summary>
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BLPrintCompanion");

        public static FileLogger Log { get; private set; } = null!;

        /// <summary>Aktuelle Sprache der Oberflaeche (auch fuer Fehlermeldungen ausserhalb des Fensters).</summary>
        public static string Language { get; set; } = "en";

        /// <summary>So lange wartet ein weiterer Start auf eine Instanz, die sich gerade beendet oder aktualisiert.</summary>
        private static readonly TimeSpan StartPatience = TimeSpan.FromSeconds(45);
        /// <summary>So lange darf die Oberflaeche brauchen, um einen weitergereichten Aufruf anzunehmen.</summary>
        private static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(5);

        private static SingleInstance? _instance;
        private static InstallationLock? _presence;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Logs nur im privaten Benutzerverzeichnis: sie koennen Servernamen enthalten
            // und gehoeren nicht in einen evtl. gemeinsam genutzten Programmordner.
            Log = new FileLogger(Path.Combine(DataDir, "logs"));

            // Nur eine Instanz je Windows-Sitzung: weitere Starts (z.B. Doppelklick auf eine zweite
            // .jnlp) reichen ihre Datei an das laufende Fenster weiter und beenden sich.
            var initialFile = FullPathOrNull(e.Args.Length > 0 ? e.Args[0] : null);
            if (!BecomeTheOnlyInstance(initialFile))
            {
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error($"Unhandled UI exception: {args.Exception}");
                MessageBox.Show(UiText.Format(Language, "ErrorUnexpected", args.Exception.Message),
                    UiText.Get(Language, "ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Error($"Unhandled exception: {args.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error($"Unobserved task exception: {args.Exception}");
                args.SetObserved();
            };

            // Farbschema nach Windows-Einstellung, Wechsel wird live uebernommen
            Theme.Apply(Resources);
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            base.OnStartup(e);

            // Reste eines vorherigen Updates entfernen bzw. nach Abbruch wiederherstellen
            // (nicht, waehrend eine Instanz aus einer anderen Sitzung gerade in diesem Ordner installiert)
            try
            {
                if (!UpdateInstaller.CleanupLeftovers(AppDir))
                    Log.Info("Update cleanup skipped: another instance is installing an update in this folder");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Update cleanup: {ex.Message}"); }
            _presence = InstallationLock.TryRegisterInstance(AppDir);
            SyncInstalledVersion();

            // Eine Datei, die auf die EXE (oder deren Verknuepfung) gezogen wurde, kommt als Argument an
            var window = new MainWindow(initialFile);
            MainWindow = window;
            window.Show();
            _instance?.Listen(HandOver);
        }

        // ==================================================================
        // Einzelinstanz
        // ==================================================================

        /// <summary>false = eine andere Instanz hat uebernommen (oder blockiert): dieser Prozess beendet sich.</summary>
        private bool BecomeTheOnlyInstance(string? initialFile)
        {
            SingleInstance? instance;
            StartRole role;
            try
            {
                (role, instance) = SingleInstance.Start(SingleInstance.DefaultName(), initialFile ?? string.Empty, StartPatience,
                    // Der laufenden Instanz erlauben, ihr Fenster nach vorn zu holen (dieser Prozess hat den Vordergrund)
                    beforeSend: () => AllowSetForegroundWindow(AsfwAny));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException
                                           or PlatformNotSupportedException)
            {
                // Sperre nicht nutzbar: lieber ungeschuetzt starten als gar nicht (Updates sichert die Sperrdatei)
                Log.Warn($"Single-instance lock not available, starting without it: {ex.Message}");
                return true;
            }

            switch (role)
            {
                case StartRole.Forwarded:
                    Log.Info(initialFile == null
                        ? "Already running: brought the open window to the front"
                        : $"Already running: handed {Path.GetFileName(initialFile)} over to the open window");
                    return false;

                case StartRole.Unavailable:
                    Log.Warn("Already running, but the other instance does not respond - not starting a second one");
                    var lang = UserPreferences.Load(Path.Combine(DataDir, UserPreferences.FileName)).Language
                               ?? UiText.DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture);
                    MessageBox.Show(UiText.Get(lang, "AlreadyRunningBusy"), UiText.Get(lang, "ErrorTitle"),
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
            }

            // Die vorherige Instanz hat sich eben erst beendet - womoeglich nach einem Update beim Schliessen.
            // Dann laeuft in diesem Prozess noch die alte EXE: frisch von der Platte starten.
            if (instance!.WaitedForPrevious && Environment.ProcessPath is { } exe && File.Exists(exe))
            {
                instance.Dispose();
                try
                {
                    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppDir };
                    if (initialFile != null) psi.ArgumentList.Add(initialFile);
                    using var restarted = Process.Start(psi);
                    Log.Info("Previous instance has just closed: starting again from disk");
                    return false;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
                {
                    Log.Warn($"Restart after the previous instance closed failed: {ex.Message}");
                    return BecomeTheOnlyInstance(initialFile);
                }
            }

            _instance = instance;
            return true;
        }

        private static string? FullPathOrNull(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            // Die laufende Instanz hat ein anderes Arbeitsverzeichnis: relative Pfade hier aufloesen
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                           or System.Security.SecurityException) { return path; }
        }

        /// <summary>Aufruf eines weiteren Starts (Hintergrund-Thread): an das Fenster uebergeben.</summary>
        private bool HandOver(string file)
        {
            try
            {
                return Dispatcher.Invoke(() => (MainWindow as MainWindow)?.AcceptHandOver(file.Length == 0 ? null : file) == true,
                    DispatcherPriority.Normal, CancellationToken.None, HandOverTimeout);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or InvalidOperationException)
            {
                // Oberflaeche antwortet nicht oder wird beendet: der andere Start wartet und uebernimmt selbst
                Log.Warn($"Hand-over from a second start not accepted: {ex.Message}");
                return false;
            }
        }

        /// <summary>Nimmt keine weitergereichten Aufrufe mehr an (das Fenster wird geschlossen).</summary>
        public static void StopAcceptingHandOvers() => _instance?.StopListening();

        /// <summary>
        /// Gibt die Einzelinstanz-Sperre frei - unmittelbar bevor sich die App nach einem Update selbst
        /// neu startet, damit der neue Prozess nicht an die sich beendende Instanz weiterreicht.
        /// </summary>
        public static void ReleaseInstanceLock()
        {
            _instance?.Dispose();
            _instance = null;
        }

        /// <summary>
        /// Fuer die Installation eines Updates: gelingt nur, wenn keine weitere Instanz (aus einer anderen
        /// Sitzung oder von einem anderen Rechner) diesen Ordner benutzt. Mit <see cref="EndSoleUse"/> zurueckgeben.
        /// </summary>
        public static InstallationLock? TryClaimSoleUse()
        {
            _presence?.Dispose();
            _presence = null;
            var sole = InstallationLock.TryClaimSoleUse(AppDir);
            if (sole == null) _presence = InstallationLock.TryRegisterInstance(AppDir);
            return sole;
        }

        public static void EndSoleUse(InstallationLock sole)
        {
            sole.Dispose();
            _presence ??= InstallationLock.TryRegisterInstance(AppDir);
        }

        private const int AsfwAny = -1;

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>
        /// Nach einem In-App-Update die Versionsnummer in "Apps &amp; Features" nachziehen
        /// (nur wenn die App per Setup installiert wurde und genau aus diesem Ordner laeuft).
        /// </summary>
        private static void SyncInstalledVersion()
        {
            var version = typeof(App).Assembly.GetName().Version;
            if (version == null || version.Major == 0) return; // Entwickler-Build
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InstallInfo.UninstallSubKey, writable: true);
                if (key == null || !InstallInfo.IsSameInstallation(key.GetValue("InstallLocation") as string, AppDir)) return;
                var current = version.ToString();
                if (key.GetValue("DisplayVersion") as string == current) return;
                key.SetValue("DisplayVersion", current);
                Log.Info($"Installed version updated to {current}");
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Log.Warn($"Could not update installed version: {ex.Message}");
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _presence?.Dispose();
            _presence = null;
            ReleaseInstanceLock();
            base.OnExit(e);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility))
                return;
            Dispatcher.BeginInvoke(() =>
            {
                Theme.Apply(Resources);
                if (MainWindow != null) Theme.ApplyTitleBar(MainWindow);
            });
        }
    }
}
