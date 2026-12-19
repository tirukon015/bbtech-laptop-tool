using System.Net;
using System.Text;

namespace BBTech.Api;

/// <summary>Sign-in, reset, invitation and confirmation pages, in the shared BBTECH sign-in design.</summary>
public static class AuthPages
{
    private static string E(string v) => WebUtility.HtmlEncode(v ?? "");

    // Icon shapes from Lucide (ISC licence), the set used by the BBTECH ITMS sign-in page.
    private static string Icon(string shapes, int size, string cls = "") =>
        "<svg width=\"" + size + "\" height=\"" + size + "\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\"" + (cls.Length > 0 ? " class=\"" + cls + "\"" : "") + ">" + shapes + "</svg>";
    private const string Mail = "<rect width=\"20\" height=\"16\" x=\"2\" y=\"4\" rx=\"2\"/><path d=\"m22 7-8.97 5.7a1.94 1.94 0 0 1-2.06 0L2 7\"/>";
    private const string Lock = "<rect width=\"18\" height=\"11\" x=\"3\" y=\"11\" rx=\"2\" ry=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"/>";
    private const string Eye = "<path d=\"M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>";
    private const string Info = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M12 16v-4\"/><path d=\"M12 8h.01\"/>";
    private const string Alert = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M12 8v4\"/><path d=\"M12 16h.01\"/>";
    private const string Check = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"m9 12 2 2 4-4\"/>";
    private const string Laptop = "<rect width=\"18\" height=\"12\" x=\"3\" y=\"4\" rx=\"2\"/><path d=\"M2 20h20\"/>";
    private const string Shield = "<path d=\"M20 13c0 5-3.5 7.5-8 9-4.5-1.5-8-4-8-9V6l8-3 8 3Z\"/><path d=\"m9 12 2 2 4-4\"/>";
    private const string Upload = "<path d=\"M12 13v8\"/><path d=\"m8 17 4-4 4 4\"/><path d=\"M4 14.9A7 7 0 1 1 15.7 8h1.8a4.5 4.5 0 0 1 2.5 8.2\"/>";
    private const string GoogleG = "<svg width=\"18\" height=\"18\" viewBox=\"0 0 48 48\" aria-hidden=\"true\" focusable=\"false\"><path fill=\"#EA4335\" d=\"M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z\"/><path fill=\"#4285F4\" d=\"M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z\"/><path fill=\"#FBBC05\" d=\"M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z\"/><path fill=\"#34A853\" d=\"M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z\"/></svg>";

    private static string Identity(int size, string cls = "") =>
        "<div class=\"lgn-identity" + cls + "\"><span class=\"bbtech-logo bbtech-logo--" + size + "\"><img src=\"" + HubAssets.Url("bbtech-logo.webp") + "\" alt=\"BBTECH\" width=\"" + size + "\" height=\"" + size + "\"></span>" +
        "<div class=\"lgn-identity__text\"><span class=\"lgn-identity__name\">" + E(InspectionHub.Name) + "</span><span class=\"lgn-identity__sub\">Laptop inspection records</span></div></div>";

    private static string Feature(string icon, string title, string text) =>
        "<li><span class=\"lgn-features__icon\" aria-hidden=\"true\">" + Icon(icon, 19) + "</span><span><strong>" + E(title) + "</strong><small>" + E(text) + "</small></span></li>";

    private static string AlertBox(string kind, string icon, string text) =>
        string.IsNullOrEmpty(text) ? "" : "<div class=\"login__alert login__alert--" + kind + "\" role=\"" + (kind == "error" ? "alert" : "status") + "\">" + Icon(icon, 18) + "<span>" + E(text) + "</span></div>";

