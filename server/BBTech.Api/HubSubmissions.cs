using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: managing ITMS submissions. A submission is one laptop that a USB sent, or tried to send, to its ITMS
/// website. Since 2.12 the Laptop Tool sends straight to ITMS and tells the Hub only how it ended: the Hub never
/// holds a laptop's details, so it cannot send a laptop itself.
///
/// What "Retry" therefore does (<see cref="RetryAsync"/>): the Hub asks the submission's ORIGINAL ITMS website,
/// with that connection's own key, whether it has the request (the same request id). If ITMS has it, the submission
/// is marked received: it had arrived and only the confirmation was lost. If ITMS does not have it, the request for
/// a retry is recorded; the laptop is still saved on its USB, and the Laptop Tool sends it again to the same ITMS
/// website with the same request id at its next sync, which ITMS treats as the same request and never stores twice.
/// Nothing is ever sent to another ITMS website, and a submission ITMS already confirmed cannot be retried.
/// </summary>
public static class SubmissionStore
{
    public static readonly (string Value, string Label)[] Filters =
    {
        ("", "All"), ("successful", "Successful (received by ITMS)"), ("pending", "Pending (saved on the USB, not sent yet)"), ("failed", "Failed (not received, or rejected)"),
    };

    /// <summary>The stored outcomes behind a filter word. The words of before 2.15.0 (received, waiting, rejected) still work in old links.</summary>
    public static string OutcomesOf(string filter) => filter switch
    {
        "successful" or "received" => "RECEIVED,ALREADY_RECEIVED",
        "pending" => "PENDING",
        "failed" => "FAILED,UNAUTHORIZED,REJECTED",
        "waiting" => "PENDING,FAILED,UNAUTHORIZED",
        "rejected" => "REJECTED",
        _ => "",
    };

    public static bool IsReceived(string outcome) => outcome is "RECEIVED" or "ALREADY_RECEIVED";

    private const string Columns =
        @"s.registration_id, s.request_id::text AS request_id, s.serial_number, s.outcome, s.error_category, s.http_status, s.attempts, s.first_reported_at, s.last_reported_at,
          s.integration_code, s.environment, s.itms_stage, s.itms_channel, s.itms_stage_error, s.itms_stage_checked_at, s.itms_final_testing_status, s.itms_final_tested_at,
          s.itms_shipment_status, s.itms_shipped_at, s.itms_reported_at, s.retry_requested_at, s.retry_requested_by, s.retry_result,
          coalesce(i.name, s.integration_code) AS connection_name, (i.code IS NOT NULL AND i.archived_at IS NULL) AS connection_exists, coalesce(i.enabled, false) AS connection_enabled,
          u.label AS usb_label,
          CASE WHEN s.outcome IN ('RECEIVED','ALREADY_RECEIVED') AND s.serial_number <> '' THEN
               (SELECT count(*) FROM itms_submissions o WHERE o.integration_code = s.integration_code AND o.serial_number = s.serial_number AND o.outcome IN ('RECEIVED','ALREADY_RECEIVED')
                  AND (o.registration_id, o.request_id) <> (s.registration_id, s.request_id)) ELSE 0 END AS also_received,
          (SELECT n.laptop_id::text FROM inspections n WHERE n.itms_request_id = s.request_id AND n.laptop_id IS NOT NULL ORDER BY n.revision DESC LIMIT 1) AS laptop_id";

    private const string From = "FROM itms_submissions s LEFT JOIN integrations i ON i.code = s.integration_code LEFT JOIN usb_devices u ON u.registration_id = s.registration_id";

    private const string Where =
        @"WHERE (@c = '' OR s.integration_code = @c) AND (@u = '' OR s.registration_id = @u)
            AND (@q = '' OR upper(s.serial_number) LIKE '%' || upper(@q) || '%' OR s.request_id::text LIKE lower(@q) || '%' OR upper(s.registration_id) = upper(@q))";

