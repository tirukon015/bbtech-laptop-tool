using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: managing USB registrations. Editing one registration, acting on many at once, and settling a second
/// registration of a USB that already has one. Every change goes through the same store methods as a single action
/// (<see cref="UsbRegistry"/>, <see cref="IntegrationStore"/>), so each USB's history and the audit log are written
/// the same way whether one USB or fifty were chosen. Only a Super Admin can change anything; the server checks that
/// for every form (<see cref="DashboardAuth.SuperAdminOnly"/>) and again here.
/// </summary>
public static class UsbManagement
{
    /// <summary>The most USBs one bulk action takes. More than the Hub has ever had; a guard against a runaway request.</summary>
    public const int MaxBulk = 500;

    public sealed record BulkAction(string Key, string Label, string Verb, string What, bool Danger, bool NeedsConnection);

    public static readonly BulkAction[] Actions =
    {
        new("enable", "Enable", "Enable", "Makes a disabled (suspended) or lost USB active again. An active USB may sync and, when it has an ITMS website, send laptops. A USB that was marked lost also needs a new enrollment code afterwards.", false, false),
        new("disable", "Disable", "Disable", "Suspends an active USB: uploads and sending to ITMS are refused until it is enabled again. Its key, ITMS website and history are kept.", true, false),
        new("revoke", "Revoke", "Revoke", "Revokes the credential: the key now on the stick stops working at once. The USB stays registered with its status and ITMS website; it needs a new enrollment code to be used again.", true, false),
        new("archive", "Archive", "Archive", "Retires the USB for good: it can never sync, be enrolled or be enabled again, and it is hidden from the list unless Show retired is ticked. Its registration, history, inspections and ITMS submissions are all kept. Nothing is deleted. This cannot be undone.", true, false),
        new("permission", "Permission", "Update permission of", "Gives the chosen USBs permission to send laptops to ITMS, to the website chosen below, or takes the permission away. Without permission a USB stays active for inspection and sends nothing to ITMS.", true, true),
        new("destination", "ITMS destination", "Change ITMS destination of", "Changes the ITMS website of USBs that already have permission to send. A USB without permission is left as it is and reported as failed: use Permission for those. Laptops already waiting on a USB are never moved to the new website.", true, true),
    };

    public static BulkAction ActionOf(string key) => Actions.FirstOrDefault(a => a.Key == key);

