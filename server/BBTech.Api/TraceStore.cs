using System.Globalization;
using BBTech.Api.Data;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: reading for Laptop Traceability and Employee Activity. Everything here only reads. Counts follow one
/// rule: a status is counted as itself. "Not tested" is never a pass, and WARNING, SKIPPED and COULD_NOT_CHECK are
/// shown under their own names.
/// </summary>
public static class TraceStore
{
    public const int PageSize = 100, MaxAttemptsPerLaptop = 5000, MaxCsvRows = 50000;

    public const string AttemptColumns =
        @"a.attempt_id, a.event_id::text AS event_id, a.laptop_id::text AS laptop_id, a.identity_state, a.identity_method, a.serial_number, a.manufacturer, a.model,
          a.test_id, a.test_name, a.kind, a.category, a.department, a.department_code, a.status, a.required, a.skip_allowed, a.definitions_version, a.comment, a.details,
          a.tester_employee_ref, a.tester_employee_id, a.tester_name, a.tester_department, a.tester_source, a.attribution_level, a.operator_employee_id, a.operator_name,
          a.started_at, a.completed_at, a.time_source,
          CASE WHEN a.started_at IS NOT NULL AND a.completed_at IS NOT NULL AND a.completed_at >= a.started_at THEN extract(epoch FROM a.completed_at - a.started_at)::bigint END AS duration_s,
          a.local_inspection_id, a.sealed_inspection_id::text AS sealed_inspection_id, a.inspection_id::text AS inspection_id, a.inspection_revision, a.session_id, a.session_number, a.sequence,
          a.usb_registration_id, a.workstation_id, a.tool_version, a.origin, a.source_ref, a.received_from, a.received_at, a.superseded_by_attempt,
          EXISTS (SELECT 1 FROM test_attempt_deletions d WHERE d.deletes_event_id = a.event_id) AS deleted";

    public static bool IsTest(Dictionary<string, object> a) => (string)a["kind"] is "TEST" or "REPAIR";
    public static bool FromTool(Dictionary<string, object> a) => (string)a["origin"] is "LIVE" or "BACKFILL_JOURNAL" or "BACKFILL_CARRIER";
    public static string Time(Dictionary<string, object> a) => a["completed_at"] as string ?? a["started_at"] as string ?? "";

    /// <summary>What a status counts as in the summary. Only PASS is a pass; anything not listed is counted under its own name.</summary>
    public static string Bucket(string status) => status switch
    {
        "PASS" => "PASS", "FAIL" => "FAIL", "NOT_TESTED" => "NOT_TESTED", "NA" or "N_A" or "N/A" or "NOT_APPLICABLE" => "NA", "TESTING" or "PENDING" => "PENDING", _ => status,
    };

    // ---------------------------------------------------------------- search

    public sealed record Found(string LaptopId, string Manufacturer, string Model, string Serial, string LastSeen, string Why, bool Exact);

    /// <summary>
    /// Finds laptops. Exact matches of an identifier come first (serial number, Hub laptop ID, ITMS laptop ID, Stock
    /// ID, inspection ID, system UUID, board serial number); then partial serial numbers; then models, which are
    /// only ever candidates. ITMS identifiers are known to the Hub only for laptops whose ITMS history was fetched.
    /// </summary>
    public static async Task<List<Found>> SearchAsync(NpgsqlConnection conn, string q, int limit = 50)
    {
        q = (q ?? "").Trim();
        var list = new List<Found>();
        if (q.Length < 2 || q.Length > 100) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        async Task Add(string why, bool exact, string where, params (string, object)[] p)
        {
            if (list.Count >= limit) return;
            var rows = await Sql.RowsAsync(conn, null, "SELECT l.laptop_id::text AS laptop_id, l.manufacturer, l.model, l.serial_number, l.last_seen_at FROM laptops l WHERE " + where + " ORDER BY l.last_seen_at DESC LIMIT " + (limit + 1), p);
            foreach (var r in rows)
                if (seen.Add((string)r["laptop_id"]) && list.Count < limit)
                    list.Add(new Found((string)r["laptop_id"], (string)r["manufacturer"], (string)r["model"], (string)r["serial_number"], r["last_seen_at"] as string, why, exact));
        }
        await Add("Serial number", true, "l.serial_number <> '' AND upper(btrim(l.serial_number)) = upper(@q)", ("q", q));
        if (Guid.TryParse(q, out var id))
        {
            await Add("Hub laptop ID", true, "l.laptop_id = @id", ("id", id));
            await Add("Inspection ID", true, "l.laptop_id IN (SELECT n.laptop_id FROM inspections n WHERE n.inspection_id = @id)", ("id", id));
            await Add("ITMS laptop ID", true, "l.laptop_id IN (SELECT k.laptop_id FROM itms_laptop_links k WHERE k.device_id = @id)", ("id", id));
            await Add("Test record ID", true, "l.laptop_id IN (SELECT a.laptop_id FROM test_attempts a WHERE a.event_id = @id)", ("id", id));
            await Add("ITMS request ID", true, "l.laptop_id IN (SELECT n.laptop_id FROM inspections n WHERE n.itms_request_id = @id)", ("id", id));
        }
        await Add("ITMS Stock ID", true, "l.laptop_id IN (SELECT k.laptop_id FROM itms_laptop_links k WHERE k.stock_id <> '' AND upper(k.stock_id) = upper(@q))", ("q", q));
        await Add("Serial number on an inspection", true, "l.laptop_id IN (SELECT n.laptop_id FROM inspections n WHERE n.is_latest AND upper(n.serial_number) = upper(@q))", ("q", q));
        await Add("System UUID", true, "l.laptop_id IN (SELECT n.laptop_id FROM inspections n WHERE n.is_latest AND upper(n.record -> 'laptop' ->> 'system_uuid') = upper(@q))", ("q", q));
        await Add("Board serial number", true, "l.laptop_id IN (SELECT n.laptop_id FROM inspections n WHERE n.is_latest AND upper(n.record -> 'laptop' ->> 'board_serial') = upper(@q))", ("q", q));
        string like = q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        if (q.Length >= 3)
        {
            await Add("Part of the serial number", false, "upper(l.serial_number) LIKE '%' || upper(@q) || '%'", ("q", like));
            await Add("Model (candidates only)", false, "upper(l.manufacturer || ' ' || l.model) LIKE '%' || upper(@q) || '%'", ("q", like));
        }
        return list;
    }

