using System.Net;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.4.0: sending to ITMS is separate from activation, the credential is stored only encrypted, and it is handed only
/// to an active, unheld USB that may send. 2.12.0: a USB may send when a Super Admin assigned it an ITMS website
/// (its own connection); there is no other permission, no group profile and no default connection.
/// Every secret here is a made-up test value.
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

    /// <summary>The 'itms' connection with an address and a key, tested (a stand-in answers as ITMS does) and switched on: only then can a USB be given it.</summary>
    private async Task Configure(string key = TestKey)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", new HttpClient(new Stub { Answer = (HttpStatusCode)422 }), Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Status);
    }

    private static async Task<Dictionary<string, object>> Permission(HttpClient usb)
    {
        var (status, body) = await usb.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [Fact]
    public async Task AnActivatedUsb_MayNotSend_UntilAnItmsWebsiteIsAssignedToIt_EvenWhenAnEnabledConnectionExists()
    {
        await Configure();   // an ITMS connection that is switched on (and still flagged as the default of before 2.12) grants nothing
        var usb = await _f.NewUsb("ITMS default off");
        Assert.False(await _f.ScalarAsync<bool>("SELECT itms_submit OR integration_code IS NOT NULL FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));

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
    public async Task OnlyASuperAdmin_AssignsTheItmsWebsite_AndItIsAudited()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS grant");
        await using var c = await _f.Db.OpenAsync();
        var refused = await IntegrationStore.AssignAsync(c, usb.Id, "itms", PlainAdmin);
        Assert.Equal(403, refused.Status); Assert.Equal("SUPER_ADMIN_REQUIRED", refused.Body["error"]);
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, "no-such-connection", Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.AssignAsync(c, "not a usb id", "itms", Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
        Assert.Equal("itms/true", await _f.ScalarAsync<string>("SELECT integration_code || '/' || itms_submit FROM usb_devices WHERE registration_id = @r AND itms_granted_by = 'touhidul'", ("r", usb.Id)));

        var p = await Permission(usb.Http);
        Assert.Equal(true, p["allowed"]); Assert.Equal(64, ((string)p["sha256"]).Length); Assert.Equal(24L, p["valid_hours"]);

        var resp = await usb.Http.GetAsync("/v2/itms/credential");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("no-store", resp.Headers.CacheControl!.ToString());
        var cred = (Dictionary<string, object>)BBTech.Core.Records.CanonicalJson.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal(TestKey, cred["api_key"]); Assert.Equal("https://itms.example.test", cred["base_url"]); Assert.Equal(p["sha256"], cred["sha256"]);

        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND actor_user_id = 'touhidul' AND old_value = 'none' AND new_value LIKE 'itms (%, test)'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PROFILE_ASSIGNED' AND actor = 'touhidul' AND detail LIKE 'itms (%'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_CREDENTIAL_DELIVERED'", ("r", usb.Id)));

        // Taken away (also a Super Admin's decision only): refused at once, and the history says who.
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, usb.Id, "", PlainAdmin)).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal("NOT_PERMITTED", (await Permission(usb.Http))["reason"]);
        Assert.True(await _f.ScalarAsync<bool>("SELECT integration_code IS NULL AND NOT itms_submit FROM usb_devices WHERE registration_id = @r AND itms_revoked_by = 'touhidul'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND actor_user_id = 'touhidul' AND old_value = 'itms' AND new_value = 'none'", ("r", usb.Id)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PROFILE_ASSIGNED'", ("r", usb.Id)));
    }

    [Fact]
    public async Task ASuspendedOrHeldUsb_AndAKeyThatIsNotAUsb_NeverReceiveTheCredential()
    {
        await Configure();
        var usb = await _f.NewUsb("ITMS suspended");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);

        await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "test", "touhidul");
        var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("USB_NOT_ACTIVE", body["error"]);
        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal("USB_NOT_ACTIVE", ((Dictionary<string, object>)beat["itms"])["reason"]);   // the USB learns to drop its copy
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, (await _f.NewUsb("ITMS inactive grant")).Id, "", Boss)).Status);   // nothing to take away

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
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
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

        // Disabled or without a credential: nobody may send, assigned or not.
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, Boss)).Status);
        Assert.Equal("TEST_REQUIRED", (await Permission(usb.Http))["reason"]);   // the rotated key was never tested
        Assert.Equal("CONNECTION_TEST_REQUIRED", (await Permission(usb.Http))["status"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Body["error"]);
        // 2.12.0 has no function that erases the key of a connection in use (only removing the connection does), so the
        // state "the key is gone" is written directly, as after a restore without the encryption keys.
        await _f.ExecAsync("UPDATE integrations SET secret = '', secret_hint = '' WHERE code = 'itms'");
        Assert.Equal("NOT_CONFIGURED", (await Permission(usb.Http))["reason"]);
        Assert.Equal("NO_CREDENTIAL", (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Body["error"]);
        Assert.Equal(409, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", true, Boss)).Status);
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, "itms", "http://itms.example.test", "test", false, Boss)).Status);   // not HTTPS
        Assert.Equal(400, (await IntegrationStore.SaveAsync(c, "itms", "https://user:pw@itms.example.test", "test", false, Boss)).Status);
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = 'itms'"));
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
    public async Task TheHubPages_AssignAUsbItsItmsWebsite_WithoutEverShowingTheCredential()
    {
        await Configure();
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/connect");
        Assert.Contains("<h2>ITMS API Connections</h2>", page); Assert.Contains("https://itms.example.test", page); Assert.DoesNotContain(TestKey, page); Assert.DoesNotContain("dp1:", page);
        page = await b.GetStringAsync("/dashboard/connect/itms");
        Assert.DoesNotContain(TestKey, page); Assert.DoesNotContain("dp1:", page); Assert.Contains("ends in ••••abcd", page); Assert.Contains("https://itms.example.test", page);
        string csrf = System.Text.RegularExpressions.Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Task<HttpResponseMessage> Post(string url, params (string, string)[] f) =>
            b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
        // The pages that API Connections replaced only lead there.
        Assert.Equal("/dashboard/connect", (await b.GetAsync("/dashboard/api")).Headers.Location!.OriginalString);
        Assert.Equal("/dashboard/connect/itms", (await b.GetAsync("/dashboard/api/itms")).Headers.Location!.OriginalString);

        var usb = await _f.NewUsb("ITMS page");
        string at = "/dashboard/usbs/" + usb.Id;
        string usbPage = await b.GetStringAsync(at);
        Assert.Contains("<h3 id=\"itms\">ITMS submission</h3>", usbPage); Assert.Contains("<b>Disabled</b> (no permission)", usbPage); Assert.Contains("<select name=\"connection\">", usbPage);
        Assert.Contains("ok=0", (await Post(at + "/itms", ("connection", ""))).Headers.Location!.OriginalString);                       // nothing chosen, nothing to take away
        Assert.Contains("ok=0", (await Post(at + "/itms", ("connection", "no-such-connection"))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync(at + "/itms", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "0", ["connection"] = "itms" }))).StatusCode);
        Assert.Equal("NOT_PERMITTED", (await Permission(usb.Http))["reason"]);
        string to = Uri.UnescapeDataString((await Post(at + "/itms", ("connection", "itms"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", to); Assert.Contains("this USB now sends to", to); Assert.DoesNotContain(TestKey, to);
        Assert.Equal(true, (await Permission(usb.Http))["allowed"]);
        usbPage = await b.GetStringAsync(at);
        Assert.Contains("href=\"/dashboard/connect/itms\"", usbPage); Assert.Contains("No permission (not approved for ITMS submission)", usbPage); Assert.Contains("Ready to send", usbPage);
        Assert.DoesNotContain(TestKey, usbPage); Assert.DoesNotContain("dp1:", usbPage);
        page = await b.GetStringAsync("/dashboard/connect/itms");
        Assert.Contains(usb.Id, page); Assert.DoesNotContain(TestKey, page);                                                        // the connection lists the USBs that send to it
        Assert.DoesNotContain(TestKey, await b.GetStringAsync("/dashboard/usbs"));
        Assert.DoesNotContain(TestKey, await b.GetStringAsync("/dashboard/itms?usb=" + usb.Id));
        to = Uri.UnescapeDataString((await Post(at + "/itms", ("connection", ""))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", to); Assert.Contains("ITMS submission is now disabled", to);
        Assert.Equal("NOT_PERMITTED", (await Permission(usb.Http))["reason"]);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE (old_value || new_value || details || target) LIKE '%' || @k || '%'", ("k", TestKey)));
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
    public async Task EndToEnd_TheAssignedUsbSendsDirectlyToItms_TheHubOnlyLearnsTheOutcome_AndTakingTheWebsiteAwayStopsIt()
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

            // 1. Activated but no ITMS website assigned: the Hub says no, no key is handed over, nothing reaches ITMS, the laptop waits.
            var auth = await client.ItmsCredentialAsync(await client.ItmsPermissionAsync());
            Assert.False(auth.Allowed); Assert.False(auth.HasCredential);
            entry = await sender.SendAsync(entry, auth);
            Assert.Empty(itms.Seen); Assert.True(entry.IsPending);

            // 2. The ITMS website is assigned in the Hub: the USB fetches the key into memory and sends by itself.
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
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
            // 2.12.0: a replaced key switches the connection off until it has passed a test, so no USB is handed an unchecked key.
            Assert.Equal("TEST_REQUIRED", (await Permission(usb.Http))["reason"]);
            Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", new HttpClient(new Stub { Answer = (HttpStatusCode)422 }), Boss)).Status);
            Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Status);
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

            // 6. The ITMS website is taken away: the next check says no and nothing more is sent.
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
            int before = itms.Seen.Count;
            var revoked = (await client.ItmsPermissionAsync()).KeepingCredentialOf(fresh);
            Assert.False(revoked.Allowed); Assert.False(revoked.HasCredential);
            string id3 = Guid.NewGuid().ToString("D");
            var third = await sender.SendAsync(box.Enqueue(id3, "sn:E2EITMS0003", "E2EITMS0003", "Lenovo ThinkPad", payload, "2.4.0"), revoked);
            Assert.True(third.IsPending); Assert.Equal(before, itms.Seen.Count);
            Assert.Contains("ITMS submission is not enabled for this USB.", third.LastMessage);   // 2.10.0: says who, and where
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
            await IntegrationStore.RotateAsync(c, "itms", TestKey, Boss);
        }
    }
}
