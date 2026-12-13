using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class InstallerTests
    {
        private static string ReadScript()
        {
            var path = UiTextTests.FindRepoFile("installer", "BLPrintCompanion.iss");
            Assert.NotNull(path);
            return File.ReadAllText(path!);
        }

        [Fact]
        public void Setup_and_app_use_the_same_app_id()
        {
            var m = Regex.Match(ReadScript(), @"#define AppGuid ""([0-9A-F-]{36})""");
            Assert.True(m.Success);
            Assert.Equal(InstallInfo.AppGuid, m.Groups[1].Value);
            Assert.EndsWith("{" + InstallInfo.AppGuid + "}_is1", InstallInfo.UninstallSubKey);
        }

        [Fact]
        public void Setup_overwrites_and_removes_read_only_files_without_asking()
        {
            var files = Regex.Match(ReadScript(), @"(?m)^Source:.*$").Value;
            Assert.Contains("overwritereadonly", files);
            Assert.Contains("uninsremovereadonly", files);
        }

        [Fact]
        public void Setup_never_asks_for_admin_rights()
        {
            var script = ReadScript();
            Assert.Matches(@"(?m)^PrivilegesRequired=lowest\s*$", script);
            Assert.DoesNotMatch(@"(?m)^PrivilegesRequiredOverridesAllowed=", script);
            // Registry nur im Benutzerzweig (HKA = HKCU bei Installation ohne Adminrechte)
            Assert.DoesNotMatch(@"(?m)^Root:\s*HK(LM|CR)", script);
        }

        [Fact]
        public void Every_setup_text_exists_in_german_english_and_french()
        {
            var script = ReadScript();
            var section = script[script.IndexOf("[CustomMessages]")..];
            section = section[..section.IndexOf("\n[", 1)];
            var entries = Regex.Matches(section, @"(?m)^(en|de|fr)\.([A-Za-z]+)=(.+)$")
                .Select(m => (Lang: m.Groups[1].Value, Key: m.Groups[2].Value)).ToList();
            Assert.NotEmpty(entries);
            foreach (var key in entries.Select(e => e.Key).Distinct())
                foreach (var lang in new[] { "en", "de", "fr" })
                    Assert.Contains((lang, key), entries);
            foreach (var lang in new[] { "German", "French" })
                Assert.Contains($@"compiler:Languages\{lang}.isl", script);
        }

        [Theory]
        [InlineData(@"/opt/app/", "/opt/app", true)]
        [InlineData(@"/opt/APP", "/opt/app/", true)]
        [InlineData(@"/opt/app-copy", "/opt/app", false)]
        [InlineData(null, "/opt/app", false)]
        [InlineData("", "/opt/app", false)]
        public void Version_sync_only_for_the_installed_folder(string? installLocation, string appDir, bool expected)
            => Assert.Equal(expected, InstallInfo.IsSameInstallation(installLocation, appDir));
    }
}
