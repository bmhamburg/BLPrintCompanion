using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Einstellungen. Drei Quellen, in dieser Reihenfolge:
    /// <list type="number">
    /// <item><c>engine_room\settings.json</c>: Teil jedes Releases, oeffentlich, ohne Firmendaten.</item>
    /// <item><c>engine_room\settings.local.json</c>: von der IT beigelegte Firmenliste ("verwaltet").
    ///   Enthaelt sie Server, gelten NUR diese; Benutzer koennen dann keine Server hinzufuegen.</item>
    /// <item><c>%LOCALAPPDATA%\BLPrintCompanion\settings.local.json</c>: Ersteinrichtung durch den
    ///   Benutzer. Daraus werden ausschliesslich Server uebernommen, nie allowHttp oder die Update-Quelle.</item>
    /// </list>
    /// </summary>
    public sealed class CompanionSettings
    {
        public const string FileName = "settings.json";
        public const string LocalFileName = "settings.local.json";

        /// <summary>
        /// Freigegebene Server. "erp.example.com" erlaubt genau diesen Server,
        /// "*.example.com" alle Subdomains von example.com (nicht example.com selbst).
        /// </summary>
        public IReadOnlyList<string> TrustedHosts { get; }

        /// <summary>Unverschluesseltes http:// erlauben. Standard: false (nur https://).</summary>
        public bool AllowHttp { get; }

        /// <summary>GitHub-Repository ("owner/name") fuer Updates. Leer = keine Update-Pruefung.</summary>
        public string? UpdateRepository { get; }

        /// <summary>Die Server kommen aus einer Firmenliste; die Ersteinrichtung ist gesperrt.</summary>
        public bool IsManaged { get; }

        /// <summary>Die Benutzerdatei war fehlerhaft und wurde ignoriert (Fehlertext), sonst null.</summary>
        public string? UserFileError { get; }

        public bool HasTrustedHosts => TrustedHosts.Count > 0;

        public CompanionSettings(IEnumerable<string> trustedHosts, bool allowHttp = false, string? updateRepository = null,
            bool isManaged = false, string? userFileError = null)
        {
            TrustedHosts = trustedHosts.Select(NormalizeHost).Distinct(StringComparer.Ordinal).ToArray();
            AllowHttp = allowHttp;
            IsManaged = isManaged;
            UserFileError = userFileError;

            updateRepository = updateRepository?.Trim();
            if (string.IsNullOrEmpty(updateRepository))
                UpdateRepository = null;
            else if (RepositoryRegex.IsMatch(updateRepository))
                UpdateRepository = updateRepository;
            else
                throw new ArgumentException($"'updateRepository' must look like 'owner/name', got '{updateRepository}'.");
        }

        private static readonly Regex RepositoryRegex =
            new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>Laedt eine einzelne Datei.</summary>
        /// <exception cref="SettingsException">Datei fehlt, ist kein gueltiges JSON oder enthaelt ungueltige Werte.</exception>
        public static CompanionSettings Load(string path) => Create(ReadDto(path, required: true)!);

        /// <summary>
        /// Laedt Grundeinstellungen, Firmenliste und Benutzerliste nach den Regeln oben.
        /// Fehler in Grund- oder Firmendatei werfen <see cref="SettingsException"/>.
        /// Eine fehlerhafte Benutzerdatei wird ignoriert und in <see cref="UserFileError"/> gemeldet,
        /// damit der Benutzer sie ueber die Einrichtung korrigieren kann.
        /// </summary>
        public static CompanionSettings Load(string basePath, string companyPath, string userPath)
        {
            var dto = ReadDto(basePath, required: true)!;
            var hosts = new List<string>(dto.TrustedHosts ?? new List<string>());
            var allowHttp = dto.AllowHttp ?? false;
            var repo = dto.UpdateRepository;

            var company = ReadDto(companyPath, required: false);
            if (company != null)
            {
                hosts.AddRange(company.TrustedHosts ?? new List<string>());
                allowHttp = company.AllowHttp ?? allowHttp;
                repo = company.UpdateRepository ?? repo;
            }
            var managed = company?.TrustedHosts is { Count: > 0 };

            string? userError = null;
            if (!managed)
            {
                try
                {
                    var user = ReadDto(userPath, required: false);
                    var userHosts = user?.TrustedHosts ?? new List<string>();
                    foreach (var h in userHosts) NormalizeHost(h); // vorab pruefen: ein Fehler verwirft die ganze Datei
                    hosts.AddRange(userHosts);
                }
                catch (Exception ex) when (ex is SettingsException or ArgumentException)
                {
                    userError = ex.Message;
                }
            }

            try { return new CompanionSettings(hosts, allowHttp, repo, managed, userError); }
            catch (ArgumentException ex) { throw new SettingsException(ex.Message, ex); }
        }

        private static SettingsDto? ReadDto(string path, bool required)
        {
            if (!File.Exists(path))
            {
                if (required) throw new SettingsException($"Settings file not found: {path}");
                return null;
            }
            try { return Deserialize(File.ReadAllText(path), Path.GetFileName(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new SettingsException($"Settings file could not be read: {ex.Message}", ex); }
        }

        public static CompanionSettings Parse(string json) => Create(Deserialize(json, FileName));

        private static CompanionSettings Create(SettingsDto dto)
        {
            // Eine leere Freigabeliste ist gueltig: Dann wird jede Datei blockiert, bis Server eingerichtet sind.
            try { return new CompanionSettings(dto.TrustedHosts ?? new List<string>(), dto.AllowHttp ?? false, dto.UpdateRepository); }
            catch (ArgumentException ex) { throw new SettingsException(ex.Message, ex); }
        }

        private static SettingsDto Deserialize(string json, string fileName)
        {
            SettingsDto? dto;
            try { dto = JsonSerializer.Deserialize<SettingsDto>(json, JsonOptions); }
            catch (JsonException ex) { throw new SettingsException($"{fileName} is not valid JSON: {ex.Message}", ex); }
            return dto ?? throw new SettingsException($"{fileName} is empty.");
        }

        /// <summary>
        /// Prueft, ob ein Host freigegeben ist. Exakte Eintraege passen nur auf genau diesen Host,
        /// "*.example.com" auf jede Subdomain. "evil-example.com" passt nie zu "example.com".
        /// </summary>
        public bool IsTrustedHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            host = host.Trim().TrimEnd('.').ToLowerInvariant();
            foreach (var trusted in TrustedHosts)
            {
                if (trusted.StartsWith("*.", StringComparison.Ordinal))
                {
                    if (host.EndsWith(trusted.Substring(1), StringComparison.Ordinal)) return true;
                }
                else if (host == trusted)
                {
                    return true;
                }
            }
            return false;
        }

        // Haeufige zweistufige Laenderendungen ("co.uk", "com.de"): duerfen nicht als ganze Domain freigegeben werden
        private static readonly HashSet<string> SecondLevelLabels = new(StringComparer.Ordinal)
            { "co", "com", "net", "org", "gov", "edu", "ac", "or", "ne", "go", "ltd", "plc", "gv", "nom", "biz" };

        private static readonly Regex LabelRegex = new(@"^(?!-)[a-z0-9-]{1,63}(?<!-)$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Normalisiert einen Eintrag ("ERP.Example.com." -> "erp.example.com", ".example.com" -> "*.example.com").
        /// </summary>
        /// <exception cref="ArgumentException">Kein gueltiger, ausreichend spezifischer Hostname.</exception>
        public static string NormalizeHost(string entry)
        {
            var h = (entry ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            var wildcard = false;
            if (h.StartsWith("*.", StringComparison.Ordinal)) { wildcard = true; h = h.Substring(2); }
            else if (h.StartsWith(".", StringComparison.Ordinal)) { wildcard = true; h = h.Substring(1); }

            if (h.Length == 0)
                throw new ArgumentException("Empty entry in 'trustedHosts'.");
            if (h.Contains("://") || h.IndexOfAny(new[] { '/', '\\', '@', '?', '#', ':', ' ', '*' }) >= 0)
                throw new ArgumentException($"'{entry}' is not a plain host name (no scheme, port, path or inner wildcard allowed).");
            if (h.Length > 253)
                throw new ArgumentException($"'{entry}' is too long.");

            var labels = h.Split('.');
            if (labels.Any(l => !LabelRegex.IsMatch(l)))
                throw new ArgumentException($"'{entry}' is not a valid host name.");
            if (labels.All(l => l.All(char.IsDigit)))
                throw new ArgumentException($"'{entry}' is an IP address. Please use the server name.");

            // Schutz vor dem Freigeben ganzer Endungen ("com", "co.uk", "*.de")
            if (labels.Length < 2
                || (labels.Length == 2 && labels[1].Length == 2 && SecondLevelLabels.Contains(labels[0])))
                throw new ArgumentException($"'{entry}' is too broad. Use a full server name such as 'erp.example.com'.");

            return wildcard ? "*." + h : h;
        }

        private sealed class SettingsDto
        {
            public List<string>? TrustedHosts { get; set; }
            public bool? AllowHttp { get; set; }
            public string? UpdateRepository { get; set; }
        }
    }

    public sealed class SettingsException : Exception
    {
        public SettingsException(string message, Exception? inner = null) : base(message, inner) { }
    }
}
