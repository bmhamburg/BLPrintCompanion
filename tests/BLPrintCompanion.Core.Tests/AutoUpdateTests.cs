using System;
using System.IO;
using System.Security.Cryptography;
using BLPrintCompanion.Core.Updates;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public sealed class AutoUpdateTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("blpc-auto-").FullName;

        public void Dispose() => Directory.Delete(_root, recursive: true);

        [Fact]
        public void Automatic_updates_default_to_on_and_can_be_switched_off()
        {
            var path = Path.Combine(_root, UserPreferences.FileName);
            Assert.Null(UserPreferences.Load(path).AutoUpdate);
            Assert.True(UserPreferences.Load(path).AutoUpdateEnabled);

            new UserPreferences { AutoUpdate = false, Language = "de" }.Save(path);
            Assert.False(UserPreferences.Load(path).AutoUpdateEnabled);
            Assert.Equal("de", UserPreferences.Load(path).Language);
        }

        [Fact]
        public void Downloaded_package_is_checked_again_before_installing()
        {
            var zip = Path.Combine(_root, "BLPrintCompanion-app.zip");
            File.WriteAllBytes(zip, new byte[] { 1, 2, 3, 4 });
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant();
            var package = new UpdatePackage("BLPrintCompanion-app.zip", sha, AppOnly: true);

            Assert.True(UpdateClient.IsIntact(zip, package));

            File.WriteAllBytes(zip, new byte[] { 1, 2, 3, 5 }); // nach der Pruefung ausgetauscht
            Assert.False(UpdateClient.IsIntact(zip, package));

            File.Delete(zip);
            Assert.False(UpdateClient.IsIntact(zip, package));
        }
    }
}
