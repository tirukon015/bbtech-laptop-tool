using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBTech.Core.Integration;
using BBTech.Core.Settings;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.10.0 regression: the Laptop Tool said "Not allowed: Sending to ITMS is switched off" for a USB that had been
    /// granted the permission, because the Hub's connection was not finished. The program now shows the permission and the
    /// sending status apart, in the same words as the Hub, also with a 2.9 Hub that sends only its reason code.
    /// </summary>
    public sealed class ItmsStatusTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-itmsstatus-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static ItmsAuthorization Hub(params (string, object)[] kv)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (k, v) in kv) d[k] = v;
            return ItmsAuthorization.FromHub(d, Now);
        }

        [Fact]
        public void TheReportedCase_FromA2_10Hub_ShowsAuthorised_AndTheMissingConnection_NeverSwitchedOff()
        {
            var a = Hub(("allowed", false), ("reason", "NOT_CONFIGURED"), ("permission", "AUTHORISED"), ("status", "CONNECTION_NOT_CONFIGURED"),
                ("message", "This USB is authorised, but its ITMS connection is not finished: the server address or key is missing in the Inspection Hub (System Settings, Connections)."));
            Assert.Equal("Assigned", a.PermissionText);
            Assert.Equal("Connection not configured", a.StatusText);
            Assert.Equal(ItmsGate.NotPermitted, a.Check(Now));
            string text = a.Describe(Now);
            Assert.DoesNotContain("switched off", text);
            Assert.DoesNotContain("Ask your administrator", text);   // the Hub's sentence already says where it is fixed
        }

        [Theory]
        [InlineData("NOT_PERMITTED", "NOT_AUTHORISED", "NOT_AUTHORISED")]
        [InlineData("USB_NOT_ACTIVE", "SUSPENDED", "SUSPENDED")]
        [InlineData("USB_HELD", "SUSPENDED", "SUSPENDED")]
        [InlineData("PATH_RELAY", "AUTHORISED", "SENDING_DISABLED")]
        [InlineData("NO_PROFILE", "AUTHORISED", "CONNECTION_NOT_CONFIGURED")]
        [InlineData("NOT_CONFIGURED", "AUTHORISED", "CONNECTION_NOT_CONFIGURED")]
        [InlineData("TEST_REQUIRED", "AUTHORISED", "CONNECTION_TEST_REQUIRED")]
        [InlineData("INTEGRATION_DISABLED", "AUTHORISED", "CONNECTION_INACTIVE")]
        public void WithAnOlderHub_ThePermissionAndStatus_FollowFromItsReason(string reason, string permission, string status)
        {
            var a = Hub(("allowed", false), ("reason", reason), ("message", "x"));
            Assert.Equal(permission, a.Permission);
            Assert.Equal(status, a.Status);
        }

        [Fact]
        public void Allowed_IsReadyToSend_OnceTheConnectionDetailsArrived()
        {
            var a = Hub(("allowed", true), ("reason", ""), ("sha256", "abc"));
            Assert.Equal("Assigned", a.PermissionText); Assert.Equal("Ready to send", a.StatusText);
            Assert.Equal(ItmsGate.NoCredential, a.Check(Now));
            Assert.Equal("Not confirmed yet", ItmsAuthorization.Unknown().StatusText);
        }

        [Fact]
        public void EveryStatus_HasItsAgreedWords()
        {
            Assert.Equal(new[] { "No ITMS website assigned", "Suspended", "Sending disabled", "Connection not configured", "Connection test required", "Connection switched off", "Ready to send" },
                new[] { ItmsStatus.NotAuthorised, ItmsStatus.Suspended, ItmsStatus.SendingDisabled, ItmsStatus.ConnectionNotConfigured, ItmsStatus.ConnectionTestRequired,
                        ItmsStatus.ConnectionInactive, ItmsStatus.Ready }.Select(ItmsStatus.StatusText).ToArray());
            Assert.Equal("Assigned", ItmsStatus.PermissionText(ItmsStatus.Authorised));
            Assert.Equal("Not assigned", ItmsStatus.PermissionText(ItmsStatus.NotAuthorised));
        }

        [Fact]
        public void TheOldItmsServer_IsNamedByItsHostOnly_AndTheKeyIsNeverExposed()
        {
            var s = SettingsStore.Load(Path.Combine(_dir, "settings.dat"));
            Assert.Null(s.LegacyItmsHost());
            s.Settings.ItmsBaseUrl = "https://itms.example.test/api/v1";
            Assert.Null(s.LegacyItmsHost());                                  // an address without a key was never used to send
            s.Settings.ItmsApiKey = "old-shared-itms-key-0123456789";
            Assert.Equal("itms.example.test", s.LegacyItmsHost());
            s.Settings.ItmsBaseUrl = "not a url";
            Assert.Null(s.LegacyItmsHost());
        }

        [Fact]
        public void TheUsbName_FromTheHub_IsKeptForOfflineUse_AndSavedOnlyWhenItChanges()
        {
            string file = Path.Combine(_dir, "settings.dat");
            var s = SettingsStore.Load(file);
            Assert.True(s.RememberHubUsbLabel("QC desk, left"));
            Assert.False(s.RememberHubUsbLabel("QC desk, left"));
            Assert.False(s.RememberHubUsbLabel(null));
            Assert.Equal("QC desk, left", SettingsStore.Load(file).Settings.HubUsbLabel);
        }
    }
}
