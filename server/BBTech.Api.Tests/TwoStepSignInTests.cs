using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.8.0: two-step sign-in. The code algorithm matches the published standard; with it on, the password alone opens no
/// session; a code works once; wrong codes are limited; a recovery code works once; the key is never stored readable.
/// </summary>
[Collection("itms-integration")]
public sealed class TwoStepSignInTests : IClassFixture<ApiFixture>
{
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public TwoStepSignInTests(ApiFixture f) { _f = f; }

    private HttpClient Browser() => _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
    private static Task<HttpResponseMessage> Post(HttpClient b, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
    private async Task Person(string id)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = id, EmployeeNumber = id.ToUpperInvariant(), Name = "Person " + id, Role = "Admin" }, "test"));
        await DashboardAuth.SetPasswordAsync(c, id, Password, "test");
    }

    [Fact]
    public void Codes_MatchTheStandardsOwnTestValues()
    {
        // RFC 6238, Appendix B (SHA-1, key "12345678901234567890"): the last six digits of its eight-digit values.
        byte[] key = System.Text.Encoding.ASCII.GetBytes("12345678901234567890");
        foreach (var (unix, code) in new[] { (59L, "287082"), (1111111109L, "081804"), (1111111111L, "050471"), (1234567890L, "005924"), (2000000000L, "279037"), (20000000000L, "353130") })
            Assert.Equal(code, TwoStep.CodeAt(key, unix / TwoStep.Period));
        Assert.Equal(key, TwoStep.FromBase32(TwoStep.Base32(key)));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", TwoStep.Base32(key));                               // RFC 4648
        var at = DateTimeOffset.FromUnixTimeSeconds(1111111111).UtcDateTime;
        Assert.Equal(1111111111L / 30, TwoStep.Match(key, "050 471", at));                                   // spaces as apps print them
        Assert.NotNull(TwoStep.Match(key, "050471", at.AddSeconds(30))); Assert.Null(TwoStep.Match(key, "050471", at.AddSeconds(90)));
        Assert.Null(TwoStep.Match(key, "05047", at)); Assert.Null(TwoStep.Match(key, null, at));
    }

    [Fact]
    public async Task WithTwoStepOn_ThePasswordAloneOpensNothing_AndACodeWorksOnce()
    {
        await Person("two-a");
        var b = Browser();
        Assert.Equal("/dashboard", (await Post(b, "/dashboard/login", ("user", "two-a"), ("password", Password))).Headers.Location!.OriginalString);
        string account = await b.GetStringAsync("/dashboard/account");
        string csrf = Regex.Match(account, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.Contains("Two-step sign-in", account); Assert.Contains("Set up two-step sign-in", account);

        // Setting up needs the current password; the key is shown only while the setup is open; nothing changes until a code confirms it.
        Assert.Contains("ok=0", (await Post(b, "/dashboard/account/two-step/start", ("csrf", csrf), ("current", "not my password 123"))).Headers.Location!.OriginalString);
        await Post(b, "/dashboard/account/two-step/start", ("csrf", csrf), ("current", Password));
        account = await b.GetStringAsync("/dashboard/account");
        string key = Regex.Match(account, "<code class=\"key\">([A-Z2-7 ]+)</code>").Groups[1].Value.Replace(" ", "");
        Assert.Equal(32, key.Length);
        string stored = await _f.ScalarAsync<string>("SELECT secret FROM dashboard_two_step WHERE user_id = 'two-a'");
        Assert.DoesNotContain(key, stored);                                                                   // encrypted at rest
        Assert.Equal("/dashboard", (await Post(Browser(), "/dashboard/login", ("user", "two-a"), ("password", Password))).Headers.Location!.OriginalString);   // still one step
        Assert.Contains("ok=0", (await Post(b, "/dashboard/account/two-step/confirm", ("csrf", csrf), ("code", "000000"))).Headers.Location!.OriginalString);

        string Now() => TwoStep.CodeAt(TwoStep.FromBase32(key), TwoStep.StepOf(DateTime.UtcNow));
        var confirmed = await Post(b, "/dashboard/account/two-step/confirm", ("csrf", csrf), ("code", Now()));
        string shown = await confirmed.Content.ReadAsStringAsync();
        var recovery = Regex.Matches(shown, "<li><code>([A-Z2-7]{5}-[A-Z2-7]{5})</code></li>").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(TwoStep.RecoveryCodes, recovery.Length); Assert.Contains("no-store", confirmed.Headers.CacheControl!.ToString());
        account = await b.GetStringAsync("/dashboard/account");
        Assert.Contains("<b>On.</b>", account); Assert.DoesNotContain(key, account); Assert.DoesNotContain(recovery[0], account);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_recovery_codes WHERE user_id = 'two-a' AND code_hash = ANY(@c)", ("c", recovery)));   // only their hashes are kept

        // Now the password alone signs nobody in: it leads to the code page, and no session exists until the code is given.
        long sessions = await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_sessions WHERE user_id = 'two-a'");
        var n = Browser();
        var first = await Post(n, "/dashboard/login", ("user", "two-a"), ("password", Password));
        Assert.Equal("/dashboard/login/code", first.Headers.Location!.OriginalString);
        Assert.Equal(sessions, await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_sessions WHERE user_id = 'two-a'"));
        Assert.Equal(HttpStatusCode.Redirect, (await n.GetAsync("/dashboard/usbs")).StatusCode);
        Assert.Contains("Enter your code", await n.GetStringAsync("/dashboard/login/code"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(n, "/dashboard/login/code", ("code", "000000"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await n.GetAsync("/dashboard/usbs")).StatusCode);

        // The code that confirmed the setup was used: the same 30 seconds cannot be used again. A later one signs in.
        await _f.ScalarAsync<object>("UPDATE dashboard_two_step SET last_step = last_step - 5 WHERE user_id = 'two-a' RETURNING 1");   // as if the setup had been a few minutes ago
        string code = Now();
        Assert.Equal("/dashboard", (await Post(n, "/dashboard/login/code", ("code", code))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await n.GetAsync("/dashboard/usbs")).StatusCode);
        var again = Browser();
        await Post(again, "/dashboard/login", ("user", "two-a"), ("password", Password));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(again, "/dashboard/login/code", ("code", code))).StatusCode);          // seen over a shoulder: useless
        // A recovery code signs in once.
        Assert.Equal("/dashboard", (await Post(again, "/dashboard/login/code", ("code", recovery[0].ToLowerInvariant()))).Headers.Location!.OriginalString);
        var third = Browser();
        await Post(third, "/dashboard/login", ("user", "two-a"), ("password", Password));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(third, "/dashboard/login/code", ("code", recovery[0]))).StatusCode);
        Assert.Equal((long)TwoStep.RecoveryCodes - 1, await _f.ScalarAsync<long>("SELECT count(*) FROM dashboard_recovery_codes WHERE user_id = 'two-a' AND used_at IS NULL"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'TWO_STEP_RECOVERY_USED' AND target = 'two-a'"));

        // Without the first step there is no second: the code page alone leads back to sign-in.
        var stranger = Browser();
        Assert.Equal("/dashboard/login", (await stranger.GetAsync("/dashboard/login/code")).Headers.Location!.OriginalString);
        Assert.Equal("/dashboard/login", (await Post(stranger, "/dashboard/login/code", ("code", Now()))).Headers.Location!.OriginalString);

        // Turning it off needs the password, and is recorded.
        csrf = Regex.Match(await n.GetStringAsync("/dashboard/account"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.Contains("ok=0", (await Post(n, "/dashboard/account/two-step/off", ("csrf", csrf), ("current", "not my password 123"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post(n, "/dashboard/account/two-step/off", ("csrf", csrf), ("current", Password))).Headers.Location!.OriginalString);
        Assert.Equal("/dashboard", (await Post(Browser(), "/dashboard/login", ("user", "two-a"), ("password", Password))).Headers.Location!.OriginalString);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'TWO_STEP_DISABLED' AND target = 'two-a'"));
    }

    [Fact]
    public async Task WrongCodes_AreLimitedLikeWrongPasswords()
    {
        await Person("two-b");
        string key;
        await using (var c = await _f.Db.OpenAsync())
        {
            var user = await ServerUser.LoadAsync(c, "two-b");
            Assert.Null(await TwoStep.BeginAsync(c, user));
            key = await TwoStep.PendingKeyAsync(c, "two-b");
            Assert.Null((await TwoStep.ConfirmAsync(c, user, TwoStep.CodeAt(TwoStep.FromBase32(key), TwoStep.StepOf(DateTime.UtcNow)))).Problem);
            Assert.Null(await TwoStep.PendingKeyAsync(c, "two-b"));                                           // confirmed: never shown again
            await _f.ScalarAsync<object>("UPDATE dashboard_two_step SET last_step = last_step - 5 WHERE user_id = 'two-b' RETURNING 1");
        }
        var b = Browser();
        await Post(b, "/dashboard/login", ("user", "two-b"), ("password", Password));
        for (int i = 0; i < DashboardAuth.MaxFailures; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await Post(b, "/dashboard/login/code", ("code", "00000" + i))).StatusCode);
        // After the limit even the right code is refused for the pause: guessing six digits is not a way in.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(b, "/dashboard/login/code", ("code", TwoStep.CodeAt(TwoStep.FromBase32(key), TwoStep.StepOf(DateTime.UtcNow))))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard/usbs")).StatusCode);
        Assert.Equal((long)DashboardAuth.MaxFailures, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'DASHBOARD_SIGNIN_FAILED' AND actor_user_id = 'two-b' AND details = 'wrong second-step code'"));
    }
}
