using System.Globalization;
using System.Text.Json;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: what ITMS knows about a laptop, fetched on demand and kept beside the Hub's own records.
///
/// Which ITMS website: only the connections this laptop's own submissions went to (itms_submissions of its
/// inspections), or a connection a Super Admin linked by hand. The Hub never asks another environment on its own.
///
/// Which ITMS laptop: an answer's laptop is taken as this laptop only when one of the inspections ITMS reviewed for
/// it is one of this laptop's requests, or ITMS holds the same hardware serial number, or it is the ITMS laptop an
/// administrator linked. Anything else in the answer is ignored.
///
/// Ownership: ITMS values are stored as ITMS values (itms_history_snapshots and its child tables) and shown with
/// their source. They never overwrite a Hub value. Where both hold a value (serial number, brand, model) and they
/// differ, both are shown; a person can record what was decided (correction_events), which changes neither.
/// </summary>
public static class ItmsTraceability
{
    public sealed record FetchResult(bool Ok, string Error, int Laptops, int Changed, int HttpStatus)
    {
        public string Text => Ok
            ? Laptops == 0 ? "ITMS answered: it has no laptop for this serial number or for the inspections sent from this laptop."
                : Changed == 0 ? "ITMS answered. Nothing changed since the last time." : "ITMS answered. The ITMS history below is up to date."
            : Error == "NOT_SUPPORTED" ? "This ITMS does not provide this yet." : ItmsApi.ErrorText(Error);
    }

    /// <summary>The ITMS connections of one laptop: those its submissions went to and those linked by hand, each with its state.</summary>
    public static Task<List<Dictionary<string, object>>> ConnectionsOfAsync(NpgsqlConnection conn, Guid laptopId) =>
        Sql.RowsAsync(conn, null,
            @"WITH codes AS (
                SELECT DISTINCT s.integration_code AS code, 'SUBMISSION' AS via FROM inspections n JOIN itms_submissions s ON s.request_id = n.itms_request_id
                WHERE n.laptop_id = @l AND n.itms_request_id IS NOT NULL AND s.integration_code <> ''
                UNION SELECT DISTINCT k.integration_code, 'LINK' FROM itms_laptop_links k WHERE k.laptop_id = @l)
              SELECT c.code, min(c.via) AS via, coalesce(i.name, c.code) AS name, coalesce(i.environment, '') AS environment, coalesce(i.enabled, false) AS enabled,
                     (i.code IS NOT NULL AND i.archived_at IS NULL) AS present,
                     (SELECT max(h.last_fetched_at) FROM itms_history_snapshots h WHERE h.laptop_id = @l AND h.integration_code = c.code) AS last_fetched_at,
                     (SELECT g.at FROM traceability_sync_log g WHERE g.laptop_id = @l AND g.integration_code = c.code AND g.kind = 'ITMS_FETCH' ORDER BY g.log_id DESC LIMIT 1) AS last_asked_at,
                     (SELECT g.ok FROM traceability_sync_log g WHERE g.laptop_id = @l AND g.integration_code = c.code AND g.kind = 'ITMS_FETCH' ORDER BY g.log_id DESC LIMIT 1) AS last_ok,
                     (SELECT g.error_category FROM traceability_sync_log g WHERE g.laptop_id = @l AND g.integration_code = c.code AND g.kind = 'ITMS_FETCH' ORDER BY g.log_id DESC LIMIT 1) AS last_error,
                     (SELECT g.detail FROM traceability_sync_log g WHERE g.laptop_id = @l AND g.integration_code = c.code AND g.kind = 'ITMS_FETCH' ORDER BY g.log_id DESC LIMIT 1) AS last_detail
              FROM codes c LEFT JOIN integrations i ON i.code = c.code AND i.kind = 'ITMS'
              GROUP BY c.code, i.name, i.environment, i.enabled, i.code, i.archived_at ORDER BY c.code", ("l", laptopId));

