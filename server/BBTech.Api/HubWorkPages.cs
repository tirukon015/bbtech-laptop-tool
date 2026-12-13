using System.Globalization;
using System.Text;
using BBTech.Core.Records;

namespace BBTech.Api;

/// <summary>Platform 2.0 Hub pages: General Testing, department checklists, inspection and employee history, backups, Wi-Fi.</summary>
public static partial class HubPages
{
    private static string Check(string name, string label, bool on) =>
        "<label class=\"check\"><input type=\"checkbox\" name=\"" + E(name) + "\" value=\"true\"" + (on ? " checked" : "") + "> " + E(label) + "</label> ";

    private static string TextArea(string name, string label, string value) =>
        "<label class=\"wide\">" + E(label) + "<textarea class=\"text\" name=\"" + E(name) + "\" maxlength=\"2000\">" + HubText.Raw(value) + "</textarea></label>";

    private static readonly string[] EvidenceOptions = { EvidenceRequirement.None, EvidenceRequirement.CommentOnFail, EvidenceRequirement.CommentAlways };

    private static string Ver(TestDefinitionSet defs) =>
        "<p class=\"muted\">Published test configuration: version <b>" + defs.Version + "</b>" +
        (string.IsNullOrEmpty(defs.PublishedAt) ? " (built-in)" : ", " + E(defs.PublishedAt) + " by " + E(defs.Author)) +
        ". Every change publishes a new version; desktops receive it at their next sync and use it only if its SHA-256 matches. " +
        "Inspections keep the version they were made with.</p>";

    // ---------------------------------------------------------------- General Testing

