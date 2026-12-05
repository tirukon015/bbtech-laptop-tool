using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>Administrator sign-in for the dashboard pages.</summary>
public static class DashboardAuth
{
    public const string Cookie = "bbtech_dash";
    public const int Iterations = 600_000;   // OWASP 2023+ for PBKDF2-HMAC-SHA256; older hashes are upgraded at sign-in
    public const int MaxFailures = 5;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan SessionLength = TimeSpan.FromHours(8);
    private const string ItemKey = "bbtech.dashboard.user";

    public static string Hash(string password, byte[] salt, int iterations) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32)).ToLowerInvariant();

    /// <summary>Password rule: at least 12 characters. Returns the problem, or null.</summary>
    public static string PasswordProblem(string password) =>
        string.IsNullOrEmpty(password) || password.Length < 12 ? "The password must have at least 12 characters." :
        password.Length > 200 ? "The password is too long." : null;

    public static async Task SetPasswordAsync(NpgsqlConnection conn, string userId, string password, string by)
    {
        string problem = PasswordProblem(password);
        if (problem != null) throw new ArgumentException(problem);
        var user = await ServerUser.LoadAsync(conn, userId);
        if (user == null || !user.Active || !user.IsAdmin) throw new InvalidOperationException("Only an active administrator can sign in to the dashboard.");
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO dashboard_credentials (user_id, password_hash, salt, iterations) VALUES (@u, @h, @s, @n)
              ON CONFLICT (user_id) DO UPDATE SET password_hash = EXCLUDED.password_hash, salt = EXCLUDED.salt, iterations = EXCLUDED.iterations,
                  failed_count = 0, locked_until = NULL, updated_at = now()",
            ("u", userId), ("h", Hash(password, salt, Iterations)), ("s", Convert.ToBase64String(salt)), ("n", Iterations));
        await Sql.ExecAsync(conn, null, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u", ("u", userId));
        await ServerAudit.WriteAsync(conn, null, by, by, "DASHBOARD_PASSWORD_SET", userId, "", "", "", null);
    }

    /// <summary>Checks a password and opens a session. Returns the session token, or null with a reason.</summary>
    public static async Task<(string Token, string Problem)> SignInAsync(NpgsqlConnection conn, string userId, string password)
    {
        const string generic = "Sign-in failed. Check the user id and password.";
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrEmpty(password) || password.Length > 200) return (null, generic);
        var rows = await Sql.RowsAsync(conn, null, "SELECT password_hash, salt, iterations, failed_count, locked_until > now() AS locked FROM dashboard_credentials WHERE user_id = @u", ("u", userId.Trim()));
        var user = await ServerUser.LoadAsync(conn, userId.Trim());
        if (rows.Count == 0 || user == null || !user.Active || !user.IsAdmin)
        {
            Hash(password, new byte[16], Iterations); // same work either way, so timing does not reveal which ids exist
            await ServerAudit.WriteAsync(conn, null, userId, "unknown", "DASHBOARD_SIGNIN_FAILED", "dashboard", "", "", "unknown or not allowed", null);
            return (null, generic);
        }
        var r = rows[0];
        if (r["locked"] is true) return (null, "Too many failed attempts. Try again later.");
        string expected = (string)r["password_hash"];
        string actual = Hash(password, Convert.FromBase64String((string)r["salt"]), (int)(long)r["iterations"]);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)))
        {
            await Sql.ExecAsync(conn, null,
                @"UPDATE dashboard_credentials SET failed_count = failed_count + 1,
                         locked_until = CASE WHEN failed_count + 1 >= @max THEN now() + @lock ELSE locked_until END WHERE user_id = @u",
                ("max", MaxFailures), ("lock", Lockout), ("u", user.UserId));
            await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "DASHBOARD_SIGNIN_FAILED", "dashboard", "", "", "wrong password", null);
            return (null, generic);
        }
        await Sql.ExecAsync(conn, null, "UPDATE dashboard_credentials SET failed_count = 0, locked_until = NULL WHERE user_id = @u", ("u", user.UserId));
        if ((long)r["iterations"] < Iterations)
        {
            // Upgrade the stored hash to the current work factor while the password is known (new salt too).
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            await Sql.ExecAsync(conn, null, "UPDATE dashboard_credentials SET password_hash = @h, salt = @s, iterations = @n WHERE user_id = @u",
                ("h", Hash(password, salt, Iterations)), ("s", Convert.ToBase64String(salt)), ("n", Iterations), ("u", user.UserId));
        }
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        await Sql.ExecAsync(conn, null, "INSERT INTO dashboard_sessions (token_hash, user_id, expires_at) VALUES (@h, @u, now() + @len)",
            ("h", Database.Sha256Hex(token)), ("u", user.UserId), ("len", SessionLength));
        await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "DASHBOARD_SIGNIN", "dashboard", "", "", "", null);
        return (token, null);
    }

    public static async Task<ServerUser> CurrentAsync(HttpContext ctx, Database db)
    {
        if (ctx.Items[ItemKey] is ServerUser cached) return cached;
        string token = ctx.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        await using var conn = await db.OpenAsync();
        string userId = (string)await Sql.ScalarAsync(conn, null,
            @"UPDATE dashboard_sessions SET last_seen_at = now() WHERE token_hash = @h AND NOT revoked AND expires_at > now() RETURNING user_id",
            ("h", Database.Sha256Hex(token)));
        if (userId == null) return null;
        var user = await ServerUser.LoadAsync(conn, userId);
        if (user == null || !user.Active || !user.IsAdmin) return null;
        ctx.Items[ItemKey] = user;
        return user;
    }

    /// <summary>Anti-forgery token for forms: derived from the session cookie, so it changes with every sign-in.</summary>
    public static string Csrf(HttpContext ctx) =>
        ctx.Request.Cookies[Cookie] is { Length: > 0 } t ? Database.Sha256Hex("bbtech-csrf/1:" + t) : "";

    public static bool CsrfOk(HttpContext ctx, string submitted)
    {
        string expected = Csrf(ctx);
        return expected.Length > 0 && submitted != null &&
               System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(expected), System.Text.Encoding.ASCII.GetBytes(submitted));
    }

    public static async Task SignOutAsync(HttpContext ctx, Database db)
    {
        string token = ctx.Request.Cookies[Cookie];
        if (!string.IsNullOrEmpty(token) && token.Length <= 100)
        {
            await using var conn = await db.OpenAsync();
            await Sql.ExecAsync(conn, null, "UPDATE dashboard_sessions SET revoked = true WHERE token_hash = @h", ("h", Database.Sha256Hex(token)));
        }
        ctx.Response.Cookies.Delete(Cookie);
    }

    public static CookieOptions CookieOptions(HttpContext ctx) => new()
    {
        HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/dashboard", MaxAge = SessionLength,
        // Secure everywhere except plain HTTP on this machine (development).
        Secure = ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)
                 || !(ctx.Connection.RemoteIpAddress == null || IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress)),
    };
}

