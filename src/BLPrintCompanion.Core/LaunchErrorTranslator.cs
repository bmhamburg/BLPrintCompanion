using System;
using System.Linq;

namespace BLPrintCompanion.Core
{
    public enum LaunchErrorKind
    {
        None,
        Network,
        Certificate,
        /// <summary>Herausgeber nicht vertrauenswuerdig: IcedTea-Web hat die Anwendung in die Sandbox gesteckt.</summary>
        Sandboxed,
        /// <summary>Anwendung verlangt volle Rechte, ist aber nicht signiert.</summary>
        Unsigned,
        MissingClass,
        OutOfMemory,
        SecurityDenied,
        NotFound,
        /// <summary>Programmdateien (Jars) konnten nicht geladen werden, Ursache unbekannt (Netz oder Zertifikat).</summary>
        Download,
        Other,
    }

    /// <summary>
    /// Wertet die Ausgabe von IcedTea-Web aus. Wichtig: IcedTea-Web beendet sich auch bei einem
    /// gescheiterten Start oft mit Exit-Code 0. Ob der Start gescheitert ist, steht nur in der Ausgabe.
    /// </summary>
    public static class LaunchErrorTranslator
    {
        /// <summary>Ist der Start laut Ausgabe gescheitert (unabhaengig vom Exit-Code)?</summary>
        public static bool IndicatesFailure(string? output, int exitCode)
        {
            if (exitCode != 0) return true;
            if (string.IsNullOrEmpty(output)) return false;
            return Contains(output, "net.sourceforge.jnlp.LaunchException")
                || Contains(output, "netx: Launch Error")
                || Contains(output, "netx: Initialization Error")
                || Contains(output, "netx: External Launch Error")
                || Contains(output, "You have chosen the Sandbox run option");
        }

        public static (LaunchErrorKind Kind, string FirstLine) Translate(string? rawOutput)
        {
            if (string.IsNullOrWhiteSpace(rawOutput)) return (LaunchErrorKind.None, string.Empty);

            bool Has(params string[] needles) => needles.Any(n => Contains(rawOutput, n));

            var kind =
                Has("You have chosen the Sandbox run option", "automatically sandboxed")
                    ? LaunchErrorKind.Sandboxed
                : Has("Cannot grant permissions to unsigned jars")
                    ? LaunchErrorKind.Unsigned
                : Has("UnknownHostException", "Could not connect", "SocketException", "Connection refused", "ConnectException", "SocketTimeoutException")
                    ? LaunchErrorKind.Network
                : Has("CertificateException", "PKIX", "SSLHandshakeException", "SSLException", "signed by", "not signed", "certificate")
                    ? LaunchErrorKind.Certificate
                : Has("ClassNotFoundException", "NoClassDefFoundError")
                    ? LaunchErrorKind.MissingClass
                : Has("OutOfMemoryError", "Could not reserve enough space", "Invalid initial heap size", "Invalid maximum heap size")
                    ? LaunchErrorKind.OutOfMemory
                : Has("AccessControlException", "SecurityException", "denied")
                    ? LaunchErrorKind.SecurityDenied
                : Has("FileNotFoundException", " 404", "HTTP 404")
                    ? LaunchErrorKind.NotFound
                : Has("could not be downloaded")
                    ? LaunchErrorKind.Download
                : LaunchErrorKind.Other;

            // Aussagekraeftigste Zeile: die eigentliche Fehlermeldung von IcedTea-Web, sonst die erste
            // Zeile, die kein bekanntes Rauschen ist (Proxy-Hinweis, einzelne Jar-Meldungen, Stacktrace)
            var lines = rawOutput.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 10 && !IsNoise(l))
                .ToList();
            var firstLine = lines.FirstOrDefault(l => l.StartsWith("netx:", StringComparison.OrdinalIgnoreCase))
                ?? lines.FirstOrDefault(l => Contains(l, "LaunchException"))
                ?? lines.FirstOrDefault()
                ?? rawOutput.Trim();
            firstLine = RedactUrls(firstLine);
            if (firstLine.Length > 200) firstLine = firstLine.Substring(0, 200) + "...";

            return (kind, firstLine);
        }

        /// <summary>Zeilen, die nichts ueber die Ursache sagen (Texte von IcedTea-Web, teils uebersetzt).</summary>
        private static bool IsNoise(string line)
            => line.StartsWith("at ", StringComparison.Ordinal)
               || line.StartsWith("#", StringComparison.Ordinal)
               || line.StartsWith("...", StringComparison.Ordinal)
               || line.StartsWith("The 'Permissions' attribute", StringComparison.Ordinal)
               || Contains(line, "Firefox")                      // Proxy-Einstellungen nicht lesbar -> DIRECT
               || Contains(line, "could not be downloaded")      // pro Jar, Folgefehler
               || Contains(line, "serialization filter")         // Info: Deserialisierungsfilter aktiv
               || Contains(line, "ObjectInputFilter$Config")     // Kopfzeile dieser Info
               || Contains(line, "ObjectInputStream filterCheck") // Kopfzeile einer Filtermeldung
               || (line.StartsWith("JAR ", StringComparison.Ordinal) && Contains(line, "not found"));

        /// <summary>Entfernt Query-Strings aus Adressen (koennen Sitzungsdaten enthalten).</summary>
        public static string RedactUrls(string text)
            => System.Text.RegularExpressions.Regex.Replace(text, @"(https?://[^\s""'<>?#]*)[?#][^\s""'<>]*", "$1?…");

        private static bool Contains(string haystack, string needle)
            => haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
