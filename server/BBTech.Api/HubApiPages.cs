using System.Text;

namespace BBTech.Api;

/// <summary>Shared pieces of the API Connections pages, and the ITMS website block of a USB's page. A credential is never written into a page.</summary>
public static partial class HubPages
{
    private static string CredentialText(Dictionary<string, object> r) => (string)r["credential"] switch
    {
        "SET" => "Saved, ends in ••••" + E(r["secret_hint"]) + " (encrypted)",
        "UNREADABLE" => "<span class=\"bad\">Cannot be read: enter it again</span>",
        _ => "<span class=\"warn\">Not set</span>",
    };

    private static string Choice(string name, string label, IEnumerable<(string Value, string Text)> options, string selected) =>
        "<label>" + E(label) + " <select name=\"" + E(name) + "\">" +
        string.Concat(options.Select(o => "<option value=\"" + E(o.Value) + "\"" + (o.Value == selected ? " selected" : "") + ">" + E(o.Text) + "</option>")) + "</select></label> ";

    /// <summary>The environment, always shown the same way so production is never mistaken for a test system.</summary>
    public static string EnvBadge(object environment)
    {
        string e = (environment as string ?? "").ToLowerInvariant();
        return e.Length == 0 ? "" : "<span class=\"env env-" + E(e) + "\">" + E(e.ToUpperInvariant()) + "</span>";
    }

    /// <summary>One cell of a submission row, shared by every table that lists submissions.</summary>
    private static string SubmissionCell(string k, Dictionary<string, object> r) => k switch
    {
        "outcome" => SubmissionPill((string)r[k]),
        "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
        "error_category" => E(HubText.Plain((string)r[k])),
        // What the ITMS website reported; "not known" with the reason when it has not answered. Never worked out here.
        "itms_stage" => r[k] is not string stage || (string)r["outcome"] is not ("RECEIVED" or "ALREADY_RECEIVED") ? "" :
            stage.Length == 0 ? "<span class=\"muted\" title=\"" + E(ItmsStatusSync.ErrorText(r.GetValueOrDefault("itms_stage_error") as string ?? "")) + "\">Not known</span>" :
            E(ItmsStatusSync.Label(stage)) + (r.GetValueOrDefault("itms_channel") is string ch && ch.Length > 0 ? " <span class=\"muted\">" + E(ch) + "</span>" : ""),
        // 2.15.0: Final Testing and shipment are recorded in ITMS only. A value ITMS did not send is said to be not reported.
        "itms_final_testing_status" => !ConfirmedByItms(r) ? "" : r[k] is not string ft ? NotReportedByItms :
            E(ItmsStatusSync.FinalTestingLabel(ft)) + (r.GetValueOrDefault("itms_final_tested_at") is string tested && tested.Length > 0 ? " <span class=\"muted\">tested " + E(tested) + "</span>" : ""),
        "itms_shipment_status" => !ConfirmedByItms(r) ? "" : r[k] is not string sh ? NotReportedByItms :
            E(ItmsStatusSync.ShipmentLabel(sh)) + (r.GetValueOrDefault("itms_shipped_at") is string shipped && shipped.Length > 0 ? " <span class=\"muted\">" + (sh == "shipped" ? "on " : "shipped ") + E(shipped) + "</span>" : ""),
        // When the Hub last got a usable answer from ITMS for this laptop; a later try that failed is said beside it.
        "itms_reported_at" => !ConfirmedByItms(r) ? "" :
            (r[k] is string got && got.Length > 0 ? E(got) : "<span class=\"muted\">No answer yet</span>") +
            (r[k] is string && r.GetValueOrDefault("itms_stage_error") is string err && err.Length > 0 ? " <span class=\"warn\" title=\"" + E(ItmsStatusSync.ErrorText(err)) + "\">last try failed</span>" : ""),
        "connection_name" => E(r.GetValueOrDefault("connection_name") ?? r.GetValueOrDefault("integration_code")) + " " + EnvBadge(r["environment"]),
        "environment" => EnvBadge(r[k]),
        // The same laptop confirmed more than once by the same ITMS website: by another USB, or sent again as a new request.
        "serial_number" => E(r[k]) + (r.GetValueOrDefault("also_received") is long n && n > 0 ? " <span class=\"warn\">received " + (n + 1) + " times by this ITMS website</span>" : ""),
        _ => null,
    };

