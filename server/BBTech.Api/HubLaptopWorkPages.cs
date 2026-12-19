using System.Text;
using System.Text.Json;

namespace BBTech.Api;

/// <summary>Laptop status, QC approvals, Final QC and hardware change approvals. Every figure is counted from records.</summary>
public static partial class HubPages
{
    private static string WorkStatus(object code)
    {
        string c = code as string ?? "";
        string cls = c is "READY_FOR_SALE" ? "ok" : c is "HARDWARE_REWORK" or "QC_REWORK" or "FINAL_QC_REWORK" ? "bad"
                   : c is "CHANGE_AWAITING_APPROVAL" or "RECHECK_AFTER_CHANGE" or "HARDWARE_IN_PROGRESS" or "QC_IN_PROGRESS" ? "warn" : "";
        return "<span class=\"pill " + cls + "\" title=\"" + HubText.Raw(c) + "\">" + (cls == "" ? "" : HubIcons.Svg(cls, 13)) + E(LaptopWork.Label(c)) + "</span>";
    }

    private static string LaptopLink(Dictionary<string, object> r) =>
        "<a href=\"/dashboard/laptops/" + E(r["laptop_id"]) + "\">" + E((r["manufacturer"] + " " + r["model"]).Trim() is { Length: > 0 } n ? n : "Laptop") + "</a>";

    private static string Outcome(object outcome, object at, object by) =>
        outcome == null ? "<span class=\"muted\">—</span>" : Status(outcome) + " <span class=\"muted\">" + E(by) + " · " + E(at) + "</span>";

    private static string State(object code)
    {
        string c = code as string ?? "PENDING";
        string cls = c == "COMPLETED" ? "ok" : c == "FAILED" ? "bad" : c == "IN_PROGRESS" ? "warn" : "";
        return "<span class=\"pill " + cls + "\">" + (cls == "" ? "" : HubIcons.Svg(cls, 13)) + E(LaptopWork.StateLabel(c)) + "</span>";
    }

    private static string StateBy(object state, object by, object at) =>
        State(state) + (at == null ? "" : " <span class=\"muted\">" + E(by) + " · " + E(at) + "</span>");

    /// <summary>Laptops per department and state, from each laptop's latest inspection. Every figure opens its list.</summary>
    public static string DepartmentTable(Dictionary<string, long> counts)
    {
        var sb = new StringBuilder("<h3>Departments <span class=\"muted\">latest inspection of every laptop</span></h3><div class=\"tablewrap\"><table><tr><th scope=\"col\">Department</th>");
        foreach (var st in LaptopWork.DepartmentStates) sb.Append("<th scope=\"col\">").Append(E(st.Label)).Append("</th>");
        sb.Append("</tr>");
        foreach (string d in LaptopWork.DepartmentColumns)
        {
            sb.Append("<tr><th scope=\"row\">").Append(E(LaptopWork.DepartmentLabel(d))).Append("</th>");
            foreach (var st in LaptopWork.DepartmentStates)
                sb.Append("<td><a href=\"/dashboard/work?department=").Append(U(d)).Append("&amp;state=").Append(U(st.Code)).Append("\">")
                  .Append(counts.GetValueOrDefault(d + ":" + st.Code)).Append("</a></td>");
            sb.Append("</tr>");
        }
        return sb.Append("</table></div>").ToString();
    }

    /// <summary>The backlog on the Overview: how many laptops stand at each step, all time, each linked to its list.</summary>
    public static string WorkSummary(Dictionary<string, long> counts, Dictionary<string, long> departments = null)
    {
        var sb = new StringBuilder("<h3>Laptops by status <span class=\"muted\">all laptops, now</span></h3><div class=\"grid\">");
        foreach (var s in LaptopWork.Statuses.Where(s => s.Code != "RECEIVED"))
            sb.Append("<a class=\"fig\" href=\"/dashboard/work?status=").Append(U(s.Code)).Append("\" title=\"").Append(HubText.Raw(s.Meaning)).Append("\"><div class=\"n\">")
              .Append(counts.GetValueOrDefault(s.Code)).Append("</div><div class=\"l\">").Append(E(s.Label)).Append("</div></a>");
        sb.Append("</div>");
        if (departments != null) sb.Append(DepartmentTable(departments));
        return sb.Append("<p><a href=\"/dashboard/work\">Laptop status</a> · <a href=\"/dashboard/final-qc\">E-commerce Final QC</a> · <a href=\"/dashboard/changes\">Change approvals</a></p>").ToString();
    }

