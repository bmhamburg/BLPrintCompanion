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
        public PublisherTrustException(string message, Exception? inner = null) : base(message, inner) { }
    }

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
        public static async Task<Publisher?> FetchAsync(HttpClient http, Uri jarUrl, CompanionSettings settings,
            CancellationToken cancellationToken = default)
        {
            var schemeOk = jarUrl.Scheme == Uri.UriSchemeHttps || (settings.AllowHttp && jarUrl.Scheme == Uri.UriSchemeHttp);
            if (!schemeOk || !settings.IsTrustedHost(jarUrl.IdnHost) || !jarUrl.IsDefaultPort || !string.IsNullOrEmpty(jarUrl.UserInfo))
                throw new PublisherTrustException($"Refusing to download from {jarUrl.GetLeftPart(UriPartial.Authority)}.");

            using var response = await http.GetAsync(jarUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new PublisherTrustException($"The server redirected the download (HTTP {(int)response.StatusCode}).");
            if (response.StatusCode != HttpStatusCode.OK)
                throw new PublisherTrustException($"HTTP {(int)response.StatusCode} for {JnlpInspector.Redact(jarUrl.AbsoluteUri)}.");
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
            buffer.Position = 0;
            return ReadSigner(buffer);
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
