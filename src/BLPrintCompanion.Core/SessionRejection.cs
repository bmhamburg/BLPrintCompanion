using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Erkennt, dass der ERP-Server die Anmeldung der Druckanwendung abgelehnt hat - meist, weil die
    /// Sitzung in der BL-Datei (jnlp.token) abgelaufen ist. Die Druckanwendung (eDoc/SVMeDOC) oeffnet
    /// ihr Fenster trotzdem, laedt aber kein Dokument und sagt nichts dazu. Die Ablehnung steht nur in
    /// ihrer Ausgabe, z.B.:
    /// <c>Exception at the swingToSvlt java.io.IOException: Server returned HTTP response code: 403 for URL: https://…/Lrpprint/PrintSvlt?type=login</c>
    ///
    /// Vor dem Start laesst sich das nicht pruefen: Das Token ist ein zufaelliger Wert ohne Ablaufdatum,
    /// gueltig ist es nur, solange der Server es kennt. Ein Probe-Login wuerde die Sitzung selbst benutzen.
    /// </summary>
    public static class SessionRejection
    {
        // HTTP 401/403 auf die Anmeldung (…?type=login) - nicht auf beliebige andere Adressen
        private static readonly Regex LoginRejected = new(
            @"response code:\s*40[13]\b.*[?&]type=login\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsLoginRejected(string? line) => line != null && LoginRejected.IsMatch(line);

        /// <summary>
        /// Ordner des eDoc-Protokolls: <c>%USERPROFILE%\Downloads\&lt;jnlp.environment&gt;</c>, darunter
        /// je Monat ein Ordner und je Tag eine Datei. Sobald eDoc diese Datei anlegen kann, leitet es
        /// seine Ausgabe (System.out) dorthin um - dann steht die Ablehnung nur noch dort.
        /// Null, wenn der Umgebungsname fehlt oder kein einfacher Ordnername ist.
        /// </summary>
        public static string? ProtocolFolder(string userHome, string? environment)
        {
            var name = environment?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 100 || name is "." or "..") return null;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return null;
            return Path.Combine(userHome, "Downloads", name);
        }
    }

    /// <summary>
    /// Liest die Protokolldateien der Druckanwendung nur ab dem Stand beim Start mit: Die Tagesdatei
    /// wird fortgeschrieben, Ablehnungen frueherer Starts zaehlen nicht.
    /// </summary>
    public sealed class SessionProtocolWatcher
    {
        private const int MaxReadPerPoll = 1024 * 1024;
        private static readonly Encoding Latin1 = Encoding.Latin1;

        private readonly string _folder;
        private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);

        public SessionProtocolWatcher(string folder)
        {
            _folder = folder;
            foreach (var file in Files()) _offsets[file] = Length(file);
        }

        /// <summary>Prueft neue Zeilen; true, sobald eine abgelehnte Anmeldung darin steht.</summary>
        public bool Poll()
        {
            foreach (var file in Files())
            {
                _offsets.TryGetValue(file, out var offset);
                var length = Length(file);
                if (length < offset) offset = 0; // Datei neu angelegt
                if (length == offset) continue;
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    fs.Seek(offset, SeekOrigin.Begin);
                    var buffer = new byte[(int)Math.Min(length - offset, MaxReadPerPoll)];
                    var read = fs.Read(buffer, 0, buffer.Length);
                    // nur vollstaendige Zeilen auswerten; der Rest kommt beim naechsten Mal
                    var end = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
                    if (end < 0) { if (read == MaxReadPerPoll) _offsets[file] = offset + read; continue; }
                    _offsets[file] = offset + end + 1;
                    var text = Latin1.GetString(buffer, 0, end + 1);
                    if (text.Split('\n').Any(SessionRejection.IsLoginRejected)) return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return false;
        }

        private IEnumerable<string> Files()
        {
            if (!Directory.Exists(_folder)) return Array.Empty<string>();
            try
            {
                return Directory.EnumerateFiles(_folder, "*.txt", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 1,
                    IgnoreInaccessible = true,
                }).ToList();
            }
            catch (IOException) { return Array.Empty<string>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        private static long Length(string file)
        {
            try { return new FileInfo(file).Length; }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }
    }
}