    /// <summary>Submissions, newest first, with the counts of the three groups for the same connection, USB and search.</summary>
    public static async Task<(List<Dictionary<string, object>> Rows, long Total, Dictionary<string, long> Counts)> ListAsync(NpgsqlConnection conn, string connection, string filter, string usb, string q, int limit, int offset)
    {
        connection ??= ""; usb ??= ""; q = Like((q ?? "").Trim());
        string group = OutcomesOf(filter);
        var counts = new Dictionary<string, long> { ["successful"] = 0, ["pending"] = 0, ["failed"] = 0, ["rejected"] = 0 };
        foreach (var r in await Sql.RowsAsync(conn, null,
            @"SELECT s.outcome, count(*) AS n FROM itms_submissions s " + Where + " GROUP BY 1", ("c", connection), ("u", usb), ("q", q)))
        {
            string o = (string)r["outcome"]; long n = (long)r["n"];
            counts[IsReceived(o) ? "successful" : o == "PENDING" ? "pending" : "failed"] += n;
            if (o == "REJECTED") counts["rejected"] += n;
        }
        var rows = await Sql.RowsAsync(conn, null,
            "SELECT " + Columns + " " + From + " " + Where + " AND (@g = '' OR s.outcome = ANY (string_to_array(@g, ','))) ORDER BY s.last_reported_at DESC LIMIT @n OFFSET @o",
            ("c", connection), ("u", usb), ("q", q), ("g", group), ("n", limit), ("o", offset));
        long total = group.Length == 0 ? counts["successful"] + counts["pending"] + counts["failed"]
            : (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM itms_submissions s " + Where + " AND s.outcome = ANY (string_to_array(@g, ','))", ("c", connection), ("u", usb), ("q", q), ("g", group));
        return (rows, total, counts);
    }

    /// <summary>The text is matched as typed: the wildcard characters of LIKE have no meaning in a search.</summary>
    private static string Like(string q) => q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public static async Task<Dictionary<string, object>> FindAsync(NpgsqlConnection conn, string usb, Guid requestId) =>
        (await Sql.RowsAsync(conn, null, "SELECT " + Columns + " " + From + " WHERE s.registration_id = @u AND s.request_id = @r", ("u", usb ?? ""), ("r", requestId))).FirstOrDefault();

    public static Task<List<Dictionary<string, object>>> HistoryAsync(NpgsqlConnection conn, string usb, Guid requestId) =>
        Sql.RowsAsync(conn, null,
            "SELECT occurred_at, source, outcome, error_category, http_status, actor, detail FROM itms_submission_events WHERE registration_id = @u AND request_id = @r ORDER BY occurred_at DESC, event_id DESC LIMIT 200",
            ("u", usb ?? ""), ("r", requestId));

    internal static Task EventAsync(NpgsqlConnection conn, string usb, Guid requestId, string source, string outcome, string category, int? http, string actor, string detail) =>
        Sql.ExecAsync(conn, null,
            "INSERT INTO itms_submission_events (registration_id, request_id, source, outcome, error_category, http_status, actor, detail) VALUES (@u, @r, @s, @o, @c, @h, @a, @d)",
            ("u", usb), ("r", requestId), ("s", source), ("o", outcome ?? ""), ("c", category ?? ""), ("h", (object)http), ("a", actor ?? ""), ("d", detail ?? ""));

    /// <summary>What an error category of a sending means, for people. The category itself is shown beside it.</summary>
    public static string ErrorText(string outcome, string category, object http)
    {
        string code = http == null ? "" : " (HTTP " + Convert.ToString(http, CultureInfo.InvariantCulture) + ")";
        string c = (category ?? "").ToUpperInvariant();
        string what = outcome switch
        {
            "REJECTED" => "ITMS refused the laptop's details. Sending the same details again cannot succeed.",
            "UNAUTHORIZED" => "ITMS refused the API key the USB used. Check the key of this ITMS connection.",
            "FAILED" => c.Contains("TIMEOUT") ? "ITMS did not answer in time." : c.Contains("NETWORK") || c.Contains("UNREACHABLE") || c.Contains("OFFLINE") ? "The ITMS website could not be reached from the laptop."
                : c.Contains("SERVER") ? "ITMS answered with an error of its own." : "The sending did not succeed.",
            "PENDING" => c.Length == 0 ? "Saved on the USB. It has not been sent yet." : "Saved on the USB and not sent: the USB could not or may not send right now.",
            _ => "",
        };
        return what + (c.Length == 0 ? "" : " Reported by the Laptop Tool as " + HubText.Plain(c) + code + ".") + (c.Length == 0 && code.Length > 0 ? code : "");
    }

    /// <summary>See the class summary. Returns 200 with "result" (RECEIVED, NOT_IN_ITMS or the error category) and "message".</summary>
    public static async Task<ApiReply> RetryAsync(NpgsqlConnection conn, HttpClient http, string usb, Guid requestId, ServerUser by, CancellationToken ct)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        var s = await FindAsync(conn, usb, requestId);
        if (s == null) return ApiReply.Error(404, "NOT_FOUND", "No such submission.");
        string outcome = (string)s["outcome"], destination = s["integration_code"] as string ?? "", name = s["connection_name"] as string ?? destination;
        if (IsReceived(outcome)) return ApiReply.Error(409, "ALREADY_RECEIVED", "ITMS already received this submission. It is not sent again, so it cannot arrive twice.");
        if (destination.Length == 0) return ApiReply.Error(409, "NO_DESTINATION", "No ITMS website was recorded for this submission, so the Hub cannot ask one about it. The USB sends it at its next sync when it has permission.");
        var site = await ItmsApi.SiteAsync(conn, destination);
        if (site == null) return ApiReply.Error(409, "DESTINATION_REMOVED", "The ITMS website this submission was made for (" + name + ") was removed. A submission is never sent to another ITMS website.");
        if (!(bool)site["enabled"]) return ApiReply.Error(409, "DESTINATION_DISABLED", "The ITMS website this submission was made for (" + name + ") is switched off. Enable it under ITMS API Connections first. A submission is never sent to another ITMS website.");

        var answer = await ItmsRequestsApi.StatusAsync(http, site, new[] { requestId.ToString("D") }, ct);
        var parsed = answer.Ok ? ItmsStatusSync.Parse(answer.Json) : null;
        string result, message;
        if (parsed == null)
        {
            result = answer.Ok ? "UNEXPECTED" : answer.Error;
            message = "The Hub could not ask " + name + " about this submission. " + (result == "NOT_SUPPORTED" ? "This ITMS website cannot be asked about single requests yet." : ItmsApi.ErrorText(result)) +
                      " The retry is recorded. The laptop stays saved on " + usb + ", which sends it again to " + name + " with the same request at its next sync.";
            await MarkAsync(conn, usb, requestId, by, "Could not ask ITMS: " + result);
        }
        else if (parsed.TryGetValue(requestId.ToString("D"), out var a) && a.Received)
        {
            result = "RECEIVED";
            message = name + " already has this submission. It is now marked as received. Nothing was sent again.";
            await Sql.ExecAsync(conn, null,
                @"UPDATE itms_submissions SET outcome = 'ALREADY_RECEIVED', error_category = '', http_status = NULL, itms_stage_checked_at = NULL,
                         retry_requested_at = now(), retry_requested_by = @b, retry_result = 'ITMS confirmed it has this request'
                  WHERE registration_id = @u AND request_id = @r", ("b", by.UserId), ("u", usb), ("r", requestId));
        }
        else
        {
            result = "NOT_IN_ITMS";
            message = outcome == "REJECTED"
                ? name + " does not have this submission: it refused the laptop's details. The Laptop Tool does not send a rejected request again. On the laptop, correct what ITMS refused and use Send to ITMS, Send as a new request."
                : name + " does not have this submission yet. The retry is recorded. The laptop is still saved on " + usb + ", which sends it again to " + name + " with the same request at its next sync, so it cannot arrive twice.";
            await MarkAsync(conn, usb, requestId, by, "ITMS does not have this request");
        }
        await EventAsync(conn, usb, requestId, "HUB", result == "RECEIVED" ? "ALREADY_RECEIVED" : outcome, result is "RECEIVED" or "NOT_IN_ITMS" ? "" : result, answer.HttpStatus == 0 ? null : answer.HttpStatus, by.UserId,
            "Retry by " + by.Name + ": asked " + name + ". " + (result == "RECEIVED" ? "ITMS has the request." : result == "NOT_IN_ITMS" ? "ITMS does not have the request." : "ITMS could not be asked."));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "ITMS_SUBMISSION_RETRY", requestId.ToString("D"), outcome, result, usb + " -> " + destination, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["result"] = result, ["message"] = message, ["destination"] = destination });
    }

    private static Task MarkAsync(NpgsqlConnection conn, string usb, Guid requestId, ServerUser by, string result) =>
        Sql.ExecAsync(conn, null, "UPDATE itms_submissions SET retry_requested_at = now(), retry_requested_by = @b, retry_result = @x WHERE registration_id = @u AND request_id = @r",
            ("b", by.UserId), ("x", result), ("u", usb), ("r", requestId));
}

