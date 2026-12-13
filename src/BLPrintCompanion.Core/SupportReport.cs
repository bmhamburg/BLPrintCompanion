using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core
{
    /// <summary>Angaben zur Installation fuer den Support-Bericht.</summary>
    public sealed record SupportInfo(
        string AppVersion,
        string Language,
        string Windows,
        string AppDir,
        string? Temurin,
        string? IcedTea,
        string UpdateStatus,
        IReadOnlyList<string> TrustedHosts,
        bool ManagedServers);

    /// <summary>
    /// "Support-Bericht kopieren": Versionen, Ergebnis des Verbindungstests und die letzten Logzeilen
    /// als Text fuer die IT. Immer auf Englisch, damit ihn auch der Hersteller lesen kann.
    /// Sitzungsdaten werden entfernt: Adressparameter, lange Zeichenfolgen (Tokens, Kennungen) und
    /// Werte hinter token=/userid=/password=; der Benutzerordner wird zu %USERPROFILE%.
    /// </summary>
    public static class SupportReport
    {
        public const int MaxLogLines = 80;
        private const string ReportLanguage = "en";

        private static readonly Regex SecretValue = new(
            @"(?i)\b(token|userid|user_id|password|passwd|pwd|secret|session(?:id)?|jsessionid|auth(?:orization)?)(\s*[=:]\s*|\s*>+\s*)[^\s&;,""']+",
            RegexOptions.CultureInvariant);
        private static readonly Regex LongToken = new(@"[A-Za-z0-9+/_=-]{32,}", RegexOptions.CultureInvariant);

        /// <summary>Entfernt Sitzungsdaten und den Benutzerordner aus einer Zeile.</summary>
        public static string Redact(string line, string? userProfile)
        {
            var s = LaunchErrorTranslator.RedactUrls(line);
            s = SecretValue.Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + "[redacted]");
            s = LongToken.Replace(s, "[redacted]");
            if (!string.IsNullOrEmpty(userProfile))
                s = s.Replace(userProfile.TrimEnd('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            return s;
        }

        /// <summary>Die letzten Zeilen einer Logdatei (auch wenn sie gerade beschrieben wird).</summary>
        public static IReadOnlyList<string> ReadLogTail(string path, int maxLines = MaxLogLines)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return Array.Empty<string>();
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Nur das Ende lesen: Logs koennen gross werden
                const long maxBytes = 256 * 1024;
                if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
                if (fs.Length > maxBytes && lines.Count > 0) lines.RemoveAt(0); // angeschnittene erste Zeile
                return lines.Skip(Math.Max(0, lines.Count - maxLines)).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new[] { "(log not readable: " + ex.Message + ")" };
            }
        }

        public static string StateTag(CheckState state) => state switch
        {
            CheckState.Ok => "[OK]  ",
            CheckState.Warning => "[WARN]",
            CheckState.Failed => "[FAIL]",
            _ => "[SKIP]",
        };

        public static string Build(SupportInfo info, IEnumerable<DiagnosticResult> results, IEnumerable<string> logLines,
            string? userProfile, DateTimeOffset now)
        {
            string R(string s) => Redact(s, userProfile);
            var sb = new StringBuilder();
            sb.AppendLine("BL Print Companion - support report");
            sb.AppendLine("Created:  " + now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
            sb.AppendLine("Version:  " + info.AppVersion);
            sb.AppendLine("Windows:  " + info.Windows);
            sb.AppendLine("Language: " + info.Language);
            sb.AppendLine("Folder:   " + R(info.AppDir));
            sb.AppendLine("Java:     " + (info.Temurin ?? "missing") + " | IcedTea-Web: " + (info.IcedTea ?? "missing"));
            sb.AppendLine("Update:   " + R(info.UpdateStatus));
            sb.AppendLine("Servers:  " + (info.TrustedHosts.Count == 0 ? "(none)" : string.Join(", ", info.TrustedHosts))
                          + (info.ManagedServers ? " (set by IT)" : string.Empty));
            sb.AppendLine();

            sb.AppendLine("Checks");
            var any = false;
            foreach (var r in results)
            {
                any = true;
                var kind = UiText.Get(ReportLanguage, "DiagKind" + r.Kind);
                sb.AppendLine($"{StateTag(r.State)} {kind} - {r.Subject}: {R(r.Format(ReportLanguage))}");
            }
            if (!any) sb.AppendLine("(not run)");
            sb.AppendLine();

            var lines = logLines.ToList();
            sb.AppendLine($"Log (last {lines.Count} lines, session data removed)");
            foreach (var line in lines) sb.AppendLine(R(line));
            return sb.ToString();
        }
    }
}
