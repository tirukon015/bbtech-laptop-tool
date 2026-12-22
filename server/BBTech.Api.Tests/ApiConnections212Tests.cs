using System.Net;
using System.Text.RegularExpressions;
using BBTech.Core.Integration;
using BBTech.Core.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.12.0: three ITMS websites on one API Connections page, one of them per USB, chosen by a Super Admin only. The
/// Laptop Tool gets the address and key of its own website and of no other, sends by itself, and a waiting laptop is
/// never moved to another website. The three "ITMS websites" here are one in-process stand-in that knows three hosts,
/// each with its own key; every address and key is a made-up test value and nothing leaves this process.
/// </summary>
[Collection("itms-integration")]
public sealed class ApiConnections212Tests : IClassFixture<ApiFixture>
{
    private const string Password = "a long test password 1";
    private const string HouseUrl = "https://house-itms.example.test", OwnUrl = "https://own-itms.example.test", VercelUrl = "https://vercel-itms.example.test";
    private const string HouseKey = "test-only-house-key-0123456789aaaa", OwnKey = "test-only-own-key-0123456789bbbbbb", VercelKey = "test-only-vercel-key-0123456789cccc";
    private readonly ApiFixture _f;
    public ApiConnections212Tests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    /// <summary>Three ITMS installations: the same API, a different key each. Records everything it is sent.</summary>
    private sealed class ThreeItms : HttpMessageHandler
    {
        public readonly Dictionary<string, string> Keys = new() { ["house-itms.example.test"] = HouseKey, ["own-itms.example.test"] = OwnKey, ["vercel-itms.example.test"] = VercelKey };
        public readonly List<(string Host, string Key, string Body)> Seen = new();
        public readonly Dictionary<string, HashSet<string>> Stored = new();
        public string Offline = "";   // a host that does not answer
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string host = request.RequestUri!.Host, key = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null, body = await request.Content!.ReadAsStringAsync(ct);
            if (host == Offline || !Keys.ContainsKey(host)) throw new HttpRequestException("connection refused");
            Assert.Equal("https", request.RequestUri.Scheme); Assert.Equal("/api/devices/requests", request.RequestUri.AbsolutePath);
            lock (Seen) Seen.Add((host, key, body));
            if (key != Keys[host]) return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"code\":\"UNAUTHORIZED\"}") };
            if (body == "{}") return new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{\"code\":\"INVALID\"}") };
            string id = (string)((Dictionary<string, object>)CanonicalJson.Parse(body))["request_id"];
            bool again;
            lock (Stored) { if (!Stored.TryGetValue(host, out var set)) Stored[host] = set = new HashSet<string>(); again = !set.Add(id); }
            return new HttpResponseMessage(again ? HttpStatusCode.OK : HttpStatusCode.Created) { Content = new StringContent("{\"success\":true,\"request_no\":1,\"status\":\"" + (again ? "already_received" : "received") + "\"}") };
        }
    }

    private static readonly SemaphoreSlim Once = new(1, 1);
    private static string _house, _own, _vercel;

    /// <summary>The three connections, added through the same store call the page uses, tested against the stand-in and switched on. Once per class.</summary>
    private async Task<(string House, string Own, string Vercel)> Three()
    {
        await Once.WaitAsync();
        try
        {
            if (_house != null && await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE code = @c", ("c", _house)) == 1) return (_house, _own, _vercel);
            await using var c = await _f.Db.OpenAsync();
            var http = new HttpClient(new ThreeItms());
            async Task<string> Add(string name, string env, string url, string key)
            {
                var r = await ItmsConnections.SaveAsync(c, http, null, name, env, url, key, false, Boss);
                Assert.Equal(200, r.Status); Assert.Equal(true, r.Body["test_ok"]); Assert.Equal(false, r.Body["enabled"]);   // a new connection is never switched on by saving
                string code = (string)r.Body["code"];
                Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
                return code;
            }
            _house = await Add("House Test", "test", HouseUrl, HouseKey);
            _own = await Add("Own Server Production", "production", OwnUrl, OwnKey);
            _vercel = await Add("Vercel Production", "production", VercelUrl, VercelKey);
            return (_house, _own, _vercel);
        }
        finally { Once.Release(); }
    }

    private async Task<(string Id, string Key, HttpClient Http)> UsbFor(string label, string connection)
    {
        var usb = await _f.NewUsb(label);
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, connection, Boss)).Status);
        return usb;
    }

    private async Task<(HttpClient Browser, string Csrf)> SignedIn(WebApplicationFactory<Program> app, string user, string role)
    {
        await using (var c = await _f.Db.OpenAsync())
        {
            if (user != "touhidul") Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = user, EmployeeNumber = user.ToUpperInvariant(), Name = "Person " + user, Role = role }, "test"));
            await DashboardAuth.SetPasswordAsync(c, user, Password, "test");
        }
        var b = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/account");   // a page every signed-in person has a form on
        return (b, Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> Post(HttpClient b, string csrf, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

    private static string Told(HttpResponseMessage r) => Uri.UnescapeDataString(r.Headers.Location?.OriginalString ?? "");

    private WebApplicationFactory<Program> AppWith(HttpMessageHandler itms) =>
        _f.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new IntegrationHttp(new HttpClient(itms)))));

    // ---- The one API Connections page ----

    [Fact]
    public async Task OnOnePage_ASuperAdminAddsTestsAndEnablesAConnection_AndTheKeyIsNeverShownAgain()
    {
        var itms = new ThreeItms();
        itms.Keys["page-itms.example.test"] = "test-only-page-key-0123456789dddd";
        using var app = AppWith(itms);
        var (b, csrf) = await SignedIn(app, "touhidul", "Super Admin");

        string form = await b.GetStringAsync("/dashboard/connect/new");
        foreach (string field in new[] { "name=\"name\"", "name=\"environment\"", "name=\"base_url\"", "name=\"secret\"", "name=\"same_network\"" }) Assert.Contains(field, form);
        Assert.Single(Regex.Matches(form, "<form [^>]*action=\"/dashboard/connect/new\""));   // one form, one step
        Assert.DoesNotContain("Step ", form); Assert.DoesNotContain("name=\"auth_type\"", form); Assert.DoesNotContain("name=\"kind\"", form);

        // A wrong key: saved, tested at once, refused by the website, and so it stays switched off and cannot be enabled.
        var r = await Post(b, csrf, "/dashboard/connect/new", ("name", "Page Staging"), ("environment", "staging"), ("base_url", "https://page-itms.example.test/"), ("secret", "test-only-wrong-key-0123456789zzzz"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("ok=0", Told(r)); Assert.Contains("Incorrect API key", Told(r));
        string code = Regex.Match(Told(r), "/dashboard/connect/([a-z0-9-]+)\\?").Groups[1].Value;
        Assert.Equal("page-staging", code);
        Assert.Equal("False|False", await _f.ScalarAsync<string>("SELECT enabled::text || '|' || last_test_ok::text FROM integrations WHERE code = @c", ("c", code)), true);
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/enable")));
        Assert.Contains("API key refused", await b.GetStringAsync("/dashboard/connect"));

        // The right key (the name, environment and address stay as they are): tested, accepted, still off until Enable.
        r = await Post(b, csrf, "/dashboard/connect/" + code, ("name", "Page Staging"), ("environment", "staging"), ("base_url", "https://page-itms.example.test"), ("secret", "test-only-page-key-0123456789dddd"));
        Assert.Contains("ok=1", Told(r)); Assert.Contains("accepted the API key", Told(r)); Assert.Contains("press Enable", Told(r));
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", code)));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/enable")));
        Assert.True(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", code)));

        // What the website was asked: an empty request with this connection's key, nothing it could store.
        Assert.All(itms.Seen, s => Assert.Equal("{}", s.Body));
        Assert.Equal("test-only-page-key-0123456789dddd", itms.Seen.Last().Key);

        // The list and the connection's own page: name, environment, address, state. Never the key, and no second settings page.
        string list = await b.GetStringAsync("/dashboard/connect"), detail = await b.GetStringAsync("/dashboard/connect/" + code);
        Assert.Contains("Page Staging", list); Assert.Contains("https://page-itms.example.test", list); Assert.Contains("Connected", list); Assert.Contains("STAGING", list.ToUpperInvariant());
        foreach (string page in new[] { list, detail, form }) { Assert.DoesNotContain("0123456789dddd", page); Assert.DoesNotContain("0123456789zzzz", page); }
        Assert.Contains("dddd", detail);   // only the last four characters, so two keys can be told apart
        string stored = await _f.ScalarAsync<string>("SELECT secret FROM integrations WHERE code = @c", ("c", code));
        Assert.StartsWith("dp1:", stored); Assert.DoesNotContain("page-key", stored);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE (old_value || new_value || details || target) LIKE '%0123456789dddd%' OR (old_value || new_value || details || target) LIKE '%0123456789zzzz%'"));
        foreach (string action in new[] { "API_PROFILE_CREATED", "API_CREDENTIAL_SET", "API_CREDENTIAL_ROTATED", "API_CONNECTION_TESTED", "API_CONNECTION_ACTIVATED" })
            Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = @a AND target = @c AND actor_user_id = 'touhidul'", ("a", action), ("c", code)) >= 1, action);
        foreach (string old in new[] { "/dashboard/api", "/dashboard/api/" + code })
        {
            var moved = await b.GetAsync(old);
            Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode); Assert.Equal(old.Replace("/dashboard/api", "/dashboard/connect"), moved.Headers.Location!.OriginalString);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Post(b, csrf, "/dashboard/api/" + code + "/credential", ("secret", HouseKey))).StatusCode);

        // Disable, then remove: the key is erased, the history stays.
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/disable")));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/remove")));
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT secret FROM integrations WHERE code = @c AND archived_at IS NOT NULL", ("c", code)));
        Assert.DoesNotContain("Page Staging", await b.GetStringAsync("/dashboard/connect"));
    }

    [Fact]
    public async Task AConnection_IsRefusedWhenItsAddressOrKeyCannotBeRight_AndProductionMustBeHttps()
    {
        await using var c = await _f.Db.OpenAsync();
        var http = new HttpClient(new ThreeItms());
        async Task<string> Refused(string name, string env, string url, string key, bool same = false)
        {
            var r = await ItmsConnections.SaveAsync(c, http, null, name, env, url, key, same, Boss);
            Assert.NotEqual(200, r.Status);
            return (string)r.Body["error"];
        }
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        Assert.Equal("INVALID_NAME", await Refused(" ", "test", HouseUrl, HouseKey));
        Assert.Equal("INVALID_ENVIRONMENT", await Refused("Bad One", "live", HouseUrl, HouseKey));
        Assert.Equal("INVALID_ADDRESS", await Refused("Bad Two", "production", "http://own-itms.example.test", OwnKey));            // production is https only
        Assert.Equal("INVALID_ADDRESS", await Refused("Bad Three", "production", "http://own-itms.example.test", OwnKey, true));     // also on the Hub's own network
        Assert.Equal("INVALID_ADDRESS", await Refused("Bad Four", "test", "https://user:pw@house-itms.example.test", HouseKey));     // a key never goes in an address
        Assert.Equal("INVALID_ADDRESS", await Refused("Bad Five", "test", HouseUrl + "/api/devices/requests", HouseKey));            // only the website
        Assert.Equal("INVALID_ADDRESS", await Refused("Bad Six", "test", "https://127.0.0.1", HouseKey));                            // the Hub's own server, unless said so
        Assert.Equal("INVALID_CREDENTIAL", await Refused("Bad Seven", "test", HouseUrl, ""));
        Assert.Equal("INVALID_CREDENTIAL", await Refused("Bad Eight", "test", HouseUrl, "short"));
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));   // nothing half-made is left behind

        // An address nothing answers at: kept (so it can be corrected), marked not reachable, switched off, not offered to USBs.
        var dead = await ItmsConnections.SaveAsync(c, http, null, "Nowhere Test", "test", "https://nowhere-itms.example.test", HouseKey, false, Boss);
        Assert.Equal(200, dead.Status); Assert.Equal(false, dead.Body["test_ok"]); Assert.Equal("UNREACHABLE", dead.Body["problem"]); Assert.Equal(false, dead.Body["enabled"]);
        string code = (string)dead.Body["code"];
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.DoesNotContain(await ItmsConnections.AvailableAsync(c), a => (string)a["code"] == code);
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, (await _f.NewUsb("Nowhere USB")).Id, code, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, code, Boss)).Status);
    }

    [Fact]
    public async Task ChangingTheAddressOrKeyOfALiveConnection_KeepsItOnOnlyWhenTheNewOnesWork()
    {
        await using var c = await _f.Db.OpenAsync();
        var itms = new ThreeItms(); itms.Keys["edit-itms.example.test"] = "test-only-edit-key-0123456789eeee";
        var http = new HttpClient(itms);
        string code = (string)(await ItmsConnections.SaveAsync(c, http, null, "Edit Test", "test", "https://edit-itms.example.test", "test-only-edit-key-0123456789eeee", false, Boss)).Body["code"];
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        var usb = await UsbFor("Edit USB", code);

        // Only the name: nothing is tested again and it stays on.
        var renamed = await ItmsConnections.SaveAsync(c, http, code, "Edit Test Bench", "test", "https://edit-itms.example.test", "", false, Boss);
        Assert.Equal(false, renamed.Body["tested"]); Assert.Equal(true, renamed.Body["enabled"]);
        Assert.True(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", code)));

        // A new key that the website refuses: switched off at once, so no USB is handed a key nobody checked.
        var bad = await ItmsConnections.SaveAsync(c, http, code, "Edit Test Bench", "test", "https://edit-itms.example.test", "test-only-edit-key-WRONG-99999999", false, Boss);
        Assert.Equal(200, bad.Status); Assert.Equal(false, bad.Body["test_ok"]); Assert.Equal("UNAUTHORIZED", bad.Body["problem"]); Assert.Equal(false, bad.Body["enabled"]);
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", code)));
        var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.DoesNotContain("api_key", body.Keys);

        // The right key again: tested, and because it was sending before, it carries on.
        var good = await ItmsConnections.SaveAsync(c, http, code, "Edit Test Bench", "test", "https://edit-itms.example.test", "test-only-edit-key-0123456789eeee", false, Boss);
        Assert.Equal(true, good.Body["test_ok"]);
        // It was switched off by the failed change, so a Super Admin enables it again deliberately.
        Assert.Equal(false, good.Body["enabled"]);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);

        // The environment of a connection that USBs use is fixed: test never silently becomes production.
        Assert.Equal("ENVIRONMENT_IN_USE", (await ItmsConnections.SaveAsync(c, http, code, "Edit Test Bench", "production", "https://edit-itms.example.test", "", false, Boss)).Body["error"]);
        Assert.Equal("test", await _f.ScalarAsync<string>("SELECT environment FROM integrations WHERE code = @c", ("c", code)));
        // And it cannot be removed while a USB sends to it.
        Assert.Equal("IN_USE", (await IntegrationStore.ArchiveAsync(c, code, Boss)).Body["error"]);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, code, Boss)).Status);
    }

    // ---- Each USB: exactly one ITMS website, and only its key ----

    [Fact]
    public async Task ThreeWebsites_EachUsbReceivesOnlyTheAddressAndKeyOfItsOwn_AndAUsbWithNoneReceivesNothing()
    {
        var (house, own, vercel) = await Three();
        var a = await UsbFor("Three A", house); var b = await UsbFor("Three B", own); var v = await UsbFor("Three V", vercel);
        var none = await _f.NewUsb("Three none");

        foreach (var (usb, code, env, url, key) in new[] { (a, house, "test", HouseUrl, HouseKey), (b, own, "production", OwnUrl, OwnKey), (v, vercel, "production", VercelUrl, VercelKey) })
        {
            var resp = await usb.Http.GetAsync("/v2/itms/credential");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode); Assert.Contains("no-store", resp.Headers.CacheControl!.ToString());
            string text = await resp.Content.ReadAsStringAsync();
            var cred = (Dictionary<string, object>)CanonicalJson.Parse(text);
            Assert.Equal(key, cred["api_key"]); Assert.Equal(url, cred["base_url"]); Assert.Equal(env, cred["environment"]); Assert.Equal(code, cred["profile"]);
            foreach (string other in new[] { HouseKey, OwnKey, VercelKey }.Where(k => k != key)) Assert.DoesNotContain(other, text);
            foreach (string other in new[] { HouseUrl, OwnUrl, VercelUrl }.Where(u => u != url)) Assert.DoesNotContain(other, text);

            var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
            string beatText = CanonicalJson.Write(beat);
            Assert.Equal(true, ((Dictionary<string, object>)beat["itms"])["allowed"]); Assert.Equal(env, ((Dictionary<string, object>)beat["itms"])["environment"]);
            foreach (string secret in new[] { HouseKey, OwnKey, VercelKey, HouseUrl, OwnUrl, VercelUrl }) Assert.DoesNotContain(secret, beatText);   // sync carries no address and no key
        }

        // Three working, enabled connections exist, and this USB was given none: there is no default and no fallback.
        var (status, body) = await none.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("ITMS_NOT_PERMITTED", body["error"]);
        string refused = CanonicalJson.Write(body);
        foreach (string secret in new[] { HouseKey, OwnKey, VercelKey, HouseUrl, OwnUrl, VercelUrl }) Assert.DoesNotContain(secret, refused);
        var (_, p) = await none.Http.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(false, p["allowed"]); Assert.Equal("", p["profile"]); Assert.Equal("", p["sha256"]); Assert.Contains("ITMS submission is not enabled for this USB.", (string)p["message"]);

        // A group decides nothing about it either.
        await using var c = await _f.Db.OpenAsync();
        var g = await UsbGroups.CreateAsync(c, "Three group " + Guid.NewGuid().ToString("N").Substring(0, 6), "", Boss);
        Assert.Equal(200, g.Status);
        int gid = Convert.ToInt32(g.Body["group_id"]);
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, a.Id, gid, Boss)).Status);
        Assert.Equal(200, (await UsbGroups.AssignAsync(c, none.Id, gid, Boss)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.Http.GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal(house, (string)(await a.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["profile"]);

        // Neither a key that is not a USB's, nor no key at all, gets anything.
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.AdminKey, "touhidul").GetAsync("/v2/itms/credential")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client().GetAsync("/v2/itms/credential")).StatusCode);
    }

    [Fact]
    public async Task OnlyASuperAdminChangesAUsbsWebsite_EveryChangeIsRecorded_AndDisablingOrSuspendingStopsItAtOnce()
    {
        var (house, own, vercel) = await Three();
        var usb = await UsbFor("Change USB", house);
        await using var c = await _f.Db.OpenAsync();

        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, usb.Id, vercel, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, usb.Id, "", PlainAdmin)).Status);
        Assert.Equal(house, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, "no-such-connection", Boss)).Status);
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, usb.Id, house, Boss)).Status);   // no change

        string before = (string)(await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["sha256"];
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, vercel, Boss)).Status);
        var (_, now) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(true, now["allowed"]); Assert.Equal(vercel, now["profile"]); Assert.Equal("production", now["environment"]); Assert.Equal("Vercel Production", now["profile_name"]);
        Assert.NotEqual(before, now["sha256"]);   // the Laptop Tool learns at its next sync that its details changed
        Assert.Equal(VercelKey, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'ITMS_PROFILE_ASSIGNED'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND actor_user_id = 'touhidul' AND old_value = @o AND new_value LIKE @n",
            ("r", usb.Id), ("o", house), ("n", vercel + " (Vercel Production, production)")));

        // The USB is suspended: nothing is handed over, whatever it is assigned to.
        await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "test", "touhidul");
        var (s1, b1) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, s1); Assert.Equal("USB_NOT_ACTIVE", b1["error"]);
        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(false, ((Dictionary<string, object>)beat["itms"])["allowed"]);   // and it is told, so it drops the key it holds
        await UsbRegistry.SetStatusAsync(c, usb.Id, "ACTIVE", "test", "touhidul");
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);

        // The website's connection is switched off: the USB keeps its assignment and is not moved to one of the two that work.
        var other = await UsbFor("Change USB other", own);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, vercel, false, Boss)).Status);
        try
        {
            var (s2, b2) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
            Assert.Equal(HttpStatusCode.Forbidden, s2); Assert.Equal("ITMS_INTEGRATION_DISABLED", b2["error"]); Assert.DoesNotContain("api_key", b2.Keys);
            var (_, off) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission");
            Assert.Equal(false, off["allowed"]); Assert.Equal(vercel, off["profile"]); Assert.Equal("CONNECTION_INACTIVE", off["status"]);
            Assert.Equal(vercel, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
            Assert.Equal(HttpStatusCode.OK, (await other.Http.GetAsync("/v2/itms/credential")).StatusCode);   // the others are not affected
            Assert.Equal(409, (await IntegrationStore.AssignAsync(c, other.Id, vercel, Boss)).Status);        // and a switched-off one cannot be chosen
        }
        finally { Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, vercel, true, Boss)).Status); }

        // Removed: not allowed any more, and the history says who did it.
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
        Assert.Equal("ITMS_NOT_PERMITTED", (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["error"]);
        Assert.Equal("False|touhidul", await _f.ScalarAsync<string>("SELECT itms_submit::text || '|' || itms_revoked_by FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)), true);

        // A retired USB can be given none.
        var retired = await _f.NewUsb("Change retired");
        await UsbRegistry.SetStatusAsync(c, retired.Id, "RETIRED", "test", "touhidul");
        Assert.Equal(409, (await IntegrationStore.AssignAsync(c, retired.Id, house, Boss)).Status);
    }

    // ---- Activation ----

    [Fact]
    public async Task Activation_AsksOnlyWhichWebsite_OffersOnlyEnabledOnes_AndAssignsIt()
    {
        var (house, own, vercel) = await Three();
        await using var c = await _f.Db.OpenAsync();
        var http = new HttpClient(new ThreeItms());
        // One more connection that is saved and tested but switched off: it must not be offered.
        string off = (string)(await ItmsConnections.SaveAsync(c, http, null, "Spare Off", "test", HouseUrl, HouseKey, false, Boss)).Body["code"];
        var (b, csrf) = await SignedIn(_f.Factory, "touhidul", "Super Admin");

        string page = await b.GetStringAsync("/dashboard/usbs");
        Assert.Contains("ITMS submission access", page);
        string select = Regex.Match(page, "<select name=\"connection\".*?</select>", RegexOptions.Singleline).Value;
        Assert.Contains("<option value=\"none\">No permission (not approved for ITMS submission)</option>", select); Assert.DoesNotContain("selected", select);
        Assert.Contains("House Test (TEST)", select); Assert.Contains("Own Server Production (PRODUCTION)", select); Assert.Contains("Vercel Production (PRODUCTION)", select);
        Assert.DoesNotContain("Spare Off", select);
        string activation = Regex.Match(page, "<h3 id=\"activate\">.*?</form>", RegexOptions.Singleline).Value;
        Assert.Equal(2, Regex.Matches(activation, "<select ").Count);                       // the website and the optional home department: nothing else to decide
        Assert.Equal(1, Regex.Matches(activation, "<input (?!type=\"hidden\")").Count);     // and the USB's name
        foreach (string secret in new[] { HouseKey, OwnKey, VercelKey }) Assert.DoesNotContain(secret, page);

        long usbs = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices");
        Assert.Contains("Choose the ITMS website", Told(await Post(b, csrf, "/dashboard/usbs", ("label", "No choice"), ("connection", ""))));
        Assert.Contains("Choose the ITMS website", Told(await Post(b, csrf, "/dashboard/usbs", ("label", "Off choice"), ("connection", off))));
        Assert.Contains("Choose the ITMS website", Told(await Post(b, csrf, "/dashboard/usbs", ("label", "Made up"), ("connection", "itms-of-somebody-else"))));
        Assert.Contains("Give the USB a name", Told(await Post(b, csrf, "/dashboard/usbs", ("label", " "), ("connection", house))));
        Assert.Equal(usbs, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices"));   // nothing was created by a refused form

        var done = await Post(b, csrf, "/dashboard/usbs", ("label", "Bench 212"), ("connection", own));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode); Assert.Contains("no-store", done.Headers.CacheControl!.ToString());
        string result = await done.Content.ReadAsStringAsync();
        Assert.Contains("ITMS submission is enabled: it sends to Own Server Production (production)", result);
        string id = await _f.ScalarAsync<string>("SELECT registration_id FROM usb_devices WHERE label = 'Bench 212'");
        Assert.Equal(own + "|True|touhidul", await _f.ScalarAsync<string>("SELECT integration_code || '|' || itms_submit::text || '|' || itms_granted_by FROM usb_devices WHERE registration_id = @r", ("r", id)), true);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_enrollments WHERE registration_id = @r", ("r", id)));   // the one-time code for the stick
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r AND old_value = 'none'", ("r", id)));

        // The USB's page: the website and its environment, and for the Super Admin the one choice.
        string usbPage = await b.GetStringAsync("/dashboard/usbs/" + id);
        Assert.Contains("ITMS website", usbPage); Assert.Contains("Own Server Production", usbPage); Assert.Contains("PRODUCTION", usbPage.ToUpperInvariant());
        Assert.Contains("action=\"/dashboard/usbs/" + id + "/itms\"", usbPage);
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/usbs/" + id + "/itms", ("connection", house))));
        Assert.Equal(house, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", id)));
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/usbs/" + id + "/itms", ("connection", off))));
        Assert.Equal(house, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", id)));
        Assert.Contains("House Test", await b.GetStringAsync("/dashboard/usbs"));   // the list shows where each USB sends

        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, off, Boss)).Status);
    }

    [Fact]
    public async Task WithNoEnabledConnection_AUsbCanBeActivatedOnlyWithoutItmsPermission()
    {
        await using var c = await _f.Db.OpenAsync();
        // Looked at through the page's own function, so the other tests' connections do not matter here.
        string none = HubPages.ActivateUsbForm("csrf", null, new List<Dictionary<string, object>>(), true);
        // 2.12.1: a USB can be activated for inspection without any ITMS connection; only the ITMS permission is not offered.
        Assert.Contains("<form", none); Assert.Contains("<option value=\"none\">", none); Assert.Equal(2, Regex.Matches(Regex.Match(none, "<select name=\"connection\".*?</select>", RegexOptions.Singleline).Value, "<option ").Count);   // "Choose…" and "No permission"
        string notBoss = HubPages.ActivateUsbForm("csrf", null, await ItmsConnections.ListAsync(c), false);
        Assert.Contains("Only a Super Admin can activate a USB", notBoss); Assert.DoesNotContain("<form", notBoss);
    }

    // ---- 2.12.1: "Allow ITMS submission" is a permission of its own ----

    [Fact]
    public async Task AUsbActivatedWithoutItmsSubmission_IsAFullInspectionUsb_ThatTheServerNeverLetsSendToItms()
    {
        var (house, own, vercel) = await Three();
        var (b, csrf) = await SignedIn(_f.Factory, "touhidul", "Super Admin");

        // "No permission" chosen: activated, with a one-time code, and without any ITMS website.
        var done = await Post(b, csrf, "/dashboard/usbs", ("label", "Inspect only 2121"), ("connection", "none"));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Contains("ITMS submission is not enabled for it.", await done.Content.ReadAsStringAsync());
        string id = await _f.ScalarAsync<string>("SELECT registration_id FROM usb_devices WHERE label = 'Inspect only 2121'");
        Assert.Equal("ACTIVE|none|False", await _f.ScalarAsync<string>("SELECT status || '|' || coalesce(integration_code, 'none') || '|' || itms_submit::text FROM usb_devices WHERE registration_id = @r", ("r", id)), true);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_enrollments WHERE registration_id = @r", ("r", id)));

        // The pages say so: activation status, the permission, and no destination.
        string page = await b.GetStringAsync("/dashboard/usbs/" + id);
        Assert.Contains("Allow ITMS submission</th><td><b>Disabled</b>", page);
        Assert.Contains("House Test (TEST)</option>", page);   // the Super Admin can give the permission later, by choosing a website
        string list = await b.GetStringAsync("/dashboard/usbs?q=Inspect+only+2121");
        Assert.Contains("ITMS submission</th>", list); Assert.Contains("<span class=\"muted\">Disabled (no permission)</span>", list);
    }

    [Fact]
    public async Task ItmsSubmission_IsSwitchedOnAndOffPerUsb_ReachesTheLaptopToolAtItsNextContact_AndDeletesNothing()
    {
        var (house, own, vercel) = await Three();
        var usb = await _f.NewUsb("Toggle 2121");
        var (b, csrf) = await SignedIn(_f.Factory, "touhidul", "Super Admin");

        // Off: the USB works with the Hub as any other, and gets neither permission nor address nor key.
        var (st, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.OK, st); Assert.Equal("ACTIVE", beat["status"]);
        var itms = (Dictionary<string, object>)beat["itms"];
        Assert.Equal(false, itms["allowed"]); Assert.Equal("NOT_PERMITTED", itms["reason"]);
        Assert.StartsWith("ITMS submission is not enabled for this USB.", (string)itms["message"]);
        var asLaptopTool = BBTech.Core.Integration.ItmsAuthorization.FromHub(itms, DateTime.UtcNow);
        Assert.True(asLaptopTool.SubmissionNotEnabled);
        Assert.Equal("ITMS submission is not enabled for this USB.", asLaptopTool.Describe(DateTime.UtcNow));
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Item1);

        // On needs a website; switching on without one changes nothing.
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/itms", ("connection", ""))));
        Assert.Contains("ITMS submission is enabled", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/itms", ("connection", house))));
        (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(true, ((Dictionary<string, object>)beat["itms"])["allowed"]);
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Item1);
        string page = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Allow ITMS submission</th><td><b>Enabled</b>", page); Assert.Contains("<option value=\"none\">No permission (not approved for ITMS submission)</option>", page); Assert.Contains("House Test", page);

        // The Laptop Tool reported a sending while it was allowed. That record stays when the permission is taken away.
        string request = Guid.NewGuid().ToString("D");
        await using var c = await _f.Db.OpenAsync();
        await Sql.ExecAsync(c, null, "INSERT INTO itms_submissions (registration_id, request_id, outcome, serial_number, integration_code, environment) VALUES (@r, @q::uuid, 'RECEIVED', 'TOGGLE-SN-1', @c, 'test')",
            ("r", usb.Id), ("q", request), ("c", house));
        long records = await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submissions WHERE registration_id = @r", ("r", usb.Id));

        // Off again: the very next contact says no, and the address and key are refused from then on (also for laptops still waiting on the USB).
        Assert.Contains("ITMS submission is now disabled", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/itms", ("connection", "none"))));
        (st, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.OK, st); Assert.Equal("ACTIVE", beat["status"]);                      // still an active inspection USB
        Assert.Equal(false, ((Dictionary<string, object>)beat["itms"])["allowed"]);
        var (refusedStatus, refused) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, refusedStatus);
        foreach (string secret in new[] { HouseKey, HouseUrl }) Assert.DoesNotContain(secret, CanonicalJson.Write(refused));
        Assert.Equal("none|False", await _f.ScalarAsync<string>("SELECT coalesce(integration_code, 'none') || '|' || itms_submit::text FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)), true);
        Assert.Equal(records, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submissions WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_ITMS_DESTINATION' AND target = @r", ("r", usb.Id)));

        // An Admin who is not Super Admin cannot switch it, whatever is sent.
        var (admin, adminCsrf) = await SignedIn(_f.Factory, "toggle-admin", "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(admin, adminCsrf, "/dashboard/usbs/" + usb.Id + "/itms", ("connection", house))).StatusCode);
        Assert.Equal("none", await _f.ScalarAsync<string>("SELECT coalesce(integration_code, 'none') FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
    }

    // ---- Super Admin only, decided by the server ----

    [Fact]
    public async Task AnAdminWhoIsNotSuperAdmin_SeesButCannotChangeConnectionsOrUsbs_WhateverTheySend()
    {
        var (house, own, vercel) = await Three();
        var usb = await UsbFor("Gate USB", house);
        var (b, csrf) = await SignedIn(_f.Factory, "gate-admin", "Admin");
        Assert.Matches("^[0-9a-f]+$", csrf);

        // Reading is allowed, without any way to change, and never with a key.
        // 2.15.2: API Connections are not shown to them at all.
        string list = await (await b.GetAsync("/dashboard/connect")).Content.ReadAsStringAsync(), detail = await (await b.GetAsync("/dashboard/connect/" + house)).Content.ReadAsStringAsync(), usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id), usbs = await b.GetStringAsync("/dashboard/usbs");
        Assert.Contains("Page not found", list); Assert.Contains("Page not found", detail);
        Assert.Contains("Only a Super Admin can allow or stop ITMS submission for a USB", usbPage);
        Assert.Contains("Only a Super Admin can activate a USB", usbs);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/connect/new")).StatusCode);
        foreach (string page in new[] { list, detail, usbPage, usbs })
        {
            Assert.DoesNotContain("name=\"secret\"", page); Assert.DoesNotContain("name=\"connection\"", page); Assert.DoesNotContain("method=\"post\" action=\"/dashboard/usbs\"", page);
            Assert.DoesNotContain("/enable\"", page); Assert.DoesNotContain("/disable\"", page); Assert.DoesNotContain("/remove\"", page);
            foreach (string secret in new[] { HouseKey, OwnKey, VercelKey }) Assert.DoesNotContain(secret, page);
        }

        // The forms are not shown, and a hand-made request with a valid session and token is refused by the server all the same.
        string state = await State();
        var attempts = new (string Url, (string, string)[] Form)[]
        {
            ("/dashboard/connect/new", new[] { ("name", "Sneaky"), ("environment", "test"), ("base_url", HouseUrl), ("secret", HouseKey) }),
            ("/dashboard/connect/" + house, new[] { ("name", "Renamed"), ("environment", "test"), ("base_url", "https://elsewhere.example.test"), ("secret", "") }),
            ("/dashboard/connect/" + house + "/test", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + house + "/disable", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + house + "/enable", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + house + "/remove", Array.Empty<(string, string)>()),
            ("/dashboard/usbs", new[] { ("label", "Sneaky USB"), ("connection", own) }),
            ("/dashboard/usbs/" + usb.Id + "/itms", new[] { ("connection", vercel) }),
            ("/dashboard/usbs/" + usb.Id + "/itms", new[] { ("connection", "") }),
            ("/dashboard/usbs/" + usb.Id + "/status", new[] { ("status", "SUSPENDED"), ("reason", "sneaky") }),
            ("/dashboard/usbs/" + usb.Id + "/revoke", new[] { ("reason", "sneaky") }),
            ("/dashboard/usbs/" + usb.Id + "/enrollment", Array.Empty<(string, string)>()),
            ("/dashboard/settings", new[] { ("itms.path", "RELAY") }),
        };
        foreach (var (url, form) in attempts)
        {
            var r = await Post(b, csrf, url, form);
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, url + " answered " + (int)r.StatusCode);
            string text = await r.Content.ReadAsStringAsync();
            Assert.Contains("Super Admin only", text);
        }
        Assert.Equal(state, await State());
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.GetAsync("/v2/itms/credential")).StatusCode);   // the USB still works as before
        Assert.Equal((long)attempts.Length, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'gate-admin'"));

        // The same decisions, asked of the store directly (the pages are not the only guard).
        await using var c = await _f.Db.OpenAsync();
        var http = new HttpClient(new ThreeItms());
        Assert.Equal(403, (await ItmsConnections.SaveAsync(c, http, null, "Store Sneaky", "test", HouseUrl, HouseKey, false, PlainAdmin)).Status);
        Assert.Equal(403, (await ItmsConnections.SaveAsync(c, http, house, "House Test", "test", HouseUrl, OwnKey, false, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.TestAsync(c, house, http, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.SetEnabledAsync(c, house, false, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.ArchiveAsync(c, house, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.RotateAsync(c, house, OwnKey, PlainAdmin)).Status);
        Assert.Equal(403, (await IntegrationStore.AssignAsync(c, usb.Id, own, PlainAdmin)).Status);
        Assert.Equal(state, await State());

        async Task<string> State() =>
            await _f.ScalarAsync<string>(@"SELECT (SELECT string_agg(code || ':' || name || ':' || base_url || ':' || enabled::text || ':' || secret || ':' || (archived_at IS NULL)::text, ',' ORDER BY code) FROM integrations)
                || '|' || (SELECT string_agg(registration_id || ':' || status || ':' || generation::text || ':' || coalesce(integration_code, '-'), ',' ORDER BY registration_id) FROM usb_devices)
                || '|' || (SELECT count(*)::text FROM usb_enrollments) || '|' || (SELECT string_agg(key || '=' || value, ',' ORDER BY key) FROM platform_settings WHERE key LIKE 'itms.%')");
    }

    // ---- The Laptop Tool sends by itself; the Hub learns only how it ended ----

    private static (string Id, string Payload) Laptop(string serial)
    {
        var d = new BBTech.Core.Models.DetectionResult { Brand = "Lenovo", Model = "ThinkPad", ModelNumber = "T14 Gen 2", Cpu = "Intel Core i5-1135G7", Generation = "11th Gen", Ram = "16 GB", Storage = "512 GB SSD" };
        d.System.SerialNumber = serial;
        string id = Guid.NewGuid().ToString("D");
        return (id, ItmsPayload.BuildInspectionPayload(d, id));
    }

    [Fact]
    public async Task EndToEnd_TheLaptopGoesStraightToItsOwnWebsite_WaitsWhenOffline_IsNeverDuplicated_AndNeverMovesToAnotherWebsite()
    {
        var (house, own, vercel) = await Three();
        var usb = await UsbFor("E2E 212", house);
        await using var c = await _f.Db.OpenAsync();
        var client = new PlatformSyncClient("http://localhost", usb.Key, _f.Factory.CreateClient()) { Computer = ApiFixture.TestComputer };
        string root = Path.Combine(Path.GetTempPath(), "bbtech-e2e-212-" + Guid.NewGuid().ToString("N"));
        var itms = new ThreeItms();
        try
        {
            var box = new ItmsOutbox(root);
            var sender = new DirectItmsSender(box, itms);
            async Task Report(ItmsOutboxEntry e)
            {
                // As the Laptop Tool reports it. Sent with the USB's own key, so the answer can be shown when it is not 200.
                var body = new Dictionary<string, object> { ["request_id"] = e.RequestId, ["outcome"] = ItmsOutbox.HubOutcome(e), ["error_category"] = e.LastCategory ?? "", ["serial_number"] = e.SerialNumber, ["profile"] = e.Profile, ["environment"] = e.Environment };
                if (e.LastHttpStatus != null) body["http_status"] = (long)e.LastHttpStatus.Value;
                var (status, answer) = await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", CanonicalJson.Write(body));
                Assert.True(status == HttpStatusCode.OK, "report refused: " + (int)status + " " + (answer == null ? "" : CanonicalJson.Write(answer)));
            }

            // 1. The USB learns its one website from the Hub and holds the key in memory only.
            var auth = await client.ItmsCredentialAsync(await client.ItmsPermissionAsync());
            Assert.True(auth.Allowed); Assert.True(auth.HasCredential); Assert.Equal(house, auth.Profile); Assert.Equal("test", auth.Environment); Assert.Equal("House Test (TEST)", auth.DestinationText);
            Assert.DoesNotContain(HouseKey, auth.ToString()); Assert.DoesNotContain(HouseKey, auth.Describe(DateTime.UtcNow));

            // 2. Sent directly: the website receives the full payload with its own key. The Hub was not in between.
            var (id1, payload1) = Laptop("E2E212SN0001");
            var first = await sender.SendAsync(box.Enqueue(id1, "sn:E2E212SN0001", "E2E212SN0001", "Lenovo ThinkPad", payload1, "2.12.0", auth), auth);
            Assert.Equal(ItmsOutboxState.Received, first.State);
            Assert.Equal(("house-itms.example.test", HouseKey, payload1), itms.Seen.Single());
            await Report(first);
            var row = await _f.RowAsync("SELECT outcome, integration_code, environment, serial_number FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(id1)));
            Assert.Equal("RECEIVED", row["outcome"]); Assert.Equal(house, row["integration_code"]); Assert.Equal("test", row["environment"]);
            // The Hub holds the outcome, the destination and the serial number: none of the specifications.
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submissions s WHERE row_to_json(s)::text LIKE '%i5-1135G7%'"));
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_outbox"));   // and it queued nothing to send itself

            // 3. The website is unreachable: the laptop waits on the USB, bound to that website, and the Hub shows it as waiting.
            itms.Offline = "house-itms.example.test";
            var (id2, payload2) = Laptop("E2E212SN0002");
            var second = await sender.SendAsync(box.Enqueue(id2, "sn:E2E212SN0002", "E2E212SN0002", "Lenovo ThinkPad", payload2, "2.12.0", auth), auth);
            Assert.True(second.IsPending); Assert.Equal(1, second.Attempts); Assert.Equal(house, second.Profile);
            Assert.Single(itms.Seen);                                                              // nothing reached any website, not the two that are up either
            await Report(second);
            Assert.Equal("FAILED", await _f.ScalarAsync<string>("SELECT outcome FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(id2))));

            // 4. A Super Admin gives the USB another website while that laptop waits. It is not sent there.
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, vercel, Boss)).Status);
            var moved = await client.ItmsCredentialAsync((await client.ItmsPermissionAsync()).KeepingCredentialOf(auth));
            Assert.Equal(vercel, moved.Profile); Assert.Equal("production", moved.Environment); Assert.Equal(VercelKey, moved.ApiKey);
            itms.Offline = "";
            second = await sender.SendAsync(box.Find(id2), moved);
            Assert.True(second.IsPending); Assert.Equal("ENVIRONMENT_CHANGED", second.LastCategory); Assert.Equal(1, second.Attempts);
            Assert.DoesNotContain(itms.Seen, s => s.Host == "vercel-itms.example.test");
            Assert.Contains("House Test (TEST)", second.LastMessage); Assert.Contains("Vercel Production (PRODUCTION)", second.LastMessage);
            await Report(second);
            Assert.Equal(house + "|test", await _f.ScalarAsync<string>("SELECT integration_code || '|' || environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(id2))));

            // A new laptop goes to the new website, with the new key.
            var (id3, payload3) = Laptop("E2E212SN0003");
            var third = await sender.SendAsync(box.Enqueue(id3, "sn:E2E212SN0003", "E2E212SN0003", "Lenovo ThinkPad", payload3, "2.12.0", moved), moved);
            Assert.Equal(ItmsOutboxState.Received, third.State);
            Assert.Equal(("vercel-itms.example.test", VercelKey, payload3), itms.Seen.Last());
            await Report(third);
            Assert.Equal(vercel + "|production", await _f.ScalarAsync<string>("SELECT integration_code || '|' || environment FROM itms_submissions WHERE request_id = @q", ("q", Guid.Parse(id3))));

            // 5. Given its first website back, the waiting laptop goes out there, once, with the same request id.
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, house, Boss)).Status);
            var back = await client.ItmsCredentialAsync((await client.ItmsPermissionAsync()).KeepingCredentialOf(moved));
            Assert.Equal(HouseKey, back.ApiKey);
            second = await sender.SendAsync(box.Find(id2), back);
            Assert.Equal(ItmsOutboxState.Received, second.State);
            Assert.Equal(("house-itms.example.test", HouseKey, payload2), itms.Seen.Last());
            await Report(second);

            // 6. A retry of something the website already has (the answer was lost) does not make a second entry there.
            var replay = box.Find(id2); replay.State = ItmsOutboxState.Pending; box.Save(replay);
            replay = await sender.SendAsync(box.Find(id2), back);
            Assert.Equal(ItmsOutboxState.Received, replay.State);
            Assert.Equal(2, itms.Stored["house-itms.example.test"].Count); Assert.Single(itms.Stored["vercel-itms.example.test"]); Assert.False(itms.Stored.ContainsKey("own-itms.example.test"));
            await Report(replay);
            Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submissions WHERE registration_id = @r", ("r", usb.Id)));   // one row per laptop, however often it was tried

            // 7. Nothing on the USB holds an address or a key.
            foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(f);
                foreach (string secret in new[] { HouseKey, OwnKey, VercelKey, "example.test" }) Assert.DoesNotContain(secret, text);
            }

            // 8. The USB is suspended: the Hub says no, the key in memory is dropped, a new laptop stays on the USB.
            await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "test", "touhidul");
            var stopped = (await client.ItmsPermissionAsync()).KeepingCredentialOf(back);
            Assert.False(stopped.Allowed); Assert.False(stopped.HasCredential);
            int seen = itms.Seen.Count;
            var (id4, payload4) = Laptop("E2E212SN0004");
            var fourth = await sender.SendAsync(box.Enqueue(id4, "sn:E2E212SN0004", "E2E212SN0004", "Lenovo ThinkPad", payload4, "2.12.0", stopped), stopped);
            Assert.True(fourth.IsPending); Assert.Equal(seen, itms.Seen.Count); Assert.False(fourth.HasDestination);

            // 9. The submissions page of the Hub: what went where, and what waits.
            var (b, _) = await SignedIn(_f.Factory, "touhidul", "Super Admin");
            string page = await b.GetStringAsync("/dashboard/itms?usb=" + usb.Id);
            Assert.Contains("E2E212SN0001", page); Assert.Contains("E2E212SN0003", page); Assert.Contains("House Test", page); Assert.Contains("Vercel Production", page);
            foreach (string secret in new[] { HouseKey, OwnKey, VercelKey }) Assert.DoesNotContain(secret, page);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
            await UsbRegistry.SetStatusAsync(c, usb.Id, "ACTIVE", "test", "touhidul");
        }
    }

    // ---- Migration 029: what 2.11 resolved through a default or a group becomes each USB's own website ----

    [Fact]
    public async Task Migration029_GivesEachAuthorisedUsbTheWebsiteItUsedBefore_AndItsRollbackRestoresTheOldState()
    {
        string up = File.ReadAllText(Path.Combine(RepoRoot(), "server", "BBTech.Api", "Migrations", "029_usb_itms_destination.sql"));
        string down = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "inspection-hub", "rollback", "029_usb_itms_destination.down.sql"));
        await using var c = await _f.Db.OpenAsync();
        string tag = Guid.NewGuid().ToString("N").Substring(0, 6);

        // The 2.11 state, written as 2.11 stored it: a default connection, a group with its own, and USBs of every kind.
        var byDefault = await _f.NewUsb("M29 default " + tag); var byGroup = await _f.NewUsb("M29 group " + tag); var own = await _f.NewUsb("M29 own " + tag);
        var notAllowed = await _f.NewUsb("M29 not allowed " + tag); var staleChoice = await _f.NewUsb("M29 stale " + tag);
        await _f.ExecAsync("INSERT INTO integrations (code, name, service, kind, environment, is_default, updated_by, created_by, saved_at) VALUES (@a, @an, 'ITMS', 'ITMS', 'test', false, 't', 't', now()), (@b, @bn, 'ITMS', 'ITMS', 'staging', false, 't', 't', now()), (@p, @pn, 'Employee performance', 'PERFORMANCE', 'test', false, 't', 't', now())",
            ("a", "m29-group-" + tag), ("an", "M29 Group " + tag), ("b", "m29-own-" + tag), ("bn", "M29 Own " + tag), ("p", "m29-perf-" + tag), ("pn", "M29 Perf " + tag));
        await _f.ExecAsync("UPDATE integrations SET enabled = true, report_period = 'DAILY' WHERE code = @p", ("p", "m29-perf-" + tag));
        string wasDefault = await _f.ScalarAsync<string>("SELECT coalesce((SELECT code FROM integrations WHERE kind = 'ITMS' AND is_default AND archived_at IS NULL), '')");
        Assert.Equal("itms", wasDefault);   // the connection every Hub is installed with
        int gid = (int)await _f.ScalarAsync<int>("INSERT INTO usb_groups (name, description, integration_code, created_by) VALUES (@n, '', @c, 't') RETURNING group_id", ("n", "M29 " + tag), ("c", "m29-group-" + tag));
        await _f.ExecAsync("UPDATE usb_devices SET itms_submit = true, integration_code = NULL WHERE registration_id = @r", ("r", byDefault.Id));
        await _f.ExecAsync("UPDATE usb_devices SET itms_submit = true, integration_code = NULL, group_id = @g WHERE registration_id = @r", ("r", byGroup.Id), ("g", gid));
        await _f.ExecAsync("UPDATE usb_devices SET itms_submit = true, integration_code = @c, group_id = @g WHERE registration_id = @r", ("r", own.Id), ("g", gid), ("c", "m29-own-" + tag));
        await _f.ExecAsync("UPDATE usb_devices SET itms_submit = false, integration_code = NULL WHERE registration_id = @r", ("r", notAllowed.Id));
        await _f.ExecAsync("UPDATE usb_devices SET itms_submit = false, integration_code = @c WHERE registration_id = @r", ("r", staleChoice.Id), ("c", "m29-own-" + tag));
        await _f.ExecAsync("INSERT INTO platform_settings (key, value) VALUES ('itms.path', 'RELAY') ON CONFLICT (key) DO UPDATE SET value = 'RELAY'");
        async Task<string> Of(string id) => await _f.ScalarAsync<string>("SELECT coalesce(integration_code, '-') || '|' || itms_submit::text FROM usb_devices WHERE registration_id = @r", ("r", id));
        string othersBefore = await Others();

        // The tables in which 029 kept the state of this (new, empty) database when the Hub started: 029 runs once per database.
        await _f.ExecAsync("DROP TABLE migration_029_usb_itms_before, migration_029_settings_before, migration_029_integrations_before");
        await _f.ExecAsync("DELETE FROM schema_migrations WHERE name = '029_usb_itms_destination.sql'");
        await _f.ExecAsync(up);
        await _f.ExecAsync("INSERT INTO schema_migrations (name) VALUES ('029_usb_itms_destination.sql')");
        try
        {
            Assert.Equal("itms|true", await Of(byDefault.Id));                     // what the default gave it
            Assert.Equal("m29-group-" + tag + "|true", await Of(byGroup.Id));      // what its group gave it
            Assert.Equal("m29-own-" + tag + "|true", await Of(own.Id));            // its own choice wins, as before
            Assert.Equal("-|false", await Of(notAllowed.Id));                      // never allowed: still nothing
            Assert.Equal("-|false", await Of(staleChoice.Id));                     // a choice without permission did nothing before, and is cleared
            Assert.Equal("DIRECT", await _f.ScalarAsync<string>("SELECT value FROM platform_settings WHERE key = 'itms.path'"));
            Assert.Equal("False|OFF", await _f.ScalarAsync<string>("SELECT enabled::text || '|' || report_period FROM integrations WHERE code = @p", ("p", "m29-perf-" + tag)), true);
            Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE type = 'ITMS_PROFILE_ASSIGNED' AND actor = 'migration 029' AND registration_id IN (@a, @b)", ("a", byDefault.Id), ("b", byGroup.Id)));
            Assert.Equal(othersBefore, await Others());                            // no other USB changed
            // The Laptop Tool of such a USB is told the same website as before the upgrade.
            Assert.Equal("itms", (string)(await byDefault.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["profile"]);
            Assert.Equal("m29-group-" + tag, (string)(await byGroup.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["profile"]);
            Assert.Equal("NOT_PERMITTED", (string)(await notAllowed.Http.Send(HttpMethod.Get, "/v2/itms/permission")).Body["reason"]);
        }
        finally
        {
            await _f.ExecAsync(down);
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM schema_migrations WHERE name = '029_usb_itms_destination.sql'"));
            Assert.Equal("-|true", await Of(byDefault.Id)); Assert.Equal("-|true", await Of(byGroup.Id)); Assert.Equal("m29-own-" + tag + "|true", await Of(own.Id));
            Assert.Equal("-|false", await Of(notAllowed.Id)); Assert.Equal("m29-own-" + tag + "|false", await Of(staleChoice.Id));
            Assert.Equal("RELAY", await _f.ScalarAsync<string>("SELECT value FROM platform_settings WHERE key = 'itms.path'"));
            Assert.Equal("True|DAILY", await _f.ScalarAsync<string>("SELECT enabled::text || '|' || report_period FROM integrations WHERE code = @p", ("p", "m29-perf-" + tag)), true);
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM information_schema.tables WHERE table_name LIKE 'migration_029_%'"));

            // Back to 2.12 for the other tests of this class, and tidy this test's rows.
            await _f.ExecAsync(up);
            await _f.ExecAsync("INSERT INTO schema_migrations (name) VALUES ('029_usb_itms_destination.sql')");
            await _f.ExecAsync("UPDATE usb_devices SET integration_code = NULL, itms_submit = false, group_id = NULL WHERE registration_id IN (@a, @b, @c, @d, @e)",
                ("a", byDefault.Id), ("b", byGroup.Id), ("c", own.Id), ("d", notAllowed.Id), ("e", staleChoice.Id));
        }

        async Task<string> Others() => await _f.ScalarAsync<string>(
            "SELECT coalesce(string_agg(registration_id || ':' || coalesce(integration_code, '-') || ':' || itms_submit::text, ',' ORDER BY registration_id), '') FROM usb_devices WHERE NOT (registration_id = ANY (@ids))",
            ("ids", new[] { byDefault.Id, byGroup.Id, own.Id, notAllowed.Id, staleChoice.Id }));
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "BBTechLaptopTool.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Repository root not found.");
    }
}