public static class SubmissionRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        static string At(string usb, Guid id) => "/dashboard/itms/" + Uri.EscapeDataString(usb) + "/" + id.ToString("D");

        web.MapGet("/itms", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            string connection = V2.Q(ctx, "connection") ?? "", outcome = V2.Q(ctx, "outcome") ?? "", usb = V2.Q(ctx, "usb") ?? "", q = (V2.Q(ctx, "q") ?? "").Trim();
            if (SubmissionStore.OutcomesOf(outcome).Length == 0) outcome = "";
            if (q.Length > 100) q = q.Substring(0, 100);
            const int size = 100; int pg = HardwarePages.PageNumber(ctx);
            var data = await SubmissionStore.ListAsync(c, connection, outcome, usb, q, size, (pg - 1) * size);
            string path = "/dashboard/itms?" + string.Join("&", new[] { ("connection", connection), ("outcome", outcome), ("usb", usb), ("q", q) }.Where(x => x.Item2.Length > 0).Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2)));
            return DashboardPages.Page("Submissions", HubPages.Notice(Msg(ctx), Good(ctx)) + HubPages.Submissions(data.Rows, data.Counts, await ItmsConnections.ListAsync(c), connection, outcome, usb, q,
                HardwarePages.Pager(path.TrimEnd('?'), pg, size, data.Rows.Count, data.Total), DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u)), u);
        }));

        web.MapGet("/itms/{usb}/{request:guid}", (HttpContext ctx, string usb, Guid request, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var s = await SubmissionStore.FindAsync(c, usb, request);
            return s == null ? Results.NotFound() : DashboardPages.Page("Submission", HubPages.Notice(Msg(ctx), Good(ctx)) +
                HubPages.SubmissionDetail(s, await SubmissionStore.HistoryAsync(c, usb, request), DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u)), u);
        }));

        web.MapPost("/itms/{usb}/{request:guid}/retry", (HttpContext ctx, string usb, Guid request, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await SubmissionStore.RetryAsync(c, http.Client, usb, request, u, ctx.RequestAborted);
            if (r.Status == 404) return Results.NotFound();
            bool good = r.Status < 300 && (string)r.Body["result"] == "RECEIVED";
            return Results.Redirect(At(usb, request) + "?ok=" + (good ? "1" : "0") + "&msg=" + Uri.EscapeDataString(r.Body.GetValueOrDefault("message") as string ?? "The retry was refused."));
        }));
    }
}

