using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: the pages of Laptop Traceability and Employee Activity, and their actions.
/// Reading is for every signed-in administrator. Everything that changes something or uses a stored ITMS key is a
/// POST under /dashboard/trace/ and is Super Admin only (see <see cref="DashboardAuth.SuperAdminOnly"/>): asking
/// ITMS, linking an ITMS laptop by hand, recording a resolution, sending a reference, attaching held records and
/// running the backfill.
/// </summary>
public static class TraceRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        // The message goes into the query, which stands before the part after "#" (the place on the page to jump to).
        static IResult Told(string path, bool good, string text)
        {
            int hash = path.IndexOf('#');
            string page = hash < 0 ? path : path.Substring(0, hash), anchor = hash < 0 ? "" : path.Substring(hash);
            return Results.Redirect(page + (page.Contains('?') ? "&" : "?") + "ok=" + (good ? "1" : "0") + "&msg=" + Uri.EscapeDataString(text) + anchor);
        }
        static string At(Guid id, string anchor = "") => "/dashboard/trace/" + id + anchor;
        static IResult SuperAdminPage() => DashboardPages.Error(403, "Super Admin only", "Only a Super Admin can do this. Nothing was changed.");

        // The search box at the top of every page: an identifier that points to exactly one laptop opens its history;
        // anything else goes to the inspection search as before (it also finds employees and USBs).
        web.MapGet("/find", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            string q = V2.Q(ctx, "q") ?? "";
            string one = q.Length == 0 ? null : await TraceStore.ExactOneAsync(c, q);
            return Results.Redirect(one != null ? "/dashboard/trace/" + one : "/dashboard/inspections" + (q.Length == 0 ? "" : "?q=" + Uri.EscapeDataString(q)));
        }));

        web.MapGet("/trace", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            string q = V2.Q(ctx, "q") ?? "";
            var found = await TraceStore.SearchAsync(c, q);
            var exact = found.Where(f => f.Exact).ToList();
            if (exact.Count == 1 && V2.Q(ctx, "list") == null) return Results.Redirect("/dashboard/trace/" + exact[0].LaptopId);
            return DashboardPages.Page("Laptop Traceability", HubPages.Notice(Msg(ctx), Good(ctx)) + HubPages.TraceSearch(q, found, await TraceStore.HeldCountAsync(c), q.Length == 0 ? 0 : await TraceStore.HeldCountAsync(c, q),
                await Sql.RowsAsync(c, null, "SELECT l.laptop_id::text AS laptop_id, l.manufacturer, l.model, l.serial_number, l.last_seen_at FROM laptops l ORDER BY l.last_seen_at DESC LIMIT 15")), u);
        }));

        web.MapGet("/trace/{id:guid}", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var t = await TraceStore.LaptopAsync(c, id);
            if (t == null) return Results.NotFound();
            return DashboardPages.Page("Laptop history", HubPages.Notice(Msg(ctx), Good(ctx)) +
                HubPages.LaptopHistory(t, await LaptopWork.StateAsync(c, id), await TraceStore.GapsAsync(c, t), HubPages.TraceView.Read(ctx, tz), DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u)), u);
        }));

        web.MapGet("/trace/{id:guid}/attempts.csv", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var t = await TraceStore.LaptopAsync(c, id);
            if (t == null) return Results.NotFound();
            var rows = HubPages.TraceView.Read(ctx, tz).Apply(t.Attempts);
            foreach (var r in rows) r["duration"] = r["duration_s"] is long s ? s.ToString(CultureInfo.InvariantCulture) : "Not Recorded";
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "TEST_RECORDS_EXPORTED", "laptop:" + id, "", rows.Count + " rows", "dashboard", null);
            return HubCsv.File("laptop-tests-" + (((string)t.Laptop["serial_number"]).Length > 0 ? HubPages.FileSafe((string)t.Laptop["serial_number"]) : id.ToString()) + ".csv", rows, HubPages.AttemptCsvColumns);
        }));

        web.MapGet("/trace/record/{attempt:long}", (HttpContext ctx, long attempt, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var a = await TraceStore.RecordAsync(c, attempt);
            return a == null ? Results.NotFound() : DashboardPages.Page("Test record", HubPages.TestRecord(a), u);
        }));

        // ---- ITMS: ask now, link by hand, record a resolution, send a reference (Super Admin)
        web.MapPost("/trace/{id:guid}/itms/refresh", (HttpContext ctx, Guid id, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await ItmsTraceability.RefreshAsync(c, http.Client, id, f["connection"], "MANUAL", u, ctx.RequestAborted);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "ITMS_HISTORY_REFRESHED", "laptop:" + id, "", r.Ok ? "answered" : r.Error, "connection " + f["connection"], null);
            return Told(At(id, "#itms"), r.Ok, r.Text);
        }));
        web.MapPost("/trace/{id:guid}/itms/link", (HttpContext ctx, Guid id, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            string stock = f["stock_id"].ToString().Trim();
            if (stock.Length < 2 || stock.Length > 60) return Told(At(id, "#itms"), false, "Enter the Stock ID of the laptop in ITMS.");
            var r = await ItmsTraceability.RefreshAsync(c, http.Client, id, f["connection"], "MANUAL", u, ctx.RequestAborted, manualStockId: stock);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "ITMS_LAPTOP_LINKED", "laptop:" + id, "", r.Ok && r.Laptops > 0 ? "linked" : r.Ok ? "not found" : r.Error, "connection " + f["connection"] + ", Stock ID " + stock, null);
            return Told(At(id, "#itms"), r.Ok && r.Laptops > 0, !r.Ok ? r.Text : r.Laptops == 0 ? "ITMS has no laptop with Stock ID " + stock + " on that website. Nothing was linked." : "Linked to the ITMS laptop with Stock ID " + stock + ". Its ITMS history is shown below.");
        }));
        web.MapPost("/trace/{id:guid}/resolve", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(id, "#itms"), await ItmsTraceability.RecordResolutionAsync(c, id, f["connection"], f["field"], f["resolution"], f["note"], u), "Recorded. Neither value was changed, in the Hub or in ITMS.")));

        web.MapGet("/trace/{id:guid}/send", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return SuperAdminPage();
            var t = await TraceStore.LaptopAsync(c, id);
            if (t == null) return Results.NotFound();
            string[] dest = (V2.Q(ctx, "dest") ?? "").Split('|');
            var (fields, site, error) = await ItmsTraceability.BuildReferenceAsync(c, id, dest[0], dest.Length > 1 ? dest[1] : "", V2.Q(ctx, "kind"), V2.Q(ctx, "title"), V2.Q(ctx, "note"), u);
            if (error != null) return Told(At(id, "#send"), false, error);
            return DashboardPages.Page("Send to ITMS", HubPages.ReferenceConfirm(t.Laptop, fields, site, DashboardAuth.Csrf(ctx)), u);
        }));
        web.MapPost("/trace/{id:guid}/send", (HttpContext ctx, Guid id, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            if (f["confirm"] != "yes") return Told(At(id, "#send"), false, "Nothing was sent: the sending was not confirmed.");
            var r = await ItmsTraceability.SendReferenceAsync(c, http.Client, id, f["connection"], f["device_id"], f["environment"], f["kind"], f["title"], f["note"], u, ctx.RequestAborted);
            string ok = r.Status >= 300 ? "" : r.Body.GetValueOrDefault("already_sent") is true ? "This reference was sent before. Nothing was sent again."
                : r.Body.GetValueOrDefault("already_recorded") is true ? "ITMS had this reference already. Nothing was stored twice." : "ITMS received the reference.";
            return back(At(id, "#send"), r, ok);
        }));

        // ---- records held because their laptop is not identified
        web.MapGet("/trace/held", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            int pg = HardwarePages.PageNumber(ctx);
            var (rows, total) = await TraceStore.HeldAsync(c, TraceStore.PageSize, (pg - 1) * TraceStore.PageSize);
            return DashboardPages.Page("Records held for review", HubPages.Notice(Msg(ctx), Good(ctx)) + HubPages.HeldRecords(rows, DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u),
                HardwarePages.Pager("/dashboard/trace/held", pg, TraceStore.PageSize, rows.Count, total)), u);
        }));
        web.MapPost("/trace/held/recheck", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            int n = await TestAttemptStore.AttachHeldBySerialAsync(c);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "TEST_RECORDS_RECHECKED", "", "", n + " attached by serial number", "", null);
            return Told("/dashboard/trace/held", true, n == 0 ? "Checked. No held record has a serial number that points to exactly one laptop." : n + " held records now belong to a laptop: their serial number points to exactly one.");
        }));
        web.MapPost("/trace/held/{attempt:long}/attach", (HttpContext ctx, long attempt, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            string one = await TraceStore.ExactOneAsync(c, f["laptop"].ToString().Trim());
            if (one == null) return Told("/dashboard/trace/held", false, "\"" + f["laptop"] + "\" does not point to exactly one laptop. Enter its full serial number or its Hub laptop ID. Nothing was attached.");
            return back("/dashboard/trace/held", await TestAttemptStore.AttachHeldAsync(c, attempt, Guid.Parse(one), f["note"], u), "Attached. The records now show on the laptop's history, marked as attached by an administrator.");
        }));

        // ---- backfill
        web.MapGet("/trace/backfill", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
            DashboardPages.Page("Backfill", HubPages.Notice(Msg(ctx), Good(ctx)) + HubPages.Backfill(await TraceBackfill.RunsAsync(c),
                await Sql.RowsAsync(c, null,
                    @"SELECT origin, count(*) AS records, count(*) FILTER (WHERE superseded_by_attempt IS NOT NULL) AS superseded, count(*) FILTER (WHERE laptop_id IS NULL) AS held,
                             count(*) FILTER (WHERE attribution_level = 'PER_TEST') AS per_test, count(*) FILTER (WHERE attribution_level = 'SESSION_OPERATOR') AS session_level,
                             count(*) FILTER (WHERE attribution_level = 'INSPECTION_LEVEL') AS inspection_level, count(*) FILTER (WHERE time_source = 'INSPECTION') AS without_time
                      FROM test_attempts GROUP BY origin ORDER BY origin"),
                (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM inspections"), (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM test_results"),
                DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u)), u)));
        web.MapPost("/trace/backfill", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var run = await TraceBackfill.StepAsync(c, u, TimeSpan.FromSeconds(20));
            string state = run == null ? "" : (string)run["state"];
            return Told("/dashboard/trace/backfill", state is "FINISHED" or "PAUSED" or "RUNNING",
                state == "FINISHED" ? "The backfill finished. Its report is below." : state == "PAUSED" ? "The backfill worked for 20 seconds and paused. Press Continue to go on from where it stopped."
                : state == "RUNNING" ? "A backfill is running already. Reload this page in a moment." : "The backfill stopped with an error. What it stored so far is kept; it can be started again.");
        }));
        web.MapGet("/trace/backfill/{run:long}.csv", (HttpContext ctx, long run, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var rows = await Sql.RowsAsync(c, null, "SELECT kind, source_ref, test_id, serial_number, note FROM traceability_backfill_items WHERE run_id = @r ORDER BY item_id LIMIT " + TraceStore.MaxCsvRows, ("r", run));
            var totals = (await Sql.RowsAsync(c, null, "SELECT * FROM traceability_backfill_runs WHERE run_id = @r", ("r", run))).FirstOrDefault();
            if (totals == null) return Results.NotFound();
            foreach (var (key, label) in HubPages.BackfillCounts)
                rows.Insert(0, new() { ["kind"] = "TOTAL", ["source_ref"] = label, ["test_id"] = "", ["serial_number"] = "", ["note"] = Convert.ToString(totals[key], CultureInfo.InvariantCulture) });
            return HubCsv.File("traceability-backfill-" + run + ".csv", rows, ("kind", "Kind"), ("source_ref", "Source"), ("test_id", "Test"), ("serial_number", "Serial number"), ("note", "Note"));
        }));

        // ---- Employee Activity
        web.MapGet("/employee-activity", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var f = TraceStore.ActivityFilter.Read(k => V2.Q(ctx, k));
            int pg = HardwarePages.PageNumber(ctx);
            string path = "/dashboard/employee-activity" + (f.Query.Length > 0 ? "?" + f.Query : "");
            if (f.Who.Length == 0)
            {
                var people = await TraceStore.PeopleTotalsAsync(c, f, tz, TraceStore.PageSize, (pg - 1) * TraceStore.PageSize);
                return DashboardPages.Page("Employee Activity", HubPages.EmployeeActivityList(f, people, HardwarePages.Pager(path, pg, TraceStore.PageSize, people.Count, people.Count == 0 ? 0 : (long)people[0]["total"])), u);
            }
            var (ids, names, directory) = await TraceStore.PeopleAsync(c, f.Who);
            var attempts = await TraceStore.ActivityAttemptsAsync(c, f, tz, ids, names, TraceStore.PageSize, (pg - 1) * TraceStore.PageSize);
            return DashboardPages.Page("Employee Activity", HubPages.EmployeeActivity(f, directory, await TraceStore.ActivityTotalsAsync(c, f, tz, ids, names), attempts,
                await TraceStore.ActivityDecisionsAsync(c, f, tz, ids, names), await TraceStore.ActivitySessionsAsync(c, f, tz, ids, names),
                HardwarePages.Pager(path, pg, TraceStore.PageSize, attempts.Count, attempts.Count == 0 ? 0 : (long)attempts[0]["total"])), u);
        }));
        web.MapGet("/employee-activity.csv", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var f = TraceStore.ActivityFilter.Read(k => V2.Q(ctx, k));
            if (f.Who.Length == 0)
            {
                var people = await TraceStore.PeopleTotalsAsync(c, f, tz, 5000, 0);
                await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "EMPLOYEE_ACTIVITY_EXPORTED", "", "", people.Count + " rows", "dashboard", null);
                return HubCsv.File("employee-activity.csv", people, ("name", "Name as recorded"), ("who", "Employee reference or ID"), ("attempts", "Test records"), ("pass", "Pass"), ("fail", "Fail"), ("not_tested", "Not tested"),
                    ("other", "Other results"), ("laptops", "Laptops"), ("per_test", "Recorded per test"), ("first_at", "First"), ("last_at", "Last"));
            }
            var (ids, names, _) = await TraceStore.PeopleAsync(c, f.Who);
            var rows = await TraceStore.ActivityAttemptsAsync(c, f, tz, ids, names, TraceStore.MaxCsvRows, 0);
            foreach (var r in rows) r["duration"] = r["duration_s"] is long s ? s.ToString(CultureInfo.InvariantCulture) : "Not Recorded";
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "EMPLOYEE_ACTIVITY_EXPORTED", f.Who, "", rows.Count + " rows", "dashboard", null);
            return HubCsv.File("employee-activity-" + HubPages.FileSafe(f.Who) + ".csv", rows, HubPages.AttemptCsvColumns.Where(x => x.Key != "attempt_no").ToArray());
        }));

        // ---- the scheduled refresh of one connection (the address is under /connect/, which is Super Admin only)
        web.MapPost("/connect/{code}/history-refresh", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/connect/" + Uri.EscapeDataString(code), await ItmsTraceability.SetScheduleAsync(c, code, f["enabled"] == "true", f["minutes"], u),
                f["enabled"] == "true" ? "Saved. The Hub now asks this ITMS website for laptop history on its own." : "Saved. The Hub asks this ITMS website for laptop history only when someone presses Refresh.")));
    }
}

