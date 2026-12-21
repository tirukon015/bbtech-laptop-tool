using System.Globalization;
using System.Text.Json;
using BBTech.Api.Data;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: test records, one per attempt (table test_attempts). The Laptop Tool uploads every journal row as an
/// event (POST /v2/laptops/test-events, docs/platform/TEST-EVENTS.md); this class stores them.
///
/// Rules:
///   - An event is stored once. The same event id with the same content_sha256 is "already present"; the same id
///     with other content is a CONFLICT: the stored row stays as it is and what arrived is kept in
///     test_attempt_conflicts for a person to compare.
///   - One bad event never fails the others: each is judged and stored on its own.
///   - A deletion is an event of its own. It is stored in test_attempt_deletions and names the attempt; the attempt
///     row is not changed.
///   - A laptop without a verified identity (identity_key null) is never guessed: the record is attached by its
///     serial number only when exactly one laptop has that serial number (and the manufacturer does not
///     contradict it). Otherwise it is kept without a laptop ("held") until an administrator attaches it.
///   - When the tool sends an attempt that the backfill had already copied from a sealed inspection, the copy is
///     linked to the tool's row (superseded) and no longer counted. Nothing is deleted.
/// </summary>
public static class TestAttemptStore
{
    public const int MaxEvents = TestEventBuilder.MaxPerRequest, MaxBodyBytes = 4 * 1024 * 1024;
    private static readonly string[] ToolOrigins = { TestEventOrigin.Live, TestEventOrigin.Journal, TestEventOrigin.Carrier };
    public const string ConflictReason = "An event with this id is already stored with different content.";

    /// <summary>A status as the Hub stores it: upper case, spaces as underscores ("NOT TESTED" becomes NOT_TESTED). Nothing is mapped to another status.</summary>
    public static string NormalStatus(string s) => (s ?? "").Trim().ToUpperInvariant().Replace(' ', '_');

    public static async Task<ApiReply> IngestAsync(NpgsqlConnection conn, UsbRow usb, string bodyText)
    {
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        if (bodyText == null) return ApiReply.Error(413, "TOO_LARGE", "The request is too large. Send fewer events.");
        Dictionary<string, object> body;
        try { body = LenientJson.ParseObject(bodyText); } catch (FormatException) { body = null; }
        if (body == null) return ApiReply.Error(400, "INVALID_JSON", "The request is not a JSON object.");
        if (body.GetValueOrDefault("format") as string != TestEventBuilder.Format) return ApiReply.Error(400, "INVALID_FORMAT", "format must be " + TestEventBuilder.Format + ".");
        if (body.GetValueOrDefault("events") is not List<object> events) return ApiReply.Error(400, "INVALID_REQUEST", "events must be a list.");
        if (events.Count > MaxEvents) return ApiReply.Error(413, "TOO_MANY", "At most " + MaxEvents + " events per request.");

        int accepted = 0, present = 0, held = 0;
        var rejected = new List<object>();
        void Reject(string id, string code, string reason) => rejected.Add(new Dictionary<string, object> { ["event_id"] = id, ["code"] = code, ["reason"] = reason });

        foreach (object item in events)
        {
            var e = item as Dictionary<string, object>;
            string rawId = e?.GetValueOrDefault("event_id") as string ?? "";
            string invalid = e == null ? "The event is not an object." : Validate(e);
            if (invalid != null) { Reject(rawId, "INVALID", invalid); continue; }
            try
            {
                var outcome = await StoreAsync(conn, usb, e);
                if (outcome == Outcome.Accepted || outcome == Outcome.AcceptedHeld) { accepted++; if (outcome == Outcome.AcceptedHeld) held++; }
                else if (outcome == Outcome.Present) present++;
                else Reject(rawId, "CONFLICT", ConflictReason);
            }
            catch (PostgresException ex) when (ex.SqlState is "22001" or "22021" or "22P02" or "22P05" or "23514")
            {
                // A value the database cannot hold (for example text with a zero character). About this event only.
                Reject(rawId, "INVALID", "The event has a value that cannot be stored.");
            }
        }

        await TraceLog.WriteAsync(conn, "TEST_EVENTS", "USB", ok: true, registrationId: usb.RegistrationId,
            detail: events.Count + " events: " + accepted + " accepted" + (held > 0 ? " (" + held + " held for review: laptop not identified)" : "") + ", " + present + " already present, " + rejected.Count + " rejected");
        return ApiReply.Ok(new Dictionary<string, object> { ["accepted"] = (long)accepted, ["already_present"] = (long)present, ["rejected"] = rejected });
    }

    private enum Outcome { Accepted, AcceptedHeld, Present, Conflict }

    private static string Str(Dictionary<string, object> m, string k) => m?.GetValueOrDefault(k) as string;
    private static string Trimmed(Dictionary<string, object> m, string k) { string v = Str(m, k); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }
    private static object Db(object v) => v ?? DBNull.Value;
    private static int? Int(Dictionary<string, object> m, string k) => m.GetValueOrDefault(k) is long n && n is >= int.MinValue and <= int.MaxValue ? (int)n : null;