    /// <summary>Laptops reported as sent: one row each, always with the ITMS website and environment it went to.</summary>
    private static string SubmissionTable(List<Dictionary<string, object>> rows, bool withUsb, bool withConnection = true) =>
        Table(rows, SubmissionCell, (withUsb ? new[] { ("registration_id", "USB") } : Array.Empty<(string, string)>()).Concat(new[] { ("last_reported_at", "When"), ("serial_number", "Serial number") })
            .Concat(withConnection ? new[] { ("connection_name", "Sent to") } : new[] { ("environment", "Environment") })
            .Concat(new[] { ("outcome", "Outcome") })
            .Concat(rows.Count > 0 && rows[0].ContainsKey("itms_stage") ? new[] { ("itms_stage", "Stage in ITMS") } : Array.Empty<(string, string)>())
            .Concat(rows.Count > 0 && rows[0].ContainsKey("itms_shipment_status")
                ? new[] { ("itms_final_testing_status", "Final Testing in ITMS"), ("itms_shipment_status", "Shipment in ITMS"), ("itms_reported_at", "ITMS last answered") } : Array.Empty<(string, string)>())
            .Concat(new[] { ("error_category", "Problem"), ("attempts", "Attempts") }).ToArray())
        + (rows.Count > 0 && rows[0].ContainsKey("itms_shipment_status") ? ReportedByItmsNote : "");

    private static bool ConfirmedByItms(Dictionary<string, object> r) => (string)r["outcome"] is "RECEIVED" or "ALREADY_RECEIVED";

    private const string NotReportedByItms = "<span class=\"muted\">" + ItmsStatusSync.NotReported + "</span>";

    /// <summary>Said under every table that shows what ITMS reported, so nobody takes it for something the Hub decides.</summary>
    public const string ReportedByItmsNote =
        "<p class=\"muted\"><b>Stage in ITMS</b>, <b>Final Testing in ITMS</b> and <b>Shipment in ITMS</b> show what the ITMS website reported when the Hub last asked it (<b>ITMS last answered</b>). " +
        "They are recorded in ITMS only. Nothing in the Hub changes them, and the Hub does not work them out. " +
        "<b>Sold</b> is the ITMS stage for a laptop that was sold. Whether it was shipped or delivered is shown under Shipment in ITMS. " +
        "<b>" + ItmsStatusSync.NotReported + "</b> means this ITMS website did not send that information.</p>";

    private static string SubmissionPill(string outcome) => outcome switch
    {
        "RECEIVED" => StatePill(("Received", "ok")),
        "ALREADY_RECEIVED" => StatePill(("Received (already there)", "ok")),
        "REJECTED" => StatePill(("Rejected by ITMS", "bad")),
        "UNAUTHORIZED" => StatePill(("Failed: API key refused", "warn")),
        "FAILED" => StatePill(("Failed: will retry", "warn")),
        _ => StatePill(("Pending", "warn")),
    };

    /// <summary>The ITMS website of a USB in one pill and name: where it sends, and whether it can send now.</summary>
    public static string UsbItmsCell(string reason, Dictionary<string, object> connection)
    {
        if (connection == null) return reason == "NOT_PERMITTED" ? "<span class=\"muted\">Disabled (no permission)</span>" : ItmsListPill(reason);
        return "<b>Enabled</b><br><span class=\"lname\">" + E(connection["name"]) + "</span> " + EnvBadge(connection["environment"]) + "<br>" + ItmsListPill(reason);
    }

