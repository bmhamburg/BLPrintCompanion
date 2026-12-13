using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public sealed class IcedTeaRuntimeTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("blpc-itw-").FullName;
        public void Dispose() => Directory.Delete(_root, true);

        private IcedTeaRuntime NewRuntime() =>
            new(Path.Combine(_root, "app", "engine_room", "runtime"), Path.Combine(_root, "data"));

        [Fact]
        public void Properties_use_forward_slashes_so_backslash_escapes_cannot_break_the_path()
        {
            var props = IcedTeaRuntime.BuildDeploymentProperties(@"C:\Tools\engine_room\runtime\jre8");
            Assert.Contains("deployment.jre.dir=C:/Tools/engine_room/runtime/jre8\n", props);
            Assert.DoesNotContain("\\", props);
        }

        [Fact]
        public void Properties_contain_only_keys_icedtea_understands_and_no_security_bypass()
        {
            var props = IcedTeaRuntime.BuildDeploymentProperties("/x/jre8");
            Assert.Contains("deployment.security.askgrantdialog.show=false", props); // => Abfragen werden ABGELEHNT
            Assert.DoesNotContain("ignorecertissues", props);
            Assert.DoesNotContain("trusted.policy", props);
            Assert.DoesNotContain("deployment.security.level", props);
            Assert.DoesNotContain("https.noenforce", props);
        }

        [Fact]
        public void Configuration_is_isolated_and_legacy_trust_is_not_imported()
        {
            var profile = Path.Combine(_root, "profile");
            var appData = Path.Combine(_root, "appdata");
            var legacyCfg = Path.Combine(profile, ".config", "icedtea-web");
            var legacyAppData = Path.Combine(appData, "icedtea-web");
            Directory.CreateDirectory(Path.Combine(legacyCfg, "security"));
            Directory.CreateDirectory(legacyAppData);
            File.WriteAllText(Path.Combine(legacyCfg, "deployment.properties"), IcedTeaRuntime.LegacyConfigHeader + "\nx=y\n");
            File.WriteAllText(Path.Combine(legacyAppData, "deployment.properties"), IcedTeaRuntime.LegacyConfigHeader + "\n");
            File.WriteAllText(Path.Combine(legacyCfg, "security", "trusted.certs"), "certs");
            File.WriteAllText(Path.Combine(legacyCfg, ".appletTrustSettings"), "remembered");

            var rt = NewRuntime();
            rt.PrepareConfiguration(profile, appData);

            Assert.True(File.Exists(rt.DeploymentPropertiesFile));
            Assert.StartsWith(Path.Combine(_root, "data"), rt.DeploymentPropertiesFile);
            // Alte (globale) Vertrauensentscheidungen werden bewusst NICHT uebernommen
            Assert.False(File.Exists(rt.TrustStoreFile));
            Assert.False(File.Exists(Path.Combine(rt.ItwConfigDir, ".appletTrustSettings")));
            Assert.True(File.Exists(Path.Combine(legacyCfg, "security", "trusted.certs"))); // fremde Dateien bleiben
            // Von uns geschriebene globale Dateien entfernt
            Assert.False(File.Exists(Path.Combine(legacyCfg, "deployment.properties")));
            Assert.False(File.Exists(Path.Combine(legacyAppData, "deployment.properties")));
        }

        [Fact]
        public void Foreign_global_config_is_left_untouched()
        {
            var profile = Path.Combine(_root, "profile");
            var legacyCfg = Path.Combine(profile, ".config", "icedtea-web");
            Directory.CreateDirectory(legacyCfg);
            var foreign = Path.Combine(legacyCfg, "deployment.properties");
            File.WriteAllText(foreign, "#user settings\ndeployment.proxy.type=1\n");

            NewRuntime().PrepareConfiguration(profile, Path.Combine(_root, "appdata"));

            Assert.True(File.Exists(foreign));
        }

        [Fact]
        public void Environment_is_minimal_and_points_icedtea_to_isolated_dirs()
        {
            var rt = NewRuntime();
            var host = new Dictionary<string, string?>
            {
                ["SystemRoot"] = @"C:\Windows",
                ["USERPROFILE"] = @"C:\Users\u",
                ["JAVA_TOOL_OPTIONS"] = "-javaagent:evil.jar",
                ["_JAVA_OPTIONS"] = "-Xbootclasspath/a:evil.jar",
                ["CLASSPATH"] = "evil.jar",
            };
            var env = rt.BuildEnvironment(host);

            Assert.Equal(rt.XdgConfigHome, env["XDG_CONFIG_HOME"]);
            Assert.Equal(rt.XdgCacheHome, env["XDG_CACHE_HOME"]);
            Assert.Equal(rt.JreDir, env["JAVA_HOME"]);
            Assert.Equal(@"C:\Windows", env["SystemRoot"]);
            Assert.False(env.ContainsKey("JAVA_TOOL_OPTIONS"));
            Assert.False(env.ContainsKey("_JAVA_OPTIONS"));
            Assert.False(env.ContainsKey("CLASSPATH"));
        }

        [Fact]
        public void Staged_jnlp_contains_exactly_the_verified_bytes()
        {
            var rt = NewRuntime();
            var bytes = new byte[] { 1, 2, 3 };
            var path = rt.StageJnlp(bytes);
            Assert.StartsWith(rt.StagingDir, path);
            Assert.Equal(bytes, File.ReadAllBytes(path));

            IcedTeaRuntime.DeleteStaged(path);
            Assert.False(File.Exists(path));
        }

        [Fact]
        public void Start_uses_signed_javaw_without_fork_and_heap_from_jnlp()
        {
            var rt = NewRuntime();
            var info = new JnlpInfo("t", "v", "https://erp.example.com/", Array.Empty<Uri>(), null, "64m", "512m");
            var psi = rt.CreateStartInfo("/x/a.jnlp", new Dictionary<string, string?>(), info);

            Assert.Equal(rt.JavaExe, psi.FileName);
            Assert.Contains("javaw", Path.GetFileName(psi.FileName));
            Assert.Equal(new[]
                {
                    "-Xms64m", "-Xmx512m", "-Xbootclasspath/a:" + rt.JavawsJar, "-Dicedtea-web.bin.name=javaws",
                }
                .Concat(JvmHardening.JvmArguments())
                .Concat(new[] { "net.sourceforge.jnlp.runtime.Boot", "-Xnofork", "-headless", "/x/a.jnlp" }),
                psi.ArgumentList);
            Assert.False(psi.UseShellExecute);
            Assert.Equal(rt.XdgConfigHome, psi.Environment["XDG_CONFIG_HOME"]);

            var plain = rt.CreateStartInfo("/x/a.jnlp", new Dictionary<string, string?>());
            Assert.DoesNotContain(plain.ArgumentList, a => a.StartsWith("-Xm", StringComparison.Ordinal));
        }

        [Fact]
        public void Old_staged_files_are_cleaned_up()
        {
            var rt = NewRuntime();
            var old = rt.StageJnlp(new byte[] { 1 });
            var fresh = rt.StageJnlp(new byte[] { 2 });
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
            rt.CleanupStagedFiles(TimeSpan.FromHours(1));
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
        }

        [Fact]
        public void Missing_runtime_files_are_reported_including_keytool()
        {
            var rt = NewRuntime();
            Assert.Equal(rt.JavaExe, rt.FindMissingFile());
            foreach (var f in new[] { rt.JavaExe, rt.JavawsJar })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, "");
            }
            Assert.Equal(rt.KeytoolExe, rt.FindMissingFile());
            File.WriteAllText(rt.KeytoolExe, "");
            Assert.Null(rt.FindMissingFile());
        }

        [Fact]
        public void Boot_classpath_matches_original_launcher_with_existing_jars_only()
        {
            var rt = NewRuntime();
            Assert.Equal(new[] { rt.JavawsJar }, rt.BootClassPath());

            var js = Path.Combine(rt.IcedTeaDir, "win-deps-runtime", "js.jar");
            var nashorn = Path.Combine(rt.JreDir, "jre", "lib", "ext", "nashorn.jar");
            foreach (var f in new[] { js, nashorn })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, "");
            }
            Assert.Equal(new[] { rt.JavawsJar, js, nashorn }, rt.BootClassPath());
            var psi = rt.CreateStartInfo("/x/a.jnlp", new Dictionary<string, string?>());
            Assert.Contains("-Xbootclasspath/a:" + string.Join(Path.PathSeparator, rt.JavawsJar, js, nashorn), psi.ArgumentList);
        }
    }
}
