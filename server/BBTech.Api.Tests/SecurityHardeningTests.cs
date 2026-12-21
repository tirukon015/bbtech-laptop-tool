using System.Net;
using System.Text.RegularExpressions;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.8.0 security pass: the sign-in limit holds under simultaneous attempts, an unused session ends, credentials and
/// Hub-wide settings are a Super Admin's on the server, a record is corrected only from the USB that made it, the
/// keyless enrollment route is limited, and the last Super Admin cannot be removed.
/// </summary>
[Collection("itms-integration")]
public sealed class SecurityHardeningTests : IClassFixture<ApiFixture>
{
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public SecurityHardeningTests(ApiFixture f) { _f = f; }

    private HttpClient Browser() => _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
    private static Task<HttpResponseMessage> Post(HttpClient b, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
    private async Task Person(string id, string role)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = id, EmployeeNumber = id.ToUpperInvariant(), Name = "Person " + id, Role = role }, "test"));
        await DashboardAuth.SetPasswordAsync(c, id, Password, "test");
    }

    [Fact]
    public async Task ManySignInsAtOnce_GetNoMoreGuessesThanOneAtATime()
    {
        await Person("sec-burst", "Admin");
        // Forty wrong passwords at the same moment, each on its own connection.
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            await using var c = await _f.Db.OpenAsync();
            return (await DashboardAuth.CheckPasswordAsync(c, "sec-burst", "wrong password number " + i)).Problem;
        }));
        Assert.Equal(DashboardAuth.MaxFailures, results.Count(p => p == DashboardAuth.Generic));          // only these were compared with the real password
        Assert.Equal(40 - DashboardAuth.MaxFailures, results.Count(p => p == DashboardAuth.Locked));
        Assert.Equal((long)DashboardAuth.MaxFailures, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'DASHBOARD_SIGNIN_FAILED' AND actor_user_id = 'sec-burst' AND details = 'wrong password'"));
        await using var conn = await _f.Db.OpenAsync();
        Assert.Equal(DashboardAuth.Locked, (await DashboardAuth.CheckPasswordAsync(conn, "sec-burst", Password)).Problem);   // the right password too, while paused
        // After the pause a new count starts, and the right password signs in and clears it.
        await _f.ScalarAsync<object>("UPDATE dashboard_credentials SET locked_until = now() - interval '1 second' WHERE user_id = 'sec-burst' RETURNING 1");
        Assert.Equal(DashboardAuth.Generic, (await DashboardAuth.CheckPasswordAsync(conn, "sec-burst", "still wrong 123456")).Problem);
        Assert.Equal(1, await _f.ScalarAsync<int>("SELECT failed_count FROM dashboard_credentials WHERE user_id = 'sec-burst'"));
        Assert.NotNull((await DashboardAuth.CheckPasswordAsync(conn, "sec-burst", Password)).User);
        Assert.Equal(0, await _f.ScalarAsync<int>("SELECT failed_count FROM dashboard_credentials WHERE user_id = 'sec-burst'"));
    }

    [Fact]
    public async Task ASessionNobodyUses_EndsBeforeItsLifetimeDoes()
    {
        await Person("sec-idle", "Admin");
        var b = Browser();
        await Post(b, "/dashboard/login", ("user", "sec-idle"), ("password", Password));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);
        // Used a little while ago: still signed in, and a page view does not write the session each time.
        await _f.ScalarAsync<object>("UPDATE dashboard_sessions SET last_seen_at = now() - interval '20 seconds' WHERE user_id = 'sec-idle' RETURNING 1");
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);
        Assert.True(await _f.ScalarAsync<bool>("SELECT bool_and(last_seen_at < now() - interval '15 seconds') FROM dashboard_sessions WHERE user_id = 'sec-idle' AND NOT revoked"));
        await _f.ScalarAsync<object>("UPDATE dashboard_sessions SET last_seen_at = now() - interval '5 minutes' WHERE user_id = 'sec-idle' RETURNING 1");
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);
        Assert.True(await _f.ScalarAsync<bool>("SELECT bool_or(last_seen_at > now() - interval '1 minute') FROM dashboard_sessions WHERE user_id = 'sec-idle' AND NOT revoked"));
        // Left alone for longer than the idle limit: signed out, although the session had hours of lifetime left.
        await _f.ScalarAsync<object>("UPDATE dashboard_sessions SET last_seen_at = now() - @t WHERE user_id = 'sec-idle' RETURNING 1", ("t", DashboardAuth.IdleLimit + TimeSpan.FromMinutes(1)));
        Assert.True(await _f.ScalarAsync<bool>("SELECT bool_and(expires_at > now() + interval '1 hour') FROM dashboard_sessions WHERE user_id = 'sec-idle' AND NOT revoked"));
        var after = await b.GetAsync("/dashboard/usbs");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode); Assert.Contains("/dashboard/login", after.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task CredentialsAccountsUpdatesAndHubSettings_AreASuperAdmins_OnTheServer()
    {
        foreach (string p in new[] { "/dashboard/wifi", "/dashboard/settings", "/dashboard/connections", "/dashboard/connections/1f0e7c3e-0000-4000-8000-000000000001/revoke",
                     "/dashboard/accounts/someone/access", "/dashboard/accounts/someone/invite", "/dashboard/updates/2.8.0/status", "/dashboard/signin-settings/test-email",
                     "/dashboard/connect/new", "/dashboard/connect/itms/test", "/dashboard/connect/queue/itms/x/1/cancel", "/dashboard/api/itms",   // 2.9.0: every connection form, by path as well
                     // 2.12.0: activating a USB and everything that decides whether and where it sends
                     "/dashboard/usbs", "/dashboard/usbs/BBT-USB-0001/itms", "/dashboard/usbs/BBT-USB-0001/status", "/dashboard/usbs/BBT-USB-0001/revoke", "/dashboard/usbs/BBT-USB-0001/enrollment", "/dashboard/usbs/BBT-USB-0001/accept-identity" })
            Assert.True(DashboardAuth.SuperAdminOnly(p), p);
        foreach (string p in new[] { "/dashboard/usbs/BBT-USB-0001/rename", "/dashboard/usbs/BBT-USB-0001/group", "/dashboard/usbsx", "/dashboard/account/password", "/dashboard/account/sessions", "/dashboard/employees", "/dashboard/config",
                     "/dashboard/connectx", "/dashboard/apix", "/v2/inspections", "/dashboard/settingsx" })
            Assert.False(DashboardAuth.SuperAdminOnly(p), p);

        await Person("sec-admin", "Admin");
        var b = Browser();
        await Post(b, "/dashboard/login", ("user", "sec-admin"), ("password", Password));
        string csrf = Regex.Match(await b.GetStringAsync("/dashboard/account"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", csrf);
        long usbs = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices");
        string settings = await _f.ScalarAsync<string>("SELECT string_agg(key || '=' || value, ';' ORDER BY key) FROM platform_settings");
        long wifi = await _f.ScalarAsync<long>("SELECT count(*) FROM wifi_networks"), keys = await _f.ScalarAsync<long>("SELECT count(*) FROM integration_keys");

        // An administrator who is not a Super Admin sends the forms directly, whatever the page showed.
        foreach (var (url, form) in new[]
        {
            ("/dashboard/wifi", new[] { ("ssid", "Planted"), ("password", "planted-password-1"), ("csrf", csrf) }),
            ("/dashboard/settings", new[] { ("timezone", "UTC"), ("csrf", csrf) }),
            ("/dashboard/connections", new[] { ("name", "Planted key"), ("csrf", csrf) }),
            ("/dashboard/accounts/touhidul/access", new[] { ("enabled", "0"), ("csrf", csrf) }),
            ("/dashboard/accounts/kamal/invite", new[] { ("email", "planted@example.test"), ("csrf", csrf) }),
            ("/dashboard/updates/9.9.9/status", new[] { ("status", "WITHDRAWN"), ("csrf", csrf) }),
            ("/dashboard/usbs", new[] { ("label", "Sec bench"), ("connection", "itms"), ("csrf", csrf) }),   // 2.12.0: activating a USB decides what may reach ITMS
        })
        {
            var r = await Post(b, url, form);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("Super Admin", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(settings, await _f.ScalarAsync<string>("SELECT string_agg(key || '=' || value, ';' ORDER BY key) FROM platform_settings"));
        Assert.Equal(wifi, await _f.ScalarAsync<long>("SELECT count(*) FROM wifi_networks"));
        Assert.Equal(keys, await _f.ScalarAsync<long>("SELECT count(*) FROM integration_keys"));
        Assert.True(await _f.ScalarAsync<bool>("SELECT coalesce((SELECT sign_in_enabled FROM hub_accounts WHERE user_id = 'touhidul'), true)"));
        Assert.Equal(usbs, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices"));
        Assert.Equal(7L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'sec-admin'"));
        // What an administrator runs day to day stays theirs: their own account, and reading the USB pages.
        Assert.NotEqual(HttpStatusCode.Forbidden, (await Post(b, "/dashboard/account/sessions", ("csrf", csrf))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);
    }

    [Fact]
    public async Task ARecordIsCorrected_OnlyFromTheUsbThatMadeIt()
    {
        var mine = await _f.NewUsb("sec owner");
        var other = await _f.NewUsb("sec other");
        var r1 = SealedInspection.Seal(PlatformTestKit.Document(serial: "SECOWNER01", usb: mine.Id));
        Assert.Equal(HttpStatusCode.Created, (await mine.Http.Upload(r1)).Status);
        Guid id = Guid.Parse(r1.InspectionId.ToString());

        // The other USB knows the inspection (its id and hash are printed on the record) and sends a "correction" as itself.
        var forged = r1.Revise("taken over"); forged.Usb = new UsbSource(UsbRegistrationId.Parse(other.Id), 1);
        var (status, body) = await other.Http.Upload(SealedInspection.Seal(forged));
        Assert.Equal(HttpStatusCode.Forbidden, status); Assert.Equal("NOT_YOUR_RECORD", body["error"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", id)));
        Assert.Equal(mine.Id, await _f.ScalarAsync<string>("SELECT usb_registration_id FROM inspections WHERE inspection_id = @i AND is_latest", ("i", id)));

        // The USB that made it corrects it as before.
        Assert.Equal(HttpStatusCode.Created, (await mine.Http.Upload(SealedInspection.Seal(r1.Revise("a real correction")))).Status);
        Assert.Equal(2, await _f.ScalarAsync<int>("SELECT revision FROM inspections WHERE inspection_id = @i AND is_latest", ("i", id)));
    }

    [Fact]
    public async Task RedeemingEnrollmentCodes_IsLimitedByAddress()
    {
        var http = _f.Factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (int i = 0; i < 70; i++)
            codes.Add((await http.PostAsync("/v2/usb/enroll", new StringContent("{\"code\":\"NOT-A-REAL-CODE-" + i + "\"}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.DoesNotContain(HttpStatusCode.OK, codes); Assert.DoesNotContain(HttpStatusCode.Created, codes);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        Assert.True(codes.Count(c => c != HttpStatusCode.TooManyRequests) <= 60);
    }

    [Fact]
    public async Task TheLastSuperAdmin_CannotBeRetired_AndARetiredAccountKeepsItsHistory()
    {
        await Person("sec-temp", "Super Admin");
        var b = Browser();
        await Post(b, "/dashboard/login", ("user", "sec-temp"), ("password", Password));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);
        await using var c = await _f.Db.OpenAsync();
        // "touhidul" (the fixture's Super Admin) has no way to sign in yet, so the temporary account is the only working one.
        await _f.ScalarAsync<object>("DELETE FROM dashboard_credentials WHERE user_id <> 'sec-temp' AND user_id IN (SELECT u.user_id FROM users u JOIN roles r ON r.code = u.role_code WHERE r.name = 'Super Admin') RETURNING 1");
        Assert.StartsWith("Refused", await HubAccounts.RetireAsync(c, "sec-temp", "test", "Test", "must be refused"));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/usbs")).StatusCode);                 // nothing was changed
        Assert.Equal("There is no such account.", await HubAccounts.RetireAsync(c, "sec-nobody", "test", "Test", ""));

        await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");                             // now the owner can sign in
        Assert.Null(await HubAccounts.RetireAsync(c, "sec-temp", "test", "Test", "no longer needed"));
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard/usbs")).StatusCode);           // signed out at once
        var again = await Post(Browser(), "/dashboard/login", ("user", "sec-temp"), ("password", Password));
        Assert.DoesNotContain("/dashboard?", again.Headers.Location?.OriginalString ?? ""); Assert.NotEqual("/dashboard", again.Headers.Location?.OriginalString);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_credentials WHERE user_id = 'sec-temp'"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM users WHERE user_id = 'sec-temp' AND NOT active AND deleted_at IS NULL"));   // kept, for the history that names it
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ACCOUNT_RETIRED' AND target = 'sec-temp'"));
    }
}
