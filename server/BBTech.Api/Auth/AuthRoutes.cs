using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>Public sign-in routes (no session needed). Pages for signed-in administrators are in AccountRoutes.</summary>
public static class AuthRoutes
{
    public const string RememberCookie = "bbtech_login_id";
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private const string Busy = "Too many attempts. Please wait 15 minutes and try again.";
    private const string NoAccess = "This Google account has no access to the Hub. Ask a Super Admin to add this email address to your Hub account, or sign in with your password.";

    /// <summary>A form sent by another website. Browsers say so themselves; old ones that do not are covered by SameSite cookies.</summary>
    public static bool ForeignForm(HttpContext ctx) => ctx.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site";

    public static void Map(RouteGroupBuilder web)
    {
        web.MapGet("/login", (HttpContext ctx, AuthOptions o) => AuthPages.Login(o, Cookie(ctx), HubAccounts.SafeReturn(ctx.Request.Query["next"]), Cookie(ctx).Length > 0,
            notice: ctx.Request.Query["expired"] == "1" ? "You were signed out because the session ended. Please sign in again." : null,
            ok: ctx.Request.Query["done"].ToString() switch { "password" => "Your new password is saved. Please sign in.", "out" => "You are signed out.", _ => null }));
        web.MapPost("/login", SignIn);
        web.MapGet("/login/code", (HttpContext ctx) => PendingSecondStep(ctx) == null ? Results.Redirect("/dashboard/login") : AuthPages.SecondStep());
        web.MapPost("/login/code", SecondStep);
        web.MapGet("/forgot", (AuthOptions o) => AuthPages.Forgot(o));
        web.MapPost("/forgot", Forgot);
        web.MapGet("/reset", async (HttpContext ctx, Database db) => await Peek(ctx, db, AuthTokens.Reset, _ => ResetPage()));
        web.MapPost("/reset", (HttpContext ctx, Database db, HubEmail mail) => SavePassword(ctx, db, mail, AuthTokens.Reset));
        web.MapGet("/invite", async (HttpContext ctx, Database db, AuthOptions o) => await Peek(ctx, db, AuthTokens.Invite, e => InvitePage(e, o)));
        web.MapPost("/invite", (HttpContext ctx, Database db, HubEmail mail) => SavePassword(ctx, db, mail, AuthTokens.Invite));
        web.MapPost("/invite/google", InviteGoogle);
        web.MapGet("/verify", async (HttpContext ctx, Database db) => await Peek(ctx, db, AuthTokens.Verify, AuthPages.ConfirmEmail));
        web.MapPost("/verify", Verify);
        foreach (string purpose in new[] { AuthTokens.Reset, AuthTokens.Invite, AuthTokens.Verify })
            web.MapPost(LinkPath(purpose).Substring("/dashboard".Length) + "/open", (HttpContext ctx, Database db) => Open(ctx, db, purpose));
        web.MapGet("/auth/google/start", GoogleStart);
        web.MapGet("/auth/google/callback", GoogleCallback);
    }

    private static string Cookie(HttpContext ctx) => ctx.Request.Cookies[RememberCookie] is { Length: <= 254 } v ? v : "";
    private static IResult ResetPage(string error = null) => AuthPages.NewPassword("/dashboard/reset", "Choose a new password", "You will be signed out on all devices.", error: error, status: error == null ? 200 : 400);
    private static IResult InvitePage(string email, AuthOptions o, string error = null) =>
        AuthPages.NewPassword("/dashboard/invite", "Set up your account", "Choose a password for " + email + ".", o.Google.Available, error, error == null ? 200 : 400);

    private static async Task<IFormCollection> Form(HttpContext ctx) => ForeignForm(ctx) || !ctx.Request.HasFormContentType ? null : await ctx.Request.ReadFormAsync();
    private static IResult Refused() => AuthPages.Message("Please try again", "The form was not sent from the Hub's own page.", status: 400);

