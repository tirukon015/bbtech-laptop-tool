using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Integration;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>2.4.0: direct sending to ITMS under the Hub's separate permission. Every key and address here is a made-up test value.</summary>
    public sealed class DirectItmsTests : IDisposable
    {
        private const string Key = "test-only-key-0123456789";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bbtech-itms-outbox-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
        public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

        private ItmsOutbox Outbox() => new ItmsOutbox(_root, () => _now);

        private ItmsAuthorization Allowed(int hours = 24, string url = "https://itms.example.test") =>
            ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = new string('a', 64), ["valid_hours"] = (long)hours }, _now)
                .WithCredential(new Dictionary<string, object> { ["base_url"] = url, ["api_key"] = Key, ["environment"] = "test" });

        private sealed class Stub : HttpMessageHandler
        {
            public readonly List<(string Key, string Body, string Url)> Seen = new List<(string, string, string)>();
            public Func<HttpResponseMessage> Answer = () => new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{\"success\":true,\"request_no\":41,\"status\":\"received\"}") };
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Seen.Add((request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null, await request.Content.ReadAsStringAsync(), request.RequestUri.ToString()));
                return Answer();
            }
        }

        private static string NewId() => Guid.NewGuid().ToString("D");
        private const string Payload = "{\"schema_version\":\"1.0\",\"device\":{\"serial_number\":\"TEST-SN-1\"}}";

        [Fact]
        public void Permission_is_unknown_until_the_Hub_answers_and_expires_after_the_allowed_hours()
        {
            Assert.Equal(ItmsGate.NotConfirmed, ItmsAuthorization.Unknown().Check(_now));
            var denied = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = false, ["reason"] = "NOT_PERMITTED", ["message"] = "This USB is not allowed to send to ITMS." }, _now);
            Assert.Equal(ItmsGate.NotPermitted, denied.Check(_now));
            Assert.Equal("ITMS submission is not enabled for this USB.", denied.Describe(_now));   // 2.12.1: these words

            var a = Allowed(24);
            Assert.Equal(ItmsGate.Ready, a.Check(_now.AddHours(23.9)));
            Assert.Equal(ItmsGate.Expired, a.Check(_now.AddHours(24.1)));
            Assert.Equal(ItmsGate.Ready, a.Check(_now.AddMinutes(-4)));           // ordinary clock drift
            Assert.Equal(ItmsGate.ClockChanged, a.Check(_now.AddHours(-2)));     // the clock was moved back: age cannot be trusted
            Assert.Equal(ItmsGate.NoCredential, ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = "x" }, _now).Check(_now));
        }

        [Fact]
        public void A_new_answer_keeps_the_key_only_while_the_fingerprint_is_the_same_and_never_prints_it()
        {
            var first = Allowed();
            var same = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = new string('a', 64) }, _now).KeepingCredentialOf(first);
            Assert.True(same.HasCredential);
            var rotated = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = new string('b', 64) }, _now).KeepingCredentialOf(first);
            Assert.False(rotated.HasCredential);
            var revoked = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = false, ["reason"] = "NOT_PERMITTED" }, _now).KeepingCredentialOf(first);
            Assert.False(revoked.HasCredential); Assert.Equal("", revoked.ApiKey);
            Assert.DoesNotContain(Key, first.ToString()); Assert.DoesNotContain(Key, first.Describe(_now));
        }

        [Fact]
        public async Task A_permitted_laptop_is_sent_once_directly_and_the_outbox_never_holds_the_key()
        {
            var box = Outbox(); var stub = new Stub(); var log = new List<string>();
            var e = box.Enqueue(NewId(), "sn:TEST-SN-1", "TEST-SN-1", "Lenovo ThinkPad T14", Payload, "2.4.0");
            Assert.Same(null, box.Find(NewId()));
            e = await new DirectItmsSender(box, stub, log.Add, () => _now).SendAsync(e, Allowed());
            Assert.Equal(ItmsOutboxState.Received, e.State); Assert.Equal("Request #41", e.Receipt);
            Assert.Single(stub.Seen); Assert.Equal(Key, stub.Seen[0].Key); Assert.Equal(Payload, stub.Seen[0].Body);
            Assert.Equal("https://itms.example.test/api/devices/requests", stub.Seen[0].Url);

            // Sending the same request again does nothing: it is already confirmed.
            await new DirectItmsSender(box, stub, log.Add, () => _now).SendAsync(box.Find(e.RequestId), Allowed());
            Assert.Single(stub.Seen);
            // The same laptop detected again finds its proof of receipt.
            Assert.Equal(e.RequestId, box.FindForLaptop("sn:TEST-SN-1").RequestId);
            Assert.Equal("RECEIVED", ItmsOutbox.HubOutcome(box.Find(e.RequestId)));

            foreach (string f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) Assert.DoesNotContain(Key, File.ReadAllText(f));
            Assert.All(log, line => Assert.DoesNotContain(Key, line));
            Assert.All(log, line => Assert.DoesNotContain("request_no", line));   // no answer text in the log
        }

        [Theory]
        [InlineData(false, "NOT_PERMITTED")]
        [InlineData(true, "EXPIRED")]
        public async Task Without_a_valid_permission_nothing_is_sent_and_the_laptop_stays_waiting(bool allowed, string expect)
        {
            var box = Outbox(); var stub = new Stub();
            var e = box.Enqueue(NewId(), "sn:X", "X", "Test", Payload, "2.4.0");
            var auth = allowed ? Allowed(24) : ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = false, ["reason"] = "NOT_PERMITTED" }, _now);
            _now = _now.AddHours(30);   // the permission was confirmed 30 hours ago
            e = await new DirectItmsSender(box, stub, null, () => _now).SendAsync(e, auth);
            Assert.Empty(stub.Seen);
            Assert.True(e.IsPending); Assert.Equal(0, e.Attempts);
            Assert.Equal("NOT_AUTHORIZED_" + (allowed ? "EXPIRED" : "NOTPERMITTED"), e.LastCategory);
            Assert.Contains(expect == "EXPIRED" ? "Connect to the internet" : "ITMS submission is not enabled for this USB.", e.LastMessage);
            Assert.Equal(1, box.PendingCount);   // kept, not lost
            Assert.Equal("PENDING", ItmsOutbox.HubOutcome(e));
        }

        [Fact]
        public async Task A_failure_backs_off_and_the_retry_uses_the_same_request_and_the_same_text()
        {
            var box = Outbox(); var stub = new Stub { Answer = () => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") } };
            string id = NewId();
            var e = box.Enqueue(id, "sn:R", "R", "Test", Payload, "2.4.0");
            var sender = new DirectItmsSender(box, stub, null, () => _now);
            e = await sender.SendAsync(e, Allowed());
            Assert.True(e.IsPending); Assert.Equal(1, e.Attempts); Assert.False(e.Due(_now)); Assert.True(e.Due(_now.AddMinutes(1.1)));
            e = await sender.SendAsync(e, Allowed());
            Assert.False(e.Due(_now.AddMinutes(1.9))); Assert.True(e.Due(_now.AddMinutes(2.1)));
            Assert.Equal(TimeSpan.FromMinutes(30), ItmsOutbox.Backoff(20));

            // A later Detect of the same laptop with a different text still continues the first request.
            var again = box.Enqueue(id, "sn:R", "R", "Test", Payload.Replace("TEST-SN-1", "CHANGED"), "2.4.0");
            Assert.Equal(Payload, again.PayloadJson);
            stub.Answer = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"status\":\"already_received\",\"request_no\":7}") };
            e = await sender.SendAsync(box.Find(id), Allowed());
            Assert.Equal(ItmsOutboxState.Received, e.State); Assert.Equal("ALREADY_RECEIVED", ItmsOutbox.HubOutcome(e));
            Assert.Equal(3, stub.Seen.Count); Assert.All(stub.Seen, s => Assert.Equal(Payload, s.Body));
        }

        [Fact]
        public async Task A_refused_key_and_a_refused_payload_are_reported_honestly()
        {
            var box = Outbox(); var stub = new Stub { Answer = () => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"code\":\"UNAUTHORIZED\"}") } };
            var sender = new DirectItmsSender(box, stub, null, () => _now);
            var e = await sender.SendAsync(box.Enqueue(NewId(), "sn:U", "U", "Test", Payload, "2.4.0"), Allowed());
            Assert.True(e.IsPending); Assert.Equal("UNAUTHORIZED", ItmsOutbox.HubOutcome(e)); Assert.Contains("contact the system administrator", e.LastMessage);
            Assert.False(e.Due(_now.AddMinutes(29))); Assert.True(e.Due(_now.AddMinutes(31)));

            stub.Answer = () => new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{\"error\":\"No valid hardware identity found.\",\"code\":\"VALIDATION_ERROR\"}") };
            var r = await sender.SendAsync(box.Enqueue(NewId(), "sn:V", "V", "Test", Payload, "2.4.0"), Allowed());
            Assert.Equal(ItmsOutboxState.Rejected, r.State); Assert.False(r.Due(_now.AddDays(1))); Assert.Equal("REJECTED", ItmsOutbox.HubOutcome(r));
        }

        [Fact]
        public async Task An_address_without_HTTPS_is_never_used()
        {
            var box = Outbox(); var stub = new Stub();
            var e = await new DirectItmsSender(box, stub, null, () => _now).SendAsync(box.Enqueue(NewId(), "sn:H", "H", "Test", Payload, "2.4.0"), Allowed(24, "http://itms.example.test"));
            Assert.Empty(stub.Seen); Assert.True(e.IsPending); Assert.Equal("INSECURE_ADDRESS", e.LastCategory);
            Assert.Null(HttpItmsConnector.AddressProblem("https://itms.example.test"));
            Assert.Null(HttpItmsConnector.AddressProblem("http://localhost:8000"));
            Assert.NotNull(HttpItmsConnector.AddressProblem("ftp://itms.example.test"));
        }

        [Fact]
        public void A_changed_outbox_file_is_set_aside_and_old_proofs_are_cleaned_but_waiting_laptops_never_are()
        {
            var box = Outbox();
            var waiting = box.Enqueue(NewId(), "sn:W", "W", "Test", Payload, "2.4.0");
            var tampered = box.Enqueue(NewId(), "sn:T", "T", "Test", Payload, "2.4.0");
            string file = Path.Combine(box.Dir, tampered.RequestId + ".json");
            File.WriteAllText(file, File.ReadAllText(file).Replace("TEST-SN-1", "OTHER-SN"));
            Assert.Single(box.All()); Assert.True(File.Exists(file + ".damaged"));

            var done = box.Enqueue(NewId(), "sn:D", "D", "Test", Payload, "2.4.0");
            done.State = ItmsOutboxState.Received; done.ReceivedUtc = _now; done.Reported = true; box.Save(done);
            _now = _now.AddDays(ItmsOutbox.KeepReceivedDays + 1);
            Assert.Equal(1, box.Cleanup());
            Assert.Equal(waiting.RequestId, Assert.Single(box.All()).RequestId);
        }
    }
}
