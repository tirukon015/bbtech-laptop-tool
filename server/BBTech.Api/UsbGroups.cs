using System.Globalization;
using System.Net;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Named sets of USBs. A group can carry one ITMS profile for all its members; a USB's own profile still wins, and
/// a USB in no group (or in a group without a profile) uses the default. Groups never change a USB's status,
/// credential or permission to send: those stay per USB.
/// </summary>
public static class UsbGroups
{
    private static ApiReply Forbidden(string what) => ApiReply.Error(403, "FORBIDDEN", what);
    private static bool Admin(ServerUser by) => by != null && by.Active && by.RoleIsAdmin;

    public static Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn, bool archived = false) =>
        Sql.RowsAsync(conn, null,
            @"SELECT g.group_id, g.name, g.description, g.integration_code, g.created_at, g.created_by, g.archived_at,
                     i.name AS profile_name, i.environment AS profile_environment,
                     (SELECT count(*) FROM usb_devices u WHERE u.group_id = g.group_id) AS usbs,
                     (SELECT count(*) FROM usb_devices u WHERE u.group_id = g.group_id AND u.status = 'ACTIVE') AS active_usbs,
                     (SELECT count(*) FROM usb_devices u WHERE u.group_id = g.group_id AND u.itms_submit) AS may_send
              FROM usb_groups g LEFT JOIN integrations i ON i.code = g.integration_code
              WHERE (@a OR g.archived_at IS NULL) ORDER BY g.archived_at IS NOT NULL, lower(g.name)", ("a", archived));

    public static async Task<Dictionary<string, object>> GetAsync(NpgsqlConnection conn, int id) =>
        (await ListAsync(conn, true)).FirstOrDefault(g => Convert.ToInt32(g["group_id"], CultureInfo.InvariantCulture) == id);

    public static Task<List<Dictionary<string, object>>> MembersAsync(NpgsqlConnection conn, int id) =>
        Sql.RowsAsync(conn, null, "SELECT registration_id, label, status, department, last_sync_at, integration_code, itms_submit FROM usb_devices WHERE group_id = @g ORDER BY registration_id", ("g", id));

    public static async Task<ApiReply> CreateAsync(NpgsqlConnection conn, string name, string description, ServerUser by)
    {
        if (!Admin(by)) return Forbidden("Only an administrator can create a USB group.");
        name = (name ?? "").Trim(); description = (description ?? "").Trim();
        if (name.Length < 2 || name.Length > 60) return ApiReply.Error(400, "INVALID_NAME", "A group name has 2 to 60 characters.");
        if (description.Length > 300) return ApiReply.Error(400, "INVALID_DESCRIPTION", "The description has at most 300 characters.");
        if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_groups WHERE lower(name) = lower(@n) AND archived_at IS NULL", ("n", name)) > 0)
            return ApiReply.Error(409, "NAME_TAKEN", "A group with this name already exists.");
        int id = Convert.ToInt32(await Sql.ScalarAsync(conn, null, "INSERT INTO usb_groups (name, description, created_by) VALUES (@n, @d, @b) RETURNING group_id", ("n", name), ("d", description), ("b", by.UserId)), CultureInfo.InvariantCulture);
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "USB_GROUP_CREATED", "group " + id, "", name, description, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["group_id"] = id, ["name"] = name });
    }

    public static async Task<ApiReply> UpdateAsync(NpgsqlConnection conn, int id, string name, string description, ServerUser by)
    {
        if (!Admin(by)) return Forbidden("Only an administrator can change a USB group.");
        var g = await GetAsync(conn, id);
        if (g == null || g["archived_at"] != null) return ApiReply.Error(404, "NOT_FOUND", "No such group.");
        name = (name ?? "").Trim(); description = (description ?? "").Trim();
        if (name.Length < 2 || name.Length > 60) return ApiReply.Error(400, "INVALID_NAME", "A group name has 2 to 60 characters.");
        if (description.Length > 300) return ApiReply.Error(400, "INVALID_DESCRIPTION", "The description has at most 300 characters.");
        if (name == (string)g["name"] && description == (string)g["description"]) return ApiReply.Error(409, "NO_CHANGE", "Nothing was changed.");
        if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_groups WHERE lower(name) = lower(@n) AND archived_at IS NULL AND group_id <> @g", ("n", name), ("g", id)) > 0)
            return ApiReply.Error(409, "NAME_TAKEN", "A group with this name already exists.");
        await Sql.ExecAsync(conn, null, "UPDATE usb_groups SET name = @n, description = @d WHERE group_id = @g", ("n", name), ("d", description), ("g", id));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "USB_GROUP_CHANGED", "group " + id, (string)g["name"], name, description, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["group_id"] = id });
    }

    /// <summary>The ITMS profile of every member that has none of its own. Empty returns the group to the default. Super Admin only: it decides where laptops are sent.</summary>
    public static async Task<ApiReply> SetProfileAsync(NpgsqlConnection conn, int id, string code, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return Forbidden("Only a Super Admin can choose where a group sends laptops.");
        var g = await GetAsync(conn, id);
        if (g == null || g["archived_at"] != null) return ApiReply.Error(404, "NOT_FOUND", "No such group.");
        code = (code ?? "").Trim(); string old = g["integration_code"] as string ?? "";
        if (code == old) return ApiReply.Error(409, "NO_CHANGE", "This group already uses that profile.");
        if (code.Length > 0 && (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM integrations WHERE code = @c AND kind = 'ITMS' AND archived_at IS NULL", ("c", code)) == 0)
            return ApiReply.Error(404, "NOT_FOUND", "No such ITMS profile.");
        await Sql.ExecAsync(conn, null, "UPDATE usb_groups SET integration_code = @c WHERE group_id = @g", ("c", code.Length == 0 ? null : code), ("g", id));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "USB_GROUP_PROFILE", "group " + id + " " + g["name"], old.Length == 0 ? "default profile" : old, code.Length == 0 ? "default profile" : code, "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["group_id"] = id, ["profile"] = code });
    }

    /// <summary>Puts a USB into a group, or (group 0) takes it out of its group. Changes nothing else about the USB.</summary>
    public static async Task<ApiReply> AssignAsync(NpgsqlConnection conn, string registrationId, int groupId, ServerUser by)
    {
        if (!Admin(by)) return Forbidden("Only an administrator can move a USB between groups.");
        if (!BBTech.Core.Records.UsbRegistrationId.TryParse(registrationId, out var rid)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        Dictionary<string, object> g = null;
        if (groupId != 0) { g = await GetAsync(conn, groupId); if (g == null || g["archived_at"] != null) return ApiReply.Error(404, "NOT_FOUND", "No such group."); }
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT u.generation, u.group_id, u.status, u.integration_code, (SELECT name FROM usb_groups x WHERE x.group_id = u.group_id) AS group_name, (SELECT integration_code FROM usb_groups x WHERE x.group_id = u.group_id AND x.archived_at IS NULL) AS group_profile FROM usb_devices u WHERE u.registration_id = @r FOR UPDATE OF u", ("r", rid.ToString()));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        int old = rows[0]["group_id"] == null ? 0 : Convert.ToInt32(rows[0]["group_id"], CultureInfo.InvariantCulture);
        if (old == groupId) return ApiReply.Error(409, "NO_CHANGE", groupId == 0 ? "This USB is in no group." : "This USB is already in that group.");
        if (groupId != 0 && (string)rows[0]["status"] == "RETIRED") return ApiReply.Error(409, "RETIRED", "A retired USB cannot join a group.");
        // A USB without a profile of its own sends where its group sends. Moving it between groups with different
        // profiles therefore changes where laptops go, which only a Super Admin decides (as for the group's profile itself).
        if (rows[0]["integration_code"] == null && (rows[0]["group_profile"] as string ?? "") != (g?["integration_code"] as string ?? "") && !IntegrationStore.MayManage(by))
            return Forbidden("This move would change where the USB sends laptops. Only a Super Admin can do that.");
        string from = old == 0 ? "no group" : (string)rows[0]["group_name"], to = g == null ? "no group" : (string)g["name"];
        await Sql.ExecAsync(conn, tx, "UPDATE usb_devices SET group_id = @g WHERE registration_id = @r", ("g", groupId == 0 ? null : groupId), ("r", rid.ToString()));
        await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @n, 'GROUP_CHANGED', @a, @d)",
            ("r", rid.ToString()), ("n", Convert.ToInt32(rows[0]["generation"], CultureInfo.InvariantCulture)), ("a", by.UserId), ("d", from + " to " + to));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "USB_GROUP_MEMBER", rid.ToString(), from, to, "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = rid.ToString(), ["group_id"] = groupId });
    }

    /// <summary>Takes a group out of use. It must be empty first, so no USB silently changes where it sends. The row stays for the audit trail.</summary>
    public static async Task<ApiReply> ArchiveAsync(NpgsqlConnection conn, int id, ServerUser by)
    {
        if (!Admin(by)) return Forbidden("Only an administrator can archive a USB group.");
        var g = await GetAsync(conn, id);
        if (g == null) return ApiReply.Error(404, "NOT_FOUND", "No such group.");
        if (g["archived_at"] != null) return ApiReply.Error(409, "NO_CHANGE", "This group is already archived.");
        long n = Convert.ToInt64(g["usbs"], CultureInfo.InvariantCulture);
        if (n > 0) return ApiReply.Error(409, "IN_USE", n + " USB(s) are in this group. Move them out first.");
        await Sql.ExecAsync(conn, null, "UPDATE usb_groups SET archived_at = now(), integration_code = NULL WHERE group_id = @g", ("g", id));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "USB_GROUP_ARCHIVED", "group " + id, (string)g["name"], "archived", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["group_id"] = id });
    }
}

