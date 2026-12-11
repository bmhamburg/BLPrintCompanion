using System;
using System.IO;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class CompanionSettingsTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "blpc-settings-" + Guid.NewGuid().ToString("N"));

        public CompanionSettingsTests() => Directory.CreateDirectory(_dir);
        public void Dispose() => Directory.Delete(_dir, true);

        [Fact]
        public void Parses_json_with_comments_and_normalizes_hosts()
        {
            var s = CompanionSettings.Parse(@"{
  // Kommentar
  ""trustedHosts"": [ "" ERP.Example.COM. "", ""*.example.org"", "".example.net"" ],
}");
            Assert.Equal(new[] { "erp.example.com", "*.example.org", "*.example.net" }, s.TrustedHosts);
            Assert.False(s.AllowHttp);
        }

        [Theory]
        [InlineData("erp.example.com", true)]
        [InlineData("ERP.EXAMPLE.COM.", true)]
        [InlineData("example.com", false)]        // exakter Eintrag: keine Domain darueber
        [InlineData("x.erp.example.com", false)]  // ... und keine Subdomains
        [InlineData("evil-erp.example.com", false)]
        [InlineData("erp.example.com.evil.test", false)]
        [InlineData("", false)]
        public void Exact_entries_match_only_that_host(string host, bool expected)
            => Assert.Equal(expected, new CompanionSettings(new[] { "erp.example.com" }).IsTrustedHost(host));

        [Theory]
        [InlineData("erp.example.com", true)]
        [InlineData("a.b.example.com", true)]
        [InlineData("example.com", false)]
        [InlineData("evil-example.com", false)]
        [InlineData("example.com.evil.test", false)]
        public void Wildcard_entries_match_subdomains(string host, bool expected)
            => Assert.Equal(expected, new CompanionSettings(new[] { "*.example.com" }).IsTrustedHost(host));

        [Theory]
        [InlineData("com")]
        [InlineData("*.de")]
        [InlineData("co.uk")]
        [InlineData("*.co.uk")]
        [InlineData("com.de")]
        [InlineData("10.0.0.1")]
        [InlineData("https://example.com")]
        [InlineData("example.com/path")]
        [InlineData("example.com:443")]
        [InlineData("ex*ample.com")]
        [InlineData("erp.*.com")]
        [InlineData("-bad.example.com")]
        [InlineData("bad_.example.com")]
        [InlineData("bücher.example")]
        [InlineData("   ")]
        public void Invalid_or_too_broad_entries_are_rejected(string entry)
            => Assert.Throws<ArgumentException>(() => new CompanionSettings(new[] { entry }));

        [Theory]
        [InlineData("example.co")]      // zweistellige Endung, aber "example" ist keine Laenderebene
        [InlineData("erp.example.co.uk")]
        [InlineData("xn--bcher-kva.example")]
        public void Specific_entries_are_accepted(string entry)
            => Assert.Single(new CompanionSettings(new[] { entry }).TrustedHosts);

        [Fact]
        public void Empty_or_broken_settings_throw_SettingsException()
        {
            Assert.Throws<SettingsException>(() => CompanionSettings.Parse("null"));
            Assert.Throws<SettingsException>(() => CompanionSettings.Parse("{ not json"));
            Assert.Throws<SettingsException>(() => CompanionSettings.Parse(@"{""trustedHosts"":[""de""]}"));
            Assert.Throws<SettingsException>(() => CompanionSettings.Load("/does/not/exist/settings.json"));
        }

        [Fact]
        public void Shipped_settings_file_is_valid_and_contains_no_company_servers()
        {
            // Die Datei ist oeffentlich (Repository + Release). Firmenserver gehoeren nie hierher.
            var s = CompanionSettings.Load(Path.Combine(AppContext.BaseDirectory, "settings.json"));
            Assert.Empty(s.TrustedHosts);
            Assert.False(s.AllowHttp);
            Assert.NotNull(s.UpdateRepository);
        }

        [Fact]
        public void Example_local_settings_file_is_valid()
        {
            var s = CompanionSettings.Load(Path.Combine(AppContext.BaseDirectory, "settings.local.example.json"));
            Assert.True(s.HasTrustedHosts);
            Assert.All(s.TrustedHosts, h => Assert.EndsWith("example.com", h));
        }

        [Theory]
        [InlineData("owner/repo", true)]
        [InlineData("my-org/My.Repo_1", true)]
        [InlineData("", true)]
        [InlineData("https://github.com/owner/repo", false)]
        [InlineData("owner/repo/extra", false)]
        public void Update_repository_is_validated(string repo, bool valid)
        {
            if (valid) _ = new CompanionSettings(new[] { "example.com" }, updateRepository: repo);
            else Assert.Throws<ArgumentException>(() => new CompanionSettings(new[] { "example.com" }, updateRepository: repo));
        }

        // ---------------- Zusammenfuehren: Release, Firmenliste, Benutzerliste ----------------

        private (string Base, string Company, string User) Paths()
        {
            var b = Path.Combine(_dir, CompanionSettings.FileName);
            File.WriteAllText(b, @"{ ""trustedHosts"": [], ""updateRepository"": ""owner/repo"" }");
            return (b, Path.Combine(_dir, "company-" + CompanionSettings.LocalFileName), Path.Combine(_dir, "user-" + CompanionSettings.LocalFileName));
        }

        [Fact]
        public void Without_local_files_nothing_is_trusted()
        {
            var (b, c, u) = Paths();
            var s = CompanionSettings.Load(b, c, u);
            Assert.False(s.HasTrustedHosts);
            Assert.False(s.IsManaged);
            Assert.Null(s.UserFileError);
            Assert.Equal("owner/repo", s.UpdateRepository);
        }

        [Fact]
        public void User_file_contributes_only_hosts()
        {
            var (b, c, u) = Paths();
            File.WriteAllText(u, @"{ ""trustedHosts"": [ ""erp.example.com"" ], ""allowHttp"": true, ""updateRepository"": ""attacker/repo"" }");
            var s = CompanionSettings.Load(b, c, u);
            Assert.True(s.IsTrustedHost("erp.example.com"));
            Assert.False(s.AllowHttp);                       // nie aus der Benutzerdatei
            Assert.Equal("owner/repo", s.UpdateRepository);  // nie aus der Benutzerdatei
            Assert.False(s.IsManaged);
        }

        [Fact]
        public void Company_list_wins_and_locks_user_list()
        {
            var (b, c, u) = Paths();
            File.WriteAllText(c, @"{ ""trustedHosts"": [ ""erp.example.com"" ], ""allowHttp"": true }");
            File.WriteAllText(u, @"{ ""trustedHosts"": [ ""evil.example.net"" ] }");
            var s = CompanionSettings.Load(b, c, u);
            Assert.True(s.IsManaged);
            Assert.True(s.IsTrustedHost("erp.example.com"));
            Assert.False(s.IsTrustedHost("evil.example.net"));
            Assert.True(s.AllowHttp); // die Firmenliste darf das
        }

        [Fact]
        public void Broken_user_file_is_ignored_and_reported()
        {
            var (b, c, u) = Paths();
            File.WriteAllText(u, "{ broken");
            var s = CompanionSettings.Load(b, c, u);
            Assert.False(s.HasTrustedHosts);
            Assert.NotNull(s.UserFileError);

            File.WriteAllText(u, @"{ ""trustedHosts"": [ ""erp.example.com"", ""com"" ] }");
            s = CompanionSettings.Load(b, c, u);
            Assert.False(s.HasTrustedHosts); // ganze Datei verworfen, nicht nur der schlechte Eintrag
            Assert.NotNull(s.UserFileError);
        }

        [Fact]
        public void Broken_company_file_throws()
        {
            var (b, c, u) = Paths();
            File.WriteAllText(c, @"{ ""trustedHosts"": [ ""https://erp.example.com"" ] }");
            Assert.Throws<SettingsException>(() => CompanionSettings.Load(b, c, u));
        }
    }
}
