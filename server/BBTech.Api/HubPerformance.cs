using System.Globalization;
using System.Net;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Employee performance, read from stored inspections only. Every figure uses the latest revision of each inspection
/// in the period (completion time in the reporting time zone, as on the Dashboard), and each inspection is attributed to
/// exactly one employee: by the permanent employee reference sealed in the record (2.0 and later) or, for older records
/// without one, by the employee ID that was sealed (a user id or an employee number). Names shown are the current ones;
/// the names as sealed stay on each inspection.
/// </summary>
public static class EmployeePerformance
{
    /// <summary>The period's latest inspections with the employee each one belongs to (emp_id; NULL when no employee matches).</summary>
    private const string Attributed = @"
        WITH a AS (
            SELECT i.*, ((i.completed_at AT TIME ZONE @tz)::date) AS local_day,
                   coalesce(e.user_id, nullif(coalesce(i.operator_employee_ref, ''), '')) AS emp_id
            FROM inspections i
            LEFT JOIN LATERAL (
                SELECT u.user_id FROM users u
                WHERE (coalesce(i.operator_employee_ref, '') <> '' AND u.user_id = i.operator_employee_ref)
                   OR (coalesce(i.operator_employee_ref, '') = '' AND coalesce(i.operator_employee_id, '') <> ''
                       AND (u.user_id = i.operator_employee_id OR u.employee_number = i.operator_employee_id))
                ORDER BY (u.user_id = i.operator_employee_ref OR u.user_id = i.operator_employee_id) DESC, (u.deleted_at IS NOT NULL), u.user_id
                LIMIT 1) e ON true
            WHERE i.is_latest AND i.completed_at >= (@from::timestamp AT TIME ZONE @tz) AND i.completed_at < (@to::timestamp AT TIME ZONE @tz))";

    private const string Counts = @"
        count(*) AS inspections, count(DISTINCT laptop_id) AS unique_laptops,
        count(*) FILTER (WHERE outcome = 'PASSED') AS passed, count(*) FILTER (WHERE outcome = 'FAILED') AS failed,
        count(*) FILTER (WHERE outcome = 'INCOMPLETE') AS incomplete,
        count(*) FILTER (WHERE work_category = 'GENERAL') AS general_testing, count(*) FILTER (WHERE work_category = 'DEPARTMENTAL') AS departmental,
        count(*) FILTER (WHERE department_mismatch) AS cross_department, count(DISTINCT local_day) AS active_days, max(completed_at) AS last_completed";

    private static (string, object)[] P(ReportPeriod p, string tz, params (string, object)[] more) =>
        new (string, object)[] { ("from", p.From.ToDateTime(TimeOnly.MinValue)), ("to", p.ToExclusive.ToDateTime(TimeOnly.MinValue)), ("tz", tz) }.Concat(more).ToArray();

