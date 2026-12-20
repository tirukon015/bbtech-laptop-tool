using BBTech.Core.Records;
using System.Text.Json;
using BBTech.Core.Testing;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// One status per laptop, derived from the records the Hub holds (view laptop_work_status), and the three
/// decisions people record here: who may pass Departmental QC, the Final QC before sale, and hardware changes
/// that need a second person. Nothing here trusts a status claimed by a USB.
/// </summary>
public static class LaptopWork
{
    /// <summary>Every status the view can give, in the order work moves.</summary>
    public static readonly (string Code, string Label, string Meaning)[] Statuses =
    {
        ("RECEIVED", "Received", "Seen by a USB; no departmental work recorded yet."),
        ("HARDWARE_IN_PROGRESS", "Hardware in progress", "A Hardware inspection was saved with tests still missing."),
        ("HARDWARE_REWORK", "Hardware rework", "The latest Hardware inspection failed."),
        ("READY_FOR_SOFTWARE_AND_QC", "Waiting for Software and QC", "Hardware passed; no QC decision yet."),
        ("QC_IN_PROGRESS", "QC in progress", "A Software/QC inspection was saved without a clear decision."),
        ("QC_REWORK", "QC rework", "The latest QC decision is FAIL."),
        ("READY_FOR_FINAL_QC", "Waiting for Final QC", "Departmental QC passed; E-commerce has not done the Final QC."),
        ("FINAL_QC_REWORK", "Final QC rework", "The latest Final QC failed. After rework a new Final QC is needed."),
        ("RECHECK_AFTER_CHANGE", "Recheck after hardware change", "A hardware change was approved after the QC decision, so that decision no longer counts."),
        ("CHANGE_AWAITING_APPROVAL", "Hardware change awaiting approval", "A recorded hardware change has not been approved by a second person."),
        ("READY_FOR_SALE", "Ready for sale", "Final QC passed and nothing changed since."),
    };

    public static string Label(string code) => Statuses.FirstOrDefault(s => s.Code == code).Label ?? HubText.Plain(code);

    public static async Task<Dictionary<string, long>> CountsAsync(NpgsqlConnection conn)
    {
        var counts = Statuses.ToDictionary(s => s.Code, _ => 0L);
        foreach (var r in await Sql.RowsAsync(conn, null, "SELECT status, count(*) AS n FROM laptop_work_status GROUP BY status"))
            counts[(string)r["status"]] = (long)r["n"];
        return counts;
    }

    // ------------------------------------------------------------------ departments and inspections (2.4.2)

    public static readonly string[] DepartmentColumns = { "hardware", "software", "qc", "ecommerce", "overall" };
    public static readonly (string Code, string Label)[] DepartmentStates =
        { ("PENDING", "Pending"), ("IN_PROGRESS", "In progress"), ("COMPLETED", "Completed"), ("FAILED", "Failed: rework") };
    public static string DepartmentLabel(string column) => column switch
    { "hardware" => "Hardware", "software" => "Software", "qc" => "QC", "ecommerce" => "E-Commerce", _ => "All departments" };
    public static string StateLabel(string code) => DepartmentStates.FirstOrDefault(s => s.Code == code).Label ?? HubText.Plain(code);

