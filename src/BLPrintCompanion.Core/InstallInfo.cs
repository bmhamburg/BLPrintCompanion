using System;
using System.IO;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Verbindung zur Installation per Setup (installer/BLPrintCompanion.iss).
    /// Die App aktualisiert sich selbst; danach soll "Apps &amp; Features" die neue Version zeigen.
    /// </summary>
    public static class InstallInfo
    {
        /// <summary>AppId des Setups. Muss mit AppGuid in installer/BLPrintCompanion.iss uebereinstimmen.</summary>
        public const string AppGuid = "020B2817-732A-44EF-BED0-B78DA7873F7C";

        /// <summary>Deinstallations-Schluessel unter HKCU (Inno Setup haengt "_is1" an).</summary>
        public const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{" + AppGuid + "}_is1";

        /// <summary>
        /// Gehoert der Deinstallations-Eintrag zu genau diesem App-Ordner?
        /// (Eine portable Kopie an anderer Stelle darf die Installation nicht umschreiben.)
        /// </summary>
        public static bool IsSameInstallation(string? installLocation, string appDir)
        {
            if (string.IsNullOrWhiteSpace(installLocation) || string.IsNullOrWhiteSpace(appDir)) return false;
            try
            {
                static string Normalize(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(Normalize(installLocation), Normalize(appDir), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }
    }
}
