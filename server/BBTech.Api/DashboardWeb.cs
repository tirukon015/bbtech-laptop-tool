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
    private const string ItemKey = "bbtech.dashboard.user";
    public const string Generic = "Sign-in failed. Check your email or user ID and your password. After 5 wrong passwords, sign-in pauses for 15 minutes.";
    public const string Locked = "Too many failed attempts. Try again in 15 minutes.";
    /// <summary>Hashing is slow on purpose; this keeps a burst of sign-ins from taking every processor core.</summary>
    private static readonly SemaphoreSlim Hashing = new(4);

    private static async Task<string> HashAsync(string password, byte[] salt, int iterations)
    {
        await Hashing.WaitAsync();
        try { return await Task.Run(() => Hash(password, salt, iterations)); } finally { Hashing.Release(); }
    }

    public static string Hash(string password, byte[] salt, int iterations) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32)).ToLowerInvariant();

    /// <summary>Password rule: at least 12 characters. Returns the problem, or null.</summary>
    public static string PasswordProblem(string password) =>
        string.IsNullOrEmpty(password) || password.Length < 12 ? "The password must have at least 12 characters." :
        password.Length > 200 ? "The password is too long." :
        password.Distinct().Count() < 5 ? "The password is too easy to guess. Use more different characters." : null;

    public static async Task SetPasswordAsync(NpgsqlConnection conn, string userId, string password, string by)
    {
        string problem = PasswordProblem(password);
        if (problem != null) throw new ArgumentException(problem);
        var user = await ServerUser.LoadAsync(conn, userId);
        if (user == null || !user.Active || !user.MaySignIn) throw new InvalidOperationException("Only an active person whose role has Hub access can sign in to the dashboard.");
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO dashboard_credentials (user_id, password_hash, salt, iterations) VALUES (@u, @h, @s, @n)
              ON CONFLICT (user_id) DO UPDATE SET password_hash = EXCLUDED.password_hash, salt = EXCLUDED.salt, iterations = EXCLUDED.iterations,
                  failed_count = 0, locked_until = NULL, updated_at = now()",
            ("u", userId), ("h", Hash(password, salt, Iterations)), ("s", Convert.ToBase64String(salt)), ("n", Iterations));
        await Sql.ExecAsync(conn, null, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u", ("u", userId));
        // Links sent before this password was chosen (perhaps to a wrong address) must not be able to replace it.
        await Sql.ExecAsync(conn, null, "UPDATE auth_tokens SET used_at = now() WHERE user_id = @u AND purpose IN ('RESET_PASSWORD', 'INVITE') AND used_at IS NULL", ("u", userId));
        await ServerAudit.WriteAsync(conn, null, by, by, "DASHBOARD_PASSWORD_SET", userId, "", "", "", null);
    }

    /// <summary>Checks a password and opens a session. Returns the session token, or null with a reason.</summary>
    public static async Task<(string Token, string Problem)> SignInAsync(NpgsqlConnection conn, string userId, string password)
    {
        var (user, problem) = await CheckPasswordAsync(conn, userId, password);
        return user == null ? (null, problem) : ((await HubAccounts.OpenSessionAsync(conn, user, "password", null, TimeSpan.FromHours(8), null)).Token, null);
    }

    /// <summary>The administrator this user ID and password belong to, or null with a reason that does not say which part was wrong.</summary>
    public static async Task<(ServerUser User, string Problem)> CheckPasswordAsync(NpgsqlConnection conn, string userId, string password)
    {
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 254 || string.IsNullOrEmpty(password) || password.Length > 200) return (null, Generic);
        var rows = await Sql.RowsAsync(conn, null, "SELECT password_hash, salt, iterations, failed_count, locked_until > now() AS locked FROM dashboard_credentials WHERE user_id = @u", ("u", userId.Trim()));
        var user = await HubAccounts.AllowedAsync(conn, userId.Trim());
        if (rows.Count == 0 || user == null)
        {
            await HashAsync(password, new byte[16], Iterations); // same work either way, so timing does not reveal which ids exist
            await ServerAudit.WriteAsync(conn, null, userId, "unknown", "DASHBOARD_SIGNIN_FAILED", "dashboard", "", "", "unknown or not allowed", null);
            return (null, Generic);
        }
        var r = rows[0];
        // The attempt is counted BEFORE the password is checked, in one statement: however many attempts arrive at the
        // same moment, only MaxFailures of them get as far as a check. A correct password clears the count below.
        bool counted = await Sql.ScalarAsync(conn, null,
            @"UPDATE dashboard_credentials SET failed_count = CASE WHEN locked_until IS NOT NULL THEN 1 ELSE failed_count + 1 END,   -- a finished pause starts a new count
                     locked_until = CASE WHEN locked_until IS NULL AND failed_count + 1 >= @max THEN now() + @lock END
              WHERE user_id = @u AND (locked_until IS NULL OR locked_until <= now()) RETURNING 1", ("max", MaxFailures), ("lock", Lockout), ("u", user.UserId)) != null;
        if (!counted) { await HashAsync(password, new byte[16], Iterations); return (null, Locked); }
        string expected = (string)r["password_hash"];
        string actual = await HashAsync(password, Convert.FromBase64String((string)r["salt"]), (int)(long)r["iterations"]);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)))
        {
            await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "DASHBOARD_SIGNIN_FAILED", "dashboard", "", "", "wrong password", null);
            return (null, Generic);
        }
        await Sql.ExecAsync(conn, null, "UPDATE dashboard_credentials SET failed_count = 0, locked_until = NULL WHERE user_id = @u", ("u", user.UserId));
        if ((long)r["iterations"] < Iterations)
        {
            // Upgrade the stored hash to the current work factor while the password is known (new salt too).
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            await Sql.ExecAsync(conn, null, "UPDATE dashboard_credentials SET password_hash = @h, salt = @s, iterations = @n WHERE user_id = @u",
                ("h", Hash(password, salt, Iterations)), ("s", Convert.ToBase64String(salt)), ("n", Iterations), ("u", user.UserId));
        }
        return (user, null);
    }

    /// <summary>
    /// Forms only a Super Admin may send, checked on the server whatever the page showed: stored credentials (Wi-Fi,
    /// keys for other systems), who may sign in, which program versions USBs take, and Hub-wide settings. Integrations
    /// and where laptops are sent are checked in their own store (IntegrationStore.MayManage).
    /// </summary>
    public static bool SuperAdminOnly(PathString path)
    {
        string p = (path.Value ?? "").TrimEnd('/');
        if (!p.StartsWith("/dashboard/", StringComparison.Ordinal)) return false;
        p = p.Substring("/dashboard".Length);
        // 2.12.0: activating a USB, its ITMS website, its status and its credential decide what may reach ITMS: Super Admin only.
        if (p == "/usbs" || p.StartsWith("/usbs/", StringComparison.Ordinal) && (p.EndsWith("/itms", StringComparison.Ordinal) || p.EndsWith("/status", StringComparison.Ordinal)
            || p.EndsWith("/revoke", StringComparison.Ordinal) || p.EndsWith("/enrollment", StringComparison.Ordinal) || p.EndsWith("/accept-identity", StringComparison.Ordinal)
            // 2.15.0: bulk actions, editing a registration and settling a duplicate change the same things.
            || p == "/usbs/bulk" || p.EndsWith("/edit", StringComparison.Ordinal) || p.EndsWith("/not-duplicate", StringComparison.Ordinal))) return true;
        // 2.15.0: asking ITMS on demand (lifecycle counts, one submission) uses a stored API key: Super Admin only.
        // 2.15.0: Laptop Traceability. Every change there (asking ITMS, linking, a resolution, sending a reference, held records, backfill) is a POST under /trace/.
        if (p.StartsWith("/trace/", StringComparison.Ordinal)) return true;
        if (p == "/lifecycle/refresh" || p.StartsWith("/itms/", StringComparison.Ordinal) && p.EndsWith("/retry", StringComparison.Ordinal)) return true;
        return p is "/wifi" or "/settings" or "/connections" || p.StartsWith("/connections/", StringComparison.Ordinal) || p.StartsWith("/connect/", StringComparison.Ordinal)
            || p.StartsWith("/api/", StringComparison.Ordinal) || p.StartsWith("/signin-settings/", StringComparison.Ordinal)
            || p.StartsWith("/accounts/", StringComparison.Ordinal) || p.StartsWith("/updates/", StringComparison.Ordinal)
            || p.StartsWith("/access/", StringComparison.Ordinal); // 2.17.0: what each role may do
    }

    /// <summary>A session nobody has used for this long is over, whatever its remaining lifetime: an unattended, forgotten browser signs itself out.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(2);

    public static async Task<ServerUser> CurrentAsync(HttpContext ctx, Database db)
    {
        if (ctx.Items[ItemKey] is ServerUser cached) return cached;
        string token = ctx.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        await using var conn = await db.OpenAsync();
        // "Last active" is kept to the minute: a page view reads the session, and writes it at most once a minute.
        string hash = Database.Sha256Hex(token);
        var session = (await Sql.RowsAsync(conn, null,
            "SELECT user_id, last_seen_at < now() - interval '1 minute' AS stale FROM dashboard_sessions WHERE token_hash = @h AND NOT revoked AND expires_at > now() AND last_seen_at > now() - @idle",
            ("h", hash), ("idle", IdleLimit))).FirstOrDefault();
        string userId = session?["user_id"] as string;
        if (userId == null) return null;
        if (session["stale"] is true) await Sql.ExecAsync(conn, null, "UPDATE dashboard_sessions SET last_seen_at = now() WHERE token_hash = @h", ("h", hash));
        var user = await HubAccounts.AllowedAsync(conn, userId);
        if (user == null) return null;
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
        ctx.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/dashboard" });
    }

    public static CookieOptions CookieOptions(HttpContext ctx) => new()
    {
        HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/dashboard", MaxAge = ctx.RequestServices.GetRequiredService<AuthOptions>().Session,
        // Secure everywhere except plain HTTP on this machine (development).
        Secure = ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)
                 || !(ctx.Connection.RemoteIpAddress == null || IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress)),
    };
}

