using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core.Updates
{
    /// <summary>
    /// Inhalt von <c>release.json</c>, das jedem GitHub-Release beiliegt (erzeugt von build.ps1).
    /// </summary>
    public sealed record UpdateManifest(
        Version Version,
        string Tag,
        string Asset,
        string Sha256,
        string? Temurin,
        string? IcedTea,
        string? Commit)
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

                return new UpdateManifest(version, tag, asset, sha.ToLowerInvariant(),
                    Opt("temurin"), Opt("icedtea"), Opt("commit"));
            }
            catch (JsonException ex)
            {
                throw new UpdateException("release.json is not valid JSON: " + ex.Message, ex);
            }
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