    public static IResult Shell(string title, string subtitle, string body, string error = null, string notice = null, string ok = null, int status = 200, string refresh = null, string tab = null)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html lang=\"en\" data-theme=\"").Append(DashboardPages.Theme).Append("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append("<meta name=\"application-name\" content=\"").Append(E(InspectionHub.Name)).Append("\"><meta name=\"description\" content=\"").Append(E(InspectionHub.Description)).Append("\"><meta name=\"robots\" content=\"noindex, nofollow\">");
        if (refresh != null) sb.Append("<meta http-equiv=\"refresh\" content=\"0;url=").Append(E(refresh)).Append("\">");
        sb.Append("<title>").Append(E(tab ?? title)).Append(" · ").Append(E(InspectionHub.Name)).Append("</title><link rel=\"icon\" href=\"").Append(HubAssets.Url("bbtech-logo.webp")).Append("\"><link rel=\"stylesheet\" href=\"").Append(HubAssets.Url("login.css"))
          .Append("\"></head><body><div class=\"login\"><aside class=\"lgn-brand\" aria-label=\"About ").Append(E(InspectionHub.Name)).Append("\"><div class=\"lgn-brand__inner\">").Append(Identity(52))
          .Append("<div class=\"lgn-brand__body\"><h2 class=\"lgn-brand__headline\">Every laptop checked.<span> Every result on record.</span></h2>")
          .Append("<p class=\"lgn-brand__lead\">See what was inspected, who did it and what still needs attention, across every BBTECH inspection USB.</p><ul class=\"lgn-features\">")
          .Append(Feature(Laptop, "Laptop history", "Every inspection of a laptop, in order.")).Append(Feature(Upload, "USB sync and backup", "Know which results have reached the server."))
          .Append(Feature(Shield, "Full audit trail", "Every administrative change, with who and when."))
          .Append("</ul></div><p class=\"lgn-brand__foot\">© ").Append(DateTime.UtcNow.Year).Append(" BBTECH (M) Sdn Bhd</p></div></aside>")
          .Append("<main class=\"login__main\"><header class=\"login__compact\">").Append(Identity(44, " lgn-identity--compact")).Append("</header><section class=\"login__card\" aria-labelledby=\"t\"><h1 class=\"login__title\" id=\"t\">").Append(E(title))
          .Append("</h1><p class=\"login__subtitle\">").Append(E(subtitle)).Append("</p><div class=\"login__messages\" aria-live=\"polite\">")
          .Append(AlertBox("error", Alert, error)).Append(AlertBox("info", Info, error == null ? notice : null)).Append(AlertBox("ok", Check, error == null ? ok : null)).Append("</div>").Append(body)
          .Append("</section><footer class=\"login__legal\"><span>Access is limited to authorised BBTECH administrators.</span></footer></main></div><script src=\"").Append(HubAssets.Url("hub.js")).Append("\" defer></script></body></html>");
        return Results.Content(sb.ToString(), "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    private static string Password(string id, string label, string autocomplete, string hint = null, string side = "") =>
        "<div class=\"login__field\"><div class=\"login__label-row\"><label for=\"" + id + "\">" + E(label) + "</label>" + side + "</div><div class=\"login__control login__control--password\">" + Icon(Lock, 18, "login__control-icon") +
        "<input id=\"" + id + "\" name=\"" + id + "\" type=\"password\" autocomplete=\"" + autocomplete + "\" maxlength=\"200\" required" + (autocomplete == "new-password" ? " minlength=\"12\"" : "") + (hint == null ? "" : " aria-describedby=\"" + id + "-h\"") + ">" +
        "<button type=\"button\" class=\"login__eye\" aria-label=\"Show password\" aria-pressed=\"false\" aria-controls=\"" + id + "\" hidden>" + Icon(Eye, 18) + "</button></div>" + (hint == null ? "" : "<p class=\"login__hint\" id=\"" + id + "-h\">" + E(hint) + "</p>") + "</div>";

    private static string Who(string value, bool focus) =>
        "<div class=\"login__field\"><label for=\"user\">Email or user ID</label><div class=\"login__control\">" + Icon(Mail, 18, "login__control-icon") +
        "<input id=\"user\" name=\"user\" type=\"text\" autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" maxlength=\"254\" required value=\"" + E(value) + "\"" + (focus ? " autofocus" : "") + "></div></div>";

    private static string Submit(string label, string busy) => "<button type=\"submit\" class=\"login__submit\" data-busy=\"" + E(busy) + "\">" + E(label) + "</button>";
    private static string Hidden(string name, string value) => "<input type=\"hidden\" name=\"" + name + "\" value=\"" + E(value) + "\">";
    private static string BackLink(string label = "Back to sign in") => "<p class=\"login__back\"><a class=\"login__link\" href=\"/dashboard/login\">" + E(label) + "</a></p>";

    public static IResult Login(AuthOptions o, string user = "", string next = "/dashboard", bool remember = false, string error = null, string notice = null, string ok = null, int status = 200)
    {
        var sb = new StringBuilder();
        if (o.PasswordEnabled)
            sb.Append("<form class=\"login__form\" method=\"post\" action=\"/dashboard/login\">").Append(next == "/dashboard" ? "" : Hidden("next", next)).Append(Who(user, string.IsNullOrEmpty(user)))
              .Append(Password("password", "Password", "current-password", null, "<a class=\"login__link\" href=\"/dashboard/forgot\">Forgot password?</a>"))
              .Append("<label class=\"login__remember\"><input type=\"checkbox\" name=\"remember\" value=\"on\"").Append(remember ? " checked" : "").Append("><span>Remember my email or user ID on this device</span></label>").Append(Submit("Sign in", "Signing in…")).Append("</form>");
        if (o.Google.Enabled && o.PasswordEnabled) sb.Append("<div class=\"login__divider\" role=\"separator\"><span>or</span></div>");
        if (o.Google.Available) sb.Append("<a class=\"login__google\" href=\"/dashboard/auth/google/start?next=").Append(E(Uri.EscapeDataString(next))).Append("\">").Append(GoogleG).Append("<span>Continue with Google</span></a>");
        else if (o.Google.Enabled) sb.Append("<button type=\"button\" class=\"login__google\" disabled>").Append(GoogleG).Append("<span>Continue with Google</span></button><p class=\"login__google-note\">").Append(Icon(Info, 14)).Append("Google sign-in isn't set up yet. Please use your password.</p>");
        return Shell("Welcome back", "Sign in to the " + InspectionHub.Name + ".", sb.ToString(), error, notice, ok, status, tab: "Sign in");
    }

    public static IResult Forgot(AuthOptions o, string user = "", string error = null, int status = 200) => !o.Smtp.Available
        ? Shell("Forgot your password?", "Password reset by email is not set up yet.", "<p class=\"login__text\">Please ask the person who manages the Hub server to set a new password for you.</p>" + BackLink())
        : Shell("Forgot your password?", "We will email you a link to choose a new one.", "<form class=\"login__form\" method=\"post\" action=\"/dashboard/forgot\">" + Who(user, true) + Submit("Send reset link", "Sending…") + "</form>" + BackLink(), error, status: status);

    public static IResult ForgotDone(TimeSpan life) => Shell("Check your email", "If the account has a confirmed email address, a reset link is on its way.",
        "<p class=\"login__text\">The link works once and expires after " + (int)life.TotalMinutes + " minutes. Nothing arrived? Check the spam folder, or ask the person who manages the Hub server.</p>" + BackLink());

    /// <summary>Where every email link arrives. The script hands the token over and clears the address; without scripts the person pastes the link.</summary>
    public static IResult OpenLink(string action) => Shell("Open your link", "One moment…",
        "<form class=\"login__form\" method=\"post\" action=\"" + E(action) + "/open\" data-open-link><div class=\"login__field\"><label for=\"link\">If nothing happens, paste the link from the email here</label><div class=\"login__control\">" + Icon(Mail, 18, "login__control-icon") +
        "<input id=\"link\" name=\"link\" type=\"text\" autocomplete=\"off\" autocapitalize=\"none\" spellcheck=\"false\" maxlength=\"600\" required></div></div>" + Submit("Continue", "Opening…") + "</form>" + BackLink());

    public static IResult NewPassword(string action, string title, string subtitle, bool google = false, string error = null, int status = 200) => Shell(title, subtitle,
        "<form class=\"login__form\" method=\"post\" action=\"" + E(action) + "\">" + Password("password", "New password", "new-password", "At least 12 characters. A few unrelated words work well.") + Password("repeat", "Repeat the new password", "new-password") + Submit("Save password", "Saving…") + "</form>" +
        (google ? "<div class=\"login__divider\" role=\"separator\"><span>or</span></div><form method=\"post\" action=\"/dashboard/invite/google\"><button type=\"submit\" class=\"login__google\">" + GoogleG + "<span>Continue with Google</span></button></form>" : ""), error, status: status);

    /// <summary>The second step of signing in: the code from the authenticator app, or a recovery code.</summary>
    public static IResult SecondStep(string error = null, int status = 200) => Shell("Enter your code", "Open your authenticator app and enter the six-digit code for the Inspection Hub.",
        "<form class=\"login__form\" method=\"post\" action=\"/dashboard/login/code\"><div class=\"login__field\"><label for=\"code\">Code</label><div class=\"login__control\">" +
        "<input id=\"code\" name=\"code\" type=\"text\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"20\" required autofocus></div>" +
        "<p class=\"login__hint\">No phone? Enter one of your recovery codes instead. Each works once.</p></div>" + Submit("Sign in", "Checking…") + "</form>" + BackLink("Start again"), error, status: status);

    public static IResult ConfirmEmail(string email) => Shell("Confirm your email", "Confirm that " + email + " is yours.",
        "<form class=\"login__form\" method=\"post\" action=\"/dashboard/verify\">" + Submit("Confirm email address", "Confirming…") + "</form>" + BackLink());

    public static IResult BadLink() => Shell("This link no longer works", "It was already used, replaced by a newer one, or it expired.", "<p class=\"login__text\">Use the newest email you received, or ask for a new link.</p>" + BackLink(), status: 400);

    public static IResult Message(string title, string subtitle, string error = null, int status = 200) => Shell(title, subtitle, BackLink(), error, status: status);

    /// <summary>A short page that moves on by itself. Used where a redirect would lose the strict session cookie, or where the form-action rule forbids one.</summary>
    public static IResult MoveOn(string url, string title) => Shell(title, "One moment…", "<p class=\"login__back\"><a class=\"login__link\" href=\"" + E(url) + "\">Continue</a></p>", refresh: url);
}