    /// <summary>Why an event cannot be stored, in words for the USB's sync status; null when it can.</summary>
    private static string Validate(Dictionary<string, object> e)
    {
        if (!Guid.TryParse(Str(e, "event_id"), out _)) return "event_id must be a UUID.";
        string sha = Str(e, "content_sha256") ?? "";
        if (sha.Length != 64 || sha.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f'))) return "content_sha256 must be 64 lower-case hexadecimal characters.";
        if (e.GetValueOrDefault("deleted") is not bool deleted) return "deleted must be true or false.";
        if (deleted && !Guid.TryParse(Str(e, "deletes_event_id"), out _)) return "A deletion must name the event it deletes (deletes_event_id).";
        if (!deleted && e.GetValueOrDefault("deletes_event_id") != null) return "deletes_event_id is only for a deletion.";
        string testId = Str(e, "test_id") ?? "";
        if (testId.Trim().Length == 0 || testId.Length > 200) return "test_id is missing or too long.";
        string status = Str(e, "status") ?? "";
        if (status.Length is 0 or > 40 || status != NormalStatus(status) || status.Any(c => !(c is >= 'A' and <= 'Z' or '_'))) return "status must be one word in capital letters, as recorded.";
        if (!ToolOrigins.Contains(Str(e, "origin"))) return "origin must be LIVE, BACKFILL_JOURNAL or BACKFILL_CARRIER.";
        if (Str(e, "tester_source") is not ("PER_TEST" or "SESSION_OPERATOR")) return "tester_source must be PER_TEST or SESSION_OPERATOR.";
        if (e.GetValueOrDefault("tester") is not Dictionary<string, object>) return "tester is missing.";
        if (e.GetValueOrDefault("operator") is not (null or Dictionary<string, object>)) return "operator must be an object.";
        string started = Str(e, "started_at"), completed = Str(e, "completed_at");
        DateTime s = default, c = default;
        if (started != null && !RecordTime.TryParse(started, out s)) return "started_at must be a UTC time.";
        if (completed != null && !RecordTime.TryParse(completed, out c)) return "completed_at must be a UTC time.";
        if (started == null && completed == null) return "The event has neither completed_at nor started_at.";
        if ((completed != null ? c : s) > DateTime.UtcNow.AddDays(1)) return "The time of the event is in the future.";
        if (e.GetValueOrDefault("laptop") is not Dictionary<string, object> laptop) return "laptop is missing.";
        string method = Str(laptop, "identity_method") ?? "", key = Str(laptop, "identity_key");
        if (method == LaptopIdentityMethod.Unverified) { if (key != null) return "A laptop without a verified identity cannot have an identity_key."; }
        else if (method is not (LaptopIdentityMethod.Serial or LaptopIdentityMethod.SystemUuid or LaptopIdentityMethod.Board)) return "laptop.identity_method is not known.";
        else if (key == null || key.Trim().Length < 5 || key.Length > 200) return "laptop.identity_key is missing.";
        foreach (string k in new[] { "comment", "details" }) if ((Str(e, k) ?? "").Length > 20000) return k + " is too long.";
        foreach (string k in new[] { "test_name", "department", "session_id", "local_inspection_id", "tool_version", "usb_registration_id", "workstation_id", "department_code", "definitions_version" })
            if ((Str(e, k) ?? "").Length > 300) return k + " is too long.";
        if (!string.Equals(TestEventBuilder.ContentSha256(e), sha, StringComparison.Ordinal)) return "content_sha256 does not match the content of the event.";
        return null;
    }

    private static async Task<Outcome> StoreAsync(NpgsqlConnection conn, UsbRow usb, Dictionary<string, object> e)
    {
        var eventId = Guid.Parse(Str(e, "event_id"));
        string sha = Str(e, "content_sha256");
        string json = CanonicalJson.Write(e);
        bool deletion = (bool)e["deleted"];
        await using var tx = await conn.BeginTransactionAsync();

        // The id may be stored already, as an attempt or as a deletion: the same content is fine, other content is a conflict.
        async Task<Outcome?> KnownAsync()
        {
            string stored = await Sql.ScalarAsync(conn, tx,
                "SELECT content_sha256 FROM test_attempts WHERE event_id = @e UNION ALL SELECT content_sha256 FROM test_attempt_deletions WHERE event_id = @e LIMIT 1", ("e", eventId)) as string;
            if (stored == null) return null;
            if (stored == sha) return Outcome.Present;
            await Sql.ExecAsync(conn, tx,
                @"INSERT INTO test_attempt_conflicts (event_id, stored_sha256, received_sha256, received_from, received_json) VALUES (@e, @s, @r, @u, @j::jsonb)
                  ON CONFLICT (event_id, received_sha256) DO UPDATE SET last_received_at = now(), times_received = test_attempt_conflicts.times_received + 1",
                ("e", eventId), ("s", stored), ("r", sha), ("u", usb.RegistrationId), ("j", json));
            return Outcome.Conflict;
        }

        var known = await KnownAsync();
        if (known != null) { await tx.CommitAsync(); return known.Value; }

        var op = e.GetValueOrDefault("operator") as Dictionary<string, object>;
        if (deletion)
        {
            int added = await Sql.ExecAsync(conn, tx,
                @"INSERT INTO test_attempt_deletions (event_id, deletes_event_id, content_sha256, operator_employee_id, operator_name, usb_registration_id, received_from, source_json)
                  VALUES (@e, @d, @s, @oi, @on, @usb, @u, @j::jsonb) ON CONFLICT (event_id) DO NOTHING",
                ("e", eventId), ("d", Guid.Parse(Str(e, "deletes_event_id"))), ("s", sha), ("oi", Trimmed(op, "employee_id")), ("on", Trimmed(op, "name")),
                ("usb", Trimmed(e, "usb_registration_id")), ("u", usb.RegistrationId), ("j", json));
            var after = added > 0 ? Outcome.Accepted : await KnownAsync() ?? Outcome.Present;
            await tx.CommitAsync();
            return after;
        }

        var laptop = (Dictionary<string, object>)e["laptop"];
        var tester = (Dictionary<string, object>)e["tester"];
        DateTime? started = Str(e, "started_at") is string st && RecordTime.TryParse(st, out var sv) ? sv : null;
        DateTime? completed = Str(e, "completed_at") is string ct && RecordTime.TryParse(ct, out var cv) ? cv : null;
        string serial = Trimmed(laptop, "serial_number") ?? "", manufacturer = Trimmed(laptop, "manufacturer") ?? "", model = Trimmed(laptop, "model") ?? "";
        string method = Str(laptop, "identity_method"), key = Trimmed(laptop, "identity_key");

        Guid? laptopId; string state;
        if (key != null)
        {
            laptopId = (Guid)await Sql.ScalarAsync(conn, tx,
                @"INSERT INTO laptops (laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at)
                  VALUES (@id, @k, @m, @mf, @mo, @sn, @t, @t)
                  ON CONFLICT (identity_key) DO UPDATE SET last_seen_at = GREATEST(laptops.last_seen_at, EXCLUDED.last_seen_at)
                  RETURNING laptop_id",
                ("id", Guid.NewGuid()), ("k", key), ("m", method), ("mf", Cut(manufacturer, 120)), ("mo", Cut(model, 200)), ("sn", Cut(serial, 80)), ("t", completed ?? started.Value));
            state = "MATCHED";
        }
        else
        {
            laptopId = await LaptopBySerialAsync(conn, tx, serial, manufacturer);
            state = laptopId == null ? "HELD" : "MATCHED_BY_SERIAL";
        }

        string source = Str(e, "tester_source");
        Guid? sealedId = Guid.TryParse(Str(e, "sealed_inspection_id"), out var sg) ? sg : null;
        string testId = Str(e, "test_id").Trim(), status = Str(e, "status");
        object newId = await Sql.ScalarAsync(conn, tx,
            @"INSERT INTO test_attempts (event_id, content_sha256, laptop_id, identity_state, identity_key, identity_method, serial_number, system_uuid, board_serial, manufacturer, model,
                    test_id, test_name, kind, category, department, department_code, status, required, skip_allowed, definition_version, definitions_version, definitions_sha256, comment, details,
                    tester_employee_ref, tester_employee_id, tester_name, tester_department, tester_source, attribution_level, operator_employee_id, operator_name,
                    started_at, completed_at, utc_offset_minutes, local_inspection_id, sealed_inspection_id, inspection_id, session_id, session_number, sequence,
                    usb_registration_id, workstation_id, tool_version, origin, source_ref, received_from, source_json)
              VALUES (@e, @sha, @l, @is, @ik, @im, @sn, @su, @bs, @mf, @mo,
                    @t, @tn, @kind, @cat, @dep, @dc, @st, @req, @skip, @dv, @dsv, @dss, @com, @det,
                    @ter, @tei, @ten, @ted, @ts, @al, @oi, @on,
                    @sa, @ca, @off, @li, @si, @si, @ses, @sen, @seq,
                    @usb, @ws, @tv, @or, @src, @from, @j::jsonb)
              ON CONFLICT (event_id) DO NOTHING RETURNING attempt_id",
            ("e", eventId), ("sha", sha), ("l", Db(laptopId)), ("is", state), ("ik", key), ("im", method ?? ""), ("sn", serial), ("su", Trimmed(laptop, "system_uuid") ?? ""),
            ("bs", Trimmed(laptop, "board_serial") ?? ""), ("mf", manufacturer), ("mo", model),
            ("t", testId), ("tn", Trimmed(e, "test_name") ?? ""), ("kind", Trimmed(e, "kind") ?? TestEventKind.Of(testId)), ("cat", Trimmed(e, "category") ?? TestEventCategory.Of(testId)),
            ("dep", Trimmed(e, "department") ?? ""), ("dc", Trimmed(e, "department_code")), ("st", status),
            ("req", Db(e.GetValueOrDefault("required") as bool?)), ("skip", Db(e.GetValueOrDefault("skip_allowed") as bool?)), ("dv", Db(Int(e, "definition_version"))),
            ("dsv", Trimmed(e, "definitions_version")), ("dss", Trimmed(e, "definitions_sha256")), ("com", Str(e, "comment") ?? ""), ("det", Str(e, "details") ?? ""),
            ("ter", Trimmed(tester, "employee_ref")), ("tei", Trimmed(tester, "employee_id")), ("ten", Trimmed(tester, "name")), ("ted", Trimmed(tester, "department")),
            ("ts", source), ("al", source == "PER_TEST" ? "PER_TEST" : "SESSION_OPERATOR"), ("oi", Trimmed(op, "employee_id")), ("on", Trimmed(op, "name")),
            ("sa", Db(started)), ("ca", Db(completed)), ("off", Db(Int(e, "utc_offset_minutes"))), ("li", Trimmed(e, "local_inspection_id")), ("si", Db(sealedId)),
            ("ses", Trimmed(e, "session_id")), ("sen", Db(Int(e, "session_number"))), ("seq", Db(e.GetValueOrDefault("sequence") as long?)),
            ("usb", Trimmed(e, "usb_registration_id")), ("ws", Trimmed(e, "workstation_id")), ("tv", Trimmed(e, "tool_version")), ("or", Str(e, "origin")),
            ("src", "usb:" + usb.RegistrationId), ("from", usb.RegistrationId), ("j", json));
        if (newId == null)
        {
            // Another upload stored the same id a moment ago.
            var late = await KnownAsync() ?? Outcome.Present;
            await tx.CommitAsync();
            return late;
        }
        if (laptopId != null && completed != null) await SupersedeCopiesAsync(conn, tx, laptopId.Value, (long)newId, testId, completed.Value, status);
        await tx.CommitAsync();
        return state == "HELD" ? Outcome.AcceptedHeld : Outcome.Accepted;
    }

