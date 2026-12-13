using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Kapselt die portable Runtime (Temurin JDK 8 + IcedTea-Web) und deren Konfiguration.
    ///
    /// Gestartet wird das von der Eclipse Foundation signierte <c>javaw.exe</c> mit
    /// <c>javaws.jar</c> von IcedTea-Web; das unsignierte <c>javaws.exe</c> wird nicht benoetigt.
    /// IcedTea-Web bekommt ein EIGENES Konfigurations- und Cache-Verzeichnis
    /// (XDG_CONFIG_HOME / XDG_CACHE_HOME), die globalen Java-Einstellungen bleiben unberuehrt.
    /// </summary>
    public sealed class IcedTeaRuntime
    {
        public const string LegacyConfigHeader = "# BL Print Companion - IcedTea-Web Config";
        private const string ConfigHeader = "# BL Print Companion - isolated IcedTea-Web configuration (generated, do not edit)";
        private const string MainClass = "net.sourceforge.jnlp.runtime.Boot";

        /// <summary>Passwort des IcedTea-Web-Zertifikatsspeichers (Standard von IcedTea-Web, kein Geheimnis).</summary>
        internal const string TrustStorePassword = "changeit";

        public string RuntimeDir { get; }
        public string DataDir { get; }

        public string JreDir => Path.Combine(RuntimeDir, "jre8");
        public string JavaExe => Path.Combine(JreDir, "bin", Exe("javaw"));
        public string KeytoolExe => Path.Combine(JreDir, "bin", Exe("keytool"));
        /// <summary>Zum Entpacken von Pack200-Dateien (.pack.gz) fuer die Herausgeber-Pruefung.</summary>
        public string Unpack200Exe => Path.Combine(JreDir, "bin", Exe("unpack200"));
        public string IcedTeaDir => Path.Combine(RuntimeDir, "icedtea");
        public string JavawsJar => Path.Combine(IcedTeaDir, "share", "icedtea-web", "javaws.jar");

        /// <summary>
        /// Boot-Classpath wie beim Original-Starter javaws.exe von IcedTea-Web 1.8 (rust-launcher):
        /// javaws.jar plus die vorhandenen Zusatzbibliotheken (u.a. Rhino fuer Proxy-PAC-Skripte,
        /// TagSoup fuer fehlerhafte JNLP-Dateien) und nashorn.jar aus dem JDK.
        /// </summary>
        public IReadOnlyList<string> BootClassPath()
        {
            var share = Path.Combine(IcedTeaDir, "share", "icedtea-web");
            var deps = Path.Combine(IcedTeaDir, "win-deps-runtime");
            var optional = new[]
            {
                Path.Combine(share, "plugin.jar"),
                Path.Combine(share, "jsobject.jar"),
                Path.Combine(deps, "js.jar"),
                Path.Combine(deps, "tagsoup.jar"),
                Path.Combine(deps, "mslinks.jar"),
                Path.Combine(JreDir, "jre", "lib", "ext", "nashorn.jar"),
                Path.Combine(JreDir, "lib", "ext", "nashorn.jar"),
            };
            return new[] { JavawsJar }.Concat(optional.Where(File.Exists)).ToList();
        }

        /// <summary>Wert fuer XDG_CONFIG_HOME. IcedTea-Web haengt selbst "icedtea-web" an.</summary>
        public string XdgConfigHome => Path.Combine(DataDir, "icedtea", "config");
        public string XdgCacheHome => Path.Combine(DataDir, "icedtea", "cache");
        public string ItwConfigDir => Path.Combine(XdgConfigHome, "icedtea-web");
        public string DeploymentPropertiesFile => Path.Combine(ItwConfigDir, "deployment.properties");
        public string TrustStoreFile => Path.Combine(ItwConfigDir, "security", "trusted.certs");
        /// <summary>Zusaetzliche Wurzelzertifikate fuer TLS (IcedTea-Web: Benutzer-CA-Speicher).</summary>
        public string CaTrustStoreFile => Path.Combine(ItwConfigDir, "security", "trusted.cacerts");
        public string StagingDir => Path.Combine(DataDir, "launch");

        /// <param name="runtimeDir">engine_room\runtime neben der EXE (darf schreibgeschuetzt sein, z.B. ISO).</param>
        /// <param name="dataDir">Beschreibbares Benutzerverzeichnis, z.B. %LOCALAPPDATA%\BLPrintCompanion.</param>
        public IcedTeaRuntime(string runtimeDir, string dataDir)
        {
            RuntimeDir = Path.GetFullPath(runtimeDir);
            DataDir = Path.GetFullPath(dataDir);
        }

        private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

        /// <summary>Sind alle benoetigten Dateien vorhanden? Liefert die erste fehlende Datei.</summary>
        public string? FindMissingFile()
            => new[] { JavaExe, KeytoolExe, JavawsJar }.FirstOrDefault(f => !File.Exists(f));

        /// <summary>
        /// Inhalt der deployment.properties.
        ///
        /// Bewusst nur Schluessel, die IcedTea-Web 1.8.x tatsaechlich auswertet.
        /// "askgrantdialog.show=false": Sicherheitsabfragen werden NICHT angezeigt, sondern mit der
        /// sicheren Standardantwort beantwortet (ablehnen bzw. Sandbox). Ein Benutzer kann also nichts
        /// "wegklicken". Vertrauen in den Herausgeber stellt <see cref="PublisherTrust"/> her.
        /// </summary>
        public static string BuildDeploymentProperties(string jreDir)
        {
            var sb = new StringBuilder();
            sb.Append(ConfigHeader).Append('\n');
            // Java-Properties-Format: Backslash ist Escape-Zeichen -> Vorwaertsschraegstriche verwenden
            sb.Append("deployment.jre.dir=").Append(EscapePropertyValue(jreDir.Replace('\\', '/'))).Append('\n');
            sb.Append("deployment.security.askgrantdialog.show=false\n");
            sb.Append("deployment.security.sandbox.awtwarningwindow=false\n");
            sb.Append("deployment.javaws.shortcut=NEVER\n");
            sb.Append("deployment.javaws.autodownload=false\n");
            sb.Append("deployment.console.startup.mode=DISABLE\n");
            return sb.ToString();
        }

        /// <summary>
        /// Schreibt die isolierte Konfiguration und entfernt die frueher von dieser App
        /// geschriebenen globalen deployment.properties. Vertrauensentscheidungen aus der globalen
        /// Konfiguration werden bewusst NICHT uebernommen.
        /// </summary>
        public void PrepareConfiguration(string userProfileDir, string appDataDir, Action<string>? log = null)
        {
            Directory.CreateDirectory(ItwConfigDir);
            Directory.CreateDirectory(XdgCacheHome);

            WriteAtomically(DeploymentPropertiesFile, BuildDeploymentProperties(JreDir));
            log?.Invoke($"IcedTea config: {DeploymentPropertiesFile}");

            // Altlasten frueherer Versionen entfernen - nur Dateien, die nachweislich von uns stammen
            foreach (var legacy in new[]
                     {
                         Path.Combine(userProfileDir, ".config", "icedtea-web", "deployment.properties"),
                         Path.Combine(appDataDir, "icedtea-web", "deployment.properties"),
                     })
            {
                if (RemoveIfWrittenByUs(legacy))
                    log?.Invoke($"Removed legacy global config written by older version: {legacy}");
            }
        }

        /// <summary>
        /// Legt die gepruefte JNLP-Fassung in einem privaten Verzeichnis ab und gibt den Pfad zurueck.
        /// Nach dem Start mit <see cref="DeleteStaged"/> wieder entfernen (kann Sitzungsdaten enthalten).
        /// </summary>
        public string StageJnlp(byte[] verifiedContent)
        {
            Directory.CreateDirectory(StagingDir);
            var path = Path.Combine(StagingDir, Guid.NewGuid().ToString("N") + ".jnlp");
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                fs.Write(verifiedContent, 0, verifiedContent.Length);
            return path;
        }

        public static void DeleteStaged(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public void CleanupStagedFiles(TimeSpan maxAge)
        {
            if (!Directory.Exists(StagingDir)) return;
            foreach (var f in Directory.EnumerateFiles(StagingDir, "*.jnlp"))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > maxAge) File.Delete(f);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Startinfo: javaw mit javaws.jar, ohne zweiten Java-Prozess (-Xnofork).
        /// Die Speichergroessen aus der JNLP-Datei werden direkt uebergeben.
        /// </summary>
        public ProcessStartInfo CreateStartInfo(string stagedJnlpPath, IDictionary<string, string?> hostEnvironment,
            JnlpInfo? info = null)
        {
            var psi = new ProcessStartInfo
            {
                FileName = JavaExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = StagingDir,
            };
            if (info?.InitialHeap is { } xms) psi.ArgumentList.Add("-Xms" + xms);
            if (info?.MaxHeap is { } xmx) psi.ArgumentList.Add("-Xmx" + xmx);
            psi.ArgumentList.Add("-Xbootclasspath/a:" + string.Join(Path.PathSeparator, BootClassPath()));
            psi.ArgumentList.Add("-Dicedtea-web.bin.name=javaws");
            foreach (var arg in JvmHardening.JvmArguments()) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add(MainClass);
            psi.ArgumentList.Add("-Xnofork");
            psi.ArgumentList.Add("-headless");
            psi.ArgumentList.Add(stagedJnlpPath);

            psi.Environment.Clear();
            foreach (var kv in BuildEnvironment(hostEnvironment))
                psi.Environment[kv.Key] = kv.Value;
            return psi;
        }

        /// <summary>
        /// Nur notwendige Variablen werden durchgereicht (kein fremdes JAVA_TOOL_OPTIONS,
        /// _JAVA_OPTIONS, CLASSPATH o.ae. aus der Benutzerumgebung).
        /// </summary>
        public IReadOnlyDictionary<string, string> BuildEnvironment(IDictionary<string, string?> host)
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["JAVA_HOME"] = JreDir,
                ["PATH"] = Path.Combine(JreDir, "bin"),
                ["XDG_CONFIG_HOME"] = XdgConfigHome,
                ["XDG_CACHE_HOME"] = XdgCacheHome,
            };

            // Von Windows/Java (Drucken, Dateidialoge, Schriften) benoetigte Basisvariablen
            foreach (var name in new[]
                     {
                         "SystemRoot", "SystemDrive", "windir", "TEMP", "TMP", "USERPROFILE", "USERNAME", "USERDOMAIN",
                         "APPDATA", "LOCALAPPDATA", "ProgramData", "ALLUSERSPROFILE", "PUBLIC", "HOMEDRIVE", "HOMEPATH",
                         "COMPUTERNAME", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "PATHEXT", "ComSpec",
                         "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)",
                         // Linux (Tests)
                         "HOME", "DISPLAY", "LANG",
                     })
            {
                if (host.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v))
                    env[name] = v!;
            }
            return env;
        }

        private static bool RemoveIfWrittenByUs(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (var reader = new StreamReader(path))
                {
                    var first = reader.ReadLine();
                    if (!string.Equals(first?.Trim(), LegacyConfigHeader, StringComparison.Ordinal))
                        return false;
                }
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static void WriteAtomically(string path, string content)
        {
            // Eindeutiger Name: zwei gleichzeitig gestartete Instanzen stoeren sich nicht
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            try { File.Move(tmp, path, overwrite: true); }
            catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
        }

        internal static string EscapePropertyValue(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\f': sb.Append("\\f"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