    /// <summary>
    /// The rows of the USB list that match its filter. The page and "all USBs that match the current filter" of a bulk
    /// action both use this, so Select All means exactly the rows the page shows.
    /// </summary>
    public static List<Dictionary<string, object>> Filter(List<Dictionary<string, object>> all, Dictionary<string, (string Reason, Dictionary<string, object> Connection)> itms,
        bool showRetired, string q, string status, string itmsFilter)
    {
        itms ??= new(); q = (q ?? "").Trim(); status = (status ?? "").ToUpperInvariant();
        if (status == "RETIRED") showRetired = true;
        string ReasonOf(Dictionary<string, object> u) => itms.TryGetValue((string)u["registration_id"], out var r) ? r.Reason : "NOT_A_USB";
        string ConnOf(Dictionary<string, object> u) => itms.TryGetValue((string)u["registration_id"], out var r) && r.Connection != null ? r.Connection["name"] + " " + r.Connection["environment"] : "";
        bool ItmsMatch(Dictionary<string, object> u)
        {
            string perm = ItmsReadiness.PermissionOf(ReasonOf(u)), st = ItmsReadiness.StatusOf(ReasonOf(u));
            return itmsFilter switch
            {
                "ready" => st == ItmsReadiness.Ready,
                "attention" => perm == "AUTHORISED" && st != ItmsReadiness.Ready,
                "not" => perm != "AUTHORISED",
                _ => true,
            };
        }
        return all.Where(u => (showRetired || (string)u["status"] != "RETIRED") && (status.Length == 0 || (string)u["status"] == status) && ItmsMatch(u) &&
            (q.Length == 0 || ((string)u["registration_id"] + " " + u["label"] + " " + u["status"] + " " + u["department"] + " " + u.GetValueOrDefault("group_name") + " " + u["app_version"] + " " + ConnOf(u) + " " + u.GetValueOrDefault("hardware_fingerprint"))
                .Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>The ids of every USB the list shows for this filter, in list order.</summary>
    public static async Task<List<string>> MatchingAsync(NpgsqlConnection conn, string q, string status, string itmsFilter, bool showRetired)
    {
        string tz = await Dashboard.TimeZoneAsync(conn);
        var period = ReportPeriod.Parse(null, null, null, await Dashboard.TodayAsync(conn, tz));
        var rows = Filter(await Dashboard.UsbTableAsync(conn, period, tz), await ItmsPermission.ReadinessAllAsync(conn), showRetired, q, status, itmsFilter);
        return rows.Select(r => (string)r["registration_id"]).ToList();
    }

    /// <summary>The USBs with these ids as the list shows them (id, name, status, ITMS website), in id order. Unknown ids are left out.</summary>
    public static Task<List<Dictionary<string, object>>> RowsAsync(NpgsqlConnection conn, IEnumerable<string> ids) =>
        Sql.RowsAsync(conn, null,
            @"SELECT u.registration_id, u.label, u.status, u.department, u.integration_code, i.name AS connection_name, i.environment
              FROM usb_devices u LEFT JOIN integrations i ON i.code = u.integration_code AND i.kind = 'ITMS' AND i.archived_at IS NULL
              WHERE u.registration_id = ANY (@ids) ORDER BY u.number", ("ids", ids.ToArray()));

    /// <summary>
    /// Runs one action on each chosen USB, one USB at a time, each in its own transaction. A USB the action does not
    /// apply to (already disabled, retired, no such USB) is a failed line with the reason, and the others still run:
    /// a partial result is a normal outcome. The run and every line are stored (usb_bulk_runs); each USB that changed
    /// also gets its own history line and audit entry from the store method that changed it. Returns the run id.
    /// </summary>
    public static async Task<ApiReply> RunBulkAsync(NpgsqlConnection conn, string actionKey, IReadOnlyList<string> ids, string reason, string connection, string selection, ServerUser by, ILogger log = null)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        var action = ActionOf(actionKey);
        if (action == null) return ApiReply.Error(400, "INVALID_ACTION", "Choose an action.");
        ids = ids.Select(i => (i ?? "").Trim()).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return ApiReply.Error(400, "NOTHING_SELECTED", "Select at least one USB.");
        if (ids.Count > MaxBulk) return ApiReply.Error(400, "TOO_MANY", "At most " + MaxBulk + " USBs in one action. Narrow the filter and run it again for the rest.");
        reason = (reason ?? "").Trim(); connection = (connection ?? "").Trim();
        if (reason.Length > 200) reason = reason.Substring(0, 200);
        if (!action.NeedsConnection && reason.Length == 0) return ApiReply.Error(400, "REASON_REQUIRED", "Give a reason. It is kept in the audit log for every USB.");
        string code = connection == HubPages.NoItmsValue ? "" : connection, targetText = "";
        if (action.NeedsConnection)
        {
            if (connection.Length == 0) return ApiReply.Error(400, "CONNECTION_REQUIRED", action.Key == "permission" ? "Choose an ITMS website, or \"" + HubPages.NoItmsText + "\"." : "Choose the ITMS website.");
            if (action.Key == "destination" && code.Length == 0) return ApiReply.Error(400, "CONNECTION_REQUIRED", "Choose the ITMS website. To take the permission away, use Permission.");
            if (code.Length > 0)
            {
                var target = (await ItmsConnections.AvailableAsync(conn)).FirstOrDefault(a => (string)a["code"] == code);
                if (target == null) return ApiReply.Error(409, "CONNECTION_DISABLED", "That ITMS website does not exist or is switched off. Enable it under API Connections first.");
                targetText = target["name"] + " (" + target["environment"] + ")";
            }
            else targetText = "no permission";
        }

        long run = (long)await Sql.ScalarAsync(conn, null,
            "INSERT INTO usb_bulk_runs (action, actor_id, actor_name, selection, reason, target, total) VALUES (@a, @u, @n, @s, @r, @t, @c) RETURNING run_id",
            ("a", action.Key), ("u", by.UserId), ("n", by.Name ?? ""), ("s", selection ?? ""), ("r", reason), ("t", targetText), ("c", ids.Count));
        var known = (await RowsAsync(conn, ids)).ToDictionary(r => (string)r["registration_id"], StringComparer.Ordinal);
        var results = new List<object>();
        int ok = 0;
        foreach (string id in ids)
        {
            known.TryGetValue(id, out var row);
            (bool Ok, string Detail) one;
            try { one = row == null ? (false, "There is no USB with this id.") : await OneAsync(conn, action, row, reason, code, run, by); }
            catch (Exception ex) when (ex is PostgresException or InvalidOperationException or TimeoutException)
            {
                log?.LogError(ex, "Bulk {Action} failed for {Usb}", action.Key, id);
                one = (false, "The Hub could not complete this change. Nothing was changed for this USB. Try it again on the USB's own page.");
            }
            if (one.Ok) ok++;
            results.Add(new Dictionary<string, object> { ["registration_id"] = id, ["label"] = row?["label"] as string ?? "", ["ok"] = one.Ok, ["detail"] = one.Detail });
        }
        await Sql.ExecAsync(conn, null, "UPDATE usb_bulk_runs SET finished_at = now(), succeeded = @ok, failed = @bad, results = @j::jsonb WHERE run_id = @id",
            ("ok", ok), ("bad", ids.Count - ok), ("j", CanonicalJson.Write(results)), ("id", run));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "USB_BULK_ACTION", "bulk run " + run.ToString(CultureInfo.InvariantCulture), "",
            action.Key + ": " + ok + " succeeded, " + (ids.Count - ok) + " failed of " + ids.Count, (targetText.Length == 0 ? "" : "target: " + targetText + "; ") + "reason: " + reason, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["run_id"] = run, ["succeeded"] = (long)ok, ["failed"] = (long)(ids.Count - ok) });
    }

    private static async Task<(bool Ok, string Detail)> OneAsync(NpgsqlConnection conn, BulkAction action, Dictionary<string, object> row, string reason, string code, long run, ServerUser by)
    {
        string id = (string)row["registration_id"], status = (string)row["status"], why = "Bulk action " + run.ToString(CultureInfo.InvariantCulture) + ": " + reason;
        static (bool, string) From(ApiReply r, string done) => r.Status < 300 ? (true, done) : (false, r.Body.GetValueOrDefault("message") as string ?? "The change was refused.");
        switch (action.Key)
        {
            case "enable":
                if (status == "RETIRED") return (false, "Archived (retired) USBs cannot be enabled again. Register a new USB.");
                if (status == "ACTIVE") return (false, "Already active. Nothing was changed.");
                return From(await UsbRegistry.SetStatusAsync(conn, id, "ACTIVE", why, by.UserId), status == "LOST" ? "Active again. It was marked lost, so it needs a new enrollment code." : "Enabled: active again.");
            case "disable":
                if (status == "RETIRED") return (false, "Archived (retired). Nothing was changed.");
                if (status == "SUSPENDED") return (false, "Already disabled. Nothing was changed.");
                if (status == "LOST") return (false, "Marked lost: it already cannot sync. Nothing was changed.");
                return From(await UsbRegistry.SetStatusAsync(conn, id, "SUSPENDED", why, by.UserId), "Disabled (suspended).");
            case "revoke":
                if (status == "RETIRED") return (false, "Archived (retired): its credential is already disabled.");
                if (status == "LOST") return (false, "Marked lost: its credential is already disabled.");
                return From(await UsbRegistry.ReissueAsync(conn, id, "revoked: " + why, by.UserId, keepStatus: true), "Credential revoked. It needs a new enrollment code to be used again.");
            case "archive":
                if (status == "RETIRED") return (false, "Already archived. Nothing was changed.");
                return From(await UsbRegistry.SetStatusAsync(conn, id, "RETIRED", why, by.UserId), "Archived (retired). Its history is kept.");
            case "permission":
                if (code.Length == 0 && row["integration_code"] == null) return (false, "Already has no ITMS permission. Nothing was changed.");
                return From(await IntegrationStore.AssignAsync(conn, id, code, by), code.Length == 0 ? "ITMS permission removed. It stays active for inspection." : "ITMS permission granted.");
            case "destination":
                if (row["integration_code"] == null) return (false, "Has no ITMS permission, so it has no destination to change. Use Permission to grant it.");
                return From(await IntegrationStore.AssignAsync(conn, id, code, by), "ITMS destination changed. It applies at the USB's next sync.");
            default: return (false, "Unknown action.");
        }
    }

    public static async Task<Dictionary<string, object>> RunAsync(NpgsqlConnection conn, long run) =>
        (await Sql.RowsAsync(conn, null, "SELECT run_id, action, actor_id, actor_name, started_at, finished_at, selection, reason, target, total, succeeded, failed, results::text AS results FROM usb_bulk_runs WHERE run_id = @r", ("r", run))).FirstOrDefault();

    public static Task<List<Dictionary<string, object>>> RecentRunsAsync(NpgsqlConnection conn, int limit = 10) =>
        Sql.RowsAsync(conn, null, "SELECT run_id, action, actor_name, started_at, total, succeeded, failed, target FROM usb_bulk_runs ORDER BY run_id DESC LIMIT @n", ("n", limit));

    /// <summary>Every enrollment code made for a USB: who made it, and whether and from where it was used. Never the code itself.</summary>
    public static Task<List<Dictionary<string, object>>> ActivationHistoryAsync(NpgsqlConnection conn, string registrationId) =>
        Sql.RowsAsync(conn, null,
            @"SELECT created_at, created_by, expires_at, used_at, coalesce(used_from, '') AS used_from,
                     CASE WHEN used_at IS NOT NULL THEN 'USED' WHEN expires_at > now() THEN 'OPEN' ELSE 'EXPIRED' END AS state
              FROM usb_enrollments WHERE registration_id = @r ORDER BY created_at DESC LIMIT 100", ("r", registrationId ?? ""));

    /// <summary>
    /// A Super Admin states that a USB held or marked as a duplicate is in fact a different stick (two sticks can report
    /// the same serial number). It is taken out of the fingerprint comparison, the hold ends, and the statement is kept.
    /// </summary>
    public static async Task<ApiReply> ConfirmDistinctAsync(NpgsqlConnection conn, string registrationId, string reason, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) return ApiReply.Error(400, "REASON_REQUIRED", "Say how you know it is a different USB. It is kept in the audit log.");
        if (reason.Length > 200) reason = reason.Substring(0, 200);
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, identity_hold, duplicate_of, fingerprint_exempt FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", registrationId ?? ""));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that id.");
        string hold = rows[0]["identity_hold"] as string ?? "", other = rows[0]["duplicate_of"] as string ?? "";
        bool heldAsDuplicate = hold.StartsWith(UsbRegistry.DuplicateHoldPrefix, StringComparison.Ordinal);
        if (!heldAsDuplicate && other.Length == 0) return ApiReply.Error(409, "NOT_A_DUPLICATE", "This USB is not held or marked as a duplicate.");
        string note = "Confirmed as a different USB than " + (other.Length == 0 ? "the other registration" : other) + " by " + by.Name + ": " + reason;
        await Sql.ExecAsync(conn, tx,
            "UPDATE usb_devices SET fingerprint_exempt = true, duplicate_note = @n, identity_hold = CASE WHEN @h THEN '' ELSE identity_hold END WHERE registration_id = @r",
            ("n", note), ("h", heldAsDuplicate), ("r", registrationId));
        await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'USB_CONFIRMED_DISTINCT', @a, @d)",
            ("r", registrationId), ("g", (int)(long)rows[0]["generation"]), ("a", by.UserId), ("d", note));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "USB_CONFIRMED_DISTINCT", registrationId, other, "not a duplicate", reason, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = registrationId });
    }

    /// <summary>
    /// Saves the Edit registration form: name, home department, notes and the ITMS submission access, each only when it
    /// differs from what is stored. Returns what was changed and what was refused, in words.
    /// </summary>
    public static async Task<(bool Good, string Text)> SaveEditAsync(NpgsqlConnection conn, string id, string name, string department, string notes, string connection, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return (false, "Only a Super Admin can edit a USB registration.");
        var usb = await HubQueries.UsbAsync(conn, id);
        if (usb == null) return (false, "No USB with that id.");
        if ((string)usb["status"] == "RETIRED") return (false, "This USB is archived (retired) and cannot be edited.");
        if (UsbIdentity.NameProblem(name) is string bad) return (false, bad);
        department = (department ?? "").Trim(); notes = (notes ?? "").Trim(); name = name.Trim();
        if (notes.Length > 500) return (false, "Notes are at most 500 characters.");
        if (department.Length > 0 && (await StaffDirectoryStore.DepartmentsAsync(conn)).All(d => (string)d["code"] != department)) return (false, "Choose a department from the list.");
        var done = new List<string>(); var refused = new List<string>();
        var r = await UsbRegistry.UpdateAsync(conn, id, name, department, null, notes, by.UserId, by.Name);
        if (r.Status >= 300) return (false, r.Body.GetValueOrDefault("message") as string ?? "The change was refused.");
        foreach (object field in (List<object>)r.Body["changed"]) done.Add((string)field);
        connection = (connection ?? "").Trim();
        string wanted = connection == HubPages.NoItmsValue ? "" : connection, mine = usb.GetValueOrDefault("integration_code") as string ?? "";
        if (connection.Length > 0 && wanted != mine)
        {
            var a = await IntegrationStore.AssignAsync(conn, id, wanted, by);
            if (a.Status < 300) done.Add(wanted.Length == 0 ? "ITMS permission removed" : "ITMS website: " + a.Body["name"] + " (" + a.Body["environment"] + ")");
            else refused.Add("ITMS submission access was not changed: " + (a.Body.GetValueOrDefault("message") as string ?? "refused"));
        }
        if (done.Count == 0 && refused.Count == 0) return (true, "Nothing was changed: the form matched what is stored.");
        return (refused.Count == 0, (done.Count == 0 ? "" : "Saved: " + string.Join(", ", done) + ". ") + string.Join(" ", refused));
    }
}

