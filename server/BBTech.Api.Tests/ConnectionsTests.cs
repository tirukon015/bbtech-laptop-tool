using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.8.0: Connections, the guided way to connect another system. One form creates it switched off with the key
/// encrypted; a test is a real request and is reported in plain words; activation is a separate step that needs a
/// test that succeeded; and a key is never shown again.
/// </summary>
[Collection("itms-integration")]
public sealed class ConnectionsTests : IClassFixture<ApiFixture>
{
    private const string Key = "test-only-connection-key-123456", Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ConnectionsTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    /// <summary>Stands in for the other system: answers as told, or fails the way a network does.</summary>
    private sealed class Other : HttpMessageHandler
    {
        public HttpStatusCode Answer = HttpStatusCode.OK; public Exception Fail; public int Calls; public HttpRequestMessage Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Seen = request;
            if (Fail != null) throw Fail;
            return Task.FromResult(new HttpResponseMessage(Answer) { Content = new StringContent("{}") });
        }
    }

    private async Task<Dictionary<string, object>> Row(string code) { await using var c = await _f.Db.OpenAsync(); return await IntegrationStore.FindAsync(c, code); }

    [Fact]
    public async Task OneStepCreates_SwitchedOff_Encrypted_AndAMistakeLeavesNothingBehind()
    {
        await using var c = await _f.Db.OpenAsync();
        var cloud = Connections.PresetOf("cloud");
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        Assert.Equal("SUPER_ADMIN_REQUIRED", (await Connections.CreateAsync(c, cloud, "Create cloud", "https://create.example.test", Key, null, null, PlainAdmin)).Body["error"]);
        Assert.Equal("INVALID_SERVICE", (await Connections.CreateAsync(c, null, "Create cloud", "https://create.example.test", Key, null, null, Boss)).Body["error"]);
        Assert.Equal("INVALID_ADDRESS", (await Connections.CreateAsync(c, cloud, "Create cloud", "create.example.test", Key, null, null, Boss)).Body["error"]);
        Assert.Equal("INVALID_ADDRESS", (await Connections.CreateAsync(c, cloud, "Create cloud", "http://create.example.test", Key, null, null, Boss)).Body["error"]);   // not HTTPS
        Assert.Equal("INVALID_CREDENTIAL", (await Connections.CreateAsync(c, cloud, "Create cloud", "https://create.example.test", "short", null, null, Boss)).Body["error"]);
        Assert.Equal("INVALID_USER", (await Connections.CreateAsync(c, Connections.PresetOf("custom"), "Create custom", "https://custom.example.test", Key, "BASIC", " ", Boss)).Body["error"]);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));                                   // nothing half made

        var made = await Connections.CreateAsync(c, cloud, "Create cloud", "https://create.example.test/", Key, "NONE", null, Boss);   // the sign-in choice is for a custom service only
        Assert.Equal(200, made.Status);
        var r = await Row((string)made.Body["code"]);
        Assert.Equal("https://create.example.test", r["base_url"]); Assert.Equal("cloud", r["environment"]); Assert.Equal("CLOUD", r["kind"]); Assert.Equal("BEARER", r["auth_type"]);
        Assert.False((bool)r["enabled"]); Assert.Equal("SET", r["credential"]); Assert.False(r.ContainsKey("secret"));
        string stored = await _f.ScalarAsync<string>("SELECT secret FROM integrations WHERE code = @c", ("c", (string)r["code"]));
        Assert.StartsWith("dp1:", stored); Assert.DoesNotContain(Key, stored);
        Assert.Equal("NOT_TESTED", Connections.HealthOf(r).Code);

        // The same address as another environment is refused by the store; the shell made for it is taken away again.
        before = await _f.ScalarAsync<long>("SELECT count(*) FROM integrations");
        Assert.Equal("ADDRESS_IN_OTHER_ENVIRONMENT", (await Connections.CreateAsync(c, Connections.PresetOf("production"), "Create clash", "https://create.example.test", Key, null, null, Boss)).Body["error"]);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE new_value LIKE '%" + Key + "%' OR details LIKE '%" + Key + "%' OR old_value LIKE '%" + Key + "%'"));
    }

    [Fact]
    public async Task ATestIsARealRequest_ToldInPlainWords_AndNeverSwitchesAConnectionOn()
    {
        await using var c = await _f.Db.OpenAsync();
        string code = (string)(await Connections.CreateAsync(c, Connections.PresetOf("cloud"), "Tested cloud", "https://tested.example.test", Key, null, null, Boss)).Body["code"];
        var other = new Other(); var http = new HttpClient(other);

        // Not tested: it cannot be activated, and nothing has been sent anywhere.
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.Equal(0, other.Calls);

        async Task<(string Health, string Title)> Try()
        {
            int calls = other.Calls;
            var reply = await IntegrationStore.TestAsync(c, code, http, Boss);
            Assert.Equal(calls + 1, other.Calls);                                    // every test really asked the other system
            var r = await Row(code);
            Assert.False((bool)r["enabled"]);                                        // and none of them switched it on
            return (Connections.HealthOf(r).Code, Connections.Explain(reply.Status == 200 ? "" : (string)reply.Body["error"], r).Title);
        }
        other.Answer = HttpStatusCode.Unauthorized;         Assert.Equal(("AUTH_FAILED", "Incorrect API key."), await Try());
        other.Answer = HttpStatusCode.Forbidden;            Assert.Equal(("AUTH_FAILED", "Authentication rejected."), await Try());
        other.Answer = HttpStatusCode.BadGateway;           Assert.Equal(("UNAVAILABLE", "Server unavailable."), await Try());
        other.Answer = HttpStatusCode.NotFound;             Assert.Equal(("UNAVAILABLE", "Invalid URL."), await Try());
        other.Fail = new HttpRequestException("refused");   Assert.Equal(("UNAVAILABLE", "Server unavailable."), await Try());
        other.Fail = new TaskCanceledException("slow");     Assert.Equal(("UNAVAILABLE", "Timeout."), await Try());
        Assert.Equal("NOT_TESTED", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);   // a failed test is no test
        other.Fail = null; other.Answer = HttpStatusCode.OK; Assert.Equal(("DISABLED", "Connected successfully."), await Try());
        Assert.Equal("Bearer " + Key, other.Seen.Headers.GetValues("Authorization").Single());

        // Activation is its own step, and only a Super Admin's.
        Assert.Equal(403, (await IntegrationStore.SetEnabledAsync(c, code, true, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        Assert.Equal("CONNECTED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal("NO_CHANGE", (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Body["error"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_CONNECTION_ACTIVATED' AND target = @c", ("c", code)));

        // Pointing it somewhere else, or giving it another key, makes it "not tested" again: the old test does not speak for the new target.
        var keep = new IntegrationStore.ProfileEdit(null, null, null, null, null, null, null);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://tested.example.test", "cloud", true, Boss, keep with { Timeout = "20" })).Status);
        Assert.Equal("CONNECTED", Connections.HealthOf(await Row(code)).Code);       // same target: the test still stands
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://moved.example.test", "cloud", true, Boss, keep)).Status);
        Assert.Equal("NOT_TESTED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, code, http, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, Key + "-2", Boss)).Status);
        Assert.Equal("NOT_TESTED", Connections.HealthOf(await Row(code)).Code);

        // No key, no test request at all.
        Assert.Equal(200, (await IntegrationStore.ClearAsync(c, code, Boss)).Status);
        int n = other.Calls;
        Assert.Equal("NOT_CONFIGURED", (await IntegrationStore.TestAsync(c, code, http, Boss)).Body["error"]);
        Assert.Equal(n, other.Calls);
        Assert.Equal("NOT_CONFIGURED", Connections.HealthOf(await Row(code)).Code);
        Assert.Equal("Service configuration incomplete.", Connections.Explain("NOT_CONFIGURED", await Row(code)).Title);
        Assert.Equal("NO_CHANGE", (await IntegrationStore.SetEnabledAsync(c, code, false, Boss)).Body["error"]);   // removing the key had already switched it off
    }

    [Fact]
    public async Task ThePages_WalkThroughTheSixSteps_AndNeverShowAKey()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string list = await b.GetStringAsync("/dashboard/connect");
        string csrf = Regex.Match(await b.GetStringAsync("/dashboard/connect/new?type=cloud"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        async Task<string> Post(string url, params (string, string)[] f) =>
            Uri.UnescapeDataString((await b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))))).Headers.Location!.OriginalString);

        Assert.Contains("<h2>Connections</h2>", list); Assert.Contains(">Connections</a>", list); Assert.Contains("Add connection</a>", list);
        foreach (string section in new[] { "ITMS: laptop inspection submission", "Employee performance: reporting", "Cloud services", "Custom integrations" }) Assert.Contains("<h3>" + section + "</h3>", list);
        Assert.Contains("Laptops are sent to", list); Assert.Contains("Delivery queue:", list);
        Assert.DoesNotContain(" style=", list);

        // Step 1: the four kinds of integration. Step 2: name, environment and address only; no key and no technical field yet.
        string choose = await b.GetStringAsync("/dashboard/connect/new");
        foreach (string t in new[] { "ITMS: laptop inspection submission", "Employee performance reporting", "Cloud service", "Custom integration" }) Assert.Contains("<b>" + t + "</b>", choose);
        string form = await b.GetStringAsync("/dashboard/connect/new?type=itms");
        Assert.Contains("name=\"name\"", form); Assert.Contains("name=\"base_url\"", form); Assert.Contains("name=\"environment\"", form); Assert.Contains("Production: the live system", form);
        foreach (string technical in new[] { "secret", "auth_header", "timeout_seconds", "test_path", "api_version", "auth_type", "endpoint_path" }) Assert.DoesNotContain("name=\"" + technical + "\"", form);
        Assert.Contains("name=\"endpoint_path\"", await b.GetStringAsync("/dashboard/connect/new?type=performance"));

        // A mistake comes back to the form with what was typed.
        string back = await Post("/dashboard/connect/new", ("type", "cloud"), ("name", "Page cloud"), ("environment", "cloud"), ("base_url", "page-cloud"), ("endpoint_path", ""));
        Assert.Contains("ok=0", back); Assert.Contains("name=Page cloud", back);
        Assert.Contains("ok=0", await Post("/dashboard/connect/new", ("type", "cloud"), ("name", "Page cloud"), ("environment", "cloud"), ("base_url", "https://10.1.2.3"), ("endpoint_path", "")));   // an internal address

        Assert.Equal("/dashboard/connect/page-cloud/auth", await Post("/dashboard/connect/new", ("type", "cloud"), ("name", "Page cloud"), ("environment", "cloud"), ("base_url", "https://page-cloud.example.test"), ("endpoint_path", "")));
        Assert.Null((await Row("page-cloud"))["saved_at"]);                                                                       // a draft until step 5

        // Step 3: the sign-in. The key is stored encrypted and never comes back.
        string auth = await b.GetStringAsync("/dashboard/connect/page-cloud/auth");
        Assert.Contains("name=\"secret\"", auth); Assert.Contains("name=\"auth_type\"", auth);
        Assert.Contains("ok=0", await Post("/dashboard/connect/page-cloud/auth", ("auth_type", "BEARER"), ("secret", "short"), ("auth_user", ""), ("auth_header", "")));
        string at = await Post("/dashboard/connect/page-cloud/auth", ("auth_type", "BEARER"), ("secret", Key), ("auth_user", ""), ("auth_header", ""));
        Assert.StartsWith("/dashboard/connect/page-cloud?", at); Assert.Contains("ok=1", at); Assert.DoesNotContain(Key, at);

        // Step 4: test. It cannot be saved as working, nor activated, around it.
        string detail = await b.GetStringAsync("/dashboard/connect/page-cloud");
        Assert.Contains("TEST CONNECTION", detail); Assert.Contains("Not tested", detail); Assert.Contains("Discard", detail);
        Assert.Contains("ends in ••••" + Key.Substring(Key.Length - 4), detail); Assert.DoesNotContain(Key, detail);
        Assert.Contains("Save the connection first", await Post("/dashboard/connect/page-cloud/activate"));
        Assert.False((bool)(await Row("page-cloud"))["enabled"]);
        string tested = await Post("/dashboard/connect/page-cloud/test");
        Assert.Contains("ok=0", tested); Assert.Matches("Page cloud: (Server unavailable|Timeout)\\.", tested);
        Assert.Contains("Last error", await b.GetStringAsync("/dashboard/connect/page-cloud"));

        // After a test that succeeded (recorded here as the other system would have): step 5 save, then step 6 activate, each separate.
        await _f.ScalarAsync<object>("UPDATE integrations SET last_test_ok = true, last_test_at = now(), last_ok_at = now() WHERE code = 'page-cloud' RETURNING 1");
        detail = await b.GetStringAsync("/dashboard/connect/page-cloud");
        Assert.Contains("Save connection", detail); Assert.DoesNotContain("page-cloud/activate\"", detail);
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-cloud/save"));
        Assert.NotNull((await Row("page-cloud"))["saved_at"]); Assert.False((bool)(await Row("page-cloud"))["enabled"]);
        Assert.Contains("page-cloud/activate\"", await b.GetStringAsync("/dashboard/connect/page-cloud"));
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-cloud/activate"));
        Assert.True((bool)(await Row("page-cloud"))["enabled"]);
        list = await b.GetStringAsync("/dashboard/connect");
        Assert.Contains("Connected", list); Assert.Contains(">Edit<", list); Assert.Contains(">Test<", list); Assert.Contains(">Deactivate<", list); Assert.Contains("View activity", list);
        Assert.DoesNotContain(Key, list); Assert.DoesNotContain("dp1:", list);
        string activity = await b.GetStringAsync("/dashboard/connect/page-cloud/activity");
        Assert.Contains("Creation and changes", activity); Assert.Contains("API_CONNECTION_SAVED", activity); Assert.Contains("API_CONNECTION_ACTIVATED", activity); Assert.DoesNotContain(Key, activity);

        // Editing: an empty key field keeps the key; a new address makes it "not tested".
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-cloud", ("name", "Page cloud"), ("base_url", "https://page-cloud-2.example.test"), ("secret", ""), ("timeout_seconds", "15"), ("test_path", "/health")));
        var row = await Row("page-cloud");
        Assert.Equal("SET", row["credential"]); Assert.Equal("NOT_TESTED", Connections.HealthOf(row).Code);
        Assert.Contains("ok=1", await Post("/dashboard/connect/page-cloud/disable"));

        // Someone who is not a Super Admin can look, and nothing more.
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "conn-viewer", EmployeeNumber = "CONN-VIEWER", Name = "Conn Viewer", Role = "Admin" }, "test-admin"));
            await DashboardAuth.SetPasswordAsync(c, "conn-viewer", Password, "test");
        }
        var v = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await v.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "conn-viewer", ["password"] = Password }));
        string seen = await v.GetStringAsync("/dashboard/connect");
        if (seen.Contains("<h2>Connections</h2>"))
        {
            Assert.DoesNotContain("Add connection</a>", seen); Assert.DoesNotContain("/test\"", seen);
            string vcsrf = Regex.Match(await v.GetStringAsync("/dashboard/connect/page-cloud"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
            Assert.DoesNotContain("name=\"secret\"", await v.GetStringAsync("/dashboard/connect/page-cloud"));
            var refused = await v.PostAsync("/dashboard/connect/page-cloud/activate", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = vcsrf.Length > 0 ? vcsrf : csrf }));
            Assert.False((bool)(await Row("page-cloud"))["enabled"]);
            Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect);
        }
    }
}
