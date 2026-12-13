using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Security;
using System.Threading.Tasks;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public sealed class DiagnosticsTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("blpc-diag-").FullName;

        public void Dispose() => Directory.Delete(_root, recursive: true);

        // ---------------- Verbindungstest ----------------

        [Fact]
        public void Wildcards_are_listed_separately()
        {
            var (testable, wildcards) = ConnectionDiagnostics.SplitHosts(new[] { "erp.example.com", "*.example.com", "ERP.example.com", "" });
            Assert.Equal(new[] { "erp.example.com" }, testable);
            Assert.Equal(new[] { "*.example.com" }, wildcards);
        }

        private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(SslPolicyErrors.None, 400, CheckState.Ok, "DiagCertOk")]
        [InlineData(SslPolicyErrors.None, 10, CheckState.Warning, "DiagCertExpiring")]
        [InlineData(SslPolicyErrors.None, -1, CheckState.Failed, "DiagCertExpired")]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, -1, CheckState.Failed, "DiagCertExpired")]
        [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, 400, CheckState.Failed, "DiagCertNameMismatch")]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, 400, CheckState.Failed, "DiagCertUntrusted")]
        [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, 400, CheckState.Failed, "DiagCertMissing")]
        public void Certificate_is_evaluated(SslPolicyErrors errors, int daysLeft, CheckState state, string key)
        {
            var r = ConnectionDiagnostics.EvaluateCertificate("erp.example.com", errors, Now.AddDays(daysLeft), "SwissSign Gold CA - G2", Now);
            Assert.Equal(CheckKind.Certificate, r.Kind);
            Assert.Equal(state, r.State);
            Assert.Equal(key, r.MessageKey);
        }

        [Fact]
        public void Certificate_from_company_tls_inspection_is_named_not_flagged_as_expiring()
        {
            // Zscaler stellt bewusst kurzlebige Zertifikate aus (Log vom Firmen-PC: 13 Tage Restlaufzeit)
            var r = ConnectionDiagnostics.EvaluateCertificate("erp.example.com", SslPolicyErrors.None, Now.AddDays(13), "Zscaler Root CA", Now);
            Assert.Equal(CheckState.Ok, r.State);
            Assert.Equal("DiagCertInspected", r.MessageKey);
            Assert.Contains("Zscaler", r.Format("de"));

            // Abgelaufen bleibt abgelaufen, auch hinter dem Web-Filter
            var expired = ConnectionDiagnostics.EvaluateCertificate("erp.example.com", SslPolicyErrors.None, Now.AddDays(-1), "Zscaler Root CA", Now);
            Assert.Equal("DiagCertExpired", expired.MessageKey);
        }

        [Theory]
        [InlineData("Zscaler/6.2", "Zscaler")]
        [InlineData("Zscaler Root CA", "Zscaler")]
        [InlineData("Netskope Inc", "Netskope")]
        [InlineData("SwissSign Gold CA - G2", null)]
        [InlineData("Apache", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Security_proxies_are_recognised(string? text, string? expected)
            => Assert.Equal(expected, SecurityProxies.Identify(text));

        [Fact]
        public void Valid_certificate_message_names_root_and_end_date()
        {
            var r = ConnectionDiagnostics.EvaluateCertificate("erp.example.com", SslPolicyErrors.None, Now.AddDays(400), "SwissSign Gold CA - G2", Now);
            Assert.Equal("Valid until 2028-01-17, root SwissSign Gold CA - G2", r.Format("en"));
        }

        [Fact]
        public async Task Unknown_server_fails_without_throwing()
        {
            // .invalid wird nach RFC 6761 nie aufgeloest; mit Proxy scheitert stattdessen die Verbindung
            var results = await ConnectionDiagnostics.CheckHostAsync("blpc-test.invalid", TimeSpan.FromSeconds(5));
            var connection = Assert.Single(results, r => r.Kind == CheckKind.Connection);
            Assert.Equal(CheckState.Failed, connection.State);
        }

        private IcedTeaRuntime CreateRuntime(bool complete)
        {
            var runtimeDir = Path.Combine(_root, "runtime");
            var rt = new IcedTeaRuntime(runtimeDir, Path.Combine(_root, "data"));
            Directory.CreateDirectory(Path.GetDirectoryName(rt.JavaExe)!);
            File.WriteAllText(Path.Combine(rt.JreDir, "release"), "JAVA_VERSION=\"1.8.0_514\"\n");
            File.WriteAllText(rt.JavaExe, "x");
            if (complete)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(rt.JavawsJar)!);
                using var zip = ZipFile.Open(rt.JavawsJar, ZipArchiveMode.Create);
                using var w = new StreamWriter(zip.CreateEntry("META-INF/MANIFEST.MF").Open());
                w.Write("Manifest-Version: 1.0\r\nImplementation-Version: 1.8.8\r\n");
            }
            return rt;
        }

        [Fact]
        public void Runtime_versions_are_reported()
        {
            var results = ConnectionDiagnostics.CheckRuntime(CreateRuntime(complete: true));
            Assert.All(results, r => Assert.Equal(CheckState.Ok, r.State));
            Assert.Equal("Version 1.8.0_514", results.Single(r => r.Kind == CheckKind.Java).Format("en"));
            Assert.Equal("Version 1.8.8", results.Single(r => r.Kind == CheckKind.IcedTea).Format("en"));
        }

        [Fact]
        public void Missing_web_start_is_reported()
        {
            var results = ConnectionDiagnostics.CheckRuntime(CreateRuntime(complete: false));
            Assert.Equal(CheckState.Failed, results.Single(r => r.Kind == CheckKind.IcedTea).State);
        }

        [Fact]
        public void Every_diagnostic_text_exists_in_every_language()
        {
            var keys = Enum.GetNames<CheckKind>().Select(k => "DiagKind" + k)
                .Concat(UiText.Tables["en"].Keys.Where(k => k.StartsWith("Diag", StringComparison.Ordinal)))
                .Distinct().ToList();
            foreach (var lang in UiText.Languages)
                foreach (var key in keys)
                    Assert.True(UiText.Tables[lang].ContainsKey(key), $"{lang}: {key}");
        }

        // ---------------- Support-Bericht ----------------

        [Theory]
        [InlineData("GET https://erp.example.com/x.jnlp?jnlp.token=abc&u=1 failed", "GET https://erp.example.com/x.jnlp?… failed")]
        [InlineData("token=ABCDEF123 userid: u42", "token=[redacted] userid: [redacted]")]
        [InlineData("String token >> 3f8a9c", "String token >> [redacted]")]
        [InlineData("id 0123456789abcdef0123456789abcdef0123 end", "id [redacted] end")]
        [InlineData(@"AppDir: C:\Users\Jane\AppData\Local\Programs", @"AppDir: %USERPROFILE%\AppData\Local\Programs")]
        [InlineData("Ready", "Ready")]
        public void Session_data_and_user_folder_are_removed(string line, string expected)
            => Assert.Equal(expected, SupportReport.Redact(line, @"C:\Users\Jane"));

        [Fact]
        public void Report_contains_versions_checks_and_redacted_log()
        {
            var info = new SupportInfo("2026.12.13.6", "de", "Windows 11", @"C:\Users\Jane\AppData\Local\Programs\BLPrintCompanion",
                "1.8.0_514", "1.8.8", "UpToDate", new[] { "erp.example.com" }, ManagedServers: true);
            var checks = new[]
            {
                new DiagnosticResult(CheckKind.Connection, "erp.example.com", CheckState.Ok, "DiagReachableDirect", "200", "85", "192.0.2.1"),
                new DiagnosticResult(CheckKind.Certificate, "erp.example.com", CheckState.Failed, "DiagCertUntrusted", "Old Root"),
            };
            var report = SupportReport.Build(info, checks, new[] { "INFO  launch ?jnlp.token=secret" }, @"C:\Users\Jane",
                new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));

            Assert.Contains("Version:  2026.12.13.6", report);
            Assert.Contains(@"Folder:   %USERPROFILE%\AppData\Local\Programs\BLPrintCompanion", report);
            Assert.Contains("Servers:  erp.example.com (set by IT)", report);
            Assert.Contains("[OK]   Connection - erp.example.com: Reachable (HTTP 200, 85 ms, address 192.0.2.1)", report);
            Assert.Contains("[FAIL] Certificate - erp.example.com: Windows does not trust the certificate (chain ends at Old Root)", report);
            Assert.DoesNotContain("secret", report);
            Assert.DoesNotContain("Jane", report);
        }

        [Fact]
        public void Log_tail_returns_the_last_lines_of_a_file_in_use()
        {
            var log = Path.Combine(_root, "test.log");
            File.WriteAllLines(log, Enumerable.Range(1, 200).Select(i => $"line {i}"));
            using var writer = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            var tail = SupportReport.ReadLogTail(log, 3);
            Assert.Equal(new[] { "line 198", "line 199", "line 200" }, tail);
            Assert.Empty(SupportReport.ReadLogTail(Path.Combine(_root, "missing.log")));
        }
    }
}
