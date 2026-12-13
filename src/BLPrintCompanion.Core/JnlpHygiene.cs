using System;
using System.IO;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Umgang mit der Original-JNLP-Datei nach dem Start.
    /// <para>
    /// Die Datei des ERP enthaelt die Sitzungsdaten (Benutzerkennung und Token) und wirkt damit wie ein
    /// kurzlebiges Anmeldeticket. Browser legen sie im Download-Ordner ab, wo sie sonst liegen bleibt.
    /// Nach einem erfolgreichen Start wird sie deshalb in den Papierkorb verschoben (wiederherstellbar).
    /// Dateien ausserhalb des Download-Ordners - etwa bewusst abgelegte - bleiben unangetastet.
    /// </para>
    /// </summary>
    public static class JnlpHygiene
    {
        /// <summary>True, wenn <paramref name="file"/> eine .jnlp-Datei im Download-Ordner (oder darunter) ist.</summary>
        public static bool ShouldRecycle(string? file, string? downloadsDir)
        {
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(downloadsDir)) return false;
            try
            {
                var full = Path.GetFullPath(file);
                if (!string.Equals(Path.GetExtension(full), ".jnlp", StringComparison.OrdinalIgnoreCase)) return false;
                var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(downloadsDir)) + Path.DirectorySeparatorChar;
                return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }
    }
}
