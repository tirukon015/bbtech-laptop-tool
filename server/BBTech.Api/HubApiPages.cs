using System.Text;

namespace BBTech.Api;

/// <summary>API management and the per-USB permission to send to ITMS. A credential is never written into a page.</summary>
public static partial class HubPages
{
    private static string CredentialText(Dictionary<string, object> r) => (string)r["credential"] switch
    {
        "SET" => "Saved, ends in ••••" + E(r["secret_hint"]) + " (encrypted)",
        "UNREADABLE" => "<span class=\"bad\">Cannot be read: enter it again</span>",
        _ => "<span class=\"warn\">Not set</span>",
    };

    private static string ConnectionText(Dictionary<string, object> r) =>
        r["last_test_ok"] is bool ok ? (ok ? Status("OK") : Status("FAILED")) + " <span class=\"muted\">tested " + E(r["last_test_at"]) + "</span>" : "<span class=\"muted\">Not tested</span>";

    public static string ApiManagement(string csrf, string message, bool good, List<Dictionary<string, object>> integrations, int permissionHours,
        List<Dictionary<string, object>> permitted, List<Dictionary<string, object>> recent, List<Dictionary<string, object>> audit, bool mayManage)
    {
        var sb = new StringBuilder("<h2>API management</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Addresses and credentials of the systems BBTech Laptop Tools sends to. Staff never see or type a credential: ")
          .Append("the Hub gives it only to an active USB that holds the separate permission to send. A saved credential is never shown again.</p>");
        if (!mayManage) sb.Append("<p class=\"warn notice\" role=\"status\"><span>You can view this page. Only a Super Admin can change it.</span></p>");
        sb.Append(Table(integrations, (k, r) => k switch
        {
            "enabled" => (bool)r[k] ? Status("ENABLED") : Status("DISABLED"),
            "credential" => CredentialText(r),
            "connection" => ConnectionText(r),
            "last_error" => string.IsNullOrEmpty(r[k] as string) ? "" : E(HubText.Plain((string)r[k])) + " <span class=\"muted\">" + E(r["last_error_at"]) + "</span>",
            _ => null,
        }, ("name", "Integration"), ("service", "Service"), ("environment", "Environment"), ("base_url", "Address"), ("enabled", "State"),
           ("credential", "Credential"), ("connection", "Connection"), ("last_ok_at", "Last success"), ("last_error", "Last error")));

        foreach (var r in integrations)
        {
            string code = (string)r["code"], at = "/dashboard/api/" + U(code);
            sb.Append("<h3>").Append(E(r["name"])).Append("</h3>");
            if (!mayManage) continue;
            sb.Append(Form(at, csrf,
                Field("base_url", "Address", (string)r["base_url"], "type=\"url\" maxlength=\"300\" placeholder=\"https://\"") +
                Select("environment", "Environment", new[] { "test", "staging", "production" }, (string)r["environment"]) +
                Check("enabled", "enabled", (bool)r["enabled"]), "Save", "block"));
            sb.Append("<div class=\"actions\">");
            sb.Append(Form(at + "/credential", csrf,
                Field("secret", (string)r["credential"] == "NOT_SET" ? "Credential" : "New credential", "", "type=\"password\" autocomplete=\"new-password\" required minlength=\"16\" maxlength=\"500\""),
                (string)r["credential"] == "NOT_SET" ? "Save credential" : "Replace credential", "",
                (string)r["credential"] == "NOT_SET" ? null : "Replace the credential? Every permitted USB receives the new one at its next sync. Change it in " + r["service"] + " as well."));
            sb.Append(Form(at + "/test", csrf, "", "Test connection"));
            if ((string)r["credential"] != "NOT_SET")
                sb.Append(Form(at + "/credential/remove", csrf, "", "Remove credential", "danger", "Remove the credential and disable this integration? No USB will be able to send."));
            sb.Append("</div>");
            if (r["secret_set_at"] != null)
                sb.Append("<p class=\"muted\">Credential saved ").Append(E(r["secret_set_at"])).Append(" by ").Append(E(r["secret_set_by"]))
                  .Append(". Testing sends an empty request that ").Append(E(r["service"])).Append(" refuses, so nothing is created there.</p>");
        }

        sb.Append("<h3>Permission to send to ITMS</h3>");
        sb.Append("<p class=\"muted\">Activating a USB does not give this permission. Grant or withdraw it on each USB's page. A USB may keep sending for ")
          .Append(permissionHours).Append(" hours without the Hub confirming the permission again; after that it must connect.</p>");
        if (mayManage)
            sb.Append(Form("/dashboard/api/permission-hours", csrf, Field("hours", "Hours without confirmation", permissionHours.ToString(), "type=\"number\" min=\"1\" max=\"720\" required"), "Save"));
        sb.Append(Table(permitted, (k, r) => k == "registration_id" ? "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>" : k == "status" ? Status(r[k]) : null,
            ("registration_id", "USB"), ("label", "Label"), ("status", "Status"), ("itms_granted_by", "Granted by"), ("itms_granted_at", "Granted"), ("itms_reason", "Reason"), ("last_seen_at", "Last connected")));

        sb.Append("<h3>Latest sendings reported by USBs</h3>");
        sb.Append("<p class=\"muted\">Each USB sends directly to ITMS and reports only the outcome here. The Hub does not receive the specifications.</p>");
        sb.Append(SubmissionTable(recent, true));
        sb.Append("<h3>Changes</h3>").Append(Table(audit, ("occurred_at", "When"), ("actor_name", "By"), ("action", "Action"), ("target", "Target"), ("old_value", "Before"), ("new_value", "After"), ("details", "Reason")));
        return sb.ToString();
    }

