using System.Net;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.7.0: USB groups, the employee trends, and the page's own dialogs and messages. 2.12.0: a group only keeps USBs
/// together; it decides nothing about where a USB sends. Every address and key is a made-up test value.
/// </summary>
[Collection("itms-integration")]
public sealed class UsbGroupTests : IClassFixture<ApiFixture>
{
    private const string GroupKey = "test-only-group-key-0123456789ab", OwnKey = "test-only-own-key-ba9876543210ab", Password = "a long test password 2";
    private readonly ApiFixture _f;
    public UsbGroupTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser Viewer = new() { UserId = "viewer", Name = "Viewer", Role = "Viewer", RoleIsAdmin = false, Active = true };

    private async Task<string> Profile(string name, string environment, string url, string key)
    {
        await using var c = await _f.Db.OpenAsync();
        var made = await IntegrationStore.CreateAsync(c, name, "ITMS", environment, Boss);
        Assert.Equal(200, made.Status);
        string code = (string)made.Body["code"];
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, url, environment, false, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, code, new HttpClient(new AcceptsTheKey()), Boss)).Status);   // a connection is switched on only after a test that succeeded
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return code;
    }

    /// <summary>Stands in for an ITMS website during the connection test: the key is accepted, the empty test body refused (422). Nothing leaves this process.</summary>
    private sealed class AcceptsTheKey : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{}") });
    }

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        Assert.Equal(HttpStatusCode.Redirect, (await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }))).StatusCode);
        return b;
    }

    private static string Csrf(string html) => Regex.Match(html, "name=\"csrf\" value=\"([0-9a-f]{64})\"").Groups[1].Value;
    private static Task<HttpResponseMessage> Post(HttpClient b, string url, string csrf, params (string, string)[] fields)
    {
        var d = fields.ToDictionary(x => x.Item1, x => x.Item2); d["csrf"] = csrf;
        return b.PostAsync(url, new FormUrlEncodedContent(d));
    }

    [Fact]
    public async Task AGroup_IsNamedOnce_AndOnlyAdministratorsChangeIt()
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(403, (await UsbGroups.CreateAsync(c, "Rules bench", "", Viewer)).Status);
        Assert.Equal(400, (await UsbGroups.CreateAsync(c, "x", "", PlainAdmin)).Status);
        var made = await UsbGroups.CreateAsync(c, "Rules bench", "first floor", PlainAdmin);
        Assert.Equal(200, made.Status);
        int id = Convert.ToInt32(made.Body["group_id"]);
        Assert.Equal(409, (await UsbGroups.CreateAsync(c, "rules BENCH", "", PlainAdmin)).Status);
        Assert.Equal(403, (await UsbGroups.UpdateAsync(c, id, "Rules bench A", "first floor", Viewer)).Status);
        Assert.Equal(409, (await UsbGroups.UpdateAsync(c, id, "Rules bench", "first floor", PlainAdmin)).Status);
        Assert.Equal(200, (await UsbGroups.UpdateAsync(c, id, "Rules bench A", "first floor", PlainAdmin)).Status);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_GROUP_CREATED' AND new_value = 'Rules bench'"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_GROUP_CHANGED' AND new_value = 'Rules bench A'"));
    }

    [Fact]
    public async Task AUsbSendsOnlyToItsOwnItmsWebsite_AGroupNeverDecidesOrGrantsIt_AndMovingBetweenGroupsChangesNothing()
    {
        string legacy = await Profile("Order group staging", "staging", "https://group-staging.example.test", GroupKey);
        string ownProfile = await Profile("Order own production", "production", "https://own-itms.example.test", OwnKey);
        var a = await _f.NewUsb("group member a");
        var b = await _f.NewUsb("group member b");
        await using var c = await _f.Db.OpenAsync();
        int id = Convert.ToInt32((await UsbGroups.CreateAsync(c, "Order bench", "", PlainAdmin)).Body["group_id"]);
        // Before 2.12 a group could have a profile. The column is still there and no function writes it any more, so the
        // value of such a group is written directly: it must decide nothing.
        Assert.Equal(1, await _f.ExecAsync("UPDATE usb_groups SET integration_code = @p WHERE group_id = @g", ("p", legacy), ("g", id)));
        async Task<string> Destination(string usb) => (string)(await ItmsPermission.ProfileOfAsync(c, usb))?["code"];
        async Task<string> Stored(string usb) => await _f.ScalarAsync<object>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb)) as string;

        Assert.Equal(403, (await UsbGroups.AssignAsync(c, a.Id, id, Viewer)).Status);
        Assert.Equal(404, (await UsbGroups.AssignAsync(c, a.Id, 999999, PlainAdmin)).Status);
        // A move between groups changes nothing about where a USB sends, so an administrator may make it.
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, a.Id, id, PlainAdmin)).Status);
        Assert.Equal(409, (await UsbGroups.AssignAsync(c, a.Id, id, PlainAdmin)).Status);
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, b.Id, id, PlainAdmin)).Status);

        // Joining a group grants nothing and resolves nothing: the USB has no ITMS website and may not send.
        Assert.Null(await Destination(a.Id)); Assert.Null(await Stored(a.Id));
        Assert.False(await _f.ScalarAsync<bool>("SELECT itms_submit FROM usb_devices WHERE registration_id = @r", ("r", a.Id)));
        var (status, body) = await a.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("ITMS_NOT_PERMITTED", body["error"]); Assert.DoesNotContain("api_key", body.Keys);
        Assert.Equal("NOT_PERMITTED", (await ItmsPermission.ReadinessAsync(c, a.Id)).Reason);

        // Its own ITMS website, assigned by a Super Admin only; the other member of the group is untouched.
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, a.Id, ownProfile, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, a.Id, ownProfile, Boss)).Status);
        Assert.Equal(OwnKey, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        Assert.Null(await Destination(b.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await b.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);

        // Leaving the group, joining another, coming back: the USB keeps sending to its own ITMS website and to no other.
        int other = Convert.ToInt32((await UsbGroups.CreateAsync(c, "Order bench 2", "", PlainAdmin)).Body["group_id"]);
        foreach (int g in new[] { 0, other, id })
        {
            Assert.Equal(200, (await UsbGroups.AssignAsync(c, a.Id, g, PlainAdmin)).Status);
            Assert.Equal(ownProfile, await Stored(a.Id)); Assert.Equal(ownProfile, await Destination(a.Id));
            Assert.Equal(OwnKey, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        }
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_CREDENTIAL_DELIVERED' AND detail LIKE '%' || @p || '%'", ("r", a.Id), ("p", legacy)));

        // The website taken away: the USB stops sending, although it is still in the group.
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, a.Id, "", Boss)).Status);
        Assert.Null(await Destination(a.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);

        // A group with members cannot be archived.
        Assert.Equal(409, (await UsbGroups.ArchiveAsync(c, id, PlainAdmin)).Status);
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, a.Id, 0, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, b.Id, ownProfile, Boss)).Status);
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, b.Id, 0, PlainAdmin)).Status);
        Assert.Equal(ownProfile, await Destination(b.Id));
        Assert.Equal(200, (await UsbGroups.ArchiveAsync(c, id, PlainAdmin)).Status);
        Assert.Equal(404, (await UsbGroups.AssignAsync(c, a.Id, id, PlainAdmin)).Status);            // an archived group takes no member
        Assert.Equal(200, (await UsbGroups.CreateAsync(c, "Order bench", "", PlainAdmin)).Status);     // and frees its name
        // The connection the group once named was never in use by it: it can be removed.
        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, legacy, Boss)).Status);

        Assert.Equal(5L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'GROUP_CHANGED'", ("r", a.Id)));
        Assert.Equal(5L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_GROUP_MEMBER' AND target = @r", ("r", a.Id)));
        // Nothing else about the USB moved.
        Assert.Equal("ACTIVE", await _f.ScalarAsync<string>("SELECT status FROM usb_devices WHERE registration_id = @r", ("r", a.Id)));
    }

    [Fact]
    public async Task TheGroupPages_Work_FromCreationToArchive()
    {
        var usb = await _f.NewUsb("page group member");
        var b = await SignedIn();
        string list = await b.GetStringAsync("/dashboard/usb-groups");
        Assert.Contains("<h3 id=\"add\">Create a group</h3>", list);
        Assert.Matches("<nav class=\"tabs\"[^>]*>.*href=\"/dashboard/usb-groups\"", list.Replace("\n", " "));

        var made = await Post(b, "/dashboard/usb-groups", Csrf(list), ("name", "Page bench"), ("description", "made by a test"));
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        string path = made.Headers.Location.OriginalString.Split('?')[0];
        Assert.Matches("^/dashboard/usb-groups/\\d+$", path);
        string page = await b.GetStringAsync(path);
        Assert.Contains("Page bench", page); Assert.Contains("No USB is in this group.", page);

        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, path + "/members", Csrf(page), ("usb", usb.Id))).StatusCode);
        page = await b.GetStringAsync(path);
        Assert.Contains("href=\"/dashboard/usbs/" + usb.Id + "\"", page);
        Assert.Contains("data-confirm=\"Take " + usb.Id + " out of Page bench?", page);

        // The USB's own page and the USB list name the group.
        string own = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("<h3 id=\"group\">Group</h3>", own); Assert.Contains(">Page bench</a>", own);
        Assert.Contains(">Page bench</a>", await b.GetStringAsync("/dashboard/usbs?q=Page+bench"));

        // Archiving is refused while it has a member, and says so.
        var no = await Post(b, path + "/archive", Csrf(page));
        Assert.Contains("ok=0", no.Headers.Location.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, "/dashboard/usbs/" + usb.Id + "/group", Csrf(own), ("group", "0"), ("back", path))).StatusCode);
        var yes = await Post(b, path + "/archive", Csrf(page));
        Assert.StartsWith("/dashboard/usb-groups?ok=1", yes.Headers.Location.OriginalString);
        Assert.Contains("Archived groups (", await b.GetStringAsync("/dashboard/usb-groups"));

        // A form without the page's token changes nothing.
        Assert.NotEqual(HttpStatusCode.Redirect, (await b.PostAsync("/dashboard/usb-groups", new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "No token" }))).StatusCode);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_groups WHERE name = 'No token'"));
    }

    [Fact]
    public async Task ThePerformancePage_ShowsATrendAndPassRate_AndAnEmployeesPageShowsOutcomesPerDay()
    {
        var b = await SignedIn();
        string html = await b.GetStringAsync("/dashboard/performance?period=year");
        Assert.Contains("Employee performance", html);
        if (html.Contains("<table"))
        {
            Assert.Contains(">Trend<", html); Assert.Contains(">Pass rate<", html);
            Assert.Matches("<svg class=\"spark\" viewBox=\"0 0 96 26\" role=\"img\" aria-label=\"Inspections over [^\"]+\">", html);
            var m = Regex.Match(html, "href=\"(/dashboard/employees/[^\"]+/history[^\"]*)\"");
            if (m.Success)
            {
                string one = await b.GetStringAsync(WebUtility.HtmlDecode(m.Groups[1].Value));
                Assert.Contains("Outcome per ", one);
                Assert.True(one.Contains("<div class=\"chart outcome\">") || one.Contains("No inspections in this time."));
            }
        }
        Assert.DoesNotContain(" style=\"", html);
    }

    [Fact]
    public void Sparklines_AndBuckets_AreDrawnFromTheNumbersGiven()
    {
        var p = ReportPeriod.Parse("custom", "2026-12-01", "2026-12-05", new DateOnly(2026, 12, 19));
        var buckets = DashboardPages.Buckets(p, new Dictionary<DateOnly, long> { [new DateOnly(2026, 12, 2)] = 3, [new DateOnly(2026, 12, 5)] = 1, [new DateOnly(2026, 11, 30)] = 9 });
        Assert.Equal(new long[] { 0, 3, 0, 0, 1 }, buckets);
        string svg = DashboardPages.Spark(buckets, "Inspections");
        Assert.Contains("aria-label=\"Inspections: 4 in all, at most 3\"", svg);
        Assert.Contains("<polyline points=\"3,23 25.5,3 48,23 70.5,23 93,16.3\"/>", svg);
        Assert.Equal("", DashboardPages.Spark(new List<long>(), "x"));
        Assert.DoesNotContain("style", svg);
    }

    [Fact]
    public void Initials_UseLettersOnly()
    {
        Assert.Equal("RC", DashboardPages.Initials("Release Check (temporary)"));
        Assert.Equal("TR", DashboardPages.Initials("Touhidul Islam Rukon"));
        Assert.Equal("JI", DashboardPages.Initials("jimmy"));
        Assert.Equal("?", DashboardPages.Initials(" ( ) "));
    }

    [Fact]
    public async Task Dialogs_AndMessages_AreAnEnhancement_ThePageStillCarriesBoth()
    {
        var http = _f.Factory.CreateClient();
        string js = await http.GetStringAsync("/dashboard/assets/hub.js"), css = await http.GetStringAsync("/dashboard/assets/hub.css");
        Assert.Contains("showModal()", js); Assert.Contains("window.confirm(ask)", js);        // the browser's own question remains the fallback
        Assert.Contains("'toasts'", js); Assert.Contains("searchParams.delete('msg')", js);
        Assert.DoesNotContain("innerHTML", js); Assert.DoesNotContain("eval(", js);
        Assert.Contains("dialog.ask", css); Assert.Contains(".toast", css);
        Assert.Contains("@media (prefers-reduced-motion:no-preference){", css);                 // every animation sits inside it
        Assert.DoesNotContain("animation:", css.Substring(0, css.IndexOf("@media (prefers-reduced-motion:no-preference){", StringComparison.Ordinal)));
        // Without the script the result of an action is still in the page.
        var b = await SignedIn();
        string page = await b.GetStringAsync("/dashboard/usb-groups?ok=0&msg=A+group+with+this+name+already+exists.");
        Assert.Contains("<p class=\"bad notice\" role=\"alert\">", page); Assert.Contains("A group with this name already exists.", page);
    }
}