/// <summary>Server-rendered, read-only dashboard pages. No scripts; every value is HTML-encoded.</summary>
public static partial class DashboardPages
{
    private static string E(object v) => WebUtility.HtmlEncode(v switch { null => "", bool b => b ? "yes" : "no", _ => HubText.Times(Convert.ToString(v, CultureInfo.InvariantCulture)) });
    private static string U(string v) => Uri.EscapeDataString(v ?? "");

    /// <summary>The configured public address (Hub:PublicBaseUrl), shown in the footer. Set once at startup.</summary>
    public static string PublicBaseUrl { get; set; } = "";

    private static string Version => typeof(DashboardPages).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>
    /// Navigation: seven sections in the sidebar. Each section's pages are tabs under the page heading, so every
    /// earlier page keeps its address and stays one click from the sidebar. Icon names are in HubIcons.
    /// </summary>
    public sealed record NavTab(string Href, string Label, string Lead = "", string Group = "");
    public sealed record NavSection(string Href, string Label, string Icon, NavTab[] Tabs, string[] Owns);

    // 2.15.0: the owner's list of the sidebar, in the owner's order: Overview, Laptop Traceability, Laptop Lifecycle, Employee Activity,
    // USB Management, Submissions, ITMS API Connections, Activity History, System Settings. Every earlier page keeps its address
    // and its authorization; it is a tab under the nearest of the nine:
    //   Laptop Inspections (inspection history, laptop status, laptops in period, hardware history, returns) -> Laptop Traceability
    //   Workflow & QC (QC approvals, E-commerce Final QC, change approvals)                                 -> Laptop Lifecycle
    //   Workflow & QC > General Testing (which tests every USB offers)                                      -> System Settings
    //   Employees & Performance (performance, employees, departments) and Reports (reports, analytics)      -> Employee Activity
    public static readonly NavSection[] Sections =
    {
        new("/dashboard", "Overview", "overview", new[] { new NavTab("/dashboard", "Overview") }, Array.Empty<string>()),
        new("/dashboard/trace", "Laptop Traceability", "laptops", new[]
        {
            new NavTab("/dashboard/trace", "Find a laptop"),
            new NavTab("/dashboard/inspections", "Inspection history", "Every inspection the Hub has received, with who performed it and the result. Corrections are kept as revisions."),
            new NavTab("/dashboard/work", "Laptop status"),
            new NavTab("/dashboard/list?figure=unique_laptops", "Laptops in period", "Laptops inspected in the chosen period."),
            new NavTab("/dashboard/hardware", "Hardware history", "What is inside each laptop, and what changed since it was first scanned."),
            new NavTab("/dashboard/returns", "Returns", "Laptops that came back: original hardware, hardware now, and what staff found."),
            new NavTab("/dashboard/trace/held", "Held records"),
            new NavTab("/dashboard/trace/backfill", "Backfill"),
        }, new[] { "/dashboard/laptops", "/dashboard/trace" }),
        new("/dashboard/lifecycle", "Laptop Lifecycle", "sync", new[]
        {
            new NavTab("/dashboard/lifecycle", "Laptop Lifecycle"),
            new NavTab("/dashboard/qc-approvals", "QC approvals"),
            new NavTab("/dashboard/final-qc", "E-commerce Final QC"),
            new NavTab("/dashboard/changes", "Change approvals"),
        }, Array.Empty<string>()),
        new("/dashboard/employee-activity", "Employee Activity", "employees", new[]
        {
            new NavTab("/dashboard/employee-activity", "Activity"),
            new NavTab("/dashboard/performance", "Performance", "Inspections per employee in the chosen period: latest revision of each inspection, attributed by employee reference."),
            new NavTab("/dashboard/employees", "Employees"),
            new NavTab("/dashboard/departments", "Departments"),
            new NavTab("/dashboard/reports", "Reports", "Every figure for a period, the analytics tables and the exports."),
            new NavTab("/dashboard/analytics", "Testing analytics", "Test results by period, department and laptop model."),
        }, new[] { "/dashboard/list" }),
        new("/dashboard/usbs", "USB Management", "usbs", new[]
        {
            new NavTab("/dashboard/usbs", "USB devices", "USBs are shared: any active employee may use any active USB. Each inspection records who performed it."),
            new NavTab("/dashboard/usb-groups", "Groups", "Named sets of USBs, for finding and sorting them."),
            new NavTab("/dashboard/activations", "Computers", "Computers on which a USB has been used, and their approval."),
            new NavTab("/dashboard/sync", "Sync & backup", "When each USB last synchronised and whether its inspections are backed up."),
            new NavTab("/dashboard/recovery", "Storage & recovery", "Free space on each USB, records kept on the stick, and recoveries."),
        }, Array.Empty<string>()),
        new("/dashboard/itms", "Submissions", "itms", new[] { new NavTab("/dashboard/itms", "Submissions") }, Array.Empty<string>()),
        new("/dashboard/connect", "ITMS API Connections", "keys", new[] { new NavTab("/dashboard/connect", "ITMS API Connections") }, Array.Empty<string>()),
        new("/dashboard/downloads", "Downloads", "updates", new[] { new NavTab("/dashboard/downloads", "Downloads") }, Array.Empty<string>()),
        new("/dashboard/audit", "Activity History", "audit", new[] { new NavTab("/dashboard/audit", "Activity History", "Every administrative change and refused request.") }, Array.Empty<string>()),
        new("/dashboard/settings", "System Settings", "settings", new[]
        {
            new NavTab("/dashboard/settings", "Settings", "Hub-wide policies: offline allowance, computer approval, retention, reporting time zone.", "Configuration"),
            new NavTab("/dashboard/config", "Remote configuration", "Settings sent to USBs at their next sync.", "Configuration"),
            new NavTab("/dashboard/general-testing", "General Testing", "The tests offered under General Testing on every USB, and which are mandatory.", "Configuration"),
            new NavTab("/dashboard/wifi", "Wi-Fi", "BBTECH Wi-Fi networks sent to registered USBs (passwords stored encrypted).", "Configuration"),
            new NavTab("/dashboard/updates", "Updates", "Desktop versions USBs may update to, each checked by SHA-256.", "Configuration"),
            new NavTab("/dashboard/backups", "Server backups", "Nightly backups of the Hub database on the server.", "Operations"),
            new NavTab("/dashboard/health", "System health", "", "Operations"),
            new NavTab("/dashboard/connections", "Read access keys", "Keys that let ITMS and other BBTech systems read hardware history from this Hub.", "Access"),
            new NavTab("/dashboard/access", "Roles & access", "What each role may do after signing in. A role with nothing ticked cannot sign in.", "Access"),
            new NavTab("/dashboard/accounts", "Sign-in accounts", "People whose role may sign in to the Hub. Roles are not changed here.", "Access"),
            new NavTab("/dashboard/signin-settings", "Sign-in & email", "Whether Google sign-in and email are set up on this server, and what was sent.", "Access"),
            new NavTab("/dashboard/account", "My account", "Your email address, password, Google sign-in and signed-in devices.", "Access"),
        }, Array.Empty<string>()),
        new("/dashboard/support", "Help & Support", "help", new[]
        {
            new NavTab("/dashboard/support", "My reports"),
            new NavTab("/dashboard/support/new", "New report"),
            new NavTab("/dashboard/support/all", "All reports"),
        }, Array.Empty<string>()),
    };