public static class UsbManagementRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        static IResult Told(string path, bool good, string text) => Results.Redirect(path + (path.Contains('?') ? "&" : "?") + "ok=" + (good ? "1" : "0") + "&msg=" + Uri.EscapeDataString(text));
        static string At(string id) => "/dashboard/usbs/" + Uri.EscapeDataString(id);

        // Step 1 (no "confirm"): the chosen USBs are shown with what will happen and what is asked for. Step 2 runs it.
        // "all" means every USB the list shows for the filter that came with the form; the list of ids is then fixed on
        // the confirmation page, so what is confirmed is what is changed.
        web.MapPost("/usbs/bulk", (HttpContext ctx, Database db, ILogger<Program> log) => posted(ctx, db, async (u, c, f) =>
        {
            string listPath = "/dashboard/usbs" + ListQuery(f["q"], f["status"], f["itms"], f["retired"] == "1");
            var action = UsbManagement.ActionOf(f["action"]);
            if (action == null) return Told(listPath, false, "Choose an action for the selected USBs.");
            bool all = f["all"] == "1" && f["confirm"] != "yes";
            List<string> ids = all ? await UsbManagement.MatchingAsync(c, f["q"], f["status"], f["itms"], f["retired"] == "1")
                                   : f["ids"].Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count == 0) return Told(listPath, false, "No USB is selected. Tick the USBs first, then choose the action.");
            if (ids.Count > UsbManagement.MaxBulk) return Told(listPath, false, "At most " + UsbManagement.MaxBulk + " USBs in one action. Narrow the filter and run it again for the rest.");
            string selection = f["selection"].ToString() is { Length: > 0 } s ? s : all ? "all " + ids.Count + " USBs matching the filter" + FilterWords(f["q"], f["status"], f["itms"], f["retired"] == "1") : ids.Count + " selected";
            if (f["confirm"] != "yes")
                return DashboardPages.Page(action.Label + " USBs", HubPages.BulkConfirm(action, await UsbManagement.RowsAsync(c, ids), ids, selection, DashboardAuth.Csrf(ctx), await ItmsConnections.AvailableAsync(c), listPath, null, "", ""), u);
            var r = await UsbManagement.RunBulkAsync(c, action.Key, ids, f["reason"], f["connection"], selection, u, log);
            if (r.Status >= 300)
                return DashboardPages.Page(action.Label + " USBs", HubPages.BulkConfirm(action, await UsbManagement.RowsAsync(c, ids), ids, selection, DashboardAuth.Csrf(ctx), await ItmsConnections.AvailableAsync(c), listPath,
                    r.Body.GetValueOrDefault("message") as string, f["reason"], f["connection"]), u);
            return Results.Redirect("/dashboard/usbs/bulk/" + ((long)r.Body["run_id"]).ToString(CultureInfo.InvariantCulture));
        }));

        web.MapGet("/usbs/bulk/{run:long}", (HttpContext ctx, long run, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var row = await UsbManagement.RunAsync(c, run);
            return row == null ? Results.NotFound() : DashboardPages.Page("Bulk action result", HubPages.BulkResult(row), u);
        }));

        web.MapGet("/usbs/{id}/edit", (HttpContext ctx, string id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var usb = await HubQueries.UsbAsync(c, id);
            if (usb == null) return Results.NotFound();
            return DashboardPages.Page(id, HubPages.UsbEdit(usb, DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await StaffDirectoryStore.DepartmentsAsync(c), await ItmsConnections.AvailableAsync(c),
                await ItmsPermission.ReadinessAsync(c, id), IntegrationStore.MayManage(u)), u);
        }));

        web.MapPost("/usbs/{id}/edit", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var (good, text) = await UsbManagement.SaveEditAsync(c, id, f["name"], f["department"], f["notes"], f["connection"], u);
            return Told(At(id) + (good ? "" : "/edit"), good, text);
        }));

        web.MapPost("/usbs/{id}/not-duplicate", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(id), await UsbManagement.ConfirmDistinctAsync(c, id, f["reason"], u), "Recorded as a different USB. It is no longer held as a duplicate; the next sync from it is accepted.")));
    }

    public static string ListQuery(string q, string status, string itms, bool retired)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(q)) parts.Add("q=" + Uri.EscapeDataString(q.Trim()));
        if (!string.IsNullOrEmpty(status)) parts.Add("status=" + Uri.EscapeDataString(status));
        if (!string.IsNullOrEmpty(itms)) parts.Add("itms=" + Uri.EscapeDataString(itms));
        if (retired) parts.Add("retired=1");
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }

    private static string FilterWords(string q, string status, string itms, bool retired)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(q)) parts.Add("search \"" + q.Trim() + "\"");
        if (!string.IsNullOrEmpty(status)) parts.Add("status " + status);
        if (!string.IsNullOrEmpty(itms)) parts.Add("ITMS " + itms);
        if (retired) parts.Add("retired shown");
        return parts.Count == 0 ? " (no filter)" : " (" + string.Join(", ", parts) + ")";
    }
}

