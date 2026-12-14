using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BLPrintCompanion.Core.Updates;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public sealed class UpdateTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("blpc-upd-").FullName;
        private readonly RSA _key = RSA.Create(2048);
        private readonly X509Certificate2 _cert;

        public UpdateTests()
        {
            var req = new CertificateRequest("CN=Test Signer", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        }

        public void Dispose()
        {
            UpdateInstaller.TestHookBeforeUnit = null;
            _cert.Dispose();
            _key.Dispose();
            Directory.Delete(_root, true);
        }

        private static byte[] Manifest(string version = "2026.12.18.7", string sha = null!, string asset = "BLPrintCompanion.zip", string tag = null!)
            => Encoding.UTF8.GetBytes($@"{{""version"":""{version}"",""tag"":""{tag ?? "v" + version}"",""asset"":""{asset}"",""sha256"":""{sha ?? new string('a', 64)}"",""temurin"":""1.8.0_514"",""icedtea"":""1.8.8""}}");

        private string Sign(byte[] data, RSA? key = null)
            => Convert.ToBase64String((key ?? _key).SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        // ---------------- Manifest ----------------

        [Fact]
        public void Manifest_is_parsed()
        {
            var m = UpdateManifest.Parse(Manifest());
            Assert.Equal(new Version(2026, 12, 18, 7), m.Version);
            Assert.Equal("v2026.12.18.7", m.Tag);
            Assert.Equal("1.8.0_514", m.Temurin);
        }

        [Theory]
        [InlineData("../evil.zip", "v1.0")]
        [InlineData("dir/evil.zip", "v1.0")]
        [InlineData("evil.exe", "v1.0")]
        [InlineData("ok.zip", "v1/../../x")]
        public void Manifest_with_unsafe_names_is_rejected(string asset, string tag)
            => Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Manifest(asset: asset, tag: tag)));

        [Fact]
        public void Manifest_with_bad_hash_or_version_is_rejected()
        {
            Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Manifest(sha: "1234")));
            Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Manifest(version: "latest")));
            Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes("{ nope")));
        }

        [Fact]
        public void Signature_verification()
        {
            var data = Manifest();
            Assert.True(UpdateManifest.VerifySignature(data, Sign(data), _cert));

            var tampered = Manifest(version: "2099.1.1.1");
            Assert.False(UpdateManifest.VerifySignature(tampered, Sign(data), _cert));

            using var otherKey = RSA.Create(2048);
            Assert.False(UpdateManifest.VerifySignature(data, Sign(data, otherKey), _cert));
            Assert.False(UpdateManifest.VerifySignature(data, "not base64!!", _cert));
        }

        // ---------------- Client ----------------

        private sealed class FakeHandler : HttpMessageHandler
        {
            public readonly Dictionary<string, byte[]> Files = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var key = request.RequestUri!.AbsolutePath.Substring(request.RequestUri.AbsolutePath.LastIndexOf('/') + 1);
                var resp = Files.TryGetValue(key, out var body)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
                resp.RequestMessage = request;
                return Task.FromResult(resp);
            }
        }

        private (UpdateClient Client, FakeHandler Handler) NewClient()
        {
            var h = new FakeHandler();
            return (new UpdateClient(new HttpClient(h), "owner/repo"), h);
        }

        [Fact]
        public async Task Check_reports_up_to_date()
        {
            var (c, h) = NewClient();
            h.Files["release.json"] = Manifest("2026.12.18.7");
            var r = await c.CheckAsync(new Version(2026, 12, 18, 7), _cert);
            Assert.Equal(UpdateCheckStatus.UpToDate, r.Status);
        }

        [Fact]
        public async Task Check_offers_signed_update()
        {
            var (c, h) = NewClient();
            var m = Manifest();
            h.Files["release.json"] = m;
            h.Files["release.json.sig"] = Encoding.ASCII.GetBytes(Sign(m));
            var r = await c.CheckAsync(new Version(2026, 12, 1, 0), _cert);
            Assert.Equal(UpdateCheckStatus.Available, r.Status);
        }

        [Fact]
        public async Task Check_rejects_missing_or_forged_signature_for_signed_installation()
        {
            var (c, h) = NewClient();
            var m = Manifest();
            h.Files["release.json"] = m;
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), _cert)).Status);

            using var attackerKey = RSA.Create(2048);
            h.Files["release.json.sig"] = Encoding.ASCII.GetBytes(Sign(m, attackerKey));
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), _cert)).Status);
        }

        [Fact]
        public async Task Unsigned_installation_is_offered_the_update_without_signature_check()
        {
            var (c, h) = NewClient();
            h.Files["release.json"] = Manifest();
            // Ohne eigene Signatur gibt es keinen Schluessel: Update wird angeboten, Integritaet nur ueber HTTPS + SHA-256
            var result = await c.CheckAsync(new Version(1, 0), trustedSigner: null);
            Assert.Equal(UpdateCheckStatus.AvailableUnverified, result.Status);
            Assert.NotNull(result.Manifest);
        }

        [Fact]
        public async Task Download_verifies_sha256()
        {
            var (c, h) = NewClient();
            var payload = Encoding.UTF8.GetBytes("zip-content");
            var good = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            h.Files["BLPrintCompanion.zip"] = payload;
            var dir = Path.Combine(_root, "dl");

            await Assert.ThrowsAsync<UpdateException>(() =>
                c.DownloadAsync(UpdateManifest.Parse(Manifest(sha: new string('b', 64))), dir));
            Assert.False(File.Exists(Path.Combine(dir, "BLPrintCompanion.zip")));

            var path = await c.DownloadAsync(UpdateManifest.Parse(Manifest(sha: good)), dir);
            Assert.Equal(payload, File.ReadAllBytes(path));
        }

        [Fact]
        public void Package_url_uses_tag_and_asset()
        {
            var (c, _) = NewClient();
            Assert.Equal("https://github.com/owner/repo/releases/download/v2026.12.18.7/BLPrintCompanion.zip",
                c.PackageUrl(UpdateManifest.Parse(Manifest())).ToString());
        }

        // ---------------- Installer ----------------

        private string CreateInstalledApp()
        {
            var app = Path.Combine(_root, "app");
            Directory.CreateDirectory(Path.Combine(app, "engine_room", "runtime", "jre8"));
            Directory.CreateDirectory(Path.Combine(app, "engine_room", "logs"));
            File.WriteAllText(Path.Combine(app, "BLPrintCompanion.exe"), "old-exe");
            File.WriteAllText(Path.Combine(app, "engine_room", "settings.json"), "old-settings");
            File.WriteAllText(Path.Combine(app, "engine_room", "settings.local.json"), "company-servers");
            File.WriteAllText(Path.Combine(app, "engine_room", "runtime", "jre8", "release"), "old-jre");
            File.WriteAllText(Path.Combine(app, "engine_room", "logs", "bl-print-2026-12-01.log"), "log");
            File.WriteAllText(Path.Combine(app, "user-notes.txt"), "keep");
            return app;
        }

        private string CreatePackageZip()
        {
            var src = Path.Combine(_root, "pkgsrc", "BLPrintCompanion");
            Directory.CreateDirectory(Path.Combine(src, "engine_room", "runtime", "jre8"));
            Directory.CreateDirectory(Path.Combine(src, "engine_room", "logs"));
            File.WriteAllText(Path.Combine(src, "BLPrintCompanion.exe"), "new-exe");
            File.WriteAllText(Path.Combine(src, "THIRD-PARTY-NOTICES.md"), "notices");
            File.WriteAllText(Path.Combine(src, "engine_room", "settings.json"), "new-settings");
            // Selbst wenn ein Paket versehentlich eine lokale Datei enthielte: die installierte gewinnt
            File.WriteAllText(Path.Combine(src, "engine_room", "settings.local.json"), "from-package");
            File.WriteAllText(Path.Combine(src, "engine_room", "runtime", "jre8", "release"), "new-jre");
            var zip = Path.Combine(_root, "pkg.zip");
            ZipFile.CreateFromDirectory(src, zip, CompressionLevel.Fastest, includeBaseDirectory: true);
            return zip;
        }

        [Fact]
        public void Apply_replaces_files_keeps_logs_and_cleans_up()
        {
            var app = CreateInstalledApp();
            var root = UpdateInstaller.Extract(CreatePackageZip(), app);
            UpdateInstaller.Apply(root, app);

            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.Equal("new-settings", File.ReadAllText(Path.Combine(app, "engine_room", "settings.json")));
            Assert.Equal("new-jre", File.ReadAllText(Path.Combine(app, "engine_room", "runtime", "jre8", "release")));
            Assert.True(File.Exists(Path.Combine(app, "THIRD-PARTY-NOTICES.md")));
            Assert.Equal("log", File.ReadAllText(Path.Combine(app, "engine_room", "logs", "bl-print-2026-12-01.log")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(app, "user-notes.txt")));
            Assert.Equal("company-servers", File.ReadAllText(Path.Combine(app, "engine_room", "settings.local.json")));
            Assert.True(File.Exists(Path.Combine(app, "BLPrintCompanion.exe" + UpdateInstaller.OldSuffix)));
            Assert.False(Directory.Exists(Path.Combine(app, UpdateInstaller.StagingDirName)));

            UpdateInstaller.CleanupLeftovers(app);
            Assert.False(File.Exists(Path.Combine(app, "BLPrintCompanion.exe" + UpdateInstaller.OldSuffix)));
            Assert.False(Directory.Exists(Path.Combine(app, "engine_room", "runtime" + UpdateInstaller.OldSuffix)));
        }

        [Fact]
        public void Install_extracts_and_applies_and_releases_the_lock()
        {
            var app = CreateInstalledApp();
            UpdateInstaller.Install(CreatePackageZip(), app);

            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.False(Directory.Exists(Path.Combine(app, UpdateInstaller.StagingDirName)));
            Assert.False(File.Exists(Path.Combine(app, InstallationLock.UpdateLockName)));
            Assert.True(UpdateInstaller.CleanupLeftovers(app));
        }

        [Fact]
        public void Install_is_refused_while_another_process_installs()
        {
            var app = CreateInstalledApp();
            var zip = CreatePackageZip();
            using (InstallationLock.TryEnterUpdate(app))
            {
                Assert.Throws<UpdateException>(() => UpdateInstaller.Install(zip, app));
            }
            Assert.Equal("old-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.False(Directory.Exists(Path.Combine(app, UpdateInstaller.StagingDirName)));
        }

        [Fact]
        public void Cleanup_leaves_a_running_installation_of_another_process_alone()
        {
            // Zweite Instanz startet, waehrend die erste mitten im Austausch ist: EXE schon umbenannt,
            // neue noch nicht an ihrem Platz, Staging-Ordner in Benutzung
            var app = CreateInstalledApp();
            var exe = Path.Combine(app, "BLPrintCompanion.exe");
            var staging = Path.Combine(app, UpdateInstaller.StagingDirName);
            using (InstallationLock.TryEnterUpdate(app))
            {
                Directory.CreateDirectory(staging);
                File.Move(exe, exe + UpdateInstaller.OldSuffix);

                Assert.False(UpdateInstaller.CleanupLeftovers(app));
                Assert.True(Directory.Exists(staging));
                Assert.True(File.Exists(exe + UpdateInstaller.OldSuffix));
                Assert.False(File.Exists(exe));
            }
            // Danach (z.B. die erste Instanz ist abgestuerzt): aufraeumen und alte EXE zurueckholen
            Assert.True(UpdateInstaller.CleanupLeftovers(app));
            Assert.False(Directory.Exists(staging));
            Assert.True(File.Exists(exe));
        }

        [Fact]
        public void Read_only_leftovers_are_removed()
        {
            // JDK-Archive enthalten teils schreibgeschuetzte Dateien (z.B. lib\currency.data)
            var app = CreateInstalledApp();
            var readOnly = Path.Combine(app, "engine_room", "runtime", "jre8", "currency.data");
            File.WriteAllText(readOnly, "x");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            File.SetAttributes(Path.Combine(app, "BLPrintCompanion.exe"), FileAttributes.ReadOnly);

            var root = UpdateInstaller.Extract(CreatePackageZip(), app);
            UpdateInstaller.Apply(root, app);
            UpdateInstaller.CleanupLeftovers(app);

            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.False(File.Exists(Path.Combine(app, "BLPrintCompanion.exe" + UpdateInstaller.OldSuffix)));
            Assert.False(Directory.Exists(Path.Combine(app, "engine_room", "runtime" + UpdateInstaller.OldSuffix)));
        }

        [Fact]
        public void Apply_rolls_back_everything_on_failure()
        {
            var app = CreateInstalledApp();
            var root = UpdateInstaller.Extract(CreatePackageZip(), app);
            UpdateInstaller.TestHookBeforeUnit = rel =>
            {
                if (rel == "BLPrintCompanion.exe") throw new IOException("file in use");
            };

            Assert.Throws<UpdateException>(() => UpdateInstaller.Apply(root, app));

            Assert.Equal("old-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.Equal("old-settings", File.ReadAllText(Path.Combine(app, "engine_room", "settings.json")));
            Assert.Equal("old-jre", File.ReadAllText(Path.Combine(app, "engine_room", "runtime", "jre8", "release")));
            Assert.False(File.Exists(Path.Combine(app, "THIRD-PARTY-NOTICES.md")));
            Assert.False(Directory.Exists(Path.Combine(app, "engine_room", "runtime" + UpdateInstaller.OldSuffix)));
        }

        [Fact]
        public void Incomplete_package_is_rejected()
        {
            var app = CreateInstalledApp();
            var src = Path.Combine(_root, "bad");
            Directory.CreateDirectory(src);
            File.WriteAllText(Path.Combine(src, "readme.txt"), "x");
            var zip = Path.Combine(_root, "bad.zip");
            ZipFile.CreateFromDirectory(src, zip);
            Assert.Throws<UpdateException>(() => UpdateInstaller.Extract(zip, app));
        }

        [Fact]
        public void Zip_slip_entries_are_rejected()
        {
            var app = CreateInstalledApp();
            var zip = Path.Combine(_root, "slip.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using var w = new StreamWriter(z.CreateEntry("../../escaped.txt").Open());
                w.Write("evil");
            }
            Assert.ThrowsAny<IOException>(() => UpdateInstaller.Extract(zip, app));
            Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
        }

        [Fact]
        public void Orphaned_old_files_are_restored_when_the_original_is_missing()
        {
            // Absturz mitten im Update: EXE schon weggeschoben, neue noch nicht da
            var app = CreateInstalledApp();
            var exe = Path.Combine(app, "BLPrintCompanion.exe");
            File.Move(exe, exe + UpdateInstaller.OldSuffix);
            UpdateInstaller.CleanupLeftovers(app);
            Assert.Equal("old-exe", File.ReadAllText(exe));
            Assert.False(File.Exists(exe + UpdateInstaller.OldSuffix));
        }

        [Fact]
        public async Task Failed_download_leaves_no_partial_file()
        {
            var (c, h) = NewClient();
            h.Files["BLPrintCompanion.zip"] = Encoding.UTF8.GetBytes("zip-content");
            var dir = Path.Combine(_root, "dl2");
            await Assert.ThrowsAsync<UpdateException>(() =>
                c.DownloadAsync(UpdateManifest.Parse(Manifest(sha: new string('b', 64))), dir));
            Assert.Empty(Directory.Exists(dir) ? Directory.GetFiles(dir) : Array.Empty<string>());
        }

        // ---------------- Kleineres Programmpaket (ohne Java-Laufzeit) ----------------

        private static byte[] ManifestWithApp(string appAsset = "BLPrintCompanion-app.zip", string? appSha = null, string temurin = "1.8.0_514")
            => Encoding.UTF8.GetBytes($@"{{""version"":""2026.12.18.7"",""tag"":""v2026.12.18.7"",""asset"":""BLPrintCompanion.zip"",""sha256"":""{new string('a', 64)}"",""temurin"":""{temurin}"",""icedtea"":""1.8.8"",""appAsset"":""{appAsset}"",""appSha256"":""{appSha ?? new string('c', 64)}""}}");

        [Fact]
        public void App_package_is_parsed_and_old_manifests_still_work()
        {
            var m = UpdateManifest.Parse(ManifestWithApp());
            Assert.Equal("BLPrintCompanion-app.zip", m.AppAsset);
            Assert.Equal(new string('c', 64), m.AppSha256);
            Assert.Null(UpdateManifest.Parse(Manifest()).AppAsset);
        }

        [Theory]
        [InlineData("../app.zip", null)]
        [InlineData("app.exe", null)]
        [InlineData("app.zip", "not-a-hash")]
        public void Invalid_app_package_is_rejected(string appAsset, string? appSha)
            => Assert.Throws<UpdateException>(() => UpdateManifest.Parse(ManifestWithApp(appAsset, appSha)));

        [Fact]
        public void App_package_without_hash_is_rejected()
            => Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes(
                $@"{{""version"":""1.0"",""tag"":""v1.0"",""asset"":""a.zip"",""sha256"":""{new string('a', 64)}"",""appAsset"":""b.zip""}}")));

        [Theory]
        [InlineData("1.8.0_514", "1.8.8", true)]    // gleiche Laufzeit -> kleines Paket
        [InlineData("1.8.0_504", "1.8.8", false)]   // aeltere Java-Version -> volles Paket
        [InlineData("1.8.0_514", "1.8.7", false)]   // andere IcedTea-Version
        [InlineData(null, "1.8.8", false)]          // Laufzeit unvollstaendig/unlesbar
        [InlineData("1.8.0_514", null, false)]
        public void Package_selection_depends_on_the_installed_runtime(string? java, string? icedTea, bool appOnly)
        {
            var m = UpdateManifest.Parse(ManifestWithApp());
            var p = m.SelectPackage(java, icedTea);
            Assert.Equal(appOnly, p.AppOnly);
            Assert.Equal(appOnly ? "BLPrintCompanion-app.zip" : "BLPrintCompanion.zip", p.Asset);
            Assert.Equal(appOnly ? m.AppSha256 : m.Sha256, p.Sha256);
        }

        [Fact]
        public void Without_app_package_the_full_package_is_used()
            => Assert.False(UpdateManifest.Parse(Manifest()).SelectPackage("1.8.0_514", "1.8.8").AppOnly);

        [Fact]
        public async Task App_package_download_checks_its_own_hash()
        {
            var (c, h) = NewClient();
            var payload = Encoding.UTF8.GetBytes("app-only");
            var good = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            h.Files["BLPrintCompanion-app.zip"] = payload;
            var dir = Path.Combine(_root, "dl-app");

            var bad = UpdateManifest.Parse(ManifestWithApp(appSha: new string('d', 64)));
            await Assert.ThrowsAsync<UpdateException>(() => c.DownloadAsync(bad, bad.SelectPackage("1.8.0_514", "1.8.8"), dir));

            var m = UpdateManifest.Parse(ManifestWithApp(appSha: good));
            var package = m.SelectPackage("1.8.0_514", "1.8.8");
            Assert.Equal("https://github.com/owner/repo/releases/download/v2026.12.18.7/BLPrintCompanion-app.zip",
                c.PackageUrl(m, package).ToString());
            Assert.Equal(payload, File.ReadAllBytes(await c.DownloadAsync(m, package, dir)));
        }

        private string CreateAppOnlyZip()
        {
            var src = Path.Combine(_root, "appsrc", "BLPrintCompanion");
            Directory.CreateDirectory(Path.Combine(src, "engine_room"));
            File.WriteAllText(Path.Combine(src, "BLPrintCompanion.exe"), "new-exe");
            File.WriteAllText(Path.Combine(src, "engine_room", "settings.json"), "new-settings");
            var zip = Path.Combine(_root, "app-only.zip");
            File.Delete(zip);
            ZipFile.CreateFromDirectory(src, zip, CompressionLevel.Fastest, includeBaseDirectory: true);
            return zip;
        }

        [Fact]
        public void App_only_package_keeps_the_installed_runtime()
        {
            var app = CreateInstalledApp();
            var root = UpdateInstaller.Extract(CreateAppOnlyZip(), app, appOnly: true);
            UpdateInstaller.Apply(root, app);

            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(app, "BLPrintCompanion.exe")));
            Assert.Equal("new-settings", File.ReadAllText(Path.Combine(app, "engine_room", "settings.json")));
            Assert.Equal("old-jre", File.ReadAllText(Path.Combine(app, "engine_room", "runtime", "jre8", "release")));
            Assert.Equal("company-servers", File.ReadAllText(Path.Combine(app, "engine_room", "settings.local.json")));
        }

        [Fact]
        public void App_only_package_is_not_accepted_as_full_update_or_without_installed_runtime()
        {
            var app = CreateInstalledApp();
            var zip = CreateAppOnlyZip();
            Assert.Throws<UpdateException>(() => UpdateInstaller.Extract(zip, app));

            Directory.Delete(Path.Combine(app, "engine_room", "runtime"), recursive: true);
            Assert.Throws<UpdateException>(() => UpdateInstaller.Extract(zip, app, appOnly: true));
        }
    }
}