    public static string LaptopStatus(Dictionary<string, long> counts, List<Dictionary<string, object>> rows, string status, string search,
        Dictionary<string, long> departments = null, string department = "", string state = "", string pager = "")
    {
        var sb = new StringBuilder("<h2>Laptop status</h2>");
        sb.Append("<p class=\"muted\">Where every laptop stands, worked out from the inspections, QC decisions, Final QC checks and hardware changes the Hub holds. ")
          .Append("Nobody types a status. General Testing never counts. Each department is counted on its own, from the laptop's latest inspection: ")
          .Append("Hardware and Software by their saved inspection, QC by the decision of a QC approver, E-Commerce by the final check. Only work that was saved and synced is counted.</p>");
        sb.Append("<div class=\"grid\">");
        foreach (var s in LaptopWork.Statuses)
            sb.Append("<a class=\"fig\" href=\"/dashboard/work?status=").Append(U(s.Code)).Append("\" title=\"").Append(HubText.Raw(s.Meaning)).Append("\"><div class=\"n\">")
              .Append(counts.GetValueOrDefault(s.Code)).Append("</div><div class=\"l\">").Append(E(s.Label)).Append("</div></a>");
        sb.Append("</div>");
        sb.Append("<form method=\"get\" action=\"/dashboard/work\" class=\"row\"><label>Status <select name=\"status\"><option value=\"\">All</option>")
          .Append(string.Concat(LaptopWork.Statuses.Select(s => "<option value=\"" + E(s.Code) + "\"" + (s.Code == status ? " selected" : "") + ">" + E(s.Label) + "</option>")))
          .Append("</select></label> <label>Serial or model <input name=\"q\" value=\"").Append(HubText.Raw(search)).Append("\" maxlength=\"60\"></label> <button type=\"submit\">Show</button></form>");
        if (departments != null) sb.Append(DepartmentTable(departments));
        if (!string.IsNullOrEmpty(department) && !string.IsNullOrEmpty(state))
            sb.Append("<p>Showing: ").Append(E(LaptopWork.DepartmentLabel(department))).Append(' ').Append(State(state)).Append(" <a href=\"/dashboard/work\">Show all</a></p>");
        if (!string.IsNullOrEmpty(status)) sb.Append("<p>").Append(WorkStatus(status)).Append(' ').Append(E(LaptopWork.Statuses.FirstOrDefault(s => s.Code == status).Meaning)).Append("</p>");
        sb.Append(Table(rows, (k, r) => k switch
        {
            "laptop" => LaptopLink(r),
            "status" => WorkStatus(r[k]),
            "inspection_number" => E(r[k]),
            "hardware" => StateBy(r["hardware_state"], r["hardware_by"], r["hardware_at"]),
            "software" => StateBy(r["software_state"], r["software_by"], r["software_at"] ?? ((r["software_state"] as string) == "COMPLETED" ? r["qc_at"] : null)),
            "qc" => StateBy(r["qc_state"], r["qc_by"], r["qc_at"]) + (r["qc_authorized"] is false && (r["qc_outcome"] as string) == "PASSED" ? " <span class=\"bad\">not an approver</span>" : ""),
            "ecommerce" => StateBy(r["ecommerce_state"], r["ecommerce_by"], (r["ecommerce_state"] as string) == "PENDING" ? null : r["ecommerce_at"]),
            "final" => Outcome(r["final_outcome"], r["final_at"], r["final_by"]),
            _ => null,
        }, ("laptop", "Laptop"), ("serial_number", "Serial number"), ("inspection_number", "Inspection"), ("status", "Status"), ("since", "Since"), ("hardware", "Hardware"),
           ("software", "Software"), ("qc", "QC"), ("ecommerce", "E-Commerce"), ("final", "Final QC")));
        if (rows.Count == 0) sb.Append("<p class=\"muted\">No laptop matches.</p>");
        return sb.Append(pager).ToString();
    }

