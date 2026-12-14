using System;
using System.IO;
using System.Text;
using BLPrintCompanion.Core.Updates;

namespace BLPrintCompanion.Tools.UpdateSigning
{
    /// <summary>
    /// Werkzeug fuer den Herausgeber (nicht Teil der App):
    ///   new-key  erzeugt ein Schluesselpaar und traegt den oeffentlichen Teil in update-signing-keys.pem ein
    ///   sign     signiert release.json -> release.json.keysig
    ///   verify   prueft release.json + release.json.keysig gegen die eingebetteten Schluessel
    /// Die Ausgaben sind Englisch (wie die Logs der Workflows).
    /// </summary>
    public static class Program
    {
        public const string KeyEnvVar = "UPDATE_SIGNING_KEY";
        public const string DefaultPrivateKeyFile = "update-signing.key";
        private const string KeysFileRelative = "src/BLPrintCompanion.Core/Updates/update-signing-keys.pem";

        public static int Main(string[] args)
        {
            try
            {
                var command = args.Length > 0 ? args[0] : "help";
                switch (command)
                {
                    case "new-key": return NewKey(args);
                    case "sign": return Sign(args);
                    case "verify": return Verify(args);
                    default:
                        Console.WriteLine(
                            "Usage:\n" +
                            "  new-key [--out <private key file>] [--keys-file <update-signing-keys.pem>]\n" +
                            "      Creates a key pair. The private key is written to the file (default: " + DefaultPrivateKeyFile + "),\n" +
                            "      the public key is appended to the keys file that gets embedded into the app.\n" +
                            "  sign <release.json> [--key <private key file>]\n" +
                            "      Writes <release.json>.keysig. Without --key the key is read from the environment\n" +
                            "      variable " + KeyEnvVar + ". Fails if the app expects signed releases and no key is given.\n" +
                            "  verify <release.json>\n" +
                            "      Checks <release.json>.keysig against the public keys embedded into the app.");
                        return command == "help" ? 0 : 2;
                }
            }
            catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                Console.Error.WriteLine("ERROR: " + ex.Message);
                return 1;
            }
        }

        private static string? Option(string[] args, string name)
        {
            var i = Array.IndexOf(args, name);
            if (i < 0) return null;
            return i + 1 < args.Length ? args[i + 1] : throw new ArgumentException(name + " needs a value.");
        }

        private static string Positional(string[] args) =>
            args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal)
                ? args[1]
                : throw new ArgumentException("Path to release.json is missing.");

        private static int NewKey(string[] args)
        {
            var privateFile = Option(args, "--out") ?? DefaultPrivateKeyFile;
            var keysFile = Option(args, "--keys-file") ?? KeysFileRelative;
            if (!File.Exists(keysFile))
                throw new ArgumentException($"{keysFile} not found. Run this from the repository root or pass --keys-file.");

            var (privatePem, publicPem) = Core.Updates.UpdateSigning.GenerateKeyPair();

            // CreateNew: einen vorhandenen privaten Schluessel nie ueberschreiben
            using (var fs = new FileStream(privateFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                w.Write(privatePem + "\n");

            var existing = File.ReadAllText(keysFile);
            var updated = existing.TrimEnd('\r', '\n') + "\n\n# Hinzugefuegt am " + DateTime.UtcNow.ToString("yyyy-MM-dd") + "\n" + publicPem + "\n";
            Core.Updates.UpdateSigning.ParsePublicKeys(updated); // muss lesbar bleiben
            File.WriteAllText(keysFile, updated, new UTF8Encoding(false));

            Console.WriteLine("Private key: " + Path.GetFullPath(privateFile));
            Console.WriteLine("             KEEP IT SECRET and keep a backup. Never commit it. Without it no update can be published");
            Console.WriteLine("             to installations that trust this key.");
            Console.WriteLine("Public key:  appended to " + keysFile + " - commit that file.");
            Console.WriteLine();
            Console.WriteLine("For automatic releases store the content of the private key file as the secret " + KeyEnvVar);
            Console.WriteLine("of the GitHub environment 'release'.");
            return 0;
        }

        private static int Sign(string[] args)
        {
            var manifestPath = Positional(args);
            var keyFile = Option(args, "--key");
            var key = keyFile != null ? File.ReadAllText(keyFile) : Environment.GetEnvironmentVariable(KeyEnvVar);
            var trusted = Core.Updates.UpdateSigning.EmbeddedKeys;
            var sigPath = SignaturePath(manifestPath);

            if (string.IsNullOrWhiteSpace(key))
            {
                if (trusted.Count > 0)
                    throw new UpdateException(
                        "The app contains an update signing key, but no private key was given (--key or " + KeyEnvVar + "). " +
                        "Installations would reject this release.");
                Console.WriteLine("WARNING: no update signing key configured - " + Path.GetFileName(manifestPath) + " stays unsigned.");
                return 0;
            }

            var bytes = File.ReadAllBytes(manifestPath);
            UpdateManifest.Parse(bytes); // nichts signieren, was die App nicht lesen wuerde
            var signature = Core.Updates.UpdateSigning.Sign(bytes, key);

            if (trusted.Count == 0)
            {
                Console.WriteLine("WARNING: the app does not contain a public key yet, so installations do not check this signature.");
            }
            else if (!Core.Updates.UpdateSigning.Verify(bytes, signature, trusted))
            {
                throw new UpdateException(
                    "The private key does not match any public key embedded into the app. Installations would reject this release.");
            }

            File.WriteAllText(sigPath, signature, Encoding.ASCII);
            Console.WriteLine("Signed: " + sigPath);
            return 0;
        }

        private static int Verify(string[] args)
        {
            var manifestPath = Positional(args);
            var trusted = Core.Updates.UpdateSigning.EmbeddedKeys;
            if (trusted.Count == 0) throw new UpdateException("The app does not contain a public key yet.");
            var signature = File.ReadAllText(SignaturePath(manifestPath), Encoding.ASCII);
            if (!Core.Updates.UpdateSigning.Verify(File.ReadAllBytes(manifestPath), signature, trusted))
                throw new UpdateException("Signature is NOT valid.");
            Console.WriteLine("Signature is valid.");
            return 0;
        }

        private static string SignaturePath(string manifestPath) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, Core.Updates.UpdateSigning.SignatureFileName);
    }
}
