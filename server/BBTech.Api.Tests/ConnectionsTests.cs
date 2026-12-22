using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.12.0: API Connections, the one place where the ITMS websites are entered. One form (name, environment, address,
/// API key) creates a connection switched off with the key encrypted and tests it at once; a test is a real request and
/// is reported in plain words; switching on is a separate step that needs a test that succeeded; a changed address or
/// key switches the connection off until its test succeeds; and a key is never shown again. (The guided set-up of 2.8.0
/// for other kinds of system, with its drafts and six steps, was removed.) Every key here is a made-up test value.
/// </summary>
[Collection("itms-integration")]
public sealed class ConnectionsTests : IClassFixture<ApiFixture>
{
    private const string Key = "test-only-connection-key-123456", Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ConnectionsTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    /// <summary>Stands in for the ITMS website: answers as told, or fails the way a network does. Nothing leaves this process.</summary>
    private sealed class Other : HttpMessageHandler
    {
        public HttpStatusCode Answer = (HttpStatusCode)422; public Exception Fail; public int Calls; public HttpRequestMessage Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Seen = request;
            if (Fail != null) throw Fail;
            return Task.FromResult(new HttpResponseMessage(Answer) { Content = new StringContent("{}") });
        }
        public string SeenKey => Seen.Headers.TryGetValues("x-itms-api-key", out var v) ? v.Single() : null;
    }

    private async Task<Dictionary<string, object>> Row(string code) { await using var c = await _f.Db.OpenAsync(); return await IntegrationStore.FindAsync(c, code); }
    private Task<long> KeyInAudit(string key) => _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE (old_value || new_value || details || target) LIKE '%' || @k || '%'", ("k", key));

    [Fact]
    public async Task OneStepCreates_SwitchedOff_Encrypted_Tested_AndAMistakeLeavesNothingBehind()
    {
        await using var c = await _f.Db.OpenAsync();
        var other = new Other(); var http = new HttpClient(other);
        Task<ApiReply> Add(string name, string environment, string url, string key, ServerUser by, bool sameNetwork = false) => ItmsConnections.SaveAsync(c, http, null, name, environment, url, key, sameNetwork, by);
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        Assert.Equal("SUPER_ADMIN_REQUIRED", (await Add("Create ITMS", "staging", "https://create.example.test", Key, PlainAdmin)).Body["error"]);
        Assert.Equal("INVALID_NAME", (await Add("x", "staging", "https://create.example.test", Key, Boss)).Body["error"]);
        Assert.Equal("INVALID_ENVIRONMENT", (await Add("Create ITMS", "cloud", "https://create.example.test", Key, Boss)).Body["error"]);   // test, staging or production only
        Assert.Equal("INVALID_ADDRESS", (await Add("Create ITMS", "staging", "create.example.test", Key, Boss)).Body["error"]);
        Assert.Equal("INVALID_ADDRESS", (await Add("Create ITMS", "staging", "http://create.example.test", Key, Boss)).Body["error"]);   // not HTTPS
        Assert.Equal("INVALID_ADDRESS", (await Add("Create ITMS", "staging", "https://create.example.test/api/devices", Key, Boss)).Body["error"]);   // only the website
        Assert.Equal("INVALID_ADDRESS", (await Add("Create ITMS", "staging", "https://10.1.2.3", Key, Boss)).Body["error"]);   // an internal address, not authorised
        Assert.Equal("INVALID_ADDRESS", (await Add("Create ITMS", "production", "http://10.1.2.3", Key, Boss, sameNetwork: true)).Body["error"]);   // production is never plain HTTP, whatever else is allowed
        Assert.Equal("INVALID_CREDENTIAL", (await Add("Create ITMS", "staging", "https://create.example.test", "short", Boss)).Body["error"]);
        Assert.Equal("INVALID_CREDENTIAL", (await Add("Create ITMS", "staging", "https://create.example.test", "", Boss)).Body["error"]);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));                                   // nothing half made
        Assert.Equal(0, other.Calls);                                                                                            // and nothing sent anywhere

        var made = await Add("Create ITMS", "staging", "https://create.example.test/", Key, Boss);
        Assert.Equal(200, made.Status);
        Assert.Equal(true, made.Body["created"]); Assert.Equal(true, made.Body["tested"]); Assert.Equal(true, made.Body["test_ok"]); Assert.Equal("", made.Body["problem"]);
        Assert.Equal(false, made.Body["enabled"]);                                                                               // a test that succeeded still switches nothing on
        Assert.Equal(1, other.Calls); Assert.Equal(Key, other.SeenKey); Assert.Equal("https://create.example.test/api/devices/requests", other.Seen.RequestUri!.ToString());
        var r = await Row((string)made.Body["code"]);
        Assert.Equal("https://create.example.test", r["base_url"]); Assert.Equal("staging", r["environment"]); Assert.Equal("ITMS", r["kind"]); Assert.Equal("API_KEY", r["auth_type"]); Assert.Equal("x-itms-api-key", r["auth_header"]);
        Assert.False((bool)r["enabled"]); Assert.NotNull(r["saved_at"]); Assert.Equal("SET", r["credential"]); Assert.False(r.ContainsKey("secret"));
        string stored = await _f.ScalarAsync<string>("SELECT secret FROM integrations WHERE code = @c", ("c", (string)r["code"]));
        Assert.StartsWith("dp1:", stored); Assert.DoesNotContain(Key, stored);
        Assert.Equal("DISABLED", Connections.HealthOf(r).Code);
        Assert.DoesNotContain(await ItmsConnections.AvailableAsync(c), x => (string)x["code"] == (string)r["code"]);              // not yet one a USB can be given
        Assert.Contains(await ItmsConnections.ListAsync(c), x => (string)x["code"] == (string)r["code"]);

        // The same name, or the same address as another environment, is refused; the shell made for it is taken away again.
        before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        Assert.Equal("NAME_IN_USE", (await Add("create itms", "staging", "https://create-2.example.test", Key, Boss)).Body["error"]);
        Assert.Equal("ADDRESS_IN_OTHER_ENVIRONMENT", (await Add("Create clash", "production", "https://create.example.test", Key, Boss)).Body["error"]);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));
        Assert.Equal(1, other.Calls);
        Assert.Equal(0L, await KeyInAudit(Key));
    }

    [Fact]
    public async Task ATestIsARealRequest_ToldInPlainWords_AndNeverSwitchesAConnectionOn()
    {
        await using var c = await _f.Db.OpenAsync();
        var other = new Other { Answer = HttpStatusCode.Unauthorized }; var http = new HttpClient(other);
        Task<ApiReply> Edit(string code, string url, string key, string environment = "staging") => ItmsConnections.SaveAsync(c, http, code, "Tested ITMS", environment, url, key, false, Boss);
        var made = await Edit(null, "https://tested.example.test", Key);
        Assert.Equal(200, made.Status); Assert.Equal(1, other.Calls);                // saving tests at once
        Assert.Equal(false, made.Body["test_ok"]); Assert.Equal("UNAUTHORIZED", made.Body["problem"]); Assert.Equal(false, made.Body["enabled"]);
        string code = (string)made.Body["code"];

        // Not tested successfully: it cannot be switched on.
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);

        async Task<(string Health, string Title)> Try()
        {
            int calls = other.Calls;
            var reply = await IntegrationStore.TestAsync(c, code, http, Boss);
            Assert.Equal(calls + 1, other.Calls);                                    // every test really asked the ITMS website
            var r = await Row(code);
            Assert.False((bool)r["enabled"]);                                        // and none of them switched it on
            return (Connections.HealthOf(r).Code, Connections.Explain(reply.Status == 200 ? "" : (string)reply.Body["error"], r).Title);
        }
        Assert.Equal(403, (await IntegrationStore.TestAsync(c, code, http, PlainAdmin)).Status); Assert.Equal(1, other.Calls);
        other.Answer = HttpStatusCode.Unauthorized;         Assert.Equal(("AUTH_FAILED", "Incorrect API key."), await Try());
        other.Answer = HttpStatusCode.Forbidden;            Assert.Equal(("AUTH_FAILED", "API key not allowed."), await Try());
        other.Answer = HttpStatusCode.BadGateway;           Assert.Equal(("UNAVAILABLE", "Website error."), await Try());
        other.Answer = HttpStatusCode.NotFound;             Assert.Equal(("UNAVAILABLE", "Not an ITMS website."), await Try());
        other.Fail = new HttpRequestException("refused");   Assert.Equal(("UNAVAILABLE", "Website not reachable."), await Try());
        other.Fail = new TaskCanceledException("slow");     Assert.Equal(("UNAVAILABLE", "No answer in time."), await Try());
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);   // a failed test is no test
        other.Fail = null; other.Answer = (HttpStatusCode)422; Assert.Equal(("DISABLED", "Connected successfully."), await Try());   // the key was accepted, the empty test body refused
        Assert.Equal(Key, other.SeenKey); Assert.Equal(HttpMethod.Post, other.Seen.Method);

        // Switching on is its own step, and only a Super Admin's.
        Assert.Equal(403, (await IntegrationStore.SetEnabledAsync(c, code, true, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        Assert.Equal("CONNECTED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal("NO_CHANGE", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONNECTION_ACTIVATED' AND target = @c", ("c", code)));
        Assert.Contains(await ItmsConnections.AvailableAsync(c), x => (string)x["code"] == code);

        // Saved again with nothing changed: no new test, and it stays as it is.
        int n = other.Calls;
        var same = await Edit(code, "https://tested.example.test", "");
        Assert.Equal(false, same.Body["tested"]); Assert.Equal(true, same.Body["enabled"]); Assert.Equal(n, other.Calls);
        Assert.Equal("CONNECTED", Connections.HealthOf(await Row(code)).Code);

        // Its environment cannot be changed while a USB sends to it: the USB would move to another environment unasked.
        var usb = await _f.NewUsb("Connection in use");
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, code, Boss)).Status);
        Assert.Equal("ENVIRONMENT_IN_USE", (await Edit(code, "https://tested.example.test", "", "production")).Body["error"]);
        Assert.Equal("IN_USE", (await IntegrationStore.ArchiveAsync(c, code, Boss)).Body["error"]);
        Assert.Equal("staging", (await Row(code))["environment"]);

        // Pointed somewhere else, the old test does not speak for the new address. The new test succeeds: it carries on.
        var moved = await Edit(code, "https://moved.example.test", "");
        Assert.Equal(true, moved.Body["tested"]); Assert.Equal(true, moved.Body["test_ok"]); Assert.Equal(true, moved.Body["enabled"]);
        Assert.Equal("https://moved.example.test/api/devices/requests", other.Seen.RequestUri!.ToString());
        Assert.Equal(Key, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        // The new test fails: switched off until one succeeds, so no USB receives a key for an address nobody checked.
        other.Answer = HttpStatusCode.NotFound;
        moved = await Edit(code, "https://moved-again.example.test", "");
        Assert.Equal(true, moved.Body["tested"]); Assert.Equal(false, moved.Body["test_ok"]); Assert.Equal("NOT_FOUND", moved.Body["problem"]); Assert.Equal(false, moved.Body["enabled"]);
        Assert.False((bool)(await Row(code))["enabled"]);
        var (status, refused) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.DoesNotContain("api_key", refused.Keys);
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        // Another key is tested the same way; an empty key field had kept the earlier one.
        other.Answer = (HttpStatusCode)422;
        var rekeyed = await Edit(code, "https://moved-again.example.test", Key + "-2");
        Assert.Equal(true, rekeyed.Body["test_ok"]); Assert.Equal(false, rekeyed.Body["enabled"]); Assert.Equal(Key + "-2", other.SeenKey);
        Assert.Equal("DISABLED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, Key + "-3", Boss)).Status);
        Assert.Equal("NOT_TESTED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);

        // No key, no test request at all. (2.12.0 has no function that erases the key of a connection that is kept, so the state is written directly.)
        await _f.ExecAsync("UPDATE integrations SET secret = '', secret_hint = '' WHERE code = @c", ("c", code));
        n = other.Calls;
        Assert.Equal("NOT_CONFIGURED", (await IntegrationStore.TestAsync(c, code, http, Boss)).Body["error"]);
        Assert.Equal(n, other.Calls);
        Assert.Equal("NOT_CONFIGURED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal("Not finished.", Connections.Explain("NOT_CONFIGURED", await Row(code)).Title);
        Assert.Equal("NO_CREDENTIAL", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.Equal("INVALID_CREDENTIAL", (await Edit(code, "https://moved-again.example.test", "")).Body["error"]);   // now the form needs a key again
        foreach (string k in new[] { Key, Key + "-2", Key + "-3" }) Assert.Equal(0L, await KeyInAudit(k));
    }

    [Fact]
    public async Task ThePages_AddTestEnableChangeAndRemoveAConnection_AndNeverShowAKey()
    {
        var other = new Other { Answer = HttpStatusCode.Unauthorized };
        // The real pages, with the Hub's outgoing client replaced by the stand-in, so a test from a page reaches nothing real.
        using var app = _f.Factory.WithWebHostBuilder(h => h.ConfigureTestServices(s => s.AddSingleton(new IntegrationHttp(new HttpClient(other)))));
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string list = await b.GetStringAsync("/dashboard/connect");
        string form = await b.GetStringAsync("/dashboard/connect/new");
        string csrf = Regex.Match(form, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        async Task<string> Post(string url, params (string, string)[] f) =>
            Uri.UnescapeDataString((await b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))))).Headers.Location!.OriginalString);
        (string, string)[] Fields(string url, string key, string environment = "staging") => new[] { ("name", "Page ITMS"), ("environment", environment), ("base_url", url), ("secret", key) };

        Assert.Contains("<h2>ITMS API Connections</h2>", list); Assert.Contains("<span class=\"label\">ITMS API Connections</span>", list); Assert.Contains("Add connection</a>", list);
        Assert.DoesNotContain(" style=", list);

        // One form: name, environment, address and key, and nothing technical.
        foreach (string field in new[] { "name", "base_url", "secret", "same_network" }) Assert.Contains("name=\"" + field + "\"", form);
        Assert.Contains("<select name=\"environment\" required>", form);
        foreach (string e in new[] { "test", "staging", "production" }) Assert.Contains("<option value=\"" + e + "\"", form);
        Assert.DoesNotContain("<option value=\"cloud\"", form); Assert.DoesNotContain("<option value=\"custom\"", form);
        foreach (string technical in new[] { "auth_header", "timeout_seconds", "test_path", "api_version", "auth_type", "endpoint_path", "auth_user", "type", "kind" }) Assert.DoesNotContain("name=\"" + technical + "\"", form);
        Assert.DoesNotContain(" style=", form);

        // A mistake comes back to the form with what was typed, except the key, which is never put in an address.
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        string back = await Post("/dashboard/connect/new", Fields("page-itms", Key));
        Assert.StartsWith("/dashboard/connect/new?", back); Assert.Contains("ok=0", back); Assert.Contains("name=Page ITMS", back); Assert.Contains("env=staging", back); Assert.DoesNotContain(Key, back);
        Assert.Contains("ok=0", await Post("/dashboard/connect/new", Fields("https://10.1.2.3", Key)));                              // an internal address
        Assert.Contains("ok=0", await Post("/dashboard/connect/new", Fields("http://page-itms.example.test", Key, "production")));   // production without HTTPS
        Assert.Contains("ok=0", await Post("/dashboard/connect/new", Fields("https://page-itms.example.test", "short")));
        Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync("/dashboard/connect/new", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "0", ["name"] = "No token", ["environment"] = "staging", ["base_url"] = "https://no-token.example.test", ["secret"] = Key }))).StatusCode);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations")); Assert.Equal(0, other.Calls);

        // Saved and tested in the one step. The website refuses the key: saved, switched off, and said in plain words.
        string at = await Post("/dashboard/connect/new", Fields("https://page-itms.example.test/", Key));
        Assert.StartsWith("/dashboard/connect/page-itms?", at); Assert.Contains("ok=0", at); Assert.Contains("saved, but the test failed. Incorrect API key.", at); Assert.DoesNotContain(Key, at);
        Assert.Equal(1, other.Calls); Assert.Equal(Key, other.SeenKey);
        var row = await Row("page-itms");
        Assert.NotNull(row["saved_at"]); Assert.False((bool)row["enabled"]); Assert.Equal("SET", row["credential"]); Assert.Equal("https://page-itms.example.test", row["base_url"]);
        string detail = await b.GetStringAsync("/dashboard/connect/page-itms");
        Assert.Contains("API key refused", detail); Assert.Contains("Incorrect API key.", detail); Assert.Contains("Test connection", detail);
        Assert.Contains("ends in ••••" + Key.Substring(Key.Length - 4), detail); Assert.DoesNotContain(Key, detail); Assert.DoesNotContain("dp1:", detail); Assert.DoesNotContain(" style=", detail);
        Assert.DoesNotContain("page-itms/enable\"", detail);                                                                        // no button to switch on what has not passed a test
        Assert.Contains("Test the connection first", await Post("/dashboard/connect/page-itms/enable"));                           // and no way around the button
        Assert.False((bool)(await Row("page-itms"))["enabled"]);

        // A test that succeeds records it and switches nothing on; switching on is the separate step after it.
        other.Answer = (HttpStatusCode)422;
        string tested = await Post("/dashboard/connect/page-itms/test");
        Assert.Contains("ok=1", tested); Assert.Contains("Page ITMS: Connected successfully.", tested); Assert.Equal(2, other.Calls);
        Assert.False((bool)(await Row("page-itms"))["enabled"]);
        Assert.Contains("page-itms/enable\"", await b.GetStringAsync("/dashboard/connect/page-itms"));
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-itms/enable"));
        Assert.True((bool)(await Row("page-itms"))["enabled"]);
        list = await b.GetStringAsync("/dashboard/connect");
        Assert.Contains("Connected", list); Assert.Contains(">Edit<", list); Assert.Contains(">Test<", list); Assert.Contains(">Disable<", list); Assert.Contains("env-staging", list);
        Assert.DoesNotContain(Key, list); Assert.DoesNotContain("dp1:", list);

        // Changing: an empty key field keeps the key. A new address is tested at once: it carries on when the test succeeds, and is switched off when it fails.
        at = await Post("/dashboard/connect/page-itms", Fields("https://page-itms-2.example.test", ""));
        Assert.Contains("ok=1", at); Assert.Contains("It stays switched on.", at); Assert.Equal(3, other.Calls); Assert.Equal(Key, other.SeenKey);
        row = await Row("page-itms");
        Assert.Equal("SET", row["credential"]); Assert.True((bool)row["enabled"]); Assert.Equal("CONNECTED", Connections.HealthOf(row).Code);
        other.Fail = new HttpRequestException("refused");
        at = await Post("/dashboard/connect/page-itms", Fields("https://page-itms-3.example.test", ""));
        Assert.Contains("ok=0", at); Assert.Contains("Website not reachable.", at); Assert.Contains("switched off until a test succeeds", at);
        row = await Row("page-itms");
        Assert.Equal("SET", row["credential"]); Assert.False((bool)row["enabled"]); Assert.Equal("UNAVAILABLE", Connections.HealthOf(row).Code);
        other.Fail = null;
        detail = await b.GetStringAsync("/dashboard/connect/page-itms");
        Assert.Contains("Change history", detail); Assert.Contains("Not reachable", detail); Assert.DoesNotContain(Key, detail);

        // Someone who is not a Super Admin can look, and nothing more: every form is refused on the server.
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "conn-viewer", EmployeeNumber = "CONN-VIEWER", Name = "Conn Viewer", Role = "Admin" }, "test-admin"));
            await DashboardAuth.SetPasswordAsync(c, "conn-viewer", Password, "test");
            Assert.Equal(200, (await IntegrationStore.TestAsync(c, "page-itms", new HttpClient(other), Boss)).Status);
            Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "page-itms", true, Boss)).Status);
        }
        var v = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await v.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "conn-viewer", ["password"] = Password }));
        // 2.15.2: anyone but a Super Admin does not see API Connections at all: not in the menu, not as a button, not as a page.
        foreach (string hidden in new[] { "/dashboard/connect", "/dashboard/connect/page-itms", "/dashboard/connect/new" })
        {
            var gone = await v.GetAsync(hidden);
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            string text = await gone.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Page ITMS", text); Assert.DoesNotContain("name=\"secret\"", text); Assert.DoesNotContain(Key, text);
        }
        foreach (string page in new[] { "/dashboard", "/dashboard/usbs", "/dashboard/itms", "/dashboard/lifecycle", "/dashboard/settings", "/dashboard/usbs/" + (await _f.NewUsb("Hidden link")).Id })
        {
            string text = await v.GetStringAsync(page);
            Assert.DoesNotContain("href=\"/dashboard/connect\"", text); Assert.DoesNotContain("href=\"/dashboard/connect/", text); Assert.DoesNotContain("ITMS API Connections</span>", text);
            Assert.Contains("href=\"/dashboard/connections\"", await v.GetStringAsync("/dashboard/settings"));   // another page with a similar address stays
        }
        Assert.Contains("href=\"/dashboard/connect\"", await b.GetStringAsync("/dashboard"));   // the Super Admin keeps it
        string vcsrf = Regex.Match(await v.GetStringAsync("/dashboard/account"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", vcsrf);
        int calls = other.Calls; before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        foreach (string post in new[] { "/dashboard/connect/new", "/dashboard/connect/page-itms", "/dashboard/connect/page-itms/test", "/dashboard/connect/page-itms/disable", "/dashboard/connect/page-itms/enable", "/dashboard/connect/page-itms/remove" })
        {
            var refused = await v.PostAsync(post, new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = vcsrf, ["name"] = "Viewer ITMS", ["environment"] = "staging", ["base_url"] = "https://viewer.example.test", ["secret"] = Key }));
            Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, post + " " + refused.StatusCode);
        }
        row = await Row("page-itms");
        Assert.True((bool)row["enabled"]); Assert.Null(row["archived_at"]); Assert.Equal("Page ITMS", row["name"]); Assert.Equal("https://page-itms-3.example.test", row["base_url"]);
        Assert.Equal(calls, other.Calls); Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));
        Assert.Equal(6L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'conn-viewer'"));

        // Removing: refused while a USB sends to it; afterwards the key is erased and the history kept.
        var usb = await _f.NewUsb("Page connection in use");
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "page-itms", Boss)).Status);
        detail = await b.GetStringAsync("/dashboard/connect/page-itms");
        Assert.Contains(usb.Id, detail); Assert.Contains("page-itms/remove\"", detail); Assert.Contains("page-itms/remove\"", await b.GetStringAsync("/dashboard/connect"));
        at = await Post("/dashboard/connect/page-itms/remove");
        Assert.StartsWith("/dashboard/connect/page-itms?", at); Assert.Contains("ok=0", at);
        Assert.Equal(Key, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Body["api_key"]);
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-itms/disable"));
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);               // switched off: its USBs stop at once
        // A retired USB does not keep the connection: deleting releases it, from the list as well as from the connection's page.
        await _f.ExecAsync("UPDATE usb_devices SET status = 'RETIRED' WHERE registration_id = @r", ("r", usb.Id));
        at = await Post("/dashboard/connect/page-itms/remove", ("from", "list"));
        Assert.StartsWith("/dashboard/connect?", at); Assert.Contains("ok=1", at);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE registration_id = '" + usb.Id + "' AND integration_code IS NULL AND NOT itms_submit"));
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT secret || secret_hint FROM integrations WHERE code = 'page-itms' AND archived_at IS NOT NULL AND NOT enabled"));
        Assert.DoesNotContain("Page ITMS", await b.GetStringAsync("/dashboard/connect"));
        Assert.Contains("does not exist or was removed", await b.GetStringAsync("/dashboard/connect/page-itms"));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE target = 'page-itms'") >= 5);
        Assert.Equal(0L, await KeyInAudit(Key));
    }
}
