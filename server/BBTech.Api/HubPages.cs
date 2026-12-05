using System.Globalization;
using System.Net;
using System.Text;
using BBTech.Core.Records;

namespace BBTech.Api;

/// <summary>
/// The bbtech Inspection Hub's management pages (USB detail, analytics, sync and backup, ITMS, configuration,
/// updates, employees, audit, settings, formatting and recovery). Server-rendered, no scripts, every value encoded.
/// Every form carries the session's anti-forgery token.
/// </summary>
public static class HubPages
{
    private static string E(object v) => WebUtility.HtmlEncode(v switch
    {
        null => "", bool b => b ? "yes" : "no",
        DateTime d => d.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    });
    private static string U(string v) => Uri.EscapeDataString(v ?? "");

    public static string Form(string action, string csrf, string inner, string button, string cls = "") =>
        "<form method=\"post\" action=\"" + E(action) + "\" class=\"inline " + cls + "\"><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" + inner +
        "<button type=\"submit\">" + E(button) + "</button></form>";

    private static string Field(string name, string label, string value = "", string extra = "") =>
        "<label>" + E(label) + " <input name=\"" + E(name) + "\" value=\"" + E(value) + "\" " + extra + "></label> ";

    private static string Select(string name, string label, IEnumerable<string> options, string selected = "") =>
        "<label>" + E(label) + " <select name=\"" + E(name) + "\">" +
        string.Concat(options.Select(o => "<option" + (o == selected ? " selected" : "") + ">" + E(o) + "</option>")) + "</select></label> ";

    public static string Notice(string message, bool good = true) =>
        string.IsNullOrEmpty(message) ? "" : "<p class=\"" + (good ? "good" : "bad") + " notice\">" + E(message) + "</p>";

    public static string Table(IEnumerable<Dictionary<string, object>> rows, params (string Key, string Label)[] cols) => Table(rows, null, cols);

    public static string Table(IEnumerable<Dictionary<string, object>> rows, Func<string, Dictionary<string, object>, string> cell, params (string Key, string Label)[] cols)
    {
        var list = rows.ToList();
        if (list.Count == 0) return "<p class=\"muted\">Nothing recorded.</p>";
        var sb = new StringBuilder("<table><tr>");
        foreach (var c in cols) sb.Append("<th>").Append(E(c.Label)).Append("</th>");
        sb.Append("</tr>");
        foreach (var r in list)
        {
            sb.Append("<tr>");
            foreach (var c in cols) sb.Append("<td>").Append(cell?.Invoke(c.Key, r) ?? E(r.GetValueOrDefault(c.Key))).Append("</td>");
            sb.Append("</tr>");
        }
        return sb.Append("</table>").ToString();
    }