public static partial class HubPages
{
    private const string NotRecorded = "<span class=\"muted\">Not Recorded</span>";
    private static string OrNot(object v) => v == null || (v is string s && s.Trim().Length == 0) ? NotRecorded : E(v);
    public static string FileSafe(string s) => new string((s ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').Take(60).ToArray());

    public static readonly (string Key, string Label)[] AttemptCsvColumns =
    {
        ("serial_number", "Serial number"), ("manufacturer", "Manufacturer"), ("model", "Model"), ("test_id", "Test ID"), ("test_name", "Test"), ("kind", "Kind"), ("category", "Category"), ("attempt_no", "Attempt"),
        ("status", "Result as recorded"), ("deleted", "Deleted on the laptop"), ("tester_name", "Tester name as recorded"), ("tester_employee_ref", "Employee reference"), ("tester_employee_id", "Employee ID"),
        ("attribution_level", "Attribution"), ("department", "Department"), ("started_at", "Started (UTC)"), ("completed_at", "Completed (UTC)"), ("time_source", "Time taken from"), ("duration", "Duration in seconds"),
        ("comment", "Remarks"), ("details", "Details"), ("session_id", "Session"), ("session_number", "Session number"), ("origin", "Source"), ("usb_registration_id", "USB"), ("tool_version", "Tool version"),
        ("inspection_id", "Inspection ID"), ("event_id", "Record ID"), ("received_at", "Received by the Hub (UTC)"),
    };

    public static string AttributionLabel(string level) => level switch
    {
        "PER_TEST" => "Per test", "SESSION_OPERATOR" => "Session operator", "INSPECTION_LEVEL" => "Inspection level", _ => level,
    };
    private static string AttributionTitle(string level) => level switch
    {
        "PER_TEST" => "The tester was recorded on this test itself.",
        "SESSION_OPERATOR" => "No tester was recorded on this test. Shown is the person signed in on the laptop when the result was saved.",
        "INSPECTION_LEVEL" => "No tester was recorded on this test. Shown is the person who sealed the inspection, who may or may not have done this test.",
        _ => "",
    };
    public static string OriginLabel(string origin) => origin switch
    {
        "LIVE" => "Laptop Tool", "BACKFILL_JOURNAL" => "Laptop Tool (journal, sent later)", "BACKFILL_CARRIER" => "Laptop Tool (kept on the USB, sent later)",
        "BACKFILL_SEALED" => "Sealed inspection (copied by the Hub)", "BACKFILL_LEGACY" => "Older server records (copied by the Hub)", _ => origin,
    };
    private static string Duration(object seconds)
    {
        if (seconds is not long s) return NotRecorded;
        return s < 60 ? s + " s" : s < 3600 ? s / 60 + " min " + (s % 60).ToString("00", CultureInfo.InvariantCulture) + " s" : s / 3600 + " h " + (s % 3600 / 60).ToString("00", CultureInfo.InvariantCulture) + " min";
    }
    private static string Tester(Dictionary<string, object> a)
    {
        string name = a["tester_name"] as string, who = a["tester_employee_ref"] as string ?? a["tester_employee_id"] as string;
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(who)) return NotRecorded;
        string link = "/dashboard/employee-activity?q=" + U(string.IsNullOrEmpty(who) ? name : who);
        return "<a href=\"" + link + "\">" + (string.IsNullOrEmpty(name) ? E(who) : E(name)) + "</a>" + (string.IsNullOrEmpty(who) || string.IsNullOrEmpty(name) ? "" : "<br><span class=\"muted mono\">" + E(who) + "</span>");
    }
    private static string ResultPill(Dictionary<string, object> a) =>
        Status(a["status"]) + (a["deleted"] is true ? " <span class=\"pill warn\" title=\"The row was deleted on the laptop after it was recorded. The record is kept.\">Deleted on the laptop</span>" : "");
    private static string TimeCell(Dictionary<string, object> a) =>
        a["completed_at"] == null ? "<span class=\"muted\">Not completed</span>" : E(a["completed_at"]) + ((string)a["time_source"] == "INSPECTION" ? "<br><span class=\"muted\" title=\"The test has no time of its own. This is when the inspection was completed.\">time of the inspection</span>" : "");
    private static string RecordLink(Dictionary<string, object> a) =>
        "<a href=\"/dashboard/trace/record/" + a["attempt_id"] + "\" title=\"The record as the Hub received it\">Record</a>" +
        (a["inspection_id"] is string i ? " · <a href=\"/dashboard/inspections/" + E(i) + "\">Inspection</a>" : "");

    // ================================================================ search

    public static string TraceSearch(string q, List<TraceStore.Found> found, long held, long heldForQuery, List<Dictionary<string, object>> recent)
    {
        var sb = new StringBuilder("<h2>Laptop Traceability</h2><p class=\"lead\">Find a laptop and open its full history: every test attempt, who did it and when, the QC decisions, the hardware, and what ITMS knows about it.</p>");
        sb.Append("<form class=\"filters\" method=\"get\" action=\"/dashboard/trace\" role=\"search\"><label>Find a laptop <input type=\"search\" name=\"q\" value=\"").Append(HubText.Raw(q))
          .Append("\" maxlength=\"100\" size=\"44\" autofocus placeholder=\"Serial number, Stock ID, laptop ID, inspection ID or model\"></label> <button>Search</button>")
          .Append(q.Length == 0 ? "" : "<a class=\"btn\" href=\"/dashboard/trace\">Clear</a>").Append("</form>");
        sb.Append("<p class=\"muted\">Start with the serial number. Also found: the Hub laptop ID, an inspection ID, the system UUID or board serial number, and the ITMS laptop ID or Stock ID of laptops whose ITMS history has been fetched. A model name only lists candidates.</p>");
        if (held > 0) sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>").Append(held).Append(held == 1 ? " test record is" : " test records are")
            .Append(" held because the laptop could not be identified. <a href=\"/dashboard/trace/held\">Review held records</a></span></div>");
        if (q.Length > 0)
        {
            if (q.Length < 2) sb.Append("<div class=\"empty\">Enter at least two characters.</div>");
            else if (found.Count == 0) sb.Append("<div class=\"empty\">No laptop matches \"").Append(E(q)).Append("\".").Append(heldForQuery > 0 ? " " + heldForQuery + " held test records carry this serial number: see Records held for review." : "").Append("</div>");
            else
            {
                var exact = found.Where(f => f.Exact).ToList(); var others = found.Where(f => !f.Exact).ToList();
                string Rows(IEnumerable<TraceStore.Found> list) => Table(list.Select(f => new Dictionary<string, object>
                    { ["serial_number"] = f.Serial, ["laptop"] = f.Manufacturer + " " + f.Model, ["why"] = f.Why, ["last_seen_at"] = f.LastSeen, ["laptop_id"] = f.LaptopId }),
                    (k, r) => k switch
                    {
                        "serial_number" => "<a href=\"/dashboard/trace/" + E(r["laptop_id"]) + "\"><b>" + (((string)r[k]).Length == 0 ? "No serial number" : E(r[k])) + "</b></a>",
                        "actions" => "<a class=\"btn\" href=\"/dashboard/trace/" + E(r["laptop_id"]) + "\">Open history</a>",
                        _ => null,
                    }, ("serial_number", "Serial number"), ("laptop", "Laptop"), ("why", "Matched by"), ("last_seen_at", "Last seen"), ("actions", ""));
                if (exact.Count > 0) sb.Append("<h3>Exact matches</h3>").Append(Rows(exact));
                if (others.Count > 0) sb.Append("<h3>").Append(exact.Count > 0 ? "Other candidates" : "Candidates").Append("</h3><p class=\"muted\">These match only part of the serial number or the model. Check the serial number before you open one.</p>").Append(Rows(others));
                if (found.Count >= 50) sb.Append("<p class=\"muted\">Only the first 50 are shown. Enter more of the serial number to narrow it down.</p>");
            }
        }
        else if (recent.Count > 0)
        {
            sb.Append("<h3>Recently seen laptops</h3>").Append(Table(recent, (k, r) => k switch
            {
                "serial_number" => "<a href=\"/dashboard/trace/" + E(r["laptop_id"]) + "\"><b>" + (((string)r[k]).Length == 0 ? "No serial number" : E(r[k])) + "</b></a>",
                "laptop" => E(r["manufacturer"] + " " + r["model"]),
                _ => null,
            }, ("serial_number", "Serial number"), ("laptop", "Laptop"), ("last_seen_at", "Last seen")));
        }
        return sb.ToString();
    }

    // ================================================================ one laptop

    /// <summary>The filters and pages of the history page, read from the address.</summary>
    public sealed record TraceView(string Category, string Result, string Tester, string From, string To, string Test, int AttemptPage, string Source, string Group, int TimelinePage, string Zone)
    {
        public static TraceView Read(HttpContext ctx, string tz)
        {
            static string Day(string s) => DateOnly.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
            static int Page(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 100000) : 1;
            return new((V2.Q(ctx, "cat") ?? "").ToUpperInvariant(), TestAttemptStore.NormalStatus(V2.Q(ctx, "result")), V2.Q(ctx, "tester") ?? "", Day(V2.Q(ctx, "from")), Day(V2.Q(ctx, "to")), V2.Q(ctx, "test") ?? "",
                Page(V2.Q(ctx, "ap")), V2.Q(ctx, "tsrc") ?? "", V2.Q(ctx, "tgrp") ?? "", Page(V2.Q(ctx, "tp")), tz);
        }

        public bool Filtered => (Category + Result + Tester + From + To + Test).Length > 0;

        private string LocalDay(string iso)
        {
            if (!BBTech.Core.Records.RecordTime.TryParse(iso ?? "", out DateTime utc)) return "";
            try { return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(Zone)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException) { return utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        }

        /// <summary>The attempts the filters leave. Attempt numbers were given before filtering, so they stay the same.</summary>
        public List<Dictionary<string, object>> Apply(List<Dictionary<string, object>> attempts) => attempts.Where(a =>
            (Category.Length == 0 || (string)a["category"] == Category || (string)a["kind"] == Category) &&
            (Result.Length == 0 || (string)a["status"] == Result) &&
            (Tester.Length == 0 || new[] { a["tester_name"], a["tester_employee_ref"], a["tester_employee_id"] }.Any(v => v is string s && s.Contains(Tester, StringComparison.OrdinalIgnoreCase))) &&
            (Test.Length == 0 || ((string)a["test_id"]).Contains(Test, StringComparison.OrdinalIgnoreCase) || ((string)a["test_name"]).Contains(Test, StringComparison.OrdinalIgnoreCase)) &&
            (From.Length == 0 || string.CompareOrdinal(LocalDay(TraceStore.Time(a)), From) >= 0) &&
            (To.Length == 0 || string.CompareOrdinal(LocalDay(TraceStore.Time(a)), To) <= 0)).ToList();

        public bool InRange(string iso) => (From.Length == 0 || string.CompareOrdinal(LocalDay(iso), From) >= 0) && (To.Length == 0 || string.CompareOrdinal(LocalDay(iso), To) <= 0);

        public string Query(string drop = "", params (string Key, string Value)[] set)
        {
            var all = new List<(string Key, string Value)>
            {
                ("cat", Category), ("result", Result), ("tester", Tester), ("from", From), ("to", To), ("test", Test), ("ap", AttemptPage > 1 ? AttemptPage.ToString(CultureInfo.InvariantCulture) : ""),
                ("tsrc", Source), ("tgrp", Group), ("tp", TimelinePage > 1 ? TimelinePage.ToString(CultureInfo.InvariantCulture) : ""),
            };
            var keys = set.Select(s => s.Key).Append(drop).ToHashSet();
            var parts = all.Where(x => !keys.Contains(x.Key)).Concat(set).Where(x => x.Value.Length > 0).Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value));
            string q = string.Join("&", parts);
            return q.Length == 0 ? "" : "?" + q;
        }
    }

