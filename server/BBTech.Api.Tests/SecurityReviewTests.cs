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
