using System.Net;
using System.Text.RegularExpressions;
using BBTech.Core.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>The bbtech Inspection Hub management pages, driven like a browser: sign in, open pages, submit forms.</summary>
public sealed class HubPagesTests : IClassFixture<ApiFixture>
{
    private const string Password = "correct horse battery";
    private readonly ApiFixture _f;
    public HubPagesTests(ApiFixture f) { _f = f; }

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var r = await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return b;
    }

    private static string Csrf(string html) => Regex.Match(html, "name=\"csrf\" value=\"([0-9a-f]{64})\"").Groups[1].Value;

    private static async Task<HttpResponseMessage> Post(HttpClient b, string url, string csrf, params (string, string)[] fields)
    {
        var d = fields.ToDictionary(x => x.Item1, x => x.Item2);
        if (csrf != null) d["csrf"] = csrf;
        return await b.PostAsync(url, new FormUrlEncodedContent(d));
    }

    [Fact]
    public async Task EveryManagementPage_Opens_AndIsBranded()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("Pages USB");
        foreach (var page in new[] { "/dashboard", "/dashboard/usbs", "/dashboard/usbs/" + usb.Id, "/dashboard/analytics?period=year", "/dashboard/sync",
                                     "/dashboard/itms", "/dashboard/recovery", "/dashboard/config", "/dashboard/updates", "/dashboard/employees",
                                     "/dashboard/audit", "/dashboard/settings", "/dashboard/analytics?period=custom&from=2025-01-01&to=2025-01-31" })
        {
            var r = await b.GetAsync(page);
            string html = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode == HttpStatusCode.OK, page + " → " + (int)r.StatusCode);
            Assert.Contains("bbtech Inspection Hub", html);
            Assert.DoesNotContain("<script>", html);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/usbs/BBT-USB-9999")).StatusCode);
    }

    [Fact]
    public async Task Forms_WithoutTheSessionToken_AreRefused()
    {
        var b = await SignedIn();
        var r = await Post(b, "/dashboard/usbs", null, ("label", "Forged"));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, "/dashboard/usbs", new string('a', 64), ("label", "Forged"))).StatusCode);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE label = 'Forged'"));
        // Signed out: redirected, nothing changes.
        var anon = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await Post(anon, "/dashboard/settings", "x", ("key", PlatformSettings.RelayEnabled), ("value", "true"))).StatusCode);
    }

    [Fact]
    public async Task RegisterEnrollRevoke_FromThePages_WithTheCodeShownOnceAndNoKeyEverShown()
    {
        var b = await SignedIn();
        string website = await _f.ItmsWebsite();                                     // 2.12.0: activation names the USB's ITMS website
        string csrf = Csrf(await b.GetStringAsync("/dashboard/usbs"));
        var reg = await Post(b, "/dashboard/usbs", csrf, ("label", "Page enrolled"), ("department", "Hardware"), ("assigned_to", "Bench 7"), ("connection", website));
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);                             // the USB's page with its first one-time code, in this response only
        string activated = await reg.Content.ReadAsStringAsync();
        string id = Regex.Match(activated, "Activated (BBT-USB-[0-9]+)").Groups[1].Value;
        string firstCode = Regex.Match(activated, "[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}").Value;
        Assert.NotEqual("", id); Assert.NotEmpty(firstCode);
        string detailUrl = "/dashboard/usbs/" + id;
        string detail = await b.GetStringAsync(detailUrl);
        Assert.Contains("Page enrolled", detail); Assert.DoesNotContain(firstCode, detail);
        Assert.Equal(website, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", id)));
        Assert.DoesNotContain("bbt_", detail);                                       // the USB key is never shown

        var codePage = await Post(b, "/dashboard/usbs/" + id + "/enrollment", csrf, ("minutes", "15"));
        string html = await codePage.Content.ReadAsStringAsync();
        string code = Regex.Match(html, "[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}").Value;
        Assert.NotEmpty(code);
        Assert.DoesNotContain(code, await b.GetStringAsync("/dashboard/usbs/" + id));    // shown in that response only

        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", code, "1.7.0", _f.Factory.CreateClient());
        Assert.Equal(id, enrolled.RegistrationId.ToString());
        var key = _f.Client(enrolled.ApiKey);
        Assert.Equal(HttpStatusCode.OK, (await key.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);

        var revoke = await Post(b, "/dashboard/usbs/" + id + "/revoke", csrf, ("reason", "USB left at customer site"));
        Assert.Contains("ok=1", revoke.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await key.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);
        string after = await b.GetStringAsync("/dashboard/usbs/" + id);
        Assert.Contains("REISSUED", after);
        Assert.Contains("USB left at customer site", after);
    }

    [Fact]
    public async Task ConfigurationSettingsAndEmployees_CanBeChangedFromThePages_AndAreAudited()
    {
        var b = await SignedIn();
        string csrf = Csrf(await b.GetStringAsync("/dashboard/config"));
        var pub = await Post(b, "/dashboard/config", csrf, ("scope", "ALL"), ("target", ""), ("s:" + RemoteSettings.SyncIntervalMinutes, "20"), ("s:" + RemoteSettings.RetentionKeepDays, ""), ("note", "pages test"));
        Assert.Contains("ok=1", pub.Headers.Location!.OriginalString);
        var bad = await Post(b, "/dashboard/config", csrf, ("scope", "ALL"), ("s:" + RemoteSettings.SyncIntervalMinutes, "2"));
        Assert.Contains("ok=0", bad.Headers.Location!.OriginalString);
        Assert.Contains("pages test", await b.GetStringAsync("/dashboard/config"));

        var set = await Post(b, "/dashboard/settings", csrf, ("key", PlatformSettings.RetentionDays), ("value", "45"));
        Assert.Contains("ok=1", set.Headers.Location!.OriginalString);
        var refused = await Post(b, "/dashboard/settings", csrf, ("key", "reporting.timezone"), ("value", "UTC"));
        Assert.Contains("ok=0", refused.Headers.Location!.OriginalString);
        Assert.Equal("45", await _f.ScalarAsync<string>("SELECT value FROM platform_settings WHERE key = @k", ("k", PlatformSettings.RetentionDays)));

        var emp = await Post(b, "/dashboard/employees", csrf, ("user_id", "nadia"), ("name", "Nadia"), ("role", "Technician"), ("departments", "Hardware"), ("active", "active"));
        Assert.Contains("ok=1", emp.Headers.Location!.OriginalString);
        Assert.Contains("Nadia", await b.GetStringAsync("/dashboard/employees"));

        string audit = await b.GetStringAsync("/dashboard/audit");
        Assert.Contains("REMOTE_CONFIG_PUBLISHED", audit);
        Assert.Contains("SETTING_CHANGED", audit);
    }

    [Fact]
    public async Task ThePlatformTwoPages_Open_TheirFormsPublish_AndNavigationHasNoDeadLinks()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("P2 Pages USB");
        foreach (var page in new[] { "/dashboard/general-testing", "/dashboard/inspections", "/dashboard/inspections?category=GENERAL&mode=CHECKLIST&q=x",
                                     "/dashboard/backups", "/dashboard/wifi", "/dashboard/activations", "/dashboard/departments", "/dashboard/departments/QC/checklist",
                                     "/dashboard/employees/kamal/history", "/dashboard/recovery" })
        {
            var r = await b.GetAsync(page);
            string html = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode == HttpStatusCode.OK, page + " → " + (int)r.StatusCode);
            Assert.DoesNotContain("<script>", html);
        }
        // Every navigation link leads to a page that opens.
        string home = await b.GetStringAsync("/dashboard");
        foreach (Match m in Regex.Matches(home, "<nav[^>]*>(.*?)</nav>", RegexOptions.Singleline))
            foreach (Match a in Regex.Matches(m.Groups[1].Value, "href=\"(/dashboard[^\"?]*)"))
                Assert.True((await b.GetAsync(a.Groups[1].Value)).StatusCode == HttpStatusCode.OK, a.Groups[1].Value);

        // The theme is a cookie; only local dashboard paths are accepted as the return address.
        var t = await b.GetAsync("/dashboard/theme?mode=dark&back=/dashboard/wifi");
        Assert.Equal("/dashboard/wifi", t.Headers.Location?.ToString());
        Assert.Contains("data-theme=\"dark\"", await b.GetStringAsync("/dashboard"));
        Assert.Equal("/dashboard", (await b.GetAsync("/dashboard/theme?mode=light&back=https://evil.example/")).Headers.Location?.ToString());
        Assert.Equal("/dashboard", (await b.GetAsync("/dashboard/theme?mode=light&back=//evil.example/")).Headers.Location?.ToString());

        // A checklist task, a General Testing change and a Wi-Fi network are published from the pages (with the session token).
        string csrf = Csrf(await b.GetStringAsync("/dashboard/departments/QC/checklist"));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, "/dashboard/departments/QC/checklist", csrf, ("name", "Test web task"), ("order", "5"), ("mandatory", "true"), ("evidence", "NONE"))).StatusCode);
        Assert.Contains("Test web task", await b.GetStringAsync("/dashboard/departments/QC/checklist"));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, "/dashboard/general-testing", csrf, ("id", "Keyboard"), ("department", "Hardware"), ("enabled", "true"), ("mandatory", "true"), ("order", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, "/dashboard/wifi", csrf, ("ssid", "TEST-WEB-WIFI"), ("security", "WPA2"), ("password", "test-only-web-pass"), ("active", "true"))).StatusCode);
        string wifi = await b.GetStringAsync("/dashboard/wifi");
        Assert.Contains("TEST-WEB-WIFI", wifi);
        Assert.DoesNotContain("test-only-web-pass", wifi);   // never shown again
        // Without the token nothing is published.
        Assert.NotEqual(HttpStatusCode.Redirect, (await Post(b, "/dashboard/wifi", null, ("ssid", "NO-TOKEN"), ("security", "OPEN"))).StatusCode);

        // A technician code is shown once on the USB page.
        csrf = Csrf(await b.GetStringAsync("/dashboard/usbs/" + usb.Id));
        string shown = await (await Post(b, "/dashboard/usbs/" + usb.Id + "/technician-code", csrf)).Content.ReadAsStringAsync();
        Assert.Contains("Technician code", shown);
        Assert.Matches("[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}", shown);
    }

    [Fact]
    public async Task RefusedUploads_AndWrongTechnicianCodes_AreLimitedRecorded_AndShownForAttention()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("P21 Attention USB");
        // A refused upload is answered as before and recorded (error code only) for the administrator.
        var (st, body) = await usb.Http.Send(HttpMethod.Post, "/v2/inspections", "{\"not\":\"a record\"}");
        Assert.Equal(HttpStatusCode.BadRequest, st);
        Assert.Equal("INVALID_RECORD", body["error"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'UPLOAD_REJECTED' AND detail = 'INVALID_RECORD'", ("r", usb.Id)));
        string home = await b.GetStringAsync("/dashboard");
        Assert.Contains("Needs attention", home);
        Assert.Matches("(?s)" + Regex.Escape(usb.Id) + ".{0,400}Uploads refused", home);

        // Wrong technician codes: 5 in 15 minutes, then refused with 429 even for a valid code.
        for (int i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/usb/admin-authorization", PlatformTestKit.Obj(("code", "WRNG-CODE-000" + i)))).Status);
        var (_, tcode) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/technician-code", "{}");
        var (limited, lb) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/admin-authorization", PlatformTestKit.Obj(("code", (string)tcode["code"])));
        Assert.Equal((HttpStatusCode)429, limited);
        Assert.Equal("TOO_MANY_ATTEMPTS", lb["error"]);

        // System health shows real facts and no secret values.
        string health = await b.GetStringAsync("/dashboard/health");
        Assert.Contains("Migrations applied", health);
        Assert.Contains("Refused uploads (24 h)", health);
        Assert.Contains("ITMS relay", health);
        Assert.DoesNotContain("Password=", health);
        Assert.DoesNotContain(_f.AdminKey, health);
    }

    [Fact]
    public async Task AnEarlierChecklistVersion_CanBeRestored_AsANewVersion_WithoutRewritingHistory()
    {
        var b = await SignedIn();
        Assert.Equal(HttpStatusCode.OK, (await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/departments",
            PlatformTestKit.Obj(("code", "P21 Restore"), ("name", "P21 Restore"), ("workflow", "CHECKLIST"), ("sort_order", 90L)))).Status);
        string page = "/dashboard/departments/" + Uri.EscapeDataString("P21 Restore") + "/checklist";
        string csrf = Csrf(await b.GetStringAsync(page));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, page, csrf, ("name", "First task"), ("order", "1"), ("mandatory", "true"), ("evidence", "NONE"))).StatusCode);
        int withOne;
        await using (var c = await _f.Db.OpenAsync()) withOne = (await TestDefinitionStore.CurrentAsync(c)).Version;
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, page, csrf, ("name", "Second task"), ("order", "2"), ("mandatory", "true"), ("evidence", "NONE"))).StatusCode);
        await using (var c = await _f.Db.OpenAsync())
            Assert.Equal(2, DepartmentChecklist.For(await TestDefinitionStore.CurrentAsync(c), "P21 Restore").Count);
        Assert.Contains("Configuration versions", await b.GetStringAsync(page));

        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, page + "/restore", csrf, ("version", withOne.ToString()))).StatusCode);
        await using (var c = await _f.Db.OpenAsync())
        {
            var now = await TestDefinitionStore.CurrentAsync(c);
            Assert.True(now.Version > withOne + 1);                                // a new version, not a rewind
            var items = DepartmentChecklist.For(now, "P21 Restore");
            Assert.Single(items);
            Assert.Equal("First task", items[0].Definition.Name);
            Assert.NotNull(await TestDefinitionStore.VersionAsync(c, withOne + 1)); // the later version is still stored
        }
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'TEST_DEFINITIONS_RESTORED' AND new_value = @v", ("v", "content of version " + withOne)));
    }
}