    // ---- links from emails. The address of the page never holds the token: the page sends it once in a form, and from then on it
    // is in an encrypted cookie that scripts cannot read and that ends after 15 minutes.
    private const string LinkCookie = "bbtech_link";
    private static readonly TimeSpan LinkStep = TimeSpan.FromMinutes(15);
    private static string LinkPath(string purpose) => purpose == AuthTokens.Reset ? "/dashboard/reset" : purpose == AuthTokens.Invite ? "/dashboard/invite" : "/dashboard/verify";
    private static Microsoft.AspNetCore.DataProtection.ITimeLimitedDataProtector LinkProtector(HttpContext ctx, string purpose) =>
        Microsoft.AspNetCore.DataProtection.DataProtectionAdvancedExtensions.ToTimeLimitedDataProtector(Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.CreateProtector(ctx.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), "bbtech.link.v1", purpose));

    private static async Task<IResult> Open(HttpContext ctx, Database db, string purpose)
    {
        if (await Form(ctx) is not { } form) return Refused();
        string link = form["link"].ToString().Trim();
        string token = link.Substring(link.LastIndexOf('#') + 1);   // the token alone (from the script) or the whole link (pasted)
        await using var conn = await db.OpenAsync();
        if (!await AuthThrottle.AllowAsync(conn, "link", AuthThrottle.Address(ctx), 60, Window)) return AuthPages.Message("Please wait", "Nothing was changed.", Busy, 429);
        if (await AuthTokens.PeekAsync(conn, purpose, token) == null) return AuthPages.BadLink();
        string value = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(LinkProtector(ctx, purpose).Protect(System.Text.Encoding.ASCII.GetBytes(token), DateTimeOffset.UtcNow + LinkStep));
        ctx.Response.Cookies.Append(LinkCookie, value, new CookieOptions { Path = "/dashboard", HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = V2.ViaHttps(ctx), MaxAge = LinkStep });
        return Results.Redirect(LinkPath(purpose));
    }

    /// <summary>The token of the link opened in this browser, or null.</summary>
    private static string OpenedLink(HttpContext ctx, string purpose)
    {
        if (ctx.Request.Cookies[LinkCookie] is not { Length: > 0 and < 2000 } v) return null;
        try { return System.Text.Encoding.ASCII.GetString(LinkProtector(ctx, purpose).Unprotect(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(v), out _)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException) { return null; }
    }
    private static void CloseLink(HttpContext ctx) => ctx.Response.Cookies.Delete(LinkCookie, new CookieOptions { Path = "/dashboard" });

    private static async Task<IResult> Peek(HttpContext ctx, Database db, string purpose, Func<string, IResult> page)
    {
        if (OpenedLink(ctx, purpose) is not { } token) return AuthPages.OpenLink(LinkPath(purpose));
        await using var conn = await db.OpenAsync();
        if (await AuthTokens.PeekAsync(conn, purpose, token) is { } t) return page(t.Email);
        CloseLink(ctx);   // used or expired meanwhile; a newer link must be able to open
        return AuthPages.OpenLink(LinkPath(purpose));
    }

    private static async Task OpenSession(HttpContext ctx, NpgsqlConnection conn, ServerUser user, string method, AuthOptions o, HubEmail mail)
    {
        var (token, newDevice) = await HubAccounts.OpenSessionAsync(conn, user, method, ctx.Request.Headers.UserAgent, o.Session, ctx.Request.Cookies[DashboardAuth.Cookie]);
        ctx.Response.Cookies.Append(DashboardAuth.Cookie, token, DashboardAuth.CookieOptions(ctx));
        if (newDevice) await Notice(conn, mail, user, "SIGN_IN_NOTICE", "New sign-in to the Inspection Hub", "Your account was used to sign in from " + HubAccounts.Device(ctx.Request.Headers.UserAgent) + " for the first time.");
    }

    /// <summary>A security message to the account's confirmed address, if it has one.</summary>
    public static async Task Notice(NpgsqlConnection conn, HubEmail mail, ServerUser user, string kind, string subject, string text, string to = null)
    {
        to ??= await HubAccounts.VerifiedEmailAsync(conn, user.UserId);
        if (to != null) await mail.QueueAsync(conn, null, kind, user.UserId, to, EmailTemplates.Build(subject, "Hello " + user.Name + ",", new[] { text, "If this was you, you do not need to do anything. If not, change your password and tell another administrator straight away." }));
    }

    public static async Task SendVerification(NpgsqlConnection conn, HubEmail mail, AuthOptions o, ServerUser user, string email)
    {
        string token = await AuthTokens.CreateAsync(conn, null, AuthTokens.Verify, user.UserId, email, o.Verification);
        await mail.QueueAsync(conn, null, "VERIFY_EMAIL", user.UserId, email, EmailTemplates.Build("Confirm your email address", "Hello " + user.Name + ",",
            new[] { "Confirm this address to use it for signing in to the Inspection Hub and for resetting your password.", "The link works once and expires after " + (int)o.Verification.TotalHours + " hours." }, "Confirm email address", mail.Link("/dashboard/verify", token)));
    }

    private static async Task<IResult> SignIn(HttpContext ctx, Database db, AuthOptions o, HubEmail mail)
    {
        if (!ctx.Request.HasFormContentType) return Results.BadRequest();
        if (await Form(ctx) is not { } form) return Refused();
        string typed = form["user"].ToString().Trim(), next = HubAccounts.SafeReturn(form["next"]);
        bool remember = form["remember"] == "on";
        IResult Fail(string why) => AuthPages.Login(o, typed, next, remember, error: why, status: 401);
        if (!o.PasswordEnabled) return Fail("Password sign-in is switched off. Please continue with Google.");
        await using var conn = await db.OpenAsync();
        string address = AuthThrottle.Address(ctx);
        if (!await AuthThrottle.AllowAsync(conn, "signin", address, 50, Window)) return Fail(Busy);   // counted before the slow check, so parallel attempts cannot slip past
        string id = await HubAccounts.ResolveAsync(conn, typed);
        string pending = id == null && typed.Contains('@') ? await HubAccounts.PendingOwnerAsync(conn, typed) : null;
        var (user, problem) = await DashboardAuth.CheckPasswordAsync(conn, id ?? pending ?? typed, form["password"].ToString());
        if (user == null) return Fail(problem == DashboardAuth.Locked ? DashboardAuth.Generic : problem);   // "locked" would tell a stranger that the ID exists
        await AuthThrottle.ReleaseAsync(conn, "signin", address);
        if (pending != null)
        {
            // The password is right, so it is safe to say what is missing.
            if (mail.Available && await AuthThrottle.AllowAsync(conn, "verify", user.UserId, 3, TimeSpan.FromHours(1))) await SendVerification(conn, mail, o, user, typed);
            return Fail("This email address is not confirmed yet. Open the link in the email we sent, or sign in with your user ID.");
        }
        if (await TwoStep.StateAsync(conn, user.UserId) == "ON")
        {
            // The password was right, but nobody is signed in yet: what was proven so far travels in an encrypted cookie
            // that scripts cannot read and that lasts five minutes. The session opens only after the second step.
            ctx.Response.Cookies.Append(SecondStepCookie, Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(SecondStepProtector(ctx).Protect(System.Text.Encoding.UTF8.GetBytes(user.UserId + "\n" + next + "\n" + (remember ? typed : "")), DateTimeOffset.UtcNow + SecondStepLife)),
                new CookieOptions { Path = "/dashboard/login", MaxAge = SecondStepLife, HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = V2.ViaHttps(ctx) });
            return Results.Redirect("/dashboard/login/code");
        }
        await OpenSession(ctx, conn, user, "password", o, mail);
        if (remember) ctx.Response.Cookies.Append(RememberCookie, typed, new CookieOptions { Path = "/dashboard/login", MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = V2.ViaHttps(ctx) });
        else if (Cookie(ctx).Length > 0) ctx.Response.Cookies.Delete(RememberCookie, new CookieOptions { Path = "/dashboard/login" });
        return Results.Redirect(next);
    }

    private const string SecondStepCookie = "bbtech_step";
    private static readonly TimeSpan SecondStepLife = TimeSpan.FromMinutes(5);
    private static Microsoft.AspNetCore.DataProtection.ITimeLimitedDataProtector SecondStepProtector(HttpContext ctx) => LinkProtector(ctx, "second-step");

    /// <summary>Who has given the right password and still owes the second step, from the encrypted cookie; null when there is none or it ran out.</summary>
    private static (string UserId, string Next, string Remember)? PendingSecondStep(HttpContext ctx)
    {
        if (ctx.Request.Cookies[SecondStepCookie] is not { Length: > 0 and < 2000 } value) return null;
        try
        {
            string[] parts = System.Text.Encoding.UTF8.GetString(SecondStepProtector(ctx).Unprotect(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(value), out _)).Split('\n');
            return parts.Length == 3 ? (parts[0], HubAccounts.SafeReturn(parts[1]), parts[2]) : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException) { return null; }
    }

    private static async Task<IResult> SecondStep(HttpContext ctx, Database db, AuthOptions o, HubEmail mail)
    {
        if (await Form(ctx) is not { } form) return Refused();
        if (PendingSecondStep(ctx) is not { } pending) return Results.Redirect("/dashboard/login");
        await using var conn = await db.OpenAsync();
        // Wrong codes are limited per account like wrong passwords, counted before the check.
        if (!await AuthThrottle.AllowAsync(conn, "second-step", pending.UserId, DashboardAuth.MaxFailures, DashboardAuth.Lockout))
            return AuthPages.SecondStep("Too many wrong codes. Try again in 15 minutes.", 429);
        var user = await HubAccounts.AllowedAsync(conn, pending.UserId);
        string how = user == null ? null : await TwoStep.VerifyAsync(conn, user.UserId, form["code"]);
        if (how == null)
        {
            await ServerAudit.WriteAsync(conn, null, pending.UserId, user?.Name ?? "unknown", "DASHBOARD_SIGNIN_FAILED", "dashboard", "", "", "wrong second-step code", null);
            return AuthPages.SecondStep("That code is not right. Enter the six digits your app shows now, or a recovery code.", 401);
        }
        await AuthThrottle.ReleaseAsync(conn, "second-step", pending.UserId);
        if (how == "RECOVERY") await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "TWO_STEP_RECOVERY_USED", user.UserId, "", "", await TwoStep.RecoveryLeftAsync(conn, user.UserId) + " left", null);
        ctx.Response.Cookies.Delete(SecondStepCookie, new CookieOptions { Path = "/dashboard/login" });
        await OpenSession(ctx, conn, user, "password", o, mail);
        if (pending.Remember.Length > 0) ctx.Response.Cookies.Append(RememberCookie, pending.Remember, new CookieOptions { Path = "/dashboard/login", MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = V2.ViaHttps(ctx) });
        return Results.Redirect(pending.Next);
    }

    private static async Task<IResult> Forgot(HttpContext ctx, Database db, AuthOptions o, HubEmail mail)
    {
        if (await Form(ctx) is not { } form) return Refused();
        if (!mail.Available) return AuthPages.Forgot(o);
        string typed = form["user"].ToString().Trim();
        if (typed.Length == 0) return AuthPages.Forgot(o, error: "Enter your email or user ID.", status: 400);
        await using var conn = await db.OpenAsync();
        if (!await AuthThrottle.AllowAsync(conn, "forgot", AuthThrottle.Address(ctx), 10, TimeSpan.FromHours(1))) return AuthPages.Forgot(o, typed, Busy, 429);
        // The answer is the same whether or not the account exists.
        var user = await HubAccounts.AllowedAsync(conn, await HubAccounts.ResolveAsync(conn, typed));
        string email = user == null ? null : await HubAccounts.VerifiedEmailAsync(conn, user.UserId);
        if (email != null && await AuthThrottle.AllowAsync(conn, "forgot-user", user.UserId, 3, TimeSpan.FromHours(1)))
        {
            string token = await AuthTokens.CreateAsync(conn, null, AuthTokens.Reset, user.UserId, email, o.Reset);
            await mail.QueueAsync(conn, null, "RESET_PASSWORD", user.UserId, email, EmailTemplates.Build("Reset your password", "Hello " + user.Name + ",",
                new[] { "Use this link to choose a new password for the Inspection Hub. It works once and expires after " + (int)o.Reset.TotalMinutes + " minutes.", "If you did not ask for this, ignore this email. Your password stays as it is." }, "Choose a new password", mail.Link("/dashboard/reset", token)));
            await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "PASSWORD_RESET_REQUESTED", user.UserId, "", "", "", null);
        }
        return AuthPages.ForgotDone(o.Reset);
    }

    /// <summary>Finishes a password reset or an invitation. The link is used up only when the new password is accepted.</summary>
    private static async Task<IResult> SavePassword(HttpContext ctx, Database db, HubEmail mail, string purpose)
    {
        if (await Form(ctx) is not { } form) return Refused();
        var o = ctx.RequestServices.GetRequiredService<AuthOptions>();
        string token = OpenedLink(ctx, purpose), password = form["password"];
        await using var conn = await db.OpenAsync();
        if (await AuthTokens.PeekAsync(conn, purpose, token) is not { } link) return AuthPages.BadLink();
        string problem = password != form["repeat"].ToString() ? "The two passwords are not the same." : DashboardAuth.PasswordProblem(password);
        if (problem != null) return purpose == AuthTokens.Reset ? ResetPage(problem) : InvitePage(link.Email, o, problem);
        var user = await HubAccounts.AllowedAsync(conn, link.UserId);
        if (user == null) return AuthPages.BadLink();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            if (await AuthTokens.UseAsync(conn, tx, purpose, token) == null) return AuthPages.BadLink();
            // A reset link sent to an address that is no longer the account's own must not work.
            if (purpose == AuthTokens.Reset && !string.Equals(await HubAccounts.VerifiedEmailAsync(conn, user.UserId), link.Email, StringComparison.OrdinalIgnoreCase)) return AuthPages.BadLink();
            if (purpose == AuthTokens.Invite && await HubAccounts.HasSignInAsync(conn, tx, user.UserId)) return AuthPages.BadLink();
            if (purpose == AuthTokens.Invite && !await HubAccounts.ConfirmEmailAsync(conn, tx, user.UserId, link.Email)) return AuthPages.BadLink();
            await DashboardAuth.SetPasswordAsync(conn, user.UserId, password, user.UserId);
            await ServerAudit.WriteAsync(conn, tx, user.UserId, user.Name, purpose == AuthTokens.Reset ? "PASSWORD_RESET" : "INVITATION_ACCEPTED", user.UserId, "", "", "", null);
            await tx.CommitAsync();
        }
        CloseLink(ctx);
        if (purpose == AuthTokens.Reset) await Notice(conn, mail, user, "PASSWORD_NOTICE", "Your password was changed", "The password of your Inspection Hub account was just changed with a reset link.");
        return Results.Redirect("/dashboard/login?done=password");
    }

    private static async Task<IResult> Verify(HttpContext ctx, Database db, HubEmail mail)
    {
        if (await Form(ctx) is null) return Refused();
        await using var conn = await db.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        if (await AuthTokens.UseAsync(conn, tx, AuthTokens.Verify, OpenedLink(ctx, AuthTokens.Verify)) is not { } link) return AuthPages.BadLink();
        var user = await HubAccounts.AllowedAsync(conn, link.UserId);
        string old = user == null ? null : await HubAccounts.VerifiedEmailAsync(conn, user.UserId);
        // The address must still be the one waiting for confirmation.
        bool waiting = user != null && string.Equals(await Sql.ScalarAsync(conn, tx, "SELECT pending_email FROM hub_accounts WHERE user_id = @u", ("u", user.UserId)) as string, link.Email, StringComparison.OrdinalIgnoreCase);
        if (!waiting || !await HubAccounts.ConfirmEmailAsync(conn, tx, user.UserId, link.Email)) return AuthPages.BadLink();
        await ServerAudit.WriteAsync(conn, tx, user.UserId, user.Name, "EMAIL_VERIFIED", user.UserId, old ?? "", link.Email, "", null);
        await tx.CommitAsync();
        CloseLink(ctx);
        if (old != null && !string.Equals(old, link.Email, StringComparison.OrdinalIgnoreCase))
            await Notice(conn, mail, user, "EMAIL_NOTICE", "Your email address was changed", "The email address of your Inspection Hub account was changed. This old address no longer works for signing in.", old);
        return AuthPages.Message("Email confirmed", link.Email + " can now be used to sign in and to reset your password.");
    }

    public static CookieOptions StateCookie(HttpContext ctx) => new()
    {
        // Lax, not Strict: Google's redirect back is a cross-site navigation and must carry this cookie.
        Path = "/dashboard/auth/google", HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = V2.ViaHttps(ctx), MaxAge = GoogleSignIn.StateLife,
    };

    private static async Task<IResult> GoogleStart(HttpContext ctx, Database db, GoogleSignIn google, AuthOptions o)
    {
        await using var conn = await db.OpenAsync();
        if (!await AuthThrottle.AllowAsync(conn, "google", AuthThrottle.Address(ctx), 60, Window)) return AuthPages.Login(o, error: Busy, status: 429);
        try
        {
            var (url, state) = await google.StartAsync(conn, "SIGN_IN", null, null, ctx.Request.Query["next"], ctx.RequestAborted);
            ctx.Response.Cookies.Append(GoogleSignIn.StateCookie, state, StateCookie(ctx));
            return Results.Redirect(url);
        }
        catch (GoogleSignInException ex) { return AuthPages.Login(o, error: ex.Message, status: 503); }
    }

    private static async Task<IResult> InviteGoogle(HttpContext ctx, Database db, GoogleSignIn google)
    {
        if (await Form(ctx) is null) return Refused();
        string token = OpenedLink(ctx, AuthTokens.Invite);
        await using var conn = await db.OpenAsync();
        if (await AuthTokens.PeekAsync(conn, AuthTokens.Invite, token) is not { } link) return AuthPages.BadLink();
        try
        {
            var (url, state) = await google.StartAsync(conn, "INVITE", link.UserId, Database.Sha256Hex(token), "/dashboard", ctx.RequestAborted);
            ctx.Response.Cookies.Append(GoogleSignIn.StateCookie, state, StateCookie(ctx));
            return AuthPages.MoveOn(url, "Opening Google");
        }
        catch (GoogleSignInException ex) { return AuthPages.Message("Google sign-in", "Nothing was changed.", ex.Message, 503); }
    }

    private static async Task<IResult> GoogleCallback(HttpContext ctx, Database db, GoogleSignIn google, AuthOptions o, HubEmail mail)
    {
        string cookie = ctx.Request.Cookies[GoogleSignIn.StateCookie];
        ctx.Response.Cookies.Delete(GoogleSignIn.StateCookie, new CookieOptions { Path = "/dashboard/auth/google" });
        await using var conn = await db.OpenAsync();
        if (!await AuthThrottle.AllowAsync(conn, "google-return", AuthThrottle.Address(ctx), 60, Window)) return AuthPages.Login(o, error: Busy, status: 429);
        try
        {
            if (!google.Available) throw new GoogleSignInException("not_configured", "Google sign-in is not set up on this server.");
            var st = await GoogleSignIn.TakeStateAsync(conn, ctx.Request.Query["state"], cookie);
            if (ctx.Request.Query["error"].ToString() is { Length: > 0 } e) throw new GoogleSignInException(e == "access_denied" ? "cancelled" : "google_error", e == "access_denied" ? "Google sign-in was cancelled." : "Google sign-in could not be completed. Please try again.");
            var who = await google.ExchangeAsync(ctx.Request.Query["code"], (string)st["code_verifier"], (string)st["nonce"], ctx.RequestAborted);
            string purpose = (string)st["purpose"], owner = await Sql.ScalarAsync(conn, null, "SELECT user_id FROM auth_identities WHERE provider = 'google' AND subject = @s", ("s", who.Subject)) as string;

            if (purpose == "SIGN_IN")
            {
                bool known = owner != null;
                // First sign-in with Google: the address Google has verified is the confirmed address of exactly one Hub account.
                // That account is connected here; nothing else is created, and an account that may not sign in stays refused.
                owner ??= await HubAccounts.ConnectGoogleByEmailAsync(conn, who.Subject, who.Email);
                var user = await HubAccounts.AllowedAsync(conn, owner);
                if (user == null) throw new GoogleSignInException(known ? "not_allowed" : "not_linked", NoAccess);
                if (!known) await Notice(conn, mail, user, "GOOGLE_NOTICE", "Google sign-in was connected", "The Google account " + who.Email + " can now sign in to your Inspection Hub account.");
                await Sql.ExecAsync(conn, null, "UPDATE auth_identities SET last_used_at = now(), email = @e WHERE provider = 'google' AND subject = @s", ("e", who.Email), ("s", who.Subject));
                await OpenSession(ctx, conn, user, "google", o, mail);
                return AuthPages.MoveOn((string)st["return_to"], "Signed in");
            }

            // LINK and INVITE: the account was fixed when the attempt started, and the proof must still be valid.
            var target = await HubAccounts.AllowedAsync(conn, st["user_id"] as string);
            string proof = st["proof_hash"] as string;
            if (target == null || proof == null) throw new GoogleSignInException("not_allowed", "This account can no longer be changed.");
            if (owner != null) throw new GoogleSignInException("already_linked", owner == target.UserId ? "This Google account is already connected." : "This Google account is already connected to another Hub account.");
            await using (var tx = await conn.BeginTransactionAsync())
            {
                if (purpose == "LINK")
                {
                    if (await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM dashboard_sessions WHERE token_hash = @h AND user_id = @u AND NOT revoked AND expires_at > now()", ("h", proof), ("u", target.UserId)) == null)
                        throw new GoogleSignInException("session_ended", "Your session ended. Sign in and connect Google again.");
                }
                else
                {
                    var inv = await Sql.RowsAsync(conn, tx, "UPDATE auth_tokens SET used_at = now() WHERE token_hash = @h AND purpose = 'INVITE' AND user_id = @u AND lower(email) = lower(@e) AND used_at IS NULL AND expires_at > now() RETURNING email", ("h", proof), ("u", target.UserId), ("e", who.Email));
                    if (inv.Count == 0) throw new GoogleSignInException("invite_mismatch", "Use the Google account the invitation was sent to, or choose a password instead.");
                    if (await HubAccounts.HasSignInAsync(conn, tx, target.UserId)) throw new GoogleSignInException("already_set_up", "This account is already set up. Sign in and connect Google on the My account page.");
                    if (!await HubAccounts.ConfirmEmailAsync(conn, tx, target.UserId, who.Email)) throw new GoogleSignInException("email_taken", "This email address belongs to another Hub account.");
                }
                if (await Sql.ScalarAsync(conn, tx, "INSERT INTO auth_identities (provider, subject, user_id, email, last_used_at) VALUES ('google', @s, @u, @e, now()) ON CONFLICT DO NOTHING RETURNING user_id", ("s", who.Subject), ("u", target.UserId), ("e", who.Email)) == null)
                    throw new GoogleSignInException("already_linked", "A Google account is already connected. Disconnect it first.");
                await ServerAudit.WriteAsync(conn, tx, target.UserId, target.Name, "GOOGLE_LINKED", target.UserId, "", who.Email, purpose, null);
                await tx.CommitAsync();
            }
            if (purpose == "INVITE") { CloseLink(ctx); await OpenSession(ctx, conn, target, "google", o, mail); return AuthPages.MoveOn("/dashboard", "Your account is ready"); }
            await Notice(conn, mail, target, "GOOGLE_NOTICE", "Google sign-in was connected", "The Google account " + who.Email + " can now sign in to your Inspection Hub account.");
            return AuthPages.MoveOn("/dashboard/account?ok=1&msg=" + Uri.EscapeDataString("Google account connected."), "Google connected");
        }
        catch (GoogleSignInException ex)
        {
            // Anyone can open this address; only attempts that really started here belong in the permanent audit log.
            if (ex.Code is not ("state_mismatch" or "not_configured")) await ServerAudit.WriteAsync(conn, null, "google", "unknown", "GOOGLE_SIGNIN_REFUSED", "dashboard", "", "", ex.Code, null);
            return AuthPages.Login(o, error: ex.Message, status: ex.Code == "cancelled" ? 200 : 401);
        }
    }
}
