using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Role-based access to the Hub website (2.17.0). A Super Admin gives each role any of three kinds of access; a
/// role with none cannot sign in. The check is made on the server for every page and every form
/// (<see cref="Refuse"/>, called by the two gates every dashboard route goes through), whatever the page showed.
/// The Super Admin's own pages are decided separately and stay as they were (DashboardAuth.SuperAdminOnly).
/// </summary>
public static class HubAccess
{
    public const string View = "VIEW", Manage = "MANAGE", Downloads = "DOWNLOADS";
    public static readonly (string Code, string Label, string What)[] Kinds =
    {
        (View, "Open the Hub", "Sign in and look at the Hub's pages: laptops, inspections, employees, USBs, reports."),
        (Manage, "Make changes", "Record and change things in the Hub. Only for administrator roles; the Super Admin's own pages stay with the Super Admin."),
        (Downloads, "Downloads", "Sign in and download the BBTech Laptop Tool program."),
    };

    /// <summary>The access a request needs, or null when every signed-in person may make it (their own account, signing out, Help &amp; Support).</summary>
    public static string Needed(PathString path, bool change)
    {
        string p = (path.Value ?? "").TrimEnd('/');
        if (p == "/dashboard/account" || p.StartsWith("/dashboard/account/", StringComparison.Ordinal) || p == "/dashboard/logout") return null;
        // 2.18.0: Help & Support is for every signed-in person; who may read and handle whose report is decided there (Support).
        if (p == "/dashboard/support" || p.StartsWith("/dashboard/support/", StringComparison.Ordinal)) return null;
        if (p == "/dashboard/downloads" || p.StartsWith("/dashboard/downloads/", StringComparison.Ordinal)) return Downloads;
        return change ? Manage : View;
    }

    /// <summary>Where a person lands who may not open the overview.</summary>
    public static string Home(ServerUser u) => u.MayHub(View) ? "/dashboard" : u.MayHub(Downloads) ? "/dashboard/downloads" : "/dashboard/account";

    /// <summary>Null when the request is allowed; otherwise what to answer. A page the person may not open does not exist for them.</summary>
    public static IResult Refuse(HttpContext ctx, ServerUser user, bool change)
    {
        string need = Needed(ctx.Request.Path, change);
        if (need == null || user.MayHub(need)) return null;
        if (!change && (ctx.Request.Path.Value ?? "").TrimEnd('/') == "/dashboard") return Results.Redirect(Home(user));
        return change
            ? DashboardPages.Error(403, "Not allowed", "Your role may look at the Hub but not change it. Nothing was changed. A Super Admin gives this under System Settings, Roles & access.")
            : NotFound(user);
    }

    public static IResult NotFound(ServerUser u) => DashboardPages.Page("Page not found",
        "<h2>Page not found</h2><p>This page does not exist.</p><p><a class=\"btn\" href=\"" + Home(u) + "\">Back</a></p>", u, 404);

    // ---------------------------------------------------------------- roles

    public sealed record RoleRow(string Code, string Name, bool IsAdmin, long People, HashSet<string> Access);