    /// <summary>A tab is current for its own address and for the detail pages under it (for example a USB's own page).</summary>
    private static bool IsCurrent(string href)
    {
        string path = CurrentPath.Split('?')[0];
        return href.Contains('?') ? CurrentPath.StartsWith(href, StringComparison.Ordinal) : path == href || (href != "/dashboard" && path.StartsWith(href + "/", StringComparison.Ordinal));
    }

    private static (NavSection Section, NavTab Tab) Where()
    {
        foreach (var s in Sections)
            foreach (var t in s.Tabs)
                if (t.Href.Contains('?') && IsCurrent(t.Href)) return (s, t);
        // The longest address that fits: /dashboard/support/new is the "New report" tab, not a page under "My reports".
        (NavSection Section, NavTab Tab) best = (null, null);
        foreach (var s in Sections)
            foreach (var t in s.Tabs)
                if (!t.Href.Contains('?') && IsCurrent(t.Href) && (best.Tab == null || t.Href.Length > best.Tab.Href.Length)) best = (s, t);
        if (best.Tab != null) return best;
        string path = CurrentPath.Split('?')[0];
        var owner = Sections.FirstOrDefault(s => s.Owns.Any(o => path == o || path.StartsWith(o + "/", StringComparison.Ordinal)));
        return (owner, null);
    }

