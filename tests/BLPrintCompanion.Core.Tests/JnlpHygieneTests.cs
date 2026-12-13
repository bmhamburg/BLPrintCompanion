using System.IO;
using System.Linq;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class JnlpHygieneTests
    {
        // Plattformneutrale Pfade: Die Tests laufen in CI auch unter Linux
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "blpc-hygiene");
        private static readonly string Downloads = Path.Combine(Root, "Downloads");

        [Theory]
        [InlineData(new[] { "Downloads", "TSHG.jnlp" }, true)]
        [InlineData(new[] { "Downloads", "TSHG", "TSHG (1).JNLP" }, true)]   // Unterordner, Endung gross
        [InlineData(new[] { "Downloads2", "TSHG.jnlp" }, false)]             // nur Praefix gleich
        [InlineData(new[] { "Documents", "TSHG.jnlp" }, false)]              // bewusst abgelegt
        [InlineData(new[] { "Downloads", "report.pdf" }, false)]             // keine JNLP
        [InlineData(new[] { "Downloads", "..", "Documents", "TSHG.jnlp" }, false)]
        public void Only_jnlp_files_in_the_downloads_folder_are_recycled(string[] parts, bool expected)
        {
            var file = Path.Combine(new[] { Root }.Concat(parts).ToArray());
            Assert.Equal(expected, JnlpHygiene.ShouldRecycle(file, Downloads));
        }

        [Fact]
        public void Missing_paths_are_never_recycled()
        {
            Assert.False(JnlpHygiene.ShouldRecycle(null, Downloads));
            Assert.False(JnlpHygiene.ShouldRecycle(Path.Combine(Downloads, "a.jnlp"), null));
            Assert.False(JnlpHygiene.ShouldRecycle(Path.Combine(Downloads, "a.jnlp"), ""));
        }

        [Fact]
        public void Preference_defaults_to_off_and_survives_a_language_change()
        {
            var path = Path.Combine(Path.GetTempPath(), "blpc-prefs-" + System.Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Assert.Null(UserPreferences.Load(path).RecycleJnlpAfterLaunch);   // fehlt = aus
                Assert.False(UserPreferences.Load(path).RecycleJnlp);
                Assert.False(new UserPreferences { RecycleJnlpAfterLaunch = false }.RecycleJnlp);
                new UserPreferences { RecycleJnlpAfterLaunch = true }.Save(path);
                var p = UserPreferences.Load(path);
                p.Language = "en";
                p.Save(path);
                Assert.True(UserPreferences.Load(path).RecycleJnlp);
                Assert.Equal("en", UserPreferences.Load(path).Language);
            }
            finally { File.Delete(path); }
        }
    }
}
