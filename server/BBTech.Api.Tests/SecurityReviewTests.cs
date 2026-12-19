using System.Net.Http.Json;
using System.Net;
using BBTech.Core.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Regression tests for the 2.1.1 security review findings.</summary>
public sealed class SecurityReviewTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public SecurityReviewTests(ApiFixture f) { _f = f; }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");

    [Fact]
    public async Task AnAdminKey_WithNamedAdministrators_IsRefusedToAnyoneElse_EvenAnotherAdministrator()
    {
        var (id, key) = await _f.Db.CreateWorkstationAsync("Named admin key", isAdmin: true);
        var http = _f.Client(key, "touhidul");
        // No names yet: as before, an administrator who holds the key may use it.
        Assert.Equal(HttpStatusCode.OK, (await http.Send(HttpMethod.Get, "/v2/admin/itms/status")).Status);

        string other = await _f.ScalarAsync<string>("SELECT user_id FROM users WHERE user_id <> 'touhidul' ORDER BY user_id LIMIT 1");
        await using var c = await _f.Db.OpenAsync();
        await Sql.ExecAsync(c, null, "INSERT INTO workstation_operators (workstation_id, user_id) VALUES (@w, @u)", ("w", id), ("u", other));
        // The key now belongs to someone else: stating "I am touhidul" is not enough.
        Assert.Equal(HttpStatusCode.Forbidden, (await http.Send(HttpMethod.Get, "/v2/admin/itms/status")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.Send(HttpMethod.Post, "/v2/admin/itms/relay-once")).Status);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'PERMISSION_DENIED' AND actor_user_id = 'touhidul' AND details = 'not an administrator named for this key'"));

        await Sql.ExecAsync(c, null, "INSERT INTO workstation_operators (workstation_id, user_id) VALUES (@w, 'touhidul')", ("w", id));
        Assert.Equal(HttpStatusCode.OK, (await http.Send(HttpMethod.Get, "/v2/admin/itms/status")).Status);
    }

    [Fact]
    public async Task ASuspendedUsb_CannotUseTheLegacyV1Api_Either()
    {
        var usb = await _f.NewUsb("Legacy gate");
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v1/config/master")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "SUSPENDED"), ("reason", "test")))).Status);
        foreach (var url in new[] { "/v1/config/master", "/v1/users", "/v1/devices/X/history" })
            Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync(url)).StatusCode);
        await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "ACTIVE")));
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v1/config/master")).StatusCode);
    }

    [Fact]
    public async Task ASuspendedUsb_MayOnlyReportIn()
    {
        var usb = await _f.NewUsb("Suspended v2");
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/wifi-networks")).StatusCode);
        await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "SUSPENDED"), ("reason", "test")));
        foreach (var url in new[] { "/v2/wifi-networks", "/v2/directory", "/v2/config", "/v2/usb/inspections", "/v2/test-definitions" })
            Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.GetAsync(url)).StatusCode);
        foreach (var url in new[] { "/v2/usb/events", "/v2/usb/pin-reset", "/v2/usb/admin-authorization", "/v2/hardware/snapshots", "/v2/inspections/status" })
        {
            var (status, body) = await usb.Http.Send(HttpMethod.Post, url, "{}");
            Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("USB_NOT_ACTIVE", body["error"]);
        }
        var (beat, reply) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.OK, beat); Assert.Equal("SUSPENDED", reply["status"]);   // the USB learns why
    }

    [Fact]
    public async Task AnEnrollmentCodeMadeEarlier_DoesNotUndoASuspension_AndRevokingKeepsTheStatus()
    {
        var usb = await _f.NewUsb("Old code");
        await using var c = await _f.Db.OpenAsync();
        string code = (string)(await UsbEnrollment.CreateAsync(c, usb.Id, 60, "touhidul")).Body["code"];
        await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "test", "touhidul");
        Assert.Equal(400, (await UsbEnrollment.RedeemAsync(c, code, "203.0.113.50", "2.3.1")).Status);
        await UsbRegistry.SetStatusAsync(c, usb.Id, "LOST", "test", "touhidul");
        Assert.Equal(200, (await UsbRegistry.ReissueAsync(c, usb.Id, "revoked", "touhidul", keepStatus: true)).Status);
        Assert.Equal("LOST", await Sql.ScalarAsync(c, null, "SELECT status FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
    }

    /// <summary>The admin API only hears who its caller claims to be, so not even a claimed Super Admin may touch that role there.</summary>
    [Fact]
    public async Task TheAdminApi_CannotGiveOrTouchTheSuperAdminRole_WhoeverItClaimsToBe()
    {
        await using var c = await _f.Db.OpenAsync();
        await Sql.ExecAsync(c, null, "INSERT INTO users (user_id, name, role_code, employee_number) VALUES ('apiadmin', 'Api Admin', 'Admin', 'BBE-91001'), ('apiboss', 'Api Boss', 'Super Admin', 'BBE-91002') ON CONFLICT DO NOTHING");
        foreach (string actor in new[] { "apiboss", "apiadmin" })
        {
            var api = _f.Client(_f.AdminKey, actor);
            foreach (string role in new[] { "Super Admin", "super admin", " Super Admin " })
                Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsync("/v1/admin/users", JsonContent.Create(new { UserId = "apiadmin", Name = "Api Admin", Role = role, Active = true }))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsync("/v1/admin/users", JsonContent.Create(new { UserId = "apiboss", Name = "Api Boss", Role = "Technician", Active = true }))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.Send(HttpMethod.Post, "/v2/admin/employees/apiboss/active", "{\"active\":false}")).Status);
        }
        Assert.Equal("Admin", await Sql.ScalarAsync(c, null, "SELECT role_code FROM users WHERE user_id = 'apiadmin'"));
        Assert.Equal(true, await Sql.ScalarAsync(c, null, "SELECT active AND role_code = 'Super Admin' FROM users WHERE user_id = 'apiboss'"));
        Assert.Equal(HttpStatusCode.OK, (await _f.Client(_f.AdminKey, "apiadmin").Send(HttpMethod.Post, "/v2/admin/employees/apiadmin/active", "{\"active\":true}")).Status);
    }

    [Fact]
    public async Task WifiPasswords_GoOnlyToRegisteredUsbs()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.WorkstationKey).GetAsync("/v2/wifi-networks")).StatusCode);
        var usb = await _f.NewUsb("Wifi gate");
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/wifi-networks")).StatusCode);
    }

    [Fact]
    public async Task AnotherUsb_CannotAddEvents_OrRequeueItms_ForARecordItDidNotMake()
    {
        var a = await _f.NewUsb("Owner A");
        var b = await _f.NewUsb("Other B");
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "OWNEDBYA01", usb: a.Id));
        Assert.Equal(HttpStatusCode.Created, (await a.Http.Upload(s)).Status);

        var (ev, evBody) = await b.Http.Send(HttpMethod.Post, "/v2/inspections/" + s.InspectionId + "/revisions/" + s.Revision + "/events", "{\"events\":[]}");
        Assert.Equal(HttpStatusCode.Forbidden, ev);
        Assert.Equal("NOT_YOUR_RECORD", evBody["error"]);
        var (itms, _) = await b.Http.Send(HttpMethod.Post, "/v2/inspections/" + s.InspectionId + "/itms", "{\"requested_by\":\"someone else\"}");
        Assert.Equal(HttpStatusCode.Forbidden, itms);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await a.Http.Send(HttpMethod.Post, "/v2/inspections/" + s.InspectionId + "/itms", "{}")).Status);
    }

    [Fact]
    public async Task UsbReportedValues_AreHtmlEncoded_OnTheUsbPage()
    {
        var usb = await _f.NewUsb("Encoding");
        await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", PlatformTestKit.Obj(("app_version", "<style>x</style>")));
        const string password = "Pages-Test-Password-1";
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = password }));
        string html = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.DoesNotContain("<style>x</style>", html);
        Assert.Contains("&lt;style&gt;x&lt;/style&gt;", html);
    }

    [Fact]
    public async Task OldPasswordHashes_AreUpgradedAtSignIn()
    {
        const string password = "Upgrade-Test-Password-1";
        await using (var c = await _f.Db.OpenAsync())
        {
            await DashboardAuth.SetPasswordAsync(c, "touhidul", password, "test");
            byte[] salt = new byte[16];
            await Sql.ExecAsync(c, null, "UPDATE dashboard_credentials SET password_hash = @h, salt = @s, iterations = 210000 WHERE user_id = 'touhidul'",
                ("h", DashboardAuth.Hash(password, salt, 210_000)), ("s", Convert.ToBase64String(salt)));
            var (token, problem) = await DashboardAuth.SignInAsync(c, "touhidul", password);
            Assert.NotNull(token);
            Assert.Null(problem);
        }
        Assert.Equal(DashboardAuth.Iterations, await _f.ScalarAsync<int>("SELECT iterations FROM dashboard_credentials WHERE user_id = 'touhidul'"));
    }
}