    private static string PageLinks(string basePath, TraceView v, string param, int page, int total, int size, string anchor)
    {
        int pages = Math.Max(1, (total + size - 1) / size);
        if (pages <= 1) return "";
        string Link(int n, string text) => "<a class=\"btn\" href=\"" + E(basePath + v.Query(param, (param, n > 1 ? n.ToString(CultureInfo.InvariantCulture) : "")) + anchor) + "\">" + text + "</a>";
        return "<p class=\"pager\">" + (page > 1 ? Link(page - 1, "Previous") : "") + " <span class=\"muted\">Page " + page + " of " + pages + " (" + total + " in all)</span> " + (page < pages ? Link(page + 1, "Next") : "") + "</p>";
    }

    public static string LaptopHistory(TraceStore.LaptopTrace t, Dictionary<string, object> work, List<TraceStore.SessionGap> gaps, TraceView v, string csrf, bool mayManage)
    {
        var l = t.Laptop;
        string id = (string)l["laptop_id"], path = "/dashboard/trace/" + id;
        var sum = TraceStore.Summarize(t);
        var sb = new StringBuilder();
        string title = ((string)l["manufacturer"] + " " + (string)l["model"]).Trim();
        sb.Append("<p class=\"crumb\"><a href=\"/dashboard/trace\">Laptop Traceability</a></p><h2>").Append(title.Length == 0 ? "Laptop" : E(title)).Append("</h2><p class=\"lead\">Serial number <b class=\"mono\">")
          .Append(((string)l["serial_number"]).Length == 0 ? "Not Recorded" : E(l["serial_number"])).Append("</b>. Everything recorded about this laptop, from every source, each shown with where it comes from.</p>");
        sb.Append("<p class=\"tracenav\"><a href=\"#overview\">Overview</a><a href=\"#tests\">Tests</a><a href=\"#hardware\">Hardware</a><a href=\"#missing\">Tests without a record</a><a href=\"#qc\">QC and accountability</a>")
          .Append("<a href=\"#timeline\">Timeline</a><a href=\"#itms\">ITMS</a><a href=\"#send\">Send to ITMS</a><a href=\"#log\">Log</a></p>");
        sb.Append("<p><a class=\"btn\" href=\"/dashboard/laptops/").Append(id).Append("\">Work status and actions</a> <a class=\"btn\" href=\"/dashboard/hardware/").Append(id).Append("\">Hardware history</a> <a class=\"btn\" href=\"")
          .Append(E(path + "/attempts.csv" + v.Query("ap"))).Append("\">Export tests (CSV)</a></p>");

        Overview(sb, t, work, sum);
        Tests(sb, t, v, path, sum);
        Hardware(sb, t, id);
        Missing(sb, t, gaps);
        Accountability(sb, t, work);
        TimelineSection(sb, t, v, path);
        ItmsPanel(sb, t, id, csrf, mayManage);
        SendSection(sb, t, id, mayManage);
        LogSection(sb, t);
        return sb.ToString();
    }

    private static void Row(StringBuilder sb, string label, string html, string source = "") =>
        sb.Append("<tr><th scope=\"row\">").Append(E(label)).Append("</th><td>").Append(html).Append("</td><td class=\"muted\">").Append(E(source)).Append("</td></tr>");

    private static void Overview(StringBuilder sb, TraceStore.LaptopTrace t, Dictionary<string, object> work, TraceStore.Summary sum)
    {
        var l = t.Laptop;
        var latest = t.Inspections.LastOrDefault(i => i["is_latest"] is true);
        string Any(string key) => t.Inspections.Select(i => i[key] as string).LastOrDefault(x => !string.IsNullOrWhiteSpace(x));
        sb.Append("<section id=\"overview\"><h3>Overview</h3><div class=\"tablewrap\"><table class=\"facts\"><tr><th scope=\"col\">What</th><th scope=\"col\">Value</th><th scope=\"col\">Source</th></tr>");
        Row(sb, "Serial number", OrNot(l["serial_number"]), "Read from the hardware by the Laptop Tool");
        Row(sb, "Manufacturer", OrNot(l["manufacturer"]), "Laptop Tool");
        Row(sb, "Model", OrNot(l["model"]), "Laptop Tool");
        Row(sb, "System UUID", OrNot(Any("system_uuid")), "Laptop Tool (sealed inspection)");
        Row(sb, "Board serial number", OrNot(Any("board_serial")), "Laptop Tool (sealed inspection)");
        Row(sb, "Hub laptop ID", "<span class=\"mono\">" + E(l["laptop_id"]) + "</span>", "Hub");
        Row(sb, "Identified by", HubText.PlainHtml(l["identity_method"]), "Hub");
        Row(sb, "First seen", OrNot(l["first_seen_at"]), "Hub");
        Row(sb, "Last seen", OrNot(l["last_seen_at"]), "Hub");
        Row(sb, "Work status in the Hub", work == null ? NotRecorded : E(LaptopWork.Label((string)work["status"])), "Hub");
        Row(sb, "Latest hardware inspection", work?["hardware_at"] == null ? NotRecorded : Status(work["hardware_outcome"]) + " " + E(work["hardware_at"]) + " by " + OrNot(work["hardware_by"]), "Laptop Tool (sealed inspection)");
        Row(sb, "Latest Departmental QC decision", work?["qc_at"] == null ? NotRecorded : Status(work["qc_outcome"]) + " " + E(work["qc_at"]) + " by " + OrNot(work["qc_by"]), "Laptop Tool (sealed inspection)");
        Row(sb, "E-commerce Final QC in the Hub", work?["final_at"] == null ? NotRecorded : Status(work["final_outcome"]) + " " + E(work["final_at"]) + " by " + OrNot(work["final_by"]), "Hub");
        Row(sb, "USBs used", OrNot(string.Join(", ", t.Inspections.Select(i => i["usb_registration_id"] as string).Concat(t.Attempts.Select(a => a["usb_registration_id"] as string)).Where(x => !string.IsNullOrEmpty(x)).Distinct())), "Laptop Tool");
        Row(sb, "Tool versions", OrNot(string.Join(", ", t.Inspections.Select(i => i["tool_version"] as string).Concat(t.Attempts.Select(a => a["tool_version"] as string)).Where(x => !string.IsNullOrEmpty(x)).Distinct())), "Laptop Tool");
        if (t.Snapshots.Count == 0)
            Row(sb, "ITMS laptop ID, Stock ID, stage", t.Connections.Count == 0 ? NotRecorded : "<span class=\"muted\">Not fetched yet</span> <a href=\"#itms\">See ITMS</a>", "ITMS");
        foreach (var s in t.Snapshots)
        {
            string src = "ITMS: " + s["connection_name"] + " (" + s["environment"] + "), fetched " + HubText.Times(s["last_fetched_at"] as string);
            Row(sb, "ITMS Stock ID", OrNot(s["stock_id"]), src);
            Row(sb, "ITMS laptop ID", "<span class=\"mono\">" + E(s["device_id"]) + "</span>", src);
            Row(sb, "ITMS stage", OrNot(s["itms_stage"]) + (s["lifecycle_stage"] is string ls ? " <span class=\"muted\">(" + E(ItmsLifecycle.LabelOf(ls) ?? ls) + ")</span>" : "") + (s["removed"] is true ? " <span class=\"pill warn\">Removed in ITMS</span>" : ""), src);
        }
        sb.Append("</table></div>");

        sb.Append("<div class=\"statline\"><div><b>").Append(sum.Sessions).Append("</b>inspection sessions</div><div><b>").Append(sum.SealedInspections).Append("</b>sealed inspections</div><div><b>").Append(sum.Tests)
          .Append("</b>different tests</div><div><b>").Append(sum.Attempts).Append("</b>test attempts").Append(sum.Deleted > 0 ? " <span class=\"muted\">(" + sum.Deleted + " deleted on the laptop)</span>" : "").Append("</div></div>");
        sb.Append("<p class=\"muted\">Latest result of each test (deleted attempts left out). Each result is counted as it was recorded: Not tested is not a pass.</p><div class=\"statline\">");
        void Count(string key, string label, string cls = "") => sb.Append("<div class=\"").Append(sum.Latest.GetValueOrDefault(key) > 0 ? cls : "").Append("\"><b>").Append(sum.Latest.GetValueOrDefault(key)).Append("</b>").Append(label).Append("</div>");
        Count("PASS", "Pass"); Count("FAIL", "Fail", "b"); Count("NOT_TESTED", "Not tested", "w"); Count("NA", "N/A"); Count("PENDING", "Pending", "w");
        foreach (var other in sum.Latest.Where(k => k.Key is not ("PASS" or "FAIL" or "NOT_TESTED" or "NA" or "PENDING")))
            sb.Append("<div><b>").Append(other.Value).Append("</b>").Append(E(HubText.Plain(other.Key))).Append("</div>");
        sb.Append("</div>");
        if (t.Attempts.Count == 0 && t.Inspections.Count > 0)
            sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>No test records are stored for this laptop yet, although it has sealed inspections. Run the backfill (Laptop Traceability, Backfill) to copy their tests in.</span></div>");
        else if (t.Attempts.Count > 0 && !t.Attempts.Any(TraceStore.FromTool))
            sb.Append("<p class=\"muted\">Only the tests kept in sealed inspections are known here: the last result of each test, attributed at inspection level unless the test names its tester. The earlier attempts exist only on the laptop until its USB synchronises with version 2.15 or later. Their absence means \"no data synced yet\", not \"never performed\".</p>");
        if (t.Superseded > 0) sb.Append("<p class=\"muted\">").Append(t.Superseded).Append(" copies from sealed inspections are not counted because the Laptop Tool sent the same attempts itself. They are kept.</p>");
        if (t.Conflicts > 0) sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>").Append(t.Conflicts).Append(" test records of this laptop arrived a second time with different content. The first version is kept and shown; the other is kept for comparison on the record's own page.</span></div>");
        sb.Append("</section>");
    }

