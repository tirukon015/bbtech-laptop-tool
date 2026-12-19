using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>2.10.0: a rename in the Inspection Hub reaches the USB with the next heartbeat; the id never changes.</summary>
    public sealed class UsbNameFromHubTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbt-usbname-" + Guid.NewGuid().ToString("N"));
        public UsbNameFromHubTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private sealed class Handler : HttpMessageHandler
        {
            private readonly string _json;
            public Handler(string json) { _json = json; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_json, Encoding.UTF8, "application/json") });
        }

        [Fact]
        public async Task TheHeartbeat_CarriesTheName_AndTheUsbKeepsIt()
        {
            var http = new HttpClient(new Handler("{\"registration_id\":\"BBT-USB-0007\",\"label\":\"Bench 3 (QC)\",\"generation\":2,\"status\":\"ACTIVE\"}"));
            var client = new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", http);
            var hb = await client.HeartbeatAsync(new UsbRecordStore(Path.Combine(_dir, "usb"), () => DateTime.UtcNow), "2.10.0");
            Assert.Equal("BBT-USB-0007", hb.RegistrationId);
            Assert.Equal("Bench 3 (QC)", hb.Label);

            var settings = SettingsStore.Load(Path.Combine(_dir, "settings.dat"));
            Assert.True(settings.RememberHubUsbLabel(hb.Label));             // a new name is saved
            Assert.False(settings.RememberHubUsbLabel("Bench 3 (QC)"));       // the same name: nothing written
            Assert.False(settings.RememberHubUsbLabel(null));                 // an older Hub that sends no name changes nothing
            Assert.Equal("Bench 3 (QC)", SettingsStore.Load(Path.Combine(_dir, "settings.dat")).Settings.HubUsbLabel);
        }
    }
}