/// <summary>Server-rendered, read-only dashboard pages. No scripts; every value is HTML-encoded.</summary>
public static class DashboardPages
{
    private static string E(object v) => WebUtility.HtmlEncode(v switch { null => "", bool b => b ? "yes" : "no", _ => Convert.ToString(v, CultureInfo.InvariantCulture) });
    private static string U(string v) => Uri.EscapeDataString(v ?? "");

    private const string Css = @"
/* BBTECH palette, shared with the desktop app: navy brand, blue accents. Light = white, dark = black. */
:root{--navy:#0b1f44;--navy2:#13306a;--bg:#ffffff;--card:#ffffff;--surface:#f5f7fa;--text:#0f172a;--muted:#5b6475;--line:#e3e7ee;--accent:#1d4ed8;--bad:#b42318;--good:#067647;--warn:#b54708;--onnavy:#ffffff;color-scheme:light}
html[data-theme=dark]{--bg:#000000;--card:#0d0f12;--surface:#14171c;--text:#f3f4f6;--muted:#9ca3af;--line:#262a31;--accent:#5b8cff;--bad:#ff8a80;--good:#6fdc9c;--warn:#ffc163;color-scheme:dark}
@media (prefers-color-scheme:dark){html[data-theme=system]{--bg:#000000;--card:#0d0f12;--surface:#14171c;--text:#f3f4f6;--muted:#9ca3af;--line:#262a31;--accent:#5b8cff;--bad:#ff8a80;--good:#6fdc9c;--warn:#ffc163;color-scheme:dark}}
*{box-sizing:border-box}body{margin:0;font:14px/1.45 system-ui,Segoe UI,Roboto,sans-serif;background:var(--bg);color:var(--text)}
header{display:flex;gap:16px;align-items:center;padding:12px 24px;border-bottom:3px solid var(--accent);background:var(--navy);color:var(--onnavy)}
header{flex-wrap:wrap}header b{font-size:15px}header nav a{margin-right:12px;white-space:nowrap;color:#dbe6ff}header nav a:hover{color:#fff}
header .muted{color:#c7d2ea}header button{background:var(--navy2);color:#fff;border-color:#2b4a8a}.theme a{color:#dbe6ff;margin-left:6px;font-size:12px}.theme a.on{font-weight:700;color:#fff}
main h2{margin-top:4px}.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:14px 16px;margin:10px 0}
.tag{display:inline-block;padding:1px 8px;border-radius:10px;font-size:12px;border:1px solid var(--line);background:var(--surface)}
textarea.text{font:inherit;min-height:60px}.wide{width:100%}
form.inline{display:inline-flex;flex-wrap:wrap;gap:6px;align-items:center;margin:4px 8px 4px 0}form.block{display:block}form.row{display:flex;gap:8px;align-items:center;margin:4px 0}
.actions{display:flex;flex-wrap:wrap;gap:8px;align-items:flex-start}.danger button{border-color:var(--bad);color:var(--bad)}textarea{width:100%;font:12px ui-monospace,Consolas,monospace;background:var(--card);color:var(--text);border:1px solid var(--line);border-radius:6px;padding:8px}
select{font:inherit;padding:5px 8px;border:1px solid var(--line);border-radius:6px;background:var(--card);color:var(--text)}
.code{border:2px solid var(--accent);border-radius:10px;padding:12px 16px;background:var(--card);margin:12px 0}.big{font:600 28px ui-monospace,Consolas,monospace;letter-spacing:3px}
h3{margin-top:26px}code{font-size:12px;word-break:break-all}.notice{font-weight:600}header form{margin-left:auto}.brand{letter-spacing:.2px}footer{padding:16px 24px;border-top:1px solid var(--line);font-size:12px}
a{color:var(--accent);text-decoration:none}a:hover{text-decoration:underline}main{padding:20px 24px;max-width:1400px}
.periods a{display:inline-block;padding:4px 10px;border:1px solid var(--line);border-radius:6px;margin:0 6px 6px 0;background:var(--card)}
.periods a.on{border-color:var(--accent);font-weight:600}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(170px,1fr));gap:12px;margin:12px 0 20px}
.fig{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:12px 14px;display:block;color:var(--text)}
.fig .n{font-size:26px;font-weight:650}.fig .l{color:var(--muted)}.fig:hover{border-color:var(--accent);text-decoration:none}
table{border-collapse:collapse;width:100%;background:var(--card);border:1px solid var(--line);border-radius:8px}
th,td{padding:7px 10px;border-bottom:1px solid var(--line);text-align:left;vertical-align:top}th{color:var(--muted);font-weight:600}
.muted{color:var(--muted)}.bad{color:var(--bad)}.good{color:var(--good)}.warn{color:var(--warn)}
pre{background:var(--card);border:1px solid var(--line);padding:12px;overflow:auto;max-height:520px}
input,button{font:inherit;padding:6px 10px;border:1px solid var(--line);border-radius:6px;background:var(--card);color:var(--text)}button{cursor:pointer}
.login{max-width:360px;margin:80px auto;background:var(--card);border:1px solid var(--line);border-radius:10px;padding:24px}.login input{width:100%;margin:6px 0 12px}
";

    /// <summary>The configured public address (Hub:PublicBaseUrl), shown in the footer. Set once at startup.</summary>
    public static string PublicBaseUrl { get; set; } = "";

    private static string Version => typeof(DashboardPages).Assembly.GetName().Version?.ToString(3) ?? "";

    private static readonly (string Href, string Label)[] Nav =
    {
        ("/dashboard", "Overview"), ("/dashboard/activations", "Activations"), ("/dashboard/usbs", "USB devices"), ("/dashboard/employees", "Employees"),
        ("/dashboard/departments", "Departments"), ("/dashboard/general-testing", "General Testing"), ("/dashboard/inspections", "Inspection history"),
        ("/dashboard/list?figure=unique_laptops", "Laptops"), ("/dashboard/analytics", "Analytics"), ("/dashboard/sync", "Sync &amp; backup"),
        ("/dashboard/backups", "Server backups"), ("/dashboard/recovery", "Storage &amp; recovery"), ("/dashboard/config", "Remote configuration"),
        ("/dashboard/wifi", "Wi-Fi"), ("/dashboard/updates", "Updates"), ("/dashboard/itms", "ITMS"), ("/dashboard/audit", "Audit"), ("/dashboard/health", "System health"), ("/dashboard/settings", "Settings"),
    };

    /// <summary>Light, Dark or System, from the administrator's theme cookie (set by /dashboard/theme; no scripts).</summary>
    private static readonly AsyncLocal<string> ThemeLocal = new();
    public const string ThemeCookie = "bbtech_theme";
    public static string Theme { get => ThemeLocal.Value ?? "system"; set => ThemeLocal.Value = value is "light" or "dark" ? value : "system"; }
    public static string CurrentPath { get => PathLocal.Value ?? "/dashboard"; set => PathLocal.Value = value; }
    private static readonly AsyncLocal<string> PathLocal = new();

    private static string ThemeLinks() =>
        "<span class=\"theme\">" + string.Concat(new[] { ("light", "Light"), ("dark", "Dark"), ("system", "System") }.Select(t =>
            "<a class=\"" + (Theme == t.Item1 ? "on" : "") + "\" href=\"/dashboard/theme?mode=" + t.Item1 + "&back=" + U(CurrentPath) + "\">" + t.Item2 + "</a>")) + "</span>";

    public static IResult Page(string title, string body, ServerUser user = null, int status = 200)
    {
        string name = InspectionHub.Name;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\" data-theme=\"").Append(Theme).Append("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<meta name=\"application-name\" content=\"").Append(E(name)).Append("\">");
        sb.Append("<meta name=\"description\" content=\"").Append(E(InspectionHub.Description)).Append("\">");
        sb.Append("<meta name=\"robots\" content=\"noindex, nofollow\">");
        sb.Append("<title>").Append(E(title)).Append(" · ").Append(E(name)).Append("</title><style>").Append(Css).Append("</style></head><body>");
        sb.Append("<header><b class=\"brand\">").Append(E(name)).Append("</b>");
        if (user != null)
            sb.Append("<nav>").Append(string.Concat(Nav.Select(n => "<a href=\"" + n.Href + "\">" + n.Label + "</a>"))).Append("</nav>")
              .Append("<form method=\"post\" action=\"/dashboard/logout\"><span class=\"muted\">").Append(E(user.Name)).Append("</span> <button>Sign out</button>").Append(ThemeLinks()).Append("</form>");
        sb.Append("</header><main>").Append(body).Append("</main>");
        sb.Append("<footer class=\"muted\">").Append(E(name)).Append(" ").Append(E(Version))
          .Append(string.IsNullOrEmpty(PublicBaseUrl) ? "" : " · " + E(PublicBaseUrl))
          .Append(" · separate from ITMS · times in the reporting time zone</footer></body></html>");
        return Results.Content(sb.ToString(), "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    public static IResult Login(string problem) => Page("Sign in",
        "<form class=\"login\" method=\"post\" action=\"/dashboard/login\"><h2>" + E(InspectionHub.Name) + "</h2>" +
        "<p class=\"muted\">Administrator sign-in</p>" +
        (problem == null ? "" : "<p class=\"bad\">" + E(problem) + "</p>") +
        "<label>User id<input name=\"user\" autocomplete=\"username\" required></label>" +
        "<label>Password<input name=\"password\" type=\"password\" autocomplete=\"current-password\" required></label>" +
        "<button type=\"submit\">Sign in</button></form>", status: problem == null ? 200 : 401);

    /// <summary>Branded error page: a plain explanation, never exception details.</summary>
    public static IResult Error(int status, string heading, string message) => Page(heading,
        "<div class=\"login\"><h2>" + E(heading) + "</h2><p>" + E(message) + "</p><p><a href=\"/dashboard\">Back to the overview</a></p></div>", null, status);

    private static string PeriodQuery(ReportPeriod p) =>
        "period=" + U(p.Name) + (p.Name == "custom" ? "&from=" + p.From.ToString("yyyy-MM-dd") + "&to=" + p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd") : "");

    private static string PeriodBar(ReportPeriod p, string path)
    {
        var sb = new StringBuilder("<div class=\"periods\">");
        foreach (var (k, label) in new[] { ("today", "Today"), ("yesterday", "Yesterday"), ("week", "This week"), ("month", "This month"), ("year", "This year") })
            sb.Append("<a class=\"").Append(p.Name == k ? "on" : "").Append("\" href=\"").Append(path).Append(path.Contains('?') ? "&" : "?").Append("period=").Append(k).Append("\">").Append(label).Append("</a>");
        sb.Append("<form style=\"display:inline\" method=\"get\" action=\"").Append(E(path.Split('?')[0])).Append("\">");
        if (path.Contains("figure=")) sb.Append("<input type=\"hidden\" name=\"figure\" value=\"").Append(E(path.Split("figure=")[1].Split('&')[0])).Append("\">");
        sb.Append("<input type=\"hidden\" name=\"period\" value=\"custom\"><input type=\"date\" name=\"from\" value=\"").Append(p.From.ToString("yyyy-MM-dd"))
          .Append("\"> – <input type=\"date\" name=\"to\" value=\"").Append(p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd")).Append("\"> <button>Show</button></form></div>");
        return sb.ToString();
    }

    private static readonly (string Key, string Label)[] FigureOrder =
    {
        ("total_inspections", "total inspections"), ("unique_laptops", "unique laptops"), ("repeat_inspections", "repeat inspections"),
        ("identity_unverified", "identity unverified"), ("average_per_laptop", "average per laptop"),
        ("hardware_inspections", "Hardware inspections"), ("hardware_unique_laptops", "unique with Hardware"),
        ("software_qc_inspections", "Software/QC inspections"), ("software_qc_unique_laptops", "unique with Software/QC"),
        ("checklist_inspections", "departmental checklists"), ("general_testing_inspections", "General Testing"), ("departmental_inspections", "Departmental Work"),
        ("passed", "passed"), ("failed", "failed"), ("incomplete", "incomplete"), ("unknown", "unknown"),
        ("pending_itms", "pending ITMS"), ("department_mismatches", "department mismatches"), ("clock_suspect", "clock suspect"),
    };

    public static string Overview(ReportPeriod p, Dictionary<string, object> summary, List<Dictionary<string, object>> usbs, List<Dictionary<string, object>> daily,
                                  List<Dictionary<string, object>> attention = null)
    {
        var f = (Dictionary<string, object>)summary["figures"];
        var sb = new StringBuilder();
        sb.Append("<h2>").Append(E(p.Label)).Append("</h2>").Append(PeriodBar(p, "/dashboard"));
        sb.Append("<p class=\"muted\">As of the last sync: ").Append(E(summary["as_of"] ?? "no sync yet")).Append(" · ")
          .Append(E(summary["usbs_not_synced_today"])).Append(" active USB(s) not synced today · ")
          .Append(E(summary["pending_backup_reported"])).Append(" record(s) reported waiting for backup on the USBs. ")
          .Append("Times are the inspections' own completion times in ").Append(E(summary["timezone"])).Append(". ")
          .Append("Unique laptops are counted per period, so a month is not the sum of its days.</p>");
        if (attention != null)
        {
            sb.Append("<h3>Needs attention</h3>");
            if (attention.Count == 0) sb.Append("<p class=\"muted\">Nothing: no backups overdue, no refused uploads in 7 days, no identity holds, no low storage, no computers waiting.</p>");
            else
            {
                sb.Append("<table><tr><th>USB</th><th>Label</th><th>Reason</th><th>Detail</th></tr>");
                foreach (var a in attention)
                    sb.Append("<tr><td><a href=\"/dashboard/usbs/").Append(U((string)a["registration_id"])).Append("\">").Append(E(a["registration_id"])).Append("</a></td><td>")
                      .Append(E(a["label"])).Append("</td><td class=\"warn\">").Append(E(a["reason"])).Append("</td><td>").Append(E(a["detail"])).Append("</td></tr>");
                sb.Append("</table>");
            }
        }
        sb.Append("<div class=\"grid\">");
        foreach (var (key, label) in FigureOrder)
        {
            bool linkable = Dashboard.Figures.ContainsKey(key) || Dashboard.LaptopFigures.ContainsKey(key);
            string open = linkable ? "<a class=\"fig\" href=\"/dashboard/list?figure=" + key + "&" + PeriodQuery(p) + "\">" : "<div class=\"fig\">";
            sb.Append(open).Append("<div class=\"n\">").Append(E(f.GetValueOrDefault(key))).Append("</div><div class=\"l\">").Append(E(label)).Append("</div>").Append(linkable ? "</a>" : "</div>");
        }
        sb.Append("</div>");
        if (daily.Count > 1)
        {
            sb.Append("<h3>Per day</h3><table><tr><th>Day</th><th>Inspections</th><th>Unique laptops</th><th>Identity unverified</th></tr>");
            foreach (var d in daily) sb.Append("<tr><td>").Append(E(d["day"])).Append("</td><td>").Append(E(d["total_inspections"])).Append("</td><td>").Append(E(d["unique_laptops"])).Append("</td><td>").Append(E(d["identity_unverified"])).Append("</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("<h3>USB devices</h3>").Append(UsbTable(usbs));
        return sb.ToString();
    }

    public static string UsbTable(List<Dictionary<string, object>> usbs)
    {
        var sb = new StringBuilder("<table><tr><th>USB</th><th>Label</th><th>Status</th><th>Gen.</th><th>Last sync</th><th>Inspections</th><th>Unique laptops</th><th>Pending upload</th><th>Pending ITMS</th><th>App</th><th>Free</th></tr>");
        foreach (var u in usbs)
        {
            string status = (string)u["status"];
            string cls = status == "ACTIVE" ? (u["not_synced_today"] is true ? "warn" : "") : "bad";
            string free = u["storage_free_bytes"] is long fb && u["storage_total_bytes"] is long tb && tb > 0 ? (fb / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB of " + (tb / 1073741824.0).ToString("0", CultureInfo.InvariantCulture) : "unknown";
            sb.Append("<tr><td><a href=\"/dashboard/usbs/").Append(U((string)u["registration_id"])).Append("\">").Append(E(u["registration_id"])).Append("</a></td><td>").Append(E(u["label"]))
              .Append("</td><td class=\"").Append(cls).Append("\">").Append(E(status)).Append(u["not_synced_today"] is true && status == "ACTIVE" ? " · not synced today" : "")
              .Append("</td><td>").Append(E(u["generation"])).Append("</td><td>").Append(E(u["last_sync_at"] ?? "never")).Append("</td><td>").Append(E(u["inspections"]))
              .Append("</td><td>").Append(E(u["unique_laptops"])).Append("</td><td>").Append(E(u["pending_records"] ?? "unknown")).Append("</td><td>").Append(E(u["pending_itms"]))
              .Append("</td><td>").Append(E(u["app_version"])).Append("</td><td>").Append(E(free)).Append("</td></tr>");
        }
        return sb.Append("</table>").ToString();
    }

    public static string List(ReportPeriod p, string figure, List<Dictionary<string, object>> rows, string extraQuery)
    {
        var sb = new StringBuilder();
        string label = FigureOrder.FirstOrDefault(x => x.Key == figure).Label ?? figure;
        sb.Append("<h2>").Append(E(rows.Count)).Append(" ").Append(E(label)).Append(" · ").Append(E(p.Label)).Append("</h2>")
          .Append(PeriodBar(p, "/dashboard/list?figure=" + U(figure) + extraQuery));
        if (Dashboard.LaptopFigures.ContainsKey(figure))
        {
            sb.Append("<table><tr><th>Laptop</th><th>Identity</th><th>Inspections in period</th><th>Last inspected</th></tr>");
            foreach (var r in rows)
                sb.Append("<tr><td><a href=\"/dashboard/laptops/").Append(E(r["laptop_id"])).Append("\">").Append(E(r["manufacturer"] + " " + r["model"])).Append("</a><div class=\"muted\">").Append(E(r["serial_number"]))
                  .Append("</div></td><td>").Append(E(r["identity_method"])).Append("</td><td>").Append(E(r["inspections"])).Append("</td><td>").Append(E(r["last_inspected"])).Append("</td></tr>");
        }
        else
        {
            sb.Append("<table><tr><th>Completed (local day)</th><th>Mode</th><th>Outcome</th><th>Laptop</th><th>USB</th><th>Operator</th><th>ITMS</th></tr>");
            foreach (var r in rows)
            {
                string outcome = (string)r["outcome"];
                sb.Append("<tr><td><a href=\"/dashboard/inspections/").Append(E(r["inspection_id"])).Append("\">").Append(E(r["local_date"])).Append("</a>")
                  .Append(r["clock_suspect"] is true ? " <span class=\"warn\">clock?</span>" : "").Append("</td><td>").Append(E(r["mode"])).Append("</td><td class=\"")
                  .Append(outcome == "PASSED" ? "good" : outcome == "FAILED" ? "bad" : "warn").Append("\">").Append(E(outcome)).Append("</td><td>")
                  .Append(r["laptop_id"] == null ? "<span class=\"warn\">identity unverified</span> " : "<a href=\"/dashboard/laptops/" + E(r["laptop_id"]) + "\">")
                  .Append(E(r["manufacturer"] + " " + r["model"])).Append(r["laptop_id"] == null ? "" : "</a>").Append("<div class=\"muted\">").Append(E(r["serial_number"])).Append("</div></td><td>")
                  .Append(E(r["usb_registration_id"] ?? "unregistered")).Append("</td><td>").Append(E(r["operator_name"])).Append(" <span class=\"muted\">(").Append(E(r["department"])).Append(")</span>")
                  .Append(r["department_mismatch"] is true ? " <span class=\"warn\">mismatch</span>" : "").Append("</td><td>").Append(E(r["itms_state"])).Append("</td></tr>");
            }
        }
        return sb.Append("</table>").ToString();
    }

    public static string Laptop(Dictionary<string, object> l)
    {
        var sb = new StringBuilder();
        sb.Append("<h2>").Append(E(l["manufacturer"] + " " + l["model"])).Append("</h2><p>Serial ").Append(E(l["serial_number"])).Append(" · identity ").Append(E(l["identity_key"]))
          .Append(" (").Append(E(l["identity_method"])).Append(") · first seen ").Append(E(l["first_seen_at"])).Append(" · last seen ").Append(E(l["last_seen_at"])).Append("</p>");
        sb.Append("<table><tr><th>Local day</th><th>Mode</th><th>Outcome</th><th>USB</th><th>Operator</th><th>ITMS</th></tr>");
        foreach (var r in ((List<object>)l["inspections"]).Cast<Dictionary<string, object>>())
            sb.Append("<tr><td><a href=\"/dashboard/inspections/").Append(E(r["inspection_id"])).Append("\">").Append(E(r["local_date"])).Append("</a></td><td>").Append(E(r["mode"])).Append("</td><td>")
              .Append(E(r["outcome"])).Append("</td><td>").Append(E(r["usb_registration_id"])).Append("</td><td>").Append(E(r["operator_name"])).Append("</td><td>").Append(E(r["itms_state"])).Append("</td></tr>");
        return sb.Append("</table>").ToString();
    }

    public static string Inspection(Dictionary<string, object> insp)
    {
        var sb = new StringBuilder();
        sb.Append("<h2>Inspection ").Append(E(insp["inspection_id"])).Append("</h2>");
        foreach (var r in ((List<object>)insp["revisions"]).Cast<Dictionary<string, object>>())
        {
            var d = (Dictionary<string, object>)r["delivery"];
            var itms = (Dictionary<string, object>)d["itms"];
            sb.Append("<h3>Revision ").Append(E(r["revision"])).Append(r["is_latest"] is true ? " (current)" : " (superseded)").Append("</h3>");
            sb.Append("<table><tr><th>Laptop</th><td>").Append(E(r["manufacturer"] + " " + r["model"] + " · " + r["serial_number"])).Append(r["laptop_id"] == null ? " · <span class=\"warn\">identity unverified</span>" : "").Append("</td></tr>")
              .Append("<tr><th>Mode · outcome</th><td>").Append(E(r["mode"] + " · " + r["outcome"])).Append("</td></tr>")
              .Append("<tr><th>Work</th><td>").Append(E((r.GetValueOrDefault("work_category") as string) switch { "GENERAL" => "General Testing", "DEPARTMENTAL" => "Departmental Work · " + r["department"], _ => r["department"] })).Append("</td></tr>")
              .Append("<tr><th>Performed by</th><td>").Append(E(r["operator_name"] + " (" + r.GetValueOrDefault("operator_employee_id") + ")"))
              .Append(string.IsNullOrEmpty(r.GetValueOrDefault("operator_employee_ref") as string) ? "" : " · <a href=\"/dashboard/employees/" + Uri.EscapeDataString((string)r["operator_employee_ref"]) + "/history\">history</a>")
              .Append("<br><span class=\"muted\">registered in ").Append(E(string.IsNullOrEmpty(r.GetValueOrDefault("performer_department") as string) ? "—" : r["performer_department"])).Append(" when sealed; chosen at Finish</span>")
              .Append(r["department_mismatch"] is true ? " <span class=\"warn\">cross-department work" + (r.GetValueOrDefault("department_override") is true ? ", acknowledged (Proceed Anyway)" : "") + "</span>" : "").Append("</td></tr>")
              .Append("<tr><th>Started · completed</th><td>").Append(E(r["started_at"] + " · " + r["completed_at"])).Append(r["clock_suspect"] is true ? " <span class=\"warn\">laptop clock looks wrong</span>" : "").Append("</td></tr>")
              .Append("<tr><th>USB</th><td>").Append(E(r["usb_registration_id"] ?? "unregistered")).Append("</td></tr>")
              .Append("<tr><th>1 Saved on USB</th><td>").Append(E(d["saved_on_usb"])).Append("</td></tr>")
              .Append("<tr><th>2 Backed up to bbtech Inspection Hub</th><td>").Append(E(d["backup"] + " · receipt " + r["receipt_id"] + " · stored " + r["received_at"])).Append("</td></tr>")
              .Append("<tr><th>3 Submitted to ITMS</th><td>").Append(E(itms["state"] + " · queue " + itms["queue_state"] + " · attempts " + itms["attempts"])).Append(itms["last_error"] == null ? "" : " · <span class=\"bad\">" + E(itms["last_error"]) + "</span>").Append("</td></tr>")
              .Append("<tr><th>4 Accepted by ITMS system</th><td>").Append(itms["system_accepted"] is true ? E("yes · request " + itms["request_no"] + " · item " + itms["item_id"] + " · via " + itms["path"]) : "<span class=\"muted\">not proved</span>").Append("</td></tr>")
              .Append("<tr><th>5 Approved by ITMS reviewer</th><td>").Append(itms["reviewer_decided"] is true ? E(itms["state"]) : "<span class=\"muted\">awaiting review</span>").Append("</td></tr>")
              .Append("<tr><th>QR · JSON</th><td>").Append(E(d["qr_generated"] + " QR · " + d["json_exported"] + " JSON export(s)")).Append("</td></tr>")
              .Append("<tr><th>SHA-256</th><td><code>").Append(E(r["sha256"])).Append("</code></td></tr></table>");
            sb.Append("<h4>Tests</h4><table><tr><th>Test</th><th>Status</th><th>Mandatory</th></tr>");
            foreach (var t in ((List<object>)r["tests"]).Cast<Dictionary<string, object>>())
                sb.Append("<tr><td>").Append(E(t["name"])).Append("</td><td>").Append(E(t["status"])).Append("</td><td>").Append(E(t["mandatory"])).Append("</td></tr>");
            sb.Append("</table><h4>Sealed record</h4><pre>").Append(E(PrettyJson((string)r["record_json"]))).Append("</pre>");
        }
        return sb.ToString();
    }

    private static string PrettyJson(string json)
    {
        try { return System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(json).RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); }
        catch (System.Text.Json.JsonException) { return json; }
    }
}
