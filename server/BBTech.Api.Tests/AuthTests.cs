using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Stands in for Google: discovery, keys and the token endpoint, with properly signed ID tokens. No real Google account is involved.</summary>
public sealed class MockGoogle : HttpMessageHandler
{
    public const string ClientId = "client-1.apps.googleusercontent.com", Secret = "s3cret-never-shown";
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "k1" };
    public SecurityKey SigningKey { get; set; }
    public Dictionary<string, object> Claims { get; set; } = new() { ["sub"] = "g-100", ["email"] = "Touhidul@Example.com", ["email_verified"] = true };
    public string Issuer { get; set; } = "https://accounts.google.com";
    public string Audience { get; set; } = ClientId;
    public DateTime Expires { get; set; } = DateTime.UtcNow.AddMinutes(10);
    public string Nonce { get; set; }
    public string Challenge { get; set; }
    public string Error { get; set; }
    public int Exchanges { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        static HttpResponseMessage J(object o, HttpStatusCode s = HttpStatusCode.OK) => new(s) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
        switch (r.RequestUri!.AbsolutePath)
        {
            case "/.well-known/openid-configuration":
                return J(new { issuer = "https://accounts.google.com", authorization_endpoint = "https://accounts.google.com/o/oauth2/v2/auth", token_endpoint = "https://oauth2.googleapis.com/token", jwks_uri = "https://www.googleapis.com/oauth2/v3/certs" });
            case "/oauth2/v3/certs":
                var p = _key.Rsa.ExportParameters(false);
                return J(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "k1", n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } });
            case "/token":
                Exchanges++;
                if (Error != null) return J(new { error = Error }, HttpStatusCode.BadRequest);
                var f = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(await r.Content!.ReadAsStringAsync(ct));
                Assert.Equal(Secret, f["client_secret"]);
                // Real Google checks PKCE as well.
                if (Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(f["code_verifier"].ToString()))) != Challenge) return J(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
                var claims = new Dictionary<string, object>(Claims) { ["nonce"] = Nonce };
                string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor { Issuer = Issuer, Audience = Audience, Claims = claims, NotBefore = Expires.AddHours(-2), IssuedAt = Expires.AddHours(-1), Expires = Expires, SigningCredentials = new SigningCredentials(SigningKey ?? _key, SecurityAlgorithms.RsaSha256) });
                return J(new { access_token = "unused", id_token = token });
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

/// <summary>A small SMTP server on this machine that keeps what it accepts.</summary>
public sealed class MockSmtp : IDisposable
{
    private readonly TcpListener _l = new(IPAddress.Loopback, 0);
    public int Port { get; }
    public List<string> Messages { get; } = new();
    public string RcptReply { get; set; } = "250 ok";
    public MockSmtp() { _l.Start(); Port = ((IPEndPoint)_l.LocalEndpoint).Port; _ = Loop(); }
    private async Task Loop() { try { while (true) _ = Serve(await _l.AcceptTcpClientAsync()); } catch (Exception) { } }
    private async Task Serve(TcpClient c)
    {
        using (c)
        {
            var s = c.GetStream(); using var rd = new StreamReader(s, Encoding.UTF8); using var w = new StreamWriter(s, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
            await w.WriteLineAsync("220 mock");
            while (await rd.ReadLineAsync() is { } line)
            {
                string cmd = line.Split(' ')[0].ToUpperInvariant();
                if (cmd == "DATA")
                {
                    await w.WriteLineAsync("354 go"); var sb = new StringBuilder();
                    while (await rd.ReadLineAsync() is { } d && d != ".") sb.AppendLine(d);
                    lock (Messages) Messages.Add(sb.ToString());
                    await w.WriteLineAsync("250 queued");
                }
                else if (cmd == "QUIT") { await w.WriteLineAsync("221 bye"); return; }
                else await w.WriteLineAsync(cmd == "RCPT" ? RcptReply : "250 ok");
            }
        }
    }
    public void Dispose() => _l.Stop();
}

public sealed class AuthTests : IClassFixture<ApiFixture>, IDisposable
{
    private const string Password = "correct horse battery";
    private readonly ApiFixture _f;
    private readonly MockGoogle _google = new();
    private readonly MockSmtp _smtp = new();
    private readonly WebApplicationFactory<Program> _app;

