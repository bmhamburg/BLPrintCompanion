using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace BLPrintCompanion.Core
{
    /// <summary>Ergebnis der Ersteinrichtung: gefundene Server und nicht verwertbare Eintraege.</summary>
    public sealed record ServerSetupResult(IReadOnlyList<string> Hosts, IReadOnlyList<string> Invalid, bool LooksLikeJnlp = false)
    {
        public bool IsValid => Hosts.Count > 0 && Invalid.Count == 0;

        internal static readonly ServerSetupResult Empty = new(Array.Empty<string>(), Array.Empty<string>());
    }

    /// <summary>
    /// Ersteinrichtung der Freigabeliste. Nimmt eingetippte Adressen oder den Inhalt einer
    /// Datei entgegen (eine Adresse pro Zeile oder settings.local.json) und speichert die
    /// Server als settings.local.json im Benutzerverzeichnis. Uebernommen werden nur Server,
    /// keine weiteren Einstellungen.
    /// </summary>
    public static class ServerSetup
    {
        public const int MaxFileSize = 64 * 1024;
        public const int MaxHosts = 50;

        private static readonly char[] Separators = { ' ', '\t', '\r', '\n', ',', ';' };

        /// <summary>
        /// Liest Server aus Text. Akzeptiert pro Eintrag einen Host ("erp.example.com"),
        /// einen Link ("https://erp.example.com/app/print.jnlp") oder "*.example.com".
        /// Zeilen mit # oder // sind Kommentare. JSON im Format von settings.local.json
        /// wird ebenfalls erkannt.
        /// </summary>
        public static ServerSetupResult Parse(string? text)
        {
            text = (text ?? string.Empty).Trim().TrimStart('﻿');
            if (text.Length == 0) return ServerSetupResult.Empty;

            if (text.StartsWith("{", StringComparison.Ordinal))
                return ParseJson(text);

            if (text.StartsWith("<", StringComparison.Ordinal))
                return new ServerSetupResult(Array.Empty<string>(),
                    new[] { text.Length > 60 ? text.Substring(0, 60) + "…" : text }, LooksLikeJnlp: true);

            var entries = new List<string>();
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal))
                    continue;
                entries.AddRange(line.Split(Separators, StringSplitOptions.RemoveEmptyEntries));
            }
            return Collect(entries);
        }

        /// <summary>Liest eine Datei, die der Benutzer per Dialog oder Drag &amp; Drop auswaehlt.</summary>
        /// <exception cref="SettingsException">Datei fehlt, ist zu gross oder nicht lesbar.</exception>
        public static ServerSetupResult ParseFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) throw new SettingsException($"File not found: {path}");
                if (info.Length > MaxFileSize) throw new SettingsException($"File is too large ({info.Length} bytes).");
                return Parse(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new SettingsException($"File could not be read: {ex.Message}", ex);
            }
        }

        private static ServerSetupResult ParseJson(string json)
        {
            var hosts = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return new ServerSetupResult(Array.Empty<string>(), new[] { "JSON" });
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("trustedHosts", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                        hosts.AddRange(prop.Value.EnumerateArray()
                            .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString()));
                }
            }
            catch (JsonException)
            {
                return new ServerSetupResult(Array.Empty<string>(), new[] { "JSON" });
            }
            return Collect(hosts);
        }

        private static ServerSetupResult Collect(IEnumerable<string> entries)
        {
            var hosts = new List<string>();
            var invalid = new List<string>();
            foreach (var entry in entries)
            {
                var host = ExtractHost(entry);
                if (host == null) invalid.Add(entry);
                else if (!hosts.Contains(host)) hosts.Add(host);
            }
            if (hosts.Count > MaxHosts)
            {
                invalid.Add($"> {MaxHosts}");
                hosts = hosts.Take(MaxHosts).ToList();
            }
            return new ServerSetupResult(hosts, invalid);
        }

        /// <summary>
        /// Zieht den Host aus einem Eintrag oder gibt null zurueck, wenn er nicht verwertbar ist.
        /// "*.example.com" bleibt ein Platzhalter fuer alle Subdomains.
        /// </summary>
        internal static string? ExtractHost(string entry)
        {
            var e = entry.Trim().Trim('"', '\'', '<', '>', '(', ')', '[', ']');
            if (e.Length == 0 || e.Length > 2048) return null;

            var wildcard = false;
            if (e.StartsWith("*.", StringComparison.Ordinal)) { wildcard = true; e = e.Substring(2); }
            else if (e.StartsWith(".", StringComparison.Ordinal)) { wildcard = true; e = e.Substring(1); }

            var hasScheme = e.Contains("://", StringComparison.Ordinal);
            if (hasScheme
                && !e.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !e.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return null;
            if (wildcard && hasScheme) return null;
            if (e.Contains('\\') || e.Contains('*')) return null;

            if (!Uri.TryCreate(hasScheme ? e : "https://" + e, UriKind.Absolute, out var uri)) return null;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return null;          // "https://erp@evil.example"
            if (uri.HostNameType is not UriHostNameType.Dns) return null;  // keine IP-Adressen

            try { return CompanionSettings.NormalizeHost((wildcard ? "*." : "") + uri.IdnHost); }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Schreibt die Server atomar als settings.local.json.</summary>
        public static void Save(string path, IReadOnlyList<string> hosts)
        {
            // Nochmal pruefen: gespeichert wird nur, was spaeter auch geladen werden kann
            var normalized = new CompanionSettings(hosts).TrustedHosts;

            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(dir);

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  // BL Print Companion - freigegebene ERP-Server (Ersteinrichtung)\n");
            sb.Append($"  // Gespeichert am {DateTime.Now:yyyy-MM-dd HH:mm}\n");
            sb.Append("  \"trustedHosts\": ").Append(JsonSerializer.Serialize(normalized)).Append('\n');
            sb.Append("}\n");

            var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            try { File.Move(tmp, path, overwrite: true); }
            catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
        }

        /// <summary>Liest die Server einer gespeicherten Datei (zum Vorbelegen des Dialogs).</summary>
        public static IReadOnlyList<string> ReadSaved(string path)
        {
            try { return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)).Hosts : Array.Empty<string>(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }
    }
}
