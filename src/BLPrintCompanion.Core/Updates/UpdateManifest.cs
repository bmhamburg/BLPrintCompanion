using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core.Updates
{
    /// <summary>Ein herunterladbares Paket eines Releases.</summary>
    /// <param name="AppOnly">true: nur Programmdateien, die Java-Laufzeit (engine_room\runtime) bleibt wie installiert.</param>
    public sealed record UpdatePackage(string Asset, string Sha256, bool AppOnly);

    /// <summary>
    /// Inhalt von <c>release.json</c>, das jedem GitHub-Release beiliegt (erzeugt von build.ps1).
    /// <see cref="AppAsset"/>/<see cref="AppSha256"/> sind optional: ein kleineres Paket ohne Java-Laufzeit
    /// fuer Installationen, deren Laufzeit bereits dem Release entspricht.
    /// </summary>
    public sealed record UpdateManifest(
        Version Version,
        string Tag,
        string Asset,
        string Sha256,
        string? Temurin,
        string? IcedTea,
        string? Commit,
        string? AppAsset = null,
        string? AppSha256 = null)
    {
        public const string FileName = "release.json";
        public const string SignatureFileName = "release.json.sig";
        public const int MaxSize = 64 * 1024;

        private static readonly Regex SafeName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant);
        private static readonly Regex Hex64 = new(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

        /// <exception cref="UpdateException">Ungueltiges oder unvollstaendiges Manifest.</exception>
        public static UpdateManifest Parse(byte[] json)
        {
            if (json.Length > MaxSize) throw new UpdateException("release.json is too large.");
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string Req(string name) =>
                    r.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
                        ? p.GetString()!.Trim()
                        : throw new UpdateException($"release.json: '{name}' missing.");
                string? Opt(string name) =>
                    r.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

                if (!Version.TryParse(Req("version"), out var version))
                    throw new UpdateException("release.json: 'version' is not a valid version.");

                var tag = Req("tag");
                var asset = Req("asset");
                var sha = Req("sha256");
                // Tag und Dateiname landen in einer URL bzw. einem Dateipfad -> streng pruefen
                if (!SafeName.IsMatch(tag) || !SafeName.IsMatch(asset) || asset.Contains(".."))
                    throw new UpdateException("release.json: 'tag' or 'asset' contains invalid characters.");
                if (!asset.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException("release.json: 'asset' must be a .zip file.");
                if (!Hex64.IsMatch(sha))
                    throw new UpdateException("release.json: 'sha256' is not a SHA-256 hash.");

                // Kleineres Paket ohne Java-Laufzeit: nur vollstaendig und gueltig, sonst ignorieren
                var appAsset = Opt("appAsset")?.Trim();
                var appSha = Opt("appSha256")?.Trim();
                if (appAsset != null || appSha != null)
                {
                    if (appAsset == null || appSha == null)
                        throw new UpdateException("release.json: 'appAsset' and 'appSha256' must be given together.");
                    if (!SafeName.IsMatch(appAsset) || appAsset.Contains("..") || !appAsset.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        throw new UpdateException("release.json: 'appAsset' must be a plain .zip file name.");
                    if (!Hex64.IsMatch(appSha))
                        throw new UpdateException("release.json: 'appSha256' is not a SHA-256 hash.");
                }

                return new UpdateManifest(version, tag, asset, sha.ToLowerInvariant(),
                    Opt("temurin"), Opt("icedtea"), Opt("commit"), appAsset, appSha?.ToLowerInvariant());
            }
            catch (JsonException ex)
            {
                throw new UpdateException("release.json is not valid JSON: " + ex.Message, ex);
            }
        }

        /// <summary>Das vollstaendige Paket (Programm und Java-Laufzeit).</summary>
        public UpdatePackage FullPackage => new(Asset, Sha256, AppOnly: false);

        /// <summary>
        /// Waehlt das Paket fuer eine Installation: das kleinere Programmpaket nur, wenn es angeboten wird und
        /// die installierte Laufzeit (Temurin und IcedTea-Web) genau der des Releases entspricht.
        /// Fehlt eine Angabe oder weicht sie ab (auch: veraltete oder unvollstaendige Laufzeit), das volle Paket.
        /// </summary>
        public UpdatePackage SelectPackage(string? installedTemurin, string? installedIcedTea)
        {
            static bool Same(string? a, string? b) =>
                !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
                && string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal);

            return AppAsset != null && AppSha256 != null && Same(Temurin, installedTemurin) && Same(IcedTea, installedIcedTea)
                ? new UpdatePackage(AppAsset, AppSha256, AppOnly: true)
                : FullPackage;
        }

        /// <summary>
        /// Prueft die RSA-SHA256-Signatur (PKCS#1 v1.5, Base64) ueber die exakten Bytes von release.json
        /// gegen den oeffentlichen Schluessel des Zertifikats, mit dem die laufende EXE signiert ist.
        /// </summary>
        public static bool VerifySignature(byte[] manifestBytes, string base64Signature, X509Certificate2 signer)
        {
            byte[] signature;
            try { signature = Convert.FromBase64String(base64Signature.Trim()); }
            catch (FormatException) { return false; }

            using var rsa = signer.GetRSAPublicKey();
            if (rsa == null) return false;
            try
            {
                return rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }

    public sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
    }
}