    /// <summary>How many laptops stand in each state, per department, counted from each laptop's latest inspection. Key: "hardware:COMPLETED".</summary>
    public static async Task<Dictionary<string, long>> DepartmentCountsAsync(NpgsqlConnection conn)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string d in DepartmentColumns) foreach (var s in DepartmentStates) counts[d + ":" + s.Code] = 0;
        foreach (var r in await Sql.RowsAsync(conn, null,
            @"SELECT hardware_state, software_state, qc_state, ecommerce_state, overall_state, count(*) AS n FROM laptop_work_status
              GROUP BY hardware_state, software_state, qc_state, ecommerce_state, overall_state"))
            foreach (string d in DepartmentColumns)
            {
                string key = d + ":" + (string)r[d + "_state"];
                counts[key] = counts.GetValueOrDefault(key) + (long)r["n"];
            }
        return counts;
    }

    /// <summary>The inspections of one laptop, newest first: the first one has no start record; each "Save as new inspection" starts another.</summary>
    public static async Task<List<Dictionary<string, object>>> InspectionSessionsAsync(NpgsqlConnection conn, Guid laptopId)
    {
        var list = await Sql.RowsAsync(conn, null,
            @"SELECT session_id, previous_session_id, session_number, occurred_at AS started_at, employee_name AS started_by, department, note AS reason
              FROM laptop_work_events WHERE laptop_id = @l AND type = 'NEW_INSPECTION' ORDER BY occurred_at DESC", ("l", laptopId));
        return list;
    }

    private static readonly string[] WorkEventTypes = { "NEW_INSPECTION", "SOFTWARE_SAVED", "DELIVERY_CHECK", WorkEvent.Transfer, WorkEvent.IssueReport };

    /// <summary>
    /// A USB reports a new inspection, a saved Software inspection or a delivery check. Stored once per event id;
    /// reporting it again changes nothing. Nothing is ever updated or removed: earlier inspections and their records stay.
    /// </summary>
    public static async Task<ApiReply> RecordWorkEventAsync(NpgsqlConnection conn, UsbRow usb, Dictionary<string, object> body)
    {
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        string S(string k, int max) { string v = (body?.GetValueOrDefault(k) as string ?? "").Trim(); return v.Length > max ? v.Substring(0, max) : v; }
        if (!Guid.TryParse(S("event_id", 40), out var eventId)) return ApiReply.Error(400, "INVALID_EVENT_ID", "event_id must be a UUID.");
        string type = S("type", 30).ToUpperInvariant();
        if (!WorkEventTypes.Contains(type)) return ApiReply.Error(400, "INVALID_TYPE", "Unknown event type.");
        string key = S("identity_key", 200), method = S("identity_method", 40);
        if (key.Length < 5 || method.Length == 0 || method == LaptopIdentityMethod.Unverified)
            return ApiReply.Error(422, "IDENTITY_REQUIRED", "The laptop has no verified identity, so the event cannot be attached to a laptop.");
        if (!RecordTime.TryParse(S("occurred_at", 40), out DateTime at)) return ApiReply.Error(400, "INVALID_TIME", "occurred_at must be a UTC time.");
        if (at > DateTime.UtcNow.AddDays(1)) return ApiReply.Error(422, "TIME_IN_FUTURE", "occurred_at is in the future.");
        string result = S("result", 20).ToUpperInvariant();
        string toDepartment = S("to_department", 80), fromDepartment = S("from_department", 80), direction = S("direction", 20).ToUpperInvariant();
        if (type == "NEW_INSPECTION") result = "";
        else if (type == WorkEvent.Transfer)
        {
            // 2.11: a handover between departments. It has no result; where it goes and where it came from are required.
            result = "";
            if (toDepartment.Length == 0 || fromDepartment.Length == 0) return ApiReply.Error(400, "DEPARTMENT_REQUIRED", "A handover needs the sending and the receiving department.");
            if (direction is not ("FORWARD" or "BACKWARD" or "TRANSFER")) return ApiReply.Error(400, "INVALID_DIRECTION", "direction must be FORWARD, BACKWARD or TRANSFER.");
            if (direction == "BACKWARD" && S("note", 500).Length == 0) return ApiReply.Error(400, "REASON_REQUIRED", "A return needs its reason.");
        }
        else if (type == WorkEvent.IssueReport)
        {
            // 2.11: an issue a tester reported. The result is the test's result at that moment, when there was one.
            if (result is not ("PASS" or "FAIL" or "")) result = "";
            if (S("note", 500).Length == 0) return ApiReply.Error(400, "DESCRIPTION_REQUIRED", "An issue report needs its description.");
        }
        else if (result is not ("PASS" or "FAIL" or "INCOMPLETE")) return ApiReply.Error(400, "INVALID_RESULT", "result must be PASS, FAIL or INCOMPLETE.");
        string session = S("session_id", 80);
        if (type == "NEW_INSPECTION" && session.Length == 0) return ApiReply.Error(400, "SESSION_REQUIRED", "A new inspection needs its id.");
        int number = body?.GetValueOrDefault("session_number") is long n && n is >= 1 and <= 100000 ? (int)n : 1;

        await using var tx = await conn.BeginTransactionAsync();
        var laptopId = (Guid)await Sql.ScalarAsync(conn, tx,
            @"INSERT INTO laptops (laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at)
              VALUES (@id, @k, @m, @mf, @mo, @sn, @t, @t)
              ON CONFLICT (identity_key) DO UPDATE SET last_seen_at = GREATEST(laptops.last_seen_at, EXCLUDED.last_seen_at)
              RETURNING laptop_id",
            ("id", Guid.NewGuid()), ("k", key), ("m", method), ("mf", S("manufacturer", 120)), ("mo", S("model", 200)), ("sn", S("serial_number", 80)), ("t", at));
        int added = await Sql.ExecAsync(conn, tx,
            @"INSERT INTO laptop_work_events (event_id, laptop_id, type, session_id, previous_session_id, session_number, occurred_at, result,
                                              employee_ref, employee_name, department, note, registration_id,
                                              from_department, to_department, direction, to_person, section)
              VALUES (@e, @l, @ty, @s, @p, @n, @at, @r, @er, @en, @d, @no, @reg, @fd, @td, @dir, @tp, @sec) ON CONFLICT (event_id) DO NOTHING",
            ("e", eventId), ("l", laptopId), ("ty", type), ("s", session), ("p", S("previous_session_id", 80)), ("n", number), ("at", at), ("r", result),
            ("er", S("employee_ref", 80)), ("en", S("employee_name", 120)), ("d", S("department", 80)), ("no", S("note", 500)), ("reg", usb.RegistrationId),
            ("fd", type == WorkEvent.Transfer ? fromDepartment : ""), ("td", type == WorkEvent.Transfer ? toDepartment : ""), ("dir", type == WorkEvent.Transfer ? direction : ""),
            ("tp", type == WorkEvent.Transfer ? S("to_person", 120) : ""), ("sec", S("section", 120)));
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["event_id"] = eventId.ToString(), ["stored"] = added > 0, ["laptop_id"] = laptopId.ToString() });
    }

    /// <summary>What the Hub knows about one laptop, for the USB working on it: the department states and the Final QC entered in the Hub.</summary>
    public static async Task<ApiReply> StatusForUsbAsync(NpgsqlConnection conn, UsbRow usb, string identityKey)
    {
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        var id = await Sql.ScalarAsync(conn, null, "SELECT laptop_id FROM laptops WHERE identity_key = @k", ("k", (identityKey ?? "").Trim()));
        if (id == null) return ApiReply.Error(404, "LAPTOP_UNKNOWN", "The Hub has no record of this laptop yet.");
        var st = await StateAsync(conn, (Guid)id);
        string At(string k) => st[k] as string ?? "";   // times are already written as UTC text
        return ApiReply.Ok(new Dictionary<string, object>
        {
            ["status"] = st["status"], ["inspection_number"] = Convert.ToInt64(st["inspection_number"]), ["inspection_session_id"] = st["inspection_session_id"],
            ["hardware_state"] = st["hardware_state"], ["software_state"] = st["software_state"], ["qc_state"] = st["qc_state"],
            ["ecommerce_state"] = st["ecommerce_state"], ["overall_state"] = st["overall_state"],
            ["final_qc_outcome"] = st["final_outcome"] as string ?? "", ["final_qc_at"] = At("final_at"), ["final_qc_by"] = st["final_by"] as string ?? "",
        });
    }

    /// <summary>One page of laptops (2.10.0: 100 on the status page instead of 500 at once); each row carries the total in "total".</summary>
    public static Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn, string status, string search, string department = "", string state = "", int limit = 500, int offset = 0) =>
        Sql.RowsAsync(conn, null,
            @"SELECT laptop_id, manufacturer, model, serial_number, status, hardware_outcome, hardware_at, hardware_by, qc_outcome, qc_at, qc_by, qc_authorized,
                     final_outcome, final_at, final_by, changes_pending, last_seen_at, inspection_number,
                     hardware_state, software_state, qc_state, ecommerce_state, overall_state, software_at, software_by, ecommerce_at, ecommerce_by, ecommerce_result,
                     greatest(hardware_at, qc_at, final_at, last_change_at, first_seen_at) AS since, count(*) OVER () AS total
              FROM laptop_work_status
              WHERE (@s = '' OR status = @s) AND (@q = '' OR upper(serial_number) LIKE '%' || upper(@q) || '%' OR upper(model) LIKE '%' || upper(@q) || '%')
                AND (@st = '' OR CASE @d WHEN 'hardware' THEN hardware_state WHEN 'software' THEN software_state WHEN 'qc' THEN qc_state
                                         WHEN 'ecommerce' THEN ecommerce_state WHEN 'overall' THEN overall_state ELSE '' END = @st)
              ORDER BY since NULLS LAST, laptop_id LIMIT @lim OFFSET @off", ("s", status ?? ""), ("q", (search ?? "").Trim()), ("lim", limit), ("off", offset),
            ("d", DepartmentColumns.Contains(department) ? department : ""), ("st", DepartmentColumns.Contains(department) && DepartmentStates.Any(x => x.Code == state) ? state : ""));

    public static async Task<Dictionary<string, object>> StateAsync(NpgsqlConnection conn, Guid laptopId, NpgsqlTransaction tx = null) =>
        (await Sql.RowsAsync(conn, tx, "SELECT * FROM laptop_work_status WHERE laptop_id = @l", ("l", laptopId))).FirstOrDefault();

    /// <summary>Everything that happened to one laptop, newest first: inspections, QC decisions, Final QC, changes, approvals, ITMS sendings.</summary>
    public static Task<List<Dictionary<string, object>>> TimelineAsync(NpgsqlConnection conn, Guid laptopId) =>
        Sql.RowsAsync(conn, null,
            @"SELECT * FROM (
                SELECT i.completed_at AS at,
                       CASE WHEN i.work_category = 'GENERAL' THEN 'General Testing' WHEN i.mode = 'HARDWARE' THEN 'Hardware inspection'
                            WHEN i.mode = 'SOFTWARE_QC' THEN 'Software / QC decision' ELSE 'Checklist' END AS what,
                       i.outcome AS result, i.operator_name AS who, i.department AS detail, '/dashboard/inspections/' || i.inspection_id AS link
                FROM inspections i WHERE i.laptop_id = @l AND i.is_latest
                UNION ALL
                SELECT f.performed_at, 'Final QC', f.outcome, f.employee_name, CASE WHEN f.notes = '' THEN 'entered by ' || f.recorded_by_name ELSE f.notes || ' (entered by ' || f.recorded_by_name || ')' END, NULL
                FROM final_qc_checks f WHERE f.laptop_id = @l
                UNION ALL
                SELECT m.recorded_at, 'Hardware change recorded', m.status, m.recorded_by_name, m.component || ': ' || m.description || ' (' || m.reason || ')', NULL
                FROM material_changes m WHERE m.laptop_id = @l
                UNION ALL
                SELECT a.decided_at, 'Hardware change ' || CASE a.decision WHEN 'APPROVE' THEN 'approved' ELSE 'rejected' END, a.decision, a.approver_name, m.component || CASE WHEN a.note = '' THEN '' ELSE ': ' || a.note END, NULL
                FROM material_change_approvals a JOIN material_changes m ON m.change_id = a.change_id WHERE m.laptop_id = @l
                UNION ALL
                SELECT e.occurred_at,
                       CASE e.type WHEN 'NEW_INSPECTION' THEN 'New inspection started (inspection ' || e.session_number || ')'
                                   WHEN 'SOFTWARE_SAVED' THEN 'Software inspection saved'
                                   WHEN 'TRANSFER' THEN CASE e.direction WHEN 'BACKWARD' THEN 'Returned: ' ELSE 'Handed over: ' END || e.from_department || ' → ' || e.to_department
                                                        || CASE WHEN e.to_person = '' THEN '' ELSE ' (' || e.to_person || ')' END
                                   WHEN 'ISSUE_REPORT' THEN 'Issue reported' || CASE WHEN e.section = '' THEN '' ELSE ': ' || e.section END || ' (' || e.department || ')'
                                   ELSE 'E-Commerce delivery check' END,
                       CASE e.type WHEN 'NEW_INSPECTION' THEN 'STARTED' WHEN 'TRANSFER' THEN CASE e.direction WHEN 'BACKWARD' THEN 'RETURNED' ELSE 'HANDED OVER' END
                                   WHEN 'ISSUE_REPORT' THEN 'REPORTED' ELSE e.result END, e.employee_name,
                       CASE WHEN e.type = 'TRANSFER' AND e.section <> '' THEN '[' || e.section || '] ' ELSE '' END ||
                       CASE WHEN e.note = '' THEN 'USB ' || e.registration_id ELSE e.note || ' (USB ' || e.registration_id || ')' END, NULL
                FROM laptop_work_events e WHERE e.laptop_id = @l
                UNION ALL
                SELECT s.last_reported_at, 'Sent to ITMS by USB ' || s.registration_id, s.outcome, '', s.error_category, NULL
                FROM itms_submissions s JOIN laptops l ON l.laptop_id = @l AND l.serial_number <> '' AND upper(s.serial_number) = upper(l.serial_number)
              ) t ORDER BY at DESC LIMIT 300", ("l", laptopId));

    // ------------------------------------------------------------------ QC approvers

    /// <summary>
    /// May this employee record a Departmental QC PASS? Yes when marked as QC approver; while nobody at all is
    /// marked, yes when registered in a department whose work is QC.
    /// </summary>
    public static async Task<bool> IsQcApproverAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string employeeRef)
    {
        if (string.IsNullOrWhiteSpace(employeeRef)) return false;
        return (bool)await Sql.ScalarAsync(conn, tx,
            @"SELECT EXISTS (SELECT 1 FROM users u WHERE u.user_id = @u AND u.active AND u.deleted_at IS NULL AND (
                         u.qc_approver
                      OR (NOT EXISTS (SELECT 1 FROM users x WHERE x.qc_approver AND x.active AND x.deleted_at IS NULL)
                          AND EXISTS (SELECT 1 FROM user_departments ud JOIN departments d ON d.code = ud.department_code
                                      WHERE ud.user_id = u.user_id AND d.active AND d.workflow = 'QC'))))", ("u", employeeRef));
    }

    /// <summary>The permanent references of everyone who may pass Departmental QC now (sent to USBs with the heartbeat).</summary>
    public static async Task<List<string>> QcApproverRefsAsync(NpgsqlConnection conn) =>
        (await Sql.RowsAsync(conn, null,
            @"SELECT u.user_id FROM users u WHERE u.active AND u.deleted_at IS NULL AND u.employee_kind = 'EMPLOYEE' AND (
                     u.qc_approver
                  OR (NOT EXISTS (SELECT 1 FROM users x WHERE x.qc_approver AND x.active AND x.deleted_at IS NULL)
                      AND EXISTS (SELECT 1 FROM user_departments ud JOIN departments d ON d.code = ud.department_code
                                  WHERE ud.user_id = u.user_id AND d.active AND d.workflow = 'QC')))
              ORDER BY u.user_id")).Select(r => (string)r["user_id"]).ToList();

    public static async Task<ApiReply> SetQcApproverAsync(NpgsqlConnection conn, string userId, bool approver, ServerUser by)
    {
        var name = await Sql.ScalarAsync(conn, null, "SELECT name FROM users WHERE user_id = @u AND deleted_at IS NULL AND employee_kind = 'EMPLOYEE'", ("u", userId)) as string;
        if (name == null) return ApiReply.Error(404, "NOT_FOUND", "This employee is not registered.");
        await using var tx = await conn.BeginTransactionAsync();
        int n = await Sql.ExecAsync(conn, tx, "UPDATE users SET qc_approver = @a WHERE user_id = @u AND qc_approver <> @a", ("a", approver), ("u", userId));
        if (n > 0) await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, approver ? "QC_APPROVER_GRANTED" : "QC_APPROVER_WITHDRAWN", "employee:" + userId, (!approver).ToString(), approver.ToString(), name, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new());
    }

    public static Task<List<Dictionary<string, object>>> QcDecisionsAsync(NpgsqlConnection conn, bool onlyUnauthorized) =>
        Sql.RowsAsync(conn, null,
            @"SELECT i.inspection_id, i.completed_at, i.outcome, i.operator_name, i.operator_employee_id, i.department, i.performer_department, i.department_mismatch,
                     i.qc_authorized, i.manufacturer, i.model, i.serial_number, i.laptop_id, i.usb_registration_id
              FROM inspections i
              WHERE i.is_latest AND i.mode = 'SOFTWARE_QC' AND i.work_category <> 'GENERAL' AND (NOT @only OR (i.outcome = 'PASSED' AND i.qc_authorized = false))
              ORDER BY i.completed_at DESC LIMIT 300", ("only", onlyUnauthorized));

    // ------------------------------------------------------------------ Final QC

    /// <summary>The eight Final QC items, the same as the desktop's final check before delivery (1.5.0).</summary>
    public static readonly (string Id, string Label, bool MayBeNotApplicable)[] FinalItems =
    {
        (nameof(HardwareTest.DeliveryPhysical), "Physical condition", false),
        (nameof(HardwareTest.DeliveryDisplay), "Display", false),
        (nameof(HardwareTest.DeliveryKeyboard), "Keyboard and touchpad", false),
        (nameof(HardwareTest.DeliveryCharger), "Charger", false),
        (nameof(HardwareTest.DeliveryAccessories), "Accessories", false),
        (nameof(HardwareTest.DeliveryWindows), "Windows", false),
        (nameof(HardwareTest.DeliverySoftware), "Software", false),
        (nameof(HardwareTest.DeliveryCustomerConfig), "Customer setup", true),
    };

    public static Task<List<Dictionary<string, object>>> FinalQcHistoryAsync(NpgsqlConnection conn, Guid? laptopId) =>
        Sql.RowsAsync(conn, null,
            @"SELECT f.final_qc_id, f.laptop_id, f.performed_at, f.outcome, f.employee_name, f.qc_employee_name, f.order_reference, f.notes, f.recorded_by_name, f.checklist::text AS checklist,
                     l.manufacturer, l.model, l.serial_number
              FROM final_qc_checks f JOIN laptops l ON l.laptop_id = f.laptop_id
              WHERE (@l::uuid IS NULL OR f.laptop_id = @l) ORDER BY f.performed_at DESC LIMIT 300", ("l", laptopId.HasValue ? laptopId.Value : DBNull.Value));

    /// <summary>
    /// Records a Final QC. The outcome is worked out here, never typed: any failed item makes it FAIL. Refused
    /// unless Departmental QC passed and still counts, and unless the employee is someone other than the one who
    /// made that QC decision.
    /// </summary>
    public static async Task<ApiReply> RecordFinalQcAsync(NpgsqlConnection conn, Guid laptopId, string employeeRef, IReadOnlyDictionary<string, string> results,
        IReadOnlyDictionary<string, string> itemNotes, string notes, string orderReference, ServerUser by)
    {
        notes = (notes ?? "").Trim(); orderReference = (orderReference ?? "").Trim();
        if (notes.Length > 1000 || orderReference.Length > 100) return ApiReply.Error(400, "TOO_LONG", "The notes or the order reference are too long.");
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx, "SELECT 1 FROM laptops WHERE laptop_id = @l FOR UPDATE", ("l", laptopId));
        var state = await StateAsync(conn, laptopId, tx);
        if (state == null) return ApiReply.Error(404, "NOT_FOUND", "This laptop is not known to the Hub.");
        string status = (string)state["status"];
        if (status is not ("READY_FOR_FINAL_QC" or "FINAL_QC_REWORK" or "READY_FOR_SALE"))
            return ApiReply.Error(409, "NOT_READY", "Final QC is not possible now: this laptop is \"" + Label(status) + "\". Departmental QC must have passed, and no hardware change may be waiting or newer than that QC.");
        if ((state["qc_outcome"] as string) != "PASSED") return ApiReply.Error(409, "NOT_READY", "Final QC is not possible: the latest Departmental QC decision is not PASS.");

        var employee = (await Sql.RowsAsync(conn, tx, "SELECT user_id, name FROM users WHERE user_id = @u AND active AND deleted_at IS NULL AND employee_kind = 'EMPLOYEE'", ("u", employeeRef ?? ""))).FirstOrDefault();
        if (employee == null) return ApiReply.Error(400, "EMPLOYEE_REQUIRED", "Choose the employee who did the Final QC.");
        string qcRef = state["qc_by_ref"] as string ?? "", qcName = state["qc_by"] as string ?? "", name = (string)employee["name"];
        bool same = qcRef.Length > 0 ? string.Equals(qcRef, (string)employee["user_id"], StringComparison.OrdinalIgnoreCase) : string.Equals(qcName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
        if (same) return ApiReply.Error(409, "SAME_PERSON", name + " made the Departmental QC decision for this laptop. The Final QC must be done by a different employee.");

        var list = new List<Dictionary<string, string>>();
        bool failed = false;
        foreach (var item in FinalItems)
        {
            string r = results.TryGetValue(item.Id, out var v) ? (v ?? "").ToUpperInvariant() : "";
            if (r is not ("PASS" or "FAIL" or "NA") || (r == "NA" && !item.MayBeNotApplicable))
                return ApiReply.Error(400, "INCOMPLETE", "Answer every item. \"" + item.Label + "\" has no valid answer.");
            string note = itemNotes.TryGetValue(item.Id, out var nv) ? (nv ?? "").Trim() : "";
            if (note.Length > 300) return ApiReply.Error(400, "TOO_LONG", "The note for \"" + item.Label + "\" is too long.");
            if (r == "FAIL" && note.Length < 3) return ApiReply.Error(400, "NOTE_REQUIRED", "Say what is wrong with \"" + item.Label + "\".");
            failed |= r == "FAIL";
            list.Add(new() { ["id"] = item.Id, ["label"] = item.Label, ["result"] = r, ["note"] = note });
        }
        var id = Guid.NewGuid();
        string outcome = failed ? "FAIL" : "PASS";
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO final_qc_checks (final_qc_id, laptop_id, outcome, checklist, notes, order_reference, employee_ref, employee_name, qc_inspection_id, qc_employee_ref, qc_employee_name, recorded_by, recorded_by_name)
              VALUES (@id, @l, @o, @c::jsonb, @n, @ord, @e, @en, @qi, @qr, @qn, @by, @byn)",
            ("id", id), ("l", laptopId), ("o", outcome), ("c", JsonSerializer.Serialize(list)), ("n", notes), ("ord", orderReference), ("e", (string)employee["user_id"]), ("en", name),
            ("qi", state["qc_inspection_id"] is string qi ? Guid.Parse(qi) : DBNull.Value), ("qr", qcRef), ("qn", qcName), ("by", by.UserId), ("byn", by.Name ?? ""));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "FINAL_QC_" + outcome, "laptop:" + laptopId, status, outcome == "PASS" ? "READY_FOR_SALE" : "FINAL_QC_REWORK", "performed by " + name, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new() { ["final_qc_id"] = id.ToString(), ["outcome"] = outcome });
    }

    // ------------------------------------------------------------------ material hardware changes

    public static readonly string[] Components = { "Storage (SSD / HDD)", "Memory (RAM)", "Battery", "Display", "Keyboard", "Motherboard", "Processor", "Wireless card", "Other part" };

    public static async Task<int> RequiredApprovalsAsync(NpgsqlConnection conn, NpgsqlTransaction tx = null) =>
        int.TryParse(await Sql.ScalarAsync(conn, tx, "SELECT value FROM platform_settings WHERE key = 'change.required_approvals'") as string, out int n) ? Math.Clamp(n, 1, 3) : 1;

    public static async Task<ApiReply> SetRequiredApprovalsAsync(NpgsqlConnection conn, string value, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        if (!int.TryParse(value, out int n) || n < 1 || n > 3) return ApiReply.Error(400, "INVALID", "Choose 1, 2 or 3 approvals.");
        int before = await RequiredApprovalsAsync(conn);
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx, "INSERT INTO platform_settings (key, value) VALUES ('change.required_approvals', @v) ON CONFLICT (key) DO UPDATE SET value = @v", ("v", n.ToString()));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "CHANGE_APPROVALS_REQUIRED_SET", "setting:change.required_approvals", before.ToString(), n.ToString(), "applies to changes recorded from now on", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new());
    }

    public static Task<List<Dictionary<string, object>>> ChangesAsync(NpgsqlConnection conn, Guid? laptopId, bool onlyPending) =>
        Sql.RowsAsync(conn, null,
            @"SELECT m.change_id, m.laptop_id, m.component, m.description, m.reason, m.old_part, m.new_part, m.performed_by_name, m.recorded_by, m.recorded_by_name, m.recorded_at,
                     m.required_approvals, m.status, m.decided_at, l.manufacturer, l.model, l.serial_number,
                     (SELECT count(*) FROM material_change_approvals a WHERE a.change_id = m.change_id AND a.decision = 'APPROVE') AS approvals,
                     (SELECT string_agg(a.approver_name || ' (' || lower(a.decision) || ')', ', ' ORDER BY a.decided_at) FROM material_change_approvals a WHERE a.change_id = m.change_id) AS decided_by
              FROM material_changes m JOIN laptops l ON l.laptop_id = m.laptop_id
              WHERE (@l::uuid IS NULL OR m.laptop_id = @l) AND (NOT @p OR m.status = 'PENDING')
              ORDER BY m.recorded_at DESC LIMIT 300", ("l", laptopId.HasValue ? laptopId.Value : DBNull.Value), ("p", onlyPending));

    public static async Task<ApiReply> RecordChangeAsync(NpgsqlConnection conn, Guid laptopId, string component, string description, string reason, string oldPart, string newPart,
        string performedByRef, ServerUser by)
    {
        component = (component ?? "").Trim(); description = (description ?? "").Trim(); reason = (reason ?? "").Trim(); oldPart = (oldPart ?? "").Trim(); newPart = (newPart ?? "").Trim();
        if (!Components.Contains(component)) return ApiReply.Error(400, "INVALID", "Choose the part that changed.");
        if (description.Length < 3 || description.Length > 500) return ApiReply.Error(400, "INVALID", "Describe the change (3 to 500 characters).");
        if (reason.Length < 3 || reason.Length > 500) return ApiReply.Error(400, "INVALID", "Give the reason for the change (3 to 500 characters).");
        if (oldPart.Length > 200 || newPart.Length > 200) return ApiReply.Error(400, "TOO_LONG", "The part details are too long.");
        await using var tx = await conn.BeginTransactionAsync();
        if (await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM laptops WHERE laptop_id = @l", ("l", laptopId)) == null) return ApiReply.Error(404, "NOT_FOUND", "This laptop is not known to the Hub.");
        var employee = string.IsNullOrWhiteSpace(performedByRef) ? null
            : (await Sql.RowsAsync(conn, tx, "SELECT user_id, name FROM users WHERE user_id = @u AND deleted_at IS NULL", ("u", performedByRef))).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(performedByRef) && employee == null) return ApiReply.Error(400, "INVALID", "The chosen employee is not registered.");
        var id = Guid.NewGuid();
        int required = await RequiredApprovalsAsync(conn, tx);
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO material_changes (change_id, laptop_id, component, description, reason, old_part, new_part, performed_by_ref, performed_by_name, recorded_by, recorded_by_name, required_approvals)
              VALUES (@id, @l, @c, @d, @r, @o, @n, @pr, @pn, @by, @byn, @req)",
            ("id", id), ("l", laptopId), ("c", component), ("d", description), ("r", reason), ("o", oldPart), ("n", newPart),
            ("pr", employee == null ? "" : (string)employee["user_id"]), ("pn", employee == null ? "" : (string)employee["name"]), ("by", by.UserId), ("byn", by.Name ?? ""), ("req", required));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "HARDWARE_CHANGE_RECORDED", "laptop:" + laptopId, "", component, description + " | reason: " + reason + " | approvals needed: " + required, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new() { ["change_id"] = id.ToString(), ["required_approvals"] = required });
    }

    /// <summary>
    /// A second person approves or rejects. The account that recorded the change can never decide it, and one
    /// account counts once. One rejection ends it; enough approvals approve it.
    /// </summary>
    public static async Task<ApiReply> DecideChangeAsync(NpgsqlConnection conn, Guid changeId, bool approve, string note, ServerUser by)
    {
        note = (note ?? "").Trim();
        if (note.Length > 500) return ApiReply.Error(400, "TOO_LONG", "The note is too long.");
        if (!approve && note.Length < 3) return ApiReply.Error(400, "NOTE_REQUIRED", "Say why the change is rejected.");
        await using var tx = await conn.BeginTransactionAsync();
        var m = (await Sql.RowsAsync(conn, tx, "SELECT laptop_id, recorded_by, status, required_approvals, component FROM material_changes WHERE change_id = @c FOR UPDATE", ("c", changeId))).FirstOrDefault();
        if (m == null) return ApiReply.Error(404, "NOT_FOUND", "This change is not known.");
        if ((string)m["status"] != "PENDING") return ApiReply.Error(409, "ALREADY_DECIDED", "This change was already " + ((string)m["status"]).ToLowerInvariant() + ".");
        if (string.Equals((string)m["recorded_by"], by.UserId, StringComparison.OrdinalIgnoreCase))
        {
            await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "HARDWARE_CHANGE_SELF_APPROVAL_REFUSED", "change:" + changeId, "", "", "the recorder tried to decide their own change", null);
            await tx.CommitAsync();
            return ApiReply.Error(403, "SELF_APPROVAL", "You recorded this change, so you cannot approve or reject it. Another administrator must decide.");
        }
        if (await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM material_change_approvals WHERE change_id = @c AND approver = @a", ("c", changeId), ("a", by.UserId)) != null)
            return ApiReply.Error(409, "ALREADY_DECIDED", "You already decided this change. Another administrator must give the next approval.");
        await Sql.ExecAsync(conn, tx, "INSERT INTO material_change_approvals (change_id, approver, approver_name, decision, note) VALUES (@c, @a, @n, @d, @note)",
            ("c", changeId), ("a", by.UserId), ("n", by.Name ?? ""), ("d", approve ? "APPROVE" : "REJECT"), ("note", note));
        long approvals = (long)await Sql.ScalarAsync(conn, tx, "SELECT count(*) FROM material_change_approvals WHERE change_id = @c AND decision = 'APPROVE'", ("c", changeId));
        string status = !approve ? "REJECTED" : approvals >= Convert.ToInt64(m["required_approvals"]) ? "APPROVED" : "PENDING";
        if (status != "PENDING") await Sql.ExecAsync(conn, tx, "UPDATE material_changes SET status = @s, decided_at = now() WHERE change_id = @c", ("s", status), ("c", changeId));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, approve ? "HARDWARE_CHANGE_APPROVED" : "HARDWARE_CHANGE_REJECTED", "change:" + changeId, "PENDING", status,
            (string)m["component"] + " | approvals " + approvals + " of " + m["required_approvals"] + (note.Length > 0 ? " | " + note : ""), null);
        await tx.CommitAsync();
        return ApiReply.Ok(new() { ["status"] = status, ["approvals"] = approvals });
    }
}