public static partial class HubPages
{
    /// <summary>
    /// The bar above the USB table: how many are selected, Select all, Clear, and the actions. It is part of the form
    /// that holds the row checkboxes, so it works without scripts; hub.js keeps the counter and the buttons in step.
    /// </summary>
    public static string BulkBar(int shown, string q, string status, string itmsFilter, bool showRetired)
    {
        string H(string n, string v) => string.IsNullOrEmpty(v) ? "" : "<input type=\"hidden\" name=\"" + n + "\" value=\"" + E(v) + "\">";
        var sb = new StringBuilder("<div class=\"bulkbar\" data-bulk data-total=\"").Append(shown).Append("\">")
            .Append(H("q", q)).Append(H("status", status)).Append(H("itms", itmsFilter)).Append(showRetired ? H("retired", "1") : "")
            .Append("<span class=\"bulkcount\" data-bulk-count aria-live=\"polite\"><b>0</b> of ").Append(shown).Append(" selected</span>")
            .Append("<label class=\"check\"><input type=\"checkbox\" name=\"all\" value=\"1\" data-bulk-all> Select all ").Append(shown).Append(shown == 1 ? " USB" : " USBs").Append(" that match the filter</label>")
            .Append("<button type=\"button\" data-bulk-clear hidden>Clear selection</button>")
            .Append("<span class=\"bulkacts\" role=\"group\" aria-label=\"Action for the selected USBs\">");
        foreach (var a in UsbManagement.Actions)
            sb.Append("<button type=\"submit\" name=\"action\" value=\"").Append(a.Key).Append("\"").Append(a.Key is "revoke" or "archive" ? " class=\"danger\"" : "").Append(" data-bulk-act>").Append(E(a.Label)).Append("</button>");
        return sb.Append("</span></div>").ToString();
    }

