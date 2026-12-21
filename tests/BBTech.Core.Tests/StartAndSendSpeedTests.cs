using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Integration;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.12.1: a USB that was activated opens from its saved activation and the Hub is asked in the background with one
    /// request. The saved activation is never more than the offline rule allows, and the Hub's answer always wins.
    /// </summary>
    public sealed class StartAndSendSpeedTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-start-" + Guid.NewGuid().ToString("N"));
        public StartAndSendSpeedTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private sealed class Hub : HttpMessageHandler
        {
            public readonly List<string> Paths = new List<string>();
            public Func<HttpRequestMessage, HttpResponseMessage> Heartbeat = r => Json(HttpStatusCode.OK, "{\"registration_id\":\"BBT-USB-0001\",\"generation\":1,\"status\":\"ACTIVE\",\"offline_days\":7}");
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                lock (Paths) Paths.Add(request.RequestUri.AbsolutePath);
                return Task.FromResult(request.RequestUri.AbsolutePath == "/v2/usb/heartbeat" ? Heartbeat(request) : Json(HttpStatusCode.NotFound, "{}"));
            }
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string json) => new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static readonly DateTime Now = new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc);
        private static LocalAuthorization Confirmed(DateTime at, int offlineDays = 7, bool bind = false) =>
            new LocalAuthorization { ComputerId = "pc-a", UsbVolumeSerial = "AAAA-1111", ConfirmedAtUtc = at, OfflineDays = offlineDays, BindComputer = bind };

        [Fact]
        public void A_USB_confirmed_before_opens_from_its_saved_activation_marked_as_not_yet_confirmed()
        {
            var d = ActivationPolicy.FromSaved(Confirmed(Now.AddHours(-20)), "pc-other", "AAAA-1111", Now, "2.12.1");
            Assert.Equal(ActivationState.OfflineAllowed, d.State);
            Assert.True(d.MayWork);
            Assert.True(d.Unconfirmed);                                   // never shown as confirmed just now
            Assert.DoesNotContain("Offline", d.Message);                  // and not as "offline" either: the question is on its way
            Assert.Contains("being asked to confirm", d.Message);
            Assert.False(ActivationPolicy.Offline(Confirmed(Now.AddHours(-20)), "pc-a", "AAAA-1111", Now, "2.12.1").Unconfirmed);
        }

        [Fact]
        public void The_saved_activation_never_allows_more_than_the_offline_rule()
        {
            // never confirmed, allowance used up, "online at every start", another stick, another computer where computers are bound, clock turned back
            Assert.False(ActivationPolicy.FromSaved(null, "pc-a", "AAAA-1111", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(new LocalAuthorization(), "pc-a", "AAAA-1111", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(Confirmed(Now.AddDays(-8)), "pc-a", "AAAA-1111", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(Confirmed(Now.AddMinutes(-1), offlineDays: 0), "pc-a", "AAAA-1111", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(Confirmed(Now.AddHours(-1)), "pc-a", "BBBB-2222", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(Confirmed(Now.AddHours(-1), bind: true), "pc-b", "AAAA-1111", Now, "2.12.1").MayWork);
            Assert.False(ActivationPolicy.FromSaved(Confirmed(Now.AddHours(2)), "pc-a", "AAAA-1111", Now, "2.12.1").MayWork);
            foreach (var no in new[] { ActivationPolicy.FromSaved(null, "pc-a", "AAAA-1111", Now, "2.12.1"), ActivationPolicy.FromSaved(Confirmed(Now.AddDays(-8)), "pc-a", "AAAA-1111", Now, "2.12.1") })
                Assert.False(no.Unconfirmed);
            // a required newer version is not skipped either
            var old = Confirmed(Now.AddHours(-1)); old.MinimumVersion = "2.13.0";
            Assert.Equal(ActivationState.UpdateRequired, ActivationPolicy.FromSaved(old, "pc-a", "AAAA-1111", Now, "2.12.1").State);
        }

        [Fact]
        public async Task Asking_the_Hub_whether_the_USB_may_work_is_one_request()
        {
            var hub = new Hub();
            var client = new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(hub));
            var r = await client.CheckAsync(new UsbRecordStore(_dir), "2.12.1");
            Assert.Equal(new[] { "/v2/usb/heartbeat" }, hub.Paths.ToArray());
            Assert.True(r.Reachable); Assert.False(r.UsbBlocked); Assert.NotNull(r.Heartbeat);
            Assert.Equal(ActivationState.Activated, ActivationPolicy.Online(r, null, "2.12.1", r.Heartbeat.MinimumVersion).State);
        }

        [Theory]
        [InlineData("SUSPENDED")]
        [InlineData("REVOKED")]
        [InlineData("LOST")]
        public async Task A_USB_that_is_no_longer_active_is_stopped_by_that_one_answer(string status)
        {
            var hub = new Hub { Heartbeat = r => Json(HttpStatusCode.OK, "{\"registration_id\":\"BBT-USB-0001\",\"generation\":1,\"status\":\"" + status + "\"}") };
            var r = await new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(hub)).CheckAsync(new UsbRecordStore(_dir), "2.12.1");
            Assert.True(r.UsbBlocked);
            var d = ActivationPolicy.Online(r, null, "2.12.1", "");
            Assert.Equal(ActivationState.UsbBlocked, d.State);
            Assert.False(d.MayWork); Assert.False(d.Unconfirmed);
            Assert.Single(hub.Paths);
        }

        [Fact]
        public async Task A_refused_credential_and_a_revoked_computer_are_told_apart_and_both_stop_the_work()
        {
            var refused = new Hub { Heartbeat = r => Json(HttpStatusCode.Unauthorized, "{\"error\":\"INVALID_KEY\",\"message\":\"This USB's credential is not valid.\"}") };
            var a = await new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(refused)).CheckAsync(new UsbRecordStore(_dir), "2.12.1");
            Assert.Equal(ActivationState.UsbBlocked, ActivationPolicy.Online(a, null, "2.12.1", "").State);

            var revoked = new Hub { Heartbeat = r => Json(HttpStatusCode.Forbidden, "{\"error\":\"COMPUTER_REVOKED\",\"message\":\"This computer was revoked.\"}") };
            var b = await new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(revoked)).CheckAsync(new UsbRecordStore(_dir), "2.12.1");
            Assert.Equal(ActivationState.ComputerRevoked, ActivationPolicy.Online(b, null, "2.12.1", "").State);
        }

        [Fact]
        public async Task When_the_Hub_cannot_be_reached_nothing_is_called_confirmed()
        {
            var down = new Hub { Heartbeat = r => throw new HttpRequestException("No connection could be made") };
            var r = await new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(down)).CheckAsync(new UsbRecordStore(_dir), "2.12.1");
            Assert.False(r.Reachable); Assert.Null(r.Heartbeat);
            Assert.Null(ActivationPolicy.Online(r, null, "2.12.1", ""));   // the offline rule decides, and says "Offline"
            var offline = ActivationPolicy.Offline(Confirmed(Now.AddHours(-1)), "pc-a", "AAAA-1111", Now, "2.12.1");
            Assert.Equal(ActivationState.OfflineAllowed, offline.State);
            Assert.StartsWith("Offline", offline.Message);
        }

        [Fact]
        public async Task A_sync_pass_hands_over_the_Hubs_answer_before_it_does_anything_else()
        {
            var hub = new Hub();
            var seenAtAnswer = new List<string>();
            int calls = 0;
            var client = new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(hub));
            var r = await client.SyncAsync(new UsbRecordStore(_dir), "2.12.1", runCleanup: false, checkUpdates: true,
                afterHeartbeat: x => { calls++; lock (hub.Paths) seenAtAnswer.AddRange(hub.Paths); Assert.NotNull(x.Heartbeat); });
            Assert.Equal(1, calls);
            Assert.Equal(new[] { "/v2/usb/heartbeat" }, seenAtAnswer.ToArray());
            Assert.True(hub.Paths.Count > 1);                             // the rest of the pass followed
            Assert.NotNull(r.Heartbeat);

            // A USB that is not active: the pass stops there and the early hand-over is not used for it.
            var blocked = new Hub { Heartbeat = q => Json(HttpStatusCode.OK, "{\"registration_id\":\"BBT-USB-0001\",\"generation\":1,\"status\":\"SUSPENDED\"}") };
            calls = 0;
            var b = await new PlatformSyncClient("https://hub.test", "0123456789abcdef0123456789", new HttpClient(blocked)).SyncAsync(new UsbRecordStore(_dir), "2.12.1", afterHeartbeat: x => calls++);
            Assert.Equal(0, calls); Assert.True(b.UsbBlocked); Assert.Single(blocked.Paths);
        }

        // ------------------------------------------------------------------ 2.12.1: "Allow ITMS submission" per USB

        private static ItmsAuthorization FromHub(string json) => ItmsAuthorization.FromHub((IDictionary<string, object>)CanonicalJson.Parse(json), DateTime.UtcNow);

        [Fact]
        public void A_USB_without_ITMS_submission_says_so_in_these_words_and_is_never_ready_to_send()
        {
            var off = FromHub("{\"allowed\":false,\"reason\":\"NOT_PERMITTED\",\"message\":\"ITMS submission is not enabled for this USB. A Super Admin can enable it on the USB's page in the Inspection Hub.\",\"permission\":\"NOT_AUTHORISED\",\"status\":\"NOT_AUTHORISED\"}");
            Assert.True(off.SubmissionNotEnabled);
            Assert.Equal("ITMS submission is not enabled for this USB.", off.Describe(DateTime.UtcNow));
            Assert.Equal(ItmsGate.NotPermitted, off.Check(DateTime.UtcNow));
            Assert.Equal("None", off.DestinationText); Assert.Equal("Disabled", off.PermissionText);
            Assert.False(off.HasCredential);

            // The answer of a 2.12.0 Hub (other words, same code) reads the same on the Laptop Tool.
            var older = FromHub("{\"allowed\":false,\"reason\":\"NOT_PERMITTED\",\"message\":\"No ITMS website is assigned to this USB. A Super Admin can assign one on the USB's page in the Inspection Hub.\"}");
            Assert.True(older.SubmissionNotEnabled);
            Assert.Equal("ITMS submission is not enabled for this USB.", older.Describe(DateTime.UtcNow));
        }

        [Fact]
        public void A_USB_that_is_allowed_but_cannot_send_now_or_has_not_been_confirmed_is_not_called_disabled()
        {
            Assert.False(ItmsAuthorization.Unknown().SubmissionNotEnabled);                       // nothing heard yet: not a decision
            Assert.False(FromHub("{\"allowed\":false,\"reason\":\"INTEGRATION_DISABLED\",\"message\":\"Switched off.\"}").SubmissionNotEnabled);
            Assert.False(FromHub("{\"allowed\":false,\"reason\":\"USB_NOT_ACTIVE\",\"message\":\"Not active.\"}").SubmissionNotEnabled);
            Assert.False(FromHub("{\"allowed\":true,\"profile\":\"p\",\"profile_name\":\"House Test\",\"environment\":\"test\"}").SubmissionNotEnabled);
        }

        [Fact]
        public async Task When_the_permission_is_taken_away_a_laptop_already_waiting_on_the_USB_is_kept_and_not_sent()
        {
            var itms = new Itms();
            var box = new ItmsOutbox(Path.Combine(_dir, "itms-outbox"));
            var allowed = FromHub("{\"allowed\":true,\"profile\":\"house\",\"profile_name\":\"House Test\",\"environment\":\"test\",\"sha256\":\"aa\"}")
                .WithCredential((IDictionary<string, object>)CanonicalJson.Parse("{\"base_url\":\"https://house.example.test\",\"api_key\":\"test-only-house-key-0123456789aaaa\",\"environment\":\"test\",\"profile\":\"house\",\"profile_name\":\"House Test\"}"));
            var entry = box.Enqueue(Guid.NewGuid().ToString("D"), "laptop-q", "TEST-SN-Q", "Test laptop", "{\"a\":1}", "2.12.1", allowed);
            Assert.True(entry.IsPending);

            var off = FromHub("{\"allowed\":false,\"reason\":\"NOT_PERMITTED\",\"message\":\"ITMS submission is not enabled for this USB.\"}");
            var sender = new DirectItmsSender(box, itms, line => { });
            var after = await sender.SendAsync(entry, off);
            Assert.Empty(itms.Seen);                                  // nothing left the computer
            Assert.True(after.IsPending);                             // and the laptop is still on the USB
            Assert.Contains(box.All(), e => e.RequestId == entry.RequestId);
        }

        // ------------------------------------------------------------------ sending to ITMS over a shared connection

        private sealed class Itms : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Seen = new List<HttpRequestMessage>();
            public TimeSpan Delay = TimeSpan.Zero;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                lock (Seen) Seen.Add(request);
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
                return Json(HttpStatusCode.Created, "{\"success\":true,\"request_no\":7,\"status\":\"received\"}");
            }
        }

        [Fact]
        public async Task The_key_travels_in_each_request_only_and_two_websites_never_see_each_others_key()
        {
            var itms = new Itms();
            var house = new HttpItmsConnector(() => "https://house.example.test", () => "test-only-house-key-0123456789aaaa", itms);
            var own = new HttpItmsConnector(() => "https://own.example.test", () => "test-only-own-key-0123456789bbbbbb", itms) { AuthType = "BEARER" };
            Assert.Equal(ItmsSendOutcome.Received, (await house.SendJsonAsync("11111111-1111-1111-1111-111111111111", "{\"a\":1}", "2.12.1")).Outcome);
            Assert.Equal(ItmsSendOutcome.Received, (await own.SendJsonAsync("22222222-2222-2222-2222-222222222222", "{\"a\":2}", "2.12.1")).Outcome);
            Assert.Equal(ItmsSendOutcome.Received, (await house.SendJsonAsync("33333333-3333-3333-3333-333333333333", "{\"a\":3}", "2.12.1")).Outcome);

            Assert.Equal(3, itms.Seen.Count);
            Assert.Equal("test-only-house-key-0123456789aaaa", itms.Seen[0].Headers.GetValues("x-itms-api-key").Single());
            Assert.False(itms.Seen[0].Headers.Contains("Authorization"));
            Assert.Equal("Bearer test-only-own-key-0123456789bbbbbb", itms.Seen[1].Headers.GetValues("Authorization").Single());
            Assert.False(itms.Seen[1].Headers.Contains("x-itms-api-key"));          // nothing is left over from the request before
            Assert.Equal("test-only-house-key-0123456789aaaa", itms.Seen[2].Headers.GetValues("x-itms-api-key").Single());
            Assert.False(itms.Seen[2].Headers.Contains("Authorization"));
            Assert.All(itms.Seen, r => Assert.NotEqual(true, r.Headers.ExpectContinue));   // the body goes with the request, no extra round trip
            Assert.All(itms.Seen, r => Assert.Equal("/api/devices/requests", r.RequestUri.AbsolutePath));
        }

        [Fact]
        public async Task A_website_that_does_not_answer_in_time_is_a_timeout_that_is_tried_again_never_a_success()
        {
            var itms = new Itms { Delay = TimeSpan.FromSeconds(30) };
            var c = new HttpItmsConnector(() => "https://house.example.test", () => "test-only-house-key-0123456789aaaa", itms) { TimeoutSeconds = 3 };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = await c.SendJsonAsync("11111111-1111-1111-1111-111111111111", "{\"a\":1}", "2.12.1");
            Assert.NotEqual(ItmsSendOutcome.Received, r.Outcome);
            Assert.Equal("TIMEOUT", r.ServerCode);
            Assert.True(r.IsRetryable);
            Assert.InRange(sw.Elapsed.TotalSeconds, 2, 12);
        }
    }
}