/// <summary>Stylesheets, the small script and the logo, embedded in the program and addressed by content so browsers can cache them.</summary>
public static class HubAssets
{
    private static readonly Dictionary<string, (byte[] Data, string Type, string Tag)> Files = Load();
    private static Dictionary<string, (byte[], string, string)> Load()
    {
        var asm = typeof(HubAssets).Assembly; const string mark = ".Assets.";
        var files = asm.GetManifestResourceNames().Where(n => n.Contains(mark)).ToDictionary(n => n.Substring(n.IndexOf(mark, StringComparison.Ordinal) + mark.Length), n =>
        {
            using var s = asm.GetManifestResourceStream(n); using var ms = new MemoryStream(); s.CopyTo(ms);
            string type = n.EndsWith("speculation.json", StringComparison.Ordinal) ? "application/speculationrules+json" : Path.GetExtension(n) switch { ".css" => "text/css; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".webp" => "image/webp", ".svg" => "image/svg+xml", ".woff2" => "font/woff2", _ => "application/octet-stream" };
            return (ms.ToArray(), type, Tag(ms.ToArray()));
        });
        // The font is addressed by its content from the stylesheet, so it is cached like the stylesheet itself.
        const string font = "urbanist.woff2";
        if (files.TryGetValue(font, out var f))
            foreach (string sheet in files.Keys.Where(k => k.EndsWith(".css", StringComparison.Ordinal)).ToList())
            {
                byte[] withFont = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files[sheet].Item1).Replace("url(" + font + ")", "url(" + font + "?v=" + f.Item3 + ")"));
                files[sheet] = (withFont, files[sheet].Item2, Tag(withFont));
            }
        return files;
    }
    private static string Tag(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Substring(0, 12).ToLowerInvariant();
    public static string Url(string name) => "/dashboard/assets/" + name + "?v=" + Files[name].Tag;
    public static string Text(string name) => Encoding.UTF8.GetString(Files[name].Data);
    public static IResult Serve(HttpContext ctx, string name)
    {
        if (!Files.TryGetValue(name, out var f)) return Results.NotFound();
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers.CacheControl = ctx.Request.Query["v"] == f.Tag ? "public, max-age=31536000, immutable" : "no-cache";
        return Results.Bytes(f.Data, f.Type);
    }
}
