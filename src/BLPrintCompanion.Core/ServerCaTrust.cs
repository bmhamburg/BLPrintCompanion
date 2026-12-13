using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Sorgt dafuer, dass IcedTea-Web dem TLS-Zertifikat eines freigegebenen ERP-Servers vertraut.
    ///
    /// Hintergrund: IcedTea-Web 1.8 prueft Serverzertifikate fest mit dem alten Verfahren "SunX509"
    /// (SimpleValidator). Das bildet keine alternativen Zertifizierungspfade: Es akzeptiert eine Kette nur,
    /// wenn eines der vom Server geschickten Zertifikate oder der Aussteller des letzten im Speicher steht.
    /// Schickt der Server eine Kette mit Cross-Zertifikat, die bei einer Wurzel endet, die nicht (mehr)
    /// im cacerts des JDK steht (Beispiel: "SwissSign RSA TLS Root CA 2022 - 1", gegengezeichnet von
    /// "SwissSign Gold CA - G2"), scheitert JEDER Download mit "No trusted certificate found" - obwohl
    /// Windows und Java selbst (PKIX) der Verbindung vertrauen. Die Druckanwendung startet dann nicht
    /// ("Hauptklasse unbekannt", weil kein Jar geladen werden konnte).
    ///
    /// Abhilfe: Beim Laden des Haupt-Jars (nur von Servern der Freigabeliste, nur nach regulaerer
    /// TLS-Pruefung durch Windows) merkt sich <see cref="Validate"/> die Wurzel der von Windows
    /// gebildeten Kette. <see cref="Trust"/> hinterlegt sie im isolierten CA-Speicher von IcedTea-Web
    /// (trusted.cacerts). Die globale Java-Installation bleibt unberuehrt.
    /// </summary>
    public sealed class ServerCaTrust
    {
        private const string PinnedListFile = "blpc-trusted-cas.txt";
        private readonly ConcurrentDictionary<string, byte[]> _roots = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Fuer <see cref="HttpClientHandler.ServerCertificateCustomValidationCallback"/>: entscheidet wie die
        /// Standardpruefung (nur ohne Fehler gueltig) und merkt sich die Wurzel der Kette.
        /// </summary>
        public bool Validate(HttpRequestMessage request, X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            if (errors != SslPolicyErrors.None) return false;
            var host = request.RequestUri?.IdnHost;
            if (!string.IsNullOrEmpty(host) && chain != null && chain.ChainElements.Count > 0)
                Remember(host, chain.ChainElements[chain.ChainElements.Count - 1].Certificate);
            return true;
        }

        /// <summary>Merkt sich eine Wurzel fuer einen Server. Nur selbst ausgestellte Zertifikate (echte Wurzeln).</summary>
        public void Remember(string host, X509Certificate2 root)
        {
            if (IsSelfIssued(root)) _roots[host] = root.RawData;
        }

        /// <summary>Die zuletzt gesehene Wurzel fuer diesen Server, oder null.</summary>
        public byte[]? RootFor(string host) => _roots.TryGetValue(host, out var r) ? r : null;

        public static bool IsSelfIssued(X509Certificate2 cert)
            => cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData);

        public static string Fingerprint(byte[] certificate)
            => Convert.ToHexString(SHA256.HashData(certificate)).ToLowerInvariant();

        public static bool IsTrusted(IcedTeaRuntime runtime, byte[] root)
        {
            var list = Path.Combine(runtime.ItwConfigDir, PinnedListFile);
            var sha256 = Fingerprint(root);
            try
            {
                return File.Exists(runtime.CaTrustStoreFile) && File.Exists(list)
                    && File.ReadAllLines(list).Any(l => l.StartsWith(sha256 + " ", StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Hinterlegt die Wurzel im isolierten CA-Speicher von IcedTea-Web. Liefert false bei einem Fehler
        /// (wird nur protokolliert: der Start wird trotzdem versucht).
        /// </summary>
        public static bool Trust(IcedTeaRuntime runtime, byte[] root, IDictionary<string, string?> hostEnvironment,
            Action<string>? log = null)
        {
            if (IsTrusted(runtime, root)) return true;

            string name;
            try
            {
                using var cert = X509CertificateLoader.LoadCertificate(root);
                name = cert.Subject;
            }
            catch (CryptographicException) { name = "?"; }

            var sha256 = Fingerprint(root);
            var error = Keytool.ImportCert(runtime, root, "blpc-ca-" + sha256.Substring(0, 16), runtime.CaTrustStoreFile,
                hostEnvironment);
            if (error != null)
            {
                log?.Invoke($"Server CA could not be added ({name}): {error}");
                return false;
            }

            try
            {
                File.AppendAllText(Path.Combine(runtime.ItwConfigDir, PinnedListFile),
                    $"{sha256} {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ} {name.Replace('\n', ' ')}\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            log?.Invoke($"Server CA trusted for IcedTea-Web: {name} (SHA-256 {sha256})");
            return true;
        }
    }
}
