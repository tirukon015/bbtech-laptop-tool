using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.17.0: role-based access to the Hub website, and the Laptop Tool download behind sign-in. A role with no access
/// cannot sign in; what a role was given is checked on the server for every page and form; only a Super Admin
/// changes it. The download folder here is a temporary folder with made-up files.
/// </summary>
public sealed class Access217Tests : IClassFixture<ApiFixture>, IDisposable
{
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-dl-" + Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> _app;

    public Access217Tests(ApiFixture f)
    {
        _f = f;
        foreach (var (v, name, text) in new[] { ("2.16.0", "BBTech-Laptop-Tool-2.16.0.exe", "old program"), ("2.17.0", "BBTech-Laptop-Tool-2.17.0.exe", "new program") })
        {
            Directory.CreateDirectory(Path.Combine(_dir, v));
            File.WriteAllText(Path.Combine(_dir, v, name), text);
            File.WriteAllText(Path.Combine(_dir, v, "SHA256SUMS.txt"), "not offered");
        }
        Directory.CreateDirectory(Path.Combine(_dir, "notes"));
        File.WriteAllText(Path.Combine(_dir, "notes", "secret.exe"), "not a version folder");
        _app = _f.Factory.WithWebHostBuilder(b => b.UseSetting("Hub:DownloadsDirectory", _dir));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task MakeUser(string user, string role)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = user, EmployeeNumber = user.ToUpperInvariant(), Name = "Person " + user, Role = role }, "test"));
    }

    private HttpClient Browser() => _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private async Task<(HttpClient Browser, string Csrf)> SignedIn(string user, string role)
    {
        if (user != "touhidul") await MakeUser(user, role);
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, user, Password, "test");
        var b = Browser();
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/account");
        return (b, Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> Post(HttpClient b, string csrf, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

    private Task Give(string role, params string[] access) => SetAccess(role, access);
    private async Task SetAccess(string role, string[] access)
    {
        await _f.ExecAsync("DELETE FROM hub_role_access WHERE role_code = @r", ("r", role));
        foreach (string a in access) await _f.ExecAsync("INSERT INTO hub_role_access (role_code, access_code) VALUES (@r, @a)", ("r", role), ("a", a));
    }

    [Fact]
    public async Task Migration_gives_every_administrator_role_everything_and_no_other_role_anything()
    {
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_role_access WHERE role_code = 'Admin' AND granted_by = 'migration 037'"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_role_access a JOIN roles r ON r.code = a.role_code WHERE (NOT r.is_admin OR r.code = 'Super Admin') AND a.granted_by = 'migration 037'"));
    }

    [Fact]
    public void The_rules_of_a_role_are_decided_in_one_place()
    {
        ServerUser U(string role, bool admin, params string[] a) => new() { UserId = "x", Name = "X", Role = role, RoleIsAdmin = admin, Active = true, HubAccess = new HashSet<string>(a) };
        Assert.True(U("Super Admin", true).MayHub(HubAccess.Manage));                       // always everything, with no rows
        Assert.False(U("Admin", true).MaySignIn);                                            // an administrator role with nothing ticked stays out
        Assert.True(U("Admin", true, "VIEW").MayHub(HubAccess.View));
        Assert.False(U("Admin", true, "VIEW").MayHub(HubAccess.Manage));
        Assert.False(U("Technician", false, "VIEW", "MANAGE").MayHub(HubAccess.Manage));   // making changes is never for a non-administrator role
        Assert.True(U("Technician", false, "DOWNLOADS").MaySignIn);
        Assert.False(new ServerUser { UserId = "x", Name = "X", Role = "Admin", RoleIsAdmin = true, Active = false, HubAccess = new HashSet<string> { "VIEW" } }.MaySignIn);
        Assert.Null(HubAccess.Needed("/dashboard/account/password", true));
        Assert.Null(HubAccess.Needed("/dashboard/logout", true));
        Assert.Equal(HubAccess.Downloads, HubAccess.Needed("/dashboard/downloads/laptop-tool/2.17.0/x.exe", false));
        Assert.Equal(HubAccess.View, HubAccess.Needed("/dashboard/usbs", false));
        Assert.Equal(HubAccess.Manage, HubAccess.Needed("/dashboard/employees", true));
        Assert.Equal(HubAccess.View, HubAccess.Needed("/dashboard/downloadsX", false));     // only the real address counts as Downloads
        Assert.True(DashboardAuth.SuperAdminOnly("/dashboard/access/roles"));
    }

    [Fact]
    public async Task A_role_without_access_cannot_sign_in()
    {
        await MakeUser("tech217a", "QC Inspector");
        await SetAccess("QC Inspector", Array.Empty<string>());
        await using (var c = await _f.Db.OpenAsync())
            await Assert.ThrowsAsync<InvalidOperationException>(() => DashboardAuth.SetPasswordAsync(c, "tech217a", Password, "test"));
        // even with a password in place the sign-in is refused, and no page opens
        await Give("QC Inspector", "DOWNLOADS");
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "tech217a", Password, "test");
        await SetAccess("QC Inspector", Array.Empty<string>());
        var b = Browser();
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "tech217a", ["password"] = Password }));
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard/downloads")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard")).StatusCode);
        Assert.Contains("/dashboard/login", (await b.GetAsync("/dashboard/downloads")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_download_only_role_gets_the_downloads_and_nothing_else()
    {
        await Give("E-Commerce Specialist", "DOWNLOADS");
        var (b, csrf) = await SignedIn("ecom217", "E-Commerce Specialist");
        var home = await b.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
        Assert.Equal("/dashboard/downloads", home.Headers.Location!.ToString());

        string page = await b.GetStringAsync("/dashboard/downloads");
        Assert.Contains("BBTech-Laptop-Tool-2.17.0.exe", page);
        Assert.Contains("BBTech-Laptop-Tool-2.16.0.exe", page);
        Assert.True(page.IndexOf("2.17.0", StringComparison.Ordinal) < page.IndexOf("2.16.0", StringComparison.Ordinal));   // newest first
        Assert.DoesNotContain("SHA256SUMS", page);
        Assert.DoesNotContain("secret.exe", page);
        // its menu is what it has: no Hub section, no search
        Assert.DoesNotContain("href=\"/dashboard/usbs\"", page);
        Assert.DoesNotContain("href=\"/dashboard/employee-activity\"", page);
        Assert.DoesNotContain("/dashboard/access", page);
        Assert.DoesNotContain("topsearch", page);
        Assert.DoesNotContain("<details class=\"menu\">", page);   // no "New" menu either
        Assert.Contains("href=\"/dashboard/account\"", page);

        var file = await b.GetAsync("/dashboard/downloads/laptop-tool/2.17.0/BBTech-Laptop-Tool-2.17.0.exe");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("new program", await file.Content.ReadAsStringAsync());
        Assert.Equal("application/octet-stream", file.Content.Headers.ContentType!.MediaType);
        Assert.Contains("attachment", file.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'TOOL_DOWNLOADED' AND actor_user_id = 'ecom217'"));

        foreach (string url in new[] { "/dashboard/downloads/laptop-tool/2.17.0/SHA256SUMS.txt", "/dashboard/downloads/laptop-tool/notes/secret.exe",
                     "/dashboard/downloads/laptop-tool/2.17.0/..%2F2.16.0%2FBBTech-Laptop-Tool-2.16.0.exe", "/dashboard/downloads/laptop-tool/9.9.9/BBTech-Laptop-Tool-2.17.0.exe",
                     "/dashboard/usbs", "/dashboard/employees", "/dashboard/audit", "/dashboard/accounts", "/dashboard/access", "/dashboard/settings", "/dashboard/trace" })
            Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, csrf, "/dashboard/departments", ("code", "ZZ"), ("name", "ZZ"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, csrf, "/dashboard/access/roles", ("role_0", "E-Commerce Specialist"), ("a_0_VIEW", "1"))).StatusCode);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_role_access WHERE role_code = 'E-Commerce Specialist' AND access_code = 'VIEW'"));
    }

    [Fact]
    public async Task Without_sign_in_nothing_is_downloaded()
    {
        var b = Browser();
        foreach (string url in new[] { "/dashboard/downloads", "/dashboard/downloads/laptop-tool/2.17.0/BBTech-Laptop-Tool-2.17.0.exe" })
        {
            var r = await b.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Contains("/dashboard/login", r.Headers.Location!.ToString());
        }
    }

    [Fact]
    public async Task A_view_only_role_looks_and_changes_nothing()
    {
        await Give("Technician", "VIEW");
        var (b, csrf) = await SignedIn("tech217v", "Technician");
        string page = await b.GetStringAsync("/dashboard/employees");
        Assert.Contains("View only", page);
        Assert.Contains("data-access=\"view\"", page);
        Assert.DoesNotContain("href=\"/dashboard/downloads\"", page);   // not given Downloads: not in the menu
        Assert.DoesNotContain("/dashboard/access", page);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/downloads")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/access")).StatusCode);
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM departments");
        var refused = await Post(b, csrf, "/dashboard/departments", ("code", "ZZ217"), ("name", "ZZ 217"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM departments"));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'tech217v'") >= 1);
    }

    [Fact]
    public async Task An_administrator_keeps_everything_but_the_super_admin_pages()
    {
        var (b, csrf) = await SignedIn("admin217", "Admin");
        string page = await b.GetStringAsync("/dashboard");
        Assert.Contains("href=\"/dashboard/downloads\"", page);
        Assert.DoesNotContain("View only", page);
        Assert.DoesNotContain("/dashboard/access", page);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/downloads")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/access")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, csrf, "/dashboard/access/roles", ("role_0", "Admin"))).StatusCode);
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_role_access WHERE role_code = 'Admin'"));
    }

    [Fact]
    public async Task The_super_admin_gives_and_takes_access_and_it_is_recorded()
    {
        var (boss, csrf) = await SignedIn("touhidul", "Super Admin");
        await Give("Admin / Co-Founder", "VIEW", "MANAGE", "DOWNLOADS");
        await SetAccess("QC Inspector", Array.Empty<string>());
        string page = await boss.GetStringAsync("/dashboard/access");
        Assert.Contains("Roles &amp; access", page);
        Assert.Contains("Always everything", page);
        var rows = Regex.Matches(page, "name=\"role_(\\d+)\" value=\"([^\"]+)\"").ToDictionary(m => WebUtility.HtmlDecode(m.Groups[2].Value), m => m.Groups[1].Value);
        Assert.Contains("QC Inspector", rows.Keys);

        // the whole table is sent, as the browser does: every role keeps its ticks except the ones changed here
        var form = new List<(string, string)>();
        foreach (var (role, i) in rows)
        {
            form.Add(("role_" + i, role));
            var have = new List<string>();
            await using (var c = await _f.Db.OpenAsync())
                have = (await HubAccess.RolesAsync(c)).First(r => r.Code == role).Access.ToList();
            if (role == "QC Inspector") have = new List<string> { "DOWNLOADS", "MANAGE" };          // MANAGE is not for this role: dropped
            if (role == "Admin / Co-Founder") have = new List<string> { "MANAGE" };                // MANAGE brings VIEW; Downloads is taken away
            if (role == "Super Admin") have = new List<string>();                                  // cannot be reduced
            foreach (string a in have) form.Add(("a_" + i + "_" + a, "1"));
        }
        await MakeUser("cof217", "Admin / Co-Founder");
        var r = await Post(boss, csrf, "/dashboard/access/roles", form.ToArray());
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("ok=1", r.Headers.Location!.ToString());

        Assert.Equal("DOWNLOADS", await _f.ScalarAsync<string>("SELECT string_agg(access_code, ',' ORDER BY access_code) FROM hub_role_access WHERE role_code = 'QC Inspector'"));
        Assert.Equal("MANAGE,VIEW", await _f.ScalarAsync<string>("SELECT string_agg(access_code, ',' ORDER BY access_code) FROM hub_role_access WHERE role_code = 'Admin / Co-Founder'"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_role_access WHERE role_code = 'Super Admin'"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ROLE_ACCESS_CHANGED' AND target = 'QC Inspector' AND new_value = 'Downloads'"));
        Assert.Equal(HttpStatusCode.OK, (await boss.GetAsync("/dashboard/access")).StatusCode);   // the Super Admin is still in

        // taking everything away signs the role's people out at once
        var (co, _) = await SignedIn("cof217", "Admin / Co-Founder");
        Assert.Equal(HttpStatusCode.OK, (await co.GetAsync("/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await co.GetAsync("/dashboard/downloads")).StatusCode);
        var none = form.Where(x => !x.Item1.StartsWith("a_" + rows["Admin / Co-Founder"] + "_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(boss, csrf, "/dashboard/access/roles", none)).StatusCode);
        var after = await co.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Contains("/dashboard/login", after.Headers.Location!.ToString());
        await Give("Admin / Co-Founder", "VIEW", "MANAGE", "DOWNLOADS");
    }

    [Fact]
    public async Task The_super_admin_lets_a_person_in_by_their_google_address()
    {
        await Give("E-Commerce Specialist", "DOWNLOADS");
        await MakeUser("ecom217g", "E-Commerce Specialist");
        await MakeUser("noaccess217", "QC Inspector");
        var (boss, csrf) = await SignedIn("touhidul", "Super Admin");
        string list = await boss.GetStringAsync("/dashboard/accounts");
        Assert.Contains("Person ecom217g", list);
        Assert.Contains("/dashboard/accounts/ecom217g/google-email", list);

        var ok = await Post(boss, csrf, "/dashboard/accounts/ecom217g/google-email", ("email", "ecom217g@example.test"));
        Assert.Contains("ok=1", ok.Headers.Location!.ToString());
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_accounts WHERE user_id = 'ecom217g' AND email = 'ecom217g@example.test' AND email_verified_at IS NOT NULL"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'GOOGLE_EMAIL_ALLOWED' AND target = 'ecom217g'"));
        // the first Google sign-in with that address connects it; any other address stays out
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Null(await HubAccounts.ConnectGoogleByEmailAsync(c, "sub-other", "someone.else@example.test"));
            Assert.Equal("ecom217g", await HubAccounts.ConnectGoogleByEmailAsync(c, "sub-ecom217g", "ECOM217G@example.test"));
        }

        Assert.Contains("ok=0", (await Post(boss, csrf, "/dashboard/accounts/ecom217g/google-email", ("email", "another@example.test"))).Headers.Location!.ToString());   // can already sign in
        Assert.Contains("ok=0", (await Post(boss, csrf, "/dashboard/accounts/noaccess217/google-email", ("email", "noaccess@example.test"))).Headers.Location!.ToString()); // role has no access
        Assert.Contains("ok=0", (await Post(boss, csrf, "/dashboard/accounts/ecom217g/google-email", ("email", "not an address"))).Headers.Location!.ToString());

        var (admin, acsrf) = await SignedIn("admin217g", "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(admin, acsrf, "/dashboard/accounts/ecom217g/google-email", ("email", "x@example.test"))).StatusCode);   // Super Admin only
    }
}