    /// <summary>The block added to a laptop's page: status, what may be done next, and the whole history.</summary>
    public static string LaptopWorkBlock(string csrf, Dictionary<string, object> state, List<Dictionary<string, object>> timeline, List<Dictionary<string, object>> changes,
        List<Dictionary<string, object>> employees, string viewerId, List<Dictionary<string, object>> inspections = null)
    {
        if (state == null) return "";
        string id = (string)state["laptop_id"], status = (string)state["status"];
        var sb = new StringBuilder("<h3>Status</h3><p>").Append(WorkStatus(status)).Append(' ').Append(E(LaptopWork.Statuses.FirstOrDefault(s => s.Code == status).Meaning)).Append("</p>");
        sb.Append("<h3>Inspection ").Append(E(state["inspection_number"])).Append(" <span class=\"pill ok\">Latest</span> ").Append(State(state["overall_state"])).Append("</h3>");
        if (state["inspection_started_at"] != null)
            sb.Append("<p class=\"muted\">Started ").Append(E(state["inspection_started_at"])).Append(" by ").Append(E(state["inspection_started_by"]))
              .Append((state["inspection_reason"] as string ?? "") == "" ? "" : " · " + E(state["inspection_reason"])).Append(". Records made before it belong to earlier inspections and are listed under History.</p>");
        sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Department</th><th scope=\"col\">State</th><th scope=\"col\">Record</th></tr>")
          .Append("<tr><th scope=\"row\">Hardware</th><td>").Append(State(state["hardware_state"])).Append("</td><td>").Append(Outcome(state["hardware_outcome"], state["hardware_at"], state["hardware_by"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Software</th><td>").Append(State(state["software_state"])).Append("</td><td>")
          .Append(state["software_at"] != null ? Outcome(state["software_result"], state["software_at"], state["software_by"])
                  : (state["software_state"] as string) == "COMPLETED" ? "<span class=\"muted\">confirmed by the QC PASS</span>" : "<span class=\"muted\">—</span>").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">QC</th><td>").Append(State(state["qc_state"])).Append("</td><td>").Append(Outcome(state["qc_outcome"], state["qc_at"], state["qc_by"]))
          .Append(state["qc_authorized"] is false && (state["qc_outcome"] as string) == "PASSED" ? " <span class=\"bad\">not a QC approver: does not count</span>" : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">E-Commerce</th><td>").Append(State(state["ecommerce_state"])).Append("</td><td>")
          .Append((state["ecommerce_state"] as string) == "PENDING" ? "<span class=\"muted\">—</span>" : Outcome(state["ecommerce_result"], state["ecommerce_at"], state["ecommerce_by"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Final QC (Hub)</th><td></td><td>").Append(Outcome(state["final_outcome"], state["final_at"], state["final_by"])).Append("</td></tr></table></div>");
        if (inspections != null && inspections.Count > 0)
        {
            sb.Append("<details><summary>All inspections of this laptop (").Append(inspections.Count + 1).Append(")</summary>");
            sb.Append(Table(inspections, (k, r) => null, ("session_number", "Inspection"), ("started_at", "Started"), ("started_by", "By"), ("department", "Department"), ("reason", "Reason"), ("session_id", "Inspection ID")));
            sb.Append("<p class=\"muted\">Inspection 1 has no start record: it began with the laptop's first result. Earlier inspections and all their records are kept unchanged.</p></details>");
        }
        if (status is "READY_FOR_FINAL_QC" or "FINAL_QC_REWORK")
            sb.Append("<p><a class=\"btn\" href=\"/dashboard/laptops/").Append(E(id)).Append("/final-qc\">Record Final QC</a></p>");

        sb.Append("<h3>Hardware changes that need approval</h3>");
        sb.Append(ChangeTable(changes, csrf, viewerId, "/dashboard/laptops/" + id));
        sb.Append("<details><summary>Record a hardware change</summary><p class=\"muted\">Record a part that was replaced, added or removed. A second administrator must approve it; you cannot approve a change you recorded. ")
          .Append("An approved change means the QC decision and Final QC made before it no longer count.</p>")
          .Append(Form("/dashboard/laptops/" + U(id) + "/changes", csrf,
              Select("component", "Part", LaptopWork.Components) +
              Field("description", "What changed", "", "required minlength=\"3\" maxlength=\"500\"") +
              Field("reason", "Reason", "", "required minlength=\"3\" maxlength=\"500\"") +
              Optional("old_part", "Old part (model, serial)", "", "maxlength=\"200\"") + Optional("new_part", "New part (model, serial)", "", "maxlength=\"200\"") +
              EmployeeSelect("performed_by", "Changed by", employees, true), "Record change", "block"))
          .Append("</details>");

        sb.Append("<h3>History</h3>");
        sb.Append(Table(timeline, (k, r) => k switch
        {
            "what" => r["link"] is string link ? "<a href=\"" + E(link) + "\">" + E(r[k]) + "</a>" : E(r[k]),
            "result" => Status(r[k]),
            "detail" => E(HubText.Plain(r[k] as string ?? "")),
            _ => null,
        }, ("at", "When"), ("what", "What"), ("result", "Result"), ("who", "By"), ("detail", "Details")));
        return sb.ToString();
    }

    private static string EmployeeSelect(string name, string label, List<Dictionary<string, object>> employees, bool optional) =>
        "<label><span class=\"lt\">" + E(label) + (optional ? " <span class=\"opt\">(optional)</span>" : " <span class=\"req\" aria-hidden=\"true\">*</span>") + "</span> <select name=\"" + E(name) + "\"" + (optional ? "" : " required") + ">" +
        "<option value=\"\">" + (optional ? "Not stated" : "Choose…") + "</option>" +
        string.Concat(employees.Select(e => "<option value=\"" + E(e["user_id"]) + "\">" + E(e["name"]) + " (" + E(e["employee_number"]) + ")</option>")) + "</select></label> ";

    private static string ChangeTable(List<Dictionary<string, object>> changes, string csrf, string viewerId, string back)
    {
        if (changes.Count == 0) return "<p class=\"muted\">None.</p>";
        return Table(changes, (k, r) => k switch
        {
            "laptop" => LaptopLink(r) + " <span class=\"muted\">" + E(r["serial_number"]) + "</span>",
            "change" => "<strong>" + E(r["component"]) + "</strong>: " + E(r["description"]) + "<br><span class=\"muted\">Reason: " + E(r["reason"]) +
                        (string.IsNullOrEmpty(r["old_part"] as string) ? "" : " · old: " + E(r["old_part"])) + (string.IsNullOrEmpty(r["new_part"] as string) ? "" : " · new: " + E(r["new_part"])) +
                        (string.IsNullOrEmpty(r["performed_by_name"] as string) ? "" : " · changed by " + E(r["performed_by_name"])) + "</span>",
            "status" => Status(r[k]) + " <span class=\"muted\">" + E(r["approvals"]) + " of " + E(r["required_approvals"]) + " approvals" + (r["decided_by"] == null ? "" : " · " + E(r["decided_by"])) + "</span>",
            "actions" => (string)r["status"] != "PENDING" ? ""
                : string.Equals((string)r["recorded_by"], viewerId, StringComparison.OrdinalIgnoreCase) ? "<span class=\"muted\">You recorded this. Another administrator must decide.</span>"
                : Form("/dashboard/changes/" + U((string)r["change_id"]) + "/decide", csrf,
                      "<input type=\"hidden\" name=\"back\" value=\"" + E(back) + "\"><input type=\"hidden\" name=\"decision\" value=\"approve\">" + Optional("note", "Note", "", "maxlength=\"500\""), "Approve", "",
                      "Approve this hardware change? QC and Final QC made before it will no longer count.") +
                  Form("/dashboard/changes/" + U((string)r["change_id"]) + "/decide", csrf,
                      "<input type=\"hidden\" name=\"back\" value=\"" + E(back) + "\"><input type=\"hidden\" name=\"decision\" value=\"reject\">" + Field("note", "Why rejected", "", "required minlength=\"3\" maxlength=\"500\""), "Reject", "danger"),
            _ => null,
        }, ("recorded_at", "Recorded"), ("laptop", "Laptop"), ("change", "Change"), ("recorded_by_name", "Recorded by"), ("status", "Status"), ("actions", ""));
    }

    public static string ChangeApprovals(string csrf, string message, bool good, List<Dictionary<string, object>> pending, List<Dictionary<string, object>> all, int required, bool mayManage, string viewerId)
    {
        var sb = new StringBuilder("<h2>Hardware change approvals</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">A replaced, added or removed part is recorded on the laptop's page and must be approved by a second person: the administrator who recorded it can never approve it. ")
          .Append("\"Mark as reviewed\" in Hardware history is only a note that someone looked; it is not an approval.</p>");
        sb.Append("<p>Approvals needed for each new change: <strong>").Append(required).Append("</strong></p>");
        if (mayManage) sb.Append(Form("/dashboard/changes/required", csrf, Select("required", "Approvals needed", new[] { "1", "2", "3" }, required.ToString()), "Save"));
        sb.Append("<h3>Waiting for a decision</h3>").Append(ChangeTable(pending, csrf, viewerId, "/dashboard/changes"));
        sb.Append("<h3>All recorded changes</h3>").Append(ChangeTable(all, csrf, viewerId, "/dashboard/changes"));
        return sb.ToString();
    }

    public static string QcApprovals(string csrf, string message, bool good, List<Dictionary<string, object>> employees, HashSet<string> effective, bool anyMarked,
        List<Dictionary<string, object>> decisions)
    {
        var sb = new StringBuilder("<h2>QC approvals</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">Who may record a Departmental QC PASS, and every QC decision received. ");
        sb.Append(anyMarked ? "Only the employees marked below may pass QC." : "Nobody is marked yet, so the employees registered in a QC department are the approvers.");
        sb.Append(" USBs receive the list at their next sync. The name is chosen on the USB and is not verified by a password or PIN.</p>");
        sb.Append(Table(employees, (k, r) => k switch
        {
            "approver" => effective.Contains((string)r["user_id"]) ? Status("ACTIVE").Replace(">Active<", ">May pass QC<") : "<span class=\"muted\">No</span>",
            "actions" => Form("/dashboard/qc-approvals/" + U((string)r["user_id"]), csrf, "<input type=\"hidden\" name=\"approver\" value=\"" + ((bool)r["qc_approver"] ? "false" : "true") + "\">",
                (bool)r["qc_approver"] ? "Remove mark" : "Mark as QC approver", "", (bool)r["qc_approver"] ? "Remove " + r["name"] + " from the QC approvers?" : null),
            _ => null,
        }, ("employee_number", "Employee ID"), ("name", "Name"), ("departments", "Departments"), ("approver", "QC PASS"), ("actions", "")));
        sb.Append("<h3>QC decisions received</h3>");
        sb.Append(Table(decisions, (k, r) => k switch
        {
            "laptop" => r["laptop_id"] == null ? E(r["manufacturer"] + " " + r["model"]) : LaptopLink(r),
            "outcome" => "<a href=\"/dashboard/inspections/" + E(r["inspection_id"]) + "\">" + Status((string)r[k] == "PASSED" ? "PASS" : (string)r[k] == "FAILED" ? "FAIL" : r[k]) + "</a>",
            "authorized" => (string)r["outcome"] != "PASSED" ? "" : r["qc_authorized"] is bool a ? (a ? "Approver" : "<span class=\"bad\">Not an approver: review this laptop</span>") : "<span class=\"muted\">Not judged (before 2.4.0)</span>",
            "operator_name" => E(r[k]) + ((bool)r["department_mismatch"] ? " <span class=\"warn\">other department</span>" : ""),
            _ => null,
        }, ("completed_at", "When"), ("laptop", "Laptop"), ("serial_number", "Serial number"), ("outcome", "Decision"), ("operator_name", "By"), ("authorized", "Authority"), ("usb_registration_id", "USB")));
        return sb.ToString();
    }

    public static string FinalQcQueue(string message, bool good, List<Dictionary<string, object>> waiting, List<Dictionary<string, object>> rework, List<Dictionary<string, object>> history)
    {
        var sb = new StringBuilder("<h2>E-commerce Final QC</h2>").Append(Notice(message, good));
        sb.Append("<p class=\"muted\">The last check before a laptop is sold: eight items, separate from Departmental QC and done by a different employee. ")
          .Append("A failed check sends the laptop to rework and a new Final QC is needed afterwards.</p>");
        (string, string)[] cols = { ("laptop", "Laptop"), ("serial_number", "Serial number"), ("qc", "Departmental QC"), ("final", "Latest Final QC"), ("actions", "") };
        string Cell(string k, Dictionary<string, object> r) => k switch
        {
            "laptop" => LaptopLink(r),
            "qc" => Outcome(r["qc_outcome"], r["qc_at"], r["qc_by"]),
            "final" => Outcome(r["final_outcome"], r["final_at"], r["final_by"]),
            "actions" => "<a class=\"btn\" href=\"/dashboard/laptops/" + E(r["laptop_id"]) + "/final-qc\">Record Final QC</a>",
            _ => null,
        };
        sb.Append("<h3>Waiting for Final QC (").Append(waiting.Count).Append(")</h3>").Append(waiting.Count == 0 ? "<p class=\"muted\">None.</p>" : Table(waiting, Cell, cols));
        sb.Append("<h3>Failed Final QC, in rework (").Append(rework.Count).Append(")</h3>").Append(rework.Count == 0 ? "<p class=\"muted\">None.</p>" : Table(rework, Cell, cols));
        sb.Append("<h3>Final QC checks recorded</h3>").Append(FinalQcTable(history));
        return sb.ToString();
    }

    private static string FinalQcTable(List<Dictionary<string, object>> history) =>
        history.Count == 0 ? "<p class=\"muted\">None yet.</p>" : Table(history, (k, r) => k switch
        {
            "laptop" => LaptopLink(r) + " <span class=\"muted\">" + E(r["serial_number"]) + "</span>",
            "outcome" => Status(r[k]),
            "items" => FinalItemsText(r["checklist"] as string),
            _ => null,
        }, ("performed_at", "When"), ("laptop", "Laptop"), ("outcome", "Result"), ("employee_name", "Checked by"), ("qc_employee_name", "Departmental QC by"), ("items", "Failed items"),
           ("order_reference", "Order"), ("notes", "Notes"), ("recorded_by_name", "Entered by"));

    private static string FinalItemsText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? "[]");
            return string.Join("; ", doc.RootElement.EnumerateArray().Where(i => i.GetProperty("result").GetString() == "FAIL")
                .Select(i => E(i.GetProperty("label").GetString()) + ": " + E(i.GetProperty("note").GetString())));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return ""; }
    }

    public static string FinalQcForm(string csrf, string message, bool good, Dictionary<string, object> state, List<Dictionary<string, object>> employees, List<Dictionary<string, object>> history)
    {
        string id = (string)state["laptop_id"], status = (string)state["status"];
        var sb = new StringBuilder("<h2>Final QC: ").Append(E(state["manufacturer"] + " " + state["model"])).Append("</h2>").Append(Notice(message, good));
        sb.Append("<p><a href=\"/dashboard/laptops/").Append(E(id)).Append("\">← Laptop</a> · Serial ").Append(E(state["serial_number"])).Append(" · ").Append(WorkStatus(status)).Append("</p>");
        sb.Append("<p>Departmental QC: ").Append(Outcome(state["qc_outcome"], state["qc_at"], state["qc_by"])).Append("</p>");
        if (status is not ("READY_FOR_FINAL_QC" or "FINAL_QC_REWORK"))
            sb.Append("<p class=\"warn notice\" role=\"status\"><span>Final QC cannot be recorded now: ").Append(E(LaptopWork.Statuses.FirstOrDefault(s => s.Code == status).Meaning)).Append("</span></p>");
        else
        {
            var inner = new StringBuilder(EmployeeSelect("employee", "Final QC done by", employees.Where(e => !string.Equals((string)e["user_id"], state["qc_by_ref"] as string, StringComparison.OrdinalIgnoreCase)).ToList(), false));
            inner.Append("<p class=\"muted\">The employee who made the Departmental QC decision (").Append(E(state["qc_by"])).Append(") cannot do the Final QC and is not offered.</p>");
            foreach (var item in LaptopWork.FinalItems)
            {
                inner.Append("<fieldset><legend>").Append(E(item.Label)).Append(" <span class=\"req\" aria-hidden=\"true\">*</span></legend>");
                foreach (var (v, text) in new[] { ("PASS", "Pass"), ("FAIL", "Fail") }.Concat(item.MayBeNotApplicable ? new[] { ("NA", "Not applicable") } : Array.Empty<(string, string)>()))
                    inner.Append("<label><input type=\"radio\" name=\"r_").Append(E(item.Id)).Append("\" value=\"").Append(v).Append("\" required> ").Append(text).Append("</label> ");
                inner.Append("<label><span class=\"lt\">Note <span class=\"opt\">(needed when it fails)</span></span> <input name=\"n_").Append(E(item.Id)).Append("\" maxlength=\"300\"></label></fieldset>");
            }
            inner.Append(Optional("order", "Order reference", "", "maxlength=\"100\"")).Append(Optional("notes", "Notes", "", "maxlength=\"1000\""));
            sb.Append(Form("/dashboard/laptops/" + U(id) + "/final-qc", csrf, inner.ToString(), "Record Final QC", "block",
                "Record this Final QC? It cannot be changed afterwards. The result is PASS only when no item failed."));
        }
        sb.Append("<h3>Earlier Final QC checks of this laptop</h3>").Append(FinalQcTable(history));
        return sb.ToString();
    }
}
