using System;
using System.IO;
using System.Linq;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class ServerSetupTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "blpc-setup-" + Guid.NewGuid().ToString("N"));

        public ServerSetupTests() => Directory.CreateDirectory(_dir);
        public void Dispose() => Directory.Delete(_dir, true);

        [Theory]
        [InlineData("erp.example.com", "erp.example.com")]
        [InlineData("  ERP.Example.COM.  ", "erp.example.com")]
        [InlineData("https://erp.example.com", "erp.example.com")]
        [InlineData("https://erp-test.example.com:/app/lib/", "erp-test.example.com")]
        [InlineData("https://erp.example.com:8443/app/print.jnlp?x=1", "erp.example.com")]
        [InlineData("http://erp.example.com/app", "erp.example.com")]
        [InlineData("erp.example.com/app/lib/", "erp.example.com")]
        [InlineData("*.example.com", "*.example.com")]
        [InlineData(".example.com", "*.example.com")]
        [InlineData("\"erp.example.com\"", "erp.example.com")]
        [InlineData("<https://erp.example.com/>", "erp.example.com")]
        [InlineData("https://bücher.example", "xn--bcher-kva.example")]
        public void Extracts_host(string entry, string expected)
            => Assert.Equal(expected, ServerSetup.ExtractHost(entry));

        [Theory]
        [InlineData("com")]
        [InlineData("localhost")]
        [InlineData("file:///C:/erp/print.jnlp")]
        [InlineData("ftp://erp.example.com")]
        [InlineData("javascript://erp.example.com")]
        [InlineData("https://erp.example.com@evil.example")]
        [InlineData("https://192.168.1.10/app")]
        [InlineData("\\\\server\\share")]
        [InlineData("C:\\erp\\print.jnlp")]
        [InlineData("erp.*.com")]
        [InlineData("*.https://example.com")]
        [InlineData("co.uk")]
        [InlineData("")]
        public void Rejects_unusable_entries(string entry)
            => Assert.Null(ServerSetup.ExtractHost(entry));

        [Fact]
        public void Parses_list_with_comments_and_mixed_separators()
        {
            var r = ServerSetup.Parse(
                "\uFEFF# Server fuer BL Print\r\n" +
                "erp.example.com\r\n" +
                "// Testsystem\r\n" +
                "https://erp-test.example.com:/app/lib/ , erp.example.com; \r\n\r\n");
            Assert.True(r.IsValid);
            Assert.Equal(new[] { "erp.example.com", "erp-test.example.com" }, r.Hosts);
            Assert.Empty(r.Invalid);
        }

        [Fact]
        public void Reports_invalid_entries_and_is_not_valid()
        {
            var r = ServerSetup.Parse("erp.example.com\nlocalhost\nhttps://a@b.example");
            Assert.False(r.IsValid);
            Assert.Equal(new[] { "erp.example.com" }, r.Hosts);
            Assert.Equal(new[] { "localhost", "https://a@b.example" }, r.Invalid);
        }

        [Fact]
        public void Parses_settings_local_json()
        {
            var r = ServerSetup.Parse(@"{
  // Kommentar
  ""trustedHosts"": [ ""erp.example.com"", ""https://erp-test.example.com/"" ],
  ""allowHttp"": false,
}");
            Assert.True(r.IsValid);
            Assert.Equal(new[] { "erp.example.com", "erp-test.example.com" }, r.Hosts);

            Assert.False(ServerSetup.Parse("{ broken").IsValid);
            Assert.False(ServerSetup.Parse("{}").IsValid);
        }

        [Fact]
        public void Recognizes_a_bl_file_instead_of_a_server_list()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "realworld-structure.jnlp");
            var r = ServerSetup.ParseFile(path);
            Assert.True(r.LooksLikeJnlp);
            Assert.False(r.IsValid);
            Assert.Empty(r.Hosts);
        }

        [Fact]
        public void Example_server_file_is_valid()
        {
            var r = ServerSetup.ParseFile(Path.Combine(AppContext.BaseDirectory, "server-list.example.txt"));
            Assert.True(r.IsValid);
            Assert.Equal(new[] { "erp.example.com", "erp-test.example.com" }, r.Hosts);
        }

        [Fact]
        public void Empty_input_is_not_valid()
        {
            Assert.False(ServerSetup.Parse("").IsValid);
            Assert.False(ServerSetup.Parse("  \n # nur Kommentar\n").IsValid);
            Assert.False(ServerSetup.Parse(null).IsValid);
        }

        [Fact]
        public void Limits_number_of_hosts()
        {
            var text = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"h{i}.example.com"));
            var r = ServerSetup.Parse(text);
            Assert.Equal(ServerSetup.MaxHosts, r.Hosts.Count);
            Assert.False(r.IsValid);
        }

        [Fact]
        public void ParseFile_rejects_large_and_missing_files()
        {
            var big = Path.Combine(_dir, "big.txt");
            File.WriteAllText(big, new string('a', ServerSetup.MaxFileSize + 1));
            Assert.Throws<SettingsException>(() => ServerSetup.ParseFile(big));
            Assert.Throws<SettingsException>(() => ServerSetup.ParseFile(Path.Combine(_dir, "missing.txt")));
        }

        [Fact]
        public void Saved_file_round_trips_and_is_used_on_load()
        {
            var basePath = Path.Combine(_dir, CompanionSettings.FileName);
            File.WriteAllText(basePath, @"{ ""trustedHosts"": [], ""updateRepository"": ""owner/repo"" }");
            var company = Path.Combine(_dir, "company-" + CompanionSettings.LocalFileName);
            var user = Path.Combine(_dir, "user", CompanionSettings.LocalFileName);

            var r = ServerSetup.Parse("erp.example.com\nhttps://erp-test.example.com:/app/lib/\n*.example.org");
            ServerSetup.Save(user, r.Hosts);

            Assert.Equal(new[] { "erp.example.com", "erp-test.example.com", "*.example.org" }, ServerSetup.ReadSaved(user));
            Assert.DoesNotContain("allowHttp", File.ReadAllText(user));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(user)!, "*.tmp"));

            var s = CompanionSettings.Load(basePath, company, user);
            Assert.True(s.IsTrustedHost("erp-test.example.com"));
            Assert.True(s.IsTrustedHost("a.example.org"));
            Assert.False(s.IsTrustedHost("other.example.com"));
            Assert.Equal("owner/repo", s.UpdateRepository);

            // Ueberschreiben (Server aendern)
            ServerSetup.Save(user, new[] { "erp.example.com" });
            Assert.Equal(new[] { "erp.example.com" }, CompanionSettings.Load(basePath, company, user).TrustedHosts);
        }

        [Fact]
        public void Save_refuses_invalid_hosts()
        {
            Assert.Throws<ArgumentException>(() =>
                ServerSetup.Save(Path.Combine(_dir, "x.json"), new[] { "https://erp.example.com" }));
            Assert.False(File.Exists(Path.Combine(_dir, "x.json")));
        }
    }
}