    private static void Tests(StringBuilder sb, TraceStore.LaptopTrace t, TraceView v, string path, TraceStore.Summary sum)
    {
        sb.Append("<section id=\"tests\"><h3>Tests, attempt by attempt</h3>");
        if (t.Attempts.Count == 0) { sb.Append("<div class=\"empty\">No test record received.</div></section>"); return; }
        var statuses = t.Attempts.Select(a => (string)a["status"]).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        var categories = t.Attempts.Select(a => (string)a["category"]).Concat(t.Attempts.Where(a => !TraceStore.IsTest(a)).Select(a => (string)a["kind"])).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        sb.Append("<form class=\"filters\" method=\"get\" action=\"").Append(path).Append("#tests\">")
          .Append(Choice("cat", "Category", new[] { ("", "All") }.Concat(categories.Select(c => (c, HubText.Plain(c)))), v.Category))
          .Append(Choice("result", "Result", new[] { ("", "All") }.Concat(statuses.Select(s => (s, HubText.Plain(s)))), v.Result))
          .Append("<label>Test <input name=\"test\" value=\"").Append(HubText.Raw(v.Test)).Append("\" maxlength=\"80\" size=\"14\"></label> ")
          .Append("<label>Tester <input name=\"tester\" value=\"").Append(HubText.Raw(v.Tester)).Append("\" maxlength=\"80\" size=\"14\" placeholder=\"Name or ID\"></label> ")
          .Append("<label>From <input type=\"date\" name=\"from\" value=\"").Append(E(v.From)).Append("\"></label> <label>To <input type=\"date\" name=\"to\" value=\"").Append(E(v.To)).Append("\"></label> ")
          .Append("<button>Show</button>").Append(v.Filtered ? "<a class=\"btn\" href=\"" + path + "#tests\">Clear</a>" : "").Append("</form>");
        var rows = v.Apply(t.Attempts);
        rows.Reverse();   // newest first on screen
        if (t.AttemptsCut) sb.Append("<p class=\"muted\">Only the first ").Append(TraceStore.MaxAttemptsPerLaptop).Append(" records of this laptop are loaded.</p>");
        if (rows.Count == 0) { sb.Append("<div class=\"empty\">Nothing matches these filters.</div></section>"); return; }
        int page = Math.Min(v.AttemptPage, Math.Max(1, (rows.Count + TraceStore.PageSize - 1) / TraceStore.PageSize));
        sb.Append(Table(rows.Skip((page - 1) * TraceStore.PageSize).Take(TraceStore.PageSize), (k, a) => k switch
        {
            "test" => "<b>" + E(TraceStore.Name(a)) + "</b>" + ((string)a["kind"] == "TEST" ? "" : " <span class=\"tag\">" + HubText.PlainHtml(a["kind"]) + "</span>") +
                      "<br><span class=\"muted\">" + HubText.PlainHtml(a["category"]) + (a["required"] is bool req ? req ? " · required" : " · optional" : "") + "</span>",
            "attempt_no" => TraceStore.IsTest(a) ? a["attempt_no"] + " <span class=\"muted\">of " + a["attempts_of_test"] + "</span>" : "",
            "status" => ResultPill(a),
            "tester" => Tester(a),
            "attribution_level" => "<span title=\"" + E(AttributionTitle((string)a[k])) + "\">" + E(AttributionLabel((string)a[k])) + "</span>",
            "started_at" => a[k] == null ? NotRecorded : E(a[k]),
            "completed_at" => TimeCell(a),
            "duration_s" => Duration(a[k]),
            "comment" => ((string)a[k]).Length == 0 ? "" : E(a[k]),
            "issue" => Issue(a),
            "session" => a["session_number"] != null ? "Inspection " + a["session_number"] : a["session_id"] != null ? "<span class=\"mono\" title=\"" + E(a["session_id"]) + "\">" + E(Short((string)a["session_id"])) + "</span>" : NotRecorded,
            "origin" => E(OriginLabel((string)a[k])) + (a["usb_registration_id"] is string usb ? "<br><span class=\"muted\">" + E(usb) + "</span>" : "") + ((string)a["identity_state"] is "MATCHED_BY_SERIAL" or "ATTACHED_BY_ADMIN" ? "<br><span class=\"muted\">" + ((string)a["identity_state"] == "ATTACHED_BY_ADMIN" ? "attached by an administrator" : "attached by serial number") + "</span>" : ""),
            "actions" => RecordLink(a),
            _ => null,
        }, ("test", "Test"), ("attempt_no", "Attempt"), ("status", "Result"), ("tester", "Tester"), ("attribution_level", "Attribution"), ("started_at", "Started"), ("completed_at", "Completed"), ("duration_s", "Duration"),
           ("comment", "Remarks"), ("issue", "Issue"), ("session", "Session"), ("origin", "Source"), ("actions", "")));
        sb.Append(PageLinks(path, v, "ap", page, rows.Count, TraceStore.PageSize, "#tests"));
        sb.Append("<p class=\"muted\"><b>Attribution</b> says how sure the name is. Per test: the tester was recorded on that test. Session operator: the person signed in on the laptop when the result was saved. ")
          .Append("Inspection level: only the person who sealed the inspection is known. <b>Duration</b> is shown only when the start of the test was really measured. The name is the one recorded at the time, also when the employee was renamed since.</p></section>");
    }

    private static string Short(string s) => s.Length > 14 ? s.Substring(0, 14) + "…" : s;

    /// <summary>What went wrong, for a result that is not a pass: the readable part of the details (the lines the tool adds for itself are left out).</summary>
    private static string Issue(Dictionary<string, object> a)
    {
        if ((string)a["status"] == "PASS") return "";
        string d = BBTech.Core.Testing.InspectionSessions.ReadableDetails((string)a["details"] ?? "").Trim();
        return d.Length == 0 ? "" : E(d.Length > 300 ? d.Substring(0, 300) + "…" : d);
    }

    private static void Hardware(StringBuilder sb, TraceStore.LaptopTrace t, string id)
    {
        sb.Append("<section id=\"hardware\"><h3>Hardware detection</h3><p class=\"muted\">What the Laptop Tool read from the machine itself. This is detection, not a test result, and is kept apart from the tests above.</p>");
        long snaps = (long)t.Hardware["snapshots"];
        if (snaps == 0) sb.Append("<div class=\"empty\">No hardware scan received.</div>");
        else
        {
            sb.Append("<p>").Append(snaps).Append(snaps == 1 ? " hardware scan" : " hardware scans").Append(", first ").Append(E(t.Hardware["first_at"])).Append(", latest ").Append(E(t.Hardware["last_at"]))
              .Append(". <a href=\"/dashboard/hardware/").Append(id).Append("\">Open the hardware history</a></p>");
            if (t.HardwareChanges.Count > 0)
                sb.Append(Table(t.HardwareChanges.AsEnumerable().Reverse().Take(50), (k, r) => k switch { "reviewed" => r["reviewed_at"] == null ? "<span class=\"pill warn\">Not reviewed</span>" : E(r["reviewed_by"]) + " " + E(r["reviewed_at"]), _ => null },
                    ("detected_at", "Detected"), ("component", "Component"), ("kind", "Change"), ("old_value", "Before"), ("new_value", "After"), ("confidence", "Confidence"), ("reviewed", "Reviewed")));
            else sb.Append("<p class=\"muted\">No change of hardware was detected between scans.</p>");
        }
        sb.Append("</section>");
    }

    private static void Missing(StringBuilder sb, TraceStore.LaptopTrace t, List<TraceStore.SessionGap> gaps)
    {
        sb.Append("<section id=\"missing\"><h3>Tests without a record</h3><p class=\"muted\">Tests that were expected in an inspection and for which the Hub received no record. This says what the Hub received, not what a person did or did not do.</p>");
        var unanswered = t.Attempts.Where(a => TraceStore.IsTest(a) && a["deleted"] is not true).GroupBy(a => (string)a["plain_test"]).Where(g => (string)g.Last()["status"] == "NOT_TESTED").Select(g => g.Last()).ToList();
        if (gaps.Count == 0 && unanswered.Count == 0)
        {
            sb.Append("<div class=\"empty\">").Append(t.Attempts.Count == 0 ? "No test record received, so there is nothing to compare." : "Nothing is missing as far as the Hub can tell.").Append("</div></section>");
            return;
        }
        if (unanswered.Count > 0)
        {
            sb.Append("<h4>Listed without a result</h4><p class=\"muted\">These tests are on record as Not tested: they were on the list and no result was entered.</p>")
              .Append(Table(unanswered, (k, a) => k switch { "test" => E(TraceStore.Name(a)), "origin" => E(OriginLabel((string)a[k])), "completed_at" => TimeCell(a), "actions" => RecordLink(a), _ => null },
                  ("test", "Test"), ("completed_at", "As of"), ("origin", "Source"), ("actions", "")));
        }
        foreach (var g in gaps)
        {
            sb.Append("<h4>Inspection ").Append(g.Number != null ? g.Number.ToString() : "<span class=\"mono\">" + E(Short(g.SessionId)) + "</span>").Append(g.StartedAt != null ? " <span class=\"muted\">from " + E(g.StartedAt) + "</span>" : "").Append("</h4>");
            if (g.Note.Length > 0) sb.Append("<p class=\"muted\">").Append(E(g.Note)).Append("</p>");
            if (g.Missing.Count > 0)
                sb.Append("<p>No record received for: <b>").Append(E(string.Join(", ", g.Missing))).Append("</b>.</p><p class=\"muted\">Compared with ").Append(E(g.Basis)).Append(". ").Append(g.Attempts)
                  .Append(" other test records of this inspection were received, so these tests were most likely not performed in it. The Hub cannot tell that for certain: a record that was never saved and a test that was never done look the same here.</p>");
        }
        sb.Append("</section>");
    }

    private static string Who(object name, object id = null, string source = "") =>
        name == null || (name is string s && s.Trim().Length == 0) ? NotRecorded : "<b>" + E(name) + "</b>" + (id is string i && i.Length > 0 ? " <span class=\"muted mono\" title=\"" + E(i) + "\">" + E(i.Length > 13 ? i.Substring(0, 8) + "…" : i) + "</span>" : "") + (source.Length > 0 ? " <span class=\"muted\">(" + E(source) + ")</span>" : "");

