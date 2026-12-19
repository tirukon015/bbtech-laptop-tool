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

    private static string Choice(string name, string label, IEnumerable<(string Value, string Text)> options, string selected) =>
        "<label>" + E(label) + " <select name=\"" + E(name) + "\">" +
        string.Concat(options.Select(o => "<option value=\"" + E(o.Value) + "\"" + (o.Value == selected ? " selected" : "") + ">" + E(o.Text) + "</option>")) + "</select></label> ";

    private static readonly (string, string)[] EnvironmentChoices =
        { ("staging", "Staging (for testing)"), ("production", "Production (the live system)"), ("cloud", "Cloud"), ("custom", "Custom"), ("test", "Test") };
    private static readonly (string, string)[] AuthChoices =
        { ("API_KEY", "API key in a header"), ("BEARER", "Bearer token"), ("BASIC", "User name and password"), ("NONE", "No credential") };

    /// <summary>The environment, always shown the same way so production is never mistaken for a test system.</summary>
    public static string EnvBadge(object environment)
    {
        string e = (environment as string ?? "").ToLowerInvariant();
        return e.Length == 0 ? "" : "<span class=\"env env-" + E(e) + "\">" + E(e.ToUpperInvariant()) + "</span>";
    }

    private static string AuthText(Dictionary<string, object> r) => (string)r["auth_type"] switch
    {
        "API_KEY" => "API key in header " + E(r["auth_header"]),
        "BEARER" => "Bearer token",
        "BASIC" => "User " + E(r["auth_user"]) + " and password",
        _ => "No credential",
    };

    private static string Step(bool done, string text, string hint) =>
        "<li class=\"" + (done ? "done" : "todo") + "\">" + HubIcons.Svg(done ? "ok" : "warn", 15) + "<span><b>" + E(text) + "</b>" + (done || hint.Length == 0 ? "" : " <span class=\"muted\">" + hint + "</span>") + "</span></li>";

    /// <summary>System Settings, API &amp; Environments: every address and credential the Laptop Tool or the Hub sends to.</summary>
    public static string ApiManagement(string csrf, string message, bool good, List<Dictionary<string, object>> integrations, int permissionHours,
        List<Dictionary<string, object>> permitted, List<Dictionary<string, object>> recent, List<Dictionary<string, object>> audit, bool mayManage,
        string path, bool relayOn, long relayWaiting, long activeUsbs)
    {
        var live = integrations.Where(r => r["archived_at"] == null).ToList();
        var itms = live.Where(r => (string)r["kind"] == "ITMS").ToList();
        var def = itms.FirstOrDefault(r => (bool)r["is_default"]);
        bool direct = path == IntegrationStore.Direct;
        var sb = new StringBuilder("<h2>API &amp; Environments</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Every address and credential is kept here, once. Laptops are never configured by hand: each USB receives what it may use ")
          .Append("at its next sync. A saved credential is never shown again.</p>");
        if (!mayManage) sb.Append("<p class=\"warn notice\" role=\"status\"><span>You can view this page. Only a Super Admin can change it.</span></p>");

        // ---- setup checklist: what is still missing before laptops can be sent
        bool anyAddress = itms.Any(r => ((string)r["base_url"]).Length > 0), anyKey = itms.Any(r => (string)r["credential"] == "SET"),
             anyTested = itms.Any(r => r["last_test_ok"] is true), defReady = def != null && (bool)def["enabled"], anyUsb = !direct || permitted.Count > 0;
        if (!(anyAddress && anyKey && anyTested && defReady && anyUsb))
        {
            sb.Append("<h3>Setup</h3><ol class=\"steps\">")
              .Append(Step(anyAddress, "Enter the address of ITMS", "Open a profile below and save its address."))
              .Append(Step(anyKey, "Save its credential", "The key or token ITMS issued for this system."))
              .Append(Step(anyTested, "Test the connection", "Press Test connection on the profile. Nothing is created in ITMS."))
              .Append(Step(defReady, "Enable the default profile", def == null ? "Make one ITMS profile the default." : "Tick enabled on \"" + E(def["name"]) + "\" and save."))
              .Append(Step(anyUsb, "Allow a USB to send", "On a USB's page: Allow direct ITMS submission. " + activeUsbs + " active USB(s), none allowed yet."))
              .Append("</ol>");
        }

        // ---- profiles
        // One card per profile, like a list of connected apps: what it is, where it points, and whether it works.
        long needs = live.Count(r => !(bool)r["enabled"] || r["last_test_ok"] is false || (string)r["credential"] != "SET" && (string)r["auth_type"] != "NONE");
        sb.Append("<div class=\"statline\"><div><b>").Append(live.Count).Append("</b>profile").Append(live.Count == 1 ? "" : "s").Append("</div><div class=\"").Append(needs > 0 ? "w" : "").Append("\"><b>").Append(needs)
          .Append("</b>not ready</div><div><b>").Append(permitted.Count).Append("</b>of ").Append(activeUsbs).Append(" active USBs may send</div><div><b>").Append(recent.Count).Append("</b>latest sendings reported</div></div>");
        sb.Append("<h3>Profiles</h3><div class=\"conns\">");
        foreach (var r in live)
        {
            string name = (string)r["name"], state =
                !(bool)r["enabled"] ? Status("DISABLED") : r["last_test_ok"] is bool ok ? (ok ? "<span class=\"pill ok\">" + HubIcons.Svg("ok", 13) + "Connected</span>" : "<span class=\"pill bad\">" + HubIcons.Svg("bad", 13) + "Test failed</span>")
                : "<span class=\"pill warn\">" + HubIcons.Svg("warn", 13) + "Not tested</span>";
            sb.Append("<a class=\"conn\" href=\"/dashboard/api/").Append(U((string)r["code"])).Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(name))).Append("</span><span><b>").Append(E(name))
              .Append("</b><span>").Append(E(IntegrationStore.KindText((string)r["kind"]))).Append("</span></span></span>")
              .Append("<span>").Append(EnvBadge(r["environment"])).Append((bool)r["is_default"] ? " <span class=\"tag\">default</span>" : "").Append("</span>")
              .Append("<span class=\"addr\">").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Address not set</span>" : E(r["base_url"])).Append("</span>")
              .Append("<span class=\"addr\">Credential: ").Append((string)r["auth_type"] == "NONE" ? "none needed" : CredentialText(r)).Append("</span>")
              .Append(string.IsNullOrEmpty(r["last_error"] as string) ? "" : "<span class=\"addr bad\">Last error: " + E(HubText.Plain((string)r["last_error"])) + "</span>")
              .Append("<span class=\"foot\">").Append(state).Append("<span>").Append(r["last_ok_at"] == null ? "never connected" : "last success " + E(r["last_ok_at"])).Append("</span></span></a>");
        }
        sb.Append("</div>");
        sb.Append("<p class=\"muted\">Open a profile to change its address, credential, timeout or state, or to test it. The <b>default</b> ITMS profile is used by every USB that has no profile of its own.</p>");
        if (mayManage)
            sb.Append("<h3 id=\"add\">Add a profile</h3>").Append(Form("/dashboard/api/new", csrf,
                Field("name", "Name", "", "required minlength=\"2\" maxlength=\"60\" placeholder=\"ITMS staging\"") +
                Choice("kind", "What it is", IntegrationStore.Kinds.Select(k => (k, IntegrationStore.KindText(k))), "ITMS") +
                Choice("environment", "Environment", EnvironmentChoices, "staging"), "Add profile", "block"))
              .Append("<p class=\"muted\">The profile is created switched off. Enter its address and credential on the next page.</p>");
        var archived = integrations.Where(r => r["archived_at"] != null).ToList();
        if (archived.Count > 0)
            sb.Append("<details><summary>Archived profiles (").Append(archived.Count).Append(")</summary>")
              .Append(Table(archived, (k, r) => k == "environment" ? EnvBadge(r[k]) : k == "name" ? "<a href=\"/dashboard/api/" + U((string)r["code"]) + "\">" + E(r[k]) + "</a>" : null,
                  ("name", "Profile"), ("environment", "Environment"), ("base_url", "Address"), ("archived_at", "Archived"))).Append("</details>");

        // ---- one way of sending to ITMS
        sb.Append("<h3>How laptops reach ITMS</h3><div class=\"explain\">")
          .Append("<div><b>From the laptop ").Append(direct ? Status("ACTIVE") : "").Append("</b><p>DETECT sends the laptop's specifications straight to the USB's ITMS profile. ")
          .Append("The Hub decides which USB may send and hands over the address and key, which stay in memory only.</p></div>")
          .Append("<div><b>Hub relay ").Append(direct ? "" : Status("ACTIVE")).Append("</b><p>The Hub forwards sealed inspections to the default ITMS profile. ")
          .Append(direct ? "Not in use: the relay sends nothing." : relayOn ? "Switched on in Settings." : "Chosen, but \"Send records to ITMS\" is switched off in Settings.")
          .Append(relayWaiting > 0 ? " " + relayWaiting + " inspection(s) are waiting in its queue." : "").Append("</p></div></div>");
        sb.Append("<p class=\"muted\">Only one of the two ever sends, so a laptop cannot reach ITMS twice by two routes.</p>");
        if (mayManage)
            sb.Append(Form("/dashboard/api/path", csrf, "<input type=\"hidden\" name=\"path\" value=\"" + (direct ? IntegrationStore.Relay : IntegrationStore.Direct) + "\">",
                direct ? "Use the Hub relay instead" : "Use sending from the laptop instead", "",
                direct ? "Switch to the Hub relay? No USB will be able to send from DETECT." + (relayWaiting > 0 ? " The " + relayWaiting + " inspection(s) waiting in the relay's queue will be sent once the relay is switched on." : "")
                       : "Switch to sending from the laptop? The relay stops sending; what waits in its queue stays there."));

        // ---- which USBs may send
        sb.Append("<h3>USBs allowed to send</h3>");
        sb.Append("<p class=\"muted\">Activating a USB does not give this permission. Grant it, and choose the USB's profile, on each USB's page. A USB may keep sending for ")
          .Append(permissionHours).Append(" hours without the Hub confirming the permission again; after that it must connect.</p>");
        if (mayManage)
            sb.Append(Form("/dashboard/api/permission-hours", csrf, Field("hours", "Hours without confirmation", permissionHours.ToString(), "type=\"number\" min=\"1\" max=\"720\" required"), "Save"));
        sb.Append(Table(permitted, (k, r) => k switch
        {
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "status" => Status(r[k]),
            "profile" => E(r["profile_name"]) + " " + EnvBadge(r["profile_environment"]) + (r["integration_code"] == null ? " <span class=\"muted\">default</span>" : r.GetValueOrDefault("group_name") != null ? " <span class=\"muted\">group " + E(r["group_name"]) + "</span>" : ""),
            _ => null,
        }, ("registration_id", "USB"), ("label", "Label"), ("status", "Status"), ("profile", "Sends to"), ("itms_granted_by", "Granted by"), ("itms_granted_at", "Granted"), ("itms_reason", "Reason"), ("last_seen_at", "Last connected")));

        sb.Append("<h3>Latest sendings reported by USBs</h3>");
        sb.Append("<p class=\"muted\">Each USB sends directly to ITMS and reports only the outcome here, with the environment it sent to. The Hub does not receive the specifications.</p>");
        sb.Append(SubmissionTable(recent, true));
        sb.Append("<h3>When a change reaches a laptop</h3><ul class=\"plain\">")
          .Append("<li><b>At once, in the Hub:</b> a profile switched off, a credential removed, a permission withdrawn. The Hub hands out nothing from that moment.</li>")
          .Append("<li><b>At the laptop's next sync</b> (every start, and every few minutes while online): a new address, credential, timeout, profile or permission. Nothing is typed on the laptop.</li>")
          .Append("<li><b>Without a connection:</b> the laptop keeps inspecting and saving. Sendings wait on the USB and go out after the next sync; a key is never stored on the USB.</li>")
          .Append("<li><b>A new program version</b> is needed only for a system that speaks a different API than ITMS (contract 1.0).</li></ul>");
        sb.Append("<h3>Changes</h3>").Append(Table(audit, ("occurred_at", "When"), ("actor_name", "By"), ("action", "Action"), ("target", "Target"), ("old_value", "Before"), ("new_value", "After"), ("details", "Reason")));
        return sb.ToString();
    }

    /// <summary>One profile: its settings, credential, connection test, default and archive, and the USBs that use it.</summary>
    public static string ApiProfile(string csrf, string message, bool good, Dictionary<string, object> r, List<Dictionary<string, object>> usbs, List<Dictionary<string, object>> audit, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/api/" + U(code), kind = (string)r["kind"];
        bool archived = r["archived_at"] != null, noCredential = (string)r["credential"] == "NOT_SET", none = (string)r["auth_type"] == "NONE";
        var sb = new StringBuilder("<h2>").Append(E(r["name"])).Append(" ").Append(EnvBadge(r["environment"])).Append("</h2>").Append(Notice(message, good));
        sb.Append("<p><a href=\"/dashboard/api\">All profiles</a></p>");
        sb.Append("<div class=\"tablewrap\"><table>")
          .Append("<tr><th scope=\"row\">What it is</th><td>").Append(E(IntegrationStore.KindText(kind))).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">State</th><td>").Append(archived ? Status("ARCHIVED") : (bool)r["enabled"] ? Status("ENABLED") : Status("DISABLED")).Append((bool)r["is_default"] ? " <span class=\"pill\">default</span>" : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Address</th><td>").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Not set</span>" : E(r["base_url"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Credential</th><td>").Append(none ? "None needed" : CredentialText(r) + " <span class=\"muted\">" + AuthText(r) + "</span>").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Connection</th><td>").Append(ConnectionText(r)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last success</th><td>").Append(E(r["last_ok_at"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last sending</th><td>").Append(E(r["last_sync_at"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last error</th><td>").Append(string.IsNullOrEmpty(r["last_error"] as string) ? "" : E(HubText.Plain((string)r["last_error"])) + " <span class=\"muted\">" + E(r["last_error_at"]) + "</span>").Append("</td></tr>")
          .Append("</table></div>");
        if (archived) return sb.Append("<p class=\"muted\">This profile is archived: it cannot be used or changed, and its credential was erased. Its history stays.</p>").Append(AuditTable(audit)).ToString();
        if (!mayManage) return sb.Append("<p class=\"muted\">Only a Super Admin can change a profile.</p>").Append(AuditTable(audit)).ToString();

        sb.Append("<h3>Connection</h3>").Append(Form(at, csrf,
            Field("name", "Name", (string)r["name"], "required minlength=\"2\" maxlength=\"60\"") +
            Field("base_url", "Address", (string)r["base_url"], "type=\"url\" maxlength=\"300\" placeholder=\"https://\"") +
            Choice("environment", "Environment", EnvironmentChoices, (string)r["environment"]) +
            Optional("api_version", "API version", (string)r["api_version"], "maxlength=\"20\" placeholder=\"1.0\"") +
            Choice("auth_type", "Credential type", kind == "ITMS" ? AuthChoices.Where(a => a.Item1 != "NONE") : AuthChoices, (string)r["auth_type"]) +
            Optional("auth_header", "Header name (API key)", (string)r["auth_header"], "maxlength=\"60\"") +
            Optional("auth_user", "User name (user and password)", (string)r["auth_user"], "maxlength=\"100\" autocomplete=\"off\"") +
            Field("timeout_seconds", "Timeout, seconds", Convert.ToString(r["timeout_seconds"]), "type=\"number\" min=\"3\" max=\"120\" required") +
            (kind == "ITMS" ? "" : Optional("test_path", "Test path", (string)r["test_path"], "maxlength=\"200\" placeholder=\"/health\"")) +
            Check("enabled", "Enabled", (bool)r["enabled"]), "Save", "block"));
        sb.Append("<p class=\"muted\">").Append(kind == "ITMS"
            ? "ITMS receives laptops at <code>/api/devices/requests</code> under this address (contract 1.0). The standard header is <code>x-itms-api-key</code>."
            : "The Hub keeps this address and credential and can test them. Nothing is sent here by the Laptop Tool yet: see the note below.").Append("</p>");

        sb.Append("<h3>Credential</h3><div class=\"actions\">");
        if (!none)
            sb.Append(Form(at + "/credential", csrf,
                Field("secret", noCredential ? "Credential" : "New credential", "", "type=\"password\" autocomplete=\"new-password\" required minlength=\"16\" maxlength=\"500\""),
                noCredential ? "Save credential" : "Replace credential", "",
                noCredential ? null : "Replace the credential? Every USB that uses this profile receives the new one at its next sync. Change it in the other system as well."));
        sb.Append(Form(at + "/test", csrf, "", "Test connection"));
        if (!noCredential)
            sb.Append(Form(at + "/credential/remove", csrf, "", "Remove credential", "danger", "Remove the credential and switch this profile off? No USB will be able to send to it."));
        sb.Append("</div><p class=\"muted\">");
        if (r["secret_set_at"] != null) sb.Append("Saved ").Append(E(r["secret_set_at"])).Append(" by ").Append(E(r["secret_set_by"])).Append(". ");
        sb.Append(kind == "ITMS" ? "Testing sends an empty request that ITMS refuses, so nothing is created there." : "Testing reads the address and test path once; nothing is written.")
          .Append(" Each environment has its own credential: one is never copied to another profile.</p>");

        sb.Append("<h3>Use</h3><div class=\"actions\">");
        if (!(bool)r["is_default"])
            sb.Append(Form(at + "/default", csrf, "", "Make default", "", kind == "ITMS"
                ? "Make \"" + r["name"] + "\" (" + r["environment"] + ") the default? Every USB without a profile of its own sends there from its next sync."
                : "Make this the default " + IntegrationStore.KindText(kind) + " profile?"))
              .Append(Form(at + "/archive", csrf, "", "Archive profile", "danger", "Archive \"" + r["name"] + "\"? It is switched off and its credential is erased. Its history stays."));
        sb.Append("</div>");
        if (kind == "ITMS")
        {
            sb.Append("<p class=\"muted\">").Append((bool)r["is_default"] ? "Default: used by every USB that has no profile of its own. " : "").Append("USBs given this profile on their own page:</p>")
              .Append(Table(usbs, (k, u) => k == "registration_id" ? "<a href=\"/dashboard/usbs/" + U((string)u[k]) + "\">" + E(u[k]) + "</a>" : k == "status" ? Status(u[k]) : k == "itms_submit" ? ((bool)u[k] ? Status("ALLOWED") : "<span class=\"muted\">not allowed to send</span>") : null,
                  ("registration_id", "USB"), ("label", "Label"), ("status", "Status"), ("itms_submit", "Sending"), ("last_seen_at", "Last connected")));
        }
        else
            sb.Append("<p class=\"muted\">Kept for systems other than ITMS. The Laptop Tool sends laptops only to ITMS profiles; what should be sent to this system, and in which form, has to be agreed before it can be used.</p>");
        return sb.Append(AuditTable(audit)).ToString();
    }

    private static string AuditTable(List<Dictionary<string, object>> audit) =>
        "<h3>Changes</h3>" + Table(audit, ("occurred_at", "When"), ("actor_name", "By"), ("action", "Action"), ("old_value", "Before"), ("new_value", "After"));

    private static string SubmissionTable(List<Dictionary<string, object>> rows, bool withUsb) =>
        Table(rows, (k, r) => k switch
        {
            "outcome" => Status(r[k]),
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "error_category" => E(HubText.Plain((string)r[k])),
            "environment" => EnvBadge(r[k]),
            // The same laptop confirmed more than once in one environment: by another USB, or sent again as a new request.
            "serial_number" => E(r[k]) + (r.GetValueOrDefault("also_received") is long n && n > 0 ? " <span class=\"warn\">received " + (n + 1) + " times in this environment</span>" : ""),
            _ => null,
        }, (withUsb ? new[] { ("registration_id", "USB") } : Array.Empty<(string, string)>()).Concat(new[] {
            ("last_reported_at", "When"), ("serial_number", "Serial number"), ("environment", "Sent to"), ("outcome", "Outcome"), ("error_category", "Problem"), ("attempts", "Attempts"), ("request_id", "Request") }).ToArray());

    /// <summary>The ITMS block on a USB's page: state, who decided and why, and the switch (Super Admin only).</summary>
    public static string UsbItms(Dictionary<string, object> u, string csrf, bool mayManage, List<Dictionary<string, object>> recent, List<Dictionary<string, object>> profiles = null, List<Dictionary<string, object>> groups = null,
        (string Reason, Dictionary<string, object> Connection)? readiness = null)
    {
        string id = (string)u["registration_id"];
        bool on = (bool)u["itms_submit"];
        var sb = new StringBuilder("<h3 id=\"itms\">Sending to ITMS</h3>");
        if (readiness is { } rd) sb.Append(ItmsReadinessBlock(rd.Reason, rd.Connection, u));
        else
        {
            sb.Append("<p>").Append(on ? Status("ALLOWED") : Status("NOT ALLOWED")).Append(' ');
            if (on) sb.Append("<span class=\"muted\">Granted by ").Append(E(u["itms_granted_by"])).Append(" on ").Append(E(u["itms_granted_at"])).Append(": ").Append(E(u["itms_reason"])).Append("</span>");
            else if (u["itms_revoked_at"] != null) sb.Append("<span class=\"muted\">Withdrawn by ").Append(E(u["itms_revoked_by"])).Append(" on ").Append(E(u["itms_revoked_at"])).Append(": ").Append(E(u["itms_reason"])).Append("</span>");
            else sb.Append("<span class=\"muted\">Never granted. Activation alone does not allow sending.</span>");
            sb.Append("</p>");
        }
        if (mayManage)
            sb.Append(Form("/dashboard/usbs/" + U(id) + "/itms", csrf,
                "<input type=\"hidden\" name=\"allow\" value=\"" + (on ? "false" : "true") + "\">" + Field("reason", "Reason", "", "required minlength=\"3\" maxlength=\"300\""),
                on ? "Withdraw permission" : "Allow direct ITMS submission", on ? "danger" : "",
                on ? "Withdraw the permission of " + id + " to send to ITMS? It stops at its next contact with the Hub. If the USB may be lost, also replace the ITMS credential."
                   : "Allow " + id + " to send laptop specifications directly to ITMS?"));
        var itms = (profiles ?? new List<Dictionary<string, object>>()).Where(p => (string)p["kind"] == "ITMS" && p["archived_at"] == null).ToList();
        if (itms.Count > 0)
        {
            string mine = u.GetValueOrDefault("integration_code") as string ?? "";
            var def = itms.FirstOrDefault(p => (bool)p["is_default"]);
            var grp = u.GetValueOrDefault("group_id") == null ? null : (groups ?? new List<Dictionary<string, object>>()).FirstOrDefault(g => Convert.ToInt64(g["group_id"]) == Convert.ToInt64(u["group_id"]) && g["integration_code"] != null);
            var now = mine.Length > 0 ? itms.FirstOrDefault(p => (string)p["code"] == mine) : grp != null ? itms.FirstOrDefault(p => (string)p["code"] == (string)grp["integration_code"]) : def;
            sb.Append("<p>Sends to: ").Append(now == null ? "<span class=\"warn\">no profile</span>" : "<a href=\"/dashboard/api/" + U((string)now["code"]) + "\">" + E(now["name"]) + "</a> " + EnvBadge(now["environment"]))
              .Append(mine.Length > 0 ? " <span class=\"muted\">this USB's own profile</span>" : grp != null ? " <span class=\"muted\">the profile of its group " + E(grp["name"]) + "</span>" : " <span class=\"muted\">the default profile</span>").Append("</p>");
            if (mayManage && itms.Count > 1)
                sb.Append(Form("/dashboard/usbs/" + U(id) + "/itms-profile", csrf,
                    Choice("profile", "ITMS profile", new[] { ("", grp != null ? "The group's: " + grp["profile_name"] + " (" + grp["profile_environment"] + ")" : "Default" + (def == null ? "" : ": " + def["name"] + " (" + def["environment"] + ")")) }
                        .Concat(itms.Select(p => ((string)p["code"], p["name"] + " (" + p["environment"] + ")"))), mine),
                    "Change profile", "", "Change where " + id + " sends laptops? It applies at the USB's next sync. A laptop already sent is not sent again."));
        }
        else sb.Append("<p class=\"muted\">Only a Super Admin can change this.</p>");
        if (recent.Count > 0) sb.Append(SubmissionTable(recent, false));
        return sb.ToString();
    }
}
