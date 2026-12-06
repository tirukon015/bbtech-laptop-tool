using System;
using System.IO;
using BBTech.Core.Settings;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>No ITMS key is kept on a USB: one left by an older version is removed when the settings load.</summary>
    public sealed class ItmsCredentialRemovalTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-itmskey-" + Guid.NewGuid().ToString("N"));
        private string File => Path.Combine(_dir, "config", "settings.dat");
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        [Fact]
        public void AnOldItmsKey_IsRemoved_AndStaysRemovedAfterReopening()
        {
            var s = SettingsStore.Load(File);
            s.Settings.ItmsBaseUrl = "https://itms.example.test";
            s.Settings.ItmsApiKey = "old-shared-itms-key-0123456789";
            s.Settings.BbtechApiBaseUrl = "https://inspection.example.test";
            s.Save();

            var reopened = SettingsStore.Load(File);
            Assert.True(reopened.RemoveStoredItmsCredential());
            Assert.False(reopened.RemoveStoredItmsCredential());           // nothing left the second time

            var after = SettingsStore.Load(File);
            Assert.Null(after.Settings.ItmsApiKey);
            Assert.Null(after.Settings.ItmsBaseUrl);
            Assert.Equal("https://inspection.example.test", after.Settings.BbtechApiBaseUrl); // the bbtech Inspection Hub address is kept
        }
    }
}
