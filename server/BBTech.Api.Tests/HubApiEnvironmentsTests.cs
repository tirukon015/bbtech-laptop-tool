using System.Net;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.5.0: several independent ITMS connections, each with its own environment, the environment recorded with every
/// sending, and one way of sending to ITMS. 2.12.0: each USB sends to exactly one connection, its own, assigned by a
/// Super Admin; there is no default connection and no group profile, and the pages are API Connections.
/// Every address and secret here is a made-up test value.
/// </summary>
[Collection("itms-integration")]
public sealed class HubApiEnvironmentsTests : IClassFixture<ApiFixture>
{
    private const string StagingKey = "test-only-staging-key-0123456789", ProductionKey = "test-only-production-key-9876543", CloudKey = "test-only-cloud-token-abcdefghij";
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public HubApiEnvironmentsTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };
    private static readonly IntegrationStore.ProfileEdit Keep = new(null, null, null, null, null, null, null);

    /// <summary>A ready ITMS connection (address, key, a test that succeeded, switched on); returns its code.</summary>
    private async Task<string> Profile(string name, string environment, string url, string key)
    {
        await using var c = await _f.Db.OpenAsync();
        var made = await IntegrationStore.CreateAsync(c, name, "ITMS", environment, Boss);
        Assert.Equal(200, made.Status);
        string code = (string)made.Body["code"];
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, url, environment, false, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, code, new HttpClient(new Recorder { Answer = (HttpStatusCode)422 }), Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return code;
    }

    /// <summary>A new USB that sends to the given connection: having one is its whole permission to send.</summary>
    private async Task<(string Id, string Key, HttpClient Http)> Permitted(string label, string profile)
    {
        var usb = await _f.NewUsb(label);
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, profile, Boss)).Status);
        return usb;
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public HttpStatusCode Answer = HttpStatusCode.OK; public HttpRequestMessage Seen; public string Body = "{}";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            return Task.FromResult(new HttpResponseMessage(Answer) { Content = new StringContent(Body) });
        }
    }

    [Fact]
    public async Task Profiles_AreCreatedSwitchedOff_Validated_Audited_AndOnlyByASuperAdmin()
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(403, (await IntegrationStore.CreateAsync(c, "Nope", "ITMS", "staging", PlainAdmin)).Status);
        Assert.Equal(400, (await IntegrationStore.CreateAsync(c, "x", "ITMS", "staging", Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.CreateAsync(c, "Bad kind", "FTP", "staging", Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.CreateAsync(c, "Bad environment", "ITMS", "live", Boss)).Status);

        var made = await IntegrationStore.CreateAsync(c, "Create Test ITMS", "ITMS", "staging", Boss);
        string code = (string)made.Body["code"];
        Assert.Equal("create-test-itms", code);
        Assert.Equal(409, (await IntegrationStore.CreateAsync(c, "create test itms", "ITMS", "staging", Boss)).Status);          // same name
        Assert.Equal("profile-new", (await IntegrationStore.CreateAsync(c, "New", "OTHER", "custom", Boss)).Body["code"]);        // never the name of a page
        var row = await IntegrationStore.FindAsync(c, code);
        Assert.Equal(false, row["enabled"]); Assert.Equal("NOT_SET", row["credential"]); Assert.DoesNotContain("secret", row.Keys);

        // Enabling needs an address, a credential and a test that succeeded; the further fields are validated.
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "", "staging", true, Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, StagingKey, Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { Timeout = "2" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { AuthType = "NONE" })).Status);   // ITMS always needs one
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { AuthHeader = "Cookie" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { AuthType = "BASIC", AuthUser = "" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { ApiVersion = "one point oh!" })).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss, Keep with { Timeout = "40", ApiVersion = "1.0", Name = "Create Test ITMS 2" })).Status);
        row = await IntegrationStore.FindAsync(c, code);
        Assert.Equal(40L, row["timeout_seconds"]); Assert.Equal("1.0", row["api_version"]); Assert.Equal("Create Test ITMS 2", row["name"]); Assert.Equal(false, row["enabled"]);
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.Equal(403, (await IntegrationStore.TestAsync(c, code, new HttpClient(new Recorder { Answer = (HttpStatusCode)422 }), PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, code, new HttpClient(new Recorder { Answer = (HttpStatusCode)422 }), Boss)).Status);
        Assert.Equal(403, (await IntegrationStore.SetEnabledAsync(c, code, true, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        Assert.Equal(true, (await IntegrationStore.FindAsync(c, code))["enabled"]);

        // The form of 2.4 (address, environment, state only) keeps every other value.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss)).Status);
        Assert.Equal(40L, (await IntegrationStore.FindAsync(c, code))["timeout_seconds"]);

        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_PROFILE_CREATED' AND target = @c", ("c", code)));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONFIG_CHANGED' AND target = @c", ("c", code)) >= 2);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONNECTION_ACTIVATED' AND target = @c AND actor_user_id = 'touhidul'", ("c", code)));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE old_value LIKE @k OR new_value LIKE @k OR details LIKE @k", ("k", "%" + StagingKey + "%")));
    }

    [Fact]
    public async Task OneAddress_CannotBeTwoEnvironments_SoStagingNeverPointsAtProduction()
    {
        string production = await Profile("Clash production", "production", "https://clash.example.test", ProductionKey);
        await using var c = await _f.Db.OpenAsync();
        string staging = (string)(await IntegrationStore.CreateAsync(c, "Clash staging", "ITMS", "staging", Boss)).Body["code"];
        var r = await IntegrationStore.SaveAsync(c, staging, "https://CLASH.example.test/", "staging", false, Boss);
        Assert.Equal(409, r.Status); Assert.Equal("ADDRESS_IN_OTHER_ENVIRONMENT", r.Body["error"]);
        Assert.Contains("Clash production", (string)r.Body["message"]);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, staging, "https://clash-staging.example.test", "staging", false, Boss)).Status);
        // Nor can the production profile be relabelled onto the staging address.
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, production, "https://clash-staging.example.test", "production", true, Boss)).Status);
    }

    [Fact]
    public async Task EachUsb_ReceivesOnlyItsOwnEnvironment_AndAChangeReachesItThroughTheFingerprint()
    {
        string staging = await Profile("Isolation staging", "staging", "https://staging-itms.example.test", StagingKey);
        string production = await Profile("Isolation production", "production", "https://itms.example.test", ProductionKey);
        var a = await Permitted("Bench staging", staging);
        var b = await Permitted("Bench production", production);

        var (sa, ca) = await a.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        var (sb, cb) = await b.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.OK, sa); Assert.Equal(HttpStatusCode.OK, sb);
        Assert.Equal("https://staging-itms.example.test", ca["base_url"]); Assert.Equal(StagingKey, ca["api_key"]); Assert.Equal("staging", ca["environment"]); Assert.Equal(staging, ca["profile"]);
        Assert.Equal("https://itms.example.test", cb["base_url"]); Assert.Equal(ProductionKey, cb["api_key"]); Assert.Equal("production", cb["environment"]); Assert.Equal(production, cb["profile"]);
        Assert.Equal("API_KEY", ca["auth_type"]); Assert.Equal("x-itms-api-key", ca["auth_header"]); Assert.Equal(15L, ca["timeout_seconds"]);
        Assert.DoesNotContain(ProductionKey, CanonicalJson.Write(ca));
        Assert.DoesNotContain(StagingKey, CanonicalJson.Write(cb));
        Assert.NotEqual(ca["sha256"], cb["sha256"]);

        // The heartbeat names the environment and the profile, never the address or the key.
        var (_, beat) = await a.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        var itms = (Dictionary<string, object>)beat["itms"];
        Assert.Equal("staging", itms["environment"]); Assert.Equal(staging, itms["profile"]); Assert.Equal(ca["sha256"], itms["sha256"]);
        string text = CanonicalJson.Write(beat);
        Assert.DoesNotContain(StagingKey, text); Assert.DoesNotContain("staging-itms.example.test", text);

        await using var c = await _f.Db.OpenAsync();
        // A setting changed in the Hub changes the fingerprint, so the laptop fetches the details at its next sync.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, staging, "https://staging-itms.example.test", "staging", true, Boss, Keep with { Timeout = "30" })).Status);
        var (_, again) = await a.Http.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.NotEqual(ca["sha256"], again["sha256"]);
        Assert.Equal(30L, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["timeout_seconds"]);

        // Moving the USB to the other connection: from then on it receives that one only. A Super Admin's decision, audited.
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, a.Id, production, PlainAdmin)).Status);
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, a.Id, "no-such-profile", Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, a.Id, staging, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, a.Id, production, Boss)).Status);
        Assert.Equal(ProductionKey, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        Assert.DoesNotContain(StagingKey, CanonicalJson.Write((await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PROFILE_ASSIGNED' AND actor = 'touhidul' AND detail = @p", ("r", a.Id), ("p", production + " (Isolation production, production)")));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND actor_user_id = 'touhidul' AND old_value = @o AND new_value = @p",
            ("r", a.Id), ("o", staging), ("p", production + " (Isolation production, production)")));

        // A connection switched off stops its USBs at once and cannot be given to another USB; the other environment is untouched.
        var c3 = await Permitted("Bench staging 2", staging);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, production, false, Boss)).Status);
        var (off, body) = await b.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, off); Assert.Equal("ITMS_INTEGRATION_DISABLED", body["error"]); Assert.DoesNotContain("api_key", body.Keys);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
        Assert.Equal(StagingKey, (await c3.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        var disabled = await IntegrationStore.AssignAsync(c, c3.Id, production, Boss);
        Assert.Equal(409, disabled.Status); Assert.Equal("CONNECTION_DISABLED", disabled.Body["error"]);
        Assert.Equal(staging, (await ItmsPermission.ProfileOfAsync(c, c3.Id))["code"]);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, production, true, Boss)).Status);
        Assert.Equal(ProductionKey, (await b.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
    }

    [Fact]
    public async Task ThereIsNoDefault_AUsbWithoutItsOwnItmsWebsiteNeverSends_AndArchivingNeverLosesHistory()
    {
        string first = await Profile("Default first", "staging", "https://default-first.example.test", StagingKey);
        string second = await Profile("Default second", "test", "https://default-second.example.test", ProductionKey);
        var usb = await _f.NewUsb("Has no ITMS website");
        await using var c = await _f.Db.OpenAsync();

        // Connections that are ready exist, and one is still flagged as the default of before 2.12 (the column is kept and
        // no function writes it any more, so the flag is written directly). None of that gives this USB anything.
        await _f.ExecAsync("UPDATE integrations SET is_default = (code = @c) WHERE kind = 'ITMS'", ("c", first));
        Assert.Null(await ItmsPermission.ProfileOfAsync(c, usb.Id));
        var (status, refused) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("ITMS_NOT_PERMITTED", refused["error"]); Assert.DoesNotContain("api_key", refused.Keys);
        var (_, perm) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(false, perm["allowed"]); Assert.Equal("NOT_PERMITTED", perm["reason"]); Assert.Equal("", perm["profile"]); Assert.Equal("", perm["sha256"]);
        Assert.Equal("NOT_PERMITTED", (await ItmsPermission.ReadinessAsync(c, usb.Id)).Reason);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_CREDENTIAL_DELIVERED'", ("r", usb.Id)));

        // Archive: not one in use; the row and its audit stay, the credential does not.
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, first, Boss)).Status);
        Assert.Equal(first, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["profile"]);
        Assert.Equal("IN_USE", (await IntegrationStore.ArchiveAsync(c, first, Boss)).Body["error"]);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
        Assert.Equal(403, (await IntegrationStore.ArchiveAsync(c, first, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, first, Boss)).Status);
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT secret || secret_hint FROM integrations WHERE code = @c", ("c", first)));
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", first)));
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, first, Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, first, "https://default-first.example.test", "staging", false, Boss)).Status);
        Assert.Equal(404, (await IntegrationStore.RotateAsync(c, first, StagingKey, Boss)).Status);
        Assert.DoesNotContain(await IntegrationStore.ListAsync(c), r => (string)r["code"] == first);
        Assert.Contains(await IntegrationStore.ListAsync(c, true), r => (string)r["code"] == first);
        Assert.DoesNotContain(await ItmsConnections.AvailableAsync(c), r => (string)r["code"] == first);
        Assert.Contains(await ItmsConnections.AvailableAsync(c), r => (string)r["code"] == second);
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE target = @c", ("c", first)) >= 3);
        // The connection that was removed leaves the USB with nothing: no other connection takes its place.
        Assert.Equal("NOT_PERMITTED", (await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["reason"]);
    }

    [Fact]
    public async Task EverySending_RecordsTheEnvironmentThatReceivedIt()
    {
        string staging = await Profile("Record staging", "staging", "https://record-staging.example.test", StagingKey);
        string production = await Profile("Record production", "production", "https://record-production.example.test", ProductionKey);
        var usb = await Permitted("Records environment", staging);
        string named = Guid.NewGuid().ToString(), unnamed = Guid.NewGuid().ToString();

        // 2.5 names the profile it sent to; an older program does not, and the USB's profile at that moment is recorded.
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", named), ("outcome", "RECEIVED"), ("serial_number", "ENV-SN-1"), ("profile", staging)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", unnamed), ("outcome", "FAILED"), ("error_category", "TIMEOUT"), ("serial_number", "ENV-SN-2")))).Status);
        Assert.Equal(staging + "/staging", await _f.ScalarAsync<string>("SELECT integration_code || '/' || environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(named))));
        Assert.Equal(staging + "/staging", await _f.ScalarAsync<string>("SELECT integration_code || '/' || environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(unnamed))));
        Assert.True(await _f.ScalarAsync<bool>("SELECT last_sync_at IS NOT NULL AND last_ok_at IS NOT NULL AND last_error = 'TIMEOUT' FROM integrations WHERE code = @c", ("c", staging)));
        Assert.True(await _f.ScalarAsync<bool>("SELECT last_sync_at IS NULL FROM integrations WHERE code = @c", ("c", production)));

        // The USB moves to production: what it sent to staging stays recorded as staging, also when it reports again.
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, production, Boss)).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", unnamed), ("outcome", "RECEIVED"), ("serial_number", "ENV-SN-2")))).Status);
        Assert.Equal("staging", await _f.ScalarAsync<string>("SELECT environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(unnamed))));
        // The same laptop confirmed twice in one environment (here by a second USB) is pointed out; in another environment it is not.
        var second = await Permitted("Records environment 2", staging);
        Assert.Equal(HttpStatusCode.OK, (await second.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", Guid.NewGuid().ToString()), ("outcome", "RECEIVED"), ("serial_number", "ENV-SN-1"), ("profile", staging)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await second.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", Guid.NewGuid().ToString()), ("outcome", "RECEIVED"), ("serial_number", "ENV-SN-2"), ("profile", production)))).Status);
        await using (var c = await _f.Db.OpenAsync())
        {
            // The list of submissions names, for every laptop, the connection and environment that received it.
            var (rows, total, counts) = await ItmsConnections.SubmissionsAsync(c, staging, "received", "", 100, 0);
            Assert.Equal(3L, total); Assert.Equal(3L, counts["received"]); Assert.Equal(0L, counts["waiting"]); Assert.Equal(0L, counts["rejected"]);
            Assert.All(rows, r => { Assert.Equal("staging", r["environment"]); Assert.Equal(staging, r["integration_code"]); Assert.Equal("Record staging", r["connection_name"]); });
            Assert.Equal(new[] { "ENV-SN-1", "ENV-SN-1", "ENV-SN-2" }, rows.Select(r => (string)r["serial_number"]).OrderBy(x => x));
            var one = Assert.Single((await ItmsConnections.SubmissionsAsync(c, production, "", second.Id, 100, 0)).Rows);   // once in staging, once in production
            Assert.Equal("ENV-SN-2/production/Record production", one["serial_number"] + "/" + one["environment"] + "/" + one["connection_name"]);
        }
        // A made-up profile name is not believed.
        string bogus = Guid.NewGuid().ToString();
        await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", bogus), ("outcome", "RECEIVED"), ("profile", "no-such-profile")));
        Assert.Equal(production + "/production", await _f.ScalarAsync<string>("SELECT integration_code || '/' || environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(bogus))));
    }

    [Fact]
    public async Task OnlyOneWay_SendsToItms_DirectOrRelay_NeverBoth()
    {
        string code = await Profile("Path profile", "staging", "https://path.example.test", StagingKey);
        var usb = await Permitted("Path USB", code);
        string other = await Profile("Path other profile", "staging", "https://path-other.example.test", ProductionKey);   // switched on, and nobody's
        var itms = new Recorder { Answer = HttpStatusCode.Created };
        var unconfigured = new ItmsRelay(_f.Db, new ItmsRelayOptions(), new HttpClient(itms), NullLogger<ItmsRelay>.Instance);
        var configured = new ItmsRelay(_f.Db, new ItmsRelayOptions { BaseUrl = "https://relay.example.test", ApiKey = "relay-test-key", Environment = "staging" }, new HttpClient(itms), NullLogger<ItmsRelay>.Instance);
        var sender = await Permitted("Path sender", code);
        Assert.Equal(HttpStatusCode.Created, (await sender.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "PATHTEST01", usb: sender.Id)))).Status);

        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(IntegrationStore.Direct, await IntegrationStore.PathAsync(c));                                              // the default
        await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, "true", "test");
        try
        {
            // Direct: the laptop may send; the relay sends nothing even when it is switched on and fully configured.
            Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
            var skipped = await configured.RunOnceAsync();
            Assert.Equal(0, skipped.Attempted); Assert.Contains("laptops send directly", skipped.Skipped); Assert.Null(itms.Seen);

            Assert.Equal(403, (await IntegrationStore.SetPathAsync(c, "RELAY", PlainAdmin)).Status);
            Assert.Equal(400, (await IntegrationStore.SetPathAsync(c, "BOTH", Boss)).Status);
            Assert.Equal(200, (await IntegrationStore.SetPathAsync(c, "RELAY", Boss)).Status);
            Assert.Equal(409, (await IntegrationStore.SetPathAsync(c, "RELAY", Boss)).Status);

            // Relay: no laptop receives a key any more.
            var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
            Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("ITMS_PATH_RELAY", body["error"]); Assert.DoesNotContain("api_key", body.Keys);
            var (_, perm) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission");
            Assert.Equal(false, perm["allowed"]); Assert.Equal("PATH_RELAY", perm["reason"]);

            // The relay takes its address and key from the connection of the USB that inspected the laptop, and from no other.
            await Sql.ExecAsync(c, null, "UPDATE itms_outbox SET next_attempt_at = now() WHERE state = 'PENDING'");
            var pass = await unconfigured.RunOnceAsync();
            Assert.True(pass.Attempted >= 1);
            Assert.Equal("https://path.example.test/api/devices/requests", itms.Seen.RequestUri!.ToString());
            Assert.Equal(StagingKey, itms.Seen.Headers.GetValues("x-itms-api-key").Single());
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM integration_attempts WHERE connection_code = @c", ("c", other)));
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONFIG_CHANGED' AND target = 'itms.path' AND new_value = 'RELAY'"));
        }
        finally
        {
            await IntegrationStore.SetPathAsync(c, "DIRECT", Boss);
            await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, "false", "test");
        }
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
    }

    [Fact]
    public async Task ACloudOrOtherProfile_IsTestedWithItsOwnCredentialType_AndIsNeverGivenToAUsb()
    {
        await using var c = await _f.Db.OpenAsync();
        string cloud = (string)(await IntegrationStore.CreateAsync(c, "Cloud test service", "CLOUD", "cloud", Boss)).Body["code"];
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, cloud, CloudKey, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", false, Boss, Keep with { AuthType = "BEARER", TestPath = "/health" })).Status);

        var http = new Recorder();
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss)).Status);
        Assert.Equal(HttpMethod.Get, http.Seen.Method); Assert.Equal("https://cloud.example.test/health", http.Seen.RequestUri!.ToString());
        Assert.Equal("Bearer " + CloudKey, http.Seen.Headers.GetValues("Authorization").Single());

        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", false, Boss, Keep with { AuthType = "BASIC", AuthUser = "svc-user" })).Status);
        await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal("Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("svc-user:" + CloudKey)), http.Seen.Headers.GetValues("Authorization").Single());
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", false, Boss, Keep with { AuthType = "API_KEY", AuthHeader = "x-cloud-key" })).Status);
        await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal(CloudKey, http.Seen.Headers.GetValues("x-cloud-key").Single()); Assert.False(http.Seen.Headers.Contains("Authorization"));

        http.Answer = HttpStatusCode.NotFound;
        var missing = await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal("NOT_FOUND", missing.Body["error"]); Assert.Contains("test path", (string)missing.Body["message"]);
        http.Answer = HttpStatusCode.Unauthorized;
        Assert.Equal("UNAUTHORIZED", (await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss)).Body["error"]);
        Assert.Equal("UNAUTHORIZED", await _f.ScalarAsync<string>("SELECT last_error FROM integrations WHERE code = @c", ("c", cloud)));

        // Only ITMS connections are for USBs, also when the other one is tested and switched on; and it has no place among the API connections.
        http.Answer = HttpStatusCode.OK;
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, cloud, true, Boss)).Status);
        var usb = await _f.NewUsb("Not for cloud");
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, cloud, Boss)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
        Assert.Null(await ItmsConnections.FindAsync(c, cloud));
        Assert.DoesNotContain(await ItmsConnections.ListAsync(c), r => (string)r["code"] == cloud);
    }

    [Fact]
    public async Task ThePages_ActivateAUsbOnlyWithAChoiceAboutItms_AndTheFormsOfTheOldPagesChangeNothing()
    {
        string staging = await Profile("Page staging", "staging", "https://page-staging.example.test", StagingKey);
        await using (var c = await _f.Db.OpenAsync())
        {
            await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "env-admin", EmployeeNumber = "ENV-ADMIN", Name = "Env Admin", Role = "Admin" }, "test-admin"));
            await DashboardAuth.SetPasswordAsync(c, "env-admin", Password, "test");
        }
        async Task<HttpClient> SignIn(string user)
        {
            var client = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            await client.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = Password }));
            return client;
        }
        var b = await SignIn("touhidul");
        string page = await b.GetStringAsync("/dashboard/usbs");
        string csrf = Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Task<HttpResponseMessage> Post(string url, params (string, string)[] f) =>
            b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
        Task<long> Usbs() => _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices");

        // Activation asks which ITMS website the USB connects to, and offers only connections that are switched on.
        Assert.Contains("<h3 id=\"activate\">Activate a USB</h3>", page); Assert.Contains("<select name=\"connection\" required>", page);
        Assert.Contains("<option value=\"" + staging + "\"", page); Assert.DoesNotContain(StagingKey, page);
        long before = await Usbs();
        Assert.Contains("ok=0", (await Post("/dashboard/usbs", ("label", "No website chosen"), ("department", "Hardware"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post("/dashboard/usbs", ("label", "No website chosen"), ("department", "Hardware"), ("connection", ""))).Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post("/dashboard/usbs", ("label", "Unknown website"), ("department", "Hardware"), ("connection", "no-such-connection"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post("/dashboard/usbs", ("label", ""), ("department", "Hardware"), ("connection", staging))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync("/dashboard/usbs", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "0", ["label"] = "No token", ["connection"] = staging }))).StatusCode);
        Assert.Equal(before, await Usbs());                                                                                       // no USB without an ITMS website

        var made = await Post("/dashboard/usbs", ("label", "Activated with a website"), ("department", "Hardware"), ("connection", staging));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        string shown = await made.Content.ReadAsStringAsync();
        string id = await _f.ScalarAsync<string>("SELECT registration_id FROM usb_devices WHERE label = 'Activated with a website'");
        Assert.Contains("Activated " + id + ". ITMS submission is enabled: it sends to Page staging (staging).", shown); Assert.Contains("env-staging", shown); Assert.DoesNotContain(StagingKey, shown);
        Assert.Equal(staging + "/true", await _f.ScalarAsync<string>("SELECT integration_code || '/' || itms_submit FROM usb_devices WHERE registration_id = @r", ("r", id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND actor_user_id = 'touhidul' AND old_value = 'none'", ("r", id)));
        Assert.Contains("Page staging", await b.GetStringAsync("/dashboard/usbs?q=Activated+with+a+website"));

        // An administrator who is not a Super Admin activates nothing and assigns nothing: refused on the server.
        var admin = await SignIn("env-admin");
        string acsrf = Regex.Match(await admin.GetStringAsync("/dashboard/account"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", acsrf);
        var usb = await _f.NewUsb("Admin may not assign");
        const string State = "SELECT integration_code || '/' || status || '/' || generation || '/' || itms_submit FROM usb_devices WHERE registration_id = @r";
        string was = await _f.ScalarAsync<string>(State, ("r", id));
        long codes = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", id));
        foreach (var (url, fields) in new[] {
            ("/dashboard/usbs", new Dictionary<string, string> { ["label"] = "By an admin", ["department"] = "Hardware", ["connection"] = staging }),
            ("/dashboard/usbs/" + usb.Id + "/itms", new Dictionary<string, string> { ["connection"] = staging }),
            ("/dashboard/usbs/" + id + "/itms", new Dictionary<string, string> { ["connection"] = "" }),
            ("/dashboard/usbs/" + id + "/status", new Dictionary<string, string> { ["status"] = "SUSPENDED", ["reason"] = "not mine to decide" }),
            ("/dashboard/usbs/" + id + "/revoke", new Dictionary<string, string> { ["reason"] = "not mine to decide" }),
            ("/dashboard/usbs/" + id + "/enrollment", new Dictionary<string, string> { ["minutes"] = "10" }),
            ("/dashboard/usbs/" + id + "/accept-identity", new Dictionary<string, string>()) })
        {
            fields["csrf"] = acsrf;
            var r = await admin.PostAsync(url, new FormUrlEncodedContent(fields));
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, url + " " + r.StatusCode);
        }
        Assert.Equal(before + 2, await Usbs());
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.StartsWith(staging + "/ACTIVE/", was); Assert.Equal(was, await _f.ScalarAsync<string>(State, ("r", id)));
        Assert.Equal(codes, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", id)));
        Assert.Equal(7L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'env-admin'"));
        string adminPage = await admin.GetStringAsync("/dashboard/usbs/" + id);
        Assert.Contains("Only a Super Admin can allow or stop ITMS submission for a USB.", adminPage); Assert.DoesNotContain("<select name=\"connection\"", adminPage); Assert.DoesNotContain(StagingKey, adminPage);

        // The pages of API & Environments are gone: their addresses lead to API Connections, and their forms change nothing.
        Assert.Equal("/dashboard/connect", (await b.GetAsync("/dashboard/api")).Headers.Location!.OriginalString);
        Assert.Equal("/dashboard/connect/" + staging, (await b.GetAsync("/dashboard/api/" + staging)).Headers.Location!.OriginalString);
        long integrations = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        int group;
        await using (var c = await _f.Db.OpenAsync()) group = Convert.ToInt32((await UsbGroups.CreateAsync(c, "Old pages bench", "", Boss)).Body["group_id"]);
        foreach (var (url, fields) in new[] {
            ("/dashboard/api/new", new[] { ("name", "Old page profile"), ("kind", "ITMS"), ("environment", "staging") }),
            ("/dashboard/api/" + staging, new[] { ("name", "Page staging"), ("base_url", "https://old-page.example.test"), ("environment", "production"), ("enabled", "false") }),
            ("/dashboard/api/" + staging + "/credential", new[] { ("secret", ProductionKey) }),
            ("/dashboard/api/" + staging + "/default", Array.Empty<(string, string)>()),
            ("/dashboard/api/" + staging + "/archive", Array.Empty<(string, string)>()),
            ("/dashboard/api/permission-hours", new[] { ("hours", "12") }),
            ("/dashboard/api/path", new[] { ("path", "RELAY") }),
            ("/dashboard/usbs/" + usb.Id + "/itms-profile", new[] { ("profile", staging) }),
            ("/dashboard/usb-groups/" + group + "/profile", new[] { ("profile", staging) }) })
        {
            var r = await Post(url, fields);
            Assert.True(r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, url + " " + r.StatusCode);
        }
        Assert.Equal(integrations, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));
        Assert.Equal("https://page-staging.example.test/staging/true", await _f.ScalarAsync<string>("SELECT base_url || '/' || environment || '/' || enabled FROM integrations WHERE code = @c AND archived_at IS NULL", ("c", staging)));
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT integration_code FROM usb_groups WHERE group_id = @g", ("g", group)));
        await using (var c = await _f.Db.OpenAsync()) { Assert.Equal(IntegrationStore.Direct, await IntegrationStore.PathAsync(c)); Assert.Equal(24, await IntegrationStore.PermissionHoursAsync(c)); }
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal("", (await ItmsPermission.ReadinessAsync(c, id)).Reason);   // the activated USB is still ready to send to its own website
    }
}