    public static async Task<List<RoleRow>> RolesAsync(NpgsqlConnection c)
    {
        var rows = await Sql.RowsAsync(c, null,
            @"SELECT r.code, r.name, r.is_admin,
                     (SELECT count(*) FROM users u WHERE u.role_code = r.code AND u.active AND u.deleted_at IS NULL) AS people,
                     coalesce((SELECT string_agg(a.access_code, ',') FROM hub_role_access a WHERE a.role_code = r.code), '') AS access
              FROM roles r ORDER BY (r.code = 'Super Admin') DESC, r.is_admin DESC, r.name");
        return rows.Select(r => new RoleRow((string)r["code"], (string)r["name"], r["is_admin"] is true, Convert.ToInt64(r["people"]),
            new HashSet<string>(((string)r["access"]).Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal))).ToList();
    }

    /// <summary>
    /// Saves the whole table as the form sent it. Only a Super Admin; the Super Admin role is never written (it always has
    /// everything); MANAGE is kept only for administrator roles and brings VIEW with it. People whose role lost every
    /// access are signed out at once. Each change is written to the audit history.
    /// </summary>
    public static async Task<ApiReply> SaveAsync(NpgsqlConnection c, Func<string, string, bool> ticked, ServerUser by)
    {
        if (by == null || !by.Active || !by.IsSuperAdmin) return ApiReply.Error(403, "FORBIDDEN", "Only a Super Admin can change what a role may do.");
        await using var tx = await c.BeginTransactionAsync();
        int changed = 0;
        foreach (var role in await RolesAsync(c))
        {
            if (role.Code == "Super Admin") continue;
            var want = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in Kinds) if (ticked(role.Code, k.Code)) want.Add(k.Code);
            if (!role.IsAdmin) want.Remove(Manage);
            if (want.Contains(Manage)) want.Add(View);
            if (want.SetEquals(role.Access)) continue;
            foreach (string a in role.Access.Except(want))
                await Sql.ExecAsync(c, tx, "DELETE FROM hub_role_access WHERE role_code = @r AND access_code = @a", ("r", role.Code), ("a", a));
            foreach (string a in want.Except(role.Access))
                await Sql.ExecAsync(c, tx, "INSERT INTO hub_role_access (role_code, access_code, granted_by) VALUES (@r, @a, @b)", ("r", role.Code), ("a", a), ("b", by.UserId));
            if (want.Count == 0)
                await Sql.ExecAsync(c, tx, "UPDATE dashboard_sessions SET revoked = true WHERE NOT revoked AND user_id IN (SELECT user_id FROM users WHERE role_code = @r)", ("r", role.Code));
            await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "ROLE_ACCESS_CHANGED", role.Code, Text(role.Access), Text(want), "", null);
            changed++;
        }
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["changed"] = changed });
    }

    private static string Text(IEnumerable<string> access)
    {
        string s = string.Join(", ", Kinds.Where(k => access.Contains(k.Code)).Select(k => k.Label));
        return s.Length == 0 ? "no access" : s;
    }

    public static string RolesPage(string csrf, string message, bool good, List<RoleRow> roles)
    {
        static string E(object v) => System.Net.WebUtility.HtmlEncode(v?.ToString() ?? "");
        var sb = new StringBuilder("<h2>Roles &amp; access</h2>");
        if (!string.IsNullOrEmpty(message)) sb.Append("<p class=\"").Append(good ? "good" : "bad").Append("\" role=\"status\">").Append(E(message)).Append("</p>");
        sb.Append("<p class=\"lead\">The Hub is not public. A person can sign in only when their role is given access here, and only to what is ticked. A role with nothing ticked cannot sign in. Each person still needs a sign-in of their own: see <a href=\"/dashboard/accounts\">Sign-in accounts</a>.</p>");
        sb.Append("<form method=\"post\" action=\"/dashboard/access/roles\" class=\"block\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">");
        sb.Append("<div class=\"tablewrap\"><table class=\"access\"><thead><tr><th scope=\"col\">Role</th><th scope=\"col\">People</th>");
        foreach (var k in Kinds) sb.Append("<th scope=\"col\" title=\"").Append(E(k.What)).Append("\">").Append(E(k.Label)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        for (int i = 0; i < roles.Count; i++)
        {
            var r = roles[i];
            bool super = r.Code == "Super Admin";
            sb.Append("<tr><th scope=\"row\">").Append(E(r.Name)).Append(super ? " <span class=\"pill ok\">Always everything</span>" : r.IsAdmin ? " <span class=\"pill\">Administrator role</span>" : "")
              .Append("<input type=\"hidden\" name=\"role_").Append(i).Append("\" value=\"").Append(E(r.Code)).Append("\"></th><td>").Append(r.People).Append("</td>");
            foreach (var k in Kinds)
            {
                bool fixedOff = !super && k.Code == Manage && !r.IsAdmin;
                sb.Append("<td>");
                if (fixedOff) sb.Append("<span class=\"muted\" title=\"Only administrator roles can make changes\">not offered</span>");
                else sb.Append("<label class=\"tick\"><input type=\"checkbox\" name=\"a_").Append(i).Append('_').Append(k.Code).Append("\" value=\"1\"")
                       .Append(super || r.Access.Contains(k.Code) ? " checked" : "").Append(super ? " disabled" : "").Append("><span class=\"vh\">").Append(E(r.Name + ": " + k.Label)).Append("</span></label>");
                sb.Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div><ul class=\"muted\">");
        foreach (var k in Kinds) sb.Append("<li><b>").Append(E(k.Label)).Append(":</b> ").Append(E(k.What)).Append("</li>");
        sb.Append("<li>Ticking Make changes also gives Open the Hub. A role that loses everything is signed out at once.</li></ul>");
        sb.Append("<button type=\"submit\" data-busy=\"Saving…\">Save access</button></form>");
        return sb.ToString();
    }
}

/// <summary>
/// The BBTech Laptop Tool program for download, for signed-in people whose role has DOWNLOADS. The files are the
/// EXE of each version folder under Hub:DownloadsDirectory (default /var/www/bbtech-downloads/laptop-tool); nothing
/// is written there by the Hub, and no other file of a folder is offered.
/// </summary>
public static class ToolDownloads
{
    public sealed record Item(string Version, string File, long Size, DateTime Released, string Path);

    public static string Directory(IConfiguration cfg) => cfg["Hub:DownloadsDirectory"] is { Length: > 0 } d ? d : "/var/www/bbtech-downloads/laptop-tool";

    private static bool IsVersion(string v) => v is { Length: > 0 and <= 20 } && System.Version.TryParse(v, out _) && v.All(ch => ch == '.' || char.IsAsciiDigit(ch));

    public static List<Item> List(string dir)
    {
        var list = new List<Item>();
        if (!System.IO.Directory.Exists(dir)) return list;
        foreach (string folder in System.IO.Directory.GetDirectories(dir))
        {
            string v = Path.GetFileName(folder);
            if (!IsVersion(v)) continue;
            string exe = System.IO.Directory.GetFiles(folder, "*.exe").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
            if (exe == null) continue;
            var info = new FileInfo(exe);
            list.Add(new Item(v, info.Name, info.Length, info.LastWriteTimeUtc, exe));
        }
        return list.OrderByDescending(i => System.Version.Parse(i.Version)).ToList();
    }

    /// <summary>The listed file with exactly that version and name, or null. Never a path built from what the browser sent.</summary>
    public static Item Find(string dir, string version, string file) =>
        IsVersion(version) ? List(dir).FirstOrDefault(i => i.Version == version && string.Equals(i.File, file, StringComparison.Ordinal)) : null;

    public static string Page(List<Item> items)
    {
        static string E(object v) => System.Net.WebUtility.HtmlEncode(v?.ToString() ?? "");
        static string Href(Item i) => "/dashboard/downloads/laptop-tool/" + i.Version + "/" + Uri.EscapeDataString(i.File);
        static string Mb(long n) => (n / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        static string Day(DateTime d) => d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var sb = new StringBuilder("<h2>Downloads</h2><p class=\"lead\">BBTech Laptop Tool for Windows 10 and 11, 64-bit. Download the program and copy it to the USB stick. Nothing is installed.</p>");
        if (items.Count == 0) return sb.Append("<p class=\"muted\">No version has been published here yet.</p>").ToString();
        var top = items[0];
        sb.Append("<div class=\"dlhero\"><div><b>BBTech Laptop Tool ").Append(E(top.Version)).Append("</b> <span class=\"pill ok\">Latest</span><br><span class=\"muted\">")
          .Append(Day(top.Released)).Append(" · ").Append(Mb(top.Size)).Append(" · ").Append(E(top.File)).Append("</span></div><a class=\"btn\" href=\"").Append(Href(top)).Append("\" download>Download ").Append(E(top.Version)).Append("</a></div>");
        sb.Append("<div class=\"tablewrap\"><table class=\"downloads\"><thead><tr><th scope=\"col\">Version</th><th scope=\"col\">Published</th><th scope=\"col\">Size</th><th scope=\"col\">File</th><th scope=\"col\"><span class=\"vh\">Download</span></th></tr></thead><tbody>");
        foreach (var i in items)
            sb.Append("<tr><td><b>").Append(E(i.Version)).Append("</b>").Append(i == top ? " <span class=\"pill ok\">Latest</span>" : "").Append("</td><td>").Append(Day(i.Released)).Append("</td><td>").Append(Mb(i.Size))
              .Append("</td><td class=\"muted\">").Append(E(i.File)).Append("</td><td class=\"r\"><a class=\"btn").Append(i == top ? "" : " secondary").Append("\" href=\"").Append(Href(i)).Append("\" download>Download</a></td></tr>");
        sb.Append("</tbody></table></div><p class=\"muted\">The program is not code-signed yet, so Windows shows \"Unknown publisher\". Do not switch off SmartScreen or Defender. Each download is recorded in Activity History.</p>");
        return sb.ToString();
    }
}

public static class AccessRoutes
{
    public static void Map(RouteGroupBuilder web,
        Func<HttpContext, Database, Func<ServerUser, NpgsqlConnection, ReportPeriod, string, Task<IResult>>, Task<IResult>> signed,
        Func<HttpContext, Database, Func<ServerUser, NpgsqlConnection, IFormCollection, Task<IResult>>, Task<IResult>> posted)
    {
        web.MapGet("/access", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) => !u.IsSuperAdmin ? HubAccess.NotFound(u) :
            DashboardPages.Page("Roles & access", HubAccess.RolesPage(DashboardAuth.Csrf(ctx), V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0", await HubAccess.RolesAsync(c)), u)));
        web.MapPost("/access/roles", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            // The form names its rows by number; the role of each number is what the page was built with.
            var byRole = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < 200 && f.ContainsKey("role_" + i); i++) byRole[f["role_" + i].ToString()] = i;
            var r = await HubAccess.SaveAsync(c, (role, access) => byRole.TryGetValue(role, out int i) ? f["a_" + i + "_" + access] == "1"
                : false, u);
            // A role the form did not list keeps what it has: it was added after the page was opened.
            string msg = r.Status < 300 ? "Saved. It applies from the next page each person opens." : r.Body.GetValueOrDefault("message") as string ?? "The change was refused.";
            return Results.Redirect("/dashboard/access?ok=" + (r.Status < 300 ? "1" : "0") + "&msg=" + Uri.EscapeDataString(msg));
        }));
        web.MapGet("/downloads", (HttpContext ctx, Database db, IConfiguration cfg) => signed(ctx, db, (u, c, p, tz) =>
            Task.FromResult(DashboardPages.Page("Downloads", ToolDownloads.Page(ToolDownloads.List(ToolDownloads.Directory(cfg))), u))));
        web.MapGet("/downloads/laptop-tool/{version}/{file}", (HttpContext ctx, string version, string file, Database db, IConfiguration cfg) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var item = ToolDownloads.Find(ToolDownloads.Directory(cfg), version, file);
            if (item == null) return HubAccess.NotFound(u);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "TOOL_DOWNLOADED", item.Version, "", item.File, "", null);
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Cache-Control"] = "private, no-store";
            return Results.File(item.Path, "application/octet-stream", item.File);
        }));
    }
}