    private static string SubmissionTable(List<Dictionary<string, object>> rows, bool withUsb) =>
        Table(rows, (k, r) => k switch
        {
            "outcome" => Status(r[k]),
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "error_category" => E(HubText.Plain((string)r[k])),
            _ => null,
        }, (withUsb ? new[] { ("registration_id", "USB") } : Array.Empty<(string, string)>()).Concat(new[] {
            ("last_reported_at", "When"), ("serial_number", "Serial number"), ("outcome", "Outcome"), ("error_category", "Problem"), ("attempts", "Attempts"), ("request_id", "Request") }).ToArray());

    /// <summary>The ITMS block on a USB's page: state, who decided and why, and the switch (Super Admin only).</summary>
    public static string UsbItms(Dictionary<string, object> u, string csrf, bool mayManage, List<Dictionary<string, object>> recent)
    {
        string id = (string)u["registration_id"];
        bool on = (bool)u["itms_submit"];
        var sb = new StringBuilder("<h3>Sending to ITMS</h3>");
        sb.Append("<p>").Append(on ? Status("ALLOWED") : Status("NOT ALLOWED")).Append(' ');
        if (on) sb.Append("<span class=\"muted\">Granted by ").Append(E(u["itms_granted_by"])).Append(" on ").Append(E(u["itms_granted_at"])).Append(": ").Append(E(u["itms_reason"])).Append("</span>");
        else if (u["itms_revoked_at"] != null) sb.Append("<span class=\"muted\">Withdrawn by ").Append(E(u["itms_revoked_by"])).Append(" on ").Append(E(u["itms_revoked_at"])).Append(": ").Append(E(u["itms_reason"])).Append("</span>");
        else sb.Append("<span class=\"muted\">Never granted. Activation alone does not allow sending.</span>");
        sb.Append("</p>");
        if (mayManage)
            sb.Append(Form("/dashboard/usbs/" + U(id) + "/itms", csrf,
                "<input type=\"hidden\" name=\"allow\" value=\"" + (on ? "false" : "true") + "\">" + Field("reason", "Reason", "", "required minlength=\"3\" maxlength=\"300\""),
                on ? "Withdraw permission" : "Allow direct ITMS submission", on ? "danger" : "",
                on ? "Withdraw the permission of " + id + " to send to ITMS? It stops at its next contact with the Hub. If the USB may be lost, also replace the ITMS credential."
                   : "Allow " + id + " to send laptop specifications directly to ITMS?"));
        else sb.Append("<p class=\"muted\">Only a Super Admin can change this.</p>");
        if (recent.Count > 0) sb.Append(SubmissionTable(recent, false));
        return sb.ToString();
    }
}
