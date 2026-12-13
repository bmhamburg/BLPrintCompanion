using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Persoenliche Einstellungen der Oberflaeche (z.B. Sprache), gespeichert in
    /// %LOCALAPPDATA%\BLPrintCompanion\preferences.json. Eine kaputte Datei wird ignoriert.
    /// </summary>
    public sealed class UserPreferences
    {
        public const string FileName = "preferences.json";

        [JsonPropertyName("language")]
        public string? Language { get; set; }

        /// <summary>
        /// JNLP-Dateien aus dem Download-Ordner nach erfolgreichem Start in den Papierkorb verschieben
        /// (sie enthalten Sitzungsdaten). Standard: nein. Einschalten in den Einstellungen
        /// (<c>"recycleJnlpAfterLaunch": true</c>).
        /// </summary>
        [JsonPropertyName("recycleJnlpAfterLaunch")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? RecycleJnlpAfterLaunch { get; set; }

        /// <summary>Wirksamer Wert: nur an, wenn ausdruecklich eingeschaltet.</summary>
        [JsonIgnore]
        public bool RecycleJnlp => RecycleJnlpAfterLaunch == true;

        /// <summary>
        /// Updates still im Hintergrund laden und beim Schliessen installieren. Standard: ja.
        /// Abschalten in den Einstellungen (<c>"autoUpdate": false</c>).
        /// </summary>
        [JsonPropertyName("autoUpdate")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AutoUpdate { get; set; }

        /// <summary>Wirksamer Wert: an, solange nicht ausdruecklich abgeschaltet.</summary>
        [JsonIgnore]
        public bool AutoUpdateEnabled => AutoUpdate != false;

        /// <summary>
        /// Eine per Doppelklick (Programmargument) geoeffnete, gepruefte BL-Datei sofort drucken.
        /// Standard: ja. Abschalten in den Einstellungen (<c>"launchOnOpen": false</c>).
        /// </summary>
        [JsonPropertyName("launchOnOpen")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LaunchOnOpen { get; set; }

        public static UserPreferences Load(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024) return new UserPreferences();
                var p = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path)) ?? new UserPreferences();
                if (p.Language != null && !UiText.Languages.Contains(p.Language)) p.Language = null;
                return p;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new UserPreferences();
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            try { File.Move(tmp, path, overwrite: true); }
            catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
        }
    }
}