    private static async Task<List<string>> RequestIdsAsync(NpgsqlConnection conn, Guid laptopId, string code) =>
        (await Sql.RowsAsync(conn, null,
            @"SELECT DISTINCT n.itms_request_id::text AS id FROM inspections n JOIN itms_submissions s ON s.request_id = n.itms_request_id
              WHERE n.laptop_id = @l AND s.integration_code = @c AND n.itms_request_id IS NOT NULL LIMIT 200", ("l", laptopId), ("c", code))).Select(r => (string)r["id"]).ToList();

    private static string S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => null,
    } : null;
    private static bool? B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static object T(JsonElement e, string name) =>
        S(e, name) is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t.UtcDateTime : DBNull.Value;
    private static object I(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : DBNull.Value;
    private static (object Id, object Name) Person(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.Object) return (DBNull.Value, DBNull.Value);
        return ((object)S(p, "id") ?? DBNull.Value, (object)S(p, "name") ?? DBNull.Value);
    }
    private static IEnumerable<JsonElement> List(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static object N(string s) => (object)s ?? DBNull.Value;
    private static string Same(string s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>
    /// Asks one ITMS connection about one laptop and stores the answer. <paramref name="manualStockId"/> is set only
    /// when a Super Admin links the laptop by hand: then the connection need not be one of the laptop's submissions.
    /// Every call, answered or not, is written to traceability_sync_log.
    /// </summary>
    public static async Task<FetchResult> RefreshAsync(NpgsqlConnection conn, HttpClient http, Guid laptopId, string code, string trigger, ServerUser by, CancellationToken ct, string manualStockId = null)
    {
        string actor = by?.UserId ?? "";
        async Task<FetchResult> Fail(string error, int status = 0, string detail = "")
        {
            await TraceLog.WriteAsync(conn, "ITMS_FETCH", trigger, ok: false, integrationCode: code, laptopId: laptopId, actor: actor, errorCategory: error, httpStatus: status == 0 ? null : status, detail: detail.Length > 0 ? detail : ItmsApi.ErrorText(error));
            return new FetchResult(false, error, 0, 0, status);
        }

        var laptop = (await Sql.RowsAsync(conn, null, "SELECT serial_number, manufacturer, model FROM laptops WHERE laptop_id = @l", ("l", laptopId))).FirstOrDefault();
        if (laptop == null) return new FetchResult(false, "NO_CONNECTION", 0, 0, 0);
        var site = await ItmsApi.SiteAsync(conn, code);
        if (site == null) return await Fail("NO_CONNECTION");
        if (!(bool)site["enabled"]) return await Fail("DISABLED");
        manualStockId = string.IsNullOrWhiteSpace(manualStockId) ? null : manualStockId.Trim();
        var own = await ConnectionsOfAsync(conn, laptopId);
        if (manualStockId == null && !own.Any(c => (string)c["code"] == code)) return await Fail("WRONG_CONNECTION");

        var requestIds = await RequestIdsAsync(conn, laptopId, code);
        var links = await Sql.RowsAsync(conn, null, "SELECT device_id::text AS device_id, stock_id, matched_by FROM itms_laptop_links WHERE laptop_id = @l AND integration_code = @c ORDER BY link_id", ("l", laptopId), ("c", code));
        string serial = ((string)laptop["serial_number"]).Trim();
        Guid? askDevice = manualStockId == null && links.Count > 0 ? Guid.Parse((string)links[0]["device_id"]) : null;
        if (manualStockId == null && askDevice == null && requestIds.Count == 0 && serial.Length == 0)
            return await Fail("WRONG_CONNECTION", 0, "The laptop has neither a serial number nor a submission to ask ITMS about.");

        var answer = await ItmsTraceabilityApi.HistoryAsync(http, site, askDevice, manualStockId, manualStockId == null && serial.Length > 0 ? serial : null, manualStockId == null ? requestIds : null, ct);
        if (!answer.Ok) return await Fail(answer.Error, answer.HttpStatus);

        JsonDocument doc;
        try { doc = JsonDocument.Parse(answer.Json); } catch (JsonException) { return await Fail("UNEXPECTED", answer.HttpStatus, "The answer was not JSON."); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || B(root, "success") != true || !root.TryGetProperty("laptops", out var laptops) || laptops.ValueKind != JsonValueKind.Array)
                return await Fail("UNEXPECTED", answer.HttpStatus, "The answer did not have the expected form.");

            var known = links.Select(k => (string)k["device_id"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mine = requestIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            int taken = 0, changed = 0, ignored = 0;
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var l in laptops.EnumerateArray())
            {
                if (!Guid.TryParse(S(l, "device_id"), out var deviceId)) { ignored++; continue; }
                string stock = S(l, "stock_id") ?? "";
                string matched =
                    List(l, "inspection_reviews").Any(r => S(r, "request_id") is string rid && mine.Contains(rid)) ? "REQUEST_ID" :
                    serial.Length > 0 && Same(S(l, "hw_serial")) == Same(serial) ? "SERIAL" :
                    manualStockId != null && Same(stock) == Same(manualStockId) ? "MANUAL" :
                    known.Contains(deviceId.ToString()) ? (string)links.First(k => string.Equals((string)k["device_id"], deviceId.ToString(), StringComparison.OrdinalIgnoreCase))["matched_by"] : null;
                if (matched == null) { ignored++; continue; }
                taken++;
                await Sql.ExecAsync(conn, tx,
                    @"INSERT INTO itms_laptop_links (laptop_id, integration_code, device_id, stock_id, matched_by, linked_by) VALUES (@l, @c, @d, @s, @m, @by)
                      ON CONFLICT (laptop_id, integration_code, device_id) DO UPDATE SET stock_id = EXCLUDED.stock_id, last_confirmed_at = now()",
                    ("l", laptopId), ("c", code), ("d", deviceId), ("s", stock), ("m", matched), ("by", matched == "MANUAL" ? actor : ""));
                if (await StoreSnapshotAsync(conn, tx, laptopId, code, (string)site["environment"], deviceId, root, l, trigger, actor)) changed++;
            }

            // Inspections ITMS has received but not registered as a laptop yet: only the ones that are this laptop's.
            await Sql.ExecAsync(conn, tx, "UPDATE itms_unregistered_requests SET still_unregistered = false WHERE laptop_id = @l AND integration_code = @c", ("l", laptopId), ("c", code));
            foreach (var u in List(root, "unregistered_requests"))
            {
                if (S(u, "request_id") is not string rid || !mine.Contains(rid) || !Guid.TryParse(rid, out var requestId)) continue;
                var by2 = Person(u, "decided_by");
                await Sql.ExecAsync(conn, tx,
                    @"INSERT INTO itms_unregistered_requests (laptop_id, integration_code, request_id, received_at, queue_status, decision, decided_by_id, decided_by_name, decided_at, rejection_reason)
                      VALUES (@l, @c, @r, @ra, @q, @d, @bi, @bn, @da, @rr)
                      ON CONFLICT (laptop_id, integration_code, request_id) DO UPDATE SET received_at = EXCLUDED.received_at, queue_status = EXCLUDED.queue_status, decision = EXCLUDED.decision,
                            decided_by_id = EXCLUDED.decided_by_id, decided_by_name = EXCLUDED.decided_by_name, decided_at = EXCLUDED.decided_at, rejection_reason = EXCLUDED.rejection_reason,
                            fetched_at = now(), still_unregistered = true",
                    ("l", laptopId), ("c", code), ("r", requestId), ("ra", T(u, "received_at")), ("q", S(u, "queue_status") ?? ""), ("d", N(S(u, "decision"))), ("bi", by2.Id), ("bn", by2.Name),
                    ("da", T(u, "decided_at")), ("rr", S(u, "rejection_reason") ?? ""));
            }
            await TraceLog.WriteAsync(conn, "ITMS_FETCH", trigger, ok: true, integrationCode: code, laptopId: laptopId, actor: actor, httpStatus: answer.HttpStatus, sha256: Database.Sha256Hex(answer.Json),
                detail: taken + " ITMS laptop" + (taken == 1 ? "" : "s") + " for this laptop, " + changed + " changed since the last answer" + (ignored > 0 ? ", " + ignored + " other laptops in the answer ignored" : ""), tx: tx);
            await tx.CommitAsync(ct);
            return new FetchResult(true, "", taken, changed, answer.HttpStatus);
        }
    }

    /// <summary>Stores one laptop of an answer. An answer equal to the latest stored one only moves last_fetched_at. Returns whether a new snapshot was stored.</summary>
    private static async Task<bool> StoreSnapshotAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid laptopId, string code, string environment, Guid deviceId, JsonElement root, JsonElement l, string trigger, string actor)
    {
        string raw = l.GetRawText(), sha = Database.Sha256Hex(raw + "|final_qc_required=" + S(root, "final_qc_required"));
        var latest = (await Sql.RowsAsync(conn, tx, "SELECT snapshot_id, sha256 FROM itms_history_snapshots WHERE laptop_id = @l AND integration_code = @c AND device_id = @d AND is_latest FOR UPDATE",
            ("l", laptopId), ("c", code), ("d", deviceId))).FirstOrDefault();
        if (latest != null && (string)latest["sha256"] == sha)
        {
            await Sql.ExecAsync(conn, tx, "UPDATE itms_history_snapshots SET last_fetched_at = now() WHERE snapshot_id = @s", ("s", (long)latest["snapshot_id"]));
            return false;
        }
        if (latest != null) await Sql.ExecAsync(conn, tx, "UPDATE itms_history_snapshots SET is_latest = false WHERE snapshot_id = @s", ("s", (long)latest["snapshot_id"]));
        long id = (long)await Sql.ScalarAsync(conn, tx,
            @"INSERT INTO itms_history_snapshots (laptop_id, integration_code, environment, device_id, sha256, fetched_by, trigger, itms_generated_at, stock_id, hw_serial, system_uuid, board_serial,
                    device_name, model_number, brand, model, itms_stage, lifecycle_stage, channel, registered_at, updated_at, removed, final_qc_required, final_qc_approved, shipment_status, answer)
              VALUES (@l, @c, @env, @d, @sha, @by, @tr, @gen, @stock, @hs, @su, @bs, @dn, @mn, @br, @mo, @st, @ls, @ch, @reg, @upd, @rem, @fr, @fa, @ship, @j::jsonb) RETURNING snapshot_id",
            ("l", laptopId), ("c", code), ("env", environment ?? ""), ("d", deviceId), ("sha", sha), ("by", actor), ("tr", trigger), ("gen", T(root, "generated_at")), ("stock", S(l, "stock_id") ?? ""),
            ("hs", N(S(l, "hw_serial"))), ("su", N(S(l, "system_uuid"))), ("bs", N(S(l, "board_serial"))), ("dn", S(l, "device_name") ?? ""), ("mn", S(l, "model_number") ?? ""),
            ("br", N(S(l, "brand"))), ("mo", N(S(l, "model"))), ("st", S(l, "itms_stage") ?? ""), ("ls", N(S(l, "lifecycle_stage"))), ("ch", N(S(l, "channel"))), ("reg", T(l, "registered_at")),
            ("upd", T(l, "updated_at")), ("rem", B(l, "removed") ?? false), ("fr", (object)B(root, "final_qc_required") ?? DBNull.Value), ("fa", (object)B(l, "final_qc_approved") ?? DBNull.Value),
            ("ship", S(l, "shipment_status") ?? ""), ("j", raw));

        int n = 0;
        foreach (var r in List(l, "inspection_reviews"))
        {
            var by = Person(r, "decided_by");
            await Sql.ExecAsync(conn, tx,
                @"INSERT INTO itms_snapshot_reviews (snapshot_id, ordinal, request_id, request_no, received_at, registered_from, overall_result, tested_by, queue_status, decision, decided_by_id, decided_by_name, decided_at, rejection_reason)
                  VALUES (@s, @o, @r, @no, @ra, @rf, @res, @tb, @q, @d, @bi, @bn, @da, @rr)",
                ("s", id), ("o", n++), ("r", Guid.TryParse(S(r, "request_id"), out var rid) ? rid : DBNull.Value), ("no", S(r, "request_no") ?? ""), ("ra", T(r, "received_at")),
                ("rf", (object)B(r, "registered_from") ?? DBNull.Value), ("res", S(r, "overall_result") ?? ""), ("tb", S(r, "tested_by") ?? ""), ("q", S(r, "queue_status") ?? ""),
                ("d", N(S(r, "decision"))), ("bi", by.Id), ("bn", by.Name), ("da", T(r, "decided_at")), ("rr", S(r, "rejection_reason") ?? ""));
        }
        n = 0;
        foreach (var r in List(l, "final_rounds"))
        {
            var started = Person(r, "started_by"); var tester = Person(r, "assigned_tester"); var approver = Person(r, "assigned_approver");
            var tested = Person(r, "tested_by"); var qc = Person(r, "qc_by"); var returned = Person(r, "returned_by");
            await Sql.ExecAsync(conn, tx,
                @"INSERT INTO itms_snapshot_rounds (snapshot_id, ordinal, check_id, round_no, status, source, tool_record_id, started_at, started_by_id, started_by_name, assigned_tester_id, assigned_tester_name,
                        assigned_approver_id, assigned_approver_name, result, tested_by_id, tested_by_name, tested_at, tool_tested_at, notes, issues, qc_decision, qc_by_id, qc_by_name, qc_at, qc_notes,
                        return_stage, returned_by_id, returned_by_name, returned_at, closed_reason)
                  VALUES (@s, @o, @ck, @no, @st, @src, @tr, @sa, @sbi, @sbn, @ati, @atn, @aai, @aan, @res, @tbi, @tbn, @ta, @tta, @notes, @iss, @qd, @qbi, @qbn, @qa, @qn, @rs, @rbi, @rbn, @rat, @cr)",
                ("s", id), ("o", n), ("ck", S(r, "check_id") ?? ""), ("no", I(r, "round_no")), ("st", S(r, "status") ?? ""), ("src", S(r, "source") ?? ""), ("tr", N(S(r, "tool_record_id"))),
                ("sa", T(r, "started_at")), ("sbi", started.Id), ("sbn", started.Name), ("ati", tester.Id), ("atn", tester.Name), ("aai", approver.Id), ("aan", approver.Name),
                ("res", N(S(r, "result"))), ("tbi", tested.Id), ("tbn", tested.Name), ("ta", T(r, "tested_at")), ("tta", T(r, "tool_tested_at")), ("notes", S(r, "notes") ?? ""), ("iss", Words(r, "issues")),
                ("qd", N(S(r, "qc_decision"))), ("qbi", qc.Id), ("qbn", qc.Name), ("qa", T(r, "qc_at")), ("qn", S(r, "qc_notes") ?? ""), ("rs", N(S(r, "return_stage"))),
                ("rbi", returned.Id), ("rbn", returned.Name), ("rat", T(r, "returned_at")), ("cr", N(S(r, "closed_reason"))));
            int k = 0;
            foreach (var item in List(r, "items"))
                await Sql.ExecAsync(conn, tx,
                    "INSERT INTO itms_snapshot_round_items (snapshot_id, round_ordinal, ordinal, item_key, label, item_group, allow_na, answer, remark) VALUES (@s, @r, @o, @k, @l, @g, @na, @a, @rem)",
                    ("s", id), ("r", n), ("o", k++), ("k", S(item, "key") ?? ""), ("l", S(item, "label") ?? ""), ("g", S(item, "group") ?? ""), ("na", (object)B(item, "allow_na") ?? DBNull.Value),
                    ("a", N(S(item, "answer"))), ("rem", N(S(item, "remark"))));
            n++;
        }
        n = 0;
        foreach (var e in List(l, "events"))
        {
            var actorOf = Person(e, "actor");
            await Sql.ExecAsync(conn, tx,
                "INSERT INTO itms_snapshot_events (snapshot_id, ordinal, itms_event_id, event, at, actor_id, actor_name, old_value, new_value, reason, check_id) VALUES (@s, @o, @id, @e, @at, @ai, @an, @ov, @nv, @r, @ck)",
                ("s", id), ("o", n++), ("id", S(e, "id") ?? ""), ("e", S(e, "event") ?? ""), ("at", T(e, "at")), ("ai", actorOf.Id), ("an", actorOf.Name), ("ov", N(S(e, "old_value"))),
                ("nv", N(S(e, "new_value"))), ("r", N(S(e, "reason"))), ("ck", N(S(e, "check_id"))));
        }
        n = 0;
        foreach (var c in List(l, "stage_changes"))
        {
            var who = Person(c, "changed_by");
            await Sql.ExecAsync(conn, tx,
                "INSERT INTO itms_snapshot_stage_changes (snapshot_id, ordinal, itms_change_id, from_stage, to_stage, changed_by_id, changed_by_name, at) VALUES (@s, @o, @id, @f, @t, @bi, @bn, @at)",
                ("s", id), ("o", n++), ("id", S(c, "id") ?? ""), ("f", N(S(c, "from"))), ("t", N(S(c, "to"))), ("bi", who.Id), ("bn", who.Name), ("at", T(c, "at")));
        }
        n = 0;
        foreach (var h in List(l, "hub_references"))
            await Sql.ExecAsync(conn, tx, "INSERT INTO itms_snapshot_references (snapshot_id, ordinal, reference_id, kind, title, received_at) VALUES (@s, @o, @id, @k, @t, @at)",
                ("s", id), ("o", n++), ("id", S(h, "reference_id") ?? ""), ("k", S(h, "kind") ?? ""), ("t", S(h, "title") ?? ""), ("at", T(h, "received_at")));
        return true;
    }

