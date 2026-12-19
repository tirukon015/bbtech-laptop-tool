using System.Net;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.4.0: the permission to send to ITMS is separate from activation, the credential is stored only encrypted,
/// and it is handed only to an active, unheld, permitted USB. Every secret here is a made-up test value.
/// </summary>
[Collection("itms-integration")]   // these tests change the one ITMS integration row, so they must not run beside each other
public sealed class ItmsPermissionTests : IClassFixture<ApiFixture>
{
    private const string TestKey = "test-only-itms-key-0123456789abcd";
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ItmsPermissionTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    private async Task Configure(string key = TestKey, bool enabled = true)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", enabled, Boss)).Status);
    }

    private static async Task<Dictionary<string, object>> Permission(HttpClient usb)
    {
        var (status, body) = await usb.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [Fact]
    public async Task AnActivatedUsb_MayNotSend_UntilTheSeparatePermissionIsGranted()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS default off");
        Assert.False(await _f.ScalarAsync<bool>("SELECT itms_submit FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));

        var p = await Permission(usb.Http);
        Assert.Equal(false, p["allowed"]); Assert.Equal("NOT_PERMITTED", p["reason"]); Assert.Equal("", p["sha256"]);
        var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("ITMS_NOT_PERMITTED", body["error"]);
        Assert.DoesNotContain("api_key", body.Keys);

        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        var itms = (Dictionary<string, object>)beat["itms"];
        Assert.Equal(false, itms["allowed"]);
        Assert.DoesNotContain(TestKey, BBTech.Core.Records.CanonicalJson.Write(beat));
    }

    [Fact]
    public async Task OnlyASuperAdmin_WithAReason_GrantsThePermission_AndItIsAudited()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS grant");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(403, (await ItmsPermission.SetAsync(c, usb.Id, true, "bench 1 sends specifications", PlainAdmin)).Status);
        Assert.Equal(400, (await ItmsPermission.SetAsync(c, usb.Id, true, " ", Boss)).Status);
        Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, true, "bench 1 sends specifications", Boss)).Status);
        Assert.Equal(409, (await ItmsPermission.SetAsync(c, usb.Id, true, "again", Boss)).Status);

        var p = await Permission(usb.Http);
        Assert.Equal(true, p["allowed"]); Assert.Equal(64, ((string)p["sha256"]).Length); Assert.Equal(24L, p["valid_hours"]);

        var resp = await usb.Http.GetAsync("/v2/itms/credential");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("no-store", resp.Headers.CacheControl!.ToString());
        var cred = (Dictionary<string, object>)BBTech.Core.Records.CanonicalJson.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal(TestKey, cred["api_key"]); Assert.Equal("https://itms.example.test", cred["base_url"]); Assert.Equal(p["sha256"], cred["sha256"]);

        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ITMS_PERMISSION_GRANTED' AND target = @r AND actor_user_id = 'touhidul' AND details = 'bench 1 sends specifications'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PERMISSION_GRANTED'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_CREDENTIAL_DELIVERED'", ("r", usb.Id)));

        // Withdrawn: refused at once, and the history says who and why.
        Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, false, "bench closed", Boss)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal("bench closed", await _f.ScalarAsync<string>("SELECT itms_reason FROM usb_devices WHERE registration_id = @r AND itms_revoked_by = 'touhidul'", ("r", usb.Id)));
    }

    [Fact]
    public async Task ASuspendedOrHeldUsb_AndAKeyThatIsNotAUsb_NeverReceiveTheCredential()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS suspended");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, true, "test grant", Boss)).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);

        await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "test", "touhidul");
        var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("USB_NOT_ACTIVE", body["error"]);
        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal("USB_NOT_ACTIVE", ((Dictionary<string, object>)beat["itms"])["reason"]);   // the USB learns to drop its copy
        Assert.Equal(409, (await ItmsPermission.SetAsync(c, (await _f.NewUsb("ITMS inactive grant")).Id, false, "nothing to withdraw", Boss)).Status);

        await UsbRegistry.SetStatusAsync(c, usb.Id, "ACTIVE", "test", "touhidul");
        await Sql.ExecAsync(c, null, "UPDATE usb_devices SET identity_hold = 'test hold' WHERE registration_id = @r", ("r", usb.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);
        await Sql.ExecAsync(c, null, "UPDATE usb_devices SET identity_hold = '' WHERE registration_id = @r", ("r", usb.Id));

        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.WorkstationKey).GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.AdminKey, "touhidul").GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client().GetAsync("/v2/itms/credential")).StatusCode);
    }

    [Fact]
    public async Task TheCredential_IsStoredEncrypted_NeverShown_AndRotationChangesTheFingerprint()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS rotate");
        await using var c = await _f.Db.OpenAsync();
        await ItmsPermission.SetAsync(c, usb.Id, true, "test grant", Boss);
        string before = (string)(await Permission(usb.Http))["sha256"];

        string stored = await _f.ScalarAsync<string>("SELECT secret FROM integrations WHERE code = 'itms'");
        Assert.StartsWith("dp1:", stored); Assert.DoesNotContain(TestKey, stored);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE (old_value || new_value || details || target) LIKE '%' || @k || '%'", ("k", TestKey)));
        Assert.All(await IntegrationStore.ListAsync(c), r => Assert.DoesNotContain("secret", r.Keys));

        const string next = "test-only-itms-key-rotated-98765432";
        Assert.Equal(403, (await IntegrationStore.RotateAsync(c, "itms", next, PlainAdmin)).Status);
        Assert.Equal(400, (await IntegrationStore.RotateAsync(c, "itms", "short", Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", next, Boss)).Status);
        Assert.NotEqual(before, (string)(await Permission(usb.Http))["sha256"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CREDENTIAL_ROTATED' AND new_value = 'ends in 5432'"));

        // Disabled or without a credential: nobody may send, permitted or not.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, Boss)).Status);
        Assert.Equal("TEST_REQUIRED", (await Permission(usb.Http))["reason"]);   // the rotated key was never tested
        Assert.Equal("CONNECTION_TEST_REQUIRED", (await Permission(usb.Http))["status"]);
        Assert.Equal(200, (await IntegrationStore.ClearAsync(c, "itms", Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", true, Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, "itms", "http://itms.example.test", "test", false, Boss)).Status);   // not HTTPS
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, "itms", "https://user:pw@itms.example.test", "test", false, Boss)).Status);
    }

    private sealed class Stub : HttpMessageHandler
    {
        public HttpStatusCode Answer; public string SeenKey, SeenBody; public bool Throw;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Throw) throw new HttpRequestException("connection refused");
            SeenKey = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null;
            SeenBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Answer) { Content = new StringContent("{}") };
        }
    }

    [Fact]
    public async Task TestingTheConnection_SendsAnEmptyRequest_AndReportsInPlainWords()
    {
        await Configure();
        await using var c = await _f.Db.OpenAsync();
        var stub = new Stub { Answer = (HttpStatusCode)422 };
        var http = new HttpClient(stub);
        Assert.Equal(403, (await IntegrationStore.TestAsync(c, "itms", http, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", http, Boss)).Status);
        Assert.Equal(TestKey, stub.SeenKey); Assert.Equal("{}", stub.SeenBody);   // nothing ITMS could store
        Assert.True(await _f.ScalarAsync<bool>("SELECT last_test_ok FROM integrations WHERE code = 'itms'"));

        stub.Answer = HttpStatusCode.Unauthorized;
        var refused = await IntegrationStore.TestAsync(c, "itms", http, Boss);
        Assert.Equal("UNAUTHORIZED", refused.Body["error"]); Assert.Equal("ITMS refused the credential.", refused.Body["message"]);
        stub.Throw = true;
        Assert.Equal("UNREACHABLE", (await IntegrationStore.TestAsync(c, "itms", http, Boss)).Body["error"]);
        Assert.Equal("UNREACHABLE", await _f.ScalarAsync<string>("SELECT last_error FROM integrations WHERE code = 'itms'"));
    }

    [Fact]
    public async Task AUsbReportsOnlyTheOutcomeOfItsSending_AndARetryUpdatesTheSameRow()
    {
        var usb = await _f.NewUsb("ITMS outcomes");
        string id = Guid.NewGuid().ToString();
        var (s1, _) = await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", id), ("outcome", "FAILED"), ("error_category", "timeout"), ("serial_number", "TEST-SN-1")));
        var (s2, _) = await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", id), ("outcome", "RECEIVED"), ("http_status", 201L), ("serial_number", "TEST-SN-1")));
        Assert.Equal(HttpStatusCode.OK, s1); Assert.Equal(HttpStatusCode.OK, s2);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submissions WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal("RECEIVED/2", await _f.ScalarAsync<string>("SELECT outcome || '/' || attempts FROM itms_submissions WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", "nope"), ("outcome", "RECEIVED")))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", id), ("outcome", "APPROVED")))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _f.Client(_f.WorkstationKey).Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", id), ("outcome", "RECEIVED")))).Status);
    }

    [Fact]
    public async Task TheHubPages_ManageTheIntegration_WithoutEverShowingTheCredential()
    {
        await using (var c = await _f.Db.OpenAsync())
        {
            await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
            await IntegrationStore.ClearAsync(c, "itms", Boss);
        }
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/api");
        string csrf = System.Text.RegularExpressions.Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.Contains("API &amp; Environments", page); Assert.Contains("Not set", page);
        Task<HttpResponseMessage> Post(string url, params (string, string)[] f) =>
            b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

        Assert.Contains("ok=1", (await Post("/dashboard/api/itms/credential", ("secret", TestKey))).Headers.Location!.OriginalString);
        // 2.10.0: this page cannot switch on a connection that has not passed a test (it could before; Connections never could).
        Assert.Contains("ok=0", (await Post("/dashboard/api/itms", ("base_url", "https://itms.example.test/"), ("environment", "staging"), ("enabled", "true"))).Headers.Location!.OriginalString);
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = 'itms'"));
        Assert.Contains("ok=1", (await Post("/dashboard/api/itms", ("base_url", "https://itms.example.test/"), ("environment", "staging"), ("enabled", "false"))).Headers.Location!.OriginalString);
        await using (var tc = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.TestAsync(tc, "itms", new HttpClient(new Stub { Answer = (HttpStatusCode)422 }), Boss)).Status);
        Assert.Contains("ok=1", (await Post("/dashboard/api/itms", ("base_url", "https://itms.example.test/"), ("environment", "staging"), ("enabled", "true"))).Headers.Location!.OriginalString);
        Assert.True(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = 'itms'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync("/dashboard/api/itms/credential", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "0", ["secret"] = TestKey }))).StatusCode);
        page = await b.GetStringAsync("/dashboard/api");
        Assert.DoesNotContain(TestKey, page); Assert.Contains("ends in ••••abcd", page); Assert.Contains("https://itms.example.test", page);

        var usb = await _f.NewUsb("ITMS page");
        string usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Sending to ITMS", usbPage); Assert.Contains("Never granted", usbPage);
        Assert.Contains("ok=0", (await Post("/dashboard/usbs/" + usb.Id + "/itms", ("allow", "true"), ("reason", ""))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post("/dashboard/usbs/" + usb.Id + "/itms", ("allow", "true"), ("reason", "bench test"))).Headers.Location!.OriginalString);
        usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Withdraw permission", usbPage); Assert.DoesNotContain(TestKey, usbPage);
        Assert.Contains(usb.Id, await b.GetStringAsync("/dashboard/api"));
        Assert.Contains("ok=1", (await Post("/dashboard/api/permission-hours", ("hours", "12"))).Headers.Location!.OriginalString);
        Assert.Equal(12L, (await Permission(usb.Http))["valid_hours"]);
        await Post("/dashboard/api/permission-hours", ("hours", "24"));
    }

    /// <summary>A stand-in for ITMS: records what it was sent and answers like the real endpoint. Nothing leaves this process.</summary>
    private sealed class MockItms : HttpMessageHandler
    {
        public readonly List<(string Key, string Body)> Seen = new();
        public readonly HashSet<string> Known = new();
        public string AcceptKey = TestKey;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string key = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null, body = await request.Content!.ReadAsStringAsync(ct);
            Seen.Add((key, body));
            if (key != AcceptKey) return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"code\":\"UNAUTHORIZED\"}") };
            string id = (string)((Dictionary<string, object>)BBTech.Core.Records.CanonicalJson.Parse(body))["request_id"];
            bool again = !Known.Add(id);
            return new HttpResponseMessage(again ? HttpStatusCode.OK : HttpStatusCode.Created)
                { Content = new StringContent("{\"success\":true,\"request_no\":" + (100 + Known.Count) + ",\"status\":\"" + (again ? "already_received" : "received") + "\"}") };
        }
    }

    [Fact]
    public async Task EndToEnd_ThePermittedUsbSendsDirectlyToItms_TheHubOnlyLearnsTheOutcome_AndRevocationStopsIt()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS end to end");
        await using var c = await _f.Db.OpenAsync();
        var client = new BBTech.Core.Records.PlatformSyncClient("http://localhost", usb.Key, _f.Factory.CreateClient()) { Computer = ApiFixture.TestComputer };
        string root = Path.Combine(Path.GetTempPath(), "bbtech-e2e-itms-" + Guid.NewGuid().ToString("N"));
        var itms = new MockItms();
        try
        {
            var box = new BBTech.Core.Integration.ItmsOutbox(root);
            var sender = new BBTech.Core.Integration.DirectItmsSender(box, itms);
            var detection = new BBTech.Core.Models.DetectionResult { Brand = "Lenovo", Model = "ThinkPad", ModelNumber = "T14 Gen 2", Cpu = "Intel Core i5-1135G7", Generation = "11th Gen", Ram = "16 GB", Storage = "512 GB SSD" };
            detection.System.SerialNumber = "E2EITMS0001";
            string requestId = Guid.NewGuid().ToString("D");
            string payload = BBTech.Core.Integration.ItmsPayload.BuildInspectionPayload(detection, requestId);
            Assert.Contains("\"schema_version\":\"1.0\"", payload.Replace(" ", ""));      // the ITMS contract is unchanged
            var entry = box.Enqueue(requestId, "sn:E2EITMS0001", "E2EITMS0001", "Lenovo ThinkPad", payload, "2.4.0");

            // 1. Activated but not permitted: the Hub says no, no key is handed over, nothing reaches ITMS, the laptop waits.
            var auth = await client.ItmsCredentialAsync(await client.ItmsPermissionAsync());
            Assert.False(auth.Allowed); Assert.False(auth.HasCredential);
            entry = await sender.SendAsync(entry, auth);
            Assert.Empty(itms.Seen); Assert.True(entry.IsPending);

            // 2. Permission granted in the Hub: the USB fetches the key into memory and sends by itself.
            Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, true, "end to end test", Boss)).Status);
            auth = await client.ItmsCredentialAsync(await client.ItmsPermissionAsync());
            Assert.True(auth.Allowed); Assert.True(auth.HasCredential); Assert.Equal(24, auth.ValidHours);
            entry = await sender.SendAsync(entry, auth);
            Assert.Equal(BBTech.Core.Integration.ItmsOutboxState.Received, entry.State);
            Assert.Single(itms.Seen); Assert.Equal(TestKey, itms.Seen[0].Key); Assert.Equal(payload, itms.Seen[0].Body);
            foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) Assert.DoesNotContain(TestKey, File.ReadAllText(f));   // the key is never on the USB

            // 3. The Hub is told the outcome only: no specifications are stored there.
            Assert.True(await client.ReportItmsSubmissionAsync(entry.RequestId, BBTech.Core.Integration.ItmsOutbox.HubOutcome(entry), entry.LastCategory, entry.LastHttpStatus, entry.SerialNumber));
            Assert.Equal("RECEIVED|E2EITMS0001", await _f.ScalarAsync<string>("SELECT outcome || '|' || serial_number FROM itms_submissions WHERE request_id = @r", ("r", Guid.Parse(requestId))));

            // 4. The same laptop sent again with the same request: ITMS answers "already received", still one entry there.
            var again = box.Enqueue(Guid.NewGuid().ToString("D"), "sn:E2EITMS0001", "E2EITMS0001", "Lenovo ThinkPad", payload, "2.4.0");
            again = await sender.SendAsync(again, auth);
            Assert.Equal(BBTech.Core.Integration.ItmsOutboxState.Received, again.State); Assert.Single(itms.Known);

            // 5. The key is replaced in the Hub: the old one is refused by ITMS and reported honestly; a fresh fetch works again.
            const string newKey = "test-only-itms-key-ROTATED-11223344";
            Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", newKey, Boss)).Status);
            itms.AcceptKey = newKey;
            string id2 = Guid.NewGuid().ToString("D");
            var second = box.Enqueue(id2, "sn:E2EITMS0002", "E2EITMS0002", "Lenovo ThinkPad", BBTech.Core.Integration.ItmsPayload.BuildInspectionPayload(detection, id2), "2.4.0");
            second = await sender.SendAsync(second, auth);                       // still holding the old key
            Assert.True(second.IsPending); Assert.Equal("UNAUTHORIZED", BBTech.Core.Integration.ItmsOutbox.HubOutcome(second));
            var fresh = await client.ItmsPermissionAsync();
            Assert.NotEqual(auth.Sha256, fresh.Sha256);                          // the fingerprint tells the USB the key changed
            fresh = await client.ItmsCredentialAsync(fresh.KeepingCredentialOf(auth));
            second = await sender.SendAsync(second, fresh);
            Assert.Equal(BBTech.Core.Integration.ItmsOutboxState.Received, second.State);

            // 6. Permission withdrawn: the next check says no and nothing more is sent.
            Assert.Equal(200, (await ItmsPermission.SetAsync(c, usb.Id, false, "end of test", Boss)).Status);
            int before = itms.Seen.Count;
            var revoked = (await client.ItmsPermissionAsync()).KeepingCredentialOf(fresh);
            Assert.False(revoked.Allowed); Assert.False(revoked.HasCredential);
            string id3 = Guid.NewGuid().ToString("D");
            var third = await sender.SendAsync(box.Enqueue(id3, "sn:E2EITMS0003", "E2EITMS0003", "Lenovo ThinkPad", payload, "2.4.0"), revoked);
            Assert.True(third.IsPending); Assert.Equal(before, itms.Seen.Count);
            Assert.Contains("A Super Admin can grant it", third.LastMessage);   // 2.10.0: says who, and where
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
            await IntegrationStore.RotateAsync(c, "itms", TestKey, Boss);
        }
    }
}
