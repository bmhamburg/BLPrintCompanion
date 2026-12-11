using System;
using System.IO;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Einfacher Tages-Logger. Faellt automatisch auf ein Benutzerverzeichnis zurueck,
    /// wenn der Ordner neben der EXE schreibgeschuetzt ist (z.B. Start direkt aus einer ISO).
    /// Alte Logdateien werden nach <see cref="RetentionDays"/> Tagen geloescht.
    /// </summary>
    public sealed class FileLogger
    {
        public const int RetentionDays = 30;
        private readonly object _lock = new();

        public string LogDir { get; }
        public string FilePath { get; }

        public FileLogger(params string[] candidateDirs)
        {
            foreach (var dir in candidateDirs)
            {
                if (IsWritable(dir))
                {
                    LogDir = dir;
                    FilePath = Path.Combine(dir, $"bl-print-{DateTime.Now:yyyy-MM-dd}.log");
                    CleanupOldLogs();
                    return;
                }
            }
            // Kein beschreibbares Verzeichnis: Logging deaktiviert, App laeuft trotzdem.
            LogDir = string.Empty;
            FilePath = string.Empty;
        }

        public void Info(string m) => Write("INFO ", m);
        public void Warn(string m) => Write("WARN ", m);
        public void Error(string m) => Write("ERROR", m);

        private void Write(string level, string message)
        {
            if (FilePath.Length == 0) return;
            // Zeilenumbrueche maskieren, damit Eintraege nicht gefaelscht werden koennen
            var safe = message.Replace("\r", "\\r").Replace("\n", "\\n");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {safe}{Environment.NewLine}";
            lock (_lock)
            {
                try { File.AppendAllText(FilePath, line); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private void CleanupOldLogs()
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(LogDir, "bl-print-*.log"))
                {
                    if (DateTime.Now - File.GetLastWriteTime(f) > TimeSpan.FromDays(RetentionDays))
                        File.Delete(f);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static bool IsWritable(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return false;
            }
        }
    }
}