    private static string Cut(string s, int max) => s.Length > max ? s.Substring(0, max) : s;

    /// <summary>The test id a sealed inspection uses for a journal row: a repair row ("Repair:Keyboard") closes the test "Keyboard".</summary>
    public static string PlainTestId(string testId) => LifecycleEvents.IsRepair(testId) ? testId.Substring(LifecycleEvents.RepairPrefix.Length) : testId;

    /// <summary>
    /// A row the tool sent is the real attempt. A copy the backfill made of the same attempt (same laptop, test,
    /// completion time and status) is linked to it and is no longer counted. The copy stays as evidence.
    /// </summary>
    internal static Task<int> SupersedeCopiesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid laptopId, long toolAttempt, string testId, DateTime completed, string status) =>
        Sql.ExecAsync(conn, tx,
            @"UPDATE test_attempts SET superseded_by_attempt = @new
              WHERE laptop_id = @l AND origin IN ('BACKFILL_SEALED', 'BACKFILL_LEGACY') AND superseded_by_attempt IS NULL
                AND test_id IN (@t, @plain) AND completed_at = @c AND status = @s AND time_source = 'RECORDED'",
            ("new", toolAttempt), ("l", laptopId), ("t", testId), ("plain", PlainTestId(testId)), ("c", completed), ("s", status));

    /// <summary>
    /// The one laptop a serial number points to, or null. Null when no laptop or more than one has it, or when the
    /// manufacturer that came with the record is different from the laptop's: then nothing is attached.
    /// </summary>
    public static async Task<Guid?> LaptopBySerialAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string serial, string manufacturer)
    {
        serial = (serial ?? "").Trim();
        if (serial.Length < 4) return null;
        var found = await Sql.RowsAsync(conn, tx, "SELECT laptop_id, manufacturer FROM laptops WHERE serial_number <> '' AND upper(btrim(serial_number)) = upper(@s) LIMIT 2", ("s", serial));
        if (found.Count != 1) return null;
        string known = (found[0]["manufacturer"] as string ?? "").Trim();
        manufacturer = (manufacturer ?? "").Trim();
        if (known.Length > 0 && manufacturer.Length > 0 && !string.Equals(known, manufacturer, StringComparison.OrdinalIgnoreCase)) return null;
        return Guid.Parse((string)found[0]["laptop_id"]);
    }

    /// <summary>
    /// Held records whose serial number now points to exactly one laptop are attached to it. Run by the backfill and
    /// from the page of held records. Returns how many were attached.
    /// </summary>
    public static async Task<int> AttachHeldBySerialAsync(NpgsqlConnection conn)
    {
        int attached = 0;
        var groups = await Sql.RowsAsync(conn, null,
            "SELECT upper(btrim(serial_number)) AS serial, max(manufacturer) AS manufacturer, count(DISTINCT upper(manufacturer)) AS makers FROM test_attempts WHERE laptop_id IS NULL AND serial_number <> '' GROUP BY 1 LIMIT 2000");
        foreach (var g in groups)
        {
            if ((long)g["makers"] > 1) continue;
            var id = await LaptopBySerialAsync(conn, null, (string)g["serial"], g["manufacturer"] as string);
            if (id == null) continue;
            attached += await Sql.ExecAsync(conn, null,
                "UPDATE test_attempts SET laptop_id = @l, identity_state = 'MATCHED_BY_SERIAL' WHERE laptop_id IS NULL AND serial_number <> '' AND upper(btrim(serial_number)) = @s", ("l", id.Value), ("s", (string)g["serial"]));
        }
        return attached;
    }

    /// <summary>An administrator attaches one held record (and the other held records with the same serial number) to a laptop. Recorded as a correction event.</summary>
    public static async Task<ApiReply> AttachHeldAsync(NpgsqlConnection conn, long attemptId, Guid laptopId, string note, ServerUser by)
    {
        note = (note ?? "").Trim();
        if (note.Length < 3 || note.Length > 500) return ApiReply.Error(400, "NOTE_REQUIRED", "Say how you know which laptop these records belong to (3 to 500 characters).");
        await using var tx = await conn.BeginTransactionAsync();
        var row = (await Sql.RowsAsync(conn, tx, "SELECT event_id, serial_number FROM test_attempts WHERE attempt_id = @a AND laptop_id IS NULL FOR UPDATE", ("a", attemptId))).FirstOrDefault();
        if (row == null) return ApiReply.Error(404, "NOT_FOUND", "This record is not held any more.");
        var laptop = (await Sql.RowsAsync(conn, tx, "SELECT serial_number, manufacturer, model FROM laptops WHERE laptop_id = @l", ("l", laptopId))).FirstOrDefault();
        if (laptop == null) return ApiReply.Error(404, "NOT_FOUND", "This laptop is not known to the Hub.");
        string serial = (string)row["serial_number"];
        int n = serial.Length > 0
            ? await Sql.ExecAsync(conn, tx, "UPDATE test_attempts SET laptop_id = @l, identity_state = 'ATTACHED_BY_ADMIN' WHERE laptop_id IS NULL AND upper(btrim(serial_number)) = upper(btrim(@s))", ("l", laptopId), ("s", serial))
            : await Sql.ExecAsync(conn, tx, "UPDATE test_attempts SET laptop_id = @l, identity_state = 'ATTACHED_BY_ADMIN' WHERE attempt_id = @a", ("l", laptopId), ("a", attemptId));
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO correction_events (laptop_id, kind, field, hub_value, itms_value, resolution, note, reference, recorded_by, recorded_by_name)
              VALUES (@l, 'HELD_RECORD_ATTACHED', 'laptop', @hv, '', 'ATTACHED', @n, @ref, @by, @byn)",
            ("l", laptopId), ("hv", serial), ("n", note), ("ref", (string)row["event_id"]), ("by", by.UserId), ("byn", by.Name ?? ""));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "TEST_RECORDS_ATTACHED", "laptop:" + laptopId, "held", n + " records", note, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["attached"] = (long)n });
    }
}