    /// <summary>Live figures for the sidebar and the top bar, read once per page (see NavFacts.LoadAsync). Null on pages without them.</summary>
    public static NavFacts Facts { get => FactsLocal.Value; set => FactsLocal.Value = value; }
    private static readonly AsyncLocal<NavFacts> FactsLocal = new();

    private static string GroupOf(NavSection s) => s.Href switch
    {
        "/dashboard" => "Overview", "/dashboard/settings" or "/dashboard/audit" or "/dashboard/support" => "System", _ => "Operations",
    };

    /// <summary>A count beside a section, only when something there is waiting for someone.</summary>
    private static string CountOf(NavSection s)
    {
        var f = Facts;
        if (f == null) return "";
        var (n, bad, what) = s.Href switch
        {
            "/dashboard/trace" => (f.FailedToday, true, "inspections failed today"),
            "/dashboard/usbs" => (f.UsbAttention, false, "need attention"),
            "/dashboard/lifecycle" => (f.ChangesPending, false, "changes waiting for approval"),
            _ => (0L, false, ""),
        };
        return n <= 0 ? "" : "<span class=\"count" + (bad ? " b" : "") + "\" title=\"" + n + " " + what + "\">" + (n > 99 ? "99+" : n.ToString(CultureInfo.InvariantCulture)) + "<span class=\"vh\"> " + what + "</span></span>";
    }

    /// <summary>2.18.0: the Help &amp; Support link says which page the person was on, so a report can name it. No request, no read.</summary>
    private static string SupportFrom(NavSection s)
    {
        if (s.Href != "/dashboard/support") return "";
        string path = CurrentPath.Split('?')[0];
        return path.StartsWith("/dashboard/support", StringComparison.Ordinal) || Support.CleanPath(path) == null ? "" : "?at=" + U(path);
    }

    private static string NavHtml()
    {
        var (current, tab) = Where();
        var sb = new StringBuilder("<nav class=\"main\" aria-label=\"Hub sections\">");
        string group = null;
        foreach (var s in Sections)
        {
            string g = GroupOf(s);
            if (g != group) { if (group != null) sb.Append("</div>"); sb.Append("<div class=\"group\"><span class=\"gl\">").Append(g).Append("</span>"); group = g; }
            bool on = s == current, exact = on && s.Tabs.Length == 1 && tab != null;
            sb.Append("<a class=\"item").Append(on ? " on\" aria-current=\"" + (exact ? "page" : "true") : "").Append("\" href=\"").Append(E(s.Href + SupportFrom(s))).Append("\" title=\"").Append(E(s.Label)).Append("\">")
              .Append(HubIcons.Svg(s.Icon)).Append("<span class=\"label\">").Append(E(s.Label)).Append("</span>").Append(CountOf(s)).Append("</a>");
        }
        return sb.Append("</div></nav>").ToString();
    }

    /// <summary>Today's inspections at the foot of the sidebar: passed, failed and unfinished as one bar.</summary>
    private static string SideStat()
    {
        var f = Facts;
        if (f == null) return "";
        long other = Math.Max(0, f.Today - f.PassedToday - f.FailedToday);
        return "<a class=\"sidestat\" href=\"/dashboard/list?figure=total_inspections&amp;period=today\" title=\"Today's inspections\"><b>" + f.Today + "</b> inspection" + (f.Today == 1 ? "" : "s") + " today<span class=\"r\">" + f.FailedToday + " failed</span>" +
               "<svg class=\"bar\" viewBox=\"0 0 100 4\" preserveAspectRatio=\"none\" width=\"100%\" height=\"4\" aria-hidden=\"true\">" + Bar(f.Today, f.PassedToday, f.FailedToday, other) + "</svg>" +
               f.ActiveUsbs + " active USB" + (f.ActiveUsbs == 1 ? "" : "s") + " · " + f.SyncedToday + " synced today</a>";
    }

    // Drawn as an SVG because the page's content security policy allows no inline styles.
    private static string Bar(long total, long passed, long failed, long other)
    {
        if (total <= 0) return "<rect width=\"100\" height=\"4\" rx=\"2\" fill=\"#ffffff1a\"/>";
        var sb = new StringBuilder(); double x = 0;
        foreach (var (n, colour) in new[] { (passed, "#2f9a5a"), (failed, "#d9533f"), (other, "#d99a1e") })
        {
            if (n <= 0) continue;
            double w = 100.0 * n / total;
            sb.Append("<rect x=\"").Append(x.ToString("0.##", CultureInfo.InvariantCulture)).Append("\" width=\"").Append(w.ToString("0.##", CultureInfo.InvariantCulture)).Append("\" height=\"4\" fill=\"").Append(colour).Append("\"/>");
            x += w;
        }
        return sb.ToString();
    }