    /// <summary>The confirmation of a bulk action: which USBs, what will happen to them, and what is asked for. Nothing has changed yet.</summary>
    public static string BulkConfirm(UsbManagement.BulkAction action, List<Dictionary<string, object>> rows, List<string> ids, string selection, string csrf,
        List<Dictionary<string, object>> connections, string listPath, string error, string reason, string connection)
    {
        int n = ids.Count;
        var sb = new StringBuilder("<h2>").Append(E(action.Verb)).Append(' ').Append(n).Append(n == 1 ? " USB" : " USBs").Append("</h2>").Append(Notice(error, false))
            .Append("<div class=\"confirm").Append(action.Danger ? " danger" : "").Append("\"><p><b>Nothing has been changed yet.</b> ").Append(E(action.What)).Append("</p>")
            .Append("<p class=\"muted\">Selection: ").Append(E(selection)).Append(". Each USB is changed on its own: one that the action does not apply to is reported as failed with the reason, and the others are still changed. Every change is written to the USB's history and the audit log.</p>");
        var inner = new StringBuilder("<input type=\"hidden\" name=\"action\" value=\"").Append(action.Key).Append("\"><input type=\"hidden\" name=\"confirm\" value=\"yes\"><input type=\"hidden\" name=\"selection\" value=\"").Append(E(selection)).Append("\">");
        foreach (string id in ids) inner.Append("<input type=\"hidden\" name=\"ids\" value=\"").Append(E(id)).Append("\">");
        if (action.NeedsConnection)
        {
            var options = new List<(string, string)> { ("", "Choose…") };
            options.AddRange(connections.Select(c => ((string)c["code"], c["name"] + " (" + ((string)c["environment"]).ToUpperInvariant() + ")")));
            if (action.Key == "permission") options.Add((NoItmsValue, NoItmsText));
            inner.Append("<label><span class=\"lt\">").Append(action.Key == "permission" ? "ITMS submission access" : "New ITMS website").Append(" <span class=\"req\" aria-hidden=\"true\">*</span></span> <select name=\"connection\" required>")
                 .Append(string.Concat(options.Select(o => "<option value=\"" + E(o.Item1) + "\"" + (o.Item1 == (connection ?? "") ? " selected" : "") + ">" + E(o.Item2) + "</option>"))).Append("</select></label> ");
            if (connections.Count == 0) inner.Append("<p class=\"hint\">No ITMS connection is enabled. <a href=\"/dashboard/connect\">Enable one under API Connections</a> first.</p>");
            inner.Append(Optional("reason", "Reason (kept in the audit log)", reason ?? "", "maxlength=\"200\" size=\"40\""));
        }
        else inner.Append(Field("reason", "Reason (kept in the audit log)", reason ?? "", "required maxlength=\"200\" size=\"40\" autofocus"));
        sb.Append(Form("/dashboard/usbs/bulk", csrf, inner.ToString(), action.Verb + " " + n + (n == 1 ? " USB" : " USBs"), action.Danger ? "block danger" : "block"))
          .Append("<p><a href=\"").Append(E(listPath)).Append("\">Cancel, change nothing</a></p></div>");
        var known = rows.ToDictionary(r => (string)r["registration_id"], StringComparer.Ordinal);
        var shown = ids.Select(id => known.TryGetValue(id, out var r) ? r : new Dictionary<string, object> { ["registration_id"] = id, ["label"] = "", ["status"] = "", ["connection_name"] = null, ["environment"] = null, ["missing"] = true }).ToList();
        sb.Append("<h3>USBs in this action</h3>").Append(Table(shown, (k, r) => k switch
        {
            "registration_id" => r.ContainsKey("missing") ? E(r[k]) + " <span class=\"warn\">not found</span>" : "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "connection_name" => r[k] == null ? "<span class=\"muted\">No permission</span>" : E(r[k]) + " " + EnvBadge(r["environment"]),
            _ => null,
        }, ("registration_id", "USB"), ("label", "Name"), ("status", "Status now"), ("connection_name", "ITMS website now")));
        return sb.ToString();
    }

