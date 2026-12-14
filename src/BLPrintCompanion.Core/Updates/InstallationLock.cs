using System;
using System.IO;

namespace BLPrintCompanion.Core.Updates
{
    /// <summary>
    /// Sperrdateien im App-Ordner. Anders als die Einzelinstanz-Sperre (je Windows-Sitzung) wirken sie
    /// auch zwischen Sitzungen und Rechnern, die denselben Ordner benutzen (Terminalserver, Netzlaufwerk):
    ///
    ///  - ".update-lock" (exklusiv): nur ein Prozess entpackt, installiert oder raeumt Update-Reste auf.
    ///  - ".in-use" (geteilt): jede laufende Instanz haelt die Datei offen. Ein Update wird nur installiert,
    ///    wenn die installierende Instanz sie exklusiv oeffnen kann, also keine weitere Instanz laeuft.
    ///
    /// Die Sperre haengt am offenen Dateihandle: endet ein Prozess (auch durch Absturz), ist sie frei.
    /// </summary>
    public sealed class InstallationLock : IDisposable
    {
        public const string UpdateLockName = ".update-lock";
        public const string InUseName = ".in-use";

        private readonly FileStream _stream;
        private readonly string _path;

        private InstallationLock(FileStream stream, string path)
        {
            _stream = stream;
            _path = path;
        }

        /// <summary>Exklusiv fuer Entpacken, Installieren und Aufraeumen. null = ein anderer Prozess ist gerade dabei.</summary>
        public static InstallationLock? TryEnterUpdate(string appDir) => TryOpen(Path.Combine(appDir, UpdateLockName), FileShare.None);

        /// <summary>Meldet diese Instanz als laufend an. null = Ordner schreibgeschuetzt oder gerade exklusiv belegt.</summary>
        public static InstallationLock? TryRegisterInstance(string appDir) => TryOpen(Path.Combine(appDir, InUseName), FileShare.ReadWrite);

        /// <summary>
        /// Gelingt nur, wenn keine Instanz (mehr) angemeldet ist - die eigene Anmeldung vorher freigeben.
        /// Solange die Sperre gehalten wird, kann sich keine weitere Instanz anmelden.
        /// </summary>
        public static InstallationLock? TryClaimSoleUse(string appDir) => TryOpen(Path.Combine(appDir, InUseName), FileShare.None);

        private static InstallationLock? TryOpen(string path, FileShare share)
        {
            try
            {
                return new InstallationLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, share, 1), path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            _stream.Dispose();
            // Datei entfernen, sofern niemand sonst sie offen haelt (gelingt nur dann exklusiv)
            try { new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose).Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