    public static string GeneralTesting(string csrf, string message, bool good, TestDefinitionSet defs)
    {
        var sb = new StringBuilder("<h2>General Testing configuration</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">General Testing is open to every authorized employee, whatever their department. It contains Hardware Inspection ")
          .Append("(the default checklist and Advanced Testing) and Software/QC Inspection. Here you choose, per built-in test, whether it is mandatory, ")
          .Append("optional, Advanced-only or not offered, and its order. The desktop marks an inspection Incomplete when a mandatory test has no result.</p>");
        sb.Append(Ver(defs));
        foreach (string dept in WorkConfig.GeneralDepartments)
        {
            sb.Append("<h3>").Append(E(dept == "QC" ? "Software/QC: QC checks" : dept == "Software" ? "Software/QC: Software checks" : "Hardware Inspection")).Append("</h3>");
            var rows = defs.Definitions.Where(d => d.IsActive && d.IsBuiltIn).OrderBy(d => d.AssignmentFor(dept)?.Order ?? 9999).ThenBy(d => d.Name).ToList();
            sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Test</th><th scope=\"col\">Settings</th></tr>");
            foreach (var d in rows)
            {
                var a = d.AssignmentFor(dept);
                if (a == null && !(dept == "Hardware" ? true : d.Assignments.Count == 0 || d.Assignments.Any(x => x.Department == dept))) continue;
                string form = "<form method=\"post\" action=\"/dashboard/general-testing\" class=\"row\"><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" +
                              "<input type=\"hidden\" name=\"id\" value=\"" + E(d.Id) + "\"><input type=\"hidden\" name=\"department\" value=\"" + E(dept) + "\">";
                sb.Append("<tr><td><b>").Append(E(d.Name)).Append("</b><br><span class=\"muted\">").Append(E(d.Description)).Append("</span></td><td>")
                  .Append(form).Append(Check("enabled", "offered", a != null)).Append(Check("mandatory", "mandatory", a?.Mandatory == true))
                  .Append(Check("advanced", "Advanced only", a?.Advanced == true)).Append(Check("skip_allowed", "skip allowed", a?.SkipAllowed == true))
                  .Append("<label>order <input name=\"order\" type=\"number\" min=\"0\" max=\"10000\" value=\"").Append(a?.Order ?? 100).Append("\"></label>")
                  .Append("<button>Publish</button></form></td></tr>");
            }
            sb.Append("</table></div>");
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Departmental Work checklist

    public static string DepartmentChecklistPage(string csrf, string message, bool good, Dictionary<string, object> dept, TestDefinitionSet defs, string editId,
                                                 List<Dictionary<string, object>> versions = null)
    {
        string code = (string)dept["code"];
        var items = BBTech.Core.Records.DepartmentChecklist.For(defs, code);
        var sb = new StringBuilder("<h2>").Append(E(dept["name"])).Append(": Departmental Work checklist</h2>").Append(Notice(message, good));
        sb.Append("<p><a href=\"/dashboard/departments\">← Departments</a> · workflow <span class=\"tag\">").Append(E(dept["workflow"])).Append("</span></p>");
        sb.Append("<p class=\"muted\">The tasks an employee completes when they choose this department under Departmental Work on the desktop ")
          .Append((string)dept["workflow"] == DepartmentWorkflow.Checklist ? "(this department's workflow is CHECKLIST, so this list is its work)."
                                                                             : "(this department opens the " + E(dept["workflow"]) + " screens; set its workflow to CHECKLIST to run this list instead).")
          .Append(" Each task has instructions, an expected result, mandatory or optional, and evidence rules. Any employee may do this work; the performer is chosen at Finish.</p>");
        sb.Append(Ver(defs));
        if (items.Count == 0) sb.Append("<p class=\"warn\">No tasks yet.</p>");
        else
        {
            sb.Append("<div class=\"tablewrap\"><table><tr><th>#</th><th>Task</th><th>Instructions</th><th>Expected result</th><th>Rules</th><th></th></tr>");
            foreach (var i in items)
                sb.Append("<tr><td>").Append(i.Assignment.Order).Append("</td><td><b>").Append(E(i.Definition.Name)).Append("</b><br><span class=\"muted\">v")
                  .Append(i.Definition.Version).Append("</span></td><td>").Append(E(i.Definition.Instructions)).Append("</td><td>").Append(E(i.Definition.ExpectedResult))
                  .Append("</td><td>").Append(i.Mandatory ? "<span class=\"tag\">mandatory</span> " : "<span class=\"tag\">optional</span> ")
                  .Append(i.SkipAllowed ? "<span class=\"tag\">N/A allowed</span> " : "").Append("<span class=\"tag\">").Append(E(i.Definition.EvidenceRequirement)).Append("</span>")
                  .Append("</td><td><a href=\"/dashboard/departments/").Append(U(code)).Append("/checklist?edit=").Append(U(i.Id)).Append("\">Edit</a> ")
                  .Append(Form("/dashboard/departments/" + U(code) + "/checklist/remove", csrf, "<input type=\"hidden\" name=\"id\" value=\"" + E(i.Id) + "\">", "Remove", "danger", "Remove the task \"" + i.Definition.Name + "\"? Inspections already made keep it."))
                  .Append("</td></tr>");
            sb.Append("</table></div>");
        }
        var editing = string.IsNullOrEmpty(editId) ? null : items.FirstOrDefault(i => i.Id == editId);
        sb.Append("<h3>").Append(editing == null ? "Add a task" : "Edit " + E(editing.Definition.Name)).Append("</h3>");
        var inner = new StringBuilder();
        if (editing != null) inner.Append("<input type=\"hidden\" name=\"id\" value=\"").Append(E(editing.Id)).Append("\">");
        inner.Append(Field("name", "Task", editing?.Definition.Name ?? "", "required maxlength=\"120\" size=\"40\""))
             .Append(Field("order", "Order", (editing?.Assignment.Order ?? (items.Count == 0 ? 1 : items.Max(i => i.Assignment.Order) + 1)).ToString(CultureInfo.InvariantCulture), "type=\"number\" min=\"0\" max=\"10000\""))
             .Append(Check("mandatory", "mandatory", editing?.Mandatory ?? true)).Append(Check("skip_allowed", "Not applicable allowed", editing?.SkipAllowed ?? false))
             .Append(Select("evidence", "Evidence", EvidenceOptions, editing?.Definition.EvidenceRequirement ?? EvidenceRequirement.CommentOnFail))
             .Append(TextArea("instructions", "Instructions", editing?.Definition.Instructions ?? ""))
             .Append(TextArea("expected", "Expected result", editing?.Definition.ExpectedResult ?? ""));
        sb.Append(Form("/dashboard/departments/" + U(code) + "/checklist", csrf, inner.ToString(), editing == null ? "Add and publish" : "Save and publish", "block"));
        if (versions != null && versions.Count > 1)
        {
            sb.Append("<h3>Configuration versions</h3><p class=\"muted\">Every save is a new version; inspections name the version they ran under. ")
              .Append("Restoring publishes an earlier version's content as a new version for every department (tests added later are taken out of the checklists).</p>")
              .Append("<div class=\"tablewrap\"><table><tr><th>Version</th><th>Published</th><th>By</th><th>SHA-256</th><th></th></tr>");
            foreach (var v in versions)
            {
                long ver = Convert.ToInt64(v["version"], CultureInfo.InvariantCulture);
                sb.Append("<tr><td>").Append(ver).Append(ver == defs.Version ? " (current)" : "").Append("</td><td>").Append(E(v["published_at"])).Append("</td><td>").Append(E(v["published_by"]))
                  .Append("</td><td><code>").Append(E(v["sha"])).Append("</code></td><td>")
                  .Append(ver == defs.Version ? "" : Form("/dashboard/departments/" + U(code) + "/checklist/restore", csrf, "<input type=\"hidden\" name=\"version\" value=\"" + ver + "\">", "Restore", "", "Restore version " + ver + " for every department?"))
                  .Append("</td></tr>");
            }
            sb.Append("</table></div>");
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Inspection history

    private static string Category(object v) => (v as string) switch { "GENERAL" => "General Testing", "DEPARTMENTAL" => "Departmental Work", _ => "—" };

    public static string InspectionHistory(List<Dictionary<string, object>> rows, InspectionFilter f, int page)
    {
        static string Options(string selected, params (string, string)[] all) => "<option value=\"\">All</option>" + string.Concat(all.Select(o => "<option value=\"" + o.Item1 + "\"" + (o.Item1 == selected ? " selected" : "") + ">" + o.Item2 + "</option>"));
        var sb = new StringBuilder("<h2>Inspection history</h2><form class=\"inline\" method=\"get\" action=\"/dashboard/inspections\" role=\"search\">")
          .Append(Field("q", "Search", f.Q, "type=\"search\" placeholder=\"Serial, model, employee, department or USB\" size=\"26\""))
          .Append("<label>Result <select name=\"outcome\">").Append(Options(f.Outcome, ("PASSED", "Passed"), ("FAILED", "Failed"), ("INCOMPLETE", "Incomplete"), ("UNKNOWN", "Unknown")))
          .Append("</select></label><label>Inspection <select name=\"mode\">").Append(Options(f.Mode, ("HARDWARE", "Hardware"), ("SOFTWARE_QC", "Software/QC"), ("CHECKLIST", "Checklist")))
          .Append("</select></label><label>Work <select name=\"category\">").Append(Options(f.Category, ("GENERAL", "General Testing"), ("DEPARTMENTAL", "Departmental Work")))
          .Append("</select></label>").Append(Field("from", "From", f.From, "type=\"date\"")).Append(Field("to", "To", f.To, "type=\"date\"")).Append("<button>Show</button>").Append(f.Any ? "<a class=\"btn\" href=\"/dashboard/inspections\">Clear</a>" : "").Append("</form>");
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">").Append(f.Any ? "No inspection matches. Check the dates and the spelling, or <a href=\"/dashboard/inspections\">show all inspections</a>." : "No inspection has reached the Hub yet. They appear after a USB synchronises.").Append("</div>").ToString();
        sb.Append("<p><a class=\"btn\" href=\"").Append(E("/dashboard/inspections.csv?" + f.Query)).Append("\">").Append(HubIcons.Svg("updates", 14)).Append("Save all matches as CSV</a></p><div class=\"served\">");
        sb.Append(Table(rows, (k, r) => k switch
        {
            "inspection_id" => "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(Convert.ToString(r[k], CultureInfo.InvariantCulture)?.Substring(0, 8)) + "</a>",
            "work_category" => E(Category(r[k])),
            "operator_name" => E(r["operator_name"]) + " <span class=\"muted\">" + E(r["operator_employee_id"]) + "</span>",
            "department_mismatch" => (bool)r[k] ? "<span class=\"warn\">cross-department" + ((bool)r["department_override"] ? " (acknowledged)" : "") + "</span>" : "",
            "receipt_id" => r[k] == null ? "<span class=\"warn\">no receipt</span>" : "<span class=\"good\">confirmed</span>",
            "itms_status" => r[k] == null ? "<span class=\"muted\">not submitted</span>" : null,
            _ => null,
        }, ("inspection_id", "Inspection"), ("completed_at", "Completed"), ("serial_number", "Serial"), ("model", "Model"), ("outcome", "Result"), ("operator_name", "Performed by"), ("work_category", "Work"), ("mode", "Mode"), ("department", "Department"),
           ("performer_department", "Performer's departments"), ("department_mismatch", "Cross-department"),
           ("usb_registration_id", "USB"), ("receipt_id", "Backup"), ("itms_status", "ITMS")));
        return sb.Append("</div>").Append(HardwarePages.Pager("/dashboard/inspections?" + f.Query, page, 100, rows.Count, Convert.ToInt64(rows[0]["total"], CultureInfo.InvariantCulture)))
          .Append("<p class=\"muted\">Department is where the work belongs. The employee's name and departments are shown as they were when the inspection was finished.</p>").ToString();
    }

    public static string EmployeeHistory(Dictionary<string, object> user, List<Dictionary<string, object>> rows)
    {
        var sb = new StringBuilder("<h2>").Append(E(user["name"])).Append(" <span class=\"muted\">").Append(E(user["employee_number"])).Append("</span></h2>");
        sb.Append("<p><a href=\"/dashboard/employees\">← Employees</a> · registered in ").Append(E(string.IsNullOrEmpty(user["departments"] as string) ? "no department" : user["departments"]))
          .Append(" · ").Append((bool)user["active"] ? "active" : "disabled").Append("</p>");
        int cross = rows.Count(r => (bool)r["department_mismatch"]);
        sb.Append("<div class=\"grid\"><div class=\"fig\"><div class=\"n\">").Append(rows.Count).Append("</div><div class=\"l\">inspections performed</div></div>")
          .Append("<div class=\"fig\"><div class=\"n\">").Append(rows.Count(r => (string)r["work_category"] == "GENERAL")).Append("</div><div class=\"l\">General Testing</div></div>")
          .Append("<div class=\"fig\"><div class=\"n\">").Append(rows.Count(r => (string)r["work_category"] == "DEPARTMENTAL")).Append("</div><div class=\"l\">Departmental Work</div></div>")
          .Append("<div class=\"fig\"><div class=\"n\">").Append(cross).Append("</div><div class=\"l\">cross-department</div></div></div>");
        sb.Append("<p class=\"muted\">Each record shows the name, employee ID and departments as they were when it was sealed; later edits or transfers never rewrite them.</p>");
        sb.Append(Table(rows, (k, r) => k switch
        {
            "inspection_id" => "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">" + E(Convert.ToString(r[k], CultureInfo.InvariantCulture)?.Substring(0, 8)) + "</a>",
            "work_category" => E(Category(r[k])),
            "department_mismatch" => (bool)r[k] ? "<span class=\"warn\">yes" + ((bool)r["department_override"] ? " (acknowledged)" : "") + "</span>" : "",
            _ => null,
        }, ("inspection_id", "Inspection"), ("completed_at", "Completed"), ("work_category", "Work"), ("mode", "Mode"), ("department", "Department"),
           ("operator_name", "Name as sealed"), ("operator_employee_id", "ID as sealed"), ("performer_department", "Registered in (then)"), ("department_mismatch", "Cross-department"),
           ("outcome", "Outcome"), ("serial_number", "Serial"), ("model", "Model")));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Server backups

    public static string SystemHealth(List<(string Item, string Value, string State)> facts)
    {
        var sb = new StringBuilder("<h2>System health</h2><p class=\"muted\">Read from the running Hub, its database and its backup folder when this page opened. No secret values are shown.</p><div class=\"tablewrap\"><table><tr><th>Item</th><th>State</th></tr>");
        foreach (var (item, value, state) in facts)
            sb.Append("<tr><td>").Append(E(item)).Append("</td><td class=\"").Append(state == "ok" ? "" : state).Append("\">").Append(state == "ok" ? "" : "<b>" + (state == "bad" ? "Problem: " : "Check: ") + "</b>").Append(E(value)).Append("</td></tr>");
        return sb.Append("</table></div>").ToString();
    }

    public static string Backups(string dir, List<HubHistory.BackupFile> files, string problem)
    {
        var sb = new StringBuilder("<h2>Server backups</h2>");
        sb.Append("<p class=\"muted\">The Hub's database and release store are backed up every night (02:30 Asia/Kuala_Lumpur) by <code>backup.sh</code> with a SHA-256 for each file; ")
          .Append("14 are kept. Restoring is a server administrator's task (<code>restore.sh</code>, into an empty database first). This page only lists what exists in <code>")
          .Append(E(dir)).Append("</code>.</p>");
        if (problem != null) sb.Append("<p class=\"warn\">").Append(E(problem)).Append("</p>");
        if (files.Count > 0)
        {
            var last = files.FirstOrDefault(f => f.Name.EndsWith(".dump", StringComparison.Ordinal));
            if (last != null)
            {
                double hours = (DateTime.UtcNow - last.ModifiedUtc).TotalHours;
                sb.Append("<p class=\"").Append(hours > 30 ? "bad" : "good").Append(" notice\">").Append(HubIcons.Svg(hours > 30 ? "bad" : "ok")).Append("<span>Latest database backup: ").Append(E(last.ModifiedUtc))
                  .Append(hours > 30 ? " (older than 30 hours: check the nightly job)" : "").Append("</span></p>");
            }
            sb.Append("<div class=\"tablewrap\"><table><tr><th>File</th><th>Written</th><th>Size</th><th>Checksum file</th></tr>");
            foreach (var f in files)
                sb.Append("<tr><td><code>").Append(E(f.Name)).Append("</code></td><td>").Append(E(f.ModifiedUtc)).Append("</td><td>")
                  .Append(E((f.Bytes / 1024.0).ToString("#,0", CultureInfo.InvariantCulture))).Append(" KB</td><td>")
                  .Append(f.Name.EndsWith(".dump", StringComparison.Ordinal) ? (f.HasChecksum ? "<span class=\"good\">present</span>" : "<span class=\"bad\">missing</span>") : "").Append("</td></tr>");
            sb.Append("</table></div>");
        }
        sb.Append("<p class=\"muted\">Inspection records on USBs are backed up separately: see Sync &amp; backup and Inspection history (a record counts as backed up only with a Hub receipt).</p>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Wi-Fi

    public static string Wifi(string csrf, string message, bool good, List<Dictionary<string, object>> rows)
    {
        var sb = new StringBuilder("<h2>BBTECH Wi-Fi networks</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Networks employees install on laptops with the desktop's Wi-Fi tool. Managed only here; each USB receives the list at its next sync ")
          .Append("(checked against its SHA-256) and keeps the passwords only in its encrypted settings. Passwords are never shown again after saving; leave the field empty to keep the current one.</p>");
        sb.Append(Table(rows, (k, r) => k switch
        {
            "active" => (bool)r[k] ? Status("ACTIVE") : Status("INACTIVE"),
            "has_password" => (bool)r["password_problem"] ? "<span class=\"bad\">enter it again</span>" : (bool)r[k] ? "set (encrypted)" : "—",
            "actions" => Form("/dashboard/wifi", csrf,
                "<input type=\"hidden\" name=\"ssid\" value=\"" + E(r["ssid"]) + "\"><input type=\"hidden\" name=\"security\" value=\"" + E(r["security"]) + "\">" +
                ((bool)r["hidden"] ? "<input type=\"hidden\" name=\"hidden\" value=\"true\">" : "") +
                "<input type=\"hidden\" name=\"active\" value=\"" + ((bool)r["active"] ? "false" : "true") + "\">", (bool)r["active"] ? "Deactivate" : "Activate", "", (bool)r["active"] ? "Deactivate " + r["ssid"] + "? USBs stop offering it after their next sync." : null),
            _ => null,
        }, ("ssid", "Network"), ("security", "Security"), ("hidden", "Hidden"), ("has_password", "Password"), ("active", "Status"), ("updated_by", "Changed by"), ("updated_at", "Changed"), ("actions", "")));
        sb.Append("<h3>Add or change a network</h3>");
        sb.Append(Form("/dashboard/wifi", csrf,
            Field("ssid", "Network name (SSID)", "", "required maxlength=\"32\"") + Select("security", "Security", new[] { "WPA2", "WPA3", "OPEN" }, "WPA2") +
            Field("password", "Password", "", "type=\"password\" autocomplete=\"new-password\" maxlength=\"63\"") + Check("hidden", "hidden network", false) +
            "<input type=\"hidden\" name=\"active\" value=\"true\">", "Save", "block"));
        return sb.ToString();
    }
}