    /// <summary>What a bulk action did, USB by USB: which succeeded, which failed, and why.</summary>
    public static string BulkResult(Dictionary<string, object> run)
    {
        var action = UsbManagement.ActionOf((string)run["action"]);
        long ok = (long)run["succeeded"], bad = (long)run["failed"], total = (long)run["total"];
        var lines = (CanonicalJson.ParseLenient((string)run["results"]) as List<object> ?? new()).OfType<Dictionary<string, object>>().ToList();
        var sb = new StringBuilder("<h2>Bulk action result: ").Append(E(action?.Label ?? (string)run["action"])).Append("</h2>");
        if (run["finished_at"] == null) sb.Append(Notice("This action did not finish (the server stopped while it ran). Check each USB below on its own page.", false));
        sb.Append("<div class=\"statline\"><div><b>").Append(ok).Append("</b>succeeded</div><div class=\"").Append(bad > 0 ? "w" : "").Append("\"><b>").Append(bad).Append("</b>failed</div><div><b>").Append(total).Append("</b>selected</div></div>")
          .Append("<p class=\"muted\">Run ").Append(E(run["run_id"])).Append(" by ").Append(E(run["actor_name"])).Append(" on ").Append(E(run["started_at"])).Append(". Selection: ").Append(E(run["selection"]))
          .Append(((string)run["target"]).Length == 0 ? "" : ". Target: " + E(run["target"])).Append(((string)run["reason"]).Length == 0 ? "" : ". Reason: " + E(run["reason"])).Append(".</p>");
        if (bad > 0) sb.Append("<p class=\"warn\">Failed USBs were not changed. The reason is beside each one.</p>");
        sb.Append(Table(lines.OrderBy(l => l["ok"] is true ? 1 : 0), (k, r) => k switch
        {
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "ok" => r[k] is true ? "<span class=\"pill ok\">" + HubIcons.Svg("ok", 13) + "Succeeded</span>" : "<span class=\"pill bad\">" + HubIcons.Svg("bad", 13) + "Failed</span>",
            _ => null,
        }, ("registration_id", "USB"), ("label", "Name"), ("ok", "Result"), ("detail", "What happened")));
        return sb.Append("<p><a class=\"btn\" href=\"/dashboard/usbs\">Back to USB devices</a></p>").ToString();
    }