/// <summary>One line in traceability_sync_log per exchange. Never holds a key or an address.</summary>
public static class TraceLog
{
    public static Task WriteAsync(NpgsqlConnection conn, string kind, string trigger, bool ok, string integrationCode = "", Guid? laptopId = null, string registrationId = "", string actor = "",
        string errorCategory = "", int? httpStatus = null, string sha256 = "", string detail = "", NpgsqlTransaction tx = null) =>
        Sql.ExecAsync(conn, tx,
            @"INSERT INTO traceability_sync_log (kind, trigger, integration_code, laptop_id, registration_id, actor, ok, error_category, http_status, sha256, detail)
              VALUES (@k, @t, @c, @l, @r, @a, @ok, @e, @h, @s, @d)",
            ("k", kind), ("t", trigger), ("c", integrationCode ?? ""), ("l", laptopId ?? (object)DBNull.Value), ("r", registrationId ?? ""), ("a", actor ?? ""), ("ok", ok),
            ("e", errorCategory ?? ""), ("h", httpStatus ?? (object)DBNull.Value), ("s", sha256 ?? ""), ("d", (detail ?? "").Length > 1000 ? detail.Substring(0, 1000) : detail ?? ""));
}

/// <summary>
/// 2.15.0: copies the tests of the inspections the Hub already holds into test_attempts, so older laptops have a
/// history too. Sources: every revision of every sealed inspection (record -> 'tests', origin BACKFILL_SEALED) and
/// the legacy table test_results (origin BACKFILL_LEGACY).
///
/// What it can and cannot know (also in docs/platform/TRACEABILITY.md):
///   - A sealed inspection holds the LAST result of each test, not the attempts before it. Earlier attempts of an
///     old inspection are not recoverable from the Hub; only the Laptop Tool's journal has them (it sends them as
///     BACKFILL_JOURNAL when the USB next synchronises).
///   - The tester is known per test only when the result carries "performed_by=Name|Reference|Department". Otherwise
///     the inspection's operator is shown, marked "Inspection level": the person who sealed the inspection, who may
///     or may not have done each test.
///   - A result that was carried forward into a later revision or inspection (same laptop, test, completion time and
///     status) is one attempt, stored once.
///
/// Safe to run again: every copied row has an id made from its source, so a second run stores nothing new. It works
/// in steps and remembers where it was, so a stopped run continues.
/// </summary>
public static class TraceBackfill
{
    private const long LockKey = 0x42425472616365;   // one step at a time, on every Hub process

