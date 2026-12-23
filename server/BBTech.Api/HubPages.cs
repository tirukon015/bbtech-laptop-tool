using System.Globalization;
using System.Net;
using System.Text;
using BBTech.Core.Records;

namespace BBTech.Api;

/// <summary>
/// The bbtech Inspection Hub's management pages (USB detail, analytics, sync and backup, ITMS, configuration,
/// updates, employees, audit, settings, formatting and recovery). Server-rendered, every value encoded; hub.js only adds conveniences.
/// Every form carries the session's anti-forgery token.
/// </summary>
public static partial class HubPages
{
    private static string E(object v) => WebUtility.HtmlEncode(v switch
    {
        null => "", bool b => b ? "yes" : "no",
        DateTime d => HubTime.Show(d, HubText.Zone),
        _ => HubText.Times(Convert.ToString(v, CultureInfo.InvariantCulture)),
    });
    private static string U(string v) => Uri.EscapeDataString(v ?? "");

    public static string Form(string action, string csrf, string inner, string button, string cls = "", string confirm = null) =>
        "<form method=\"post\" action=\"" + E(action) + "\" class=\"" + (cls is "block" or "row" || cls.StartsWith("block ", StringComparison.Ordinal) ? cls : ("inline " + cls).TrimEnd()) + "\"" + (confirm == null ? "" : " data-confirm=\"" + HubText.Raw(confirm) + "\"") + "><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" + inner +
        "<button type=\"submit\" data-busy=\"Saving…\">" + E(button) + "</button></form>";

    /// <summary>A labelled input. Required fields are marked with a red asterisk; the browser and the server both validate.</summary>
    private static string Field(string name, string label, string value = "", string extra = "") =>
        "<label>" + LabelText(label, extra) + " <input name=\"" + E(name) + "\" value=\"" + HubText.Raw(value) + "\" " + extra + "></label> ";

    private static string LabelText(string label, string extra) =>
        "<span class=\"lt\">" + E(label) + ((extra ?? "").Contains("required") ? " <span class=\"req\" aria-hidden=\"true\">*</span>" : "") + "</span>";

    /// <summary>An optional field, labelled as such.</summary>
    private static string Optional(string name, string label, string value = "", string extra = "") =>
        "<label><span class=\"lt\">" + E(label) + " <span class=\"opt\">(optional)</span></span> <input name=\"" + E(name) + "\" value=\"" + HubText.Raw(value) + "\" " + extra + "></label> ";

    private const string RequiredNote = "<p class=\"formnote\"><span class=\"req\">*</span> required</p>";

    private static string Select(string name, string label, IEnumerable<string> options, string selected = "") =>
        "<label>" + E(label) + " <select name=\"" + E(name) + "\">" +
        string.Concat(options.Select(o => "<option value=\"" + E(o) + "\"" + (o == selected ? " selected" : "") + ">" + E(OptionText(o)) + "</option>")) + "</select></label> ";

    private static string OptionText(string o) => o is "active" or "inactive" ? (o == "active" ? "Active" : "Inactive") : HubText.Plain(o);

    public static string Notice(string message, bool good = true) =>
        string.IsNullOrEmpty(message) ? "" : "<p class=\"" + (good ? "good" : "bad") + " notice\" role=\"" + (good ? "status" : "alert") + "\">" + HubIcons.Svg(good ? "ok" : "bad") + "<span>" + E(message) + "</span></p>";

    public static string Table(IEnumerable<Dictionary<string, object>> rows, params (string Key, string Label)[] cols) => Table(rows, null, cols);

    // Counts are right-aligned so they can be compared down a column.
    private static readonly HashSet<string> Numbers = new(StringComparer.Ordinal)
    {
        "recorded", "passed", "warning", "failed", "not_tested", "other", "inspections", "unique_laptops", "repeat_inspections", "hardware", "software_qc", "checklist", "incomplete",
        "department_mismatches", "local_records", "pending_records", "storage_free_bytes", "storage_total_bytes", "free_percent", "receipts", "usbs", "attempts", "size_bytes", "employees", "sort_order", "generation", "revision", "open_changes", "snapshots",
    };
    // Stored codes shown as words, with the code itself in the tooltip.
    private static readonly HashSet<string> Codes = new(StringComparer.Ordinal) { "action", "type", "state", "mode", "outcome", "itms_status", "itms_state", "work_category", "identity_method", "workflow", "scope", "kind", "stage" };

    public static string Table(IEnumerable<Dictionary<string, object>> rows, Func<string, Dictionary<string, object>, string> cell, params (string Key, string Label)[] cols)
    {
        var list = rows.ToList();
        if (list.Count == 0) return "<div class=\"empty\">Nothing recorded yet.</div>";
        string Cls(string key) => key == "actions" ? " class=\"act\"" : Numbers.Contains(key) ? " class=\"num\"" : key.EndsWith("_at", StringComparison.Ordinal) || key is "model" or "serial_number" or "registration_id" or "usb_registration_id" or "at" ? " class=\"nw\"" : "";
        var sb = new StringBuilder("<div class=\"tablewrap\"><table><tr>");
        foreach (var c in cols) sb.Append("<th scope=\"col\"").Append(Cls(c.Key)).Append(">").Append(c.Label.Length == 0 ? "<span class=\"vh\">Actions</span>" : E(c.Label)).Append("</th>");
        sb.Append("</tr>");
        foreach (var r in list)
        {
            sb.Append("<tr>");
            foreach (var c in cols) sb.Append("<td").Append(Cls(c.Key)).Append(">").Append(cell?.Invoke(c.Key, r) ?? Default(c.Key, r.GetValueOrDefault(c.Key))).Append("</td>");
            sb.Append("</tr>");
        }
        return sb.Append("</table></div>").ToString();
    }

    private static string Default(string key, object v) =>
        key is "status" or "outcome" or "state" or "itms_status" or "itms_state" ? Status(v) : Codes.Contains(key) ? HubText.PlainHtml(v) : E(v);

    /// <summary>A status value as a coloured badge (text stays readable in Light and Dark).</summary>
    public static string Status(object value)
    {
        string v = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        if (v.Length == 0) return "";
        string u = v.ToUpperInvariant();
        string cls = u is "ACTIVE" or "OK" or "VERIFIED" or "ACCEPTED" or "DELIVERED" or "PASS" or "PASSED" or "SYSTEM_ACCEPTED" or "REVIEWER_APPROVED" or "COMPLETED" or "CLOSED" or "RECEIVED" or "ALREADY_RECEIVED" ? "ok"
                   : u is "LOST" or "RETIRED" or "REVOKED" or "REJECTED" or "FAILED" or "FAIL" or "WITHDRAWN" or "BLOCKED" or "INTEGRITY" or "REVIEWER_REJECTED" or "GAVE_UP" ? "bad"
                   : u is "SUSPENDED" or "PENDING" or "RETRY" or "HELD" or "WAITING" or "DISABLED" or "INCOMPLETE" or "WARNING" or "OPEN" ? "warn" : "";
        string plain = HubText.Plain(v);
        return "<span class=\"pill " + cls + "\"" + (plain == v ? "" : " title=\"" + HubText.Raw(v) + "\"") + ">" + (cls == "" ? "" : HubIcons.Svg(cls, 13)) + HubText.Raw(plain) + "</span>";
    }