    /// <summary>
    /// The ITMS block on a USB's page: the one ITMS website this USB sends to, whether it can send now, and (Super Admin
    /// only) the choice. <paramref name="available"/> are the connections that are switched on.
    /// </summary>
    public static string UsbItms(Dictionary<string, object> u, string csrf, bool mayManage, List<Dictionary<string, object>> recent, List<Dictionary<string, object>> available,
        (string Reason, Dictionary<string, object> Connection) readiness)
    {
        string id = (string)u["registration_id"], mine = u.GetValueOrDefault("integration_code") as string ?? "", reason = readiness.Reason;
        var now = readiness.Connection;
        string status = ItmsReadiness.StatusOf(reason);
        var sb = new StringBuilder("<h3 id=\"itms\">ITMS submission</h3><div class=\"tablewrap\"><table><tr><th scope=\"row\">Allow ITMS submission</th><td>")
            .Append(mine.Length > 0 ? "<b>Enabled</b>" : "<b>Disabled</b> (no permission) <span class=\"muted\">This USB is a full inspection USB (inspection, detection, reports, sync). It does not send laptops to ITMS.</span>")
            .Append("</td></tr>");
        if (mine.Length > 0) sb.Append("<tr><th scope=\"row\">ITMS website</th><td>");
        if (now != null) sb.Append("<a href=\"/dashboard/connect/").Append(U((string)now["code"])).Append("\"><b>").Append(E(now["name"])).Append("</b></a> ").Append(EnvBadge(now["environment"]))
            .Append(u["itms_granted_at"] != null ? " <span class=\"muted\">chosen by " + E(u["itms_granted_by"]) + " on " + E(u["itms_granted_at"]) + "</span>" : "");
        else if (mine.Length > 0) sb.Append("<span class=\"muted\">The connection no longer exists.</span>");
        if (mine.Length > 0) sb.Append("</td></tr>");
        if (now != null || reason != "NOT_PERMITTED")
        {
            sb.Append("<tr><th scope=\"row\">Sending now</th><td>").Append(ItmsListPill(reason)).Append(' ').Append(E(ItmsReadiness.Message(reason)));
            if (now != null && status is ItmsReadiness.ConnectionNotConfigured or ItmsReadiness.ConnectionTestRequired or ItmsReadiness.ConnectionInactive)
                sb.Append(" <a href=\"/dashboard/connect/").Append(U((string)now["code"])).Append("\">Open the connection</a>");
            sb.Append("</td></tr>");
        }
        sb.Append("</table></div>");
        if (!mayManage) sb.Append("<p class=\"muted\">Only a Super Admin can allow or stop ITMS submission for a USB.</p>");
        else if ((string)u["status"] == "RETIRED") sb.Append("<p class=\"muted\">This USB is retired.</p>");
        else
        {
            var options = available.Select(p => ((string)p["code"], p["name"] + " (" + ((string)p["environment"]).ToUpperInvariant() + ")")).ToList();
            if (now != null && options.All(o => o.Item1 != mine)) options.Insert(0, (mine, now["name"] + " (" + ((string)now["environment"]).ToUpperInvariant() + ", switched off)"));
            // One list, as before 2.12.1, with one more choice: no permission.
            var choices = (mine.Length == 0 ? new[] { ("", "Choose…") } : Array.Empty<(string, string)>()).Concat(options)
                .Concat(mine.Length == 0 ? Array.Empty<(string, string)>() : new[] { (HubPages.NoItmsValue, HubPages.NoItmsText) }).ToList();
            if (available.Count == 0 && mine.Length == 0)
                sb.Append("<div class=\"callout\" role=\"status\"><span>No ITMS connection is enabled yet. <a href=\"/dashboard/connect\">Add and enable an API connection</a> first, then choose it here.</span></div>");
            else
                sb.Append(Form("/dashboard/usbs/" + U(id) + "/itms", csrf, Choice("connection", "ITMS submission access", choices, mine), mine.Length == 0 ? "Allow" : "Change", "",
                    "Change the ITMS submission access of " + id + "? It applies at the USB's next sync. With no permission the USB stays active for inspection, laptops waiting on it are kept but not sent, and no record is deleted. Laptops waiting for an earlier ITMS website are not moved to a new one."));
        }
        sb.Append("<h3 id=\"submissions\">Submission history</h3>");
        if (recent.Count > 0)
            sb.Append("<p class=\"muted\">The latest laptops this USB sent to ITMS.</p>").Append(SubmissionTable(recent, false)).Append("<p><a href=\"/dashboard/itms?usb=").Append(U(id)).Append("\">All submissions of this USB</a></p>");
        else sb.Append("<p class=\"empty\">This USB has not reported sending a laptop to ITMS.</p>");
        return sb.ToString();
    }
}