public static partial class HubPages
{
    private static string GroupProfile(Dictionary<string, object> g) =>
        g["integration_code"] == null ? "<span class=\"muted\">The default profile.</span>"
        : "<a href=\"/dashboard/api/" + Uri.EscapeDataString((string)g["integration_code"]) + "\">" + E(g["profile_name"]) + "</a> " + EnvBadge(g["profile_environment"]);

    public static string UsbGroupList(List<Dictionary<string, object>> groups, string csrf, string message, bool good, long ungrouped)
    {
        var live = groups.Where(g => g["archived_at"] == null).ToList();
        var sb = new StringBuilder("<h2>USB groups</h2>").Append(Notice(message, good));
        sb.Append("<div class=\"statline\"><span><b>").Append(live.Count).Append("</b> groups</span><span><b>").Append(live.Sum(g => Convert.ToInt64(g["usbs"], CultureInfo.InvariantCulture))).Append("</b> USBs in a group</span><span><b>")
          .Append(ungrouped).Append("</b> USBs in no group</span></div>");
        if (live.Count == 0) sb.Append("<div class=\"empty\">No group yet. A group is optional: create one below when several USBs should share one ITMS profile, or simply to keep a bench or a site together.</div>");
        else
        {
            sb.Append("<div class=\"conns\">");
            foreach (var g in live)
                sb.Append("<a class=\"conn\" href=\"/dashboard/usb-groups/").Append(E(g["group_id"])).Append("\"><span class=\"mono-badge\">").Append(E(DashboardPages.Initials((string)g["name"]))).Append("</span><span class=\"cn\"><b>")
                  .Append(E(g["name"])).Append("</b><span class=\"muted\">").Append(E(g["usbs"])).Append(Convert.ToInt64(g["usbs"], CultureInfo.InvariantCulture) == 1 ? " USB" : " USBs").Append(", ").Append(E(g["active_usbs"])).Append(" active, ")
                  .Append(E(g["may_send"])).Append(" may send to ITMS</span></span><span class=\"cd\">").Append(E(g["description"])).Append("</span><span class=\"cf\">")
                  .Append(g["integration_code"] == null ? "<span class=\"muted\">Default profile</span>" : E(g["profile_name"]) + " " + EnvBadge(g["profile_environment"])).Append("</span></a>");
            sb.Append("</div>");
        }
        sb.Append("<h3 id=\"add\">Create a group</h3><p class=\"muted\">A USB is in one group at most. A group changes nothing about a USB's status, credential or permission to send; it only names a set and can give that set one ITMS profile.</p>")
          .Append(Form("/dashboard/usb-groups", csrf, Field("name", "Name", "", "required minlength=\"2\" maxlength=\"60\" placeholder=\"e.g. QC bench\"") + Field("description", "Description (optional)", "", "maxlength=\"300\" size=\"40\""), "Create group", "block"));
        var old = groups.Where(g => g["archived_at"] != null).ToList();
        if (old.Count > 0) sb.Append("<details><summary>Archived groups (").Append(old.Count).Append(")</summary>").Append(Table(old, ("name", "Name"), ("description", "Description"), ("created_at", "Created"), ("archived_at", "Archived"))).Append("</details>");
        return sb.ToString();
    }