    /// <summary>One row per employee (and one for inspections no employee matches), most inspections first.</summary>
    public static Task<List<Dictionary<string, object>>> RankingAsync(NpgsqlConnection conn, ReportPeriod p, string tz) =>
        Sql.RowsAsync(conn, null, Attributed + $@"
            SELECT a.emp_id, coalesce(max(u.name), max(a.operator_name)) AS name, max(u.employee_number) AS employee_number,
                   bool_or(u.user_id IS NOT NULL) AS known, {Counts}
            FROM a LEFT JOIN users u ON u.user_id = a.emp_id
            GROUP BY a.emp_id ORDER BY a.emp_id IS NULL, count(*) DESC, 2", P(p, tz));

    public static async Task<Dictionary<string, object>> SummaryAsync(NpgsqlConnection conn, string userId, ReportPeriod p, string tz) =>
        (await Sql.RowsAsync(conn, null, Attributed + $" SELECT {Counts} FROM a WHERE a.emp_id = @u", P(p, tz, ("u", userId ?? ""))))[0];

    /// <summary>Per local day, in the same shape as the Dashboard's trend.</summary>
    public static Task<List<Dictionary<string, object>>> DailyAsync(NpgsqlConnection conn, string userId, ReportPeriod p, string tz) =>
        Sql.RowsAsync(conn, null, Attributed + @"
            SELECT local_day::text AS day, count(*) AS total_inspections, count(DISTINCT laptop_id) AS unique_laptops, count(*) FILTER (WHERE laptop_id IS NULL) AS identity_unverified,
                   count(*) FILTER (WHERE outcome = 'PASSED') AS passed, count(*) FILTER (WHERE outcome = 'FAILED') AS failed, count(*) FILTER (WHERE outcome = 'INCOMPLETE') AS incomplete
            FROM a WHERE a.emp_id = @u GROUP BY 1 ORDER BY 1", P(p, tz, ("u", userId ?? "")));

    /// <summary>Inspections per employee per local day, for the small trend beside each name. Key "" is the row no employee matches.</summary>
    public static async Task<Dictionary<string, Dictionary<DateOnly, long>>> TrendsAsync(NpgsqlConnection conn, ReportPeriod p, string tz)
    {
        var map = new Dictionary<string, Dictionary<DateOnly, long>>(StringComparer.Ordinal);
        foreach (var r in await Sql.RowsAsync(conn, null, Attributed + " SELECT coalesce(a.emp_id, '') AS emp_id, local_day::text AS day, count(*) AS n FROM a GROUP BY 1, 2", P(p, tz)))
        {
            if (!map.TryGetValue((string)r["emp_id"], out var days)) map[(string)r["emp_id"]] = days = new Dictionary<DateOnly, long>();
            days[DateOnly.ParseExact((string)r["day"], "yyyy-MM-dd", CultureInfo.InvariantCulture)] = Convert.ToInt64(r["n"], CultureInfo.InvariantCulture);
        }
        return map;
    }

    /// <summary>The employee's inspections in the period (latest revisions), newest first, with "total" for paging.</summary>
    public static Task<List<Dictionary<string, object>>> InspectionsAsync(NpgsqlConnection conn, string userId, ReportPeriod p, string tz, int limit, int offset) =>
        Sql.RowsAsync(conn, null, Attributed + @"
            SELECT inspection_id, revision, mode, work_category, outcome, department, operator_name, operator_employee_id, performer_department,
                   department_mismatch, department_override, serial_number, model, completed_at, count(*) OVER () AS total
            FROM a WHERE a.emp_id = @u ORDER BY completed_at DESC, inspection_id LIMIT @l OFFSET @o", P(p, tz, ("u", userId ?? ""), ("l", limit), ("o", offset)));
}

/// <summary>Pages of the Employees &amp; Performance and Reports sections.</summary>
public static class PerformancePages
{
    private const int PageSize = 100;
    private static string E(object v) => WebUtility.HtmlEncode(v switch { null => "", DateTime d => HubTime.Show(d, HubText.Zone), _ => HubText.Times(Convert.ToString(v, CultureInfo.InvariantCulture)) });
    private static string U(string v) => Uri.EscapeDataString(v ?? "");
    private static long L(object v) => v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);

    /// <summary>Without a chosen period these pages show this month: one day is too little to compare people.</summary>
    private static async Task<ReportPeriod> PeriodAsync(HttpContext ctx, NpgsqlConnection c, ReportPeriod p, string tz) =>
        string.IsNullOrEmpty(V2.Q(ctx, "period")) ? ReportPeriod.Parse("month", null, null, await Dashboard.TodayAsync(c, tz)) : p;

    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed)
    {
        web.MapGet("/performance", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            p = await PeriodAsync(ctx, c, p, tz);
            var ranking = db.ReadAsync(x => EmployeePerformance.RankingAsync(x, p, tz)); var summary = db.ReadAsync(x => Dashboard.SummaryAsync(x, p, tz)); var trends = db.ReadAsync(x => EmployeePerformance.TrendsAsync(x, p, tz));
            return DashboardPages.Page("Performance", Performance(p, await ranking, await summary, await trends), u);
        }));
        web.MapGet("/employees/{id}/history", (HttpContext ctx, string id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var user = (await HubQueries.UsersAsync(c)).FirstOrDefault(r => (string)r["user_id"] == id);
            if (user == null) return Results.NotFound();
            p = await PeriodAsync(ctx, c, p, tz);
            int page = HardwarePages.PageNumber(ctx);
            var chart = p.ToExclusive.DayNumber - p.From.DayNumber > 1 ? p : new ReportPeriod("custom", p.ToExclusive.AddDays(-14), p.ToExclusive);
            return DashboardPages.Page("Employee performance", Employee(user, p, await EmployeePerformance.SummaryAsync(c, id, p, tz), chart, await EmployeePerformance.DailyAsync(c, id, chart, tz),
                await EmployeePerformance.InspectionsAsync(c, id, p, tz, PageSize, (page - 1) * PageSize), page), u);
        }));
        web.MapGet("/reports", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            p = await PeriodAsync(ctx, c, p, tz);
            return DashboardPages.Page("Reports", Reports(p, await Dashboard.SummaryAsync(c, p, tz)), u);
        }));
    }

    private static string Query(ReportPeriod p) => DashboardPages.PeriodQuery(p);

    public static string Performance(ReportPeriod p, List<Dictionary<string, object>> rows, Dictionary<string, object> summary, Dictionary<string, Dictionary<DateOnly, long>> trends = null)
    {
        var f = (Dictionary<string, object>)summary["figures"];
        var sb = new StringBuilder("<h2>Employee performance</h2>").Append(DashboardPages.PeriodBar(p, "/dashboard/performance"));
        long total = rows.Sum(r => L(r["inspections"])), unlinked = rows.Where(r => r["emp_id"] == null).Sum(r => L(r["inspections"]));
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">No inspection in this period. Choose a longer period above.</div>").ToString();
        sb.Append(HubPages.Table(rows, (k, r) => k switch
        {
            "name" => r["emp_id"] == null ? "<span class=\"muted\">Not linked to an employee</span>"
                    : (bool)r["known"] ? "<a href=\"/dashboard/employees/" + U((string)r["emp_id"]) + "/history?" + E(Query(p)) + "\">" + E(r[k]) + "</a> <span class=\"muted\">" + E(r["employee_number"]) + "</span>"
                    : E(r[k]) + " <span class=\"muted\">unknown reference " + E(r["emp_id"]) + "</span>",
            "failed" => L(r[k]) > 0 ? "<span class=\"bad\">" + E(r[k]) + "</span>" : E(r[k]),
            "trend" => trends != null && trends.TryGetValue(r["emp_id"] as string ?? "", out var days) ? DashboardPages.Spark(DashboardPages.Buckets(p, days), "Inspections over " + p.Label) : "",
            "pass_rate" => L(r["passed"]) + L(r["failed"]) == 0 ? "" : (100.0 * L(r["passed"]) / (L(r["passed"]) + L(r["failed"]))).ToString("0", CultureInfo.InvariantCulture) + "%",
            "per_day" => L(r["active_days"]) == 0 ? "" : (L(r["inspections"]) / (double)L(r["active_days"])).ToString("0.0", CultureInfo.InvariantCulture),
            _ => null,
        }, ("name", "Employee"), ("trend", "Trend"), ("inspections", "Inspections"), ("unique_laptops", "Laptops"), ("passed", "Passed"), ("failed", "Failed"), ("incomplete", "Incomplete"), ("pass_rate", "Pass rate"),
           ("active_days", "Active days"), ("per_day", "Per day"), ("last_completed", "Last inspection")));
        sb.Append("<p class=\"muted\">").Append(total.ToString("#,0", CultureInfo.InvariantCulture)).Append(" inspections in ").Append(E(p.Label))
          .Append(" (the Dashboard counts ").Append(E(f["total_inspections"])).Append("). Latest revision of each inspection only, so a correction never counts twice. ")
          .Append("Each inspection belongs to the employee chosen at Finish, by the employee reference sealed in the record; older records without one are matched by the sealed employee ID.");
        if (unlinked > 0) sb.Append(" ").Append(unlinked).Append(" inspection(s) name no employee the Hub knows, so they are listed separately.");
        sb.Append(" Trend is inspections per day (per month over long periods) across the chosen period. Pass rate is passed out of passed plus failed; incomplete inspections are not counted as failures.");
        sb.Append(" Laptops are unique per employee and do not add up across rows. Departmental, General Testing and cross-department counts are on each employee's page. The employee is the one chosen on the shared USB, not a separate sign-in.</p>");
        return sb.ToString();
    }

    public static string Employee(Dictionary<string, object> user, ReportPeriod p, Dictionary<string, object> s, ReportPeriod chartPeriod, List<Dictionary<string, object>> daily,
        List<Dictionary<string, object>> rows, int page)
    {
        string id = (string)user["user_id"], path = "/dashboard/employees/" + U(id) + "/history";
        var sb = new StringBuilder("<h2>").Append(E(user["name"])).Append(" <span class=\"muted\">").Append(E(user["employee_number"])).Append("</span></h2>");
        sb.Append("<p><a href=\"/dashboard/performance?").Append(E(Query(p))).Append("\">← Performance</a> · <a href=\"/dashboard/employees\">Employees</a> · registered in ")
          .Append(E(string.IsNullOrEmpty(user["departments"] as string) ? "no department" : user["departments"])).Append(" · ").Append((bool)user["active"] ? "active" : "disabled").Append("</p>");
        sb.Append(DashboardPages.PeriodBar(p, path));
        sb.Append("<div class=\"grid\">");
        foreach (var (k, label) in new[] { ("inspections", "inspections"), ("unique_laptops", "unique laptops"), ("passed", "passed"), ("failed", "failed"), ("incomplete", "incomplete") })
            sb.Append("<div class=\"fig\"><div class=\"n\">").Append(E(s[k])).Append("</div><div class=\"l\">").Append(label).Append("</div></div>");
        sb.Append("</div><p class=\"muted\">Departmental ").Append(E(s["departmental"])).Append(" · General Testing ").Append(E(s["general_testing"])).Append(" · cross-department ").Append(E(s["cross_department"]))
          .Append(" · active on ").Append(E(s["active_days"])).Append(L(s["active_days"]) == 1 ? " day" : " days")
          .Append(L(s["active_days"]) > 0 ? " · " + (L(s["inspections"]) / (double)L(s["active_days"])).ToString("0.0", CultureInfo.InvariantCulture) + " per active day" : "").Append(". Latest revision of each inspection.</p>");
        sb.Append("<h3>Inspections per ").Append(chartPeriod.ToExclusive.DayNumber - chartPeriod.From.DayNumber > 62 ? "month" : "day").Append(" <span class=\"muted\">").Append(E(chartPeriod.Label)).Append("</span></h3>")
          .Append(DashboardPages.Chart(chartPeriod, daily))
          .Append("<h3>Outcome per ").Append(chartPeriod.ToExclusive.DayNumber - chartPeriod.From.DayNumber > 62 ? "month" : "day").Append("</h3>").Append(DashboardPages.OutcomeChart(chartPeriod, daily));
        sb.Append("<h3>Inspections</h3><p class=\"muted\">Each record shows the name, employee ID and departments as they were when it was sealed; later edits or transfers never rewrite them. Open an inspection to see all its revisions.</p>");
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">No inspection in this period.</div>").ToString();
        sb.Append(HubPages.Table(rows, (k, r) => k switch
        {
            "inspection_id" => "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(Convert.ToString(r[k], CultureInfo.InvariantCulture)?.Substring(0, 8)) + "</a>",
            "work_category" => (r[k] as string) switch { "GENERAL" => "General Testing", "DEPARTMENTAL" => "Departmental Work", _ => "—" },
            "department_mismatch" => (bool)r[k] ? "<span class=\"warn\">yes" + ((bool)r["department_override"] ? " (acknowledged)" : "") + "</span>" : "",
            _ => null,
        }, ("inspection_id", "Inspection"), ("revision", "Rev."), ("completed_at", "Completed"), ("work_category", "Work"), ("mode", "Mode"), ("department", "Department"),
           ("operator_name", "Name as sealed"), ("operator_employee_id", "ID as sealed"), ("performer_department", "Registered in (then)"), ("department_mismatch", "Cross-department"),
           ("outcome", "Outcome"), ("serial_number", "Serial"), ("model", "Model")));
        sb.Append(HardwarePages.Pager(path + "?" + Query(p), page, PageSize, rows.Count, L(rows[0]["total"])));
        return sb.ToString();
    }

    public static string Reports(ReportPeriod p, Dictionary<string, object> summary)
    {
        string q = Query(p), from = p.From.ToString("yyyy-MM-dd"), to = p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd");
        var sb = new StringBuilder("<h2>Reports</h2>").Append(DashboardPages.PeriodBar(p, "/dashboard/reports"));
        sb.Append("<h3>Every figure for this period</h3>").Append(DashboardPages.AllFigures(p, summary));
        sb.Append("<h3>Reports and exports</h3><div class=\"tablewrap\"><table><tr><th scope=\"col\">Report</th><th scope=\"col\">What it answers</th></tr>");
        void Row(string href, string name, string what) => sb.Append("<tr><td class=\"nw\"><a href=\"").Append(E(href)).Append("\">").Append(E(name)).Append("</a></td><td>").Append(E(what)).Append("</td></tr>");
        Row("/dashboard/performance?" + q, "Employee performance", "Inspections, unique laptops and results per employee, with each employee's daily trend.");
        Row("/dashboard/analytics?" + q, "Testing analytics", "Which tests pass and fail, by department, by the performer's department and by laptop model.");
        Row("/dashboard/inspections?from=" + from + "&to=" + to, "Inspection history", "Every inspection of the period with its revisions, searchable.");
        Row("/dashboard/inspections.csv?from=" + from + "&to=" + to, "Inspections (CSV)", "The period's inspections as a spreadsheet, latest revisions, with revision numbers.");
        Row("/dashboard/inspections.csv?revisions=all&from=" + from + "&to=" + to, "Inspections with all revisions (CSV)", "Every stored revision, for traceability.");
        Row("/dashboard/work", "Laptop status", "Where each laptop stands in each department now.");
        Row("/dashboard/sync?" + q, "Sync & backup", "Whether every USB synchronised and its inspections are backed up.");
        Row("/dashboard/audit", "Audit log (and CSV)", "Every administrative change and refused request.");
        return sb.Append("</table></div>").ToString();
    }
}