    public AuthTests(ApiFixture f)
    {
        _f = f;
        _app = f.Factory.WithWebHostBuilder(b =>
        {
            foreach (var (k, v) in new[] { ("Hub:PublicBaseUrl", "https://hub.test"), ("Google:ClientId", MockGoogle.ClientId), ("Google:ClientSecret", MockGoogle.Secret),
                ("Smtp:Host", "127.0.0.1"), ("Smtp:Port", _smtp.Port.ToString()), ("Smtp:Secure", "none"), ("Smtp:FromEmail", "hub@example.com") }) b.UseSetting(k, v);
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton(sp => new GoogleSignIn(sp.GetRequiredService<AuthOptions>(), new HttpClient(_google), NullLogger<GoogleSignIn>.Instance));
                s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(EmailWorker)));   // tests send explicitly
                s.AddSingleton<EmailWorker>();
            });
        });
        using var c = _f.Db.OpenAsync().Result;
        Sql.ExecAsync(c, null, "DELETE FROM auth_throttle; DELETE FROM auth_identities; DELETE FROM auth_tokens; DELETE FROM oauth_states; DELETE FROM email_messages; DELETE FROM hub_accounts; DELETE FROM dashboard_sessions; DELETE FROM dashboard_credentials").Wait();
        DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test").Wait();
    }
    public void Dispose() { _app.Dispose(); _smtp.Dispose(); }

    private HttpClient Browser() => _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
    private static Task<HttpResponseMessage> Post(HttpClient b, string url, params (string, string)[] f) => b.PostAsync(url, new FormUrlEncodedContent(f.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
    private static Task<HttpResponseMessage> SignIn(HttpClient b, string user = "touhidul", string password = Password) => Post(b, "/dashboard/login", ("user", user), ("password", password));
    private static async Task<string> Csrf(HttpClient b, string page = "/dashboard/account") => Regex.Match(await b.GetStringAsync(page), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
    private async Task<object> One(string sql) { await using var c = await _f.Db.OpenAsync(); return await Sql.ScalarAsync(c, null, sql); }
    private async Task Do(string sql) { await using var c = await _f.Db.OpenAsync(); await Sql.ExecAsync(c, null, sql); }
    private async Task Deliver() { var w = _app.Services.GetRequiredService<EmailWorker>(); while (await w.SendNextAsync(default)) { } }
    private string LastToken()
    {
        string text = MimeKit.MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(_smtp.Messages.Last()))).TextBody;
        return Regex.Match(text, "#([A-Za-z0-9_-]{20,})").Groups[1].Value;
    }

    /// <summary>What the page's script does with a link from an email.</summary>
    private async Task<HttpClient> Opened(string page, string token) { var b = Browser(); await Post(b, "/dashboard/" + page + "/open", ("link", token)); return b; }

    /// <summary>Follows the flow a browser would: start, remember what was sent to Google, come back with a code.</summary>
    private async Task<(HttpResponseMessage Reply, string State)> Google(HttpClient b, string authorizeUrl = null, HttpClient returnIn = null, Action tamper = null)
    {
        authorizeUrl ??= (await b.GetAsync("/dashboard/auth/google/start?next=%2Fdashboard%2Faudit")).Headers.Location!.OriginalString;
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(authorizeUrl).Query);
        Assert.Equal("S256", q["code_challenge_method"]); Assert.Equal("https://hub.test/dashboard/auth/google/callback", q["redirect_uri"]);
        Assert.DoesNotContain(MockGoogle.Secret, authorizeUrl);
        _google.Nonce = q["nonce"]; _google.Challenge = q["code_challenge"]; tamper?.Invoke();
        return (await (returnIn ?? b).GetAsync("/dashboard/auth/google/callback?code=abc&state=" + q["state"]), q["state"]);
    }
    private Task Link() => Do("INSERT INTO auth_identities (provider, subject, user_id, email) VALUES ('google', 'g-100', 'touhidul', 'touhidul@example.com')");

    [Fact]
    public async Task Google_SignsInAConnectedAdministrator_AndReturnsToTheRequestedPage()
    {
        await Link();
        var b = Browser();
        var (r, _) = await Google(b);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);   // a page, not a redirect: the strict cookie must be sent on the next request
        Assert.Contains("url=/dashboard/audit", await r.Content.ReadAsStringAsync());
        Assert.Contains(r.Headers.GetValues("Set-Cookie"), c => c.StartsWith("bbtech_dash=") && c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard")).StatusCode);
    }

    [Fact]
    public async Task Google_UnknownAccount_IsRefused_AndNothingIsCreated()
    {
        // The address is only waiting to be confirmed, or belongs to nobody: no access, no connection, no new account.
        await Do("INSERT INTO hub_accounts (user_id, pending_email) VALUES ('touhidul', 'touhidul@example.com')");
        long users = (long)await One("SELECT count(*) FROM users");
        var (r, _) = await Google(Browser());
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Contains("has no access", await r.Content.ReadAsStringAsync());
        Assert.Equal(0L, await One("SELECT count(*) FROM auth_identities"));
        Assert.Equal(users, await One("SELECT count(*) FROM users"));
    }

    [Fact]
    public async Task Google_FirstSignIn_ConnectsTheAdministratorWithTheSameConfirmedEmail()
    {
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('touhidul', 'Touhidul@Example.com', now())");
        long users = (long)await One("SELECT count(*) FROM users");
        var b = Browser();
        var (r, _) = await Google(b);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard")).StatusCode);
        Assert.Equal("touhidul", await One("SELECT user_id FROM auth_identities WHERE provider = 'google' AND subject = 'g-100'"));
        Assert.Equal(1L, await One("SELECT count(*) FROM audit_logs WHERE action = 'GOOGLE_LINKED' AND details = 'EMAIL_MATCH'"));
        Assert.Equal(users, await One("SELECT count(*) FROM users"));
        Assert.Equal(HttpStatusCode.OK, (await Google(Browser())).Reply.StatusCode);   // and from then on it is an ordinary connected account
    }

    [Fact]
    public async Task Google_SameEmail_DoesNotConnectAnAccountThatMayNotSignIn()
    {
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at, sign_in_enabled) VALUES ('touhidul', 'touhidul@example.com', now(), false)");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Google(Browser())).Reply.StatusCode);
        Assert.Equal(0L, await One("SELECT count(*) FROM auth_identities"));
    }

    [Fact]
    public async Task Google_SuspendedOrDemotedAdministrator_IsRefused()
    {
        await Link();
        await Do("INSERT INTO hub_accounts (user_id, sign_in_enabled) VALUES ('touhidul', false)");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Google(Browser())).Reply.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Browser())).StatusCode);
    }

    public static TheoryData<string> BadTokens => new() { "issuer", "audience", "expired", "nonce", "signature", "unverified", "pkce" };
    [Theory, MemberData(nameof(BadTokens))]
    public async Task Google_RefusesATamperedToken(string what)
    {
        await Link();
        var (r, _) = await Google(Browser(), tamper: () =>
        {
            switch (what)
            {
                case "issuer": _google.Issuer = "https://evil.example"; break;
                case "audience": _google.Audience = "another-client"; break;
                case "expired": _google.Expires = DateTime.UtcNow.AddMinutes(-10); break;
                case "nonce": _google.Nonce = "other"; break;
                case "signature": _google.SigningKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "k1" }; break;
                case "unverified": _google.Claims["email_verified"] = false; break;
                case "pkce": _google.Challenge = "other"; break;
            }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal(0L, await One("SELECT count(*) FROM dashboard_sessions"));
    }

    [Fact]
    public async Task Google_StateWorksOnce_AndOnlyInTheBrowserThatStarted()
    {
        await Link();
        var (stolen, _) = await Google(Browser(), returnIn: Browser());
        Assert.Equal(HttpStatusCode.Unauthorized, stolen.StatusCode);
        Assert.Equal(0, _google.Exchanges);
        var b = Browser();
        var (ok, state) = await Google(b);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync("/dashboard/auth/google/callback?code=abc&state=" + state)).StatusCode);
    }

    [Fact]
    public async Task Google_IsConnectedFromTheAccountPage_OnlyWithThePassword_AndCanBeDisconnected()
    {
        var b = Browser(); await SignIn(b);
        string csrf = await Csrf(b);
        Assert.Contains("ok=0", (await Post(b, "/dashboard/account/google", ("csrf", csrf), ("current", "wrong password!"))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, "/dashboard/account/google", ("csrf", "0"), ("current", Password))).StatusCode);
        string go = WebUtility.HtmlDecode(Regex.Match(await (await Post(b, "/dashboard/account/google", ("csrf", csrf), ("current", Password))).Content.ReadAsStringAsync(), "http-equiv=\"refresh\" content=\"0;url=([^\"]+)\"").Groups[1].Value);
        var (r, _) = await Google(b, go);
        Assert.Contains("Google%20account%20connected", await r.Content.ReadAsStringAsync());
        Assert.Equal("touhidul", await One("SELECT user_id FROM auth_identities WHERE subject = 'g-100'"));
        Assert.Equal(HttpStatusCode.OK, (await Google(Browser())).Reply.StatusCode);
        await Post(b, "/dashboard/account/google/disconnect", ("csrf", csrf), ("current", Password));
        Assert.Equal(0L, await One("SELECT count(*) FROM auth_identities"));
    }

    [Fact]
    public async Task Google_WrongClientSecret_IsExplained_WithoutShowingIt()
    {
        _google.Error = "invalid_client";
        string html = await (await Google(Browser())).Reply.Content.ReadAsStringAsync();
        Assert.Contains("not set up correctly", html);
        Assert.DoesNotContain(MockGoogle.Secret, html);
    }

    [Fact]
    public async Task Email_IsConfirmed_ThenUsedToSignIn_AndToResetThePassword()
    {
        var b = Browser(); await SignIn(b);
        await Post(b, "/dashboard/account/email", ("csrf", await Csrf(b)), ("email", "owner@example.com"), ("current", Password));
        Assert.Contains("not confirmed yet", await (await SignIn(Browser(), "owner@example.com")).Content.ReadAsStringAsync());
        await Deliver();
        string token = LastToken();
        Assert.Contains("owner@example.com", await (await Opened("verify", token)).GetStringAsync("/dashboard/verify"));
        Assert.Null(await One("SELECT email FROM hub_accounts WHERE user_id = 'touhidul'"));   // opening the link alone confirms nothing
        Assert.Equal(HttpStatusCode.OK, (await Post(await Opened("verify", token), "/dashboard/verify")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(await Opened("verify", token), "/dashboard/verify")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser(), "OWNER@example.com")).StatusCode);

        string known = await (await Post(Browser(), "/dashboard/forgot", ("user", "owner@example.com"))).Content.ReadAsStringAsync();
        string unknown = await (await Post(Browser(), "/dashboard/forgot", ("user", "nobody@example.com"))).Content.ReadAsStringAsync();
        Assert.Equal(known, unknown);
        await Deliver();
        token = LastToken();
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(await Opened("reset", token), "/dashboard/reset", ("password", "short"), ("repeat", "short"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(await Opened("reset", token), "/dashboard/reset", ("password", "a brand new password"), ("repeat", "a brand new password"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(await Opened("reset", token), "/dashboard/reset", ("password", "another new password"), ("repeat", "another new password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard")).StatusCode);   // every old session ended
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Browser())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser(), "owner@example.com", "a brand new password")).StatusCode);
    }

    [Fact]
    public async Task ExpiredResetLink_DoesNothing_AndTokensAreStoredOnlyAsHashes()
    {
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('touhidul', 'owner@example.com', now())");
        await Post(Browser(), "/dashboard/forgot", ("user", "touhidul"));
        string stored = (string)await One("SELECT body_protected FROM email_messages WHERE kind = 'RESET_PASSWORD'");
        Assert.DoesNotContain("#", stored);
        await Deliver();
        string token = LastToken();
        Assert.Equal(0L, await One("SELECT count(*) FROM auth_tokens WHERE token_hash = '" + token + "'"));
        Assert.Null(await One("SELECT body_protected FROM email_messages WHERE kind = 'RESET_PASSWORD'"));
        await Do("UPDATE auth_tokens SET expires_at = now() - interval '1 second'");
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(await Opened("reset", token), "/dashboard/reset", ("password", "a brand new password"), ("repeat", "a brand new password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser())).StatusCode);
    }

    [Fact]
    public async Task Email_StatusSaysWhatIsKnown_AndRefusalsAreRecorded()
    {
        var b = Browser(); await SignIn(b);
        string csrf = await Csrf(b);
        await Post(b, "/dashboard/signin-settings/test-email", ("csrf", csrf), ("to", "a@example.com"));
        Assert.Contains("Queued", await b.GetStringAsync("/dashboard/signin-settings"));
        await Deliver();
        Assert.Contains("Accepted by SMTP server (delivery confirmation unavailable)", await b.GetStringAsync("/dashboard/signin-settings"));
        _smtp.RcptReply = "550 no such user";
        await Post(b, "/dashboard/signin-settings/test-email", ("csrf", csrf), ("to", "b@example.com"));
        await Deliver();
        Assert.Equal("FAILED", await One("SELECT status FROM email_messages WHERE recipient = 'b@example.com'"));
        _smtp.RcptReply = "451 try later";
        await Post(b, "/dashboard/signin-settings/test-email", ("csrf", csrf), ("to", "c@example.com"));
        await Deliver();
        Assert.Equal("QUEUED", await One("SELECT status FROM email_messages WHERE recipient = 'c@example.com'"));
        Assert.DoesNotContain(MockGoogle.Secret, await b.GetStringAsync("/dashboard/signin-settings"));
    }

    [Fact]
    public async Task StartTls_IsNeverDowngraded()
    {
        var o = AuthOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["Hub:PublicBaseUrl"] = "https://hub.test", ["Smtp:Host"] = "127.0.0.1", ["Smtp:Port"] = _smtp.Port.ToString(), ["Smtp:FromEmail"] = "hub@example.com" }).Build(), false);
        await Assert.ThrowsAsync<EmailSendException>(() => new SmtpTransport(o).SendAsync("a@example.com", "s", "t", "<p>t</p>", default));
        Assert.Empty(_smtp.Messages);
    }

    /// <summary>Keeps every log line of the Hub, framework included, at the most talkative level.</summary>
    private sealed class LogLines : ILoggerProvider, ILogger
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> All = new();
        public ILogger CreateLogger(string category) => this;
        public IDisposable BeginScope<T>(T state) where T : notnull { All.Enqueue(state.ToString()); return null; }
        public bool IsEnabled(LogLevel level) => true;
        public void Log<T>(LogLevel level, EventId id, T state, Exception ex, Func<T, Exception, string> format) => All.Enqueue(format(state, ex) + " " + ex);
        public void Dispose() { }
    }

    [Fact]
    public async Task SecretsOfSigningIn_AreNeverInAnAddress_ALogLine_OrAPage()
    {
        var log = new LogLines();
        using var app = _app.WithWebHostBuilder(b => b.ConfigureLogging(l => l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter(null, LogLevel.Trace).AddProvider(log)));
        HttpClient New() => app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('touhidul', 'owner@example.com', now())");
        await Post(New(), "/dashboard/forgot", ("user", "touhidul"));
        var worker = app.Services.GetRequiredService<EmailWorker>(); while (await worker.SendNextAsync(default)) { }
        string mail = MimeKit.MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(_smtp.Messages.Last()))).TextBody, token = LastToken();
        Assert.Contains("https://hub.test/dashboard/reset#" + token, mail);   // behind "#": browsers do not send it to any server

        const string secret = "a brand new password";
        var b = New();
        Assert.Contains("data-open-link", await b.GetStringAsync("/dashboard/reset"));
        var opened = await Post(b, "/dashboard/reset/open", ("link", token));
        Assert.Equal("/dashboard/reset", opened.Headers.Location!.OriginalString);
        string cookie = opened.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("bbtech_link="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, cookie);
        var page = await b.GetAsync("/dashboard/reset");
        Assert.DoesNotContain(token, await page.Content.ReadAsStringAsync());
        Assert.True(page.Headers.CacheControl!.NoStore); Assert.Equal("no-referrer", page.Headers.GetValues("Referrer-Policy").Single());
        Assert.DoesNotContain(token, await (await Post(b, "/dashboard/reset", ("password", secret), ("repeat", "different"))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Post(b, "/dashboard/reset", ("password", secret), ("repeat", secret))).StatusCode);
        Assert.Contains("data-open-link", await b.GetStringAsync("/dashboard/reset"));   // the opened link is gone from this browser
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(b, "touhidul", secret)).StatusCode);

        Assert.Contains(log.All, l => l.Contains("/dashboard/reset"));   // the logger did see these requests
        foreach (string s in new[] { token, secret, MockGoogle.Secret }) Assert.DoesNotContain(log.All, l => l.Contains(s));
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(0L, await Sql.ScalarAsync(c, null, "SELECT count(*) FROM audit_logs a WHERE a::text LIKE @t OR a::text LIKE @s", ("t", "%" + token + "%"), ("s", "%" + secret + "%")));
    }

    [Fact]
    public async Task AnOpenedLink_WorksOnlyForItsPurpose_AndAPastedLinkWorksWithoutScripts()
    {
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('touhidul', 'owner@example.com', now())");
        await Post(Browser(), "/dashboard/forgot", ("user", "touhidul")); await Deliver();
        string token = LastToken();
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "/dashboard/invite/open", ("link", token))).StatusCode);
        var b = await Opened("reset", "  https://hub.test/dashboard/reset#" + token + " ");
        Assert.Contains("data-open-link", await b.GetStringAsync("/dashboard/invite"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(b, "/dashboard/verify")).StatusCode);
        Assert.Contains("Choose a new password", await b.GetStringAsync("/dashboard/reset"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(Browser(), "/dashboard/reset", ("password", Password), ("repeat", Password))).StatusCode);   // another browser has no link
        // Trying links is limited per address.
        HttpStatusCode last = default;
        for (int i = 0; i < 61; i++) last = (await Post(Browser(), "/dashboard/reset/open", ("link", "guess" + i))).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task MailServerThatCannotBeReached_IsRecorded_AndTriedAgain_WithoutTheLink()
    {
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('touhidul', 'owner@example.com', now())");
        _smtp.Dispose();
        Assert.Equal(HttpStatusCode.OK, (await Post(Browser(), "/dashboard/forgot", ("user", "touhidul"))).StatusCode);   // the page does not tell
        await Deliver();
        Assert.Equal("QUEUED", await One("SELECT status FROM email_messages WHERE kind = 'RESET_PASSWORD'"));
        string error = (string)await One("SELECT last_error FROM email_messages WHERE kind = 'RESET_PASSWORD'");
        Assert.NotEqual("", error); Assert.DoesNotContain("#", error);
    }

    [Fact]
    public async Task Google_ThatAnswersNonsenseOrRefuses_LeavesNobodySignedIn()
    {
        await Link();
        foreach (string query in new[] { "error=access_denied", "code=", "code=" + new string('x', 3000) })
        {
            var b = Browser();
            var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery((await b.GetAsync("/dashboard/auth/google/start")).Headers.Location!.Query);
            var r = await b.GetAsync("/dashboard/auth/google/callback?" + query + "&state=" + q["state"]);
            string html = await r.Content.ReadAsStringAsync();
            Assert.DoesNotContain(q["state"].ToString(), html); Assert.DoesNotContain("xxxxxx", html);
            Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/dashboard")).StatusCode);
        }
        Assert.Equal(0L, await One("SELECT count(*) FROM dashboard_sessions"));
    }

    [Fact]
    public async Task Invitation_SetsUpAnAccount_ButNeverOneThatCanAlreadySignIn_OrSomeoneWhoIsNotAnAdministrator()
    {
        await Do("INSERT INTO users (user_id, name, role_code, employee_number) VALUES ('invitee', 'New Admin', 'Admin', 'BBE-90001') ON CONFLICT DO NOTHING");
        var b = Browser(); await SignIn(b);
        string csrf = await Csrf(b);
        Assert.Contains("ok=0", (await Post(b, "/dashboard/accounts/kamal/invite", ("csrf", csrf), ("email", "kamal@example.com"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post(b, "/dashboard/accounts/touhidul/invite", ("csrf", csrf), ("email", "thief@example.com"))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post(b, "/dashboard/accounts/invitee/invite", ("csrf", csrf), ("email", "new@example.com"))).Headers.Location!.OriginalString);
        await Deliver();
        string token = LastToken();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(await Opened("invite", token), "/dashboard/invite", ("password", Password), ("repeat", Password))).StatusCode);
        var n = Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(n, "new@example.com")).StatusCode);
        Assert.Equal("Admin", await One("SELECT role_code FROM users WHERE user_id = 'invitee'"));

        Assert.Contains("ok=0", (await Post(b, "/dashboard/accounts/touhidul/access", ("csrf", csrf), ("enabled", "0"))).Headers.Location!.OriginalString);
        await Post(b, "/dashboard/accounts/invitee/access", ("csrf", csrf), ("enabled", "0"));
        Assert.Equal(HttpStatusCode.Redirect, (await n.GetAsync("/dashboard")).StatusCode);
    }

    [Fact]
    public async Task AnOldInvitation_StopsWorking_WhenTheAccountIsSetUpAnotherWay()
    {
        await Do("INSERT INTO users (user_id, name, role_code, employee_number) VALUES ('latecomer', 'Late Admin', 'Admin', 'BBE-90002') ON CONFLICT DO NOTHING");
        var b = Browser(); await SignIn(b); string csrf = await Csrf(b);
        async Task<string> Invite() { await Post(b, "/dashboard/accounts/latecomer/invite", ("csrf", csrf), ("email", "wrong.person@example.com")); await Deliver(); return LastToken(); }
        string old = await Invite();
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "latecomer", Password, "cli");
        Assert.NotEqual(HttpStatusCode.Redirect, (await Post(await Opened("invite", old), "/dashboard/invite", ("password", "another good password"), ("repeat", "another good password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser(), "latecomer")).StatusCode);

        // Even a link that was somehow left open is refused once the person can sign in.
        await Do("UPDATE auth_tokens SET used_at = NULL WHERE user_id = 'latecomer'");
        Assert.NotEqual(HttpStatusCode.Redirect, (await Post(await Opened("invite", old), "/dashboard/invite", ("password", "another good password"), ("repeat", "another good password"))).StatusCode);
        Assert.Null(await One("SELECT email FROM hub_accounts WHERE user_id = 'latecomer'") as string);
    }

    [Fact]
    public async Task SignInAttempts_AreLimitedPerAddress_AlsoWhenSentTogether_AndOversizedNamesAreRefused()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Browser(), new string('x', 5000), "whatever-whatever")).StatusCode);
        await Do("DELETE FROM auth_throttle");
        for (int i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser())).StatusCode);
        Assert.Equal(0L, Convert.ToInt64(await One("SELECT count(*) FROM auth_throttle")));   // successful sign-ins do not use up the limit
        await Do("INSERT INTO auth_throttle (bucket) SELECT '" + Database.Sha256Hex("bbtech-throttle/1:signin:" + await AddressSeen()) + "' FROM generate_series(1, 48)");
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => await (await SignIn(Browser(), "nobody", "whatever-whatever")).Content.ReadAsStringAsync()));
        Assert.Equal(6, answers.Count(a => a.Contains("Too many attempts")));
    }
    private async Task<string> AddressSeen()
    {
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext(); await Task.CompletedTask;
        return AuthThrottle.Address(ctx).ToLowerInvariant();
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")] [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")] [InlineData("2001:db8:1:2:bbbb::9", "2001:db8:1:2::/64")] [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    public void OneIpv6Network_CountsAsOneCaller(string address, string bucket)
    {
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext(); ctx.Request.Headers["X-Forwarded-For"] = address;
        Assert.Equal(bucket, AuthThrottle.Address(ctx));
    }

    [Fact]
    public async Task AFinishedLock_StartsANewCount()
    {
        for (int i = 0; i < DashboardAuth.MaxFailures; i++) await SignIn(Browser(), password: "wrong password!!");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Browser())).StatusCode);
        await Do("UPDATE dashboard_credentials SET locked_until = now() - interval '1 second' WHERE user_id = 'touhidul'");
        await SignIn(Browser(), password: "wrong password!!");
        Assert.Equal(HttpStatusCode.Redirect, (await SignIn(Browser())).StatusCode);
    }

    [Fact]
    public async Task StrayGoogleReturns_DoNotFillTheAuditLog()
    {
        object before = await One("SELECT count(*) FROM audit_logs");
        for (int i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await Browser().GetAsync("/dashboard/auth/google/callback?code=x&state=y")).StatusCode);
        Assert.Equal(before, await One("SELECT count(*) FROM audit_logs"));
    }

    [Fact]
    public async Task OnlyASuperAdmin_GivesOrTouchesTheSuperAdminRole()
    {
        await Do("INSERT INTO users (user_id, name, role_code, employee_number) VALUES ('plainadmin', 'Plain Admin', 'Admin', 'BBE-90003'), ('boss', 'The Boss', 'Super Admin', 'BBE-90004') ON CONFLICT DO NOTHING");
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "plainadmin", Password, "cli");
        var b = Browser(); await SignIn(b, "plainadmin"); string csrf = await Csrf(b);
        await Post(b, "/dashboard/employees", ("csrf", csrf), ("user_id", "plainadmin"), ("name", "Plain Admin"), ("role", "Super Admin"));
        await Post(b, "/dashboard/employees", ("csrf", csrf), ("user_id", "boss"), ("name", "The Boss"), ("role", "Technician"));
        await Post(b, "/dashboard/employees/boss/active", ("csrf", csrf), ("active", "false"));
        Assert.Equal("Admin", await One("SELECT role_code FROM users WHERE user_id = 'plainadmin'"));
        Assert.Equal("Super Admin", await One("SELECT role_code FROM users WHERE user_id = 'boss' AND active"));
        await Post(b, "/dashboard/employees", ("csrf", csrf), ("user_id", "plainadmin"), ("name", "Renamed Admin"), ("role", "Admin"));
        Assert.Equal("Renamed Admin", await One("SELECT name FROM users WHERE user_id = 'plainadmin'"));   // ordinary changes still work
    }

    [Fact]
    public async Task AnEmployeeIsDeletedForGood_AndTheirPastWorkStays()
    {
        await Do(@"INSERT INTO users (user_id, name, role_code, employee_number) VALUES ('del_boss', 'Del Boss', 'Super Admin', 'BBE-90010'), ('del_admin', 'Del Admin', 'Admin', 'BBE-90011'),
                   ('del_tech', 'Del Tech', 'Admin', 'BBE-90012'), ('del_other', 'Del Other', 'Super Admin', 'BBE-90013') ON CONFLICT DO NOTHING");
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('del_tech', 'del_tech@example.com', now()) ON CONFLICT (user_id) DO UPDATE SET email = EXCLUDED.email, email_verified_at = now()");
        await Do("INSERT INTO audit_logs (audit_id, occurred_at, actor_user_id, actor_name, action, target, source) VALUES ('test-del-mark', now(), 'del_tech', 'Del Tech', 'TEST_MARK', 'kept', 'server') ON CONFLICT DO NOTHING");
        await using (var c = await _f.Db.OpenAsync())
        {
            foreach (string id in new[] { "del_boss", "del_admin", "del_tech", "del_other" }) await DashboardAuth.SetPasswordAsync(c, id, Password, "cli");
        }
        var tech = Browser(); await SignIn(tech, "del_tech");                       // a session that must end

        // an Admin deletes another employee, but not a Super Admin
        var a = Browser(); await SignIn(a, "del_admin"); string acsrf = await Csrf(a);
        string page = await a.GetStringAsync("/dashboard/employees");
        Assert.Contains("action=\"/dashboard/employees/del_tech/delete\"", page); Assert.Contains("Delete Del Tech permanently?", page);
        Assert.DoesNotContain("/dashboard/employees/del_admin/delete", page);        // not offered on your own row
        await Post(a, "/dashboard/employees/del_boss/delete", ("csrf", acsrf));
        Assert.Equal("1", await One("SELECT count(*)::text FROM users WHERE user_id = 'del_boss' AND deleted_at IS NULL AND active"));
        var done = await Post(a, "/dashboard/employees/del_tech/delete", ("csrf", acsrf));
        Assert.Contains("ok=1", done.Headers.Location!.OriginalString); Assert.Contains("Deleted%20Del%20Tech", done.Headers.Location.OriginalString);

        Assert.Equal("1", await One("SELECT count(*)::text FROM users WHERE user_id = 'del_tech' AND deleted_at IS NOT NULL AND NOT active"));
        Assert.Equal("0", await One("SELECT ((SELECT count(*) FROM dashboard_credentials WHERE user_id = 'del_tech') + (SELECT count(*) FROM dashboard_sessions WHERE user_id = 'del_tech' AND NOT revoked) + (SELECT count(*) FROM hub_accounts WHERE user_id = 'del_tech' AND (email IS NOT NULL OR sign_in_enabled)))::text"));
        Assert.Equal("1", await One("SELECT count(*)::text FROM audit_logs WHERE action = 'EMPLOYEE_DELETED' AND target = 'del_tech' AND actor_user_id = 'del_admin'"));
        Assert.Equal("1", await One("SELECT count(*)::text FROM audit_logs WHERE action = 'TEST_MARK' AND actor_user_id = 'del_tech'"));   // what they did stays
        page = await a.GetStringAsync("/dashboard/employees");
        Assert.DoesNotContain("Del Tech", page.Replace("Deleted Del Tech", ""));                                                                // gone from the list
        Assert.NotEqual(HttpStatusCode.OK, (await tech.GetAsync("/dashboard/account")).StatusCode);                                             // signed out
        var again = Browser(); await SignIn(again, "del_tech");
        Assert.NotEqual(HttpStatusCode.OK, (await again.GetAsync("/dashboard/account")).StatusCode);                                            // and cannot sign in

        // deleted stays deleted: no enabling, no editing, no second delete; the address is free for somebody else
        await Post(a, "/dashboard/employees/del_tech/active", ("csrf", acsrf), ("active", "true"));
        var edit = await Post(a, "/dashboard/employees", ("csrf", acsrf), ("user_id", "del_tech"), ("name", "Back Again"), ("role", "Technician"));
        Assert.Contains("ok=0", edit.Headers.Location!.OriginalString);
        Assert.Contains("ok=0", (await Post(a, "/dashboard/employees/del_tech/delete", ("csrf", acsrf))).Headers.Location!.OriginalString);
        Assert.Equal("Del Tech", await One("SELECT name FROM users WHERE user_id = 'del_tech' AND deleted_at IS NOT NULL AND NOT active"));
        await Do("INSERT INTO hub_accounts (user_id, email, email_verified_at) VALUES ('del_admin', 'del_tech@example.com', now()) ON CONFLICT (user_id) DO UPDATE SET email = EXCLUDED.email, email_verified_at = now()");

        // nobody deletes their own record; the last Super Admin who can sign in is never deleted
        var b = Browser(); await SignIn(b, "del_boss"); string bcsrf = await Csrf(b);
        Assert.Contains("ok=0", (await Post(b, "/dashboard/employees/del_boss/delete", ("csrf", bcsrf))).Headers.Location!.OriginalString);
        Assert.Contains("ok=1", (await Post(b, "/dashboard/employees/del_other/delete", ("csrf", bcsrf))).Headers.Location!.OriginalString);
        await using (var c = await _f.Db.OpenAsync())
        {
            await Do("UPDATE users SET active = false WHERE role_code = 'Super Admin' AND user_id NOT IN ('del_boss') AND deleted_at IS NULL");
            try
            {
                var refused = await StaffDirectoryStore.DeleteEmployeeAsync(c, "del_boss", new ServerUser { UserId = "someone", Name = "Someone", Role = "Super Admin", RoleIsAdmin = true, Active = true });
                Assert.Equal(409, refused.Status); Assert.Equal("LAST_SUPER_ADMIN", refused.Body["error"]);
            }
            finally { await Do("UPDATE users SET active = true WHERE role_code = 'Super Admin' AND deleted_at IS NULL"); }
        }
        Assert.Equal("1", await One("SELECT count(*)::text FROM users WHERE user_id = 'del_boss' AND deleted_at IS NULL"));
    }

    [Fact]
    public void AWrongAppUrl_IsReported_AndDoesNotStopTheHub()
    {
        foreach (string wrong in new[] { "hub.example.com", "https://hub.example.com/path", "http://hub.example.com" })
        {
            var b = new ConfigurationBuilder(); AuthOptions.AddAliases(b, k => k == "APP_URL" ? wrong : null); var cfg = b.Build();
            Assert.Null(cfg["Hub:PublicBaseUrl"]); Assert.Contains(AuthOptions.Read(cfg, false).Report(), r => !r.Ok && r.Text.Contains("APP_URL is ignored"));
        }
    }

    [Theory]
    [InlineData("//evil.example")] [InlineData("https://evil.example")] [InlineData("/dashboard/../x")] [InlineData("/dashboard\\evil")] [InlineData("/dashboardevil")] [InlineData("/dashboard/auth/google/start")] [InlineData("/dashboard/\r\nX: y")]
    public void ReturnAddress_StaysInsideTheHub(string path) => Assert.Equal("/dashboard", HubAccounts.SafeReturn(path));

    [Fact]
    public async Task SessionEnd_IsExplained_AndReturnsToThePage_AndForeignFormsAreRefused()
    {
        var b = Browser(); await SignIn(b);
        await Do("UPDATE dashboard_sessions SET expires_at = now()");
        string to = (await b.GetAsync("/dashboard/audit")).Headers.Location!.OriginalString;
        Assert.Equal("/dashboard/login?next=%2Fdashboard%2Faudit&expired=1", to);
        Assert.Contains("session ended", await b.GetStringAsync(to));
        Assert.Equal("/dashboard/audit", (await Post(b, "/dashboard/login", ("user", "touhidul"), ("password", Password), ("next", "/dashboard/audit"))).Headers.Location!.OriginalString);
        var foreign = new HttpRequestMessage(HttpMethod.Post, "/dashboard/login") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }) };
        foreign.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.BadRequest, (await Browser().SendAsync(foreign)).StatusCode);
    }

    [Fact]
    public async Task WithoutCredentials_TheHubWorks_AndSaysWhatIsMissing()
    {
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        string login = await b.GetStringAsync("/dashboard/login");
        Assert.Contains("Google sign-in isn&#39;t set up yet", login.Replace("isn't", "isn&#39;t"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await b.GetAsync("/dashboard/auth/google/start")).StatusCode);
        Assert.Contains("not set up yet", await b.GetStringAsync("/dashboard/forgot"));
        await SignIn(b);
        string s = await b.GetStringAsync("/dashboard/signin-settings");
        Assert.Contains("Not set up", s); Assert.Contains("so not proven to work", s);
    }

    [Fact]
    public void Configuration_AcceptsThePlainNames_AndNamesEachProblemWithoutValues()
    {
        static AuthOptions Read(Dictionary<string, string> env, bool dev = false)
        {
            var b = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["Hub:PublicBaseUrl"] = "https://hub.test" });
            AuthOptions.AddAliases(b, k => env.GetValueOrDefault(k));
            return AuthOptions.Read(b.Build(), dev);
        }
        var good = Read(new() { ["GOOGLE_CLIENT_ID"] = "id", ["GOOGLE_CLIENT_SECRET"] = "hush", ["SMTP_HOST"] = "smtp.example.com", ["SMTP_USERNAME"] = "u", ["SMTP_PASSWORD"] = "hush", ["SMTP_FROM_EMAIL"] = "hub@example.com", ["SMTP_PORT"] = "465", ["SESSION_TTL"] = "60" });
        Assert.True(good.Google.Available); Assert.True(good.Smtp.Available); Assert.Equal(SmtpSecurity.Implicit, good.Smtp.Security); Assert.Equal(60, good.Session.TotalMinutes);
        var bad = Read(new() { ["GOOGLE_CLIENT_ID"] = "id", ["SMTP_HOST"] = "https://smtp.example.com", ["SMTP_PASSWORD"] = "hush", ["SMTP_SECURE"] = "none", ["EMAIL_PASSWORD_AUTH_ENABLED"] = "false" });
        Assert.False(bad.Google.Available); Assert.False(bad.Smtp.Available); Assert.True(bad.PasswordEnabled);
        string report = string.Join("\n", bad.Report().Select(x => x.Text));
        Assert.Contains("GOOGLE_CLIENT_SECRET is missing", report); Assert.Contains("SMTP_USERNAME is missing", report); Assert.DoesNotContain("hush", report);
        Assert.False(Read(new() { ["GOOGLE_CLIENT_ID"] = "id", ["GOOGLE_CLIENT_SECRET"] = "s", ["GOOGLE_REDIRECT_URI"] = "http://hub.test/dashboard/auth/google/callback" }).Google.Available);
    }
}