    private static void Accountability(StringBuilder sb, TraceStore.LaptopTrace t, Dictionary<string, object> work)
    {
        sb.Append("<section id=\"qc\"><h3>QC and accountability</h3><p class=\"muted\">Who tested, who performed QC and who approved, each as a separate person with the system that recorded it.</p>");

        // ---- Initial QC
        sb.Append("<h4>Initial QC</h4>");
        var qc = t.Inspections.Where(i => (string)i["mode"] == "SOFTWARE_QC" && i["is_latest"] is true).ToList();
        if (qc.Count == 0) sb.Append("<p class=\"muted\">Departmental QC in the Hub: Not Recorded.</p>");
        else sb.Append(Table(qc, (k, r) => k switch
        {
            "who" => Who(r["operator_name"], r["operator_employee_ref"] as string ?? r["operator_employee_id"] as string),
            "authorized" => (string)r["outcome"] != "PASSED" ? "" : r["qc_authorized"] is bool ok ? ok ? "QC approver" : "<span class=\"bad\">Not a QC approver: this pass does not count in the Hub</span>" : "<span class=\"muted\">Not judged</span>",
            "actions" => "<a href=\"/dashboard/inspections/" + E(r["inspection_id"]) + "\">Inspection</a>",
            _ => null,
        }, ("completed_at", "Decided"), ("outcome", "Decision"), ("who", "QC performed by (Laptop Tool)"), ("authorized", "Approver status in the Hub"), ("department", "Department"), ("actions", "")));
        if (t.Reviews.Count == 0 && t.Unregistered.Count == 0) sb.Append("<p class=\"muted\">Review of the inspection in ITMS: ").Append(t.Snapshots.Count == 0 ? "not fetched from ITMS yet." : "ITMS holds no review for this laptop.").Append("</p>");
        if (t.Reviews.Count > 0) sb.Append(Table(t.Reviews, (k, r) => k switch
        {
            "decision" => r[k] == null ? "<span class=\"pill warn\">No decision yet</span>" : E(HubText.Plain(((string)r[k]).ToUpperInvariant())),
            "tested_by" => Who(r[k], null, "name sent by the Laptop Tool"),
            "decided_by" => Who(r["decided_by_name"], r["decided_by_id"], "ITMS user"),
            "request_no" => E(r[k]) + (r["registered_from"] is true ? " <span class=\"muted\">(the laptop was registered from this one)</span>" : ""),
            _ => null,
        }, ("received_at", "ITMS received"), ("request_no", "Request"), ("overall_result", "Result sent"), ("tested_by", "Tested by"), ("queue_status", "Queue"), ("decision", "Review decision"), ("decided_by", "Reviewed by"), ("decided_at", "Reviewed"), ("rejection_reason", "Reason"), ("integration_code", "ITMS")));
        if (t.Unregistered.Count > 0)
            sb.Append("<p class=\"muted\">Received by ITMS but not registered as a laptop there yet:</p>").Append(Table(t.Unregistered, null, ("received_at", "ITMS received"), ("queue_status", "Queue"), ("decision", "Decision"), ("decided_by_name", "Decided by"), ("decided_at", "Decided"), ("rejection_reason", "Reason"), ("integration_code", "ITMS")));

        // ---- Final Testing
        sb.Append("<h4>Final Testing</h4>");
        if (t.Rounds.Count == 0) sb.Append("<p class=\"muted\">Final Testing rounds: ").Append(t.Snapshots.Count == 0 ? "not fetched from ITMS yet. They are recorded in ITMS." : "ITMS holds no Final Testing round for this laptop.").Append("</p>");
        foreach (var r in t.Rounds)
        {
            var items = t.RoundItems.Where(i => (long)i["snapshot_id"] == (long)r["snapshot_id"] && (long)i["round_ordinal"] == (long)r["ordinal"]).ToList();
            int Of(string answer) => items.Count(i => (i["answer"] as string) == answer);
            sb.Append("<div class=\"card round\"><div class=\"cardhead\"><h3>Round ").Append(E(r["round_no"])).Append(" <span class=\"muted\">in ITMS ").Append(E(r["integration_code"])).Append("</span></h3><span>")
              .Append(r["result"] == null ? "<span class=\"pill warn\">No result yet</span>" : Status(((string)r["result"]).ToUpperInvariant())).Append(" ")
              .Append(r["qc_decision"] == null ? "<span class=\"pill\">No Final QC decision</span>" : "<span class=\"pill " + ((string)r["qc_decision"] == "approved" ? "ok" : "warn") + "\">Final QC: " + E(r["qc_decision"]) + "</span>").Append("</span></div>");
            sb.Append("<div class=\"tablewrap\"><table class=\"facts\">");
            Row(sb, "Tested by", Who(r["tested_by_name"], r["tested_by_id"], "ITMS user") + (r["tested_at"] != null ? " on " + E(r["tested_at"]) : ""), (string)r["source"] == "laptop_tool" ? "Entered with the Laptop Tool" : "Entered in ITMS");
            Row(sb, "Assigned tester", Who(r["assigned_tester_name"], r["assigned_tester_id"]), "ITMS");
            Row(sb, "Assigned approver", Who(r["assigned_approver_name"], r["assigned_approver_id"]), "ITMS");
            Row(sb, "Final QC decision", r["qc_decision"] == null ? NotRecorded : E(r["qc_decision"]) + " by " + Who(r["qc_by_name"], r["qc_by_id"], "ITMS user") + (r["qc_at"] != null ? " on " + E(r["qc_at"]) : "") + (((string)r["qc_notes"]).Length > 0 ? "<br>" + E(r["qc_notes"]) : ""), "ITMS");
            if (r["returned_at"] != null) Row(sb, "Returned", "to " + OrNot(r["return_stage"]) + " by " + Who(r["returned_by_name"], r["returned_by_id"]) + " on " + E(r["returned_at"]), "ITMS");
            if (((string)r["notes"]).Length > 0) Row(sb, "Notes", E(r["notes"]), "ITMS");
            if (((string)r["issues"]).Length > 0) Row(sb, "Issues", E(r["issues"]), "ITMS");
            Row(sb, "Items", items.Count == 0 ? NotRecorded : Of("pass") + " pass, " + Of("fail") + " fail, " + Of("not_tested") + " not tested, " + Of("na") + " N/A, " + items.Count(i => i["answer"] == null) + " without an answer", "ITMS");
            sb.Append("</table></div>");
            if (r["tested_by_id"] is string tb && tb.Length > 0 && tb == r["qc_by_id"] as string)
                sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>The same ITMS user tested and approved this round. ITMS decides whether that is allowed (a Super Admin may do both there). The Hub shows it and does not judge it.</span></div>");
            if (items.Count > 0)
                sb.Append("<details><summary>All ").Append(items.Count).Append(" items of this round</summary>").Append(Table(items, (k, i) => k switch
                {
                    "answer" => i[k] == null ? "<span class=\"muted\">No answer recorded</span>" : (string)i[k] == "na" ? "<span class=\"pill\">N/A</span>" : Status(((string)i[k]).ToUpperInvariant()),
                    _ => null,
                }, ("item_group", "Group"), ("label", "Item"), ("answer", "Answer"), ("remark", "Remark"))).Append("</details>");
            sb.Append("</div>");
        }

        // ---- Final QC in the Hub
        sb.Append("<h4>E-commerce Final QC recorded in the Hub</h4>");
        if (t.FinalQc.Count == 0) sb.Append("<p class=\"muted\">Not Recorded.</p>");
        else
        {
            sb.Append(Table(t.FinalQc, (k, r) => k switch
            {
                "performer" => Who(r["employee_name"], r["employee_ref"], "chosen in the Hub"),
                "qc" => Who(r["qc_employee_name"], r["qc_employee_ref"], "Departmental QC"),
                "entered" => Who(r["recorded_by_name"], r["recorded_by"], "signed-in Hub account"),
                "items" => r["items"] + " items, " + r["failed_items"] + " failed",
                _ => null,
            }, ("performed_at", "Recorded"), ("outcome", "Outcome"), ("performer", "Final QC performed by"), ("qc", "Departmental QC decision by"), ("entered", "Entered by"), ("items", "Checklist"), ("notes", "Notes")));
            foreach (var f in t.FinalQc.Where(f => (f["employee_ref"] as string ?? "").Length > 0 && string.Equals(f["employee_ref"] as string, f["qc_employee_ref"] as string, StringComparison.OrdinalIgnoreCase)))
                sb.Append("<div class=\"notice bad\">").Append(HubIcons.Svg("bad")).Append("<span>").Append(E(f["employee_name"])).Append(" is recorded both for the Departmental QC decision and for this Final QC. The Hub's own rule requires a different employee for the Final QC: review this record.</span></div>");
        }

        // ---- the same person as tester and as QC
        var testers = t.Attempts.Where(a => TraceStore.IsTest(a) && (string)a["attribution_level"] == "PER_TEST").Select(a => (a["tester_employee_ref"] as string ?? "", a["tester_name"] as string ?? "")).Distinct().ToList();
        foreach (var q in qc)
        {
            string qref = q["operator_employee_ref"] as string ?? "", qname = q["operator_name"] as string ?? "";
            if (testers.Any(x => (qref.Length > 0 && string.Equals(x.Item1, qref, StringComparison.OrdinalIgnoreCase)) || (qref.Length == 0 && qname.Length > 0 && string.Equals(x.Item2, qname, StringComparison.OrdinalIgnoreCase))))
                sb.Append("<div class=\"notice\">").Append(HubIcons.Svg("info")).Append("<span>").Append(E(qname)).Append(" is recorded as the tester of some tests of this laptop and also made a Departmental QC decision on it. The Hub has no rule against this; it is shown so that it can be seen.</span></div>");
        }
        sb.Append("</section>");
    }