    public static string UsbGroupDetail(Dictionary<string, object> g, List<Dictionary<string, object>> members, List<Dictionary<string, object>> candidates, List<Dictionary<string, object>> profiles,
        string csrf, string message, bool good, bool mayManage)
    {
        string path = "/dashboard/usb-groups/" + E(g["group_id"]); bool archived = g["archived_at"] != null;
        var sb = new StringBuilder("<h2>").Append(E(g["name"])).Append(archived ? " <span class=\"muted\">archived</span>" : "").Append("</h2>").Append(Notice(message, good));
        sb.Append("<p><a href=\"/dashboard/usb-groups\">← USB groups</a>").Append(((string)g["description"]).Length > 0 ? " · " + E(g["description"]) : "").Append("</p>");
        sb.Append("<h3>Sends to</h3><p>").Append(GroupProfile(g)).Append(" <span class=\"muted\">Used by every member that has no profile of its own. A member still needs its own permission to send.</span></p>");
        var itms = profiles.Where(p => (string)p["kind"] == "ITMS" && p["archived_at"] == null).ToList();
        if (!archived && mayManage && itms.Count > 0)
        {
            var def = itms.FirstOrDefault(p => (bool)p["is_default"]);
            sb.Append(Form(path + "/profile", csrf, Choice("profile", "ITMS profile", new[] { ("", "Default" + (def == null ? "" : ": " + def["name"] + " (" + def["environment"] + ")")) }
                .Concat(itms.Select(p => ((string)p["code"], p["name"] + " (" + p["environment"] + ")"))), g["integration_code"] as string ?? ""), "Change profile", "",
                "Change where the " + members.Count + " USB(s) of " + g["name"] + " send laptops? It applies at each USB's next sync. A laptop already sent is not sent again."));
        }
        else if (!archived && !mayManage) sb.Append("<p class=\"muted\">Only a Super Admin can change this.</p>");
        sb.Append("<h3>USBs in this group</h3>");
        if (members.Count == 0) sb.Append("<div class=\"empty\">No USB is in this group.</div>");
        else sb.Append(Table(members, (k, r) => k switch
        {
            "registration_id" => "<a href=\"/dashboard/usbs/" + Uri.EscapeDataString((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "status" => Status(r[k]),
            "integration_code" => r[k] == null ? "<span class=\"muted\">the group's</span>" : E(r[k]) + " <span class=\"muted\">its own</span>",
            "itms_submit" => (bool)r[k] ? Status("ALLOWED") : Status("NOT ALLOWED"),
            "actions" => archived ? "" : Form("/dashboard/usbs/" + Uri.EscapeDataString((string)r["registration_id"]) + "/group", csrf,
                "<input type=\"hidden\" name=\"group\" value=\"0\"><input type=\"hidden\" name=\"back\" value=\"" + path + "\">", "Remove", "", "Take " + r["registration_id"] + " out of " + g["name"] + "? It then uses its own profile or the default."),
            _ => null,
        }, ("registration_id", "USB"), ("label", "Label"), ("status", "Status"), ("department", "Home department"), ("last_sync_at", "Last sync"), ("integration_code", "Profile"), ("itms_submit", "Sending"), ("actions", "Actions")));
        if (!archived)
        {
            if (candidates.Count > 0)
                sb.Append("<h3>Add a USB</h3>").Append(Form(path + "/members", csrf, Choice("usb", "USB", candidates.Select(c => ((string)c["registration_id"],
                    c["registration_id"] + " " + c["label"] + (c["group_name"] == null ? "" : " (now in " + c["group_name"] + ")"))), ""), "Add to group", "block"));
            sb.Append("<h3>Name and description</h3>").Append(Form(path, csrf, Field("name", "Name", (string)g["name"], "required minlength=\"2\" maxlength=\"60\"") + Field("description", "Description (optional)", (string)g["description"], "maxlength=\"300\" size=\"40\""), "Save", "block"));
            sb.Append("<h3>Archive</h3><p class=\"muted\">An empty group can be archived. Its record stays in the audit log; no USB and no inspection is changed.</p>")
              .Append(Form(path + "/archive", csrf, "", "Archive group", "danger", "Archive the group " + g["name"] + "?"));
        }
        return sb.ToString();
    }

    /// <summary>The group block on a USB's page.</summary>
    public static string UsbGroupBlock(Dictionary<string, object> usb, List<Dictionary<string, object>> groups, string csrf)
    {
        string id = (string)usb["registration_id"]; int mine = usb.GetValueOrDefault("group_id") == null ? 0 : Convert.ToInt32(usb["group_id"], CultureInfo.InvariantCulture);
        var live = groups.Where(g => g["archived_at"] == null).ToList(); var now = live.FirstOrDefault(g => Convert.ToInt32(g["group_id"], CultureInfo.InvariantCulture) == mine);
        var sb = new StringBuilder("<h3 id=\"group\">Group</h3><p>").Append(now == null ? "<span class=\"muted\">In no group.</span>" : "<a href=\"/dashboard/usb-groups/" + mine + "\">" + E(now["name"]) + "</a> <span class=\"muted\">sends to</span> " + GroupProfile(now)).Append("</p>");
        if (live.Count == 0) return sb.Append("<p class=\"muted\">No group exists yet. <a href=\"/dashboard/usb-groups#add\">Create a group</a>.</p>").ToString();
        if ((string)usb["status"] == "RETIRED" && mine == 0) return sb.ToString();
        return sb.Append(Form("/dashboard/usbs/" + Uri.EscapeDataString(id) + "/group", csrf, Choice("group", "Group", new[] { ("0", "No group") }.Concat(live.Select(g => (Convert.ToString(g["group_id"], CultureInfo.InvariantCulture), (string)g["name"]))),
            mine.ToString(CultureInfo.InvariantCulture)), "Change group", "", "Move " + id + " to another group? If the group has its own ITMS profile and this USB has none, the USB sends there from its next sync.")).ToString();
    }
}

public static class UsbGroupRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        web.MapGet("/usb-groups", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
            DashboardPages.Page("USB groups", HubPages.UsbGroupList(await UsbGroups.ListAsync(c, true), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx),
                (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM usb_devices WHERE group_id IS NULL AND status <> 'RETIRED'")), u)));
        web.MapPost("/usb-groups", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await UsbGroups.CreateAsync(c, f["name"], f["description"], u);
            return back(r.Status < 300 ? "/dashboard/usb-groups/" + r.Body["group_id"] : "/dashboard/usb-groups", r, "Group created. Add its USBs below.");
        }));
        web.MapGet("/usb-groups/{id:int}", (HttpContext ctx, int id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var g = await UsbGroups.GetAsync(c, id);
            if (g == null) return Results.NotFound();
            var candidates = await Sql.RowsAsync(c, null, @"SELECT u.registration_id, u.label, x.name AS group_name FROM usb_devices u LEFT JOIN usb_groups x ON x.group_id = u.group_id
                WHERE u.status <> 'RETIRED' AND u.group_id IS DISTINCT FROM @g ORDER BY u.group_id IS NOT NULL, u.registration_id", ("g", id));
            return DashboardPages.Page((string)g["name"], HubPages.UsbGroupDetail(g, await UsbGroups.MembersAsync(c, id), candidates, await IntegrationStore.ListAsync(c), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)), u);
        }));
        web.MapPost("/usb-groups/{id:int}", (HttpContext ctx, int id, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/usb-groups/" + id, await UsbGroups.UpdateAsync(c, id, f["name"], f["description"], u), "Saved.")));
        web.MapPost("/usb-groups/{id:int}/profile", (HttpContext ctx, int id, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/usb-groups/" + id, await UsbGroups.SetProfileAsync(c, id, f["profile"], u), "Profile changed. It applies at each USB's next sync.")));
        web.MapPost("/usb-groups/{id:int}/members", (HttpContext ctx, int id, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/usb-groups/" + id, await UsbGroups.AssignAsync(c, f["usb"], id, u), "USB added to the group.")));
        web.MapPost("/usb-groups/{id:int}/archive", (HttpContext ctx, int id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await UsbGroups.ArchiveAsync(c, id, u);
            return back(r.Status < 300 ? "/dashboard/usb-groups" : "/dashboard/usb-groups/" + id, r, "Group archived.");
        }));
        web.MapPost("/usbs/{id}/group", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            int.TryParse(f["group"], NumberStyles.None, CultureInfo.InvariantCulture, out int group);
            string to = f["back"].ToString();
            if (!to.StartsWith("/dashboard/usb-groups/", StringComparison.Ordinal) || !to.Substring(22).All(char.IsDigit)) to = "/dashboard/usbs/" + Uri.EscapeDataString(id);
            return back(to, await UsbGroups.AssignAsync(c, id, group, u), group == 0 ? "USB taken out of its group." : "Group changed.");
        }));
    }
}
