using System.Net;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.5.0: API &amp; Environments. Several independent profiles, one default per kind, a profile per USB, the environment
/// recorded with every sending, and one way of sending to ITMS. Every address and secret here is a made-up test value.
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

    /// <summary>A ready ITMS profile; returns its code.</summary>
    private async Task<string> Profile(string name, string environment, string url, string key)
    {
        await using var c = await _f.Db.OpenAsync();
        var made = await IntegrationStore.CreateAsync(c, name, "ITMS", environment, Boss);
        Assert.Equal(200, made.Status);
        string code = (string)made.Body["code"];
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, url, environment, true, Boss)).Status);
        return code;
    }

    private async Task<(string Id, string Key, HttpClient Http)> Permitted(string label, string profile = null)
    {
        var usb = await _f.NewUsb(label);
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, true, "environment test", Boss)).Status);
        if (profile != null) Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, profile, Boss)).Status);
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
        Assert.Equal(false, row["is_default"]);                                                                                   // 'itms' is the default ITMS profile
        Assert.True(await _f.ScalarAsync<bool>("SELECT is_default FROM integrations WHERE code = 'itms'"));

        // Enabling needs an address and a credential; the further fields are validated.
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "", "staging", true, Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, StagingKey, Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { Timeout = "2" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { AuthType = "NONE" })).Status);   // ITMS always needs one
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { AuthHeader = "Cookie" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { AuthType = "BASIC", AuthUser = "" })).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { ApiVersion = "one point oh!" })).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", true, Boss, Keep with { Timeout = "40", ApiVersion = "1.0", Name = "Create Test ITMS 2" })).Status);
        row = await IntegrationStore.FindAsync(c, code);
        Assert.Equal(40L, row["timeout_seconds"]); Assert.Equal("1.0", row["api_version"]); Assert.Equal("Create Test ITMS 2", row["name"]); Assert.Equal(true, row["enabled"]);

        // The form of 2.4 (address, environment, state only) keeps every other value.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://create.example.test", "staging", false, Boss)).Status);
        Assert.Equal(40L, (await IntegrationStore.FindAsync(c, code))["timeout_seconds"]);

        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_PROFILE_CREATED' AND target = @c", ("c", code)));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONFIG_CHANGED' AND target = @c", ("c", code)) >= 2);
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

        // Moving the USB to the other profile: from then on it receives that one only. Audited.
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, a.Id, production, PlainAdmin)).Status);
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, a.Id, "no-such-profile", Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, a.Id, staging, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, a.Id, production, Boss)).Status);
        Assert.Equal(ProductionKey, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PROFILE_ASSIGNED' AND detail = @p", ("r", a.Id), ("p", production)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_PROFILE_ASSIGNED' AND target = @r AND new_value = @p", ("r", a.Id), ("p", production)));

        // A profile switched off stops its USBs at once; the other environment is untouched.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, production, "https://itms.example.test", "production", false, Boss)).Status);
        var (off, body) = await b.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        // 2.10.0: never tested, so the USB is told that a connection test comes first (it was "switched off" before, which hid what to do).
        Assert.Equal(HttpStatusCode.Forbidden, off); Assert.Equal("ITMS_TEST_REQUIRED", body["error"]);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, production, "https://itms.example.test", "production", true, Boss)).Status);
    }

    [Fact]
    public async Task TheDefaultProfile_ServesUsbsWithoutOneOfTheirOwn_AndArchivingNeverLosesHistory()
    {
        string first = await Profile("Default first", "staging", "https://default-first.example.test", StagingKey);
        string second = await Profile("Default second", "test", "https://default-second.example.test", ProductionKey);
        var usb = await Permitted("Uses the default");
        await using var c = await _f.Db.OpenAsync();
        string before = await _f.ScalarAsync<string>("SELECT code FROM integrations WHERE kind = 'ITMS' AND is_default");
        try
        {
            Assert.Equal(403, (await IntegrationStore.SetDefaultAsync(c, first, PlainAdmin)).Status);
            Assert.Equal(200, (await IntegrationStore.SetDefaultAsync(c, first, Boss)).Status);
            Assert.Equal(409, (await IntegrationStore.SetDefaultAsync(c, first, Boss)).Status);
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE kind = 'ITMS' AND is_default"));
            Assert.Equal(first, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["profile"]);
            Assert.Equal(200, (await IntegrationStore.SetDefaultAsync(c, second, Boss)).Status);
            Assert.Equal(second, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["profile"]);
            Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_DEFAULT_CHANGED' AND new_value IN (@a, @b)", ("a", first), ("b", second)));

            // Archive: not the default, not one in use; the row and its audit stay, the credential does not.
            Assert.Equal(409, (await IntegrationStore.ArchiveAsync(c, second, Boss)).Status);                                 // the default
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, first, Boss)).Status);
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
            Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE target = @c", ("c", first)) >= 3);
        }
        finally { await IntegrationStore.SetDefaultAsync(c, before, Boss); }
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
            var rows = await ItmsPermission.RecentAsync(c, "", 100);
            Assert.All(rows.Where(r => (string)r["serial_number"] == "ENV-SN-1"), r => Assert.Equal(1L, r["also_received"]));
            Assert.All(rows.Where(r => (string)r["serial_number"] == "ENV-SN-2"), r => Assert.Equal(0L, r["also_received"]));   // once in staging, once in production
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
        var itms = new Recorder { Answer = HttpStatusCode.Created };
        var unconfigured = new ItmsRelay(_f.Db, new ItmsRelayOptions(), new HttpClient(itms), NullLogger<ItmsRelay>.Instance);
        var configured = new ItmsRelay(_f.Db, new ItmsRelayOptions { BaseUrl = "https://relay.example.test", ApiKey = "relay-test-key", Environment = "staging" }, new HttpClient(itms), NullLogger<ItmsRelay>.Instance);
        var sender = await _f.NewUsb("Path sender");
        Assert.Equal(HttpStatusCode.Created, (await sender.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "PATHTEST01", usb: sender.Id)))).Status);

        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(IntegrationStore.Direct, await IntegrationStore.PathAsync(c));                                              // the default
        await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, "true", "test");
        string before = await _f.ScalarAsync<string>("SELECT code FROM integrations WHERE kind = 'ITMS' AND is_default");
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

            // The relay takes its address and key from the default ITMS profile of API & Environments.
            Assert.Equal(200, (await IntegrationStore.SetDefaultAsync(c, code, Boss)).Status);
            await Sql.ExecAsync(c, null, "UPDATE itms_outbox SET next_attempt_at = now() WHERE state = 'PENDING'");
            var pass = await unconfigured.RunOnceAsync();
            Assert.True(pass.Attempted >= 1);
            Assert.Equal("https://path.example.test/api/devices/requests", itms.Seen.RequestUri!.ToString());
            Assert.Equal(StagingKey, itms.Seen.Headers.GetValues("x-itms-api-key").Single());
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONFIG_CHANGED' AND target = 'itms.path' AND new_value = 'RELAY'"));
        }
        finally
        {
            await IntegrationStore.SetPathAsync(c, "DIRECT", Boss);
            await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, "false", "test");
            await IntegrationStore.SetDefaultAsync(c, before, Boss);
        }
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
    }

    [Fact]
    public async Task ACloudOrOtherProfile_IsTestedWithItsOwnCredentialType_AndIsNeverGivenToAUsb()
    {
        await using var c = await _f.Db.OpenAsync();
        string cloud = (string)(await IntegrationStore.CreateAsync(c, "Cloud test service", "CLOUD", "cloud", Boss)).Body["code"];
        Assert.True((bool)(await IntegrationStore.FindAsync(c, cloud))["is_default"]);                                           // the first of its kind
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, cloud, CloudKey, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", true, Boss, Keep with { AuthType = "BEARER", TestPath = "/health" })).Status);

        var http = new Recorder();
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss)).Status);
        Assert.Equal(HttpMethod.Get, http.Seen.Method); Assert.Equal("https://cloud.example.test/health", http.Seen.RequestUri!.ToString());
        Assert.Equal("Bearer " + CloudKey, http.Seen.Headers.GetValues("Authorization").Single());

        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", true, Boss, Keep with { AuthType = "BASIC", AuthUser = "svc-user" })).Status);
        await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal("Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("svc-user:" + CloudKey)), http.Seen.Headers.GetValues("Authorization").Single());
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, cloud, "https://cloud.example.test", "cloud", true, Boss, Keep with { AuthType = "API_KEY", AuthHeader = "x-cloud-key" })).Status);
        await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal(CloudKey, http.Seen.Headers.GetValues("x-cloud-key").Single()); Assert.False(http.Seen.Headers.Contains("Authorization"));

        http.Answer = HttpStatusCode.NotFound;
        var missing = await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss);
        Assert.Equal("NOT_FOUND", missing.Body["error"]); Assert.Contains("test path", (string)missing.Body["message"]);
        http.Answer = HttpStatusCode.Unauthorized;
        Assert.Equal("UNAUTHORIZED", (await IntegrationStore.TestAsync(c, cloud, new HttpClient(http), Boss)).Body["error"]);
        Assert.Equal("UNAUTHORIZED", await _f.ScalarAsync<string>("SELECT last_error FROM integrations WHERE code = @c", ("c", cloud)));

        // Only ITMS profiles are for USBs.
        var usb = await _f.NewUsb("Not for cloud");
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, cloud, Boss)).Status);
    }

    [Fact]
    public async Task ThePages_GuideTheSetup_ManageProfiles_AndNeverShowACredential()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/api");
        string csrf = Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Task<HttpResponseMessage> Post(string url, params (string, string)[] f) =>
            b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

        Assert.Contains("<h2>API &amp; Environments</h2>", page); Assert.Contains("Add a profile", page); Assert.Contains("How laptops reach ITMS", page);
        Assert.Contains(">API &amp; Environments</a>", page);                                                                     // the tab under System Settings
        Assert.Contains("When a change reaches a laptop", page);
        Assert.DoesNotContain(" style=", page);

        // Create from the page: lands on the new profile, switched off.
        var made = await Post("/dashboard/api/new", ("name", "Page staging"), ("kind", "ITMS"), ("environment", "staging"));
        string at = made.Headers.Location!.OriginalString;
        Assert.StartsWith("/dashboard/api/page-staging?", at); Assert.Contains("ok=1", at);
        string profile = await b.GetStringAsync("/dashboard/api/page-staging");
        Assert.Contains("env-staging", profile); Assert.Contains("Save credential", profile); Assert.Contains("Test connection", profile); Assert.Contains("Archive profile", profile);

        Assert.Contains("ok=1", (await Post("/dashboard/api/page-staging/credential", ("secret", StagingKey))).Headers.Location!.OriginalString);
        Task<HttpResponseMessage> SaveForm(string enabled, string timeout = "20") => Post("/dashboard/api/page-staging", ("name", "Page staging"), ("base_url", "https://page-staging.example.test"), ("environment", "staging"),
            ("api_version", "1.0"), ("auth_type", "API_KEY"), ("auth_header", "x-itms-api-key"), ("auth_user", ""), ("timeout_seconds", timeout), ("enabled", enabled));
        // 2.10.0: switched on only after a passed test, from this page as from Connections.
        Assert.Contains("ok=0", (await SaveForm("true")).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await SaveForm("false")).Headers.Location!.OriginalString);
        await using (var tc = await _f.Db.OpenAsync())
            Assert.Equal(200, (await IntegrationStore.TestAsync(tc, "page-staging", new HttpClient(new Recorder { Answer = (HttpStatusCode)422 }), Boss)).Status);
        Assert.Contains("ok=1", (await SaveForm("true")).Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post("/dashboard/api/page-staging", ("name", "Page staging"), ("base_url", "https://page-staging.example.test"), ("environment", "staging"),
            ("api_version", "1.0"), ("auth_type", "API_KEY"), ("auth_header", "x-itms-api-key"), ("auth_user", ""), ("timeout_seconds", "500"), ("enabled", "true"))).Headers.Location!.OriginalString);
        profile = await b.GetStringAsync("/dashboard/api/page-staging");
        Assert.DoesNotContain(StagingKey, profile); Assert.Contains("ends in ••••6789", profile); Assert.Contains("Replace credential", profile);
        page = await b.GetStringAsync("/dashboard/api");
        Assert.DoesNotContain(StagingKey, page); Assert.Contains("https://page-staging.example.test", page); Assert.Contains("env-staging", page);

        // A USB's page: the profile it sends to, and the choice once there is more than one ITMS profile.
        var usb = await _f.NewUsb("Profile page USB");
        string usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Sends to:", usbPage); Assert.Contains("the default profile", usbPage); Assert.Contains("Change profile", usbPage);
        Assert.Contains("ok=1", (await Post("/dashboard/usbs/" + usb.Id + "/itms-profile", ("profile", "page-staging"))).Headers.Location!.OriginalString);
        usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("this USB's own profile", usbPage); Assert.Contains("Page staging", usbPage);
        Assert.Contains(usb.Id, await b.GetStringAsync("/dashboard/api/page-staging"));

        // Default and archive from the page; a made-up profile gives a plain page, not an error.
        Assert.Contains("ok=0", (await Post("/dashboard/api/page-staging/archive")).Headers.Location!.OriginalString);            // in use
        Assert.Contains("ok=1", (await Post("/dashboard/usbs/" + usb.Id + "/itms-profile", ("profile", ""))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post("/dashboard/api/page-staging/archive")).Headers.Location!.OriginalString);
        Assert.Contains("Archived profiles", await b.GetStringAsync("/dashboard/api"));
        Assert.Contains("archived", await b.GetStringAsync("/dashboard/api/page-staging"));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/api/does-not-exist")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync("/dashboard/api/new", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "0", ["name"] = "No token" }))).StatusCode);
    }
}
