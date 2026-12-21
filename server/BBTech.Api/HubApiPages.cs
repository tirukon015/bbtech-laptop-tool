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

    /// <summary>Laptops reported as sent: one row each, always with the ITMS website and environment it went to.</summary>
    private static string SubmissionTable(List<Dictionary<string, object>> rows, bool withUsb, bool withConnection = true) =>
        Table(rows, (k, r) => k switch
        {
            "outcome" => SubmissionPill((string)r[k]),
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "error_category" => E(HubText.Plain((string)r[k])),
            "connection_name" => E(r.GetValueOrDefault("connection_name") ?? r.GetValueOrDefault("integration_code")) + " " + EnvBadge(r["environment"]),
            "environment" => EnvBadge(r[k]),
            // The same laptop confirmed more than once by the same ITMS website: by another USB, or sent again as a new request.
            "serial_number" => E(r[k]) + (r.GetValueOrDefault("also_received") is long n && n > 0 ? " <span class=\"warn\">received " + (n + 1) + " times by this ITMS website</span>" : ""),
            _ => null,
        }, (withUsb ? new[] { ("registration_id", "USB") } : Array.Empty<(string, string)>()).Concat(new[] { ("last_reported_at", "When"), ("serial_number", "Serial number") })
            .Concat(withConnection ? new[] { ("connection_name", "Sent to") } : new[] { ("environment", "Environment") })
            .Concat(new[] { ("outcome", "Outcome"), ("error_category", "Problem"), ("attempts", "Attempts") }).ToArray());

    private static string SubmissionPill(string outcome) => outcome switch
    {
        "RECEIVED" => StatePill(("Received", "ok")),
        "ALREADY_RECEIVED" => StatePill(("Received (already there)", "ok")),
        "REJECTED" => StatePill(("Rejected by ITMS", "bad")),
        "UNAUTHORIZED" => StatePill(("Waiting: API key refused", "warn")),
        "FAILED" => StatePill(("Waiting: will retry", "warn")),
        _ => StatePill(("Waiting", "warn")),
    };

    /// <summary>The ITMS website of a USB in one pill and name: where it sends, and whether it can send now.</summary>
    public static string UsbItmsCell(string reason, Dictionary<string, object> connection)
    {
        if (connection == null) return reason == "NOT_PERMITTED" ? "<span class=\"muted\">None</span>" : ItmsListPill(reason);
        return "<span class=\"lname\">" + E(connection["name"]) + "</span> " + EnvBadge(connection["environment"]) + "<br>" + ItmsListPill(reason);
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
        var sb = new StringBuilder("<h3 id=\"itms\">ITMS website</h3><div class=\"tablewrap\"><table><tr><th scope=\"row\">Sends laptops to</th><td>");
        if (now != null) sb.Append("<a href=\"/dashboard/connect/").Append(U((string)now["code"])).Append("\"><b>").Append(E(now["name"])).Append("</b></a> ").Append(EnvBadge(now["environment"]))
            .Append(u["itms_granted_at"] != null ? " <span class=\"muted\">chosen by " + E(u["itms_granted_by"]) + " on " + E(u["itms_granted_at"]) + "</span>" : "");
        else sb.Append("<b>No ITMS website</b> <span class=\"muted\">This USB inspects and syncs, but does not send laptops to ITMS.</span>");
        sb.Append("</td></tr>");
        if (now != null || reason != "NOT_PERMITTED")
        {
            sb.Append("<tr><th scope=\"row\">Sending now</th><td>").Append(ItmsListPill(reason)).Append(' ').Append(E(ItmsReadiness.Message(reason)));
            if (now != null && status is ItmsReadiness.ConnectionNotConfigured or ItmsReadiness.ConnectionTestRequired or ItmsReadiness.ConnectionInactive)
                sb.Append(" <a href=\"/dashboard/connect/").Append(U((string)now["code"])).Append("\">Open the connection</a>");
            sb.Append("</td></tr>");
        }
        sb.Append("</table></div>");
        if (!mayManage) sb.Append("<p class=\"muted\">Only a Super Admin can change the ITMS website of a USB.</p>");
        else if ((string)u["status"] == "RETIRED") sb.Append("<p class=\"muted\">This USB is retired.</p>");
        else
        {
            var options = available.Select(p => ((string)p["code"], p["name"] + " (" + ((string)p["environment"]).ToUpperInvariant() + ")")).ToList();
            if (now != null && options.All(o => o.Item1 != mine)) options.Insert(0, (mine, now["name"] + " (" + ((string)now["environment"]).ToUpperInvariant() + ", switched off)"));
            if (available.Count == 0 && now == null)
                sb.Append("<div class=\"callout\" role=\"status\"><span>No ITMS connection is enabled yet. <a href=\"/dashboard/connect\">Add and enable an API connection</a> first, then choose it here.</span></div>");
            else
                sb.Append(Form("/dashboard/usbs/" + U(id) + "/itms", csrf,
                    Choice("connection", "ITMS website", (now == null ? new[] { ("", "Choose…") } : Array.Empty<(string, string)>()).Concat(options).Concat(now == null ? Array.Empty<(string, string)>() : new[] { ("", "None: stop sending to ITMS") }), mine),
                    now == null ? "Assign" : "Change", "",
                    "Change the ITMS website of " + id + "? It applies at the USB's next sync. Laptops waiting on the USB for the earlier ITMS website are not moved to the new one."));
        }
        if (recent.Count > 0)
            sb.Append("<h3>Latest laptops sent to ITMS</h3>").Append(SubmissionTable(recent, false)).Append("<p><a href=\"/dashboard/itms?usb=").Append(U(id)).Append("\">All submissions of this USB</a></p>");
        return sb.ToString();
    }
}