    public static Guid DerivedId(string text)
    {
        byte[] b = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)).Take(16).ToArray();
        b[6] = (byte)((b[6] & 0x0F) | 0x50); b[8] = (byte)((b[8] & 0x3F) | 0x80);
        string h = Convert.ToHexString(b).ToLowerInvariant();
        return Guid.Parse(h.Substring(0, 8) + "-" + h.Substring(8, 4) + "-" + h.Substring(12, 4) + "-" + h.Substring(16, 4) + "-" + h.Substring(20, 12));
    }

    public static async Task<Dictionary<string, object>> LatestRunAsync(NpgsqlConnection conn) =>
        (await Sql.RowsAsync(conn, null, "SELECT * FROM traceability_backfill_runs ORDER BY run_id DESC LIMIT 1")).FirstOrDefault();

    public static Task<List<Dictionary<string, object>>> RunsAsync(NpgsqlConnection conn) =>
        Sql.RowsAsync(conn, null, "SELECT * FROM traceability_backfill_runs ORDER BY run_id DESC LIMIT 20");

    /// <summary>
    /// Starts a run, or continues the one that is not finished, and works for at most <paramref name="budget"/>.
    /// Returns the run. A run that did not finish in the time is PAUSED: calling this again continues it.
    /// </summary>
    public static async Task<Dictionary<string, object>> StepAsync(NpgsqlConnection conn, ServerUser by, TimeSpan budget, int batch = 200)
    {
        if (!(bool)await Sql.ScalarAsync(conn, null, "SELECT pg_try_advisory_lock(@k)", ("k", LockKey))) return await LatestRunAsync(conn);
        long runId = 0;
        try
        {
            var run = (await Sql.RowsAsync(conn, null, "SELECT * FROM traceability_backfill_runs WHERE state IN ('RUNNING', 'PAUSED') ORDER BY run_id DESC LIMIT 1")).FirstOrDefault();
            if (run == null)
            {
                runId = (long)await Sql.ScalarAsync(conn, null, "INSERT INTO traceability_backfill_runs (started_by, started_by_name) VALUES (@b, @n) RETURNING run_id", ("b", by?.UserId ?? ""), ("n", by?.Name ?? ""));
                await ServerAudit.WriteAsync(conn, null, by?.UserId ?? "", by?.Name ?? "", "TRACEABILITY_BACKFILL_STARTED", "run:" + runId, "", "", "", null);
            }
            else
            {
                runId = (long)run["run_id"];
                await Sql.ExecAsync(conn, null, "UPDATE traceability_backfill_runs SET state = 'RUNNING' WHERE run_id = @r", ("r", runId));
            }
            var until = DateTime.UtcNow + budget;
            bool finished = false;
            while (DateTime.UtcNow < until)
            {
                run = (await Sql.RowsAsync(conn, null, "SELECT * FROM traceability_backfill_runs WHERE run_id = @r", ("r", runId))).First();
                if (!(bool)run["sealed_done"]) { await SealedBatchAsync(conn, run, batch); continue; }
                if (!(bool)run["legacy_done"]) { await LegacyBatchAsync(conn, run, batch * 5); continue; }
                finished = true; break;
            }
            int attached = finished ? await TestAttemptStore.AttachHeldBySerialAsync(conn) : 0;
            await Sql.ExecAsync(conn, null, "UPDATE traceability_backfill_runs SET state = @s, finished_at = CASE WHEN @s = 'FINISHED' THEN now() ELSE NULL END WHERE run_id = @r",
                ("s", finished ? "FINISHED" : "PAUSED"), ("r", runId));
            run = (await Sql.RowsAsync(conn, null, "SELECT * FROM traceability_backfill_runs WHERE run_id = @r", ("r", runId))).First();
            await TraceLog.WriteAsync(conn, "BACKFILL", "MANUAL", ok: true, actor: by?.UserId ?? "",
                detail: "run " + runId + (finished ? " finished" : " paused") + ": " + run["imported"] + " imported, " + run["already_present"] + " already present, " + run["duplicates"] + " carried forward, " +
                        run["manual_review"] + " for review" + (attached > 0 ? ", " + attached + " held records attached by serial number" : ""));
            return run;
        }
        catch (Exception ex) when (ex is PostgresException or JsonException or FormatException or InvalidCastException)
        {
            if (runId > 0)
            {
                await Sql.ExecAsync(conn, null, "UPDATE traceability_backfill_runs SET state = 'FAILED', finished_at = now(), last_error = @e WHERE run_id = @r", ("r", runId), ("e", ex.GetType().Name + ": " + (ex.Message.Length > 300 ? ex.Message.Substring(0, 300) : ex.Message)));
                await TraceLog.WriteAsync(conn, "BACKFILL", "MANUAL", ok: false, actor: by?.UserId ?? "", errorCategory: "FAILED", detail: "run " + runId + " stopped: " + ex.GetType().Name);
            }
            return await LatestRunAsync(conn);
        }
        finally { await Sql.ExecAsync(conn, null, "SELECT pg_advisory_unlock(@k)", ("k", LockKey)); }
    }

    private sealed class Tally
    {
        public long Imported, Present, Duplicates, Covered, MissingDetails, MissingTester, Review;
        public readonly List<(string Kind, string Source, string Test, string Serial, string Note)> Items = new();
        public void Item(string kind, string source, string test, string serial, string note) { if (Items.Count < 5000) Items.Add((kind, source, test, serial, note)); }
    }

    private static async Task SaveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long runId, Tally t, string extraSet, params (string, object)[] extra)
    {
        foreach (var i in t.Items)
            await Sql.ExecAsync(conn, tx, "INSERT INTO traceability_backfill_items (run_id, kind, source_ref, test_id, serial_number, note) VALUES (@r, @k, @s, @t, @sn, @n)",
                ("r", runId), ("k", i.Kind), ("s", i.Source), ("t", i.Test), ("sn", i.Serial), ("n", i.Note));
        var p = new List<(string, object)>(extra) { ("r", runId), ("i", t.Imported), ("p", t.Present), ("d", t.Duplicates), ("c", t.Covered), ("md", t.MissingDetails), ("mt", t.MissingTester), ("mr", t.Review) };
        await Sql.ExecAsync(conn, tx,
            @"UPDATE traceability_backfill_runs SET imported = imported + @i, already_present = already_present + @p, duplicates = duplicates + @d, covered_by_tool = covered_by_tool + @c,
                     missing_details = missing_details + @md, missing_tester = missing_tester + @mt, manual_review = manual_review + @mr" + extraSet + " WHERE run_id = @r", p.ToArray());
    }

    private static string J(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool? B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static string N(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static object Db(object v) => v ?? DBNull.Value;

    /// <summary>The next revisions of sealed inspections, oldest first, each in the same transaction as the cursor that passes it.</summary>
    private static async Task SealedBatchAsync(NpgsqlConnection conn, Dictionary<string, object> run, int batch)
    {
        long runId = (long)run["run_id"];
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx,
            @"SELECT i.inspection_id, i.revision, i.laptop_id, i.identity_method, i.serial_number, i.manufacturer, i.model, i.department, i.department_code,
                     i.operator_name, i.operator_employee_id, i.operator_employee_ref, i.completed_at, i.tool_version, i.usb_registration_id,
                     i.test_definitions_version, i.test_definitions_sha256, (i.record -> 'tests')::text AS tests,
                     i.record -> 'laptop' ->> 'system_uuid' AS system_uuid, i.record -> 'laptop' ->> 'board_serial' AS board_serial, l.identity_key
              FROM inspections i LEFT JOIN laptops l ON l.laptop_id = i.laptop_id
              WHERE @first OR (i.inspection_id, i.revision) > (@id, @rev)
              ORDER BY i.inspection_id, i.revision LIMIT @n",
            ("first", run["cursor_inspection"] == null), ("id", run["cursor_inspection"] is string ci ? Guid.Parse(ci) : Guid.Empty), ("rev", run["cursor_revision"] ?? 0L), ("n", batch));
        if (rows.Count == 0)
        {
            await Sql.ExecAsync(conn, tx, "UPDATE traceability_backfill_runs SET sealed_done = true WHERE run_id = @r", ("r", runId));
            await tx.CommitAsync();
            return;
        }
        var t = new Tally();
        foreach (var r in rows) await SealedInspectionAsync(conn, tx, r, t);
        var last = rows[^1];
        await SaveAsync(conn, tx, runId, t, ", inspections_read = inspections_read + @n, cursor_inspection = @id, cursor_revision = @rev",
            ("n", (long)rows.Count), ("id", Guid.Parse((string)last["inspection_id"])), ("rev", last["revision"]));
        await tx.CommitAsync();
    }

    private static async Task SealedInspectionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Dictionary<string, object> r, Tally t)
    {
        var inspectionId = Guid.Parse((string)r["inspection_id"]); int revision = Convert.ToInt32(r["revision"], CultureInfo.InvariantCulture);
        string source = "inspection:" + inspectionId + "/" + revision, serial = (r["serial_number"] as string ?? "").Trim(), manufacturer = r["manufacturer"] as string ?? "";
        if (r["tests"] is not string testsText) return;
        using var doc = JsonDocument.Parse(testsText);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

        Guid? laptopId = r["laptop_id"] is string lid ? Guid.Parse(lid) : null;
        string state = "MATCHED";
        if (laptopId == null)
        {
            laptopId = await TestAttemptStore.LaptopBySerialAsync(conn, tx, serial, manufacturer);
            state = laptopId == null ? "HELD" : "MATCHED_BY_SERIAL";
            if (laptopId == null) { t.Review++; t.Item("MANUAL_REVIEW", source, "", serial, "The inspection has no verified laptop identity and its serial number does not point to exactly one laptop. Its tests are held until someone attaches them."); }
        }
        RecordTime.TryParse(r["completed_at"] as string ?? "", out DateTime inspectionDone);
        string opName = N(r["operator_name"] as string), opId = N(r["operator_employee_id"] as string), opRef = N(r["operator_employee_ref"] as string);

        foreach (var test in doc.RootElement.EnumerateArray())
        {
            string testId = N(J(test, "test_id"));
            if (testId == null) continue;
            string status = TestAttemptStore.NormalStatus(J(test, "status"));
            if (status.Length == 0) status = "NOT_TESTED";
            string details = J(test, "details") ?? "", comment = J(test, "comment") ?? "";
            bool timed = RecordTime.TryParse(J(test, "completed_at") ?? "", out DateTime done);
            if (!timed) done = inspectionDone;

            var by = InspectionSessions.PerformedBy(details);
            bool perTest = by.Name.Length > 0;

            // One attempt, however many revisions or later inspections carried it forward.
            string who = laptopId?.ToString() ?? "inspection:" + inspectionId;
            string keyText = timed ? who + "|" + testId + "|" + RecordTime.Utc(done) + "|" + status : "untimed|" + inspectionId + "|" + testId + "|" + status;
            Guid eventId = DerivedId("bbtech-sealed-attempt:" + keyText);
            object newId = await Sql.ScalarAsync(conn, tx,
                @"INSERT INTO test_attempts (event_id, content_sha256, laptop_id, identity_state, identity_key, identity_method, serial_number, system_uuid, board_serial, manufacturer, model,
                        test_id, test_name, kind, category, department, department_code, status, required, skip_allowed, definition_version, definitions_version, definitions_sha256, comment, details,
                        tester_employee_ref, tester_employee_id, tester_name, tester_department, tester_source, attribution_level, operator_employee_id, operator_name,
                        completed_at, time_source, inspection_id, inspection_revision, usb_registration_id, tool_version, origin, source_ref, source_json)
                  VALUES (@e, @sha, @l, @is, @ik, @im, @sn, @su, @bs, @mf, @mo,
                        @t, @tn, @kind, @cat, @dep, @dc, @st, @req, @skip, @dv, @dsv, @dss, @com, @det,
                        @ter, @tei, @ten, @ted, @ts, @al, @oi, @on,
                        @ca, @tsrc, @ins, @rev, @usb, @tv, 'BACKFILL_SEALED', @src, @j::jsonb)
                  ON CONFLICT (event_id) DO NOTHING RETURNING attempt_id",
                ("e", eventId), ("sha", Database.Sha256Hex(keyText + "|" + comment + "|" + details)), ("l", Db(laptopId)), ("is", state), ("ik", r["identity_key"]), ("im", r["identity_method"] as string ?? ""),
                ("sn", serial), ("su", r["system_uuid"] as string ?? ""), ("bs", r["board_serial"] as string ?? ""), ("mf", manufacturer), ("mo", r["model"] as string ?? ""),
                ("t", testId), ("tn", J(test, "name") ?? ""), ("kind", TestEventKind.Of(testId)), ("cat", TestEventCategory.Of(testId)), ("dep", r["department"] as string ?? ""), ("dc", N(r["department_code"] as string)),
                ("st", status), ("req", Db(B(test, "mandatory"))), ("skip", Db(B(test, "skip_allowed"))),
                ("dv", test.TryGetProperty("definition_version", out var dv) && dv.ValueKind == JsonValueKind.Number && dv.TryGetInt32(out int dvn) ? dvn : DBNull.Value),
                ("dsv", r["test_definitions_version"] == null ? null : Convert.ToString(r["test_definitions_version"], CultureInfo.InvariantCulture)), ("dss", N(r["test_definitions_sha256"] as string)),
                ("com", comment), ("det", details),
                ("ter", perTest ? N(by.EmployeeRef) : opRef), ("tei", perTest ? null : opId), ("ten", perTest ? by.Name : opName), ("ted", perTest ? N(by.Department) : N(r["department"] as string)),
                ("ts", perTest ? "PER_TEST" : "INSPECTION_OPERATOR"), ("al", perTest ? "PER_TEST" : "INSPECTION_LEVEL"), ("oi", opId), ("on", opName),
                ("ca", done), ("tsrc", timed ? "RECORDED" : "INSPECTION"), ("ins", inspectionId), ("rev", revision), ("usb", N(r["usb_registration_id"] as string)), ("tv", N(r["tool_version"] as string)),
                ("src", source + "#" + testId), ("j", test.GetRawText()));
            if (newId == null)
            {
                string stored = await Sql.ScalarAsync(conn, tx, "SELECT source_ref FROM test_attempts WHERE event_id = @e", ("e", eventId)) as string;
                // Counted the same on every run: a result first seen in this revision is "already present", one carried forward from an earlier one is a duplicate.
                if (stored != source + "#" + testId) { t.Duplicates++; continue; }
                t.Present++;
            }
            else t.Imported++;
            if (!timed) t.MissingDetails++;
            if (!perTest) t.MissingTester++;
            if (newId == null) continue;
            if (!perTest && opName == null && opId == null && opRef == null) t.Item("MISSING_TESTER", source, testId, serial, "Neither the test nor the inspection names a person.");
            if (!timed) t.Item("MISSING_DETAILS", source, testId, serial, "The test has no time of its own. The time the inspection was completed is shown, marked as such.");
            if (laptopId != null && timed)
            {
                // The tool may have sent this attempt itself already: then this copy is kept but not counted.
                object tool = await Sql.ScalarAsync(conn, tx,
                    @"SELECT attempt_id FROM test_attempts WHERE laptop_id = @l AND origin IN ('LIVE', 'BACKFILL_JOURNAL', 'BACKFILL_CARRIER') AND completed_at = @c AND status = @s
                        AND test_id IN (@t, @rep) ORDER BY attempt_id LIMIT 1",
                    ("l", laptopId.Value), ("c", done), ("s", status), ("t", testId), ("rep", LifecycleEvents.RepairPrefix + testId));
                if (tool != null)
                {
                    await Sql.ExecAsync(conn, tx, "UPDATE test_attempts SET superseded_by_attempt = @n WHERE attempt_id = @a", ("n", (long)tool), ("a", (long)newId));
                    t.Covered++;
                }
            }
        }
    }

    /// <summary>The legacy table test_results (the server of before the platform). Usually empty.</summary>
    private static async Task LegacyBatchAsync(NpgsqlConnection conn, Dictionary<string, object> run, int batch)
    {
        long runId = (long)run["run_id"];
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx,
            @"SELECT t.record_id, t.user_id, t.operator_name, t.department_code, t.test_id, t.test_name, t.status, t.notes, t.details, t.tested_at, t.app_version, t.deleted_at,
                     d.serial_number, d.manufacturer, d.model
              FROM test_results t JOIN devices d ON d.device_id = t.device_id
              WHERE @first OR t.record_id > @after ORDER BY t.record_id LIMIT @n",
            ("first", run["cursor_legacy"] == null), ("after", run["cursor_legacy"] ?? ""), ("n", batch));
        if (rows.Count == 0)
        {
            await Sql.ExecAsync(conn, tx, "UPDATE traceability_backfill_runs SET legacy_done = true WHERE run_id = @r", ("r", runId));
            await tx.CommitAsync();
            return;
        }
        var t = new Tally();
        foreach (var r in rows)
        {
            string recordId = (string)r["record_id"], source = "test_results:" + recordId, serial = (r["serial_number"] as string ?? "").Trim(), testId = (string)r["test_id"];
            string status = TestAttemptStore.NormalStatus(r["status"] as string);
            RecordTime.TryParse(r["tested_at"] as string ?? "", out DateTime done);
            Guid? laptopId = await TestAttemptStore.LaptopBySerialAsync(conn, tx, serial, r["manufacturer"] as string);
            string name = N(r["operator_name"] as string), user = N(r["user_id"] as string);
            if (name == null && user == null) t.MissingTester++;   // counted on every run, like the other figures
            Guid eventId = DerivedId("bbtech-legacy-attempt:" + recordId);
            object newId = await Sql.ScalarAsync(conn, tx,
                @"INSERT INTO test_attempts (event_id, content_sha256, laptop_id, identity_state, identity_method, serial_number, manufacturer, model,
                        test_id, test_name, kind, category, department_code, status, comment, details,
                        tester_employee_id, tester_name, tester_source, attribution_level, operator_employee_id, operator_name,
                        completed_at, tool_version, origin, source_ref)
                  VALUES (@e, @sha, @l, @is, '', @sn, @mf, @mo, @t, @tn, @kind, @cat, @dc, @st, @com, @det, @tei, @ten, 'LEGACY_OPERATOR', 'SESSION_OPERATOR', @tei, @ten, @ca, @tv, 'BACKFILL_LEGACY', @src)
                  ON CONFLICT (event_id) DO NOTHING RETURNING attempt_id",
                ("e", eventId), ("sha", Database.Sha256Hex(source + "|" + status + "|" + RecordTime.Utc(done))), ("l", Db(laptopId)), ("is", laptopId == null ? "HELD" : "MATCHED_BY_SERIAL"),
                ("sn", serial), ("mf", r["manufacturer"] as string ?? ""), ("mo", r["model"] as string ?? ""), ("t", testId), ("tn", r["test_name"] as string ?? ""),
                ("kind", TestEventKind.Of(testId)), ("cat", TestEventCategory.Of(testId)), ("dc", N(r["department_code"] as string)), ("st", status),
                ("com", r["notes"] as string ?? ""), ("det", r["details"] as string ?? ""), ("tei", user), ("ten", name), ("ca", done), ("tv", N(r["app_version"] as string)), ("src", source));
            if (newId == null) { t.Present++; continue; }
            t.Imported++;
            if (laptopId == null) { t.Review++; t.Item("MANUAL_REVIEW", source, testId, serial, "The serial number of this older record does not point to exactly one laptop. It is held until someone attaches it."); }
            if (r["deleted_at"] != null)
                await Sql.ExecAsync(conn, tx,
                    "INSERT INTO test_attempt_deletions (event_id, deletes_event_id, content_sha256, received_from) VALUES (@e, @d, @s, 'backfill') ON CONFLICT (event_id) DO NOTHING",
                    ("e", DerivedId("bbtech-legacy-attempt-deleted:" + recordId)), ("d", eventId), ("s", Database.Sha256Hex("deleted|" + source)));
            if (laptopId != null)
            {
                object tool = await Sql.ScalarAsync(conn, tx,
                    @"SELECT attempt_id FROM test_attempts WHERE laptop_id = @l AND origin IN ('LIVE', 'BACKFILL_JOURNAL', 'BACKFILL_CARRIER') AND completed_at = @c AND status = @s AND test_id = @t ORDER BY attempt_id LIMIT 1",
                    ("l", laptopId.Value), ("c", done), ("s", status), ("t", testId));
                if (tool != null) { await Sql.ExecAsync(conn, tx, "UPDATE test_attempts SET superseded_by_attempt = @n WHERE attempt_id = @a", ("n", (long)tool), ("a", (long)newId)); t.Covered++; }
            }
        }
        await SaveAsync(conn, tx, runId, t, ", legacy_rows_read = legacy_rows_read + @n, cursor_legacy = @c", ("n", (long)rows.Count), ("c", (string)rows[^1]["record_id"]));
        await tx.CommitAsync();
    }
}