    private static string Bytes(object v) => v is long b ? (b / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB" : "";

    private static string PeriodLinks(ReportPeriod p, string path) =>
        "<p class=\"periods\">" + string.Concat(new[] { "today", "yesterday", "week", "month", "year" }.Select(n =>
            "<a class=\"" + (p.Name == n ? "on" : "") + "\" href=\"" + path + "?period=" + n + "\">" + char.ToUpperInvariant(n[0]) + n.Substring(1) + "</a>")) +
        "</p><form class=\"inline\" method=\"get\" action=\"" + path + "\"><input type=\"hidden\" name=\"period\" value=\"custom\">" +
        Field("from", "From", p.Name == "custom" ? p.From.ToString("yyyy-MM-dd") : "", "type=\"date\"") +
        Field("to", "To", p.Name == "custom" ? p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd") : "", "type=\"date\"") +
        "<button>Show</button></form><p class=\"muted\">" + E(p.Label) + " · " + E(HubText.Zone) + " · weeks start Monday</p>";

    // ---------------------------------------------------------------- USB devices

    /// <summary>
    /// Activating a USB: its name, and the one ITMS website it sends to. Nothing else is asked. Only a Super Admin sees
    /// the form; <paramref name="connections"/> are the API connections that are switched on.
    /// </summary>
    /// <summary>2.12.1: the choice "no permission" in the list of ITMS websites, and what the form sends for it.</summary>
    public const string NoItmsValue = "none", NoItmsText = "No permission (not approved for ITMS submission)";

    public static string ActivateUsbForm(string csrf, IEnumerable<Dictionary<string, object>> departments, List<Dictionary<string, object>> connections, bool mayManage)
    {
        const string head = "<h3 id=\"activate\">Activate a USB</h3>";
        if (!mayManage) return head + "<p class=\"muted\">Only a Super Admin can activate a USB and decide whether it may send to ITMS.</p>";
        // 2.12.1: the same one list as before, with one more choice: no permission. Such a USB is activated for inspection
        // and gets no ITMS website. The Super Admin has to choose one of them; nothing is preselected.
        return head + "<p class=\"muted\">Creates the next USB id (BBT-USB-NNNN) and shows a one-time code. Start the Laptop Tool from the USB and enter the code: the USB is then active. It sends laptops to the ITMS website chosen here, or to none when it has no permission.</p>" +
            Form("/dashboard/usbs", csrf, Field("label", "USB name", "", "required maxlength=\"80\" placeholder=\"e.g. Bench 3 stick\"") +
                "<label><span class=\"lt\">ITMS submission access <span class=\"req\" aria-hidden=\"true\">*</span></span> <select name=\"connection\" required>" +
                "<option value=\"\">Choose…</option>" +
                string.Concat(connections.Select(c => "<option value=\"" + E(c["code"]) + "\">" + E(c["name"]) + " (" + E(((string)c["environment"]).ToUpperInvariant()) + ")</option>")) +
                "<option value=\"" + NoItmsValue + "\">" + NoItmsText + "</option></select></label> " +
                "<label><span class=\"lt\">Home department <span class=\"opt\">(optional)</span></span> <select name=\"department\"><option value=\"\">None (any department)</option>" +
                string.Concat((departments ?? Enumerable.Empty<Dictionary<string, object>>()).Where(d => d.GetValueOrDefault("active") is true)
                    .Select(d => "<option value=\"" + E(d["code"]) + "\">" + E(d["name"]) + "</option>")) + "</select></label> " + RequiredNote, "Activate USB", "block");
    }


    /// <summary>The three things people mean by "removing" a USB, kept apart.</summary>
    public const string UsbTerms =
        "<div class=\"explain\"><div><b>Retire (remove from use)</b><p>Takes the USB out of the fleet for good. It can never sync or be enrolled again. Its record and every inspection made with it are kept; retired USBs are hidden from the list unless you tick Show retired. Nothing is ever deleted.</p></div>" +
        "<div><b>Revoke credential</b><p>The key on the stick stops working at once; the USB stays registered with the same status. Create an enrollment code to use it again. Suspend and Mark lost are the reversible ways to stop a USB.</p></div>" +
        "<div><b>Eject from Windows</b><p>Unplugging the stick is done on the laptop, not here: sync in the desktop app, close it, then use Windows \"Safely Remove Hardware / Eject\". It changes nothing in the Hub.</p></div></div>";

    private static readonly Dictionary<string, (string Label, string Status, string Button, string What)> UsbActions = new()
    {
        ["suspend"] = ("Suspend", "SUSPENDED", "Suspend this USB", "Uploads from this USB are refused until it is made active again. Its key is kept, so nothing has to be enrolled again."),
        ["lost"] = ("Mark lost", "LOST", "Mark this USB lost", "Uploads are refused and the key on the stick is disabled. If the stick is found, make it active again and enroll it with a new code."),
        ["retire"] = ("Retire", "RETIRED", "Retire this USB permanently", "The USB is taken out of use for good: it can never sync, be enrolled or be made active again. Its record, history and inspections are kept and it is hidden from the list (Show retired brings it back into view). This cannot be undone."),
        ["activate"] = ("Reactivate", "ACTIVE", "Make this USB active", "The USB may sync again. After Lost it needs a new enrollment code."),
        ["revoke"] = ("Revoke credential", null, "Revoke the credential", "The key now on the stick stops working at once. The USB stays registered with its current status; create an enrollment code to use it again. Records already backed up are kept."),
    };

    private static IEnumerable<string> UsbActionsFor(string status) => status switch
    {
        "ACTIVE" => new[] { "suspend", "lost", "retire", "revoke" },
        "SUSPENDED" => new[] { "activate", "lost", "retire", "revoke" },
        "LOST" => new[] { "activate", "retire" },
        _ => Array.Empty<string>(),
    };

    /// <summary>The USB list: search, retired hidden unless asked for, and each USB's lifecycle actions in its row.</summary>
    /// <summary>The ITMS state in one pill: the permission when it is the problem, otherwise how ready the USB is to send.</summary>
    public static string ItmsListPill(string reason)
    {
        string st = ItmsReadiness.StatusOf(reason);
        string tone = st == ItmsReadiness.Ready ? "ok" : st == ItmsReadiness.NotAuthorised ? "" : st == ItmsReadiness.Suspended ? "bad" : "warn";
        string text = ItmsReadiness.StatusText(st);   // the permission is written beside it where it matters (list and page)
        return "<span class=\"pill " + tone + "\" title=\"" + E(ItmsReadiness.Message(reason)) + "\">" + (tone.Length == 0 ? "" : HubIcons.Svg(tone == "ok" ? "ok" : tone == "bad" ? "bad" : "warn", 13)) + E(text) + "</span>";
    }

    private static readonly (string Value, string Label)[] UsbItmsFilters =
        { ("", "Any"), ("ready", "Enabled, ready to send"), ("attention", "Enabled, not ready"), ("not", "Disabled") };

    public static string UsbList(List<Dictionary<string, object>> all, bool showRetired, string q, string message, bool good,
        Dictionary<string, (string Reason, Dictionary<string, object> Connection)> itms = null, string status = "", string itmsFilter = "", bool mayManage = false, string csrf = "", string existingBlock = "")
    {
        itms ??= new();
        status = (status ?? "").ToUpperInvariant();
        if (status == "RETIRED") showRetired = true;
        string ReasonOf(Dictionary<string, object> u) => itms.TryGetValue((string)u["registration_id"], out var r) ? r.Reason : "NOT_A_USB";
        Dictionary<string, object> ConnRow(Dictionary<string, object> u) => itms.TryGetValue((string)u["registration_id"], out var r) ? r.Connection : null;
        int retired = all.Count(u => (string)u["status"] == "RETIRED");
        // 2.15.0: the same filter decides what the page shows and what "select all that match the filter" acts on.
        var rows = UsbManagement.Filter(all, itms, showRetired, q, status, itmsFilter);
        bool bulk = mayManage && !string.IsNullOrEmpty(csrf);
        var sb = new StringBuilder("<h2>USB devices</h2>").Append(Notice(message, good)).Append(existingBlock);
        sb.Append("<form class=\"filters\" method=\"get\" action=\"/dashboard/usbs\" role=\"search\">").Append(Field("q", "Search", q, "type=\"search\" placeholder=\"USB id, name, group, version, serial\" size=\"24\""))
          .Append(Choice("status", "Status", new[] { ("", "Any"), ("ACTIVE", "Active"), ("SUSPENDED", "Disabled (suspended)"), ("LOST", "Lost"), ("RETIRED", "Archived (retired)") }, status))
          .Append(Choice("itms", "ITMS", UsbItmsFilters, itmsFilter ?? ""))
          .Append("<label class=\"check\"><input type=\"checkbox\" name=\"retired\" value=\"1\"").Append(showRetired ? " checked" : "").Append("> Show retired (").Append(retired).Append(")</label><button>Show</button>")
          .Append(q.Length > 0 || showRetired || status.Length > 0 || !string.IsNullOrEmpty(itmsFilter) ? "<a class=\"btn\" href=\"/dashboard/usbs\">Clear</a>" : "")
          .Append("<a class=\"btn\" href=\"/dashboard/usb-labels\">").Append(HubIcons.Svg("print", 15)).Append("Print labels</a>")
          .Append(mayManage ? "<a class=\"btn primary\" href=\"#activate\">" + HubIcons.Svg("plus", 15) + "Register a USB</a>" : "").Append("</form>");
        if (all.Count == 0) sb.Append("<div class=\"empty\">No USB is activated yet. Activate the first one below, then enter its code in the Laptop Tool.</div>");
        else if (rows.Count == 0) sb.Append("<div class=\"empty\">No USB matches.").Append(retired > 0 && !showRetired ? " Retired USBs are hidden: tick Show retired to include them." : "").Append("</div>");
        else
        {
            if (bulk) sb.Append("<form method=\"post\" action=\"/dashboard/usbs/bulk\" class=\"bulkform\" id=\"bulk\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
                        .Append(BulkBar(rows.Count, q, status, itmsFilter, showRetired));
            sb.Append("<div class=\"tablewrap\"><table class=\"usbtable\"><tr>")
              .Append(bulk ? "<th scope=\"col\" class=\"sel\"><input type=\"checkbox\" data-bulk-head hidden aria-label=\"Select all " + rows.Count + " USBs shown\"><span class=\"vh\">Select</span></th>" : "")
              .Append("<th scope=\"col\">USB id and name</th><th scope=\"col\">Status</th><th scope=\"col\">ITMS submission</th><th scope=\"col\">Last sync and connection</th><th scope=\"col\">App</th><th scope=\"col\">Registered</th><th scope=\"col\">Inspections</th><th scope=\"col\"><span class=\"vh\">Actions</span></th></tr>");
            foreach (var u in rows)
            {
                string id = (string)u["registration_id"], st = (string)u["status"], open = "/dashboard/usbs/" + U(id);
                bool held = !string.IsNullOrEmpty(u.GetValueOrDefault("identity_hold") as string), dup = held && ((string)u["identity_hold"]).StartsWith(UsbRegistry.DuplicateHoldPrefix, StringComparison.Ordinal);
                sb.Append("<tr>");
                if (bulk) sb.Append("<td class=\"sel\"><input type=\"checkbox\" name=\"ids\" value=\"").Append(E(id)).Append("\" data-bulk-row aria-label=\"Select ").Append(E(id)).Append(' ').Append(E(u["label"])).Append("\"></td>");
                sb.Append("<td><span class=\"usbcell\">").Append(UsbIdChip(id)).Append("<a class=\"lname\" href=\"").Append(open).Append("\">").Append(string.IsNullOrEmpty(u["label"] as string) ? "Open" : E(u["label"])).Append("</a>")
                  .Append(u.GetValueOrDefault("group_name") == null ? "" : "<span class=\"lname muted\">Group: <a href=\"/dashboard/usb-groups/" + E(u["group_id"]) + "\">" + E(u["group_name"]) + "</a></span>").Append("</span></td>")
                  .Append("<td data-l=\"Status\">").Append(Status(st))
                  .Append(dup ? "<br><a class=\"warn\" href=\"" + open + "#duplicate\">Held: duplicate registration</a>" : held ? "<br><a class=\"warn\" href=\"" + open + "\">Held: different stick</a>" : "")
                  .Append(!held && (u.GetValueOrDefault("name_exempt") is true || u.GetValueOrDefault("fingerprint_exempt") is true && (u.GetValueOrDefault("duplicate_note") as string ?? "").StartsWith("Migration", StringComparison.Ordinal)) ? "<br><a class=\"warn\" href=\"" + open + "#duplicate\">Possible duplicate</a>" : "")
                  .Append("</td><td data-l=\"ITMS submission\">").Append(st == "RETIRED" ? "" : UsbItmsCell(ReasonOf(u), ConnRow(u)))
                  .Append("</td><td data-l=\"Last sync\">Synced ").Append(E(u["last_sync_at"] ?? "never")).Append(u["not_synced_today"] is true && st == "ACTIVE" ? " <span class=\"warn\">not today</span>" : "")
                  .Append("<br><span class=\"muted\">Seen ").Append(E(u["last_seen_at"] ?? "never")).Append("</span></td><td class=\"nw\" data-l=\"App\">").Append(E(u["app_version"])).Append("</td><td class=\"nw\" data-l=\"Registered\">").Append(E(HubText.Times(u.GetValueOrDefault("registered_at") as string ?? "")).Split(',')[0])
                  .Append("</td><td data-l=\"Inspections\">").Append(E(u["inspections"])).Append(" <span class=\"muted\">(").Append(E(u["unique_laptops"])).Append(" laptops)</span>")
                  .Append("<br><span class=\"muted\">Waiting: ").Append(u["pending_records"] == null ? "not reported" : E(u["pending_records"]) + " upload").Append("</span>")
                  .Append("</td><td class=\"act\"><details class=\"rowmenu\"><summary>Actions</summary><span class=\"rowacts\"><a href=\"").Append(open).Append("\">Open</a>")
                  .Append(mayManage && st != "RETIRED" ? "<a href=\"" + open + "/edit\">Edit</a>" : "").Append("<a href=\"").Append(open).Append("/label\">Label</a>");
                foreach (string a in mayManage ? UsbActionsFor(st) : Array.Empty<string>())
                    sb.Append("<a").Append(a is "retire" or "revoke" or "lost" ? " class=\"danger\"" : "").Append(" href=\"").Append(open).Append("/action?do=").Append(a).Append("\">").Append(E(UsbActionLabel(a))).Append("</a>");
                sb.Append("</span></details></td></tr>");
            }
            sb.Append("</table></div>");
            if (bulk) sb.Append("</form>");
            sb.Append("<p class=\"muted\">").Append(rows.Count).Append(rows.Count == 1 ? " USB shown. " : " USBs shown. ")
              .Append(bulk ? "Tick USBs, or select all that match the filter, then choose an action above the table. Every bulk action first shows the USBs it will change and asks for confirmation. " : "")
              .Append("Each USB keeps its id for good; the name can be changed on its page. Inspections and laptops are for the chosen period (today unless a period is in the address). Waiting is what the USB last reported as not uploaded to the Hub. ITMS website is where the USB sends laptops, and whether it can send now. Only a Super Admin can activate a USB, change its ITMS website or change its status; every such action is written to the audit log.");
            if (retired > 0 && !showRetired) sb.Append(" ").Append(retired).Append(" retired USB(s) hidden.");
            sb.Append("</p>");
        }
        return sb.Append(UsbTerms).ToString();
    }

    /// <summary>Reason and confirmation for one lifecycle action. Null when the action does not apply to the USB as it is now.</summary>
    public static string UsbAction(Dictionary<string, object> u, string action, string csrf, bool mayManage = true)
    {
        string id = (string)u["registration_id"], status = (string)u["status"], back = "/dashboard/usbs/" + U(id);
        if (action == null || !UsbActions.TryGetValue(action, out var a)) return null;
        if (!mayManage) return "<h2>" + E(a.Label) + ": " + E(id) + "</h2><p class=\"bad notice\" role=\"alert\">" + HubIcons.Svg("bad") + "<span>Only a Super Admin can change whether a USB is authorised.</span></p><p><a class=\"btn\" href=\"" + back + "\">Open the USB</a></p>";
        var sb = new StringBuilder("<h2>").Append(E(a.Label)).Append(": ").Append(E(id)).Append(" <span class=\"muted\">").Append(E(u["label"])).Append("</span></h2>");
        if (!UsbActionsFor(status).Contains(action))
            return sb.Append("<p class=\"bad notice\" role=\"alert\">").Append(HubIcons.Svg("bad")).Append("<span>This USB is ").Append(E(HubText.Plain(status))).Append(", so this action does not apply.")
                     .Append(status == "RETIRED" ? " A retired USB cannot be changed; register a new one." : "").Append("</span></p><p><a class=\"btn\" href=\"").Append(back).Append("\">Open the USB</a> <a class=\"btn\" href=\"/dashboard/usbs\">USB devices</a></p>").ToString();
        bool danger = action != "activate";
        sb.Append("<div class=\"confirm").Append(danger ? " danger" : "").Append("\"><p>Status now: ").Append(Status(status)).Append("</p><p>").Append(E(a.What)).Append("</p>");
        string inner = (a.Status == null ? "" : "<input type=\"hidden\" name=\"status\" value=\"" + a.Status + "\">") + Field("reason", "Reason (kept in the audit log)", "", "required maxlength=\"200\" size=\"40\" autofocus");
        sb.Append(Form(back + (a.Status == null ? "/revoke" : "/status"), csrf, inner, a.Button, danger ? "block danger" : "block"))
          .Append("<p><a href=\"/dashboard/usbs\">Cancel</a></p></div>");
        return sb.ToString();
    }

    public static string UsbDetail(Dictionary<string, object> u, string csrf, string code, string codeExpires, string message, bool good,
        List<Dictionary<string, object>> events, List<Dictionary<string, object>> sync, List<Dictionary<string, object>> receipts, EffectiveConfig config,
        (string Reason, Dictionary<string, object> Connection)? itms = null, bool mayManage = true, string itmsBlock = "", string top = "", string activation = "")
    {
        string id = (string)u["registration_id"], status = (string)u["status"];
        var sb = new StringBuilder();
        sb.Append(UsbIdentityBlock(u, csrf)).Append(Notice(message, good)).Append(top);
        if (mayManage && status != "RETIRED")
            sb.Append("<p class=\"acts\"><a class=\"btn primary\" href=\"/dashboard/usbs/").Append(U(id)).Append("/edit\">Edit registration</a> <a class=\"btn\" href=\"#itms\">ITMS submission</a> <a class=\"btn\" href=\"#activation\">Activation history</a> <a class=\"btn\" href=\"#submissions\">Submission history</a></p>");
        if (code != null)
            sb.Append("<div class=\"code\"><p>One-time enrollment code (shown only now, valid until ").Append(E(codeExpires)).Append("):</p><p class=\"big\">").Append(E(code))
              .Append("</p><p class=\"muted\">Start BBTech Laptop Tools from the USB and enter this code on the activation screen. The code works once; making a new code cancels this one.</p></div>");
        sb.Append("<div class=\"tablewrap\"><table>");
        void Row(string k, object v) => sb.Append("<tr><th scope=\"row\">").Append(E(k)).Append("</th><td>").Append(E(v)).Append("</td></tr>");   // always encoded: values come from the database and from USB reports
        sb.Append("<tr><th scope=\"row\">USB id</th><td>").Append(UsbIdChip(id)).Append("</td></tr>");
        Row("Name", string.IsNullOrEmpty(u["label"] as string) ? "none" : u["label"]);
        sb.Append("<tr><th scope=\"row\">Status</th><td>").Append(Status(status)).Append("</td></tr>");
        if (itms is { } im && status != "RETIRED")
            sb.Append("<tr><th scope=\"row\">ITMS submission</th><td>").Append(im.Connection == null ? (im.Reason == "NOT_PERMITTED" ? "<b>Disabled</b>" : ItmsListPill(im.Reason)) : "<b>Enabled</b>, sends to " + E(im.Connection["name"]) + " " + EnvBadge(im.Connection["environment"]) + " " + ItmsListPill(im.Reason))
              .Append(" <a href=\"#itms\">Details</a></td></tr>");
        Row("Credential generation", u["generation"]);
        Row("Home department", string.IsNullOrEmpty(u["department"] as string) ? "none (any department)" : u["department"]);
        Row("Use", "Shared device: any active employee may use it; each inspection records who performed it");
        if (!string.IsNullOrEmpty(u.GetValueOrDefault("notes") as string)) Row("Notes", u["notes"]);
        if (!string.IsNullOrEmpty(u.GetValueOrDefault("assigned_to") as string)) Row("Assigned to (recorded before 2.2.0, not used)", u["assigned_to"]);
        Row("Last sync", u.GetValueOrDefault("last_sync_at") ?? "never");
        Row("Registered", u["registered_at"]);
        Row("Last connected", u["last_seen_at"]);
        Row("Last backup received", u["last_backup_at"]);
        Row("App version", u["app_version"]);
        Row("Configuration version (reported / current)", (u["config_version"] ?? "none") + " / " + config.Version);
        Row("Storage", u["storage_total_bytes"] == null ? "not reported" : Bytes(u["storage_free_bytes"]) + " free of " + Bytes(u["storage_total_bytes"]));
        Row("Records on the USB / waiting for backup (reported)", (u["local_records"] ?? "not reported") + " / " + (u["pending_records"] ?? "not reported"));
        Row("Inspections backed up / unique laptops", u["inspections"] + " / " + u["unique_laptops"]);
        Row("Open enrollment code", u["open_code_expires"] == null ? "none" : "valid until " + u["open_code_expires"]);
        sb.Append("</table></div><p><a href=\"/dashboard/list?period=year&figure=total_inspections&usb=").Append(U(id)).Append("\">This year's inspections from this USB</a></p>");

        sb.Append(itmsBlock);
        if (mayManage)
        {
            sb.Append("<h3>Actions</h3>").Append(UsbTerms).Append("<div class=\"actions\">");
            if (status is "ACTIVE" or "SUSPENDED")
                sb.Append(Form("/dashboard/usbs/" + U(id) + "/enrollment", csrf, Field("minutes", "Valid for (minutes)", "15", "type=\"number\" min=\"1\" max=\"60\""), "Create enrollment code"));
            sb.Append(Form("/dashboard/usbs/" + U(id) + "/status", csrf,
                Select("status", "Status", new[] { "ACTIVE", "SUSPENDED", "LOST", "RETIRED" }, status) + Field("reason", "Reason", "", "required maxlength=\"200\""), "Change status", "", "Change the status of " + id + "? A suspended, lost or retired USB can no longer sync or send to ITMS. Retired is permanent."));
            sb.Append(Form("/dashboard/usbs/" + U(id) + "/revoke", csrf, Field("reason", "Reason", "", "required maxlength=\"200\""),
                "Revoke credential", "danger", "Revoke the credential of " + id + "? The USB stops syncing at once and needs a new enrollment code."));
            sb.Append("</div><p class=\"muted\">Revoking issues a new credential generation: the key now on the USB stops working at once. " +
                      "To use the USB again, create an enrollment code. Records already backed up are kept.</p>");
        }
        else sb.Append("<h3>Actions</h3><p class=\"muted\">Only a Super Admin can change this USB's status, credential or ITMS submission.</p>");

        sb.Append(activation);
        sb.Append("<h3>Formatting, recovery and history</h3>").Append(Table(events, ("occurred_at", "When"), ("type", "Event"), ("generation", "Gen."), ("actor", "By"), ("detail", "Detail")));
        sb.Append("<h3>Connections (sync)</h3>").Append(Table(sync, (k, r) => k is "storage_free_bytes" ? E(Bytes(r[k])) : null,
            ("at", "When"), ("app_version", "App"), ("config_version", "Config"), ("local_records", "On USB"), ("pending_records", "Waiting"), ("storage_free_bytes", "Free")));
        sb.Append("<h3>Latest backup receipts</h3>").Append(Table(receipts, (k, r) => k == "inspection_id" ? "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(r[k]) + "</a>" : null,
            ("received_at", "Received"), ("inspection_id", "Inspection"), ("revision", "Rev."), ("mode", "Mode"), ("receipt_id", "Receipt")));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Analytics

    public static string Analytics(ReportPeriod p, List<Dictionary<string, object>> hw, List<Dictionary<string, object>> sw,
        List<Dictionary<string, object>> depts, List<Dictionary<string, object>> ops, List<Dictionary<string, object>> models,
        List<Dictionary<string, object>> work = null, List<Dictionary<string, object>> performerDepts = null)
    {
        var testCols = new[] { ("test_id", "Test"), ("recorded", "Recorded"), ("passed", "Passed"), ("warning", "Warning"), ("failed", "Failed"), ("not_tested", "Not tested"), ("other", "Other") };
        var groupCols = new[] { ("name", "Name"), ("inspections", "Inspections"), ("unique_laptops", "Unique laptops"), ("repeat_inspections", "Repeats"), ("hardware", "Hardware"), ("software_qc", "Software/QC"),
                                ("checklist", "Checklist"), ("passed", "Passed"), ("failed", "Failed"), ("incomplete", "Incomplete"), ("department_mismatches", "Dept. mismatch") };
        return "<h2>Testing analytics</h2>" + PeriodLinks(p, "/dashboard/analytics") +
            "<p class=\"muted\">Latest revision of each inspection. Unique laptops are counted within each row and do not add up across rows.</p>" +
            "<h3>General Testing vs Departmental Work</h3>" + Table(work ?? new(), groupCols) +
            "<h3>Hardware tests</h3>" + Table(hw, testCols) + "<h3>Software/QC tests</h3>" + Table(sw, testCols) +
            "<h3>By inspection department (work context)</h3>" + Table(depts, groupCols) +
            "<h3>By the performer's registered department</h3><p class=\"muted\">Where the people who did the work belong; compare with the table above to see cross-department help.</p>" + Table(performerDepts ?? new(), groupCols) +
            "<h3>By employee</h3><p>Employee figures are on <a href=\"/dashboard/performance?period=" + p.Name + PeriodTail(p) + "\">Employee performance</a>, counted by employee reference.</p>" +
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

    public static string Config(string csrf, string message, bool good, List<Dictionary<string, object>> versions, TestDefinitionSet defs)
    {
        var sb = new StringBuilder("<h2>Remote configuration</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Each publish is a new version and is never edited. A USB uses: settings for everyone, then its department, then the USB itself. " +
                  "USBs pick up a new version at their next connection and keep working offline with the last one. Saved inspections are not changed.</p>");
        sb.Append("<h3>Publish settings</h3>");
        var inner = new StringBuilder(Select("scope", "Applies to", RemoteConfigStore.Scopes) + Field("target", "Department or USB ID (leave empty for everyone)") + "<div class=\"tablewrap\"><table>");
        foreach (string key in RemoteSettings.Keys)
            inner.Append("<tr><th scope=\"row\"><label for=\"s-").Append(E(key)).Append("\">").Append(E(SettingName(key))).Append("</label><br><code class=\"muted\">").Append(E(key)).Append("</code></th><td><input id=\"s-").Append(E(key)).Append("\" name=\"s:").Append(E(key)).Append("\" placeholder=\"").Append(E(RemoteSettings.Range(key)))
                 .Append("\"></td><td class=\"muted\">").Append(E(RemoteSettings.Help(key))).Append(" Default: ").Append(E(RemoteSettings.Defaults()[key])).Append("</td></tr>");
        inner.Append("</table></div>").Append(Field("note", "Note", "", "maxlength=\"200\""));
        sb.Append(Form("/dashboard/config", csrf, inner.ToString(), "Publish new version", "block"));
        sb.Append("<p class=\"muted\">Leave a setting empty to keep what applies from the wider scope.</p>");
        sb.Append("<h3>Versions</h3>").Append(Table(versions, (k, r) => k switch
        {
            "active" => (bool)r[k] ? Form("/dashboard/config/" + E(r["version"]) + "/deactivate", csrf, "", "Deactivate", "danger", "Deactivate configuration version " + r["version"] + "? USBs go back to the previous settings at their next sync.") : "<span class=\"muted\">inactive</span>",
            "settings_json" => "<code>" + E(r[k]) + "</code>",
            _ => null,
        }, ("version", "Version"), ("scope", "Scope"), ("target", "Target"), ("settings_json", "Settings"), ("note", "Note"), ("published_by", "By"), ("published_at", "When"), ("active", "")));

        sb.Append("<h3>Test definitions (tests per department, Hardware and Software/QC)</h3>");
        sb.Append("<p>Current version <b>").Append(E(defs.Version)).Append("</b> · sha256 <code>").Append(E(defs.Sha256)).Append("</code></p>");
        sb.Append("<p class=\"muted\">Edit and publish to create the next version. Every inspection records the version it used, so history is unchanged.</p>");
        sb.Append(Form("/dashboard/config/test-definitions", csrf, "<textarea name=\"json\" aria-label=\"Test definitions (JSON)\" rows=\"18\" spellcheck=\"false\">" + HubText.Raw(PrettyJson(defs.ToJson())) + "</textarea><br>", "Publish test definitions", "block"));
        return sb.ToString();
    }

    private static string PrettyJson(string json)
    {
        try { return System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(json).RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); }
        catch { return json; }
    }

    // ---------------------------------------------------------------- Updates

    /// <summary>Numeric order of two versions like 2.4.3; a text that is not a version sorts first.</summary>
    private static int CompareVersions(string a, string b) =>
        Version.TryParse(a, out var x) ? (Version.TryParse(b, out var y) ? x.CompareTo(y) : 1) : (Version.TryParse(b, out _) ? -1 : 0);

    /// <summary>What the USBs run now against what the Hub offers them.</summary>
    private static string VersionsInUse(List<Dictionary<string, object>> releases, List<Dictionary<string, object>> inUse)
    {
        string offered = releases.Where(r => (string)r["status"] == "ACTIVE" && (string)r["channel"] == "stable").Select(r => (string)r["version"])
            .OrderBy(v => v, Comparer<string>.Create(CompareVersions)).LastOrDefault();
        var sb = new StringBuilder("<h3>Versions in use</h3><p>Offered to USBs (stable channel): <b>").Append(offered == null ? "none" : E(offered)).Append("</b> · this Hub is ")
            .Append(E(typeof(HubPages).Assembly.GetName().Version?.ToString(3))).Append("</p>");
        sb.Append(Table(inUse, (k, r) => k != "state" ? null
            : offered == null || !Version.TryParse((string)r["version"], out _) ? "<span class=\"muted\">unknown</span>"
            : CompareVersions((string)r["version"], offered) < 0 ? "<span class=\"warn\">update to " + E(offered) + " is offered at the next sync</span>"
            : CompareVersions((string)r["version"], offered) > 0 ? "<span class=\"muted\">newer than the offered version (copied by hand); nothing is offered</span>"
            : "<span class=\"good\">up to date</span>",
            ("version", "Program version"), ("usbs", "USBs"), ("last_seen", "Last connected"), ("state", "Update")));
        return sb.Append("<p class=\"muted\">An update is offered, never forced: staff accept it in USB &amp; Sync, and not while an inspection is open. The file is checked by size and SHA-256 before it replaces the program, and the replaced program is kept on the USB. A program that is itself digitally signed installs only an update signed by the same publisher.</p><h3>Published versions</h3>").ToString();
    }

    public static string Updates(string csrf, string message, bool good, List<Dictionary<string, object>> releases, List<Dictionary<string, object>> inUse = null) =>
        "<h2>Application updates</h2>" + Notice(message, good) + VersionsInUse(releases, inUse ?? new List<Dictionary<string, object>>()) +
        "<p class=\"muted\">A USB offers the highest ACTIVE version in its channel. It downloads the file from this Hub, checks its size and SHA-256 against this list and refuses anything that does not match. " +
        "Withdrawing a version makes USBs on it offer the previous ACTIVE version (rollback). The desktop keeps the replaced EXE so an update can also be undone on the USB.</p>" +
        "<p class=\"muted\">The stable channel takes only a program that is digitally signed by BBTech's certificate. An unsigned build can be published to the preview channel for a trial; Windows shows a warning for it.</p>" +
        Table(releases, (k, r) => k == "status"
            ? E(r[k]) + " " + ((string)r[k] == "ACTIVE"
                ? Form("/dashboard/updates/" + U((string)r["version"]) + "/status", csrf, "<input type=\"hidden\" name=\"status\" value=\"WITHDRAWN\">" + Field("reason", "Reason", "", "required"), "Withdraw", "danger", "Withdraw version " + r["version"] + "? USBs stop offering it.")
                : Form("/dashboard/updates/" + U((string)r["version"]) + "/status", csrf, "<input type=\"hidden\" name=\"status\" value=\"ACTIVE\">", "Make active again"))
            : k == "size_bytes" ? E(Bytes(r[k])) : k == "sha256" ? "<code>" + E(r[k]) + "</code>"
            : k == "signed" ? (r.GetValueOrDefault(k) is true ? "<span class=\"pill ok\">Signed</span> " + E(r["publisher"]) : "<span class=\"pill warn\">Unsigned</span> <span class=\"muted\">Windows will warn</span>") : null,
            ("version", "Version"), ("channel", "Channel"), ("signed", "Digital signature"), ("size_bytes", "Size"), ("sha256", "SHA-256"), ("notes", "Notes"), ("published_at", "Published"), ("status_reason", "Reason"), ("status", "Status"));

    // ---------------------------------------------------------------- Employees

    public static string Employees(string csrf, string message, bool good, List<Dictionary<string, object>> users, IEnumerable<string> roles,
        List<Dictionary<string, object>> departments, Dictionary<string, object> editing, List<string> editingDepartments, string self = null)
    {
        var sb = new StringBuilder("<h2>Employees</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Employees are registered only here. The desktop app never asks who you are at start; at Finish Inspection the employee picks their own name from this list. ")
          .Append("The department is the work's context, not a permission: every employee may do General Testing and any department's work; cross-department work is recorded. ")
          .Append("Changes reach each USB at its next sync. A disabled employee is no longer offered for new inspections; inspections already made keep their name. <b>Delete</b> removes an employee for good: they leave every list and cannot be brought back, and their past inspections still keep their name.</p>");
        sb.Append(Table(users, (k, r) => k switch
        {
            "active" => (bool)r[k] ? Status("ACTIVE") : Status("DISABLED"),
            "actions" => "<a href=\"/dashboard/employees?edit=" + U((string)r["user_id"]) + "\">Edit</a> · <a href=\"/dashboard/employees/" + U((string)r["user_id"]) + "/history\">History</a> " +
                         Form("/dashboard/employees/" + U((string)r["user_id"]) + "/active", csrf,
                              "<input type=\"hidden\" name=\"active\" value=\"" + ((bool)r["active"] ? "false" : "true") + "\">", (bool)r["active"] ? "Disable" : "Enable", "", (bool)r["active"] ? "Disable " + r["name"] + "? They are no longer offered for new inspections. Past inspections stay." : null) +
                         // nobody deletes their own record: the button is not offered on your own row (the server refuses it as well)
                         ((string)r["user_id"] == self ? "" : " " + Form("/dashboard/employees/" + U((string)r["user_id"]) + "/delete", csrf, "", "Delete", "danger",
                              "Delete " + r["name"] + " permanently? They leave every list, cannot sign in and cannot be brought back. Inspections they already made keep their name. This cannot be undone.")),
            _ => null,
        }, ("employee_number", "Employee ID"), ("name", "Name"), ("departments", "Departments"), ("role_code", "Role"), ("active", "Status"), ("actions", "")));
        bool edit = editing != null;
        string id = edit ? (string)editing["user_id"] : "";
        sb.Append("<h3 id=\"add\">").Append(edit ? "Edit " + E(editing["name"]) : "Register an employee").Append("</h3>");
        var inner = new StringBuilder();
        // The employee ID is generated by the Hub (BBE-0001, BBE-0002, ...) and never typed or changed here.
        if (edit)
            inner.Append("<input type=\"hidden\" name=\"user_id\" value=\"" + E(id) + "\">")
                 .Append("<label>Employee ID <input value=\"" + E(editing.GetValueOrDefault("employee_number") as string ?? id) + "\" readonly aria-readonly=\"true\"></label> ");
        inner.Append(Field("name", "Employee name", edit ? (string)editing["name"] : "", "required maxlength=\"100\" autocomplete=\"off\""));
        inner.Append(Select("role", "Role", roles, edit ? (string)editing["role_code"] : "Technician"));
        inner.Append(Select("active", "Status", new[] { "active", "inactive" }, edit && !(bool)editing["active"] ? "inactive" : "active"));
        inner.Append("<fieldset><legend>Departments <span class=\"opt\">(optional; used to flag cross-department work)</span></legend>");
        foreach (var d in departments.Where(d => (bool)d["active"]))
        {
            string code = (string)d["code"];
            bool on = editingDepartments != null && editingDepartments.Contains(code);
            inner.Append("<label class=\"check\"><input type=\"checkbox\" name=\"dept\" value=\"").Append(E(code)).Append("\"").Append(on ? " checked" : "").Append("> ").Append(E(d["name"])).Append("</label> ");
        }
        inner.Append("</fieldset>");
        inner.Append(edit ? RequiredNote : "<p class=\"formnote\"><span class=\"req\">*</span> required · the employee ID (BBE-0001, BBE-0002, …) is generated by the Hub when you register.</p>");
        sb.Append(Form("/dashboard/employees", csrf, inner.ToString(), edit ? "Save changes" : "Register employee", "block"));
        if (edit) sb.Append("<p><a href=\"/dashboard/employees\">Cancel</a></p>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Departments

    public static string Departments(string csrf, string message, bool good, List<Dictionary<string, object>> rows, Dictionary<string, object> editing)
    {
        var sb = new StringBuilder("<h2>Departments</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">The desktop app starts with \"Choose your department\" and lists the active departments below. Each department opens one workflow ")
          .Append("(Hardware, Software, QC, E-Commerce, or CHECKLIST: the tasks you publish on the department's Checklist page). ")
          .Append("Departmental Work on the desktop lists the active departments; any employee may work for any department. A department's code never changes because records refer to it.</p>");
        sb.Append(Table(rows, (k, r) => k switch
        {
            "active" => (bool)r[k] ? Status("ACTIVE") : Status("INACTIVE"),
            "actions" => "<a href=\"/dashboard/departments?edit=" + U((string)r["code"]) + "\">Edit</a> · <a href=\"/dashboard/departments/" + U((string)r["code"]) + "/checklist\">Checklist</a>",
            _ => null,
        }, ("code", "Code"), ("name", "Name"), ("workflow", "Workflow"), ("sort_order", "Order"), ("employees", "Active employees"), ("active", "Status"), ("updated_by", "Changed by"), ("actions", "")));
        bool edit = editing != null;
        sb.Append("<h3 id=\"add\">").Append(edit ? "Edit " + E(editing["name"]) : "Add a department").Append("</h3>");
        string inner = (edit ? "<input type=\"hidden\" name=\"code\" value=\"" + E(editing["code"]) + "\"><p>Code <b>" + E(editing["code"]) + "</b></p>"
                             : Field("code", "Code", "", "required maxlength=\"40\"")) +
                       Field("name", "Name", edit ? (string)editing["name"] : "", "required maxlength=\"80\"") +
                       Select("workflow", "Workflow", DepartmentWorkflow.All, edit ? (string)editing["workflow"] : DepartmentWorkflow.Hardware) +
                       Field("sort_order", "Order", edit ? Convert.ToString(editing["sort_order"], CultureInfo.InvariantCulture) : "10", "type=\"number\" min=\"0\" max=\"1000\"") +
                       Select("active", "Status", new[] { "active", "inactive" }, edit && !(bool)editing["active"] ? "inactive" : "active");
        sb.Append(Form("/dashboard/departments", csrf, inner, edit ? "Save changes" : "Add department", "block"));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Activations

    private static string InstallationRows(List<Dictionary<string, object>> rows, string csrf, bool showUsb) =>
        Table(rows, (k, r) => k switch
        {
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "status" => (string)r[k] switch
            {
                var s => Status(s),
            } + (string.IsNullOrEmpty(r["status_reason"] as string) ? "" : "<br><span class=\"muted\">" + E(r["status_reason"]) + "</span>"),
            "actions" => (string)r["status"] != "ACTIVE"
                ? Form("/dashboard/activations/" + U((string)r["installation_id"]) + "/status", csrf, "<input type=\"hidden\" name=\"status\" value=\"ACTIVE\">", "Approve")
                : Form("/dashboard/activations/" + U((string)r["installation_id"]) + "/status", csrf,
                       "<input type=\"hidden\" name=\"status\" value=\"REVOKED\">" + Field("reason", "Reason", "", "required maxlength=\"200\""), "Block this computer", "danger", "Block " + r["computer_name"] + "? The USB itself stays registered. The app stops working on that computer at its next connection."),
            _ => null,
        }, showUsb
            ? new[] { ("reference", "Computer"), ("registration_id", "USB"), ("computer_name", "Computer name"), ("computer_model", "Model"), ("status", "Status"), ("activated_by", "Activated by"), ("last_seen_at", "Last seen"), ("app_version", "App"), ("actions", "") }
            : new[] { ("reference", "Computer"), ("computer_name", "Computer name"), ("computer_model", "Model"), ("status", "Status"), ("activated_by", "Activated by"), ("last_seen_at", "Last seen"), ("app_version", "App"), ("actions", "") });

    public static string Activations(string csrf, string message, bool good, List<Dictionary<string, object>> rows, Dictionary<string, string> settings) =>
        "<h2>Application activations</h2>" + Notice(message, good) +
        "<p class=\"muted\">Every computer a registered USB has been used on, with the app version it ran. " +
        (string.Equals(settings.GetValueOrDefault(Installations.RequireApproval), "true", StringComparison.OrdinalIgnoreCase)
            ? "<b>Computer approval is ON</b>: a USB works only on computers approved here; a new computer waits for approval (the app shows the same computer reference). "
            : "<b>Portable</b>: a registered USB works on any compatible computer; each computer is recorded here and can be revoked. Turn on <code>" + Installations.RequireApproval + "</code> in Settings to bind USBs to approved computers. ") +
        "Revoking stops that computer at its next connection. Offline, the app keeps working for " + E(settings.GetValueOrDefault(Installations.OfflineDays) ?? "7") +
        " day(s) after its last confirmed check; revocation is known only when it reconnects.</p>" +
        InstallationRows(rows, csrf, true);

    /// <summary>Computers and admin PIN reset for one USB (appended to the USB page).</summary>
    public static string UsbSecurity(string id, string csrf, List<Dictionary<string, object>> installations, Dictionary<string, object> hardwareIdentity, string pinResetCode, string identityHold = "")
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(identityHold) && identityHold.StartsWith(UsbRegistry.DuplicateHoldPrefix, StringComparison.Ordinal))
            sb.Append("<h3 class=\"bad\">Held: duplicate registration</h3><p class=\"muted\">See <a href=\"#duplicate\">the existing registration</a> at the top of this page. After the existing registration is archived, accepting the stick here lets this registration take it over.</p>")
              .Append(Form("/dashboard/usbs/" + U(id) + "/accept-identity", csrf, "", "Accept the stick now in use", "", "Accept the stick now in use for " + id + "? If the other registration of this stick is still in use, this one is held again at its next sync."));
        else if (!string.IsNullOrEmpty(identityHold))
            sb.Append("<h3 class=\"bad\">Held: different stick</h3><p class=\"bad notice\">This USB's credential was used from a stick that does not match the one it was enrolled on (")
              .Append(E(identityHold)).Append("). Every sync from it is refused. If the change is expected (for example the stick was replaced and its files restored), accept it; otherwise ")
              .Append("leave it held, or mark the USB lost and enroll the real stick again.</p>")
              .Append(Form("/dashboard/usbs/" + U(id) + "/accept-identity", csrf, "", "Accept the stick now in use", "", "Accept the stick now in use for " + id + "? Only do this if you know why the stick changed."));
        sb.Append("<h3>Computers activated for this USB</h3>");
        sb.Append(InstallationRows(installations, csrf, false));
        sb.Append("<h3>USB hardware evidence</h3>");
        sb.Append(hardwareIdentity == null || hardwareIdentity.Count == 0 ? "<p class=\"muted\">Not reported yet.</p>"
            : Table(new[] { hardwareIdentity }, ("manufacturer", "Manufacturer"), ("product", "Product"), ("hardware_serial", "Hardware serial"), ("volume_serial", "Volume serial"), ("size_bytes", "Size (bytes)"), ("file_system", "File system")));
        sb.Append("<p class=\"muted\">Evidence only: hardware serials can be missing or shared, and the volume serial changes when the stick is formatted. The USB id and its credential are what identify it; changes are listed in the events above.</p>");
        sb.Append("<h3>Technician authorization</h3>");
        if (!string.IsNullOrEmpty(pinResetCode))
            sb.Append("<div class=\"code\">Technician code <span class=\"big\">").Append(E(pinResetCode)).Append("</span><br><span class=\"muted\">Valid for 30 minutes, once, for this USB only. It is not shown again.</span></div>");
        sb.Append("<p class=\"muted\">There is no PIN on the USB. Protected operations in the desktop app (preparing to format, recovery, installing or undoing an update, the local audit log) ask for a one-time code from here. ")
          .Append("The app checks it online; the unlock lasts 15 minutes on that computer.</p>");
        sb.Append(Form("/dashboard/usbs/" + U(id) + "/technician-code", csrf, "", "Create technician code"));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Audit

    public static string Audit(List<Dictionary<string, object>> rows, string action, string actor, int page)
    {
        string query = "action=" + U(action) + "&actor=" + U(actor);
        return "<h2>Audit log</h2><form class=\"inline\" method=\"get\" action=\"/dashboard/audit\">" + Field("action", "Action contains", action ?? "", "type=\"search\" placeholder=\"e.g. SETTING\"") + Field("actor", "Who", actor ?? "", "type=\"search\"") + "<button>Show</button></form>" +
            (rows.Count == 0 ? "<div class=\"empty\">No entry matches. <a href=\"/dashboard/audit\">Show everything</a></div>" :
            "<p><a class=\"btn\" href=\"" + E("/dashboard/audit.csv?" + query) + "\">" + HubIcons.Svg("updates", 14) + "Save all matches as CSV</a></p><div class=\"served\">" +
            Table(rows, ("occurred_at", "When"), ("actor_name", "Who"), ("action", "Action"), ("target", "Target"), ("details", "Details"), ("source", "Source")) + "</div>") +
            HardwarePages.Pager("/dashboard/audit?" + query, page, 100, rows.Count, rows.Count == 0 ? 0 : Convert.ToInt64(rows[0]["total"], CultureInfo.InvariantCulture));
    }

    // ---------------------------------------------------------------- Settings

    public static string Settings(string csrf, string message, bool good, Dictionary<string, string> settings, string publicUrl) =>
        "<h2>Settings</h2>" + Notice(message, good) +
        "<div class=\"tablewrap\"><table><tr><th scope=\"row\">Product</th><td>" + E(InspectionHub.Name) + "</td></tr><tr><th scope=\"row\">Public address</th><td>" + E(string.IsNullOrEmpty(publicUrl) ? "not set" : publicUrl) + "</td></tr>" +
        "<tr><th scope=\"row\">Reporting time zone</th><td>" + E(settings.GetValueOrDefault(PlatformSettings.Timezone, "Asia/Kuala_Lumpur")) + " (weeks start Monday)</td></tr></table></div>" +
        "<p class=\"muted\">The ITMS websites and their API keys are entered under <a href=\"/dashboard/connect\">API Connections</a>, never on a USB.</p>" +
        "<h3>Policies</h3><div class=\"card settings\">" + string.Concat(PlatformSettings.Editable.Select(k =>
            "<div class=\"setting\"><div><b>" + E(SettingName(k)) + "</b> <code class=\"muted\">" + E(k) + "</code>" + (SettingHelp.TryGetValue(k, out var help) ? "<p class=\"muted\">" + E(help) + "</p>" : "") + "</div>" +
            Form("/dashboard/settings", csrf, "<input type=\"hidden\" name=\"key\" value=\"" + E(k) + "\">" + SettingInput(k, settings.GetValueOrDefault(k, "")), "Save", "row") + "</div>")) + "</div>";

    private static string SettingInput(string key, string value) => value is "true" or "false"
        ? "<select name=\"value\" aria-label=\"" + E(SettingName(key)) + "\"><option value=\"true\"" + (value == "true" ? " selected" : "") + ">On</option><option value=\"false\"" + (value == "false" ? " selected" : "") + ">Off</option></select>"
        : "<input name=\"value\" value=\"" + HubText.Raw(value) + "\" aria-label=\"" + E(SettingName(key)) + "\">";

    /// <summary>"update_check_hours" becomes "Update check hours".</summary>
    private static string SettingName(string key) => SettingNames.TryGetValue(key ?? "", out var n) ? n : HubText.Plain((key ?? "").Replace('.', '_').Replace('-', '_').ToUpperInvariant());

    private static readonly Dictionary<string, string> SettingNames = new(StringComparer.Ordinal)
    {
        ["inspection.advanced_tests_visible"] = "Show Advanced Testing", ["inspection.allow_incomplete_save"] = "Allow saving an incomplete inspection", ["retention.keep_days"] = "Days to keep backed-up records on the USB",
        ["retention.require_itms_accepted"] = "Wait for ITMS before cleaning up", ["storage.min_free_mb"] = "Warn below this free space (MB)", ["storage.ssd_critical_below_percent"] = "Drive health: critical below (%)",
        ["storage.ssd_warning_below_percent"] = "Drive health: warning below (%)", ["sync.interval_minutes"] = "Minutes between syncs",
        ["itms.relay.enabled"] = "Send records to ITMS", ["itms.relay.auto"] = "Send automatically", ["itms.relay.auto_modes"] = "Inspection types sent automatically", ["retention.local.days"] = "Days to keep backed-up records on the USB",
        ["retention.local.require_itms"] = "Wait for ITMS before cleaning up", [Installations.RequireApproval] = "Approve each computer first", [Installations.OfflineDays] = "Days the app works offline",
        [Installations.MinimumVersion] = "Oldest app version allowed", [Installations.MaxComputers] = "Most computers per USB",
    };

    private static readonly Dictionary<string, string> SettingHelp = new(StringComparer.Ordinal)
    {
        [Installations.RequireApproval] = "Off (default): a registered USB works on any compatible computer and every computer is recorded under Activations. On: binds USBs to computers an administrator approved; a new computer waits for approval, also offline.",
        [Installations.OfflineDays] = "How many days the app keeps working without reaching the Hub after its last confirmed check (0 = must be online).",
        [Installations.MinimumVersion] = "Apps older than this version must update before they are used (empty = no minimum).",
        [Installations.MaxComputers] = "Most computers one USB may be used on (0 = no limit). Extra computers wait for approval.",
    };

    // ---------------------------------------------------------------- Formatting and recovery

    public static readonly string[] RecoveryEventTypes =
        { "FORMAT_PREPARED", "RECOVERED", "RECORDS_RESTORED", "CLEANUP", "INSTALLED", "REGISTERED", "REISSUED", "STATUS_ACTIVE", "STATUS_SUSPENDED", "STATUS_LOST", "STATUS_RETIRED", "UPDATE_INSTALLED", "UPDATE_ROLLED_BACK", "UPDATE_REJECTED" };

    public static string Recovery(List<Dictionary<string, object>> events, List<Dictionary<string, object>> storage = null) =>
        "<h2>USB storage</h2><p class=\"muted\">The latest report from each USB: free space, records kept on the stick and records not yet backed up. " +
        "Records without a Hub receipt are never cleaned up automatically; a stick below 10% free is marked.</p>" +
        Table(storage ?? new(), (k, r) => k switch
        {
            "registration_id" => "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>",
            "storage_free_bytes" or "storage_total_bytes" => Bytes(r[k]),
            "free_percent" => r[k] is decimal d ? (d < 10 ? "<span class=\"bad\">" : "") + d.ToString("0", CultureInfo.InvariantCulture) + "%" + (d < 10 ? " low</span>" : "") : "",
            "pending_records" => r[k] is int n && n > 0 ? "<span class=\"warn\">" + n + "</span>" : E(r[k]),
            _ => null,
        }, ("registration_id", "USB"), ("at", "Reported"), ("storage_free_bytes", "Free"), ("storage_total_bytes", "Size"), ("free_percent", "Free %"), ("local_records", "Records on USB"), ("pending_records", "Not backed up")) +
        "<h3>Formatting and recovery history</h3>" +
        "<p class=\"muted\">Reported by the desktop app (format preparation, recovery, records restored from backup, cleanup, installs and updates) and recorded by the Hub (credential reissue, enrollment, status changes).</p>" +
        Table(events, (k, r) => k == "registration_id" ? "<a href=\"/dashboard/usbs/" + U((string)r[k]) + "\">" + E(r[k]) + "</a>" : null,
            ("occurred_at", "When"), ("registration_id", "USB"), ("generation", "Gen."), ("type", "Event"), ("actor", "By"), ("detail", "Detail"));
}