    /// <summary>A value ITMS may send as text or as a list of texts, as one text.</summary>
    private static string Words(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Array => string.Join("; ", v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText())),
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => v.GetRawText(),
        };
    }

    // ---------------------------------------------------------------- conflicts and their recorded resolutions

    public sealed record Conflict(string Field, string Label, string HubValue, string ItmsValue, string Connection, string FetchedAt, bool Blocking);

    public static readonly (string Code, string Label)[] Resolutions =
    {
        ("HUB_CORRECT", "The Hub's value is correct (read from the hardware)"),
        ("ITMS_CORRECT", "The ITMS value is correct"),
        ("BOTH_VALID", "Both are valid (for example a catalogue name and a detected name)"),
        ("UNDER_INVESTIGATION", "Not decided yet: under investigation"),
    };

    /// <summary>
    /// Values both systems hold that differ, from the latest stored ITMS answers. The serial number is a conflict
    /// (the same laptop cannot have two); brand and model are shown as a difference between the ITMS catalogue and
    /// what the tool detected.
    /// </summary>
    public static List<Conflict> ConflictsOf(Dictionary<string, object> laptop, IEnumerable<Dictionary<string, object>> snapshots)
    {
        var list = new List<Conflict>();
        foreach (var s in snapshots)
        {
            string code = (string)s["integration_code"], at = s["last_fetched_at"] as string;
            void Compare(string field, string label, string hub, string itms, bool blocking, bool contains = false)
            {
                if (string.IsNullOrWhiteSpace(hub) || string.IsNullOrWhiteSpace(itms)) return;
                string a = Same(hub), b = Same(itms);
                if (a == b || (contains && (a.Contains(b) || b.Contains(a)))) return;
                list.Add(new Conflict(field, label, hub.Trim(), itms.Trim(), code, at, blocking));
            }
            Compare("hw_serial", "Serial number", laptop["serial_number"] as string, s["hw_serial"] as string, true);
            Compare("brand", "Brand", laptop["manufacturer"] as string, s["brand"] as string, false, contains: true);
            Compare("model", "Model", laptop["model"] as string, s["model"] as string, false, contains: true);
        }
        return list;
    }

    /// <summary>Records what a person decided about a difference. Neither value is changed, in the Hub or in ITMS.</summary>
    public static async Task<ApiReply> RecordResolutionAsync(NpgsqlConnection conn, Guid laptopId, string code, string field, string resolution, string note, ServerUser by)
    {
        note = (note ?? "").Trim();
        if (!Resolutions.Any(r => r.Code == resolution)) return ApiReply.Error(400, "INVALID_RESOLUTION", "Choose what was decided.");
        if (note.Length < 3 || note.Length > 1000) return ApiReply.Error(400, "NOTE_REQUIRED", "Write how it was decided (3 to 1000 characters).");
        var laptop = (await Sql.RowsAsync(conn, null, "SELECT serial_number, manufacturer, model FROM laptops WHERE laptop_id = @l", ("l", laptopId))).FirstOrDefault();
        if (laptop == null) return ApiReply.Error(404, "NOT_FOUND", "This laptop is not known to the Hub.");
        var snaps = await Sql.RowsAsync(conn, null, "SELECT integration_code, hw_serial, brand, model, last_fetched_at FROM itms_history_snapshots WHERE laptop_id = @l AND integration_code = @c AND is_latest", ("l", laptopId), ("c", code ?? ""));
        var conflict = ConflictsOf(laptop, snaps).FirstOrDefault(c => c.Field == field);
        if (conflict == null) return ApiReply.Error(409, "NO_CONFLICT", "The two values do not differ any more. Nothing was recorded.");
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO correction_events (laptop_id, kind, field, hub_value, itms_value, integration_code, resolution, note, recorded_by, recorded_by_name)
              VALUES (@l, 'CONFLICT_RESOLUTION', @f, @h, @i, @c, @r, @n, @by, @byn)",
            ("l", laptopId), ("f", field), ("h", conflict.HubValue), ("i", conflict.ItmsValue), ("c", code), ("r", resolution), ("n", note), ("by", by.UserId), ("byn", by.Name ?? ""));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "TRACE_CONFLICT_RESOLUTION", "laptop:" + laptopId, conflict.HubValue + " (Hub) / " + conflict.ItmsValue + " (ITMS)", resolution, field + ": " + note, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new());
    }

    // ---------------------------------------------------------------- references sent to ITMS

    public static string KindLabel(string kind) => kind switch
    {
        "inspection_history" => "Inspection history", "investigation" => "Investigation", "issue" => "Issue", "final_testing" => "Final Testing", "qc" => "QC", "note" => "Note", _ => kind,
    };

    /// <summary>Exactly what would be sent, for the confirmation page and for the sending itself. Null with a reason when it cannot be sent.</summary>
    public static async Task<(Dictionary<string, object> Fields, Dictionary<string, object> Site, string Error)> BuildReferenceAsync(NpgsqlConnection conn, Guid laptopId, string code, string deviceId, string kind, string title, string note, ServerUser by)
    {
        title = (title ?? "").Trim(); note = (note ?? "").Trim();
        if (!ItmsTraceabilityApi.ReferenceKinds.Contains(kind)) return (null, null, "Choose what kind of reference this is.");
        if (title.Length < 3 || title.Length > 200) return (null, null, "Give the reference a title (3 to 200 characters).");
        if (note.Length > 1000) return (null, null, "The note is too long (at most 1000 characters).");
        if (!Guid.TryParse(deviceId, out var device)) return (null, null, "Choose the ITMS laptop.");
        var site = await ItmsApi.SiteAsync(conn, code);
        if (site == null) return (null, null, ItmsApi.ErrorText("NO_CONNECTION"));
        if (!(bool)site["enabled"]) return (null, null, ItmsApi.ErrorText("DISABLED"));
        var link = (await Sql.RowsAsync(conn, null, "SELECT stock_id FROM itms_laptop_links WHERE laptop_id = @l AND integration_code = @c AND device_id = @d", ("l", laptopId), ("c", code), ("d", device))).FirstOrDefault();
        if (link == null) return (null, null, "This laptop is not linked to that ITMS laptop on this ITMS website. Refresh the ITMS history first. Nothing was sent.");
        string url = DashboardPages.PublicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? DashboardPages.PublicBaseUrl.TrimEnd('/') + "/dashboard/trace/" + laptopId : "";
        var fields = new Dictionary<string, object>
        {
            ["device_id"] = device.ToString(), ["stock_id"] = (string)link["stock_id"], ["kind"] = kind, ["title"] = title,
            ["hub_record"] = "laptop:" + laptopId, ["hub_name"] = "BBTech Inspection Hub", ["sent_by"] = by.Name ?? by.UserId,
        };
        if (note.Length > 0) fields["note"] = note;
        if (url.Length > 0) fields["url"] = url;
        return (fields, site, null);
    }

    /// <summary>
    /// Sends one reference, on a Super Admin's confirmation. <paramref name="shownEnvironment"/> is the environment
    /// the confirmation page showed: when the connection points elsewhere by now, nothing is sent.
    /// The same reference (same laptop, destination and content) is made once: sending it again reuses its id, which
    /// ITMS answers with "already recorded".
    /// </summary>
    public static async Task<ApiReply> SendReferenceAsync(NpgsqlConnection conn, HttpClient http, Guid laptopId, string code, string deviceId, string shownEnvironment, string kind, string title, string note, ServerUser by, CancellationToken ct)
    {
        var (fields, site, error) = await BuildReferenceAsync(conn, laptopId, code, deviceId, kind, title, note, by);
        if (error != null) return ApiReply.Error(409, "NOT_SENT", error);
        string environment = (string)site["environment"];
        if (!string.Equals(environment, shownEnvironment ?? "", StringComparison.Ordinal))
        {
            await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "ITMS_REFERENCE_REFUSED", "laptop:" + laptopId, shownEnvironment ?? "", environment, "connection " + code + ": the environment is not the one that was confirmed", null);
            return ApiReply.Error(409, "WRONG_ENVIRONMENT", "This connection now points to another environment (" + HubText.Plain(environment) + ") than the one you confirmed. Nothing was sent. Open the page again and check where it goes.");
        }
        var device = Guid.Parse((string)fields["device_id"]);
        string content = Database.Sha256Hex(string.Join("\n", code, fields["device_id"], kind, fields["title"], fields.GetValueOrDefault("note") ?? "", fields.GetValueOrDefault("url") ?? ""));
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO hub_references_sent (reference_id, laptop_id, integration_code, environment, device_id, stock_id, kind, title, note, url, hub_record, content_sha256, created_by, created_by_name)
              VALUES (@id, @l, @c, @env, @d, @s, @k, @t, @n, @u, @hr, @sha, @by, @byn) ON CONFLICT (laptop_id, integration_code, device_id, content_sha256) DO NOTHING",
            ("id", Guid.NewGuid()), ("l", laptopId), ("c", code), ("env", environment), ("d", device), ("s", (string)fields["stock_id"]), ("k", kind), ("t", (string)fields["title"]),
            ("n", fields.GetValueOrDefault("note") as string ?? ""), ("u", fields.GetValueOrDefault("url") as string ?? ""), ("hr", (string)fields["hub_record"]), ("sha", content), ("by", by.UserId), ("byn", by.Name ?? ""));
        var row = (await Sql.RowsAsync(conn, null, "SELECT reference_id, state, environment FROM hub_references_sent WHERE laptop_id = @l AND integration_code = @c AND device_id = @d AND content_sha256 = @sha",
            ("l", laptopId), ("c", code), ("d", device), ("sha", content))).First();
        string referenceId = (string)row["reference_id"];
        if ((string)row["environment"] != environment)
            return ApiReply.Error(409, "WRONG_ENVIRONMENT", "This reference was made for another environment (" + HubText.Plain((string)row["environment"]) + "). Nothing was sent.");
        if ((string)row["state"] == "SENT") return ApiReply.Ok(new() { ["reference_id"] = referenceId, ["already_sent"] = true });

        fields["reference_id"] = referenceId;
        fields["sent_at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var answer = await ItmsTraceabilityApi.SendReferenceAsync(http, site, fields, ct);
        await Sql.ExecAsync(conn, null,
            @"UPDATE hub_references_sent SET attempts = attempts + 1, state = @st, sent_at = CASE WHEN @ok THEN now() ELSE sent_at END, itms_received_at = @ra, already_recorded = @ar, last_error = @e WHERE reference_id = @id",
            ("st", answer.Ok ? "SENT" : "FAILED"), ("ok", answer.Ok), ("ra", answer.ReceivedAt != null && DateTimeOffset.TryParse(answer.ReceivedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ra) ? ra.UtcDateTime : DBNull.Value),
            ("ar", answer.Ok ? answer.AlreadyRecorded : DBNull.Value), ("e", answer.Error ?? ""), ("id", Guid.Parse(referenceId)));
        await TraceLog.WriteAsync(conn, "ITMS_REFERENCE", "MANUAL", ok: answer.Ok, integrationCode: code, laptopId: laptopId, actor: by.UserId, errorCategory: answer.Error, httpStatus: answer.HttpStatus == 0 ? null : answer.HttpStatus,
            detail: "reference " + referenceId + " (" + kind + ")" + (answer.Ok ? answer.AlreadyRecorded ? ": ITMS had it already" : ": received by ITMS" : ": not received"));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, answer.Ok ? "ITMS_REFERENCE_SENT" : "ITMS_REFERENCE_FAILED", "laptop:" + laptopId, "", code + " (" + environment + ")",
            kind + ": " + (string)fields["title"] + (answer.Ok ? "" : " / " + answer.Error), null);
        if (!answer.Ok) return ApiReply.Error(502, answer.Error, answer.Error == "NOT_SUPPORTED" ? "This ITMS does not provide this yet. Nothing was stored in ITMS." : ItmsApi.ErrorText(answer.Error) + " Nothing was stored in ITMS.");
        return ApiReply.Ok(new() { ["reference_id"] = referenceId, ["already_recorded"] = answer.AlreadyRecorded });
    }

    // ---------------------------------------------------------------- the scheduled refresh

    public const int MaxPerRun = 20;

    /// <summary>
    /// The scheduled refresh: for every connection where a Super Admin switched it on and whose interval has passed,
    /// asks ITMS about at most <see cref="MaxPerRun"/> laptops (those with recent activity or still in an open stage,
    /// the longest not asked first). After a failure of the connection itself it waits longer each time (up to a
    /// day). It only reads: nothing is ever sent to ITMS from here.
    /// </summary>
    public static async Task<int> ScheduledAsync(NpgsqlConnection conn, HttpClient http, ILogger log, CancellationToken ct)
    {
        int asked = 0;
        var sites = await Sql.RowsAsync(conn, null,
            @"SELECT code, trace_refresh_minutes, trace_refresh_failures FROM integrations
              WHERE kind = 'ITMS' AND enabled AND archived_at IS NULL AND base_url <> '' AND trace_refresh_enabled
                AND (trace_refresh_last_at IS NULL OR trace_refresh_last_at + make_interval(mins => trace_refresh_minutes) <= now())
                AND (trace_refresh_not_before IS NULL OR trace_refresh_not_before <= now()) ORDER BY code");
        foreach (var site in sites)
        {
            string code = (string)site["code"];
            var laptops = await Sql.RowsAsync(conn, null,
                @"WITH mine AS (
                    SELECT DISTINCT n.laptop_id FROM inspections n JOIN itms_submissions s ON s.request_id = n.itms_request_id
                    WHERE s.integration_code = @c AND n.laptop_id IS NOT NULL AND s.outcome IN ('RECEIVED', 'ALREADY_RECEIVED')
                    UNION SELECT laptop_id FROM itms_laptop_links WHERE integration_code = @c)
                  SELECT m.laptop_id, (SELECT max(h.last_fetched_at) FROM itms_history_snapshots h WHERE h.laptop_id = m.laptop_id AND h.integration_code = @c) AS fetched
                  FROM mine m JOIN laptops l ON l.laptop_id = m.laptop_id
                  WHERE l.last_seen_at > now() - interval '30 days'
                     OR EXISTS (SELECT 1 FROM itms_history_snapshots h WHERE h.laptop_id = m.laptop_id AND h.integration_code = @c AND h.is_latest AND NOT h.removed AND h.shipment_status = 'not_shipped')
                  ORDER BY fetched NULLS FIRST, m.laptop_id LIMIT @n", ("c", code), ("n", MaxPerRun));
            bool siteFailed = false;
            foreach (var l in laptops)
            {
                if (ct.IsCancellationRequested) return asked;
                var r = await RefreshAsync(conn, http, Guid.Parse((string)l["laptop_id"]), code, "SCHEDULED", null, ct);
                asked++;
                if (!r.Ok && r.Error is "UNAUTHORIZED" or "UNREACHABLE" or "TIMEOUT" or "NOT_SUPPORTED" or "SERVER_ERROR" or "BLOCKED_ADDRESS" or "NO_KEY" or "UNEXPECTED") { siteFailed = true; break; }
            }
            if (siteFailed)
            {
                int failures = (int)(long)site["trace_refresh_failures"] + 1;
                double wait = Math.Min(24 * 60, (long)site["trace_refresh_minutes"] * Math.Pow(2, Math.Min(failures, 6)));
                await Sql.ExecAsync(conn, null, "UPDATE integrations SET trace_refresh_failures = @f, trace_refresh_last_at = now(), trace_refresh_not_before = now() + make_interval(mins => @w) WHERE code = @c",
                    ("f", failures), ("w", (int)wait), ("c", code));
                log.LogWarning("Scheduled ITMS history refresh for connection {Code} stopped after a failure; next try in {Minutes} minutes.", code, (int)wait);
            }
            else
                await Sql.ExecAsync(conn, null, "UPDATE integrations SET trace_refresh_failures = 0, trace_refresh_last_at = now(), trace_refresh_not_before = NULL WHERE code = @c", ("c", code));
        }
        return asked;
    }

    /// <summary>Super Admin: switch the scheduled refresh of one connection on or off and set its interval.</summary>
    public static async Task<ApiReply> SetScheduleAsync(NpgsqlConnection conn, string code, bool enabled, string minutesText, ServerUser by)
    {
        if (!int.TryParse(minutesText, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes < 30 || minutes > 10080)
            return ApiReply.Error(400, "INVALID_INTERVAL", "The interval must be between 30 minutes and 7 days (10080 minutes).");
        var old = (await Sql.RowsAsync(conn, null, "SELECT trace_refresh_enabled, trace_refresh_minutes FROM integrations WHERE code = @c AND kind = 'ITMS' AND archived_at IS NULL", ("c", code))).FirstOrDefault();
        if (old == null) return ApiReply.Error(404, "NOT_FOUND", "This connection does not exist.");
        await Sql.ExecAsync(conn, null, "UPDATE integrations SET trace_refresh_enabled = @e, trace_refresh_minutes = @m, trace_refresh_failures = 0, trace_refresh_not_before = NULL WHERE code = @c", ("e", enabled), ("m", minutes), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "ITMS_HISTORY_REFRESH_SET", "connection:" + code, ((bool)old["trace_refresh_enabled"] ? "on" : "off") + ", every " + old["trace_refresh_minutes"] + " min",
            (enabled ? "on" : "off") + ", every " + minutes + " min", "", null);
        return ApiReply.Ok(new());
    }
}
