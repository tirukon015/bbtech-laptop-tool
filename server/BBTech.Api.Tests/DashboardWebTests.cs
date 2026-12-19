using System.Net;
using BBTech.Core.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BBTech.Api.Tests;

public sealed class DashboardWebTests : IClassFixture<ApiFixture>
{
    private const string Password = "correct horse battery";
    private readonly ApiFixture _f;
    public DashboardWebTests(ApiFixture f) { _f = f; }

    private HttpClient Browser() => _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private async Task SetPassword(string user = "touhidul")
    {
        await using var c = await _f.Db.OpenAsync();
        await DashboardAuth.SetPasswordAsync(c, user, Password, "test");
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient b, string user, string password) =>
        b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = password }));

    [Fact]
    public async Task SiteRoot_OpensTheHub_ThroughSignIn()
    {
        var b = Browser();
        var root = await b.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal("/dashboard", root.Headers.Location?.OriginalString);
        var dash = await b.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, dash.StatusCode);
        Assert.StartsWith("/dashboard/login", dash.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task PagesRedirectToSignIn_UntilAnAdminSignsIn()
    {
        var b = Browser();
        var r = await b.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/dashboard/login", r.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard/list?figure=total_inspections")).StatusCode);

        await SetPassword();
        var ok = await SignIn(b, "touhidul", Password);
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        string cookie = ok.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, cookie);

        var page = await b.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Unique laptops", await page.Content.ReadAsStringAsync());
        Assert.Contains("default-src 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-store", page.Headers.CacheControl!.ToString());

        await b.PostAsync("/dashboard/logout", null);
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard")).StatusCode);
    }

    [Fact]
    public async Task WrongPasswords_LockTheAccount_AndMessagesDoNotRevealWhichPartWasWrong()
    {
        await SetPassword("touhidul");
        var b = Browser();
        var unknown = await (await SignIn(b, "nobody", "whatever-whatever")).Content.ReadAsStringAsync();
        var wrong = await SignIn(b, "touhidul", "wrong password!!");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains("Sign-in failed", unknown);
        Assert.Contains("Sign-in failed", await wrong.Content.ReadAsStringAsync());
        for (int i = 0; i < DashboardAuth.MaxFailures; i++) await SignIn(b, "touhidul", "wrong password!!");
        var locked = await SignIn(b, "touhidul", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains("After 5 wrong passwords", await locked.Content.ReadAsStringAsync());   // the same words as for an unknown ID
        await SetPassword("touhidul"); // an administrator resetting the password clears the lock
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(b, "touhidul", Password)).StatusCode);
    }

    [Fact]
    public async Task OnlyAdministratorsCanHaveADashboardPassword_AndShortPasswordsAreRefused()
    {
        await using var c = await _f.Db.OpenAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DashboardAuth.SetPasswordAsync(c, "kamal", Password, "test"));
        await Assert.ThrowsAsync<ArgumentException>(() => DashboardAuth.SetPasswordAsync(c, "touhidul", "short", "test"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_credentials WHERE password_hash LIKE '%' || @p || '%'", ("p", Password)));
    }

    [Fact]
    public async Task HostileTextInARecord_IsShownAsText()
    {
        var usb = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "XSSTEST001", usb: usb.Id, op: "<script>alert(1)</script>"));
        await usb.Http.Upload(s);
        await SetPassword();
        var b = Browser();
        await SignIn(b, "touhidul", Password);
        string list = await b.GetStringAsync("/dashboard/list?figure=total_inspections&period=year");
        string detail = await b.GetStringAsync("/dashboard/inspections/" + s.InspectionId);
        Assert.DoesNotContain("<script>alert(1)</script>", list);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", list);
        Assert.DoesNotContain("<script>", detail);
        Assert.Contains("2 Backed up to bbtech Inspection Hub", detail);
    }

    [Fact]
    public async Task ListPageLength_MatchesTheOverviewFigure()
    {
        var usb = await _f.NewUsb();
        await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "PAGECOUNT1", usb: usb.Id, completed: new DateTime(2024, 3, 3, 4, 0, 0, DateTimeKind.Utc))));
        await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "PAGECOUNT1", usb: usb.Id, completed: new DateTime(2024, 3, 4, 4, 0, 0, DateTimeKind.Utc))));
        await SetPassword();
        var b = Browser();
        await SignIn(b, "touhidul", Password);
        string q = "&period=custom&from=2024-03-01&to=2024-03-31";
        Assert.Contains("<h2>2 total inspections", await b.GetStringAsync("/dashboard/list?figure=total_inspections" + q));
        Assert.Contains("<h2>1 unique laptops", await b.GetStringAsync("/dashboard/list?figure=unique_laptops" + q));
    }

    [Fact]
    public async Task EveryPage_IsBrandedBbtechInspectionHub_IncludingErrors()
    {
        var b = Browser();
        string login = await b.GetStringAsync("/dashboard/login");
        Assert.Contains("<title>Sign in · bbtech Inspection Hub</title>", login);
        Assert.Contains("<meta name=\"application-name\" content=\"bbtech Inspection Hub\">", login);
        Assert.Contains("<span class=\"lgn-identity__name\">bbtech Inspection Hub</span>", login);
        Assert.Contains("<footer", login);

        await SetPassword();
        await SignIn(b, "touhidul", Password);
        string overview = await b.GetStringAsync("/dashboard");
        Assert.Contains("<b class=\"brand\">bbtech<small>Inspection Hub</small></b>", overview);
        Assert.Contains(" · bbtech Inspection Hub</title>", overview);

        var missing = await b.GetAsync("/dashboard/inspections/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("bbtech Inspection Hub", await missing.Content.ReadAsStringAsync());
        var nowhere = await b.GetAsync("/dashboard/no-such-page");
        Assert.Equal(HttpStatusCode.NotFound, nowhere.StatusCode);
        Assert.Contains("Not found", await nowhere.Content.ReadAsStringAsync());

        foreach (var page in new[] { login, overview })
            foreach (var wrong in new[] { "BBTech Inspection Hub", "BBTECH Inspection Hub", "Bbtech Inspection Hub", "USB Dashboard" })
                Assert.DoesNotContain(wrong, page);
    }

    [Fact]
    public void PublicAddress_IsConfiguration_AndMustBeHttps()
    {
        Assert.Null(new InspectionHubOptions { PublicBaseUrl = "https://inspection.example.test" }.Problem());
        Assert.Null(new InspectionHubOptions { PublicBaseUrl = "" }.Problem());
        Assert.Null(new InspectionHubOptions { PublicBaseUrl = "http://localhost:5080" }.Problem());
        Assert.NotNull(new InspectionHubOptions { PublicBaseUrl = "http://inspection.example.test" }.Problem());
        Assert.NotNull(new InspectionHubOptions { PublicBaseUrl = "https://inspection.example.test/hub" }.Problem());
        Assert.Equal("bbtech Inspection Hub", InspectionHub.Name);
    }
}
