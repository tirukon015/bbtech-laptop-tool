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
        Assert.Equal("INTEGRATION_DISABLED", (await Permission(usb.Http))["reason"]);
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
        Assert.Contains("API management", page); Assert.Contains("Not set", page);
        Task<HttpResponseMessage> Post(string url, params (string, string)[] f) =>
            b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

        Assert.Contains("ok=1", (await Post("/dashboard/api/itms/credential", ("secret", TestKey))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post("/dashboard/api/itms", ("base_url", "https://itms.example.test/"), ("environment", "staging"), ("enabled", "true"))).Headers.Location!.OriginalString);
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
}
