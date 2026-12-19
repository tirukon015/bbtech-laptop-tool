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
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.5.0: the Hub's API profile decides where a USB sends and how the key is presented. A request stays with the
    /// environment it was first sent to. Every address and key here is a made-up test value.
    /// </summary>
    public sealed class DirectItmsEnvironmentTests : IDisposable
    {
        private const string StagingKey = "test-only-staging-key-0123456789", ProductionKey = "test-only-production-key-98765";
        private const string Payload = "{\"schema_version\":\"1.0\",\"device\":{\"serial_number\":\"TEST-SN-9\"}}";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bbtech-itms-env-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 19, 8, 0, 0, DateTimeKind.Utc);
        public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

        private ItmsOutbox Outbox() => new ItmsOutbox(_root, () => _now);

        private ItmsAuthorization Auth(string profile, string environment, string url, string key, params (string, object)[] more)
        {
            var credential = new Dictionary<string, object> { ["base_url"] = url, ["api_key"] = key, ["environment"] = environment, ["profile"] = profile, ["profile_name"] = profile };
            foreach (var m in more) credential[m.Item1] = m.Item2;
            return ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = new string('b', 64), ["valid_hours"] = 24L, ["environment"] = environment, ["profile"] = profile }, _now)
                .WithCredential(credential);
        }

        private ItmsAuthorization Staging(params (string, object)[] more) => Auth("itms-staging", "staging", "https://staging-itms.example.test", StagingKey, more);
        private ItmsAuthorization Production() => Auth("itms-production", "production", "https://itms.example.test", ProductionKey);

        private sealed class Stub : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Seen = new List<HttpRequestMessage>();
            public HttpStatusCode Status = HttpStatusCode.Created;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Seen.Add(request);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Status == HttpStatusCode.Created ? "{\"success\":true,\"request_no\":7,\"status\":\"received\"}" : "{}") });
            }
        }

        [Fact]
        public void The_Hubs_profile_is_read_with_safe_defaults()
        {
            var plain = Auth("p", "staging", "https://staging-itms.example.test", StagingKey);
            Assert.Equal("API_KEY", plain.AuthType); Assert.Equal("x-itms-api-key", plain.AuthHeader); Assert.Equal(15, plain.TimeoutSeconds);
            Assert.Equal("p", plain.Profile); Assert.Equal("staging", plain.Environment);

            var set = Staging(("auth_type", "bearer"), ("timeout_seconds", 40L), ("auth_user", "svc"));
            Assert.Equal("BEARER", set.AuthType); Assert.Equal(40, set.TimeoutSeconds); Assert.Equal("svc", set.AuthUser);

            // Nonsense from a damaged reply never becomes a header or an endless wait.
            var odd = Staging(("auth_type", "MAGIC"), ("auth_header", "x bad\r\nheader"), ("timeout_seconds", 99999L));
            Assert.Equal("API_KEY", odd.AuthType); Assert.Equal("x-itms-api-key", odd.AuthHeader); Assert.Equal(120, odd.TimeoutSeconds);
            Assert.Equal(3, Staging(("timeout_seconds", 0L)).TimeoutSeconds);

            // The heartbeat alone names the environment; the details survive while the fingerprint is the same.
            var beat = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["sha256"] = new string('b', 64), ["valid_hours"] = 24L, ["environment"] = "staging", ["profile"] = "itms-staging" }, _now);
            Assert.Equal("staging", beat.Environment); Assert.False(beat.HasCredential);
            var kept = beat.KeepingCredentialOf(set);
            Assert.True(kept.HasCredential); Assert.Equal("BEARER", kept.AuthType); Assert.Equal(40, kept.TimeoutSeconds); Assert.Equal("itms-staging", kept.Profile);
            Assert.DoesNotContain(StagingKey, set.ToString());
        }

        [Fact]
        public async Task The_key_is_presented_the_way_the_profile_says()
        {
            var http = new Stub();
            var sender = new DirectItmsSender(Outbox(), http, null, () => _now);
            string Id() => Guid.NewGuid().ToString("D");

            await sender.SendAsync(Outbox().Enqueue(Id(), "k1", "S1", "Test", Payload, "2.5.0"), Staging());
            Assert.Equal(StagingKey, http.Seen.Last().Headers.GetValues("x-itms-api-key").Single());

            await sender.SendAsync(Outbox().Enqueue(Id(), "k2", "S2", "Test", Payload, "2.5.0"), Staging(("auth_type", "API_KEY"), ("auth_header", "x-custom-key")));
            Assert.Equal(StagingKey, http.Seen.Last().Headers.GetValues("x-custom-key").Single()); Assert.False(http.Seen.Last().Headers.Contains("x-itms-api-key"));

            await sender.SendAsync(Outbox().Enqueue(Id(), "k3", "S3", "Test", Payload, "2.5.0"), Staging(("auth_type", "BEARER")));
            Assert.Equal("Bearer " + StagingKey, http.Seen.Last().Headers.GetValues("Authorization").Single());

            await sender.SendAsync(Outbox().Enqueue(Id(), "k4", "S4", "Test", Payload, "2.5.0"), Staging(("auth_type", "BASIC"), ("auth_user", "svc")));
            Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("svc:" + StagingKey)), http.Seen.Last().Headers.GetValues("Authorization").Single());
            Assert.All(http.Seen, r => Assert.Equal("https://staging-itms.example.test/api/devices/requests", r.RequestUri.ToString()));
        }

        [Fact]
        public async Task A_request_stays_with_the_environment_it_was_first_sent_to()
        {
            var http = new Stub { Status = HttpStatusCode.ServiceUnavailable };
            var sender = new DirectItmsSender(Outbox(), http, null, () => _now);
            string id = Guid.NewGuid().ToString("D");
            var entry = Outbox().Enqueue(id, "laptop-1", "TEST-SN-9", "Test laptop", Payload, "2.5.0");
            Assert.Equal("", entry.Environment);

            // First attempt: staging, and staging is down. The request is now a staging request, also after a restart.
            entry = await sender.SendAsync(entry, Staging());
            Assert.True(entry.IsPending); Assert.Equal(1, entry.Attempts);
            Assert.Equal("staging", Outbox().Find(id).Environment); Assert.Equal("itms-staging", Outbox().Find(id).Profile);

            // The administrator moves the USB to production. The waiting staging request is NOT sent there.
            _now = _now.AddHours(1);
            http.Status = HttpStatusCode.Created;
            int before = http.Seen.Count;
            entry = await sender.SendAsync(Outbox().Find(id), Production());
            Assert.Equal(before, http.Seen.Count);                                    // nothing left the laptop
            Assert.True(entry.IsPending); Assert.Equal("ENVIRONMENT_CHANGED", entry.LastCategory);
            Assert.Contains("staging", entry.LastMessage); Assert.Contains("production", entry.LastMessage);
            Assert.DoesNotContain(http.Seen, r => r.RequestUri.Host == "itms.example.test");
            Assert.Equal("staging", Outbox().Find(id).Environment);

            // Back on staging it goes out, to staging, with the staging key and the same request id.
            entry = await sender.SendAsync(Outbox().Find(id), Staging());
            Assert.Equal(ItmsOutboxState.Received, entry.State);
            Assert.Equal("staging-itms.example.test", http.Seen.Last().RequestUri.Host);
            Assert.Equal(StagingKey, http.Seen.Last().Headers.GetValues("x-itms-api-key").Single());
            Assert.Equal("staging", entry.Environment);
        }

        [Fact]
        public async Task A_request_never_tried_takes_the_environment_of_the_moment_it_is_sent()
        {
            var http = new Stub();
            var sender = new DirectItmsSender(Outbox(), http, null, () => _now);
            string id = Guid.NewGuid().ToString("D");
            // Saved while offline (no permission known), so it belongs to no environment yet.
            var held = await sender.SendAsync(Outbox().Enqueue(id, "laptop-2", "TEST-SN-10", "Test laptop", Payload, "2.5.0"), ItmsAuthorization.Unknown());
            Assert.True(held.IsPending); Assert.Equal(0, held.Attempts); Assert.Equal("", held.Environment); Assert.Empty(http.Seen);

            var sent = await sender.SendAsync(Outbox().Find(id), Production());
            Assert.Equal(ItmsOutboxState.Received, sent.State); Assert.Equal("production", sent.Environment); Assert.Equal("itms-production", sent.Profile);
            Assert.Equal(ProductionKey, http.Seen.Single().Headers.GetValues("x-itms-api-key").Single());
        }

        [Fact]
        public async Task A_waiting_request_written_by_2_4_is_still_read_and_sent()
        {
            // The file format of 2.4 has no profile or environment.
            string id = Guid.NewGuid().ToString("D");
            var old = Outbox().Enqueue(id, "laptop-3", "TEST-SN-11", "Test laptop", Payload, "2.4.3");
            old.Attempts = 2; old.LastCategory = "FAILED"; Outbox().Save(old);
            string file = Path.Combine(_root, ItmsOutbox.Folder, id + ".json");
            string text = File.ReadAllText(file);
            Assert.Contains("\"environment\":\"\"", text);
            File.WriteAllText(file, text.Replace(",\"environment\":\"\"", "").Replace("\"environment\":\"\",", "").Replace(",\"profile\":\"\"", "").Replace("\"profile\":\"\",", ""));
            Assert.DoesNotContain("environment", File.ReadAllText(file));

            var read = Outbox().Find(id);
            Assert.NotNull(read); Assert.Equal(2, read.Attempts); Assert.Equal("", read.Environment);
            var http = new Stub();
            var sent = await new DirectItmsSender(Outbox(), http, null, () => _now).SendAsync(read, Staging());
            Assert.Equal(ItmsOutboxState.Received, sent.State); Assert.Equal("staging", sent.Environment);
        }
    }
}
