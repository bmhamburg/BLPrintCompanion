using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core.Updates
{
    /// <summary>
    /// Signatur von <c>release.json</c> mit einem eigenen Schluesselpaar - unabhaengig von einem
    /// Code-Signing-Zertifikat.
    ///
    /// Der oeffentliche Schluessel ist in die App eingebettet (update-signing-keys.pem), der private
    /// liegt nur beim Herausgeber. Wer lediglich Release-Dateien austauschen kann, aber den privaten
    /// Schluessel nicht hat, kann damit kein Update mehr unterschieben.
    ///
    /// Verfahren: ECDSA P-256 mit SHA-256 ueber die exakten Bytes von release.json;
    /// Signatur im Format IEEE P1363 (r||s, 64 Bytes), Base64, in <c>release.json.keysig</c>.
    /// </summary>
    public static class UpdateSigning
    {
        public const string SignatureFileName = "release.json.keysig";
        public const string KeyResourceName = "BLPrintCompanion.Core.Updates.update-signing-keys.pem";

        private static readonly Regex PublicKeyBlock = new(
            @"-----BEGIN PUBLIC KEY-----(?<body>[A-Za-z0-9+/=\s]+?)-----END PUBLIC KEY-----",
            RegexOptions.CultureInvariant);

        private static readonly Lazy<IReadOnlyList<byte[]>> Embedded = new(LoadEmbeddedKeys);

        /// <summary>
        /// In die App eingebettete oeffentliche Schluessel (SubjectPublicKeyInfo).
        /// Leer = es wurde noch kein Schluessel hinterlegt, Updates werden wie bisher geprueft.
        /// </summary>
        public static IReadOnlyList<byte[]> EmbeddedKeys => Embedded.Value;

        private static IReadOnlyList<byte[]> LoadEmbeddedKeys()
        {
            using var stream = typeof(UpdateSigning).Assembly.GetManifestResourceStream(KeyResourceName)
                ?? throw new InvalidOperationException("Embedded resource " + KeyResourceName + " is missing.");
            using var reader = new StreamReader(stream);
            return ParsePublicKeys(reader.ReadToEnd());
        }

        /// <summary>
        /// Liest alle "PUBLIC KEY"-Bloecke einer PEM-Datei. Zeilen mit # sind Kommentare.
        /// </summary>
        /// <exception cref="FormatException">
        /// Ein Block ist kein ECDSA-P-256-Schluessel. Bewusst ein harter Fehler: Ein kaputter Eintrag soll
        /// im Build und in den Tests auffallen, statt die Pruefung stillschweigend abzuschalten.
        /// </exception>
        public static IReadOnlyList<byte[]> ParsePublicKeys(string pem)
        {
            var text = Regex.Replace(pem, @"(?m)^\s*#.*$", string.Empty);
            var keys = new List<byte[]>();
            foreach (Match m in PublicKeyBlock.Matches(text))
            {
                byte[] spki;
                try { spki = Convert.FromBase64String(Regex.Replace(m.Groups["body"].Value, @"\s+", string.Empty)); }
                catch (FormatException ex) { throw new FormatException("Update signing key is not valid Base64.", ex); }
                EnsureP256(spki);
                keys.Add(spki);
            }
            // Text, der nach einem Schluessel aussieht, aber nicht erkannt wurde, nicht stillschweigend uebergehen
            if (PublicKeyBlock.Replace(text, string.Empty).Contains("-----BEGIN", StringComparison.Ordinal))
                throw new FormatException("Update signing keys: only complete 'PUBLIC KEY' blocks are allowed.");
            return keys;
        }

        private static void EnsureP256(byte[] spki)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(spki, out var read);
                if (read != spki.Length || ecdsa.KeySize != 256)
                    throw new FormatException("Update signing key must be an ECDSA P-256 key.");
            }
            catch (CryptographicException ex)
            {
                throw new FormatException("Update signing key must be an ECDSA P-256 key.", ex);
            }
        }

        /// <summary>true, wenn die Signatur zu den Bytes und zu EINEM der vertrauten Schluessel passt.</summary>
        public static bool Verify(byte[] manifestBytes, string base64Signature, IEnumerable<byte[]> trustedKeys)
        {
            byte[] signature;
            try { signature = Convert.FromBase64String(base64Signature.Trim()); }
            catch (FormatException) { return false; }

            foreach (var spki in trustedKeys)
            {
                try
                {
                    using var ecdsa = ECDsa.Create();
                    ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
                    if (ecdsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256)) return true;
                }
                catch (CryptographicException) { }
            }
            return false;
        }

        /// <summary>Signiert die Bytes von release.json. Nur fuer das Release-Werkzeug und die Tests.</summary>
        /// <param name="privateKey">Privater Schluessel als PEM (PKCS#8 oder SEC1) oder als Base64 des PKCS#8-DER.</param>
        public static string Sign(byte[] manifestBytes, string privateKey)
        {
            using var ecdsa = ImportPrivateKey(privateKey);
            return Convert.ToBase64String(ecdsa.SignData(manifestBytes, HashAlgorithmName.SHA256));
        }

        /// <summary>Oeffentlicher Schluessel (PEM) zu einem privaten Schluessel.</summary>
        public static string PublicKeyPem(string privateKey)
        {
            using var ecdsa = ImportPrivateKey(privateKey);
            return ecdsa.ExportSubjectPublicKeyInfoPem();
        }

        /// <summary>Erzeugt ein neues Schluesselpaar (ECDSA P-256), beide Teile als PEM.</summary>
        public static (string PrivateKeyPem, string PublicKeyPem) GenerateKeyPair()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return (ecdsa.ExportPkcs8PrivateKeyPem(), ecdsa.ExportSubjectPublicKeyInfoPem());
        }

        private static ECDsa ImportPrivateKey(string privateKey)
        {
            var ecdsa = ECDsa.Create();
            try
            {
                var text = privateKey.Trim();
                if (text.Contains("-----BEGIN", StringComparison.Ordinal))
                {
                    // ImportFromPem nimmt auch einen oeffentlichen Schluessel an - damit kann man nicht signieren
                    if (!text.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
                        throw new CryptographicException("Not a private key.");
                    ecdsa.ImportFromPem(text);
                }
                else ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(Regex.Replace(text, @"\s+", string.Empty)), out _);
                if (ecdsa.KeySize != 256) throw new CryptographicException("Not a P-256 key.");
                return ecdsa;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                ecdsa.Dispose();
                throw new UpdateException("The update signing key is not a valid ECDSA P-256 private key.", ex);
            }
        }
    }
}