    /// <summary>
    /// The page head (breadcrumb, title, short description), then the section's pages: tabs for most sections, a list
    /// beside the page for System Settings, whose pages come in groups.
    /// </summary>
    private static string Decorate(string body)
    {
        var (section, page) = Where();
        if (section == null) return body;
        string crumb = "<div class=\"crumb\">" + E(section.Label) + (page == null || section.Tabs.Length == 1 ? "" : " › " + E(page.Label)) + "</div>";
        bool grouped = section.Tabs.Any(t => t.Group.Length > 0);
        string tabs = "";
        if (section.Tabs.Length > 1)
        {
            var sb = new StringBuilder("<nav class=\"" + (grouped ? "subnav" : "tabs") + "\" aria-label=\"" + E(section.Label) + "\">");
            string group = null;
            foreach (var t in section.Tabs)
            {
                if (t.Group != group && t.Group.Length > 0) sb.Append("<span class=\"tgl\">").Append(E(t.Group)).Append("</span>");
                group = t.Group;
                string href = t.Href == "/dashboard/support/new" && SupportPages.AtOf(CurrentPath) is { } at ? t.Href + "?at=" + U(at) : t.Href;
                sb.Append("<a href=\"").Append(E(href)).Append("\"").Append(t == page ? " class=\"on\" aria-current=\"page\"" : "").Append(">").Append(E(t.Label)).Append("</a>");
            }
            tabs = sb.Append("</nav>").ToString();
        }
        // The head is the page's own first heading with its description; a page that starts with something else keeps its own layout.
        string head = "", rest = body;
        if (body.StartsWith("<h2", StringComparison.Ordinal))
        {
            int h = body.IndexOf("</h2>", StringComparison.Ordinal) + 5;
            bool exact = page != null && (page.Href.Contains('?') || CurrentPath.Split('?')[0] == page.Href);   // a detail page under the tab has its own heading
            string lead = "";
            if (body.AsSpan(h).StartsWith("<p class=\"lead\">"))
            {
                int e = body.IndexOf("</p>", h, StringComparison.Ordinal) + 4;
                lead = body.Substring(h, e - h); rest = body.Substring(e);
            }
            else
            {
                rest = body.Substring(h);
                if (exact && !string.IsNullOrEmpty(page.Lead) && !rest.AsSpan(0, Math.Min(500, rest.Length)).Contains("class=\"lead\"", StringComparison.Ordinal)) lead = "<p class=\"lead\">" + E(page.Lead) + "</p>";
            }
            head = "<header class=\"head\"><div>" + crumb + body.Substring(0, h) + lead + "</div></header>";
        }
        else head = crumb;
        return grouped ? head + "<div class=\"split\">" + tabs + "<div class=\"splitmain\">" + rest + "</div></div>" : head + tabs + rest;
    }

    /// <summary>Light, Dark or System, from the administrator's theme cookie (set by /dashboard/theme; no scripts).</summary>
    private static readonly AsyncLocal<string> ThemeLocal = new();
    public const string ThemeCookie = "bbtech_theme";
    public static string Theme { get => ThemeLocal.Value ?? "system"; set => ThemeLocal.Value = value is "light" or "dark" ? value : "system"; }
    public static string CurrentPath { get => PathLocal.Value ?? "/dashboard"; set => PathLocal.Value = value; }
    private static readonly AsyncLocal<string> PathLocal = new();

    /// <summary>Whether the sidebar shows icons only, from the bbtech_nav cookie.</summary>
    private static readonly AsyncLocal<bool> MiniLocal = new();
    public const string NavCookie = "bbtech_nav";
    public static bool MiniNav { get => MiniLocal.Value; set => MiniLocal.Value = value; }

    private static string ThemeLinks() =>
        "<div class=\"theme\" role=\"group\" aria-label=\"Colour theme\">" + string.Concat(new[] { ("light", "Light", "sun"), ("dark", "Dark", "moon"), ("system", "Auto", "system") }.Select(t =>
            "<a class=\"" + (Theme == t.Item1 ? "on\" aria-current=\"true" : "") + "\" title=\"" + (t.Item1 == "system" ? "Follow this device" : t.Item2 + " theme") + "\" href=\"/dashboard/theme?mode=" + t.Item1 + "&back=" + U(CurrentPath) + "\">" + HubIcons.Svg(t.Item3, 16) + "<span class=\"vh\">" + t.Item2 + "</span></a>")) + "</div>";

    private static string NavSwitch(string mode, string cls, string label) =>
        "<a class=\"iconbtn navsw " + cls + "\" title=\"" + label + "\" href=\"/dashboard/nav?mode=" + mode + "&back=" + U(CurrentPath) + "\">" + HubIcons.Svg(cls) + "<span class=\"vh\">" + label + "</span></a>";

    internal static string Initials(string name)
    {
        var parts = (name ?? "").Split(new[] { ' ', '.', '-', '_', '@' }, StringSplitOptions.RemoveEmptyEntries).Where(x => char.IsLetterOrDigit(x[0])).ToArray();
        return parts.Length == 0 ? "?" : (parts.Length == 1 ? parts[0].Substring(0, Math.Min(2, parts[0].Length)) : parts[0].Substring(0, 1) + parts[^1].Substring(0, 1)).ToUpperInvariant();
    }

    /// <summary>Search, the USBs' sync state, the colour theme and the tasks people start most often.</summary>
    private static string TopBar()
    {
        var f = Facts;
        string sync = f == null ? "" : "<a class=\"chip\" href=\"/dashboard/sync\" title=\"Sync &amp; backup\"><span class=\"dot " + (f.ActiveUsbs == 0 ? "" : f.SyncedToday >= f.ActiveUsbs ? "g" : f.SyncedToday == 0 ? "w" : "w") + "\"></span>" +
            f.SyncedToday + " of " + f.ActiveUsbs + " USBs synced today</a>";
        return "<div class=\"topbar\"><label class=\"menubtn\" for=\"menu\">" + HubIcons.Svg("menu", 16) + "Menu</label>" +
               "<form class=\"topsearch\" method=\"get\" action=\"/dashboard/find\" role=\"search\">" + HubIcons.Svg("search", 16) +
               "<input type=\"search\" name=\"q\" aria-label=\"Find a laptop or inspection\" placeholder=\"Search serial number, employee or USB\"><button>Search</button></form>" +
               "<span class=\"grow\"></span>" + sync + ThemeLinks() +
               "<details class=\"menu\"><summary class=\"btn\">" + HubIcons.Svg("plus", 16) + "New</summary><div>" +
               "<a href=\"/dashboard/usbs#activate\">" + HubIcons.Svg("usbs", 16) + "Activate a USB</a>" +
               "<a href=\"/dashboard/employees#add\">" + HubIcons.Svg("employees", 16) + "Add an employee</a>" +
               "<a href=\"/dashboard/returns\">" + HubIcons.Svg("returns", 16) + "Record a return</a>" +
               "<a href=\"/dashboard/connect/new\">" + HubIcons.Svg("keys", 16) + "Add an API connection</a>" +
               "<a href=\"/dashboard/reports\">" + HubIcons.Svg("updates", 16) + "Export a report</a></div></details></div>";
    }