    /// <summary>
    /// Shown instead of a second registration: the USB that already has this name, as it is now, with the way to edit it.
    /// Nothing about the existing registration was changed by the attempt.
    /// </summary>
    public static string UsbAlreadyRegistered(Dictionary<string, object> existing, (string Reason, Dictionary<string, object> Connection) itms, string tried, bool mayManage)
    {
        string id = (string)existing["registration_id"], open = "/dashboard/usbs/" + U(id);
        var sb = new StringBuilder("<div class=\"confirm danger\" role=\"alert\" id=\"existing\"><h3>This USB is already registered</h3><p>A USB named <b>").Append(E(tried)).Append("</b> is already registered as ")
            .Append(UsbIdChip(id)).Append(". <b>No second registration was created, and the existing one was not changed.</b></p>").Append(RegistrationFacts(existing, itms))
            .Append("<p class=\"acts\">").Append(mayManage ? "<a class=\"btn primary\" href=\"" + open + "/edit\">Edit existing registration</a> " : "").Append("<a class=\"btn\" href=\"").Append(open).Append("\">Open it</a></p>")
            .Append("<p class=\"muted\">To put this USB to use again, open the existing registration and create an enrollment code there: it keeps its id, its ITMS website and its history. If this is really another stick, give it a different name.</p></div>");
        return sb.ToString();
    }

    /// <summary>The current facts of a registration in a small table: name, status, ITMS website, department, when registered and last seen.</summary>
    private static string RegistrationFacts(Dictionary<string, object> u, (string Reason, Dictionary<string, object> Connection) itms)
    {
        var sb = new StringBuilder("<div class=\"tablewrap\"><table>");
        void Row(string k, string html) => sb.Append("<tr><th scope=\"row\">").Append(E(k)).Append("</th><td>").Append(html).Append("</td></tr>");
        Row("USB id", E(u["registration_id"]));
        Row("Name", string.IsNullOrEmpty(u["label"] as string) ? "none" : E(u["label"]));
        Row("Status", Status(u["status"]));
        Row("ITMS submission", itms.Connection == null ? "<span class=\"muted\">No permission</span>" : "Sends to <b>" + E(itms.Connection["name"]) + "</b> " + EnvBadge(itms.Connection["environment"]) + " " + ItmsListPill(itms.Reason));
        Row("Home department", string.IsNullOrEmpty(u["department"] as string) ? "none (any department)" : E(u["department"]));
        Row("Registered", E(u["registered_at"]) + (string.IsNullOrEmpty(u.GetValueOrDefault("registered_by") as string) ? "" : " by " + E(u["registered_by"])));
        Row("Last connected", E(u.GetValueOrDefault("last_seen_at") ?? "never"));
        Row("Credential generation", E(u["generation"]));
        return sb.Append("</table></div>").ToString();
    }

    /// <summary>
    /// On a USB's page when it is a second registration of a stick that already has one (held), or was marked by
    /// migration 032: the other registration as it is now, and the ways to settle it.
    /// </summary>
    public static string UsbDuplicateBlock(Dictionary<string, object> u, Dictionary<string, object> other, (string Reason, Dictionary<string, object> Connection) otherItms, string csrf, bool mayManage)
    {
        string id = (string)u["registration_id"], hold = u.GetValueOrDefault("identity_hold") as string ?? "", note = u.GetValueOrDefault("duplicate_note") as string ?? "";
        bool held = hold.StartsWith(UsbRegistry.DuplicateHoldPrefix, StringComparison.Ordinal), flagged = u.GetValueOrDefault("name_exempt") is true || u.GetValueOrDefault("fingerprint_exempt") is true && other != null && note.StartsWith("Migration", StringComparison.Ordinal);
        if (!held && !flagged) return "";
        var sb = new StringBuilder("<div class=\"confirm danger\" role=\"alert\" id=\"duplicate\">");
        if (held)
            sb.Append("<h3>Held: this USB is already registered</h3><p>The stick that reported in under ").Append(E(id)).Append(" has the same hardware serial number as ")
              .Append(other == null ? "another registration" : UsbIdChip((string)other["registration_id"])).Append(". One physical USB has one registration, so this second one is on hold: every sync from it is refused. <b>The existing registration was not changed.</b></p>");
        else
            sb.Append("<h3>Possible duplicate</h3><p>").Append(E(note)).Append(" This USB keeps working; settle it when you can.</p>");
        if (other != null)
        {
            string open = "/dashboard/usbs/" + U((string)other["registration_id"]);
            sb.Append("<h4>The existing registration</h4>").Append(RegistrationFacts(other, otherItms))
              .Append("<p class=\"acts\">").Append(mayManage ? "<a class=\"btn primary\" href=\"" + open + "/edit\">Edit existing registration</a> " : "").Append("<a class=\"btn\" href=\"").Append(open).Append("\">Open it</a></p>");
        }
        if (held && mayManage)
        {
            sb.Append("<h4>How to settle it</h4><ul><li><b>Same stick:</b> keep the existing registration. Create an enrollment code on its page and enter it in the Laptop Tool on this stick, then archive this second registration: ")
              .Append("<a href=\"/dashboard/usbs/").Append(U(id)).Append("/action?do=retire\">Archive ").Append(E(id)).Append("</a>.</li>")
              .Append("<li><b>The stick should use this registration from now on:</b> archive the existing registration first, then press Accept the stick now in use below.</li>")
              .Append("<li><b>A different stick that reports the same serial number:</b> record that here, and the hold ends.</li></ul>")
              .Append(Form("/dashboard/usbs/" + U(id) + "/not-duplicate", csrf, Field("reason", "How do you know it is a different USB?", "", "required maxlength=\"200\" size=\"40\""), "This is a different USB", "",
                  "Record " + id + " as a different USB than " + (other == null ? "the other registration" : (string)other["registration_id"]) + "? Both will then be able to sync."));
        }
        else if (held) sb.Append("<p class=\"muted\">Only a Super Admin can settle a duplicate registration.</p>");
        return sb.Append("</div>").ToString();
    }