public static partial class HubPages
{
    private static bool MayRetry(Dictionary<string, object> r) => !SubmissionStore.IsReceived((string)r["outcome"]);

    private static string RetryForm(Dictionary<string, object> r, string csrf, string label) =>
        Act("/dashboard/itms/" + U((string)r["registration_id"]) + "/" + E(r["request_id"]) + "/retry", csrf, label, "",
            "Retry this submission? The Hub asks " + r["connection_name"] + " whether it already has it. If not, the retry is recorded and the USB sends it again to the same ITMS website with the same request. It is never sent anywhere else.", "Asking ITMS…");

    private static string Destination(Dictionary<string, object> r) =>
        string.IsNullOrEmpty(r["integration_code"] as string) ? "<span class=\"muted\">Not recorded</span>"
            : (r["connection_exists"] is true ? "<a href=\"/dashboard/connect/" + U((string)r["integration_code"]) + "\">" + E(r["connection_name"]) + "</a>" : E(r["connection_name"]) + " <span class=\"muted\">(removed)</span>") + " " + EnvBadge(r["environment"]);

    /// <summary>Submissions: every laptop a USB sent or tried to send to ITMS, with where it went, how it ended, and the way to retry one that failed.</summary>
    public static string Submissions(List<Dictionary<string, object>> rows, Dictionary<string, long> counts, List<Dictionary<string, object>> connections, string connection, string outcome, string usb, string q, string pager, string csrf, bool mayManage)
    {
        var sb = new StringBuilder("<h2>Submissions</h2><p class=\"lead\">Laptops sent to ITMS by the Laptop Tool. Each USB sends straight to its own ITMS website and reports here only how it ended; the laptop's details do not pass through the Hub.</p>");
        string Link(string f) => "/dashboard/itms?outcome=" + f + (string.IsNullOrEmpty(connection) ? "" : "&connection=" + U(connection)) + (string.IsNullOrEmpty(usb) ? "" : "&usb=" + U(usb)) + (string.IsNullOrEmpty(q) ? "" : "&q=" + U(q));
        sb.Append("<div class=\"statline\"><div><a href=\"").Append(E(Link("successful"))).Append("\"><b>").Append(counts["successful"]).Append("</b>successful: received by ITMS</a></div><div class=\"").Append(counts["pending"] > 0 ? "w" : "").Append("\"><a href=\"").Append(E(Link("pending"))).Append("\"><b>").Append(counts["pending"])
          .Append("</b>pending: waiting on a USB</a></div><div class=\"").Append(counts["failed"] > 0 ? "w" : "").Append("\"><a href=\"").Append(E(Link("failed"))).Append("\"><b>").Append(counts["failed"]).Append("</b>failed</a> <span class=\"muted\">(").Append(counts["rejected"]).Append(" rejected by ITMS)</span></div></div>");
        string shown = outcome switch { "received" => "successful", "waiting" or "rejected" => outcome, _ => outcome ?? "" };
        var filters = SubmissionStore.Filters.ToList();
        if (shown == "waiting") filters.Add(("waiting", "Waiting on a USB (pending or failed, will be sent again)"));
        if (shown == "rejected") filters.Add(("rejected", "Rejected by ITMS"));
        sb.Append("<form class=\"filters\" method=\"get\" action=\"/dashboard/itms\" role=\"search\">")
          .Append("<label>Search <input type=\"search\" name=\"q\" value=\"").Append(HubText.Raw(q)).Append("\" maxlength=\"100\" size=\"30\" placeholder=\"Serial number or submission ID\"></label> ")
          .Append(Choice("outcome", "Status", filters, shown))
          .Append(Choice("connection", "ITMS destination", new[] { ("", "All") }.Concat(connections.Select(c => ((string)c["code"], c["name"] + " (" + c["environment"] + ")"))), connection ?? ""))
          .Append(string.IsNullOrEmpty(usb) ? "" : "<input type=\"hidden\" name=\"usb\" value=\"" + E(usb) + "\">")
          .Append("<button>Show</button>").Append(string.IsNullOrEmpty(connection + outcome + usb + q) ? "" : "<a class=\"btn\" href=\"/dashboard/itms\">Clear</a>").Append("</form>");
        if (!string.IsNullOrEmpty(usb)) sb.Append("<p class=\"muted\">Only USB <a href=\"/dashboard/usbs/").Append(U(usb)).Append("\">").Append(E(usb)).Append("</a>.</p>");
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">").Append(counts["successful"] + counts["pending"] + counts["failed"] == 0 && string.IsNullOrEmpty(connection + usb + q) ? "No laptop has been sent to ITMS yet." : "Nothing matches.").Append("</div>").ToString();
        sb.Append(Table(rows, (k, r) => k switch
        {
            "request_id" => "<a class=\"mono\" href=\"/dashboard/itms/" + U((string)r["registration_id"]) + "/" + E(r[k]) + "\" title=\"" + E(r[k]) + "\">" + E(((string)r[k]).Substring(0, 8)) + "</a>",
            "serial_number" => string.IsNullOrEmpty(r[k] as string) ? "<span class=\"muted\">Not reported</span>" : SubmissionCell(k, r),
            "laptop_id" => r[k] is string lid ? "<a href=\"/dashboard/laptops/" + E(lid) + "\" title=\"" + E(lid) + "\">" + E(lid.Substring(0, 8)) + "</a>" : "<span class=\"muted\">Not known</span>",
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>" + (string.IsNullOrEmpty(r["usb_label"] as string) ? "" : "<br><span class=\"muted\">" + E(r["usb_label"]) + "</span>"),
            "connection_name" => Destination(r),
            "outcome" => SubmissionPill((string)r[k]) + (r["retry_requested_at"] != null && MayRetry(r) ? "<br><span class=\"muted\">Retry requested</span>" : ""),
            "error_category" => MayRetry(r) ? E(SubmissionStore.ErrorText((string)r["outcome"], (string)r[k], r["http_status"])) : "",
            "actions" => "<a href=\"/dashboard/itms/" + U((string)r["registration_id"]) + "/" + E(r["request_id"]) + "\">Details</a>" + (mayManage && MayRetry(r) ? " " + RetryForm(r, csrf, "Retry") : ""),
            _ => SubmissionCell(k, r),
        }, ("request_id", "Submission ID"), ("serial_number", "Serial number"), ("laptop_id", "Laptop ID"), ("registration_id", "USB"), ("connection_name", "ITMS destination"), ("outcome", "Status"),
           ("first_reported_at", "Submitted"), ("last_reported_at", "Last attempt"), ("attempts", "Attempts"), ("error_category", "Error details"),
           ("itms_stage", "Stage in ITMS"), ("itms_final_testing_status", "Final Testing in ITMS"), ("itms_shipment_status", "Shipment in ITMS"), ("itms_reported_at", "ITMS last answered"), ("actions", ""))).Append(pager).Append(ReportedByItmsNote);
        sb.Append("<p class=\"muted\"><b>Pending</b> and <b>failed</b> laptops are saved on their USB. The Laptop Tool sends them again to the same ITMS website with the same request, so a laptop can never arrive twice or reach another ITMS website. ")
          .Append("<b>Retry</b> asks that ITMS website whether it already has the request and records the retry; the Hub does not hold a laptop's details and cannot send one itself. <b>Rejected</b> means ITMS refused the details: it has to be corrected and sent as a new request from the laptop. ")
          .Append("Laptop ID is known when the inspection behind the submission has reached the Hub.</p>");
        return sb.ToString();
    }

    /// <summary>One submission: everything recorded about it, its error in words, its history of attempts and checks, and Retry.</summary>
    public static string SubmissionDetail(Dictionary<string, object> s, List<Dictionary<string, object>> history, string csrf, bool mayManage)
    {
        string usb = (string)s["registration_id"], outcome = (string)s["outcome"];
        var sb = new StringBuilder("<h2>Submission <span class=\"mono\">").Append(E(((string)s["request_id"]).Substring(0, 8))).Append("</span></h2><p><a href=\"/dashboard/itms\">All submissions</a></p>");
        sb.Append("<div class=\"tablewrap\"><table>");
        void Row(string k, string html) => sb.Append("<tr><th scope=\"row\">").Append(E(k)).Append("</th><td>").Append(html).Append("</td></tr>");
        Row("Submission ID (request)", "<span class=\"mono\">" + E(s["request_id"]) + "</span>");
        Row("Status", SubmissionPill(outcome));
        Row("Laptop serial number", string.IsNullOrEmpty(s["serial_number"] as string) ? "<span class=\"muted\">Not reported</span>" : E(s["serial_number"]));
        Row("Laptop ID", s["laptop_id"] is string lid ? "<a href=\"/dashboard/laptops/" + E(lid) + "\">" + E(lid) + "</a>" : "<span class=\"muted\">Not known: the inspection behind this submission has not reached the Hub</span>");
        Row("USB", "<a href=\"/dashboard/usbs/" + U(usb) + "\">" + E(usb) + "</a> " + E(s["usb_label"]));
        Row("ITMS destination", Destination(s) + (s["connection_exists"] is true && s["connection_enabled"] is not true ? " <span class=\"pill warn\">Switched off</span>" : ""));
        Row("Submitted (first report)", E(s["first_reported_at"]));
        Row("Last attempt", E(s["last_reported_at"]));
        Row("Attempts reported by the USB", E(s["attempts"]));
        if (MayRetry(s)) Row("Error details", E(SubmissionStore.ErrorText(outcome, s["error_category"] as string, s["http_status"])));
        if (ConfirmedByItms(s))
        {
            Row("Stage in ITMS", s["itms_stage"] is string st && st.Length > 0 ? E(ItmsStatusSync.Label(st)) + (s["itms_channel"] is string ch && ch.Length > 0 ? " " + E(ch) : "") : "<span class=\"muted\">Not known. " + E(ItmsStatusSync.ErrorText(s["itms_stage_error"] as string ?? "")) + "</span>");
            Row("Final Testing in ITMS", SubmissionCell("itms_final_testing_status", s));
            Row("Shipment in ITMS", SubmissionCell("itms_shipment_status", s));
            Row("ITMS last answered", s["itms_reported_at"] is string got && got.Length > 0 ? E(got) : "<span class=\"muted\">No answer yet</span>");
        }
        if (s["retry_requested_at"] != null) Row("Retry", "Requested by " + E(s["retry_requested_by"]) + " on " + E(s["retry_requested_at"]) + ". " + E(s["retry_result"]) + ".");
        sb.Append("</table></div>");
        if (MayRetry(s))
        {
            sb.Append("<h3>Retry</h3><p class=\"muted\">The Hub asks <b>").Append(E(s["connection_name"])).Append("</b>, the ITMS website this submission was made for, whether it already has this request. If it has, the submission is marked received. If not, the retry is recorded and the laptop, which is still saved on ")
              .Append(E(usb)).Append(", is sent again by the Laptop Tool to the same ITMS website with the same request at the USB's next sync. ITMS treats a repeated request as the same one, so a laptop cannot be stored twice. A submission is never sent to another ITMS website.</p>");
            sb.Append(mayManage ? RetryForm(s, csrf, "Retry this submission") : "<p class=\"muted\">Only a Super Admin can retry a submission.</p>");
        }
        else sb.Append("<p class=\"muted\">ITMS received this submission. It cannot be retried: sending it again is not needed and is not possible from the Hub.</p>");
        sb.Append("<h3>History</h3>").Append(history.Count == 0 ? "<p class=\"empty\">No history is recorded for this submission.</p>" : Table(history, (k, r) => k switch
        {
            "source" => E((string)r[k] switch { "USB" => "Laptop Tool report", "HUB" => "Hub check with ITMS", _ => "Earlier state" }),
            "outcome" => string.IsNullOrEmpty(r[k] as string) ? "" : SubmissionPill((string)r[k]),
            "error_category" => string.IsNullOrEmpty(r[k] as string) ? "" : E(HubText.Plain((string)r[k])) + (r["http_status"] == null ? "" : " <span class=\"muted\">HTTP " + E(r["http_status"]) + "</span>"),
            _ => null,
        }, ("occurred_at", "When"), ("source", "What"), ("outcome", "Status after it"), ("error_category", "Error"), ("actor", "By"), ("detail", "Detail")));
        return sb.ToString();
    }
}