    private static string Bytes(object v) => v is long b ? (b / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB" : "";

    private static string PeriodLinks(ReportPeriod p, string path) =>
        "<p class=\"periods\">" + string.Concat(new[] { "today", "yesterday", "week", "month", "year" }.Select(n =>
            "<a class=\"" + (p.Name == n ? "on" : "") + "\" href=\"" + path + "?period=" + n + "\">" + char.ToUpperInvariant(n[0]) + n.Substring(1) + "</a>")) +
        "</p><form class=\"inline\" method=\"get\" action=\"" + path + "\"><input type=\"hidden\" name=\"period\" value=\"custom\">" +
        Field("from", "From", p.Name == "custom" ? p.From.ToString("yyyy-MM-dd") : "", "type=\"date\"") +
        Field("to", "To", p.Name == "custom" ? p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd") : "", "type=\"date\"") +
        "<button>Show</button></form><p class=\"muted\">" + E(p.Label) + " · Asia/Kuala_Lumpur · weeks start Monday</p>";

    // ---------------------------------------------------------------- USB devices

    public static string RegisterUsbForm(string csrf) =>
        "<h3>Register a USB</h3><p class=\"muted\">Creates the next USB id. Then create an enrollment code on its page and type it into the desktop app on that USB.</p>" +
        Form("/dashboard/usbs", csrf, Field("label", "Label", "", "required maxlength=\"80\"") + Field("department", "Department") + Field("assigned_to", "Assigned to"), "Register");

    public static string UsbDetail(Dictionary<string, object> u, string csrf, string code, string codeExpires, string message, bool good,
        List<Dictionary<string, object>> events, List<Dictionary<string, object>> sync, List<Dictionary<string, object>> receipts, EffectiveConfig config)
    {
        string id = (string)u["registration_id"], status = (string)u["status"];
        var sb = new StringBuilder();
        sb.Append("<h2>").Append(E(id)).Append(" <span class=\"muted\">").Append(E(u["label"])).Append("</span></h2>").Append(Notice(message, good));
        if (code != null)
            sb.Append("<div class=\"code\"><p>One-time enrollment code (shown only now, valid until ").Append(E(codeExpires)).Append("):</p><p class=\"big\">").Append(E(code))
              .Append("</p><p class=\"muted\">On the USB: Settings → bbtech Inspection Hub → Enroll this USB. The code works once; making a new code cancels this one.</p></div>");
        sb.Append("<table>");
        void Row(string k, object v) => sb.Append("<tr><th>").Append(E(k)).Append("</th><td>").Append(v is string s && s.StartsWith("<") ? s : E(v)).Append("</td></tr>");
        Row("Status", status);
        Row("Credential generation", u["generation"]);
        Row("Department", u["department"]);
        Row("Assigned to", u["assigned_to"]);
        Row("Registered", u["registered_at"]);
        Row("Last connected", u["last_seen_at"]);
        Row("Last backup received", u["last_backup_at"]);
        Row("App version", u["app_version"]);
        Row("Configuration version (reported / current)", (u["config_version"] ?? "none") + " / " + config.Version);
        Row("Storage", u["storage_total_bytes"] == null ? "not reported" : Bytes(u["storage_free_bytes"]) + " free of " + Bytes(u["storage_total_bytes"]));
        Row("Records on the USB / waiting for backup (reported)", (u["local_records"] ?? "?") + " / " + (u["pending_records"] ?? "?"));
        Row("Inspections backed up / unique laptops", u["inspections"] + " / " + u["unique_laptops"]);
        Row("Open enrollment code", u["open_code_expires"] == null ? "none" : "valid until " + E(u["open_code_expires"]));
        sb.Append("</table><p><a href=\"/dashboard/list?period=year&figure=total_inspections&usb=").Append(U(id)).Append("\">This year's inspections from this USB</a></p>");

        sb.Append("<h3>Actions</h3><div class=\"actions\">");
        if (status is "ACTIVE" or "SUSPENDED")
            sb.Append(Form("/dashboard/usbs/" + U(id) + "/enrollment", csrf, Field("minutes", "Valid for (minutes)", "15", "type=\"number\" min=\"1\" max=\"60\""), "Create enrollment code"));
        sb.Append(Form("/dashboard/usbs/" + U(id) + "/status", csrf,
            Select("status", "Status", new[] { "ACTIVE", "SUSPENDED", "LOST", "RETIRED" }, status) + Field("reason", "Reason", "", "required maxlength=\"200\""), "Change status"));
        sb.Append(Form("/dashboard/usbs/" + U(id) + "/revoke", csrf, Field("reason", "Reason", "", "required maxlength=\"200\""),
            "Revoke credential", "danger"));
        sb.Append("</div><p class=\"muted\">Revoking issues a new credential generation: the key now on the USB stops working at once. " +
                  "To use the USB again, create an enrollment code. Records already backed up are kept.</p>");

        sb.Append("<h3>Formatting, recovery and history</h3>").Append(Table(events, ("occurred_at", "When"), ("type", "Event"), ("generation", "Gen."), ("actor", "By"), ("detail", "Detail")));
        sb.Append("<h3>Connections (sync)</h3>").Append(Table(sync, (k, r) => k is "storage_free_bytes" ? E(Bytes(r[k])) : null,
            ("at", "When"), ("app_version", "App"), ("config_version", "Config"), ("local_records", "On USB"), ("pending_records", "Waiting"), ("storage_free_bytes", "Free")));
        sb.Append("<h3>Latest backup receipts</h3>").Append(Table(receipts, (k, r) => k == "inspection_id" ? "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(r[k]) + "</a>" : null,
            ("received_at", "Received"), ("inspection_id", "Inspection"), ("revision", "Rev."), ("mode", "Mode"), ("receipt_id", "Receipt")));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Analytics

    public static string Analytics(ReportPeriod p, List<Dictionary<string, object>> hw, List<Dictionary<string, object>> sw,
        List<Dictionary<string, object>> depts, List<Dictionary<string, object>> ops, List<Dictionary<string, object>> models)
    {
        var testCols = new[] { ("test_id", "Test"), ("recorded", "Recorded"), ("passed", "Passed"), ("warning", "Warning"), ("failed", "Failed"), ("not_tested", "Not tested"), ("other", "Other") };
        var groupCols = new[] { ("name", "Name"), ("inspections", "Inspections"), ("unique_laptops", "Unique laptops"), ("hardware", "Hardware"), ("software_qc", "Software/QC"),
                                ("passed", "Passed"), ("failed", "Failed"), ("incomplete", "Incomplete"), ("department_mismatches", "Dept. mismatch") };
        return "<h2>Analytics</h2>" + PeriodLinks(p, "/dashboard/analytics") +
            "<p class=\"muted\">Latest revision of each inspection. Unique laptops are counted within each row and do not add up across rows.</p>" +
            "<h3>Hardware tests</h3>" + Table(hw, testCols) + "<h3>Software/QC tests</h3>" + Table(sw, testCols) +
            "<h3>By department</h3>" + Table(depts, groupCols) +
            "<h3>By employee</h3>" + Table(ops, (k, r) => k == "name" ? "<a href=\"/dashboard/list?figure=total_inspections&period=" + p.Name + PeriodTail(p) + "&operator=" + U((string)r[k]) + "\">" + E(r[k]) + "</a>" : null, groupCols) +
            "<h3>By laptop model</h3>" + Table(models, groupCols);
    }

    private static string PeriodTail(ReportPeriod p) => p.Name == "custom" ? "&from=" + p.From.ToString("yyyy-MM-dd") + "&to=" + p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd") : "";

    // ---------------------------------------------------------------- Sync and backup

    public static string Sync(ReportPeriod p, List<Dictionary<string, object>> usbs, List<Dictionary<string, object>> perDay,
        List<Dictionary<string, object>> log, List<Dictionary<string, object>> receipts)
    {
        return "<h2>Synchronisation and server backup</h2>" + PeriodLinks(p, "/dashboard/sync") +
            "<p class=\"muted\">A record counts as backed up only when this server stored it and issued a receipt. Figures a USB reports about itself (records waiting, free space) are as of its last connection.</p>" +
            "<h3>USB devices</h3>" + Table(usbs, (k, r) => k switch
            {
                "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
                "storage_free_bytes" => E(Bytes(r[k])),
                "not_synced_today" => (bool)r[k] ? "<span class=\"warn\">not today</span>" : "<span class=\"good\">today</span>",
                _ => null,
            }, ("registration_id", "USB"), ("label", "Label"), ("status", "Status"), ("last_sync_at", "Last sync"), ("not_synced_today", "Synced"),
               ("pending_records", "Waiting (reported)"), ("storage_free_bytes", "Free space"), ("inspections", "Backed up in period")) +
            "<h3>Receipts issued per day</h3>" + Table(perDay, ("day", "Day"), ("receipts", "Receipts"), ("usbs", "USBs")) +
            "<h3>Latest connections</h3>" + Table(log, (k, r) => k == "storage_free_bytes" ? E(Bytes(r[k])) : null,
                ("at", "When"), ("registration_id", "USB"), ("generation", "Gen."), ("app_version", "App"), ("config_version", "Config"), ("local_records", "On USB"), ("pending_records", "Waiting"), ("storage_free_bytes", "Free")) +
            "<h3>Latest receipts</h3>" + Table(receipts, (k, r) => k == "inspection_id" ? "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(r[k]) + "</a>" : null,
                ("received_at", "Received"), ("usb_registration_id", "USB"), ("inspection_id", "Inspection"), ("revision", "Rev."), ("receipt_id", "Receipt"));
    }

    // ---------------------------------------------------------------- ITMS

    public static string Itms(Dictionary<string, object> data, string state, bool relayEnabled, string relayProblem)
    {
        var counts = (List<Dictionary<string, object>>)data["counts"];
        return "<h2>ITMS delivery</h2>" +
            "<p>Relay: " + (relayEnabled ? "<span class=\"good\">on</span>" : "<span class=\"warn\">off</span> — records wait in the queue") +
            (relayProblem == null ? "" : " · <span class=\"bad\">" + E(relayProblem) + "</span>") + "</p>" +
            "<p class=\"muted\">Saved on USB → backed up here → submitted to ITMS → accepted by the ITMS system → accepted by an ITMS reviewer. A state is shown only when ITMS confirmed it.</p>" +
            "<p class=\"periods\"><a class=\"" + (state == null ? "on" : "") + "\" href=\"/dashboard/itms\">All</a>" +
            string.Concat(counts.Select(c => "<a class=\"" + ((string)c["state"] == state ? "on" : "") + "\" href=\"/dashboard/itms?state=" + U((string)c["state"]) + "\">" + E(c["state"]) + " " + E(c["n"]) + "</a>")) + "</p>" +
            Table((List<Dictionary<string, object>>)data["rows"], (k, r) => k == "inspection_id" ? "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(r[k]) + "</a>" : null,
                ("inspection_id", "Inspection"), ("revision", "Rev."), ("state", "State"), ("usb_registration_id", "USB"), ("serial_number", "Serial"), ("model", "Model"),
                ("attempts", "Attempts"), ("last_attempt_at", "Last attempt"), ("request_no", "ITMS request"), ("last_error", "Last error"));
    }

    // ---------------------------------------------------------------- Configuration

    public static string Config(string csrf, string message, bool good, List<Dictionary<string, object>> versions, TestDefinitionSet defs)
    {
        var sb = new StringBuilder("<h2>Remote configuration</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Each publish is a new version and is never edited. A USB uses: settings for everyone, then its department, then the USB itself. " +
                  "USBs pick up a new version at their next connection and keep working offline with the last one. Saved inspections are not changed.</p>");
        sb.Append("<h3>Publish settings</h3>");
        var inner = new StringBuilder(Select("scope", "Applies to", RemoteConfigStore.Scopes) + Field("target", "Department or USB id (not for ALL)") + "<table>");
        foreach (string key in RemoteSettings.Keys)
            inner.Append("<tr><th>").Append(E(key)).Append("</th><td><input name=\"s:").Append(E(key)).Append("\" placeholder=\"").Append(E(RemoteSettings.Range(key)))
                 .Append("\"></td><td class=\"muted\">").Append(E(RemoteSettings.Help(key))).Append(" Default: ").Append(E(RemoteSettings.Defaults()[key])).Append("</td></tr>");
        inner.Append("</table>").Append(Field("note", "Note", "", "maxlength=\"200\""));
        sb.Append(Form("/dashboard/config", csrf, inner.ToString(), "Publish new version", "block"));
        sb.Append("<p class=\"muted\">Leave a setting empty to keep what applies from the wider scope.</p>");
        sb.Append("<h3>Versions</h3>").Append(Table(versions, (k, r) => k switch
        {
            "active" => (bool)r[k] ? Form("/dashboard/config/" + E(r["version"]) + "/deactivate", csrf, "", "Deactivate") : "<span class=\"muted\">inactive</span>",
            "settings_json" => "<code>" + E(r[k]) + "</code>",
            _ => null,
        }, ("version", "Version"), ("scope", "Scope"), ("target", "Target"), ("settings_json", "Settings"), ("note", "Note"), ("published_by", "By"), ("published_at", "When"), ("active", "")));

        sb.Append("<h3>Test definitions (tests per department, Hardware and Software/QC)</h3>");
        sb.Append("<p>Current version <b>").Append(E(defs.Version)).Append("</b> · sha256 <code>").Append(E(defs.Sha256)).Append("</code></p>");
        sb.Append("<p class=\"muted\">Edit and publish to create the next version. Every inspection records the version it used, so history is unchanged.</p>");
        sb.Append(Form("/dashboard/config/test-definitions", csrf, "<textarea name=\"json\" rows=\"18\" spellcheck=\"false\">" + E(PrettyJson(defs.ToJson())) + "</textarea><br>", "Publish test definitions", "block"));
        return sb.ToString();
    }

    private static string PrettyJson(string json)
    {
        try { return System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(json).RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); }
        catch { return json; }
    }

    // ---------------------------------------------------------------- Updates

    public static string Updates(string csrf, string message, bool good, List<Dictionary<string, object>> releases) =>
        "<h2>Application updates</h2>" + Notice(message, good) +
        "<p class=\"muted\">A USB offers the highest ACTIVE version in its channel. It downloads the file from this Hub, checks its size and SHA-256 against this list and refuses anything that does not match. " +
        "Withdrawing a version makes USBs on it offer the previous ACTIVE version (rollback). The desktop keeps the replaced EXE so an update can also be undone on the USB.</p>" +
        "<p>Publish a release on the server: <code>BBTech.Api publish-release &lt;path-to-exe&gt; &lt;x.y.z&gt; [channel] [\"notes\"]</code></p>" +
        Table(releases, (k, r) => k == "status"
            ? E(r[k]) + " " + ((string)r[k] == "ACTIVE"
                ? Form("/dashboard/updates/" + U((string)r["version"]) + "/status", csrf, "<input type=\"hidden\" name=\"status\" value=\"WITHDRAWN\">" + Field("reason", "Reason", "", "required"), "Withdraw")
                : Form("/dashboard/updates/" + U((string)r["version"]) + "/status", csrf, "<input type=\"hidden\" name=\"status\" value=\"ACTIVE\">", "Make active again"))
            : k == "size_bytes" ? E(Bytes(r[k])) : k == "sha256" ? "<code>" + E(r[k]) + "</code>" : null,
            ("version", "Version"), ("channel", "Channel"), ("size_bytes", "Size"), ("sha256", "SHA-256"), ("notes", "Notes"), ("published_at", "Published"), ("status_reason", "Reason"), ("status", "Status"));

    // ---------------------------------------------------------------- Employees

    public static string Employees(string csrf, string message, bool good, List<Dictionary<string, object>> users, IEnumerable<string> roles, IEnumerable<string> departments) =>
        "<h2>Employees</h2>" + Notice(message, good) +
        "<p class=\"muted\">Employees choose their name and department in the desktop app; no PIN is used. Inspections record the name as chosen (self-selected).</p>" +
        Table(users, (k, r) => k == "active" ? ((bool)r[k] ? "<span class=\"good\">active</span>" : "<span class=\"muted\">inactive</span>") : null,
            ("user_id", "Id"), ("name", "Name"), ("role_code", "Role"), ("departments", "Departments"), ("active", "Status")) +
        "<h3>Add or update an employee</h3>" +
        Form("/dashboard/employees", csrf,
            Field("user_id", "Id", "", "required pattern=\"[A-Za-z0-9._-]{1,64}\"") + Field("name", "Name", "", "required maxlength=\"100\"") +
            Select("role", "Role", roles) + Field("departments", "Departments (comma separated: " + string.Join(", ", departments) + ")") +
            Select("active", "Status", new[] { "active", "inactive" }), "Save employee");

    // ---------------------------------------------------------------- Audit

    public static string Audit(List<Dictionary<string, object>> rows, string action, string actor) =>
        "<h2>Audit log</h2><form class=\"inline\" method=\"get\" action=\"/dashboard/audit\">" + Field("action", "Action contains", action ?? "") + Field("actor", "Who", actor ?? "") + "<button>Filter</button></form>" +
        Table(rows, ("occurred_at", "When"), ("actor_name", "Who"), ("action", "Action"), ("target", "Target"), ("details", "Details"), ("source", "Source"));

    // ---------------------------------------------------------------- Settings

    public static string Settings(string csrf, string message, bool good, Dictionary<string, string> settings, string relayEnvironment, string relayProblem, string publicUrl) =>
        "<h2>Settings</h2>" + Notice(message, good) +
        "<table><tr><th>Product</th><td>" + E(InspectionHub.Name) + "</td></tr><tr><th>Public address</th><td>" + E(string.IsNullOrEmpty(publicUrl) ? "not set" : publicUrl) + "</td></tr>" +
        "<tr><th>Reporting time zone</th><td>" + E(settings.GetValueOrDefault(PlatformSettings.Timezone, "Asia/Kuala_Lumpur")) + " (weeks start Monday)</td></tr>" +
        "<tr><th>ITMS relay target</th><td>" + E(string.IsNullOrEmpty(relayEnvironment) ? "not configured" : relayEnvironment) + (relayProblem == null ? "" : " · <span class=\"bad\">" + E(relayProblem) + "</span>") + "</td></tr></table>" +
        "<p class=\"muted\">The ITMS address and key are set in the server's environment file, never here and never on a USB.</p>" +
        "<h3>Switches</h3>" + string.Concat(PlatformSettings.Editable.Select(k =>
            Form("/dashboard/settings", csrf, "<input type=\"hidden\" name=\"key\" value=\"" + E(k) + "\"><code>" + E(k) + "</code> " + Field("value", "", settings.GetValueOrDefault(k, "")), "Save", "row")));

    // ---------------------------------------------------------------- Formatting and recovery

    public static readonly string[] RecoveryEventTypes =
        { "FORMAT_PREPARED", "RECOVERED", "RECORDS_RESTORED", "CLEANUP", "INSTALLED", "REGISTERED", "REISSUED", "STATUS_ACTIVE", "STATUS_SUSPENDED", "STATUS_LOST", "STATUS_RETIRED", "UPDATE_INSTALLED", "UPDATE_ROLLED_BACK", "UPDATE_REJECTED" };

    public static string Recovery(List<Dictionary<string, object>> events) =>
        "<h2>Formatting and recovery history</h2>" +
        "<p class=\"muted\">Reported by the desktop app (format preparation, recovery, records restored from backup, cleanup, installs and updates) and recorded by the Hub (credential reissue, enrollment, status changes).</p>" +
        Table(events, (k, r) => k == "registration_id" ? "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>" : null,
            ("occurred_at", "When"), ("registration_id", "USB"), ("generation", "Gen."), ("type", "Event"), ("actor", "By"), ("detail", "Detail"));
}
