using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class UiTextTests
    {
        private static string[] Placeholders(string s)
            => Regex.Matches(s, @"\{(\d+)(?:[,:][^}]*)?\}").Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToArray();

        [Fact]
        public void All_languages_have_the_same_keys_and_placeholders()
        {
            Assert.Equal(new[] { "de", "en", "fr" }, UiText.Languages);
            var en = UiText.Tables["en"];
            foreach (var lang in UiText.Languages)
            {
                var t = UiText.Tables[lang];
                Assert.Empty(en.Keys.Except(t.Keys));
                Assert.Empty(t.Keys.Except(en.Keys));
                foreach (var (key, value) in t)
                {
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{lang}.{key} is empty");
                    Assert.True(Placeholders(en[key]).SequenceEqual(Placeholders(value)), $"{lang}.{key}: placeholders differ");
                    // muss formatierbar sein
                    _ = string.Format(CultureInfo.GetCultureInfo(lang), value, 1, 2, 3);
                }
            }
        }

        [Fact]
        public void Every_launch_error_kind_has_a_text()
        {
            foreach (var kind in Enum.GetNames<LaunchErrorKind>())
                Assert.True(UiText.Tables["en"].ContainsKey("LaunchError" + kind), kind);
        }

        [Fact]
        public void Every_blocking_verdict_has_a_text()
        {
            foreach (var key in new[] { "BlockedUntrustedHost", "BlockedInsecure", "BlockedInvalidUrl", "BlockedNotJnlp", "BlockedTooLarge", "BlockedNotFound" })
                Assert.True(UiText.Tables["en"].ContainsKey(key), key);
        }

        [Theory]
        [InlineData("de-DE", "de")]
        [InlineData("fr-CH", "fr")]
        [InlineData("en-GB", "en")]
        [InlineData("es-ES", "en")]
        public void Default_language_follows_system(string culture, string expected)
            => Assert.Equal(expected, UiText.DefaultLanguage(CultureInfo.GetCultureInfo(culture)));

        [Fact]
        public void Unknown_language_or_key_falls_back()
        {
            Assert.Equal(UiText.Get("en", "Launch"), UiText.Get("xx", "Launch"));
            Assert.Equal("NoSuchKey", UiText.Get("de", "NoSuchKey"));
        }

        [Fact]
        public void Ui_code_uses_only_existing_keys_and_xaml_has_no_hardcoded_text()
        {
            var src = FindRepoFile("src", "JnlpLauncher");
            if (src == null) return; // nur im Repo-Checkout pruefbar
            var keys = UiText.Tables["en"].Keys.ToHashSet();
            foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\bT\(""([A-Za-z0-9]+)""\)|\bTF\(""([A-Za-z0-9]+)"","))
                {
                    var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    Assert.True(keys.Contains(key), $"{Path.GetFileName(file)}: unknown text key '{key}'");
                }
            }
            foreach (var file in Directory.EnumerateFiles(src, "*.xaml", SearchOption.AllDirectories)
                         .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                var xaml = File.ReadAllText(file);
                // Sichtbarer Text kommt nur aus UiText (Code setzt ihn); in XAML nur leer oder Symbole
                foreach (Match m in Regex.Matches(xaml, @"\b(?:Text|Content|Header|ToolTip|Title)=""([^""{]*[A-Za-zÄÖÜäöü]{2,}[^""]*)"""))
                    Assert.Fail($"{Path.GetFileName(file)}: hard-coded text \"{m.Groups[1].Value}\"");
            }
        }

        internal static string? FindRepoFile(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
                if (Directory.Exists(candidate) || File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            return null;
        }
    }
}

namespace BLPrintCompanion.Core.Tests
{
    public class UserPreferencesTests
    {
        [Fact]
        public void Language_round_trips_and_garbage_is_ignored()
        {
            var dir = Directory.CreateTempSubdirectory("blpc-pref-").FullName;
            try
            {
                var path = Path.Combine(dir, "sub", UserPreferences.FileName);
                Assert.Null(UserPreferences.Load(path).Language);
                new UserPreferences { Language = "fr" }.Save(path);
                Assert.Equal("fr", UserPreferences.Load(path).Language);

                File.WriteAllText(path, "{ broken");
                Assert.Null(UserPreferences.Load(path).Language);
                File.WriteAllText(path, @"{""language"":""xx""}");
                Assert.Null(UserPreferences.Load(path).Language);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
