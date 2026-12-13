using System.IO;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class JnlpHygieneTests
    {
        private const string Downloads = @"C:\Users\test\Downloads";

        [Theory]
        [InlineData(@"C:\Users\test\Downloads\TSHG.jnlp", true)]
        [InlineData(@"C:\Users\test\Downloads\TSHG\TSHG (1).JNLP", true)]   // Unterordner, Gross/Klein
        [InlineData(@"C:\Users\test\Downloads2\TSHG.jnlp", false)]         // nur Praefix gleich
        [InlineData(@"C:\Users\test\Documents\TSHG.jnlp", false)]          // bewusst abgelegt
        [InlineData(@"C:\Users\test\Downloads\report.pdf", false)]         // keine JNLP
        [InlineData(@"C:\Users\test\Downloads\..\Documents\TSHG.jnlp", false)]
        public void Only_jnlp_files_in_the_downloads_folder_are_recycled(string file, bool expected)
            => Assert.Equal(expected, JnlpHygiene.ShouldRecycle(file, Downloads));

        [Fact]
        public void Missing_paths_are_never_recycled()
        {
            Assert.False(JnlpHygiene.ShouldRecycle(null, Downloads));
            Assert.False(JnlpHygiene.ShouldRecycle(@"C:\Users\test\Downloads\a.jnlp", null));
            Assert.False(JnlpHygiene.ShouldRecycle(@"C:\Users\test\Downloads\a.jnlp", ""));
        }

        [Fact]
        public void Preference_defaults_to_on_and_survives_a_language_change()
        {
            var path = Path.Combine(Path.GetTempPath(), "blpc-prefs-" + System.Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Assert.Null(UserPreferences.Load(path).RecycleJnlpAfterLaunch);   // fehlt = an
                new UserPreferences { RecycleJnlpAfterLaunch = false }.Save(path);
                var p = UserPreferences.Load(path);
                p.Language = "en";
                p.Save(path);
                Assert.False(UserPreferences.Load(path).RecycleJnlpAfterLaunch);
                Assert.Equal("en", UserPreferences.Load(path).Language);
            }
            finally { File.Delete(path); }
        }
    }
}
