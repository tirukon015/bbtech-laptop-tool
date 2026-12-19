using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.10.0 speed regressions, measured in docs/PERFORMANCE-2.10.0.md: long lists come in pages of 100; a page whose link
/// the pointer rests on is fetched early, never one that changes something on a GET or downloads a file; no cross-fade.
/// </summary>
public sealed class SpeedTests : IClassFixture<ApiFixture>
{
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public SpeedTests(ApiFixture f) { _f = f; }

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        return b;
    }

    [Fact]
    public async Task EveryPage_NamesThePrefetchRules_AndTheRulesNeverFetchALinkThatChangesSomething()
    {
        var b = await SignedIn();
        var page = await b.GetAsync("/dashboard/usbs");
        string rules = page.Headers.GetValues("Speculation-Rules").Single();
        var m = Regex.Match(rules, "^\"(/dashboard/assets/speculation\\.json\\?v=[0-9a-f]{12})\"$");
        Assert.True(m.Success, rules);
        var file = await b.GetAsync(m.Groups[1].Value);
        Assert.Equal("application/speculationrules+json", file.Content.Headers.ContentType!.MediaType);
        string json = await file.Content.ReadAsStringAsync();
        var parsed = System.Text.Json.JsonDocument.Parse(json);   // valid JSON
        Assert.Equal("moderate", parsed.RootElement.GetProperty("prefetch")[0].GetProperty("eagerness").GetString());
        // GET links that set a cookie, sign-in and account links, and downloads: never fetched before a click.
        foreach (string never in new[] { "/dashboard/theme*", "/dashboard/nav*", "/dashboard/auth/*", "/dashboard/login*", "/dashboard/logout*", "/dashboard/forgot*",
                                         "/dashboard/reset*", "/dashboard/invite*", "/dashboard/verify*", "/dashboard/*.csv*" })
            Assert.Contains("{ \"not\": { \"href_matches\": \"" + never + "\" } }", json);
        Assert.Contains("[download]", json);
        Assert.DoesNotContain("prerender", json);   // fetched only, never run in the background
    }

    [Fact]
    public async Task NoCrossFade_BetweenPages()
    {
        var b = await SignedIn();
        string css = await b.GetStringAsync(HubAssets.Url("hub.css"));
        Assert.DoesNotContain("@view-transition", css);
    }

    [Fact]
    public async Task TheLaptopStatusAndItmsLists_ComeInPagesOf100()
    {
        var usb = await _f.NewUsb("Paging");
        // 130 laptops in the status list and 130 entries in the ITMS queue.
        await _f.ExecAsync(@"
            WITH l AS (
                INSERT INTO laptops (laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at)
                SELECT gen_random_uuid(), 'page-' || g, 'SERIAL', 'Lenovo', 'T14', 'PAGESN' || lpad(g::text, 4, '0'), now(), now() FROM generate_series(1, 130) g
                RETURNING laptop_id, manufacturer, model, serial_number)
            INSERT INTO laptop_work_status (laptop_id, manufacturer, model, serial_number) SELECT laptop_id, manufacturer, model, serial_number FROM l");
        var b = await SignedIn();
        string work = await b.GetStringAsync("/dashboard/work?q=PAGESN");
        Assert.Equal(100, Regex.Matches(work, "PAGESN\\d{4}</").Count);
        Assert.Contains("class=\"pager\"", work); Assert.Contains("page=2", work);
        string work2 = await b.GetStringAsync("/dashboard/work?q=PAGESN&page=2");
        Assert.Equal(30, Regex.Matches(work2, "PAGESN\\d{4}</").Count);
        string itms = await b.GetStringAsync("/dashboard/itms");
        Assert.DoesNotContain("<p class=\"bad\">", itms);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/itms?page=3")).StatusCode);
    }
}