    /// <summary>Activation history of a USB: every enrollment code made for it and whether it was used. The codes themselves are never stored or shown.</summary>
    public static string UsbActivationHistory(List<Dictionary<string, object>> codes) =>
        "<h3 id=\"activation\">Activation history</h3>" + (codes.Count == 0 ? "<p class=\"empty\">No enrollment code has been made for this USB.</p>"
            : Table(codes, (k, r) => k == "state" ? StatePill((string)r[k] == "USED" ? ("Used", "ok") : (string)r[k] == "OPEN" ? ("Open", "warn") : ("Expired, not used", "")) : null,
                ("created_at", "Code made"), ("created_by", "By"), ("expires_at", "Valid until"), ("state", "State"), ("used_at", "Used"), ("used_from", "Used from"))) +
        "<p class=\"muted\">Each use of a code starts a new credential generation for the same USB id. Status changes, revocations and re-activations are in the history below.</p>";

    /// <summary>Edit an existing registration: what an administrator entered for it and its ITMS submission access, in one form.</summary>
    public static string UsbEdit(Dictionary<string, object> u, string csrf, string message, bool good, IEnumerable<Dictionary<string, object>> departments, List<Dictionary<string, object>> available,
        (string Reason, Dictionary<string, object> Connection) readiness, bool mayManage)
    {
        string id = (string)u["registration_id"], status = (string)u["status"], open = "/dashboard/usbs/" + U(id), mine = u.GetValueOrDefault("integration_code") as string ?? "", dept = u["department"] as string ?? "";
        var sb = new StringBuilder("<h2>Edit registration ").Append(UsbIdChip(id)).Append("</h2>").Append(Notice(message, good)).Append("<p><a href=\"").Append(open).Append("\">Back to the USB</a></p>");
        if (!mayManage) return sb.Append("<p class=\"bad notice\" role=\"alert\">").Append(HubIcons.Svg("bad")).Append("<span>Only a Super Admin can edit a USB registration.</span></p>").ToString();
        if (status == "RETIRED") return sb.Append("<p class=\"bad notice\" role=\"alert\">").Append(HubIcons.Svg("bad")).Append("<span>This USB is archived (retired) and cannot be edited. Its record and history are kept.</span></p>").ToString();
        var now = readiness.Connection;
        var options = available.Select(p => ((string)p["code"], p["name"] + " (" + ((string)p["environment"]).ToUpperInvariant() + ")")).ToList();
        if (now != null && options.All(o => o.Item1 != mine)) options.Insert(0, (mine, now["name"] + " (" + ((string)now["environment"]).ToUpperInvariant() + ", switched off)"));
        options.Add((NoItmsValue, NoItmsText));
        var deptList = (departments ?? Enumerable.Empty<Dictionary<string, object>>()).Where(d => d.GetValueOrDefault("active") is true || (string)d["code"] == dept).ToList();
        string inner = Field("name", "USB name", u["label"] as string ?? "", "required maxlength=\"60\"") +
            "<label><span class=\"lt\">Home department <span class=\"opt\">(optional)</span></span> <select name=\"department\"><option value=\"\">None (any department)</option>" +
            string.Concat(deptList.Select(d => "<option value=\"" + E(d["code"]) + "\"" + ((string)d["code"] == dept ? " selected" : "") + ">" + E(d["name"]) + "</option>")) + "</select></label> " +
            Choice("connection", "ITMS submission access", options, mine.Length == 0 ? NoItmsValue : mine) +
            "<p class=\"hint\">The ITMS website this USB sends laptops to, or no permission. A change applies at the USB's next sync. Laptops waiting on the USB for an earlier website are never moved to a new one.</p>" +
            Optional("notes", "Notes", u.GetValueOrDefault("notes") as string ?? "", "maxlength=\"500\" size=\"60\"") + RequiredNote;
        sb.Append(Form(open + "/edit", csrf, inner, "Save changes", "block stack", "Save the changes to " + id + "? The id, credential and history stay as they are."));
        sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"row\">USB id</th><td>").Append(E(id)).Append(" <span class=\"muted\">permanent, cannot be edited</span></td></tr>")
          .Append("<tr><th scope=\"row\">Status</th><td>").Append(Status(status)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Sending now</th><td>").Append(ItmsListPill(readiness.Reason)).Append(' ').Append(E(ItmsReadiness.Message(readiness.Reason))).Append("</td></tr></table></div>");
        sb.Append("<h3>Status and credential</h3><p class=\"acts\">");
        foreach (string a in UsbActionsFor(status))
            sb.Append("<a class=\"btn").Append(a is "retire" or "revoke" or "lost" ? " danger" : "").Append("\" href=\"").Append(open).Append("/action?do=").Append(a).Append("\">").Append(E(UsbActionLabel(a))).Append("</a> ");
        return sb.Append("</p><p class=\"muted\">Each of these asks for a reason and a confirmation. Every change is written to the USB's history and the audit log.</p>").ToString();
    }

    /// <summary>The words USB Management uses for the lifecycle actions (2.15.0): Enable, Disable, Revoke, Archive.</summary>
    internal static string UsbActionLabel(string action) => action switch
    {
        "suspend" => "Disable (suspend)", "activate" => "Enable (make active)", "retire" => "Archive (retire)", "revoke" => "Revoke credential", "lost" => "Mark lost", _ => action,
    };
}
