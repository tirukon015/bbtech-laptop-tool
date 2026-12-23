using System.Net;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>My account, Sign-in accounts and Sign-in &amp; email, for signed-in administrators.</summary>
public static class AccountRoutes
{
    public delegate Task<IResult> SignedPage(HttpContext ctx, Database db, Func<ServerUser, NpgsqlConnection, ReportPeriod, string, Task<IResult>> page);
    public delegate Task<IResult> PostedForm(HttpContext ctx, Database db, Func<ServerUser, NpgsqlConnection, IFormCollection, Task<IResult>> act);

    private static string E(object v) => WebUtility.HtmlEncode(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "");
    private static IResult Go(string path, bool ok, string message) => Results.Redirect(path + "?ok=" + (ok ? "1" : "0") + "&msg=" + Uri.EscapeDataString(message));
    private static string Told(HttpContext ctx) => HubPages.Notice(V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0");
    private static string Time(object utc, string tz) => utc == null ? "never" : E(HubTime.Show(utc, tz));
    private static string Input(string name, string label, string type, string extra) => "<label><span class=\"lt\">" + E(label) + "</span> <input name=\"" + name + "\" type=\"" + type + "\" required " + extra + "></label> ";
    private const string Account = "/dashboard/account", Accounts = "/dashboard/accounts", Settings = "/dashboard/signin-settings";

    public static void Map(RouteGroupBuilder web, SignedPage signed, PostedForm posted)
    {
        web.MapGet("/account", (HttpContext ctx, Database db, AuthOptions o) => signed(ctx, db, async (u, c, p, tz) => DashboardPages.Page("My account", await AccountPage(ctx, c, u, o, tz), u)));
        web.MapPost("/account/two-step/start", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            if ((await DashboardAuth.CheckPasswordAsync(c, u.UserId, f["current"])).User == null) return Go(Account, false, "The current password is not right.");
            return await TwoStep.BeginAsync(c, u) is string problem ? Go(Account, false, problem) : Results.Redirect(Account + "#two-step");
        }));
        web.MapPost("/account/two-step/confirm", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var (problem, codes) = await TwoStep.ConfirmAsync(c, u, f["code"]);
            if (problem != null) return Go(Account, false, problem);
            // The recovery codes are shown here, once, and exist nowhere else in readable form.
            ctx.Response.Headers["Cache-Control"] = "no-store";
            return DashboardPages.Page("My account", "<h2>Two-step sign-in is on</h2>" + HubPages.Notice("From your next sign-in the Hub asks for a code from your app.") +
                "<h3>Recovery codes</h3><p>Write these down or print them, and keep them away from your phone. Each signs you in once if the phone is lost. <b>They are not shown again.</b></p><ul class=\"codes\">" +
                string.Concat(codes.Select(x => "<li><code>" + E(x) + "</code></li>")) + "</ul><p><a class=\"btn primary\" href=\"/dashboard/account\">I have saved them</a></p>", u);
        }));
        web.MapPost("/account/two-step/off", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            if ((await DashboardAuth.CheckPasswordAsync(c, u.UserId, f["current"])).User == null) return Go(Account, false, "The current password is not right.");
            return Go(Account, true, await TwoStep.DisableAsync(c, u.UserId, u.UserId, u.Name, "by the account") ? "Two-step sign-in is off." : "Two-step sign-in was not on.");
        }));
        web.MapPost("/account/password", (HttpContext ctx, Database db, HubEmail mail) => posted(ctx, db, async (u, c, f) =>
        {
            if (f["password"].ToString() != f["repeat"].ToString()) return Go(Account, false, "The two new passwords are not the same.");
            if (DashboardAuth.PasswordProblem(f["password"]) is string weak) return Go(Account, false, weak);
            if (await Confirmed(c, u, f["current"]) is string wrong) return Go(Account, false, wrong);
            await DashboardAuth.SetPasswordAsync(c, u.UserId, f["password"], u.UserId);   // signs out every device
            await AuthRoutes.Notice(c, mail, u, "PASSWORD_NOTICE", "Your password was changed", "The password of your Inspection Hub account was just changed.");
            ctx.Response.Cookies.Delete(DashboardAuth.Cookie, new CookieOptions { Path = "/dashboard" });
            return Results.Redirect("/dashboard/login?done=password");
        }));
        web.MapPost("/account/email", (HttpContext ctx, Database db, HubEmail mail, AuthOptions o) => posted(ctx, db, async (u, c, f) =>
        {
            string email = f["email"].ToString().Trim();
            if (!SmtpOptions.IsEmail(email)) return Go(Account, false, "Enter a full email address, such as name@example.com.");
            if (!mail.Available) return Go(Account, false, "Email is not set up on this server, so the address cannot be confirmed yet.");
            if (await Confirmed(c, u, f["current"]) is string wrong) return Go(Account, false, wrong);
            if (!await AuthThrottle.AllowAsync(c, "verify", u.UserId, 3, TimeSpan.FromHours(1))) return Go(Account, false, "Too many confirmation emails. Try again in an hour.");
            await HubAccounts.EnsureAsync(c, null, u.UserId);
            await Sql.ExecAsync(c, null, "UPDATE hub_accounts SET pending_email = @e, updated_at = now() WHERE user_id = @u", ("e", email), ("u", u.UserId));
            await AuthRoutes.SendVerification(c, mail, o, u, email);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "EMAIL_CHANGE_REQUESTED", u.UserId, "", email, "", null);
            return Go(Account, true, "We sent a confirmation link to " + email + ". The address works after you open it.");
        }));
        web.MapPost("/account/google", (HttpContext ctx, Database db, GoogleSignIn google) => posted(ctx, db, async (u, c, f) =>
        {
            if (await Confirmed(c, u, f["current"]) is string wrong) return Go(Account, false, wrong);
            try
            {
                var (url, state) = await google.StartAsync(c, "LINK", u.UserId, Database.Sha256Hex(ctx.Request.Cookies[DashboardAuth.Cookie]), Account, ctx.RequestAborted);
                ctx.Response.Cookies.Append(GoogleSignIn.StateCookie, state, AuthRoutes.StateCookie(ctx));
                return AuthPages.MoveOn(url, "Opening Google");
            }
            catch (GoogleSignInException ex) { return Go(Account, false, ex.Message); }
        }));
        web.MapPost("/account/google/disconnect", (HttpContext ctx, Database db, HubEmail mail) => posted(ctx, db, async (u, c, f) =>
        {
            // Asking for the password also proves one exists, so nobody is left without a way in.
            if (await Confirmed(c, u, f["current"]) is string wrong) return Go(Account, false, wrong);
            string old = await Sql.ScalarAsync(c, null, "DELETE FROM auth_identities WHERE user_id = @u AND provider = 'google' RETURNING email", ("u", u.UserId)) as string;
            if (old == null) return Go(Account, false, "No Google account is connected.");
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "GOOGLE_UNLINKED", u.UserId, old, "", "", null);
            await AuthRoutes.Notice(c, mail, u, "GOOGLE_NOTICE", "Google sign-in was disconnected", "The Google account " + old + " can no longer sign in to your Inspection Hub account.");
            return Go(Account, true, "Google account disconnected.");
        }));
        web.MapPost("/account/sessions", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            int n = await Sql.ExecAsync(c, null, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u AND token_hash <> @h AND NOT revoked AND expires_at > now()", ("u", u.UserId), ("h", Database.Sha256Hex(ctx.Request.Cookies[DashboardAuth.Cookie])));
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "SESSIONS_REVOKED", u.UserId, "", n.ToString(), "own", null);
            return Go(Account, true, n == 0 ? "No other device was signed in." : n + (n == 1 ? " other device was" : " other devices were") + " signed out.");
        }));

        web.MapGet("/accounts", (HttpContext ctx, Database db, HubEmail mail) => signed(ctx, db, async (u, c, p, tz) => DashboardPages.Page("Sign-in accounts", await AccountsPage(ctx, c, u, mail, tz), u)));
        web.MapPost("/accounts/{id}/invite", (HttpContext ctx, string id, Database db, HubEmail mail, AuthOptions o) => posted(ctx, db, async (u, c, f) =>
        {
            string email = f["email"].ToString().Trim();
            if (!mail.Available) return Go(Accounts, false, "Email is not set up on this server, so an invitation cannot be sent.");
            if (!SmtpOptions.IsEmail(email)) return Go(Accounts, false, "Enter a full email address, such as name@example.com.");
            var who = await HubAccounts.AllowedAsync(c, id);
            if (who == null) return Go(Accounts, false, "Only an active person whose role has Hub access can be invited. Change the role's access or the suspension first.");
            // An account that can already sign in manages its own email address; otherwise an invitation would be a way to take it over.
            if (await HubAccounts.HasSignInAsync(c, null, id)) return Go(Accounts, false, who.Name + " can already sign in and sets the email address on their own My account page.");
            if (who.Role == "Super Admin" && u.Role != "Super Admin") return Go(Accounts, false, "Only a Super Admin can invite a Super Admin.");
            if (await Sql.ScalarAsync(c, null, "SELECT 1 FROM hub_accounts WHERE lower(email) = lower(@e) AND user_id <> @u", ("e", email), ("u", id)) != null) return Go(Accounts, false, "Another account already uses this email address.");
            if (!await AuthThrottle.AllowAsync(c, "invite", u.UserId, 20, TimeSpan.FromHours(1))) return Go(Accounts, false, "Too many invitations. Try again in an hour.");
            string token = await AuthTokens.CreateAsync(c, null, AuthTokens.Invite, id, email, o.Invitation);
            await mail.QueueAsync(c, null, "INVITE", id, email, EmailTemplates.Build("Your Inspection Hub account", "Hello " + who.Name + ",", new[] { u.Name + " invited you to sign in to the bbtech Inspection Hub.", "The link works once and expires after " + (int)o.Invitation.TotalHours + " hours." }, "Set up your account", mail.Link("/dashboard/invite", token)));
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "INVITATION_SENT", id, "", email, "", null);
            return Go(Accounts, true, "Invitation to " + email + " queued. See Sign-in & email for whether the mail server accepted it.");
        }));
        // 2.17.0: letting a person in without email on the server. The Super Admin names the Google address; Google proves at
        // sign-in that the person owns it, and the first sign-in connects it (HubAccounts.ConnectGoogleByEmailAsync).
        web.MapPost("/accounts/{id}/google-email", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            string email = f["email"].ToString().Trim();
            if (!SmtpOptions.IsEmail(email)) return Go(Accounts, false, "Enter a full email address, such as name@gmail.com.");
            var who = await HubAccounts.AllowedAsync(c, id);
            if (who == null) return Go(Accounts, false, "Only an active person whose role has Hub access can be let in. Change the role's access or the suspension first.");
            // An account that can already sign in manages its own email address; otherwise this would be a way to take it over.
            if (await HubAccounts.HasSignInAsync(c, null, id)) return Go(Accounts, false, who.Name + " can already sign in and sets the email address on their own My account page.");
            await using var tx = await c.BeginTransactionAsync();
            if (!await HubAccounts.ConfirmEmailAsync(c, tx, id, email)) return Go(Accounts, false, "Another account already uses this email address.");
            await ServerAudit.WriteAsync(c, tx, u.UserId, u.Name, "GOOGLE_EMAIL_ALLOWED", id, "", email, "", null);
            await tx.CommitAsync();
            return Go(Accounts, true, who.Name + " can now sign in with Continue with Google using " + email + ".");
        }));
        web.MapPost("/accounts/{id}/access", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            bool on = f["enabled"] == "1";
            var who = await ServerUser.LoadAsync(c, id);
            if (who == null) return Go(Accounts, false, "There is no such account.");
            if (id == u.UserId) return Go(Accounts, false, "You cannot suspend your own account.");
            if (who.Role == "Super Admin" && u.Role != "Super Admin") return Go(Accounts, false, "Only a Super Admin can change a Super Admin's access.");
            await using var tx = await c.BeginTransactionAsync();
            await HubAccounts.EnsureAsync(c, tx, id);
            await Sql.ExecAsync(c, tx, "UPDATE hub_accounts SET sign_in_enabled = @e, updated_at = now() WHERE user_id = @u", ("e", on), ("u", id));
            if (!on)
            {
                await Sql.ExecAsync(c, tx, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u", ("u", id));
                await Sql.ExecAsync(c, tx, "UPDATE auth_tokens SET used_at = now() WHERE user_id = @u AND used_at IS NULL", ("u", id));
            }
            await ServerAudit.WriteAsync(c, tx, u.UserId, u.Name, on ? "SIGNIN_RESUMED" : "SIGNIN_SUSPENDED", id, "", "", "", null);
            await tx.CommitAsync();
            return Go(Accounts, true, who.Name + (on ? " can sign in again." : " is suspended and was signed out everywhere."));
        }));

        web.MapGet("/signin-settings", (HttpContext ctx, Database db, AuthOptions o) => signed(ctx, db, async (u, c, p, tz) => DashboardPages.Page("Sign-in & email", await SettingsPage(ctx, c, u, o, tz), u)));
        web.MapPost("/signin-settings/test-email", (HttpContext ctx, Database db, HubEmail mail) => posted(ctx, db, async (u, c, f) =>
        {
            string to = f["to"].ToString().Trim();
            if (!mail.Available) return Go(Settings, false, "Email is not set up on this server.");
            if (!SmtpOptions.IsEmail(to)) return Go(Settings, false, "Enter a full email address, such as name@example.com.");
            if (!await AuthThrottle.AllowAsync(c, "test-email", u.UserId, 5, TimeSpan.FromHours(1))) return Go(Settings, false, "Too many test emails. Try again in an hour.");
            await mail.QueueAsync(c, null, "TEST", u.UserId, to, EmailTemplates.Build("Test email from the Inspection Hub", "Hello,", new[] { "This is a test. If you can read it, the Inspection Hub can send email to this address.", "Requested by " + u.Name + "." }));
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "TEST_EMAIL", to, "", "", "", null);
            return Go(Settings, true, "Test email queued. Reload in a few seconds to see whether the mail server accepted it, then check the inbox.");
        }));
        web.MapPost("/signin-settings/check-google", (HttpContext ctx, Database db, GoogleSignIn google) => posted(ctx, db, async (u, c, f) =>
            await google.ReachableAsync(ctx.RequestAborted) ? Go(Settings, true, "This server can reach Google. Whether the client ID and secret are right shows only at the first real sign-in.") : Go(Settings, false, "This server cannot reach Google. Check its internet connection.")));
    }

    /// <summary>Asks for the password again before a sensitive change. Null when right; wrong ones count towards the lock.</summary>
    private static async Task<string> Confirmed(NpgsqlConnection c, ServerUser u, string password)
    {
        if (await Sql.ScalarAsync(c, null, "SELECT 1 FROM dashboard_credentials WHERE user_id = @u", ("u", u.UserId)) == null) return "Your account has no password yet. Use \"Forgot password?\" on the sign-in page to set one first.";
        var (ok, problem) = await DashboardAuth.CheckPasswordAsync(c, u.UserId, password);
        return ok != null ? null : problem.StartsWith("Too many", StringComparison.Ordinal) ? problem : "The current password is not right.";
    }

    private static async Task<string> AccountPage(HttpContext ctx, NpgsqlConnection c, ServerUser u, AuthOptions o, string tz)
    {
        string csrf = DashboardAuth.Csrf(ctx), current = Input("current", "Current password", "password", "autocomplete=\"current-password\"");
        var a = (await Sql.RowsAsync(c, null, "SELECT email, pending_email FROM hub_accounts WHERE user_id = @u", ("u", u.UserId))).FirstOrDefault();
        var g = (await Sql.RowsAsync(c, null, "SELECT email, last_used_at FROM auth_identities WHERE user_id = @u AND provider = 'google'", ("u", u.UserId))).FirstOrDefault();
        var sessions = await Sql.RowsAsync(c, null, "SELECT token_hash = @h AS this, device, method, created_at, last_seen_at FROM dashboard_sessions WHERE user_id = @u AND NOT revoked AND expires_at > now() ORDER BY last_seen_at DESC LIMIT 50",
            ("u", u.UserId), ("h", Database.Sha256Hex(ctx.Request.Cookies[DashboardAuth.Cookie])));
        string email = a?["email"] as string, pending = a?["pending_email"] as string;
        return "<h2>My account</h2>" + Told(ctx) + "<p class=\"lead\">" + E(u.Name) + " · user ID <b>" + E(u.UserId) + "</b> · " + E(u.Role) + "</p>" +
            "<h3>Email address</h3><p>" + (email == null ? "No confirmed email address. You sign in with your user ID." : "<b>" + E(email) + "</b>, confirmed. Use it to sign in and to reset your password.") + (pending == null ? "" : " Waiting for confirmation: <b>" + E(pending) + "</b>.") + "</p>" +
            (o.Smtp.Available ? HubPages.Form("/dashboard/account/email", csrf, Input("email", "New email address", "email", "autocomplete=\"email\" maxlength=\"254\"") + current, "Send confirmation link") : "<p class=\"muted\">An address can be added once email is set up on this server.</p>") +
            "<h3>Password</h3>" + HubPages.Form("/dashboard/account/password", csrf, current + Input("password", "New password (12 characters or more)", "password", "autocomplete=\"new-password\" minlength=\"12\" maxlength=\"200\"") + Input("repeat", "Repeat the new password", "password", "autocomplete=\"new-password\" minlength=\"12\" maxlength=\"200\""), "Change password") + "<p class=\"muted\">Changing it signs you out on every device.</p>" +
            await TwoStepSection(c, u, csrf, current) +
            "<h3>Google sign-in</h3>" + (g != null ? "<p>Connected to <b>" + E(g["email"]) + "</b>. Last used " + Time(g["last_used_at"], tz) + ".</p>" + HubPages.Form("/dashboard/account/google/disconnect", csrf, current, "Disconnect Google", "danger")
                : o.Google.Available ? "<p>Not connected.</p>" + HubPages.Form("/dashboard/account/google", csrf, current, "Connect Google") : "<p class=\"muted\">Google sign-in is not set up on this server.</p>") +
            "<h3>Signed-in devices</h3>" + HubPages.Table(sessions, (k, r) => k switch { "device" => E(r["device"] is string { Length: > 0 } d ? d : "Not recorded") + (r["this"] is true ? " <span class=\"tag\">this device</span>" : ""), "method" => r["method"] as string == "google" ? "Google" : "Password", "created_at" or "last_seen_at" => Time(r[k], tz), _ => null },
                ("device", "Device"), ("method", "Signed in with"), ("created_at", "Since"), ("last_seen_at", "Last active")) + (sessions.Count > 1 ? HubPages.Form("/dashboard/account/sessions", csrf, "", "Sign out other devices") : "");
    }

    /// <summary>Two-step sign-in on the person's own page: off, being set up (the key is shown until it is confirmed), or on.</summary>
    private static async Task<string> TwoStepSection(NpgsqlConnection c, ServerUser u, string csrf, string current)
    {
        string state = await TwoStep.StateAsync(c, u.UserId), head = "<h3 id=\"two-step\">Two-step sign-in</h3>";
        if (state == "ON")
            return head + "<p><b>On.</b> After your password, the Hub asks for a code from your authenticator app. Recovery codes left: <b>" + await TwoStep.RecoveryLeftAsync(c, u.UserId) + "</b>.</p>" +
                HubPages.Form("/dashboard/account/two-step/off", csrf, current, "Turn off two-step sign-in", "danger", "Turn off two-step sign-in? Your password alone will sign you in again.");
        if (state == "PENDING" && await TwoStep.PendingKeyAsync(c, u.UserId) is string key)
        {
            string spaced = string.Join(" ", Enumerable.Range(0, key.Length / 4).Select(i => key.Substring(i * 4, 4)));
            string uri = "otpauth://totp/" + Uri.EscapeDataString("Inspection Hub:" + u.UserId) + "?secret=" + key + "&issuer=" + Uri.EscapeDataString("Inspection Hub");
            return head + "<ol class=\"plain\"><li>Open an authenticator app on your phone (Google Authenticator, Microsoft Authenticator or similar) and add an account with <b>Enter a setup key</b>." +
                " On the phone itself you can instead <a href=\"" + E(uri) + "\">open this link</a>.</li>" +
                "<li>Account name: <b>Inspection Hub</b>. Key: <code class=\"key\">" + E(spaced) + "</code> (time based).</li><li>Enter the six-digit code the app now shows.</li></ol>" +
                HubPages.Form("/dashboard/account/two-step/confirm", csrf, Input("code", "Code from the app", "text", "inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"10\""), "Turn on two-step sign-in") +
                "<p class=\"muted\">Nothing changes about signing in until the code is confirmed.</p>";
        }
        return head + "<p>Off. With it on, signing in needs your password and a code from an app on your phone, so a stolen password alone is not enough.</p>" +
            HubPages.Form("/dashboard/account/two-step/start", csrf, current, "Set up two-step sign-in");
    }

    private static async Task<string> AccountsPage(HttpContext ctx, NpgsqlConnection c, ServerUser me, HubEmail mail, string tz)
    {
        string csrf = DashboardAuth.Csrf(ctx);
        var rows = await Sql.RowsAsync(c, null,
            @"SELECT u.user_id, u.name, r.name AS role, u.active, coalesce(h.sign_in_enabled, true) AS enabled, h.email, h.last_sign_in_at, i.email AS google, (k.user_id IS NOT NULL) AS has_password,
                     (SELECT max(t.expires_at) FROM auth_tokens t WHERE t.user_id = u.user_id AND t.purpose = 'INVITE' AND t.used_at IS NULL AND t.expires_at > now()) AS invited_until
              FROM users u JOIN roles r ON r.code = u.role_code LEFT JOIN hub_accounts h ON h.user_id = u.user_id LEFT JOIN dashboard_credentials k ON k.user_id = u.user_id
              LEFT JOIN auth_identities i ON i.user_id = u.user_id AND i.provider = 'google'
              WHERE u.deleted_at IS NULL AND (r.code = 'Super Admin' OR EXISTS (SELECT 1 FROM hub_role_access a WHERE a.role_code = r.code) OR EXISTS (SELECT 1 FROM user_permissions p WHERE p.user_id = u.user_id AND p.permission_code = 'ALL')) ORDER BY u.name");
        return "<h2>Sign-in accounts</h2>" + Told(ctx) + "<p class=\"lead\">Only people whose role was given access under <a href=\"/dashboard/access\">Roles &amp; access</a> are listed and can sign in. A person signs in with a password or with Google. To let someone in with Google, enter the Google address they will use: it works only for that address, and Google proves it is theirs. Suspending someone here stops their Hub sign-in and changes nothing about their role or inspections.</p>" +
            HubPages.Table(rows, (k, r) =>
            {
                string id = (string)r["user_id"]; bool enabled = r["enabled"] is true && r["active"] is true, ready = r["has_password"] is true || r["google"] != null;
                return k switch
                {
                    "name" => "<b>" + E(r["name"]) + "</b><br><span class=\"muted\">" + E(id) + " · " + E(r["role"]) + "</span>",
                    "email" => r["email"] == null ? "<span class=\"muted\">none confirmed</span>" : E(r["email"]),
                    "how" => (ready ? string.Join(", ", new[] { r["has_password"] is true ? "Password" : null, r["google"] != null ? "Google" : null }.Where(x => x != null)) : r["invited_until"] != null ? "Invited, until " + Time(r["invited_until"], tz) : r["email"] != null ? "Google, at the first sign-in" : "<span class=\"muted\">not set up</span>") + (r["last_sign_in_at"] == null ? "" : "<br><span class=\"muted\">last sign-in " + Time(r["last_sign_in_at"], tz) + "</span>"),
                    "state" => r["active"] is not true ? "<span class=\"pill\">Inactive employee</span>" : enabled ? "<span class=\"pill ok\">Allowed</span>" : "<span class=\"pill warn\">Suspended</span>",
                    "act" => id == me.UserId ? "<a href=\"/dashboard/account\">My account</a>" : r["active"] is not true ? "" :
                        (!ready && enabled && mail.Available ? HubPages.Form("/dashboard/accounts/" + Uri.EscapeDataString(id) + "/invite", csrf, "<input name=\"email\" type=\"email\" required maxlength=\"254\" placeholder=\"name@example.com\" aria-label=\"Email address for " + E(r["name"]) + "\">", "Send invitation") : "") +
                        (!ready && enabled ? HubPages.Form("/dashboard/accounts/" + Uri.EscapeDataString(id) + "/google-email", csrf, "<input name=\"email\" type=\"email\" required maxlength=\"254\" placeholder=\"name@gmail.com\" value=\"" + E(r["email"]) + "\" aria-label=\"Google address of " + E(r["name"]) + "\">", r["email"] == null ? "Allow Google sign-in" : "Change Google address") : "") +
                        HubPages.Form("/dashboard/accounts/" + Uri.EscapeDataString(id) + "/access", csrf, "<input type=\"hidden\" name=\"enabled\" value=\"" + (enabled ? "0" : "1") + "\">", enabled ? "Suspend" : "Allow again", enabled ? "danger" : ""),
                    _ => null,
                };
            }, ("name", "Person"), ("email", "Email"), ("how", "Signs in with"), ("state", "Access"), ("act", "Actions")) +
            (mail.Available ? "" : "<p class=\"muted\">Invitations need email. Until it is set up, create a password on the server with <code>set-dashboard-password</code>.</p>");
    }

    private static async Task<string> SettingsPage(HttpContext ctx, NpgsqlConnection c, ServerUser u, AuthOptions o, string tz)
    {
        string csrf = DashboardAuth.Csrf(ctx);
        static string Row(string label, string html) => "<tr><th scope=\"row\">" + E(label) + "</th><td>" + html + "</td></tr>";
        static string Set(string v) => v.Length > 0 ? "Set" : "<span class=\"warn\">Missing</span>";
        static string State(bool available, bool configured, bool enabled) => available ? "<span class=\"pill ok\">Configured</span>" : !enabled ? "<span class=\"pill\">Switched off</span>" : configured ? "<span class=\"pill bad\">Needs correction</span>" : "<span class=\"pill\">Not set up</span>";
        static string Problems(IReadOnlyList<string> p) => p.Count == 0 ? "" : "<ul class=\"bad\">" + string.Concat(p.Select(x => "<li>" + E(x) + "</li>")) + "</ul>";
        object lastGoogle = await Sql.ScalarAsync(c, null, "SELECT max(created_at) FROM dashboard_sessions WHERE method = 'google'"), lastMail = await Sql.ScalarAsync(c, null, "SELECT max(finished_at) FROM email_messages WHERE status = 'ACCEPTED'");
        static string Iso(object d) => d is DateTime t ? t.ToUniversalTime().ToString("o") : null;
        var log = await Sql.RowsAsync(c, null, "SELECT created_at, kind, recipient, status, attempts, last_error FROM email_messages ORDER BY created_at DESC LIMIT 50");
        return "<h2>Sign-in &amp; email</h2>" + Told(ctx) + "<p class=\"lead\">These settings live in the server's environment file and take effect after a restart. Secret values are never shown here.</p>" + Problems(o.Problems) +
            "<h3>Google sign-in " + State(o.Google.Available, o.Google.Configured, o.Google.Enabled) + "</h3>" + Problems(o.Google.Problems) + "<div class=\"tablewrap\"><table>" +
            Row("Client ID", Set(o.Google.ClientId)) + Row("Client secret", Set(o.Google.ClientSecret)) + Row("Redirect address to register with Google", "<code>" + E(o.Google.RedirectUri.Length > 0 ? o.Google.RedirectUri : o.PublicBaseUrl + GoogleOptions.CallbackPath) + "</code>") +
            Row("Allowed Google Workspace domain", o.Google.AllowedDomain.Length > 0 ? E(o.Google.AllowedDomain) : "Any (only connected accounts can sign in)") + Row("Last successful Google sign-in", lastGoogle is DateTime ? Time(Iso(lastGoogle), tz) : "None yet, so not proven to work") + "</table></div>" +
            HubPages.Form("/dashboard/signin-settings/check-google", csrf, "", "Check connection to Google") +
            "<h3>Email (SMTP) " + State(o.Smtp.Available, o.Smtp.Configured, true) + "</h3>" + Problems(o.Smtp.Problems) + "<div class=\"tablewrap\"><table>" +
            Row("Mail server", o.Smtp.Host.Length > 0 ? E(o.Smtp.Host) + ", port " + o.Smtp.Port : Set("")) + Row("Encryption", E(o.Smtp.SecurityText)) + Row("User name", Set(o.Smtp.Username)) + Row("Password", Set(o.Smtp.Password)) + Row("Sender", o.Smtp.FromEmail.Length > 0 ? E(o.Smtp.FromName + " <" + o.Smtp.FromEmail + ">") : Set("")) +
            Row("Last message accepted by the mail server", lastMail is DateTime ? Time(Iso(lastMail), tz) : "None yet, so not proven to work") + "</table></div>" +
            (o.Smtp.Available ? HubPages.Form("/dashboard/signin-settings/test-email", csrf, Input("to", "Send a test email to", "email", "maxlength=\"254\" value=\"" + E(await HubAccounts.VerifiedEmailAsync(c, u.UserId)) + "\""), "Send test email") : "") +
            "<h3>Sign-in rules</h3><div class=\"tablewrap\"><table>" + Row("Password sign-in", o.PasswordEnabled ? "On" : "Off") + Row("Session length", (int)o.Session.TotalMinutes + " minutes") + Row("Password reset link", (int)o.Reset.TotalMinutes + " minutes") + Row("Email confirmation link", (int)o.Verification.TotalMinutes + " minutes") + Row("Invitation link", (int)o.Invitation.TotalMinutes + " minutes") + "</table></div>" +
            "<h3>Latest emails</h3><p class=\"muted\">\"Accepted\" means the mail server took the message. It does not prove that it reached the inbox.</p>" +
            HubPages.Table(log, (k, r) => k switch { "created_at" => Time(r[k], tz), "status" => E(HubEmail.StatusText((string)r[k])), "kind" => E(Kind((string)r[k])), _ => null }, ("created_at", "Created"), ("kind", "Message"), ("recipient", "To"), ("status", "Status"), ("attempts", "Attempts"), ("last_error", "Problem"));
    }

    private static string Kind(string k) => k switch { "SUPPORT_REPORT" => "New support report", "VERIFY_EMAIL" => "Email confirmation", "RESET_PASSWORD" => "Password reset", "INVITE" => "Invitation", "TEST" => "Test email", "SIGN_IN_NOTICE" => "New device notice", _ => "Security notice" };
}

/// <summary>Shows stored UTC times in the Hub's reporting time zone.</summary>
public static class HubTime
{
    public static string Show(object value, string tz, string format = "d MMM yyyy, HH:mm")
    {
        DateTime utc;
        if (value is DateTime d) utc = d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc);
        else if (!DateTime.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out utc)) return Convert.ToString(value);
        try { return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(tz)).ToString(format, System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return utc.ToString(format, System.Globalization.CultureInfo.InvariantCulture) + " UTC"; }
    }
}