    private static void TimelineSection(StringBuilder sb, TraceStore.LaptopTrace t, TraceView v, string path)
    {
        var all = TraceStore.Timeline(t);
        sb.Append("<section id=\"timeline\"><h3>Timeline</h3>");
        if (all.Count == 0) { sb.Append("<div class=\"empty\">Nothing dated is recorded.</div></section>"); return; }
        var sources = all.Select(m => m.Source).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        sb.Append("<form class=\"filters\" method=\"get\" action=\"").Append(path).Append("#timeline\">")
          .Append(Choice("tgrp", "Show", new[] { ("", "Everything") }.Concat(TraceStore.TimelineGroups), v.Group))
          .Append(Choice("tsrc", "Source", new[] { ("", "All systems") }.Concat(sources.Select(s => (s, s))), v.Source))
          .Append("<label>From <input type=\"date\" name=\"from\" value=\"").Append(E(v.From)).Append("\"></label> <label>To <input type=\"date\" name=\"to\" value=\"").Append(E(v.To)).Append("\"></label> ");
        foreach (var (k, val) in new[] { ("cat", v.Category), ("result", v.Result), ("tester", v.Tester), ("test", v.Test) })
            if (val.Length > 0) sb.Append("<input type=\"hidden\" name=\"").Append(k).Append("\" value=\"").Append(HubText.Raw(val)).Append("\">");
        sb.Append("<button>Show</button>").Append((v.Group + v.Source).Length > 0 ? "<a class=\"btn\" href=\"" + E(path + v.Query("tp", ("tgrp", ""), ("tsrc", "")) + "#timeline") + "\">Clear</a>" : "").Append("</form>");
        var rows = all.Where(m => (v.Group.Length == 0 || m.Group == v.Group) && (v.Source.Length == 0 || m.Source == v.Source) && v.InRange(m.At)).Reverse().ToList();
        if (rows.Count == 0) { sb.Append("<div class=\"empty\">Nothing matches these filters.</div></section>"); return; }
        int page = Math.Min(v.TimelinePage, Math.Max(1, (rows.Count + TraceStore.PageSize - 1) / TraceStore.PageSize));
        sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\" class=\"nw\">When</th><th scope=\"col\">What happened</th><th scope=\"col\">Who</th><th scope=\"col\">Source</th></tr>");
        foreach (var m in rows.Skip((page - 1) * TraceStore.PageSize).Take(TraceStore.PageSize))
            sb.Append("<tr><td class=\"nw\">").Append(E(m.At)).Append("</td><td>").Append(m.Link.Length > 0 ? "<a href=\"" + E(m.Link) + "\">" + E(m.What) + "</a>" : E(m.What))
              .Append(m.Detail.Trim().Length > 0 ? "<br><span class=\"muted\">" + E(m.Detail.Length > 200 ? m.Detail.Substring(0, 200) + "…" : m.Detail) + "</span>" : "").Append("</td><td>").Append(m.Who.Length == 0 ? "" : E(m.Who))
              .Append("</td><td><span class=\"tag\">").Append(E(m.Source)).Append("</span></td></tr>");
        sb.Append("</table></div>").Append(PageLinks(path, v, "tp", page, rows.Count, TraceStore.PageSize, "#timeline")).Append("</section>");
    }

    private static void ItmsPanel(StringBuilder sb, TraceStore.LaptopTrace t, string id, string csrf, bool mayManage)
    {
        string at = "/dashboard/trace/" + id;
        sb.Append("<section id=\"itms\"><h3>ITMS</h3><p class=\"muted\">What ITMS knows about this laptop. It is asked only through the ITMS connection this laptop's own submissions went to, and only when someone presses Refresh")
          .Append(" (or on the schedule a Super Admin set for that connection). ITMS owns these values: the Hub shows them and never changes them.</p>");

        // ---- values both systems hold that differ
        if (t.Differences.Count > 0)
        {
            sb.Append("<h4>Values that differ between the Hub and ITMS</h4><div class=\"tablewrap\"><table><tr><th scope=\"col\">Value</th><th scope=\"col\">In the Hub</th><th scope=\"col\">In ITMS</th><th scope=\"col\">Recorded resolution</th></tr>");
            foreach (var d in t.Differences)
            {
                var done = t.Corrections.Where(c => (string)c["kind"] == "CONFLICT_RESOLUTION" && (string)c["field"] == d.Field && (string)c["integration_code"] == d.Connection).ToList();
                sb.Append("<tr><th scope=\"row\">").Append(E(d.Label)).Append(d.Blocking ? "<br><span class=\"pill bad\">Conflict</span>" : "<br><span class=\"pill warn\">Different</span>").Append("</th><td><b class=\"mono\">").Append(E(d.HubValue))
                  .Append("</b><br><span class=\"muted\">Source: read from the hardware by the Laptop Tool</span></td><td><b class=\"mono\">").Append(E(d.ItmsValue)).Append("</b><br><span class=\"muted\">Source: ITMS ").Append(E(d.Connection))
                  .Append(", fetched ").Append(E(d.FetchedAt)).Append("</span></td><td>");
                if (done.Count == 0) sb.Append("<span class=\"muted\">None recorded</span>");
                foreach (var c in done)
                    sb.Append("<div><b>").Append(E(ItmsTraceability.Resolutions.FirstOrDefault(r => r.Code == (string)c["resolution"]).Label ?? (string)c["resolution"])).Append("</b><br>").Append(E(c["note"])).Append("<br><span class=\"muted\">")
                      .Append(E(c["recorded_by_name"])).Append(", ").Append(E(c["recorded_at"])).Append((string)c["hub_value"] != d.HubValue || (string)c["itms_value"] != d.ItmsValue ? " (recorded for other values: " + E(c["hub_value"]) + " / " + E(c["itms_value"]) + ")" : "").Append("</span></div>");
                if (mayManage)
                    sb.Append("<details class=\"adv\"><summary>Record a resolution</summary><form method=\"post\" action=\"").Append(at).Append("/resolve\" class=\"block\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf))
                      .Append("\"><input type=\"hidden\" name=\"connection\" value=\"").Append(E(d.Connection)).Append("\"><input type=\"hidden\" name=\"field\" value=\"").Append(E(d.Field)).Append("\">")
                      .Append(Choice("resolution", "What was decided", ItmsTraceability.Resolutions, "")).Append("<label><span class=\"lt\">How it was decided <span class=\"req\" aria-hidden=\"true\">*</span></span> <input name=\"note\" required minlength=\"3\" maxlength=\"1000\" size=\"50\"></label> ")
                      .Append("<button type=\"submit\" data-busy=\"Saving…\">Record resolution</button><p class=\"formnote\">This records the decision. It changes neither the Hub's value nor the ITMS value.</p></form></details>");
                sb.Append("</td></tr>");
            }
            sb.Append("</table></div>");
        }

        if (t.Connections.Count == 0)
            sb.Append("<div class=\"empty\">No submission to ITMS is recorded for this laptop, so the Hub does not know which ITMS website holds it and asks none.</div>");
        foreach (var c in t.Connections)
        {
            string code = (string)c["code"];
            sb.Append("<div class=\"lifesite\"><h4>").Append(E(c["name"])).Append(" ").Append(EnvBadge(c["environment"])).Append(c["present"] is not true ? " <span class=\"pill bad\">Connection removed</span>" : c["enabled"] is not true ? " <span class=\"pill warn\">Switched off</span>" : "")
              .Append((string)c["via"] == "LINK" ? " <span class=\"tag\">linked by an administrator</span>" : "").Append("</h4><p class=\"muted\">");
            sb.Append(c["last_fetched_at"] == null ? "Never fetched." : "Last fetched " + E(c["last_fetched_at"]) + ".");
            if (c["last_ok"] is false) sb.Append(" <span class=\"bad\">The last request on ").Append(E(c["last_asked_at"])).Append(" failed: ").Append(E((string)c["last_error"] == "NOT_SUPPORTED" ? "This ITMS does not provide this yet." : ItmsApi.ErrorText((string)c["last_error"]))).Append("</span>")
                .Append(c["last_fetched_at"] != null ? " What is shown below is the last answer that was received." : "");
            sb.Append("</p>");
            if (mayManage && c["present"] is true && c["enabled"] is true)
                sb.Append(Act(at + "/itms/refresh", csrf, "Refresh from ITMS", "", null, "Asking ITMS…", "<input type=\"hidden\" name=\"connection\" value=\"" + E(code) + "\">"));
            else if (!mayManage) sb.Append("<p class=\"muted\">Only a Super Admin can ask ITMS now.</p>");

            var snaps = t.Snapshots.Where(s => (string)s["integration_code"] == code).ToList();
            if (snaps.Count > 1) sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>This ITMS website has ").Append(snaps.Count).Append(" laptops that match this one. Each is shown with its own Stock ID.</span></div>");
            foreach (var s in snaps)
            {
                long sid = (long)s["snapshot_id"];
                sb.Append("<div class=\"card\"><div class=\"cardhead\"><h3>Stock ID ").Append(OrNot(s["stock_id"])).Append("</h3><span class=\"muted\">matched by ").Append((string)s["matched_by"] switch
                {
                    "REQUEST_ID" => "an inspection sent from this laptop", "SERIAL" => "the serial number", "MANUAL" => "an administrator", _ => "an earlier answer",
                }).Append(" · this answer first received ").Append(E(s["fetched_at"])).Append("</span></div><div class=\"tablewrap\"><table class=\"facts\">");
                Row(sb, "ITMS laptop ID", "<span class=\"mono\">" + E(s["device_id"]) + "</span>", "ITMS");
                Row(sb, "Name in ITMS", OrNot(s["device_name"]), "ITMS catalogue");
                Row(sb, "Brand and model in ITMS", OrNot(string.Join(" ", new[] { s["brand"] as string, s["model"] as string, s["model_number"] as string }.Where(x => !string.IsNullOrWhiteSpace(x)))), "ITMS catalogue");
                Row(sb, "Serial number in ITMS", OrNot(s["hw_serial"]), "ITMS (the value it registered)");
                Row(sb, "Stage", OrNot(s["itms_stage"]) + (s["lifecycle_stage"] is string ls ? " <span class=\"muted\">(" + E(ItmsLifecycle.LabelOf(ls) ?? ls) + ")</span>" : ""), "ITMS");
                Row(sb, "Channel", OrNot(s["channel"]), "ITMS");
                Row(sb, "Final QC", s["final_qc_approved"] is bool fa ? fa ? "Approved" : "Not approved" + (s["final_qc_required"] is false ? " <span class=\"muted\">(not required on this website)</span>" : "") : NotRecorded, "ITMS");
                Row(sb, "Shipment", OrNot(HubText.Plain(((string)s["shipment_status"]).ToUpperInvariant())), "ITMS");
                Row(sb, "Registered in ITMS", OrNot(s["registered_at"]), "ITMS");
                Row(sb, "Last changed in ITMS", OrNot(s["updated_at"]), "ITMS");
                if (s["removed"] is true) Row(sb, "Removed", "<span class=\"pill warn\">Removed in ITMS</span>", "ITMS");
                sb.Append("</table></div>");
                var changes = t.StageChanges.Where(x => (long)x["snapshot_id"] == sid).ToList();
                var events = t.ItmsEvents.Where(x => (long)x["snapshot_id"] == sid).ToList();
                var refs = t.ItmsReferences.Where(x => (long)x["snapshot_id"] == sid).ToList();
                sb.Append("<details").Append(changes.Count is > 0 and <= 8 ? " open" : "").Append("><summary>Stage changes (").Append(changes.Count).Append(")</summary>").Append(changes.Count == 0 ? "<p class=\"muted\">None recorded in ITMS.</p>" : Table(changes, (k, r) => k switch
                    { "who" => Who(r["changed_by_name"], r["changed_by_id"]), _ => null }, ("at", "When"), ("from_stage", "From"), ("to_stage", "To"), ("who", "Changed by"))).Append("</details>");
                sb.Append("<details><summary>Events (").Append(events.Count).Append(")</summary>").Append(events.Count == 0 ? "<p class=\"muted\">None recorded in ITMS.</p>" : Table(events, (k, r) => k switch
                    { "event" => E(HubText.Plain(((string)r[k]).ToUpperInvariant())), "who" => Who(r["actor_name"], r["actor_id"]), _ => null }, ("at", "When"), ("event", "Event"), ("who", "By"), ("old_value", "Before"), ("new_value", "After"), ("reason", "Reason"))).Append("</details>");
                sb.Append("<details><summary>References from the Hub that ITMS holds (").Append(refs.Count).Append(")</summary>").Append(refs.Count == 0 ? "<p class=\"muted\">None.</p>" : Table(refs, (k, r) => k switch
                    { "kind" => E(ItmsTraceability.KindLabel((string)r[k])), _ => null }, ("received_at", "ITMS received"), ("kind", "Kind"), ("title", "Title"))).Append("</details>");
                sb.Append("<p class=\"muted\">The review decisions and the Final Testing rounds of this ITMS laptop are under <a href=\"#qc\">QC and accountability</a>.</p></div>");
            }
            if (snaps.Count == 0 && c["last_fetched_at"] == null && c["last_ok"] is true) sb.Append("<p class=\"muted\">ITMS answered that it has no laptop for this serial number or for the inspections sent from this laptop.</p>");
            sb.Append("</div>");
        }
        if (t.OlderSnapshots > 0) sb.Append("<p class=\"muted\">").Append(t.OlderSnapshots).Append(" earlier ITMS answers that differed from the current one are kept in the Hub's database.</p>");

        if (mayManage && t.OtherConnections.Count > 0)
            sb.Append("<details class=\"adv\"><summary>Link this laptop to an ITMS laptop by hand</summary><form method=\"post\" action=\"").Append(at).Append("/itms/link\" class=\"block\" data-confirm=\"Ask this ITMS website for the laptop with this Stock ID and link it to this laptop? Check that the ITMS website and the Stock ID are the right ones.\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
              .Append("<p class=\"formnote\">Use this when ITMS has the laptop but the Hub cannot tell (ITMS has no serial number for it and no inspection was sent from it). You choose the ITMS website; the Hub asks that one only. The link is recorded with your name.</p>")
              .Append(Choice("connection", "ITMS website", t.OtherConnections.Select(o => ((string)o["code"], o["name"] + " (" + o["environment"] + ")")), ""))
              .Append("<label><span class=\"lt\">Stock ID in ITMS <span class=\"req\" aria-hidden=\"true\">*</span></span> <input name=\"stock_id\" required minlength=\"2\" maxlength=\"60\" size=\"16\"></label> <button type=\"submit\" data-busy=\"Asking ITMS…\">Look up and link</button></form></details>");
        sb.Append("</section>");
    }

    private static void SendSection(StringBuilder sb, TraceStore.LaptopTrace t, string id, bool mayManage)
    {
        sb.Append("<section id=\"send\"><h3>Send to ITMS</h3><p class=\"muted\">A reference is a short pointer to this laptop's record in the Hub. ITMS shows it beside the laptop. It cannot change anything in ITMS, and nothing is sent unless a Super Admin confirms it here.</p>");
        var usable = t.Snapshots.Where(s => t.Connections.Any(c => (string)c["code"] == (string)s["integration_code"] && c["enabled"] is true && c["present"] is true)).ToList();
        if (!mayManage) sb.Append("<p class=\"muted\">Only a Super Admin can send a reference to ITMS.</p>");
        else if (usable.Count == 0) sb.Append("<p class=\"muted\">Nothing can be sent yet: the Hub first has to know which ITMS laptop this is. Refresh the ITMS history above.</p>");
        else
            sb.Append("<form class=\"block\" method=\"get\" action=\"/dashboard/trace/").Append(id).Append("/send\">")
              .Append(Choice("dest", "ITMS laptop", usable.Select(s => (s["integration_code"] + "|" + s["device_id"], s["connection_name"] + " (" + s["environment"] + "): Stock ID " + s["stock_id"])), ""))
              .Append(Choice("kind", "Kind", ItmsTraceabilityApi.ReferenceKinds.Select(k => (k, ItmsTraceability.KindLabel(k))), "inspection_history"))
              .Append("<label><span class=\"lt\">Title <span class=\"req\" aria-hidden=\"true\">*</span></span> <input name=\"title\" required minlength=\"3\" maxlength=\"200\" size=\"50\" value=\"Inspection history in the Inspection Hub\"></label> ")
              .Append("<label><span class=\"lt\">Note <span class=\"opt\">(optional)</span></span> <input name=\"note\" maxlength=\"1000\" size=\"50\"></label> <button type=\"submit\">Review before sending</button></form>");
        if (t.ReferencesSent.Count > 0)
            sb.Append("<h4>References made here</h4>").Append(Table(t.ReferencesSent, (k, r) => k switch
            {
                "kind" => E(ItmsTraceability.KindLabel((string)r[k])),
                "state" => (string)r[k] == "SENT" ? "<span class=\"pill ok\">Received by ITMS</span>" : (string)r[k] == "FAILED" ? "<span class=\"pill bad\">Not received</span><br><span class=\"muted\">" + E((string)r["last_error"] == "NOT_SUPPORTED" ? "This ITMS does not provide this yet." : ItmsApi.ErrorText((string)r["last_error"])) + "</span>" : "<span class=\"pill warn\">Not sent</span>",
                "dest" => E(r["integration_code"]) + " " + EnvBadge(r["environment"]) + "<br><span class=\"muted\">Stock ID " + E(r["stock_id"]) + "</span>",
                _ => null,
            }, ("created_at", "Made"), ("kind", "Kind"), ("title", "Title"), ("note", "Note"), ("dest", "Sent to"), ("state", "State"), ("created_by_name", "By")));
        sb.Append("</section>");
    }

    private static void LogSection(StringBuilder sb, TraceStore.LaptopTrace t)
    {
        sb.Append("<section id=\"log\"><h3>Log</h3>");
        var corrections = t.Corrections.Where(c => (string)c["kind"] == "HELD_RECORD_ATTACHED").ToList();
        if (corrections.Count > 0)
            sb.Append("<h4>Corrections</h4>").Append(Table(corrections, (k, r) => k switch { "kind" => "Held test records attached to this laptop", _ => null }, ("recorded_at", "When"), ("kind", "What"), ("note", "Why"), ("recorded_by_name", "By")));
        sb.Append("<h4>Exchanges with ITMS about this laptop</h4>");
        if (t.SyncLog.Count == 0) sb.Append("<p class=\"muted\">None yet.</p>");
        else sb.Append(Table(t.SyncLog, (k, r) => k switch
        {
            "kind" => (string)r[k] == "ITMS_FETCH" ? "History asked" : "Reference sent",
            "ok" => r[k] is true ? "<span class=\"pill ok\">Answered</span>" : "<span class=\"pill bad\">Failed</span>",
            "trigger" => (string)r[k] == "SCHEDULED" ? "Schedule" : E(r["actor"]),
            _ => null,
        }, ("at", "When"), ("kind", "What"), ("integration_code", "ITMS"), ("trigger", "Started by"), ("ok", "Result"), ("detail", "Details")));
        sb.Append("</section>");
    }

    // ================================================================ send confirmation

    public static string ReferenceConfirm(Dictionary<string, object> laptop, Dictionary<string, object> fields, Dictionary<string, object> site, string csrf)
    {
        string id = (string)laptop["laptop_id"];
        var sb = new StringBuilder("<p class=\"crumb\"><a href=\"/dashboard/trace/").Append(id).Append("#send\">Back to the laptop</a></p><h2>Send this reference to ITMS?</h2>");
        sb.Append("<p class=\"lead\">It goes to <b>").Append(E(site["name"])).Append("</b> ").Append(EnvBadge(site["environment"])).Append(" and nowhere else. Check the environment before you confirm.</p>");
        sb.Append("<div class=\"tablewrap\"><table class=\"facts\"><tr><th scope=\"col\">Field</th><th scope=\"col\">Exactly what is sent</th></tr>");
        void F(string label, string key) { if (fields.TryGetValue(key, out var v)) sb.Append("<tr><th scope=\"row\">").Append(E(label)).Append(" <span class=\"muted mono\">").Append(key).Append("</span></th><td>").Append(E(v)).Append("</td></tr>"); }
        F("ITMS laptop ID", "device_id"); F("Stock ID", "stock_id"); F("Kind", "kind"); F("Title", "title"); F("Note", "note"); F("Link to the Hub", "url"); F("Hub record", "hub_record"); F("Sending system", "hub_name"); F("Sent by", "sent_by");
        sb.Append("<tr><th scope=\"row\">Reference ID <span class=\"muted mono\">reference_id</span></th><td class=\"muted\">Made by the Hub when you confirm. If this exact reference was made before, its ID is used again, so ITMS never stores it twice.</td></tr>");
        sb.Append("<tr><th scope=\"row\">Time <span class=\"muted mono\">sent_at</span></th><td class=\"muted\">The moment of sending.</td></tr></table></div>");
        sb.Append("<p class=\"muted\">Nothing else is sent: no test result, no employee list, no hardware details. The serial number shown in ITMS stays the one ITMS has.").Append(fields.ContainsKey("url") ? "" : " No link is included because this Hub has no public https address configured.").Append("</p>");
        sb.Append("<form method=\"post\" action=\"/dashboard/trace/").Append(id).Append("/send\" class=\"block\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\"><input type=\"hidden\" name=\"confirm\" value=\"yes\">");
        foreach (var (name, value) in new[] { ("connection", (string)site["code"]), ("environment", (string)site["environment"]), ("device_id", (string)fields["device_id"]), ("kind", (string)fields["kind"]), ("title", (string)fields["title"]), ("note", fields.GetValueOrDefault("note") as string ?? "") })
            sb.Append("<input type=\"hidden\" name=\"").Append(name).Append("\" value=\"").Append(HubText.Raw(value)).Append("\">");
        sb.Append("<button type=\"submit\" data-busy=\"Sending…\">Send to ").Append(E(site["name"])).Append(" (").Append(E(HubText.Plain((string)site["environment"]))).Append(")</button> <a class=\"btn\" href=\"/dashboard/trace/").Append(id).Append("#send\">Cancel</a></form>");
        return sb.ToString();
    }

    // ================================================================ one record

    public static string TestRecord(Dictionary<string, object> a)
    {
        var sb = new StringBuilder("<p class=\"crumb\">").Append(a["laptop_id"] is string lid ? "<a href=\"/dashboard/trace/" + E(lid) + "#tests\">Back to the laptop</a>" : "<a href=\"/dashboard/trace/held\">Records held for review</a>").Append("</p><h2>Test record: ")
            .Append(E((a["test_name"] as string ?? "").Length > 0 ? a["test_name"] : a["test_id"])).Append("</h2><p class=\"lead\">The record as the Hub received and stored it. It is never changed.</p>");
        if (a["superseded_by_attempt"] != null) sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>This is a copy the Hub made from a sealed inspection. The Laptop Tool later sent the same attempt itself, so this copy is not counted. <a href=\"/dashboard/trace/record/").Append(a["superseded_by_attempt"]).Append("\">Open the tool's record</a></span></div>");
        if (a["laptop_id"] == null) sb.Append("<div class=\"notice warn\">").Append(HubIcons.Svg("warn")).Append("<span>This record is held: the laptop could not be identified, so it is not attached to any laptop.</span></div>");
        sb.Append("<div class=\"tablewrap\"><table class=\"facts\">");
        void R(string label, string html) => sb.Append("<tr><th scope=\"row\">").Append(E(label)).Append("</th><td>").Append(html).Append("</td></tr>");
        R("Result as recorded", ResultPill(a));
        R("Test", E(a["test_id"]) + " <span class=\"muted\">" + HubText.PlainHtml(a["kind"]) + ", " + HubText.PlainHtml(a["category"]) + "</span>");
        R("Tester", Tester(a) + " <span class=\"muted\">" + E(AttributionLabel((string)a["attribution_level"])) + ": " + E(AttributionTitle((string)a["attribution_level"])) + "</span>");
        R("Signed in on the laptop", OrNot(a["operator_name"]) + (a["operator_employee_id"] is string oid ? " <span class=\"muted mono\">" + E(oid) + "</span>" : ""));
        R("Department", OrNot(a["department"]));
        R("Started", a["started_at"] == null ? NotRecorded : E(a["started_at"]));
        R("Completed", TimeCell(a));
        R("Duration", Duration(a["duration_s"]));
        R("Remarks", OrNot(a["comment"]));
        R("Details", ((string)a["details"]).Length == 0 ? NotRecorded : "<pre class=\"plain\">" + E(a["details"]) + "</pre>");
        R("Required", a["required"] is bool req ? req ? "Yes" : "No" : NotRecorded);
        R("Test definitions", a["definitions_version"] == null ? NotRecorded : "version " + E(a["definitions_version"]));
        R("Laptop on the record", E(a["manufacturer"] + " " + a["model"]) + " · serial " + OrNot(a["serial_number"]) + " · " + HubText.PlainHtml(a["identity_method"]) + " <span class=\"muted\">(" + HubText.PlainHtml(a["identity_state"]) + ")</span>");
        R("Session", a["session_id"] == null ? NotRecorded : "<span class=\"mono\">" + E(a["session_id"]) + "</span>" + (a["session_number"] != null ? " (inspection " + a["session_number"] + ")" : ""));
        R("Inspection", a["inspection_id"] is string ins ? "<a href=\"/dashboard/inspections/" + E(ins) + "\">" + E(ins) + "</a>" + (a["inspection_revision"] != null ? " revision " + a["inspection_revision"] : "") : NotRecorded);
        R("Source", E(OriginLabel((string)a["origin"])) + " <span class=\"muted mono\">" + E(a["source_ref"]) + "</span>");
        R("USB and tool", OrNot(a["usb_registration_id"]) + " · tool " + OrNot(a["tool_version"]));
        R("Received by the Hub", E(a["received_at"]));
        R("Record ID", "<span class=\"mono\">" + E(a["event_id"]) + "</span>");
        R("Content hash", "<span class=\"mono\">" + E(a["content_sha256"]) + "</span>");
        sb.Append("</table></div>");
        var deletions = (List<Dictionary<string, object>>)a["deletions"];
        if (deletions.Count > 0) sb.Append("<h3>Deleted on the laptop</h3><p class=\"muted\">The row was deleted in the Laptop Tool after it was recorded. The record above is kept as it was.</p>").Append(Table(deletions, null, ("received_at", "Hub received the deletion"), ("operator_name", "Signed in on the laptop"), ("received_from", "From USB")));
        var superseded = (List<Dictionary<string, object>>)a["superseded"];
        if (superseded.Count > 0) sb.Append("<h3>Copies this record replaces</h3>").Append(Table(superseded, (k, r) => k switch { "attempt_id" => "<a href=\"/dashboard/trace/record/" + r[k] + "\">Open</a>", "origin" => E(OriginLabel((string)r[k])), _ => null }, ("origin", "Source"), ("source_ref", "Copied from"), ("received_at", "Copied"), ("attempt_id", "")));
        var conflicts = (List<Dictionary<string, object>>)a["conflicts"];
        if (conflicts.Count > 0)
        {
            sb.Append("<h3>Other versions that arrived</h3><p class=\"muted\">The same record ID arrived with different content. The first version (above) is the one that counts. Each other version is kept here.</p>");
            foreach (var c in conflicts)
                sb.Append("<details><summary>From ").Append(E(c["received_from"])).Append(", first ").Append(E(c["first_received_at"])).Append(", received ").Append(E(c["times_received"])).Append(" times</summary><pre class=\"plain\">").Append(WebUtilityEncode((string)c["received_json"])).Append("</pre></details>");
        }
        if (a["source_json"] is string json) sb.Append("<details><summary>The record as received (JSON)</summary><pre class=\"plain\">").Append(WebUtilityEncode(json)).Append("</pre></details>");
        return sb.ToString();
    }

    private static string WebUtilityEncode(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    // ================================================================ held records

    public static string HeldRecords(List<Dictionary<string, object>> rows, string csrf, bool mayManage, string pager)
    {
        var sb = new StringBuilder("<h2>Records held for review</h2><p class=\"lead\">Test records whose laptop could not be identified. The Laptop Tool could not verify the laptop's identity, and the serial number on the record does not point to exactly one laptop. The Hub keeps them and attaches them to no laptop until someone decides.</p>");
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">No record is held.</div>").ToString();
        if (mayManage) sb.Append(Act("/dashboard/trace/held/recheck", csrf, "Check serial numbers again", "", null, "Checking…"));
        sb.Append(Table(rows, (k, r) => k switch
        {
            "serial_number" => ((string)r[k]).Length == 0 ? NotRecorded : "<b class=\"mono\">" + E(r[k]) + "</b>",
            "laptop" => OrNot(((string)r["manufacturer"] + " " + (string)r["model"]).Trim()),
            "why" => ((string)r["serial_number"]).Length == 0 ? "The record has no serial number." : (long)r["laptops_with_serial"] == 0 ? "No laptop in the Hub has this serial number." : (long)r["laptops_with_serial"] > 1 ? r["laptops_with_serial"] + " laptops have this serial number." : "One laptop has this serial number but another manufacturer.",
            "records" => "<a href=\"/dashboard/trace/record/" + r["attempt_id"] + "\">" + r[k] + "</a>",
            "actions" => !mayManage ? "<span class=\"muted\">Super Admin only</span>" :
                "<form method=\"post\" action=\"/dashboard/trace/held/" + r["attempt_id"] + "/attach\" class=\"inline\" data-confirm=\"Attach these records to that laptop? This is recorded with your name and cannot be undone here.\"><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" +
                "<input name=\"laptop\" required maxlength=\"100\" size=\"18\" placeholder=\"Serial number or laptop ID\" aria-label=\"Laptop to attach to\"> <input name=\"note\" required minlength=\"3\" maxlength=\"500\" size=\"22\" placeholder=\"How you know\" aria-label=\"How you know\"> <button type=\"submit\" data-busy=\"Saving…\">Attach</button></form>",
            _ => null,
        }, ("serial_number", "Serial number on the records"), ("laptop", "Laptop as recorded"), ("records", "Records"), ("first_at", "First"), ("last_at", "Last"), ("sources", "From"), ("why", "Why held"), ("actions", "")));
        return sb.Append(pager).ToString();
    }

    // ================================================================ backfill

    public static readonly (string Key, string Label)[] BackfillCounts =
    {
        ("inspections_read", "Inspection revisions read"), ("legacy_rows_read", "Older server records read"), ("imported", "Imported"), ("already_present", "Already present"),
        ("duplicates", "Duplicates (same result carried forward)"), ("covered_by_tool", "Already sent by the Laptop Tool (kept, not counted)"), ("missing_details", "Without a time of their own"),
        ("missing_tester", "Without a tester on the test"), ("manual_review", "Needing manual review"),
    };

    public static string Backfill(List<Dictionary<string, object>> runs, List<Dictionary<string, object>> totals, long inspections, long legacy, string csrf, bool mayManage)
    {
        var sb = new StringBuilder("<h2>Backfill</h2><p class=\"lead\">Copies the tests of the inspections the Hub already holds into the per-attempt records, so older laptops have a history too. It can be run again at any time: nothing is stored twice and nothing is changed or removed.</p>");
        sb.Append("<p class=\"muted\">The Hub holds ").Append(inspections).Append(" inspection revisions and ").Append(legacy).Append(" older server records. A sealed inspection keeps only the last result of each test, so the attempts before it cannot be recovered here: they arrive when the laptop's USB synchronises with version 2.15 or later. ")
          .Append("The tester of an older test is known only when the test itself names one; otherwise the person who sealed the inspection is shown, marked Inspection level.</p>");
        var open = runs.FirstOrDefault(r => (string)r["state"] is "PAUSED" or "RUNNING");
        if (mayManage)
            sb.Append(Act("/dashboard/trace/backfill", csrf, open != null ? "Continue the backfill" : runs.Count == 0 ? "Run the backfill" : "Run the backfill again", "", open != null ? null : "Run the backfill now? It reads every inspection and stores the tests that are not stored yet. It works for up to 20 seconds at a time.", "Working, up to 20 seconds…"));
        else sb.Append("<p class=\"muted\">Only a Super Admin can run the backfill.</p>");
        if (totals.Count > 0)
            sb.Append("<h3>Test records stored now</h3>").Append(Table(totals, (k, r) => k switch { "origin" => E(OriginLabel((string)r[k])), _ => E(r[k]) },
                ("origin", "Source"), ("records", "Records"), ("superseded", "Copies not counted"), ("held", "Held for review"), ("per_test", "Tester per test"), ("session_level", "Session operator"), ("inspection_level", "Inspection level"), ("without_time", "Without own time")));
        sb.Append("<h3>Runs</h3>");
        if (runs.Count == 0) return sb.Append("<div class=\"empty\">The backfill has not been run yet.</div>").ToString();
        foreach (var r in runs)
        {
            sb.Append("<div class=\"card\"><div class=\"cardhead\"><h3>Run ").Append(r["run_id"]).Append(" ").Append(Status((string)r["state"] == "FINISHED" ? "COMPLETED" : (string)r["state"] == "PAUSED" ? "WAITING" : (string)r["state"] == "RUNNING" ? "PENDING" : "FAILED"))
              .Append("</h3><span class=\"muted\">started ").Append(E(r["started_at"])).Append(" by ").Append(OrNot(r["started_by_name"])).Append(r["finished_at"] != null ? ", finished " + E(r["finished_at"]) : "")
              .Append(" · <a href=\"/dashboard/trace/backfill/").Append(r["run_id"]).Append(".csv\">Report (CSV)</a></span></div><div class=\"kv\">");
            foreach (var (key, label) in BackfillCounts) sb.Append("<div class=\"").Append(key == "manual_review" && (long)r[key] > 0 ? "w" : "").Append("\"><b>").Append(r[key]).Append("</b><span>").Append(E(label)).Append("</span></div>");
            sb.Append("</div>");
            if (((string)r["last_error"]).Length > 0) sb.Append("<p class=\"bad\">Stopped: ").Append(E(r["last_error"])).Append("</p>");
            if ((long)r["manual_review"] > 0) sb.Append("<p class=\"muted\">The records needing review are under <a href=\"/dashboard/trace/held\">Records held for review</a> and listed in the report.</p>");
            sb.Append("</div>");
        }
        return sb.ToString();
    }

    // ================================================================ employee activity

    private static string ActivityForm(TraceStore.ActivityFilter f)
    {
        return "<form class=\"filters\" method=\"get\" action=\"/dashboard/employee-activity\" role=\"search\"><label>Employee <input type=\"search\" name=\"q\" value=\"" + HubText.Raw(f.Who) +
               "\" maxlength=\"100\" size=\"26\" placeholder=\"Employee ID, reference or name\"></label> <label>From <input type=\"date\" name=\"from\" value=\"" + E(f.From) + "\"></label> <label>To <input type=\"date\" name=\"to\" value=\"" + E(f.To) +
               "\"></label> <label>Test <input name=\"test\" value=\"" + HubText.Raw(f.Test) + "\" maxlength=\"80\" size=\"14\"></label> " +
               Choice("result", "Result", new[] { ("", "All"), ("PASS", "Pass"), ("FAIL", "Fail"), ("NOT_TESTED", "Not tested"), ("WARNING", "Warning"), ("SKIPPED", "Skipped"), ("COULD_NOT_CHECK", "Could not check") }, f.Result) +
               "<button>Show</button>" + (f.Query.Length > 0 ? "<a class=\"btn\" href=\"/dashboard/employee-activity\">Clear</a>" : "") + "</form>";
    }

    public static string EmployeeActivityList(TraceStore.ActivityFilter f, List<Dictionary<string, object>> people, string pager)
    {
        var sb = new StringBuilder("<h2>Employee Activity</h2><p class=\"lead\">What each person is recorded to have done: test attempts, QC decisions and the inspections they worked in. These are records of activity, listed by name. They are not a rating.</p>").Append(ActivityForm(f));
        if (people.Count == 0) return sb.Append("<div class=\"empty\">No test record names a person").Append(f.Query.Length > 0 ? " for these filters" : " yet").Append(".</div>").ToString();
        sb.Append("<p><a class=\"btn\" href=\"/dashboard/employee-activity.csv").Append(f.Query.Length > 0 ? "?" + E(f.Query) : "").Append("\">Export (CSV)</a></p>");
        sb.Append(Table(people, (k, r) => k switch
        {
            "name" => "<a href=\"/dashboard/employee-activity?q=" + U(((string)r["who"]).Length > 0 ? (string)r["who"] : (string)r["name"]) + (f.Query.Length > 0 ? "&" + E(f.Query) : "") + "\"><b>" + OrNot(r["name"]) + "</b></a>" +
                      ((long)r["names"] > 1 ? " <span class=\"muted\">and " + ((long)r["names"] - 1) + " other recorded " + ((long)r["names"] == 2 ? "name" : "names") + "</span>" : ""),
            "who" => ((string)r[k]).Length == 0 ? "<span class=\"muted\">Name only</span>" : "<span class=\"mono\">" + E(r[k]) + "</span>",
            "attempts" or "pass" or "fail" or "not_tested" or "other" or "laptops" or "per_test" => E(r[k]),
            _ => null,
        }, ("name", "Name as recorded"), ("who", "Employee reference or ID"), ("attempts", "Test records"), ("pass", "Pass"), ("fail", "Fail"), ("not_tested", "Not tested"), ("other", "Other results"), ("laptops", "Laptops"),
           ("per_test", "Recorded per test"), ("first_at", "First"), ("last_at", "Last")));
        sb.Append(pager).Append("<p class=\"muted\">In alphabetical order. \"Recorded per test\" counts the records on which this person was named as the tester of that test; the others name the person signed in on the laptop or the person who sealed the inspection, who may not have done every test. A fail is a finding about a laptop, not about the person who found it.</p>");
        return sb.ToString();
    }

    public static string EmployeeActivity(TraceStore.ActivityFilter f, List<Dictionary<string, object>> directory, Dictionary<string, object> totals, List<Dictionary<string, object>> attempts,
        List<Dictionary<string, object>> decisions, List<Dictionary<string, object>> sessions, string pager)
    {
        var sb = new StringBuilder("<p class=\"crumb\"><a href=\"/dashboard/employee-activity\">Employee Activity</a></p><h2>Activity of \"").Append(E(f.Who)).Append("\"</h2>").Append(ActivityForm(f));
        if (directory.Count > 0)
            sb.Append("<p class=\"muted\">Employee directory: ").Append(string.Join(", ", directory.Select(d => "<a href=\"/dashboard/employees/" + U((string)d["user_id"]) + "/history\">" + E(d["name"]) + "</a> <span class=\"mono\">" + E(d["user_id"]) +
                (d["employee_number"] is string n && n.Length > 0 ? " / " + E(n) : "") + "</span>" + (d["active"] is true ? "" : " (inactive)")))).Append(". Records stored under these references, numbers and names are included.</p>");
        else sb.Append("<p class=\"muted\">No employee of the directory matches. Shown are the records that carry exactly this reference, ID or name.</p>");
        long n = (long)totals["attempts"];
        var names = (List<Dictionary<string, object>>)totals["names"];
        if (names.Count > 1 || (names.Count == 1 && !string.Equals(names[0]["name"] as string, f.Who, StringComparison.OrdinalIgnoreCase)))
            sb.Append("<p>Recorded under: ").Append(string.Join(", ", names.Select(x => "<b>" + OrNot(x["name"]) + "</b>" + (((string)x["who"]).Length > 0 ? " <span class=\"mono muted\">" + E(x["who"]) + "</span>" : "") + " <span class=\"muted\">(" + x["n"] + " records, " + E(x["first_at"]) + " to " + E(x["last_at"]) + ")</span>")))
              .Append(". The name is kept as it was written at the time.</p>");
        sb.Append("<div class=\"statline\"><div><b>").Append(n).Append("</b>test records</div><div><b>").Append(totals["laptops"]).Append("</b>laptops</div><div><b>").Append(totals["sessions"]).Append("</b>inspection sessions</div><div><b>")
          .Append(decisions.Count).Append(decisions.Count >= 300 ? "+" : "").Append("</b>QC and approval actions</div></div>");
        if (n > 0)
        {
            sb.Append("<div class=\"statline\">");
            foreach (var s in (List<Dictionary<string, object>>)totals["by_status"]) sb.Append("<div><b>").Append(s["n"]).Append("</b>").Append(E(HubText.Plain((string)s["status"]))).Append("</div>");
            sb.Append("</div><p class=\"muted\">").Append(totals["per_test"]).Append(" of these records name this person as the tester of that test. ").Append(totals["session_level"]).Append(" name the person signed in on the laptop, and ")
              .Append(totals["inspection_level"]).Append(" the person who sealed the inspection: those may include tests somebody else did. A fail is a finding about a laptop, not about the person who found it.</p>");
        }
        sb.Append("<p><a class=\"btn\" href=\"/dashboard/employee-activity.csv?").Append(E(f.Query)).Append("\">Export test records (CSV)</a></p>");

        sb.Append("<h3>Test records</h3>");
        if (attempts.Count == 0) sb.Append("<div class=\"empty\">No test record for this person").Append((f.From + f.To + f.Test + f.Result).Length > 0 ? " with these filters" : "").Append(".</div>");
        else sb.Append(Table(attempts, (k, a) => k switch
        {
            "laptop" => a["laptop_id"] is string lid ? "<a href=\"/dashboard/trace/" + E(lid) + "\"><b>" + (((string)a["serial_number"]).Length == 0 ? "No serial number" : E(a["serial_number"])) + "</b></a><br><span class=\"muted\">" + E(a["manufacturer"] + " " + a["model"]) + "</span>" : "<span class=\"muted\">Held: laptop not identified</span>",
            "test" => "<b>" + E((a["test_name"] as string ?? "").Length > 0 ? a["test_name"] : a["test_id"]) + "</b>" + ((string)a["kind"] == "TEST" ? "" : " <span class=\"tag\">" + HubText.PlainHtml(a["kind"]) + "</span>"),
            "status" => ResultPill(a),
            "tester" => OrNot(a["tester_name"]) + ((a["tester_employee_ref"] as string ?? a["tester_employee_id"] as string) is { Length: > 0 } w ? "<br><span class=\"muted mono\">" + E(w) + "</span>" : ""),
            "attribution_level" => "<span title=\"" + E(AttributionTitle((string)a[k])) + "\">" + E(AttributionLabel((string)a[k])) + "</span>",
            "completed_at" => TimeCell(a),
            "duration_s" => Duration(a[k]),
            "origin" => E(OriginLabel((string)a[k])),
            "actions" => RecordLink(a),
            _ => null,
        }, ("completed_at", "Completed"), ("laptop", "Laptop"), ("test", "Test"), ("status", "Result"), ("tester", "Name as recorded"), ("attribution_level", "Attribution"), ("duration_s", "Duration"), ("comment", "Remarks"), ("origin", "Source"), ("actions", ""))).Append(pager);

        sb.Append("<h3>QC and approval actions</h3>");
        if (decisions.Count == 0) sb.Append("<div class=\"empty\">None recorded.</div>");
        else sb.Append(Table(decisions, (k, r) => k switch
        {
            "serial_number" => "<a href=\"" + E(r["link"]) + "\">" + (((string)r[k]).Length == 0 ? "Laptop" : E(r[k])) + "</a>",
            "result" => ((string)r[k]).Length == 0 ? "" : Status(((string)r[k]).ToUpperInvariant()),
            "matched" => (string)r[k] == "NAME" ? "<span class=\"muted\" title=\"ITMS has its own user list. This action is shown because the ITMS user's name is the same; the Hub cannot confirm it is the same person.\">Same name in ITMS</span>" : "Employee reference or name",
            _ => null,
        }, ("at", "When"), ("action", "Action"), ("result", "Decision"), ("serial_number", "Laptop"), ("name", "Name as recorded"), ("source", "Source"), ("matched", "Matched by")));

        sb.Append("<h3>Inspection sessions</h3>");
        if (sessions.Count == 0) sb.Append("<div class=\"empty\">None recorded.</div>");
        else sb.Append(Table(sessions, (k, r) => k switch
        {
            "serial_number" => "<a href=\"/dashboard/trace/" + E(r["laptop_id"]) + "\"><b>" + (((string)r[k]).Length == 0 ? "No serial number" : E(r[k])) + "</b></a><br><span class=\"muted\">" + E(r["laptop"]) + "</span>",
            "session" => r["session_number"] != null ? "Inspection " + r["session_number"] : r["session_id"] is string sid ? "<span class=\"mono\">" + E(Short(sid)) + "</span>" : "<span class=\"muted\">From a sealed inspection</span>",
            "attempts" or "pass" or "fail" => E(r[k]),
            _ => null,
        }, ("last_at", "Last record"), ("serial_number", "Laptop"), ("session", "Session"), ("first_at", "First record"), ("attempts", "Test records"), ("pass", "Pass"), ("fail", "Fail"), ("departments", "Department")));
        return sb.ToString();
    }

    /// <summary>On a connection's page: the scheduled refresh of ITMS laptop history (Super Admin).</summary>
    public static string HistoryRefreshSetting(Dictionary<string, object> row, string csrf, bool mayManage)
    {
        bool on = row.GetValueOrDefault("trace_refresh_enabled") is true;
        var sb = new StringBuilder("<h3 id=\"history-refresh\">Laptop history from this ITMS website</h3><p class=\"muted\">The Hub asks this ITMS website about a laptop when a Super Admin presses Refresh on the laptop's history page. ")
            .Append("It can also ask on its own, for laptops with recent activity or still in an open stage, at most ").Append(ItmsTraceability.MaxPerRun).Append(" laptops each time. This only reads from ITMS. It is off until you switch it on.</p>");
        sb.Append("<p>Scheduled refresh: <b>").Append(on ? "On, every " + row["trace_refresh_minutes"] + " minutes" : "Off").Append("</b>").Append(row.GetValueOrDefault("trace_refresh_last_at") != null ? " · last run " + E(row["trace_refresh_last_at"]) : "")
          .Append(row.GetValueOrDefault("trace_refresh_not_before") != null ? " · <span class=\"bad\">waiting after a failure until " + E(row["trace_refresh_not_before"]) + "</span>" : "").Append("</p>");
        if (!mayManage) return sb.ToString();
        sb.Append("<form method=\"post\" action=\"/dashboard/connect/").Append(U((string)row["code"])).Append("/history-refresh\" class=\"block\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
          .Append(Choice("enabled", "Scheduled refresh", new[] { ("false", "Off"), ("true", "On") }, on ? "true" : "false"))
          .Append("<label><span class=\"lt\">Every (minutes)</span> <input name=\"minutes\" type=\"number\" min=\"30\" max=\"10080\" required value=\"").Append(E(row.GetValueOrDefault("trace_refresh_minutes") ?? 360L)).Append("\"></label> <button type=\"submit\" data-busy=\"Saving…\">Save</button></form>");
        return sb.ToString();
    }
}