    public static IResult Page(string title, string body, ServerUser user = null, int status = 200)
    {
        string name = InspectionHub.Name;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\" data-theme=\"").Append(Theme).Append("\" data-nav=\"").Append(MiniNav ? "mini" : "full").Append("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<meta name=\"application-name\" content=\"").Append(E(name)).Append("\">");
        sb.Append("<meta name=\"description\" content=\"").Append(E(InspectionHub.Description)).Append("\">");
        sb.Append("<meta name=\"robots\" content=\"noindex, nofollow\">");
        sb.Append("<title>").Append(E(title)).Append(" · ").Append(E(name)).Append("</title><link rel=\"icon\" href=\"").Append(HubAssets.Url("bbtech-logo.webp")).Append("\"><link rel=\"stylesheet\" href=\"").Append(HubAssets.Url("hub.css")).Append("\"></head><body>");
        if (user == null)
            sb.Append("<main class=\"plain\" id=\"main\"><b class=\"brand\">").Append(E(name)).Append("</b>").Append(body).Append("</main>");
        else
            sb.Append("<a class=\"skip\" href=\"#main\">Skip to the page</a><input type=\"checkbox\" id=\"menu\" class=\"vh\" aria-label=\"Show the menu\">")
              .Append("<aside class=\"side\"><div class=\"sidehead\"><img src=\"").Append(HubAssets.Url("bbtech-logo.webp")).Append("\" alt=\"\" width=\"38\" height=\"38\"><b class=\"brand\">bbtech<small>Inspection Hub</small></b>")
              .Append(NavSwitch("mini", "collapse", "Collapse menu")).Append(NavSwitch("full", "expand", "Expand menu")).Append("</div>").Append(NavHtml()).Append(SideStat())
              .Append("<div class=\"sidefoot\"><a class=\"acct\" href=\"/dashboard/account\" title=\"My account: ").Append(E(user.Name)).Append("\"><span class=\"avatar\" aria-hidden=\"true\">").Append(E(Initials(user.Name))).Append("</span><span><span class=\"who\">").Append(E(user.Name)).Append("</span><small>").Append(E(user.Role)).Append("</small></span></a>")
              .Append("<form method=\"post\" action=\"/dashboard/logout\"><button type=\"submit\" class=\"iconbtn\" title=\"Sign out\">").Append(HubIcons.Svg("signout")).Append("<span class=\"vh\">Sign out</span></button></form>")
              .Append("</div></aside><label class=\"shade\" for=\"menu\" aria-hidden=\"true\"></label>")
              .Append("<div class=\"page\">").Append(TopBar()).Append("<main id=\"main\">").Append(Decorate(body)).Append("</main><footer>").Append(E(name)).Append(" ").Append(E(Version)).Append(" · times in ").Append(E(HubText.Zone)).Append("</footer></div>")
              .Append("<script src=\"").Append(HubAssets.Url("hub.js")).Append("\" defer></script>");
        string html = sb.Append("</body></html>").ToString();
        if (user != null && !IntegrationStore.MayManage(user)) html = SuperAdminLinks.Replace(WithoutApiConnections(html), "");
        if (user != null && !user.MayHub(HubAccess.Manage)) html = ForRole(html, user);
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    // 2.17.0: Roles & access is the Super Admin's page: nobody else is shown a link to it.
    private static readonly System.Text.RegularExpressions.Regex SuperAdminLinks = new(
        "<a [^>]*href=\"/dashboard/access\"[^>]*>.*?</a>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex MainNav = new(
        "<nav class=\"main\".*?</nav>(?:<a class=\"sidestat\".*?</a>)?",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex TopBarTools = new(
        "<form class=\"topsearch\".*?</form>|<a class=\"chip\" href=\"/dashboard/sync\".*?</a>|<details class=\"menu\">.*?</details>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex NewMenu = new(
        "<details class=\"menu\">.*?</details>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex AllReportsLink = new(
        "<a href=\"/dashboard/support/all\"[^>]*>.*?</a>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex DownloadsItem = new(
        "<a class=\"item[^\"]*\"[^>]*href=\"/dashboard/downloads\"[^>]*>.*?</a>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The page as a person sees it whose role may not change the Hub. The server refuses what they may not do whatever
    /// the page shows; this only keeps the page honest. A view-only role is told so and gets no save buttons; a role
    /// without VIEW gets a menu of what it has (Downloads, My account) instead of the Hub's sections.
    /// </summary>
    private static string ForRole(string html, ServerUser user)
    {
        bool view = user.MayHub(HubAccess.View), downloads = user.MayHub(HubAccess.Downloads);
        if (!downloads) html = DownloadsItem.Replace(html, "");
        html = AllReportsLink.Replace(html, "");   // 2.18.0: everyone's reports are for the people who may change the Hub
        if (!view)
        {
            string nav = "<nav class=\"main\" aria-label=\"Hub sections\"><div class=\"group\"><span class=\"gl\">Hub</span>" +
                (downloads ? "<a class=\"item\" href=\"/dashboard/downloads\" title=\"Downloads\">" + HubIcons.Svg("updates") + "<span class=\"label\">Downloads</span></a>" : "") +
                "<a class=\"item\" href=\"/dashboard/account\" title=\"My account\">" + HubIcons.Svg("account") + "<span class=\"label\">My account</span></a>" +
                "<a class=\"item" + (CurrentPath.StartsWith("/dashboard/support", StringComparison.Ordinal) ? " on\" aria-current=\"true" : "") + "\" href=\"/dashboard/support" + E(SupportFrom(Sections.First(x => x.Href == "/dashboard/support"))) + "\" title=\"Help &amp; Support\">" + HubIcons.Svg("help") + "<span class=\"label\">Help &amp; Support</span></a></div></nav>";
            html = TopBarTools.Replace(MainNav.Replace(html, nav, 1), "");
        }
        else if (!user.MayHub(HubAccess.Manage)) html = NewMenu.Replace(html, "", 1);   // nothing to add for a role that may not change the Hub
        string note = view ? "<p class=\"viewonly\" role=\"note\">View only: your role can look at the Hub but cannot change it.</p>" : "";
        return html.Replace("<main id=\"main\">", "<main id=\"main\" data-access=\"" + (view ? "view" : "limited") + "\">" + note);
    }

    private static readonly System.Text.RegularExpressions.Regex ApiConnectionMenu = new(
        "<a class=\"(?:item|btn)[^\"]*\"[^>]*href=\"/dashboard/connect(?:[/?#][^\"]*)?\"[^>]*>.*?</a>|<a href=\"/dashboard/connect/new\">.*?</a>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex ApiConnectionLink = new(
        "<a href=\"/dashboard/connect(?:[/?#][^\"]*)?\">(.*?)</a>",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// 2.15.2: ITMS API Connections belong to the Super Admin alone. For everyone else the page is taken out of the menu, the
    /// buttons that lead to it are removed and a link to it becomes plain text; the pages themselves answer "not found"
    /// (<see cref="ConnectionRoutes"/>). Done in the one place every dashboard page passes through, so no page can forget it.
    /// </summary>
    public static string WithoutApiConnections(string html) => ApiConnectionLink.Replace(ApiConnectionMenu.Replace(html, ""), "$1");

    /// <summary>Branded error page: a plain explanation, never exception details.</summary>
    public static IResult Error(int status, string heading, string message) => Page(heading,
        "<h2>" + E(heading) + "</h2><p>" + E(message) + "</p><p><a class=\"btn\" href=\"/dashboard\">Back to the overview</a></p>", null, status);

    internal static string PeriodQuery(ReportPeriod p) =>
        "period=" + U(p.Name) + (p.Name == "custom" ? "&from=" + p.From.ToString("yyyy-MM-dd") + "&to=" + p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd") : "");

    internal static string PeriodBar(ReportPeriod p, string path)
    {
        var sb = new StringBuilder("<div class=\"periods\">");
        foreach (var (k, label) in new[] { ("today", "Today"), ("yesterday", "Yesterday"), ("week", "This week"), ("month", "This month"), ("year", "This year") })
            sb.Append("<a class=\"").Append(p.Name == k ? "on" : "").Append("\" href=\"").Append(path).Append(path.Contains('?') ? "&" : "?").Append("period=").Append(k).Append("\">").Append(label).Append("</a>");
        sb.Append("<form method=\"get\" action=\"").Append(E(path.Split('?')[0])).Append("\">");
        if (path.Contains("figure=")) sb.Append("<input type=\"hidden\" name=\"figure\" value=\"").Append(E(path.Split("figure=")[1].Split('&')[0])).Append("\">");
        sb.Append("<input type=\"hidden\" name=\"period\" value=\"custom\"><input type=\"date\" aria-label=\"From\" name=\"from\" value=\"").Append(p.From.ToString("yyyy-MM-dd"))
          .Append("\"> to <input type=\"date\" aria-label=\"To\" name=\"to\" value=\"").Append(p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd")).Append("\"> <button>Show</button></form></div>");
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
        ("pending_itms", "waiting for ITMS"), ("department_mismatches", "department mismatches"), ("clock_suspect", "clock suspect"),
    };

    /// <summary>Where the Laptop Tool sent this revision, as it reported it: the ITMS website and environment, and how it ended.</summary>
    private static string ItmsSentCell(List<object> sent)
    {
        if (sent.Count == 0) return "<span class=\"muted\">Not sent. Laptops are sent from the Laptop Tool, straight to the ITMS website of its USB.</span>";
        return string.Join("<br>", sent.Cast<Dictionary<string, object>>().Select(x =>
            HubPages.Status((string)x["outcome"] is "RECEIVED" or "ALREADY_RECEIVED" ? "RECEIVED" : (string)x["outcome"] == "REJECTED" ? "REJECTED" : "WAITING") + " " + E(x["connection_name"]) + " " + HubPages.EnvBadge(x["environment"]) +
            " <span class=\"muted\">by " + E(x["registration_id"]) + " · " + E(x["last_reported_at"]) + (((string)x["error_category"]).Length > 0 ? " · " + E(HubText.Plain((string)x["error_category"])) : "") + "</span>"));
    }

    public static string List(ReportPeriod p, string figure, List<Dictionary<string, object>> rows, string extraQuery)
    {
        var sb = new StringBuilder();
        string label = FigureOrder.FirstOrDefault(x => x.Key == figure).Label ?? figure;
        sb.Append("<h2>").Append(E(rows.Count)).Append(" ").Append(E(label)).Append(" · ").Append(E(p.Label)).Append("</h2>")
          .Append(PeriodBar(p, "/dashboard/list?figure=" + U(figure) + extraQuery));
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">Nothing in this period. Choose a longer period above.</div>").ToString();
        if (rows.Count >= 5000) sb.Append("<p class=\"warn\">Only the newest 5,000 are listed. Choose a shorter period to see the rest.</p>");
        if (Dashboard.LaptopFigures.ContainsKey(figure))
        {
            sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Laptop</th><th scope=\"col\">Identity</th><th scope=\"col\">Inspections in period</th><th scope=\"col\">Last inspected</th></tr>");
            foreach (var r in rows)
                sb.Append("<tr><td><a href=\"/dashboard/laptops/").Append(E(r["laptop_id"])).Append("\">").Append(E(r["manufacturer"] + " " + r["model"])).Append("</a><div class=\"muted\">").Append(E(r["serial_number"]))
                  .Append("</div></td><td>").Append(HubText.PlainHtml(r["identity_method"])).Append("</td><td>").Append(E(r["inspections"])).Append("</td><td>").Append(E(r["last_inspected"])).Append("</td></tr>");
        }
        else
        {
            sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Completed (local day)</th><th scope=\"col\">Mode</th><th scope=\"col\">Outcome</th><th scope=\"col\">Laptop</th><th scope=\"col\">USB</th><th scope=\"col\">Operator</th><th scope=\"col\">ITMS</th></tr>");
            foreach (var r in rows)
            {
                sb.Append("<tr><td><a href=\"/dashboard/inspections/").Append(E(r["inspection_id"])).Append("\">").Append(E(r["local_date"])).Append("</a>")
                  .Append(r["clock_suspect"] is true ? " <span class=\"warn\">clock?</span>" : "").Append("</td><td>").Append(HubText.PlainHtml(r["mode"])).Append("</td><td>")
                  .Append(HubPages.Status(r["outcome"])).Append("</td><td>")
                  .Append(r["laptop_id"] == null ? "<span class=\"warn\">identity unverified</span> " : "<a href=\"/dashboard/laptops/" + E(r["laptop_id"]) + "\">")
                  .Append(E(r["manufacturer"] + " " + r["model"])).Append(r["laptop_id"] == null ? "" : "</a>").Append("<div class=\"muted\">").Append(E(r["serial_number"])).Append("</div></td><td>")
                  .Append(E(r["usb_registration_id"] ?? "unregistered")).Append("</td><td>").Append(E(r["operator_name"])).Append(" <span class=\"muted\">(").Append(E(r["department"])).Append(")</span>")
                  .Append(r["department_mismatch"] is true ? " <span class=\"warn\">mismatch</span>" : "").Append("</td><td>").Append(HubText.PlainHtml(r["itms_state"])).Append("</td></tr>");
            }
        }
        return sb.Append("</table></div>").ToString();
    }

    public static string Laptop(Dictionary<string, object> l)
    {
        var sb = new StringBuilder();
        sb.Append("<h2>").Append(E(l["manufacturer"] + " " + l["model"])).Append("</h2><p>Serial ").Append(E(l["serial_number"])).Append(" · identity ").Append(E(l["identity_key"]))
          .Append(" (").Append(HubText.PlainHtml(l["identity_method"])).Append(") · first seen ").Append(E(l["first_seen_at"])).Append(" · last seen ").Append(E(l["last_seen_at"])).Append("</p><p><a class=\"btn\" href=\"/dashboard/hardware/").Append(E(l["laptop_id"])).Append("\">").Append(HubIcons.Svg("hardware", 16)).Append("Hardware history</a></p><h3>Inspections</h3>");
        sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Local day</th><th scope=\"col\">Mode</th><th scope=\"col\">Outcome</th><th scope=\"col\">USB</th><th scope=\"col\">Operator</th><th scope=\"col\">ITMS</th></tr>");
        foreach (var r in ((List<object>)l["inspections"]).Cast<Dictionary<string, object>>())
            sb.Append("<tr><td><a href=\"/dashboard/inspections/").Append(E(r["inspection_id"])).Append("\">").Append(E(r["local_date"])).Append("</a></td><td>").Append(HubText.PlainHtml(r["mode"])).Append("</td><td>")
              .Append(HubPages.Status(r["outcome"])).Append("</td><td>").Append(E(r["usb_registration_id"])).Append("</td><td>").Append(E(r["operator_name"])).Append("</td><td>").Append(HubText.PlainHtml(r["itms_state"])).Append("</td></tr>");
        return sb.Append("</table></div>").ToString();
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
            sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"row\">Laptop</th><td>").Append(E(r["manufacturer"] + " " + r["model"] + " · " + r["serial_number"])).Append(r["laptop_id"] == null ? " · <span class=\"warn\">identity unverified</span>" : "").Append("</td></tr>")
              .Append("<tr><th scope=\"row\">Mode · outcome</th><td>").Append(HubText.PlainHtml(r["mode"]) + " " + HubPages.Status(r["outcome"])).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">Work</th><td>").Append(E((r.GetValueOrDefault("work_category") as string) switch { "GENERAL" => "General Testing", "DEPARTMENTAL" => "Departmental Work · " + r["department"], _ => r["department"] })).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">Performed by</th><td>").Append(E(r["operator_name"] + " (" + r.GetValueOrDefault("operator_employee_id") + ")"))
              .Append(string.IsNullOrEmpty(r.GetValueOrDefault("operator_employee_ref") as string) ? "" : " · <a href=\"/dashboard/employees/" + Uri.EscapeDataString((string)r["operator_employee_ref"]) + "/history\">history</a>")
              .Append("<br><span class=\"muted\">registered in ").Append(E(string.IsNullOrEmpty(r.GetValueOrDefault("performer_department") as string) ? "—" : r["performer_department"])).Append(" when sealed; chosen at Finish</span>")
              .Append(r["department_mismatch"] is true ? " <span class=\"warn\">cross-department work" + (r.GetValueOrDefault("department_override") is true ? ", acknowledged (Proceed Anyway)" : "") + "</span>" : "").Append("</td></tr>")
              .Append("<tr><th scope=\"row\">Started · completed</th><td>").Append(E(r["started_at"] + " · " + r["completed_at"])).Append(r["clock_suspect"] is true ? " <span class=\"warn\">laptop clock looks wrong</span>" : "").Append("</td></tr>")
              .Append("<tr><th scope=\"row\">USB</th><td>").Append(E(r["usb_registration_id"] ?? "unregistered")).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">1 Saved on USB</th><td>").Append(E(d["saved_on_usb"])).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">2 Backed up to bbtech Inspection Hub</th><td>").Append(E(HubText.Plain(d["backup"] as string) + " · receipt " + r["receipt_id"] + " · stored " + r["received_at"])).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">3 Sent to ITMS</th><td>").Append(ItmsSentCell((List<object>)r["itms_sent"])).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">QR · JSON</th><td>").Append(E(d["qr_generated"] + " QR · " + d["json_exported"] + " JSON export(s)")).Append("</td></tr>")
              .Append("<tr><th scope=\"row\">SHA-256</th><td><code>").Append(E(r["sha256"])).Append("</code></td></tr></table></div>");
            sb.Append("<h4>Tests</h4><div class=\"tablewrap\"><table><tr><th scope=\"col\">Test</th><th scope=\"col\">Status</th><th scope=\"col\">Mandatory</th></tr>");
            foreach (var t in ((List<object>)r["tests"]).Cast<Dictionary<string, object>>())
                sb.Append("<tr><td>").Append(E(t["name"])).Append("</td><td>").Append(HubPages.Status(t["status"])).Append("</td><td>").Append(E(t["mandatory"])).Append("</td></tr>");
            sb.Append("</table></div><details><summary>Sealed record (exact data, times in UTC)</summary><pre>").Append(HubText.Raw(PrettyJson((string)r["record_json"]))).Append("</pre></details>");
        }
        return sb.ToString();
    }

    private static string PrettyJson(string json)
    {
        try { return System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(json).RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); }
        catch (System.Text.Json.JsonException) { return json; }
    }
}
