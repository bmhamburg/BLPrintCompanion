using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace BLPrintCompanion.Core
{
    /// <summary>Herausgeber (Signaturzertifikat) einer Java-Anwendung.</summary>
    public sealed record Publisher(string Name, string Sha256, byte[] Certificate);

    public sealed class PublisherTrustException : Exception
    {
        public PublisherTrustException(string message, Exception? inner = null, string? blockedBy = null) : base(message, inner)
            => BlockedBy = blockedBy;

        /// <summary>Name eines Firmen-Sicherheitsproxys, der den Download mit einer Sperrseite beantwortet hat.</summary>
        public string? BlockedBy { get; }
    }

    /// <summary>Wandelt eine Pack200-Datei (.pack.gz) in ein Jar um, z.B. mit unpack200 der Java-Laufzeit.</summary>
    public delegate Task<byte[]> Pack200Unpacker(byte[] packGz, CancellationToken cancellationToken);

    /// <summary>
    /// Stellt Vertrauen in den Herausgeber der ERP-Anwendung her.
    ///
    /// Hintergrund: IcedTea-Web startet eine signierte Anwendung mit "all-permissions" nur dann mit
    /// vollen Rechten, wenn der Herausgeber im eigenen Zertifikatsspeicher steht. Sonst fragt es nach;
    /// da Abfragen abgeschaltet sind, laeuft die Anwendung dann in der Sandbox und scheitert.
    ///
    /// Die Sicherheitsentscheidung trifft die Freigabeliste: Das Haupt-Jar wird selbst geladen,
    /// nur per https (bzw. erlaubtem http), nur von einem freigegebenen Server, ohne Weiterleitungen
    /// und mit regulaerer TLS-Pruefung. Dessen Signaturzertifikat wird im isolierten Speicher
    /// hinterlegt. Ob die Jars wirklich korrekt signiert sind, prueft IcedTea-Web danach selbst.
    ///
    /// Pack200: Steht in der JNLP <c>jnlp.packEnabled=true</c>, laedt IcedTea-Web nie das Jar selbst, sondern
    /// <c>&lt;jar&gt;.pack.gz</c> (und nur ersatzweise das Jar). Die Pruefung laedt dann dieselbe Datei wie
    /// Java: Firmen-Web-Filter (z.B. Zscaler) sperren oft .jar-Downloads, lassen aber die gepackte Fassung
    /// durch - sonst scheiterte die Pruefung dort, wo der eigentliche Start funktionieren wuerde.
    /// </summary>
    public static class PublisherTrust
    {
        public const long MaxJarSize = 200L * 1024 * 1024;
        private const string PinnedListFile = "blpc-trusted-publishers.txt";

        /// <summary>
        /// HttpClient-Handler ohne automatische Weiterleitungen (IcedTea-Web folgt ihnen auch nicht).
        /// Mit <paramref name="serverCas"/> merkt er sich die Wurzelzertifikate der TLS-Verbindungen
        /// (die Pruefung selbst bleibt die von Windows).
        /// </summary>
        public static HttpMessageHandler CreateHandler(ServerCaTrust? serverCas = null)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                CheckCertificateRevocationList = false, // Sperrlisten sind in Firmennetzen oft nicht erreichbar
            };
            if (serverCas != null) handler.ServerCertificateCustomValidationCallback = serverCas.Validate;
            return handler;
        }

        /// <summary>Laedt das Haupt-Jar und liest dessen Signaturzertifikat. null = Jar ist nicht signiert.</summary>
        public static Task<Publisher?> FetchAsync(HttpClient http, Uri jarUrl, CompanionSettings settings,
            CancellationToken cancellationToken = default)
            => FetchAsync(http, jarUrl, settings, unpack: null, log: null, cancellationToken);

        /// <param name="unpack">
        /// Gesetzt, wenn die JNLP Pack200 erlaubt: dann zuerst <c>&lt;jar&gt;.pack.gz</c> laden (wie IcedTea-Web)
        /// und damit entpacken; das Jar selbst nur, wenn die gepackte Fassung fehlt oder abgelehnt wird.
        /// </param>
        public static async Task<Publisher?> FetchAsync(HttpClient http, Uri jarUrl, CompanionSettings settings,
            Pack200Unpacker? unpack, Action<string>? log = null, CancellationToken cancellationToken = default)
        {
            var schemeOk = jarUrl.Scheme == Uri.UriSchemeHttps || (settings.AllowHttp && jarUrl.Scheme == Uri.UriSchemeHttp);
            if (!schemeOk || !settings.IsTrustedHost(jarUrl.IdnHost) || !jarUrl.IsDefaultPort || !string.IsNullOrEmpty(jarUrl.UserInfo))
                throw new PublisherTrustException($"Refusing to download from {jarUrl.GetLeftPart(UriPartial.Authority)}.");

            PublisherTrustException? packError = null;
            if (unpack != null)
            {
                var packUrl = PackUrl(jarUrl);
                try
                {
                    var packed = await DownloadAsync(http, packUrl, cancellationToken).ConfigureAwait(false);
                    var jar = await unpack(packed, cancellationToken).ConfigureAwait(false);
                    log?.Invoke($"Main jar loaded as Pack200 like Java Web Start: {JnlpInspector.Redact(packUrl.AbsoluteUri)}");
                    return ReadSigner(new MemoryStream(jar, writable: false));
                }
                catch (PublisherTrustException ex)
                {
                    packError = ex;
                    log?.Invoke($"Pack200 variant not usable ({ex.Message}) - trying the jar");
                }
            }

            try
            {
                var bytes = await DownloadAsync(http, jarUrl, cancellationToken).ConfigureAwait(false);
                return ReadSigner(new MemoryStream(bytes, writable: false));
            }
            catch (PublisherTrustException ex) when (packError?.BlockedBy != null && ex.BlockedBy == null)
            {
                // Die aussagekraeftigere Meldung (Sperre durch den Firmen-Proxy) behalten
                throw packError;
            }
        }

        /// <summary>Adresse der Pack200-Fassung: "main.jar" -> "main.jar.pack.gz" (wie IcedTea-Web).</summary>
        public static Uri PackUrl(Uri jarUrl) => new UriBuilder(jarUrl) { Path = jarUrl.AbsolutePath + ".pack.gz" }.Uri;

        private static async Task<byte[]> DownloadAsync(HttpClient http, Uri url, CancellationToken cancellationToken)
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new PublisherTrustException($"The server redirected the download (HTTP {(int)response.StatusCode}).");
            if (response.StatusCode != HttpStatusCode.OK)
            {
                // Sperrseite eines Firmen-Web-Filters erkennen (Server-Header z.B. "Zscaler/6.2")
                var server = string.Join(" ", response.Headers.Server.Select(s => s.ToString()));
                var via = response.Headers.Via.Count > 0 ? string.Join(" ", response.Headers.Via) : null;
                var blockedBy = SecurityProxies.Identify(server) ?? SecurityProxies.Identify(via);
                var from = string.IsNullOrWhiteSpace(server) ? string.Empty : $" (server: {server})";
                throw new PublisherTrustException($"HTTP {(int)response.StatusCode}{from} for {JnlpInspector.Redact(url.AbsoluteUri)}.",
                    blockedBy: blockedBy);
            }
            if (response.Content.Headers.ContentLength > MaxJarSize)
                throw new PublisherTrustException("The application file is too large.");

            var buffer = new MemoryStream();
            using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxJarSize) throw new PublisherTrustException("The application file is too large.");
                    buffer.Write(chunk, 0, read);
                }
            }
            return buffer.ToArray();
        }

        /// <summary>
        /// Entpackt eine .pack.gz-Datei mit unpack200 der mitgelieferten Java-Laufzeit (ohne Konsole,
        /// mit Zeitlimit und Groessengrenze). Arbeitsdateien liegen im privaten Datenordner und werden geloescht.
        /// </summary>
        public static async Task<byte[]> Unpack200Async(string unpack200Exe, string workDir, byte[] packGz,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(workDir);
            var id = Guid.NewGuid().ToString("N");
            var input = Path.Combine(workDir, id + ".pack.gz");
            var output = Path.Combine(workDir, id + ".jar");
            try
            {
                await File.WriteAllBytesAsync(input, packGz, cancellationToken).ConfigureAwait(false);
                var psi = new System.Diagnostics.ProcessStartInfo(unpack200Exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add(input);
                psi.ArgumentList.Add(output);

                using var proc = System.Diagnostics.Process.Start(psi)
                    ?? throw new PublisherTrustException("unpack200 could not be started.");
                var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
                _ = proc.StandardOutput.ReadToEndAsync(cancellationToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                try
                {
                    await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new PublisherTrustException("unpack200 did not finish in time.");
                }
                if (proc.ExitCode != 0 || !File.Exists(output))
                    throw new PublisherTrustException($"unpack200 failed (exit code {proc.ExitCode}): {(await stderr.ConfigureAwait(false)).Trim()}");
                if (new FileInfo(output).Length > MaxJarSize)
                    throw new PublisherTrustException("The application file is too large.");
                return await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                throw new PublisherTrustException("The packed application file could not be unpacked: " + ex.Message, ex);
            }
            finally
            {
                foreach (var f in new[] { input, output })
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Liest das Signaturzertifikat aus einem Jar (META-INF/*.RSA, *.DSA, *.EC).</summary>
        public static Publisher? ReadSigner(Stream jar)
        {
            try
            {
                using var zip = new ZipArchive(jar, ZipArchiveMode.Read, leaveOpen: true);
                var block = zip.Entries.FirstOrDefault(e =>
                    e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)
                    && e.FullName.IndexOf('/', 9) < 0
                    && (e.Name.EndsWith(".RSA", StringComparison.OrdinalIgnoreCase)
                        || e.Name.EndsWith(".DSA", StringComparison.OrdinalIgnoreCase)
                        || e.Name.EndsWith(".EC", StringComparison.OrdinalIgnoreCase)));
                if (block == null) return null;
                if (block.Length > 1024 * 1024) throw new PublisherTrustException("Signature block is too large.");

                byte[] data;
                using (var s = block.Open())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    data = ms.ToArray();
                }

                var cms = new SignedCms();
                cms.Decode(data);
                var signer = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null;
                if (signer == null) throw new PublisherTrustException("The signature contains no signer certificate.");

                var sha256 = Convert.ToHexString(SHA256.HashData(signer.RawData)).ToLowerInvariant();
                var name = signer.GetNameInfo(X509NameType.SimpleName, false);
                return new Publisher(string.IsNullOrWhiteSpace(name) ? signer.Subject : name, sha256, signer.RawData);
            }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
            {
                throw new PublisherTrustException("The application file or its signature could not be read.", ex);
            }
        }

        public static bool IsTrusted(IcedTeaRuntime runtime, Publisher publisher)
        {
            var list = Path.Combine(runtime.ItwConfigDir, PinnedListFile);
            try
            {
                return File.Exists(runtime.TrustStoreFile) && File.Exists(list)
                    && File.ReadAllLines(list).Any(l => l.StartsWith(publisher.Sha256 + " ", StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>Hinterlegt den Herausgeber im isolierten IcedTea-Zertifikatsspeicher (per keytool).</summary>
        public static void Trust(IcedTeaRuntime runtime, Publisher publisher, IDictionary<string, string?> hostEnvironment,
            Action<string>? log = null)
        {
            if (IsTrusted(runtime, publisher)) return;

            var error = Keytool.ImportCert(runtime, publisher.Certificate, "blpc-" + publisher.Sha256.Substring(0, 16),
                runtime.TrustStoreFile, hostEnvironment);
            if (error != null) throw new PublisherTrustException(error);

            File.AppendAllText(Path.Combine(runtime.ItwConfigDir, PinnedListFile),
                $"{publisher.Sha256} {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ} {publisher.Name.Replace('\n', ' ')}\n");
            log?.Invoke($"Publisher trusted: {publisher.Name} (SHA-256 {publisher.Sha256})");
        }
    }
}
