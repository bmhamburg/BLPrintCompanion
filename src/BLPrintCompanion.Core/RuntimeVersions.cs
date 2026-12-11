using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BLPrintCompanion.Core
{
    public enum VersionStatus { Unknown, UpToDate, UpdateAvailable }

    /// <summary>
    /// Ermittelt installierte und aktuelle Versionen von Temurin 8 und IcedTea-Web.
    /// </summary>
    public static class RuntimeVersions
    {
        /// <summary>Offizielle Adoptium-API: neuestes Temurin 8 JDK fuer Windows x64.</summary>
        public const string TemurinLatestUrl =
            "https://api.adoptium.net/v3/assets/latest/8/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse";

        public const string IcedTeaLatestUrl =
            "https://api.github.com/repos/AdoptOpenJDK/IcedTea-Web/releases/latest";

        /// <summary>Liest JAVA_VERSION aus der "release"-Datei des JDK, z.B. "1.8.0_422".</summary>
        public static string? ReadInstalledJreVersion(string jreDir)
        {
            var release = Path.Combine(jreDir, "release");
            if (!File.Exists(release)) return null;
            var line = File.ReadLines(release).FirstOrDefault(l => l.StartsWith("JAVA_VERSION=", StringComparison.Ordinal));
            return line?.Substring("JAVA_VERSION=".Length).Trim().Trim('"');
        }

        /// <summary>Liest "Implementation-Version" aus dem Manifest von share\icedtea-web\javaws.jar.</summary>
        public static string? ReadInstalledIcedTeaVersion(string icedTeaDir)
        {
            var jar = Path.Combine(icedTeaDir, "share", "icedtea-web", "javaws.jar");
            if (!File.Exists(jar)) return null;
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                var entry = zip.GetEntry("META-INF/MANIFEST.MF");
                if (entry == null) return null;
                using var reader = new StreamReader(entry.Open());
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("Implementation-Version:", StringComparison.Ordinal))
                        return line.Substring("Implementation-Version:".Length).Trim();
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            return null;
        }

        /// <summary>Aus der Antwort der Adoptium-API, z.B. "1.8.0_482-b08".</summary>
        public static string? ParseTemurinLatest(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;
            var first = doc.RootElement[0];
            if (first.TryGetProperty("version", out var v) && v.TryGetProperty("openjdk_version", out var ov))
                return ov.GetString();
            if (first.TryGetProperty("release_name", out var rn))
                return rn.GetString();
            return null;
        }

        /// <summary>Aus der GitHub-Releases-API, Tag "icedtea-web-1.8.8" -> "1.8.8".</summary>
        public static string? ParseIcedTeaLatest(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tag_name", out var tag)) return null;
            var t = tag.GetString();
            if (string.IsNullOrEmpty(t)) return null;
            return t.StartsWith("icedtea-web-", StringComparison.Ordinal) ? t.Substring("icedtea-web-".Length) : t;
        }

        /// <summary>
        /// Update-Nummer von Java 8: "1.8.0_422" -> 422, "jdk8u482-b08" -> 482, "1.8.0_482-b08" -> 482.
        /// </summary>
        public static int? ParseJava8Update(string? version)
        {
            if (string.IsNullOrWhiteSpace(version)) return null;
            var m = Regex.Match(version, @"(?:1\.8\.0_|8u)(\d+)");
            return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
        }

        public static VersionStatus CompareJava8(string? installed, string? latest)
        {
            var i = ParseJava8Update(installed);
            var l = ParseJava8Update(latest);
            if (i == null || l == null) return VersionStatus.Unknown;
            return i >= l ? VersionStatus.UpToDate : VersionStatus.UpdateAvailable;
        }

        public static VersionStatus CompareSemantic(string? installed, string? latest)
        {
            if (!TryParseVersion(installed, out var i) || !TryParseVersion(latest, out var l))
                return VersionStatus.Unknown;
            return i >= l ? VersionStatus.UpToDate : VersionStatus.UpdateAvailable;
        }

        private static bool TryParseVersion(string? s, out Version v)
        {
            v = new Version(0, 0);
            if (string.IsNullOrWhiteSpace(s)) return false;
            var m = Regex.Match(s, @"\d+(\.\d+){1,3}");
            return m.Success && Version.TryParse(m.Value, out v!);
        }
    }
}