    /// <summary>The one laptop an identifier points to exactly; null when there is none or more than one.</summary>
    public static async Task<string> ExactOneAsync(NpgsqlConnection conn, string q)
    {
        var exact = (await SearchAsync(conn, q, 5)).Where(f => f.Exact).ToList();
        return exact.Count == 1 ? exact[0].LaptopId : null;
    }

    public static async Task<long> HeldCountAsync(NpgsqlConnection conn, string serial = null) =>
        (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM test_attempts WHERE laptop_id IS NULL AND (@s = '' OR upper(btrim(serial_number)) = upper(@s))", ("s", (serial ?? "").Trim()));

    // ---------------------------------------------------------------- one laptop

    public sealed class LaptopTrace
    {
        public Dictionary<string, object> Laptop;
        public List<Dictionary<string, object>> Attempts = new(), Inspections = new(), WorkEvents = new(), FinalQc = new(), HardwareChanges = new(), MaterialChanges = new(), Returns = new(),
            Connections = new(), Snapshots = new(), Reviews = new(), Rounds = new(), RoundItems = new(), ItmsEvents = new(), StageChanges = new(), ItmsReferences = new(), Unregistered = new(),
            Corrections = new(), ReferencesSent = new(), Submissions = new(), SyncLog = new(), OtherConnections = new();
        public Dictionary<string, object> Hardware;
        public long Superseded, Conflicts, OlderSnapshots;
        public bool AttemptsCut;
        public List<ItmsTraceability.Conflict> Differences = new();
    }

    public static async Task<LaptopTrace> LaptopAsync(NpgsqlConnection conn, Guid id)
    {
        var laptop = (await Sql.RowsAsync(conn, null, "SELECT laptop_id::text AS laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at FROM laptops WHERE laptop_id = @l", ("l", id))).FirstOrDefault();
        if (laptop == null) return null;
        var t = new LaptopTrace { Laptop = laptop };
        (string, object) L = ("l", id);

        t.Attempts = await Sql.RowsAsync(conn, null, "SELECT " + AttemptColumns + " FROM test_attempts a WHERE a.laptop_id = @l AND a.superseded_by_attempt IS NULL ORDER BY coalesce(a.completed_at, a.started_at), a.sequence NULLS LAST, a.attempt_id LIMIT " + (MaxAttemptsPerLaptop + 1), L);
        if (t.Attempts.Count > MaxAttemptsPerLaptop) { t.AttemptsCut = true; t.Attempts.RemoveAt(t.Attempts.Count - 1); }
        Number(t.Attempts);
        t.Superseded = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM test_attempts WHERE laptop_id = @l AND superseded_by_attempt IS NOT NULL", L);
        t.Conflicts = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM test_attempt_conflicts c JOIN test_attempts a ON a.event_id = c.event_id WHERE a.laptop_id = @l", L);

        t.Inspections = await Sql.RowsAsync(conn, null,
            @"SELECT n.inspection_id::text AS inspection_id, n.revision, n.is_latest, n.mode, n.outcome, n.department, n.work_category, n.operator_name, n.operator_employee_id, n.operator_employee_ref,
                     n.started_at, n.completed_at, n.received_at, n.usb_registration_id, n.tool_version, n.test_definitions_version, n.itms_request_id::text AS itms_request_id, n.qc_authorized,
                     n.record -> 'laptop' ->> 'system_uuid' AS system_uuid, n.record -> 'laptop' ->> 'board_serial' AS board_serial, n.record -> 'laptop' ->> 'hostname' AS hostname
              FROM inspections n WHERE n.laptop_id = @l ORDER BY n.completed_at, n.revision LIMIT 1000", L);
        t.WorkEvents = await Sql.RowsAsync(conn, null,
            @"SELECT event_id::text AS event_id, type, session_id, session_number, occurred_at, result, employee_ref, employee_name, department, note, registration_id, from_department, to_department, direction, to_person, section
              FROM laptop_work_events WHERE laptop_id = @l ORDER BY occurred_at LIMIT 2000", L);
        t.FinalQc = await Sql.RowsAsync(conn, null,
            @"SELECT final_qc_id::text AS final_qc_id, outcome, notes, order_reference, employee_ref, employee_name, qc_inspection_id::text AS qc_inspection_id, qc_employee_ref, qc_employee_name, recorded_by, recorded_by_name, performed_at,
                     (SELECT count(*) FROM jsonb_array_elements(checklist) x WHERE x ->> 'result' = 'FAIL') AS failed_items, jsonb_array_length(checklist) AS items
              FROM final_qc_checks WHERE laptop_id = @l ORDER BY performed_at", L);
        t.Hardware = (await Sql.RowsAsync(conn, null, "SELECT count(*) AS snapshots, min(captured_at) AS first_at, max(captured_at) AS last_at FROM hardware_snapshots WHERE laptop_id = @l", L)).First();
        t.HardwareChanges = await Sql.RowsAsync(conn, null,
            "SELECT change_id, component, kind, old_value, new_value, confidence, detected_at, reviewed_by, reviewed_at FROM hardware_changes WHERE laptop_id = @l ORDER BY detected_at LIMIT 500", L);
        t.MaterialChanges = await Sql.RowsAsync(conn, null,
            "SELECT change_id::text AS change_id, component, description, reason, performed_by_name, recorded_by_name, recorded_at, status, decided_at FROM material_changes WHERE laptop_id = @l ORDER BY recorded_at LIMIT 500", L);
        t.Returns = await Sql.RowsAsync(conn, null, "SELECT return_id::text AS return_id, reference, reason, status, opened_by, opened_at, reviewed_by, reviewed_at FROM laptop_returns WHERE laptop_id = @l ORDER BY opened_at LIMIT 200", L);
        t.Submissions = await Sql.RowsAsync(conn, null,
            @"SELECT DISTINCT s.registration_id, s.request_id::text AS request_id, s.outcome, s.integration_code, s.environment, s.first_reported_at, s.last_reported_at, coalesce(i.name, s.integration_code) AS connection_name
              FROM inspections n JOIN itms_submissions s ON s.request_id = n.itms_request_id LEFT JOIN integrations i ON i.code = s.integration_code WHERE n.laptop_id = @l ORDER BY s.first_reported_at LIMIT 200", L);

        t.Connections = await ItmsTraceability.ConnectionsOfAsync(conn, id);
        t.OtherConnections = await Sql.RowsAsync(conn, null, "SELECT code, name, environment FROM integrations WHERE kind = 'ITMS' AND enabled AND archived_at IS NULL AND base_url <> '' ORDER BY name");
        t.Snapshots = await Sql.RowsAsync(conn, null,
            @"SELECT h.snapshot_id, h.integration_code, h.environment, h.device_id::text AS device_id, h.fetched_at, h.last_fetched_at, h.trigger, h.stock_id, h.hw_serial, h.system_uuid, h.board_serial, h.device_name, h.model_number,
                     h.brand, h.model, h.itms_stage, h.lifecycle_stage, h.channel, h.registered_at, h.updated_at, h.removed, h.final_qc_required, h.final_qc_approved, h.shipment_status,
                     coalesce(i.name, h.integration_code) AS connection_name, k.matched_by
              FROM itms_history_snapshots h LEFT JOIN integrations i ON i.code = h.integration_code
              LEFT JOIN itms_laptop_links k ON k.laptop_id = h.laptop_id AND k.integration_code = h.integration_code AND k.device_id = h.device_id
              WHERE h.laptop_id = @l AND h.is_latest ORDER BY h.integration_code, h.stock_id", L);
        t.OlderSnapshots = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM itms_history_snapshots WHERE laptop_id = @l AND NOT is_latest", L);
        const string latest = " FROM {0} x JOIN itms_history_snapshots h ON h.snapshot_id = x.snapshot_id WHERE h.laptop_id = @l AND h.is_latest ORDER BY h.integration_code, x.snapshot_id, {1}";
        t.Reviews = await Sql.RowsAsync(conn, null, "SELECT x.*, x.request_id::text AS request, h.integration_code, h.stock_id" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_reviews", "x.ordinal"), L);
        t.Rounds = await Sql.RowsAsync(conn, null, "SELECT x.*, h.integration_code, h.stock_id" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_rounds", "x.ordinal"), L);
        t.RoundItems = await Sql.RowsAsync(conn, null, "SELECT x.*" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_round_items", "x.round_ordinal, x.ordinal"), L);
        t.ItmsEvents = await Sql.RowsAsync(conn, null, "SELECT x.*, h.integration_code" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_events", "x.ordinal"), L);
        t.StageChanges = await Sql.RowsAsync(conn, null, "SELECT x.*, h.integration_code" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_stage_changes", "x.ordinal"), L);
        t.ItmsReferences = await Sql.RowsAsync(conn, null, "SELECT x.*, h.integration_code" + string.Format(CultureInfo.InvariantCulture, latest, "itms_snapshot_references", "x.ordinal"), L);
        t.Unregistered = await Sql.RowsAsync(conn, null, "SELECT integration_code, request_id::text AS request_id, received_at, queue_status, decision, decided_by_name, decided_at, rejection_reason, fetched_at FROM itms_unregistered_requests WHERE laptop_id = @l AND still_unregistered ORDER BY received_at", L);
        t.Corrections = await Sql.RowsAsync(conn, null, "SELECT correction_id, kind, field, hub_value, itms_value, integration_code, resolution, note, reference, recorded_by_name, recorded_at FROM correction_events WHERE laptop_id = @l ORDER BY recorded_at DESC LIMIT 200", L);
        t.ReferencesSent = await Sql.RowsAsync(conn, null,
            "SELECT reference_id::text AS reference_id, integration_code, environment, device_id::text AS device_id, stock_id, kind, title, note, state, attempts, created_by_name, created_at, sent_at, itms_received_at, already_recorded, last_error FROM hub_references_sent WHERE laptop_id = @l ORDER BY created_at DESC LIMIT 200", L);
        t.SyncLog = await Sql.RowsAsync(conn, null, "SELECT at, kind, trigger, integration_code, actor, ok, error_category, http_status, detail FROM traceability_sync_log WHERE laptop_id = @l ORDER BY log_id DESC LIMIT 15", L);
        t.Differences = ItmsTraceability.ConflictsOf(laptop, t.Snapshots);
        return t;
    }

    /// <summary>
    /// Numbers the attempts of each test of a laptop: 1 for the first, in the order they were made. A repair row
    /// counts with the test it repairs. Deleted attempts keep their number (they happened); copies the tool replaced
    /// are not in the list at all.
    /// </summary>
    public static void Number(List<Dictionary<string, object>> attempts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in attempts)
        {
            string plain = TestAttemptStore.PlainTestId((string)a["test_id"]);
            a["plain_test"] = plain;
            counts[plain] = counts.GetValueOrDefault(plain) + 1;
            a["attempt_no"] = (long)counts[plain];
        }
        foreach (var a in attempts) a["attempts_of_test"] = (long)counts[(string)a["plain_test"]];
    }

    public sealed record Summary(int Sessions, int SealedInspections, int Tests, int Attempts, int Deleted, SortedDictionary<string, int> Latest, SortedDictionary<string, int> ByAttempt);

    /// <summary>
    /// The counts of one laptop. "Latest" is the latest attempt of each test that was not deleted; "ByAttempt" counts
    /// every attempt. Each status is its own key (see <see cref="Bucket"/>): nothing is folded into Pass.
    /// </summary>
    public static Summary Summarize(LaptopTrace t)
    {
        var tests = t.Attempts.Where(IsTest).ToList();
        var latest = new SortedDictionary<string, int>(StringComparer.Ordinal); var all = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in tests.Where(a => a["deleted"] is not true)) { string b = Bucket((string)a["status"]); all[b] = all.GetValueOrDefault(b) + 1; }
        foreach (var g in tests.Where(a => a["deleted"] is not true).GroupBy(a => (string)a["plain_test"]))
        {
            string b = Bucket((string)g.Last()["status"]);
            latest[b] = latest.GetValueOrDefault(b) + 1;
        }
        var sessions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in t.Attempts) if (a["session_id"] is string s && s.Length > 0) sessions.Add(s);
        foreach (var w in t.WorkEvents) if ((string)w["type"] == "NEW_INSPECTION" && w["session_id"] is string s && s.Length > 0) sessions.Add(s);
        return new Summary(sessions.Count, t.Inspections.Select(i => (string)i["inspection_id"]).Distinct().Count(), tests.Select(a => (string)a["plain_test"]).Distinct().Count(),
            tests.Count, tests.Count(a => a["deleted"] is true), latest, all);
    }

    // ---------------------------------------------------------------- tests without a record

    public sealed record SessionGap(string SessionId, long? Number, string StartedAt, int Attempts, string Basis, List<string> Missing, string Note);

    /// <summary>
    /// Tests that were expected in an inspection session and for which no record was received. Expected means: named
    /// in the session's selection row, or mandatory for the session's department in the test definition set the
    /// session used (when the Hub holds that version). Where neither is known the session is listed with that note:
    /// the Hub does not guess what should have been tested.
    /// </summary>
    public static async Task<List<SessionGap>> GapsAsync(NpgsqlConnection conn, LaptopTrace t)
    {
        var gaps = new List<SessionGap>();
        var sets = new Dictionary<string, TestDefinitionSet>(StringComparer.Ordinal);
        async Task<TestDefinitionSet> SetAsync(string version)
        {
            if (version == null || !int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int v)) return null;
            if (sets.TryGetValue(version, out var known)) return known;
            string json = await Sql.ScalarAsync(conn, null, "SELECT json FROM test_definition_sets WHERE version = @v", ("v", v)) as string;
            TestDefinitionSet set = null;
            try { if (json != null) set = TestDefinitionSet.FromJson(json); } catch (FormatException) { set = null; }
            return sets[version] = set;
        }

        var bySession = t.Attempts.Where(a => a["session_id"] is string s && s.Length > 0).GroupBy(a => (string)a["session_id"]).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var w in t.WorkEvents.Where(w => (string)w["type"] == "NEW_INSPECTION" && w["session_id"] is string s && s.Length > 0 && !bySession.ContainsKey(s)))
            gaps.Add(new SessionGap((string)w["session_id"], w["session_number"] as long?, w["occurred_at"] as string, 0, "", new(),
                "No record received for this inspection. Nothing has been synced for it yet, so the Hub cannot say whether its tests were performed."));

        foreach (var (session, rows) in bySession.OrderBy(s => Time(s.Value[0]), StringComparer.Ordinal))
        {
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in rows.Where(IsTest)) { done.Add((string)a["plain_test"]); if ((a["test_name"] as string ?? "").Length > 0) done.Add((string)a["test_name"]); }
            var selected = new List<string>();
            foreach (var a in rows.Where(a => (string)a["kind"] == "SELECTION"))
                foreach (string line in ((string)a["details"]).Split('\n'))
                    if (line.StartsWith("selected=", StringComparison.Ordinal) && line.Length > 9 && !selected.Contains(line.Substring(9).Trim(), StringComparer.OrdinalIgnoreCase)) selected.Add(line.Substring(9).Trim());
            string basis, note = "";
            var missing = new List<string>();
            if (selected.Count > 0)
            {
                basis = "the tests selected for this inspection";
                missing.AddRange(selected.Where(s => !done.Contains(s)));
            }
            else
            {
                string version = rows.Select(a => a["definitions_version"] as string).LastOrDefault(v => v != null);
                var set = await SetAsync(version);
                if (set == null)
                {
                    basis = "";
                    note = version == null
                        ? "The records of this inspection do not say which set of tests applied, so the Hub cannot list tests without a record."
                        : "This inspection used test definitions version " + version + ", which the Hub does not hold, so it cannot list tests without a record.";
                }
                else
                {
                    basis = "the mandatory tests of test definitions version " + version;
                    foreach (string dept in rows.Where(IsTest).Select(a => a["department_code"] as string ?? a["department"] as string ?? "").Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                        foreach (string testId in set.MandatoryIds(dept))
                            if (!done.Contains(testId) && !missing.Contains(testId)) missing.Add(testId);
                }
            }
            if (missing.Count > 0 || note.Length > 0)
                gaps.Add(new SessionGap(session, rows[0]["session_number"] as long?, Time(rows[0]), rows.Count(IsTest), basis, missing, note));
        }
        return gaps;
    }

    // ---------------------------------------------------------------- timeline

    public sealed record Moment(string At, string Source, string Group, string What, string Who, string Detail, string Link);

    public static readonly (string Code, string Label)[] TimelineGroups =
    {
        ("test", "Tests"), ("inspection", "Inspections"), ("work", "Work and handovers"), ("qc", "QC and approvals"), ("hardware", "Hardware"), ("itms", "ITMS stage and events"), ("record", "References and corrections"),
    };

    /// <summary>Everything dated that is known about the laptop, oldest first, each with the system it comes from.</summary>
    public static List<Moment> Timeline(LaptopTrace t)
    {
        var m = new List<Moment>();
        string id = (string)t.Laptop["laptop_id"];
        void Add(object at, string source, string group, string what, object who = null, string detail = "", string link = "")
        {
            if (at is string s && s.Length > 0) m.Add(new Moment(s, source, group, what, who as string ?? "", detail ?? "", link));
        }
        string Itms(Dictionary<string, object> r) => "ITMS (" + r["integration_code"] + ")";

        foreach (var a in t.Attempts.Where(a => (string)a["kind"] is "TEST" or "REPAIR" or "QC_DECISION"))
            Add(Time(a), FromTool(a) ? "Laptop Tool" : "Hub (sealed inspection)", (string)a["kind"] == "QC_DECISION" ? "qc" : "test",
                ((string)a["kind"] == "REPAIR" ? "Repair recorded: " : (string)a["kind"] == "QC_DECISION" ? "QC decision recorded: " : "Test: ") + Name(a) + " = " + HubText.Plain((string)a["status"]) +
                (IsTest(a) ? " (attempt " + a["attempt_no"] + ")" : "") + (a["deleted"] is true ? ", later deleted on the laptop" : ""),
                a["tester_name"], a["comment"] as string, "/dashboard/trace/record/" + a["attempt_id"]);
        foreach (var n in t.Inspections)
            Add(n["completed_at"], "Laptop Tool", (string)n["mode"] == "SOFTWARE_QC" ? "qc" : "inspection",
                HubText.Plain((string)n["mode"]) + " inspection sealed: " + HubText.Plain((string)n["outcome"]) + " (revision " + n["revision"] + ")", n["operator_name"], n["department"] as string, "/dashboard/inspections/" + n["inspection_id"]);
        foreach (var w in t.WorkEvents)
            Add(w["occurred_at"], "Laptop Tool", "work", (string)w["type"] switch
            {
                "NEW_INSPECTION" => "New inspection started (number " + w["session_number"] + ")",
                "TRANSFER" => "Handed over from " + w["from_department"] + " to " + w["to_department"],
                "ISSUE_REPORT" => "Issue reported" + ((w["section"] as string ?? "").Length > 0 ? " (" + w["section"] + ")" : ""),
                _ => HubText.Plain((string)w["type"]) + ((w["result"] as string ?? "").Length > 0 ? ": " + HubText.Plain((string)w["result"]) : ""),
            }, w["employee_name"], w["note"] as string);
        foreach (var f in t.FinalQc)
            Add(f["performed_at"], "Hub", "qc", "E-commerce Final QC recorded in the Hub: " + HubText.Plain((string)f["outcome"]), f["employee_name"], "entered by " + f["recorded_by_name"], "/dashboard/laptops/" + id + "/final-qc");
        foreach (var h in t.HardwareChanges)
            Add(h["detected_at"], "Hub (hardware scan)", "hardware", "Hardware change detected: " + h["component"] + " " + HubText.Plain((string)h["kind"]).ToLowerInvariant(), null, h["old_value"] + " -> " + h["new_value"], "/dashboard/hardware/" + id);
        foreach (var c in t.MaterialChanges)
            Add(c["recorded_at"], "Hub", "hardware", "Hardware change recorded: " + c["component"] + " (" + HubText.Plain((string)c["status"]).ToLowerInvariant() + ")", c["performed_by_name"], c["description"] as string, "/dashboard/laptops/" + id);
        foreach (var r in t.Returns)
            Add(r["opened_at"], "Hub", "work", "Return opened" + ((r["reference"] as string ?? "").Length > 0 ? " (" + r["reference"] + ")" : ""), r["opened_by"], r["reason"] as string, "/dashboard/returns/" + r["return_id"]);
        foreach (var s in t.Submissions)
            Add(s["first_reported_at"], "Laptop Tool", "itms", "Sent to ITMS (" + s["connection_name"] + "): " + HubText.Plain((string)s["outcome"]).ToLowerInvariant(), null, "", "/dashboard/itms/" + Uri.EscapeDataString((string)s["registration_id"]) + "/" + s["request_id"]);
        foreach (var r in t.Reviews)
        {
            Add(r["received_at"], Itms(r), "itms", "ITMS received the inspection" + ((r["request_no"] as string ?? "").Length > 0 ? " " + r["request_no"] : ""), r["tested_by"], "result sent: " + r["overall_result"]);
            Add(r["decided_at"], Itms(r), "qc", "Initial QC review in ITMS: " + HubText.Plain(((string)r["decision"] ?? "").ToUpperInvariant()), r["decided_by_name"], r["rejection_reason"] as string);
        }
        foreach (var r in t.Rounds)
        {
            Add(r["started_at"], Itms(r), "itms", "Final Testing round " + r["round_no"] + " started", r["started_by_name"]);
            Add(r["tested_at"], Itms(r), "test", "Final Testing round " + r["round_no"] + " result: " + (r["result"] ?? "none"), r["tested_by_name"], r["notes"] as string);
            Add(r["qc_at"], Itms(r), "qc", "Final QC decision in ITMS (round " + r["round_no"] + "): " + (r["qc_decision"] ?? "none"), r["qc_by_name"], r["qc_notes"] as string);
            Add(r["returned_at"], Itms(r), "itms", "Returned for correction (round " + r["round_no"] + ")" + (r["return_stage"] != null ? " to " + r["return_stage"] : ""), r["returned_by_name"]);
        }
        foreach (var e in t.ItmsEvents)
            Add(e["at"], Itms(e), "itms", "ITMS event: " + HubText.Plain(((string)e["event"]).ToUpperInvariant()).ToLowerInvariant(), e["actor_name"],
                string.Join(" ", new[] { e["old_value"] != null || e["new_value"] != null ? e["old_value"] + " -> " + e["new_value"] : "", e["reason"] as string }.Where(x => !string.IsNullOrWhiteSpace(x))));
        foreach (var c in t.StageChanges)
            Add(c["at"], Itms(c), "itms", "ITMS stage: " + (c["from_stage"] ?? "none") + " -> " + (c["to_stage"] ?? "none"), c["changed_by_name"]);
        foreach (var r in t.ReferencesSent.Where(r => (string)r["state"] == "SENT"))
            Add(r["sent_at"], "Hub", "record", "Reference sent to ITMS (" + r["integration_code"] + "): " + r["title"], r["created_by_name"], ItmsTraceability.KindLabel((string)r["kind"]));
        foreach (var c in t.Corrections)
            Add(c["recorded_at"], "Hub", "record", (string)c["kind"] == "HELD_RECORD_ATTACHED" ? "Held test records attached to this laptop" : "Resolution recorded for " + c["field"] + ": " + HubText.Plain((string)c["resolution"]).ToLowerInvariant(),
                c["recorded_by_name"], c["note"] as string);
        m.Sort((a, b) => string.CompareOrdinal(a.At, b.At));
        return m;
    }

    public static string Name(Dictionary<string, object> a) => (a["test_name"] as string ?? "").Length > 0 ? (string)a["test_name"] : (string)a["plain_test"];

    // ---------------------------------------------------------------- one record, held records

    public static async Task<Dictionary<string, object>> RecordAsync(NpgsqlConnection conn, long attemptId)
    {
        var a = (await Sql.RowsAsync(conn, null, "SELECT " + AttemptColumns + ", a.content_sha256, a.identity_key, a.system_uuid, a.board_serial, a.definitions_sha256, a.definition_version, a.utc_offset_minutes, jsonb_pretty(a.source_json) AS source_json FROM test_attempts a WHERE a.attempt_id = @a", ("a", attemptId))).FirstOrDefault();
        if (a == null) return null;
        a["conflicts"] = await Sql.RowsAsync(conn, null, "SELECT conflict_id, received_sha256, received_from, first_received_at, last_received_at, times_received, jsonb_pretty(received_json) AS received_json FROM test_attempt_conflicts WHERE event_id = @e ORDER BY conflict_id", ("e", Guid.Parse((string)a["event_id"])));
        a["deletions"] = await Sql.RowsAsync(conn, null, "SELECT event_id::text AS event_id, operator_name, received_from, received_at FROM test_attempt_deletions WHERE deletes_event_id = @e ORDER BY received_at", ("e", Guid.Parse((string)a["event_id"])));
        a["superseded"] = await Sql.RowsAsync(conn, null, "SELECT attempt_id, origin, source_ref, received_at FROM test_attempts WHERE superseded_by_attempt = @a ORDER BY attempt_id", ("a", attemptId));
        return a;
    }

    public static async Task<(List<Dictionary<string, object>> Rows, long Total)> HeldAsync(NpgsqlConnection conn, int size, int offset)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT min(a.attempt_id) AS attempt_id, upper(btrim(a.serial_number)) AS serial_number, max(a.manufacturer) AS manufacturer, max(a.model) AS model, count(*) AS records,
                     min(coalesce(a.completed_at, a.started_at)) AS first_at, max(coalesce(a.completed_at, a.started_at)) AS last_at, string_agg(DISTINCT a.origin, ', ') AS origins,
                     string_agg(DISTINCT coalesce(a.received_from, a.source_ref), ', ') AS sources,
                     (SELECT count(*) FROM laptops l WHERE a.serial_number <> '' AND l.serial_number <> '' AND upper(btrim(l.serial_number)) = upper(btrim(a.serial_number))) AS laptops_with_serial,
                     count(*) OVER () AS total
              FROM test_attempts a WHERE a.laptop_id IS NULL GROUP BY CASE WHEN a.serial_number = '' THEN 'attempt:' || a.attempt_id ELSE upper(btrim(a.serial_number)) END, a.serial_number
              ORDER BY max(a.received_at) DESC LIMIT @n OFFSET @o", ("n", size), ("o", offset));
        return (rows, rows.Count == 0 ? 0 : (long)rows[0]["total"]);
    }

    // ---------------------------------------------------------------- employee activity

    public sealed record ActivityFilter(string Who, string From, string To, string Test, string Result)
    {
        public static ActivityFilter Read(Func<string, string> q) => new((q("q") ?? "").Trim(), Day(q("from")), Day(q("to")), (q("test") ?? "").Trim(), TestAttemptStore.NormalStatus(q("result")));
        private static string Day(string s) => DateOnly.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        public string Query => string.Join("&", new[] { ("q", Who), ("from", From), ("to", To), ("test", Test), ("result", Result) }.Where(x => x.Item2.Length > 0).Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2)));
    }

    /// <summary>The employee references, employee numbers and names a search text stands for: itself, and the employees of the directory it matches (so a name finds records stored under the reference, and the other way round).</summary>
    public static async Task<(string[] Ids, string[] Names, List<Dictionary<string, object>> Directory)> PeopleAsync(NpgsqlConnection conn, string who)
    {
        var directory = await Sql.RowsAsync(conn, null,
            @"SELECT user_id, employee_number, name, active FROM users
              WHERE upper(user_id) = upper(@q) OR upper(coalesce(employee_number, '')) = upper(@q) OR lower(name) = lower(@q) OR (length(@q) >= 3 AND lower(name) LIKE '%' || lower(@like) || '%') ORDER BY name LIMIT 20",
            ("q", who), ("like", who.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")));
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { who };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { who };
        foreach (var d in directory)
        {
            ids.Add((string)d["user_id"]);
            if (d["employee_number"] is string n && n.Length > 0) ids.Add(n);
            names.Add((string)d["name"]);
        }
        return (ids.Select(i => i.ToUpperInvariant()).ToArray(), names.Select(n => n.ToLowerInvariant()).ToArray(), directory);
    }

    private const string ActivityWhere =
        @"a.superseded_by_attempt IS NULL AND a.kind IN ('TEST', 'REPAIR', 'QC_DECISION')
          AND (@from = '' OR coalesce(a.completed_at, a.started_at) >= (NULLIF(@from, '')::date)::timestamp AT TIME ZONE @tz)
          AND (@to = '' OR coalesce(a.completed_at, a.started_at) < ((NULLIF(@to, '')::date + 1))::timestamp AT TIME ZONE @tz)
          AND (@test = '' OR upper(a.test_id) = upper(@test) OR lower(a.test_name) LIKE '%' || lower(@test) || '%')
          AND (@result = '' OR a.status = @result)";

    private static (string, object)[] ActivityParams(ActivityFilter f, string tz, params (string, object)[] more) =>
        new (string, object)[] { ("from", f.From), ("to", f.To), ("test", f.Test), ("result", f.Result), ("tz", tz) }.Concat(more).ToArray();

    /// <summary>Everyone with test records in the period, in alphabetical order, each with plain totals. No order of merit.</summary>
    public static Task<List<Dictionary<string, object>>> PeopleTotalsAsync(NpgsqlConnection conn, ActivityFilter f, string tz, int size, int offset) =>
        Sql.RowsAsync(conn, null,
            @"SELECT coalesce(nullif(a.tester_employee_ref, ''), nullif(a.tester_employee_id, ''), '') AS who, min(a.tester_name) AS name, count(DISTINCT lower(a.tester_name)) AS names,
                     count(*) AS attempts, count(*) FILTER (WHERE a.status = 'PASS') AS pass, count(*) FILTER (WHERE a.status = 'FAIL') AS fail, count(*) FILTER (WHERE a.status = 'NOT_TESTED') AS not_tested,
                     count(*) FILTER (WHERE a.status NOT IN ('PASS', 'FAIL', 'NOT_TESTED')) AS other, count(DISTINCT a.laptop_id) AS laptops,
                     count(*) FILTER (WHERE a.attribution_level = 'PER_TEST') AS per_test, min(coalesce(a.completed_at, a.started_at)) AS first_at, max(coalesce(a.completed_at, a.started_at)) AS last_at,
                     count(*) OVER () AS total
              FROM test_attempts a WHERE " + ActivityWhere + @" AND (a.tester_name IS NOT NULL OR a.tester_employee_ref IS NOT NULL OR a.tester_employee_id IS NOT NULL)
              GROUP BY coalesce(nullif(a.tester_employee_ref, ''), nullif(a.tester_employee_id, ''), ''), CASE WHEN coalesce(nullif(a.tester_employee_ref, ''), nullif(a.tester_employee_id, '')) IS NULL THEN lower(a.tester_name) END
              ORDER BY lower(min(a.tester_name)), 1 LIMIT @n OFFSET @o", ActivityParams(f, tz, ("n", size), ("o", offset)));

    private const string Mine = "(upper(a.tester_employee_ref) = ANY(@ids) OR upper(a.tester_employee_id) = ANY(@ids) OR lower(a.tester_name) = ANY(@names))";

    public static Task<List<Dictionary<string, object>>> ActivityAttemptsAsync(NpgsqlConnection conn, ActivityFilter f, string tz, string[] ids, string[] names, int size, int offset) =>
        Sql.RowsAsync(conn, null, "SELECT " + AttemptColumns + ", count(*) OVER () AS total FROM test_attempts a WHERE " + Mine + " AND " + ActivityWhere +
            " ORDER BY coalesce(a.completed_at, a.started_at) DESC, a.attempt_id DESC LIMIT @n OFFSET @o", ActivityParams(f, tz, ("ids", ids), ("names", names), ("n", size), ("o", offset)));

    public static async Task<Dictionary<string, object>> ActivityTotalsAsync(NpgsqlConnection conn, ActivityFilter f, string tz, string[] ids, string[] names)
    {
        var r = (await Sql.RowsAsync(conn, null,
            @"SELECT count(*) AS attempts, count(DISTINCT a.laptop_id) AS laptops, count(DISTINCT a.laptop_id::text || '|' || coalesce(a.session_id, '')) FILTER (WHERE a.session_id IS NOT NULL) AS sessions,
                     count(*) FILTER (WHERE a.attribution_level = 'PER_TEST') AS per_test, count(*) FILTER (WHERE a.attribution_level = 'SESSION_OPERATOR') AS session_level,
                     count(*) FILTER (WHERE a.attribution_level = 'INSPECTION_LEVEL') AS inspection_level,
                     min(coalesce(a.completed_at, a.started_at)) AS first_at, max(coalesce(a.completed_at, a.started_at)) AS last_at
              FROM test_attempts a WHERE " + Mine + " AND " + ActivityWhere, ActivityParams(f, tz, ("ids", ids), ("names", names)))).First();
        r["by_status"] = await Sql.RowsAsync(conn, null, "SELECT a.status, count(*) AS n FROM test_attempts a WHERE " + Mine + " AND " + ActivityWhere + " GROUP BY a.status ORDER BY a.status", ActivityParams(f, tz, ("ids", ids), ("names", names)));
        r["names"] = await Sql.RowsAsync(conn, null,
            @"SELECT a.tester_name AS name, coalesce(a.tester_employee_ref, a.tester_employee_id, '') AS who, count(*) AS n, min(coalesce(a.completed_at, a.started_at)) AS first_at, max(coalesce(a.completed_at, a.started_at)) AS last_at
              FROM test_attempts a WHERE " + Mine + " AND " + ActivityWhere + " GROUP BY 1, 2 ORDER BY 4 LIMIT 50", ActivityParams(f, tz, ("ids", ids), ("names", names)));
        return r;
    }

    /// <summary>QC decisions, Final QC work and approvals of one person, from the Hub's own records and (by name only) from the stored ITMS answers.</summary>
    public static async Task<List<Dictionary<string, object>>> ActivityDecisionsAsync(NpgsqlConnection conn, ActivityFilter f, string tz, string[] ids, string[] names)
    {
        const string range = " AND (@from = '' OR {0} >= (NULLIF(@from, '')::date)::timestamp AT TIME ZONE @tz) AND (@to = '' OR {0} < ((NULLIF(@to, '')::date + 1))::timestamp AT TIME ZONE @tz)";
        string R(string col) => string.Format(CultureInfo.InvariantCulture, range, col);
        var p = new (string, object)[] { ("from", f.From), ("to", f.To), ("tz", tz), ("ids", ids), ("names", names) };
        return await Sql.RowsAsync(conn, null,
            @"SELECT * FROM (
                SELECT n.completed_at AS at, 'Hub' AS source, 'Departmental QC decision (sealed inspection)' AS action, n.outcome AS result, n.laptop_id::text AS laptop_id, n.serial_number, n.operator_name AS name,
                       '/dashboard/inspections/' || n.inspection_id AS link, 'IDENTIFIER' AS matched
                FROM inspections n WHERE n.is_latest AND n.mode = 'SOFTWARE_QC' AND (upper(n.operator_employee_ref) = ANY(@ids) OR upper(n.operator_employee_id) = ANY(@ids) OR lower(n.operator_name) = ANY(@names))" + R("n.completed_at") + @"
                UNION ALL
                SELECT q.performed_at, 'Hub', 'E-commerce Final QC performed', q.outcome, q.laptop_id::text, l.serial_number, q.employee_name, '/dashboard/trace/' || q.laptop_id, 'IDENTIFIER'
                FROM final_qc_checks q JOIN laptops l ON l.laptop_id = q.laptop_id WHERE (upper(q.employee_ref) = ANY(@ids) OR lower(q.employee_name) = ANY(@names))" + R("q.performed_at") + @"
                UNION ALL
                SELECT q.performed_at, 'Hub', 'E-commerce Final QC entered in the Hub (signed-in account)', q.outcome, q.laptop_id::text, l.serial_number, q.recorded_by_name, '/dashboard/trace/' || q.laptop_id, 'IDENTIFIER'
                FROM final_qc_checks q JOIN laptops l ON l.laptop_id = q.laptop_id WHERE (upper(q.recorded_by) = ANY(@ids) OR lower(q.recorded_by_name) = ANY(@names))" + R("q.performed_at") + @"
                UNION ALL
                SELECT ap.decided_at, 'Hub', 'Hardware change ' || lower(ap.decision), ap.decision, m.laptop_id::text, l.serial_number, ap.approver_name, '/dashboard/trace/' || m.laptop_id, 'IDENTIFIER'
                FROM material_change_approvals ap JOIN material_changes m ON m.change_id = ap.change_id JOIN laptops l ON l.laptop_id = m.laptop_id
                WHERE (upper(ap.approver) = ANY(@ids) OR lower(ap.approver_name) = ANY(@names))" + R("ap.decided_at") + @"
                UNION ALL
                SELECT x.decided_at, 'ITMS (' || h.integration_code || ')', 'Initial QC review in ITMS', coalesce(x.decision, ''), h.laptop_id::text, l.serial_number, x.decided_by_name, '/dashboard/trace/' || h.laptop_id, 'NAME'
                FROM itms_snapshot_reviews x JOIN itms_history_snapshots h ON h.snapshot_id = x.snapshot_id AND h.is_latest JOIN laptops l ON l.laptop_id = h.laptop_id
                WHERE lower(x.decided_by_name) = ANY(@names) AND x.decided_at IS NOT NULL" + R("x.decided_at") + @"
                UNION ALL
                SELECT x.tested_at, 'ITMS (' || h.integration_code || ')', 'Final Testing round ' || coalesce(x.round_no::text, '') || ' tested', coalesce(x.result, ''), h.laptop_id::text, l.serial_number, x.tested_by_name, '/dashboard/trace/' || h.laptop_id, 'NAME'
                FROM itms_snapshot_rounds x JOIN itms_history_snapshots h ON h.snapshot_id = x.snapshot_id AND h.is_latest JOIN laptops l ON l.laptop_id = h.laptop_id
                WHERE lower(x.tested_by_name) = ANY(@names) AND x.tested_at IS NOT NULL" + R("x.tested_at") + @"
                UNION ALL
                SELECT x.qc_at, 'ITMS (' || h.integration_code || ')', 'Final QC decision in ITMS (round ' || coalesce(x.round_no::text, '') || ')', coalesce(x.qc_decision, ''), h.laptop_id::text, l.serial_number, x.qc_by_name, '/dashboard/trace/' || h.laptop_id, 'NAME'
                FROM itms_snapshot_rounds x JOIN itms_history_snapshots h ON h.snapshot_id = x.snapshot_id AND h.is_latest JOIN laptops l ON l.laptop_id = h.laptop_id
                WHERE lower(x.qc_by_name) = ANY(@names) AND x.qc_at IS NOT NULL" + R("x.qc_at") + @"
              ) d ORDER BY at DESC LIMIT 300", p);
    }

    /// <summary>Inspection sessions a person worked in: the sessions of their test records, and the inspections they started or sealed.</summary>
    public static Task<List<Dictionary<string, object>>> ActivitySessionsAsync(NpgsqlConnection conn, ActivityFilter f, string tz, string[] ids, string[] names) =>
        Sql.RowsAsync(conn, null,
            @"SELECT a.laptop_id::text AS laptop_id, max(a.serial_number) AS serial_number, max(a.manufacturer || ' ' || a.model) AS laptop, a.session_id, max(a.session_number) AS session_number,
                     min(coalesce(a.completed_at, a.started_at)) AS first_at, max(coalesce(a.completed_at, a.started_at)) AS last_at, count(*) AS attempts,
                     count(*) FILTER (WHERE a.status = 'PASS') AS pass, count(*) FILTER (WHERE a.status = 'FAIL') AS fail, string_agg(DISTINCT a.department, ', ') AS departments
              FROM test_attempts a WHERE " + Mine + " AND " + ActivityWhere + @" AND a.laptop_id IS NOT NULL
              GROUP BY a.laptop_id, a.session_id ORDER BY max(coalesce(a.completed_at, a.started_at)) DESC LIMIT 200", ActivityParams(f, tz, ("ids", ids), ("names", names)));
}
