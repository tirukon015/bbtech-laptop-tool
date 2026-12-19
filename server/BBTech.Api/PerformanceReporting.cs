using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Employee performance reporting (2.9.0): the second outgoing integration, separate from ITMS in every way (its own
/// connections, credentials, endpoint, activation, tests, queue, retries and history). The figures are the Hub's own,
/// computed by <see cref="EmployeePerformance"/> with the rules of the Performance page; nothing is scored, weighted or
/// invented. One delivery is one closed reporting period for one connection, with a snapshot of exactly what is sent and
/// an idempotency key, so a retry is byte for byte the same request and a period is never reported twice by accident.
/// </summary>
public static class PerformanceReporting
{
    public const string Schema = "bbtech.employee-performance/1";
    public const string MaxAttemptsKey = "performance.max_attempts";
    public const int DefaultMaxAttempts = 10;
    public static readonly string[] Periods = { "DAILY", "WEEKLY", "MONTHLY" };

    /// <summary>The period of the given kind that contains the day. Weeks start on Monday.</summary>
    public static (DateOnly Start, DateOnly End) PeriodOf(string kind, DateOnly day)
    {
        switch (kind)
        {
            case "DAILY": return (day, day.AddDays(1));
            case "WEEKLY": { var s = day.AddDays(-(((int)day.DayOfWeek + 6) % 7)); return (s, s.AddDays(7)); }
            case "MONTHLY": { var s = new DateOnly(day.Year, day.Month, 1); return (s, s.AddMonths(1)); }
            default: throw new ArgumentException("Unknown period kind.", nameof(kind));
        }
    }

    public static async Task<DateTime> LocalNowAsync(NpgsqlConnection conn, string tz) =>
        (DateTime)await Sql.ScalarAsync(conn, null, "SELECT (now() AT TIME ZONE @tz)", ("tz", tz));

    private static double? PassRate(long passed, long failed) => passed + failed == 0 ? null : Math.Round(100.0 * passed / (passed + failed), 1);
    private static long L(object v) => Convert.ToInt64(v ?? 0L, CultureInfo.InvariantCulture);

    /// <summary>What one delivery sends. Only employees the Hub knows are listed; inspections that name no known employee are counted, never guessed.</summary>
    public static async Task<(string Json, int Employees)> BuildAsync(NpgsqlConnection conn, Dictionary<string, object> connection, string kind, DateOnly start, string tz, Guid deliveryId, int revision)
    {
        var (from, to) = PeriodOf(kind, start);
        var (prevFrom, prevTo) = PeriodOf(kind, from.AddDays(-1));
        var rows = await EmployeePerformance.RankingAsync(conn, new ReportPeriod("custom", from, to), tz);
        var previous = (await EmployeePerformance.RankingAsync(conn, new ReportPeriod("custom", prevFrom, prevTo), tz))
            .Where(r => r["emp_id"] is string && r["known"] is true).ToDictionary(r => (string)r["emp_id"], StringComparer.Ordinal);
        bool names = (bool)connection["report_names"], departments = (bool)connection["report_departments"];
        var deps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (departments)
            foreach (var d in await Sql.RowsAsync(conn, null, "SELECT ud.user_id, d.name FROM user_departments ud JOIN departments d ON d.code = ud.department_code ORDER BY d.sort_order, d.name"))
                (deps.TryGetValue((string)d["user_id"], out var l) ? l : deps[(string)d["user_id"]] = new List<string>()).Add((string)d["name"]);

        var list = new JsonArray(); long unattributed = 0;
        foreach (var r in rows)
        {
            if (r["emp_id"] is not string emp || r["known"] is not true) { unattributed += L(r["inspections"]); continue; }
            long passed = L(r["passed"]), failed = L(r["failed"]);
            var e = new JsonObject
            {
                ["record_id"] = Database.Sha256Hex("bbtech.performance.record/1|" + emp + "|" + kind + "|" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ["employee_id"] = r["employee_number"] as string ?? "",
                ["employee_ref"] = emp,
            };
            if (names) e["name"] = r["name"] as string ?? "";
            if (departments) e["departments"] = new JsonArray((deps.GetValueOrDefault(emp) ?? new List<string>()).Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
            e["total_inspections"] = L(r["inspections"]); e["passed"] = passed; e["failed"] = failed; e["incomplete"] = L(r["incomplete"]);
            e["pass_rate"] = PassRate(passed, failed); e["unique_laptops"] = L(r["unique_laptops"]); e["active_days"] = L(r["active_days"]);
            var pr = previous.GetValueOrDefault(emp);
            e["previous_period"] = new JsonObject
            {
                ["total_inspections"] = L(pr?["inspections"]), ["passed"] = L(pr?["passed"]), ["failed"] = L(pr?["failed"]), ["incomplete"] = L(pr?["incomplete"]),
                ["pass_rate"] = pr == null ? null : PassRate(L(pr["passed"]), L(pr["failed"])),
            };
            list.Add(e);
        }
        var doc = new JsonObject
        {
            ["schema"] = Schema,
            ["source"] = "BBTech Inspection Hub",
            ["delivery_id"] = deliveryId.ToString(),
            ["revision"] = revision,
            ["period"] = new JsonObject
            {
                ["kind"] = kind, ["start"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["end"] = to.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["time_zone"] = tz,
            },
            ["generated_at"] = BBTech.Core.Records.RecordTime.Utc(DateTime.UtcNow),
            ["rules"] = new JsonObject
            {
                ["inspections"] = "Latest revision of each inspection completed in the period, by completion time in the time zone.",
                ["employee"] = "The employee sealed in the inspection record (permanent reference, or the employee ID for older records).",
                ["pass_rate"] = "Passed divided by (passed + failed), in percent, one decimal. Incomplete inspections are not failures. Null when there are none.",
            },
            ["employees"] = list,
            ["unattributed_inspections"] = unattributed,
        };
        return (doc.ToJsonString(new JsonSerializerOptions { WriteIndented = false }), list.Count);
    }

    /// <summary>
    /// Queues one closed period for one connection. The schedule asks for revision 1 only and never twice; a person can
    /// send a period again as a correction (the next revision, with its own idempotency key). Never a period that has not ended.
    /// </summary>
    public static async Task<ApiReply> EnqueueAsync(NpgsqlConnection conn, string code, string kind, DateOnly anyDay, string requestedBy, string reason, bool correction)
    {
        var c = (await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE code = @c AND kind = 'PERFORMANCE' AND archived_at IS NULL", ("c", code))).FirstOrDefault();
        if (c == null) return ApiReply.Error(404, "NOT_FOUND", "No such employee performance connection.");
        if (!Periods.Contains(kind)) return ApiReply.Error(400, "INVALID_PERIOD", "Choose a daily, weekly or monthly period.");
        string tz = await Dashboard.TimeZoneAsync(conn);
        var (start, end) = PeriodOf(kind, anyDay);
        if (end > DateOnly.FromDateTime(await LocalNowAsync(conn, tz))) return ApiReply.Error(409, "PERIOD_NOT_ENDED", "This period has not ended yet. Only complete periods are reported.");
        await using var tx = await conn.BeginTransactionAsync();
        // One decision at a time per connection and period, so two clicks or the schedule and a click cannot both queue it.
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", ("k", "perf|" + code + "|" + kind + "|" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var existing = await Sql.RowsAsync(conn, tx, "SELECT revision, state FROM performance_deliveries WHERE connection_code = @c AND period_kind = @k AND period_start = @s ORDER BY revision DESC",
            ("c", code), ("k", kind), ("s", start));
        if (existing.Any(r => (string)r["state"] is "PENDING" or "PROCESSING" or "RETRY_SCHEDULED")) return ApiReply.Error(409, "ALREADY_QUEUED", "This period is already waiting to be sent to this connection.");
        if (existing.Count > 0 && !correction) return ApiReply.Error(409, "ALREADY_REPORTED", "This period was already reported to this connection. Send it again as a correction if the figures changed.");
        int revision = existing.Count == 0 ? 1 : (int)(long)existing[0]["revision"] + 1;
        var id = Guid.NewGuid();
        var (json, employees) = await BuildAsync(conn, c, kind, start, tz, id, revision);
        string key = Database.Sha256Hex("bbtech.performance/1|" + c["connection_id"] + "|" + kind + "|" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + revision);
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO performance_deliveries (delivery_id, connection_code, period_kind, period_start, period_end, time_zone, revision, idempotency_key, payload_json, payload_sha256, employees, requested_by, reason)
              VALUES (@id, @c, @k, @s, @e, @tz, @r, @key, @p, @sha, @n, @by, @why)",
            ("id", id), ("c", code), ("k", kind), ("s", start), ("e", end), ("tz", tz), ("r", revision), ("key", key), ("p", json), ("sha", Database.Sha256Hex(json)),
            ("n", employees), ("by", requestedBy), ("why", reason ?? ""));
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["delivery_id"] = id.ToString(), ["revision"] = (long)revision, ["employees"] = (long)employees });
    }

    /// <summary>A person asks for a period to be sent (Super Admin).</summary>
    public static async Task<ApiReply> SendPeriodAsync(NpgsqlConnection conn, string code, string kind, DateOnly anyDay, bool correction, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        var r = await EnqueueAsync(conn, code, kind, anyDay, by.UserId, correction ? "correction" : "requested", correction);
        if (r.Status == 200)
            await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "PERFORMANCE_REPORT_QUEUED", code, "", kind + " " + PeriodOf(kind, anyDay).Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " revision " + r.Body["revision"], "", null);
        return r;
    }

    /// <summary>
    /// The schedule: for each active performance connection with a reporting period, queues every period that has ended
    /// (plus the configured wait, so laptops that were offline can sync first) since reporting started. Reporting starts
    /// with the period in which it was switched on: history is never sent by surprise.
    /// </summary>
    public static async Task<int> ScheduleAsync(NpgsqlConnection conn)
    {
        string tz = await Dashboard.TimeZoneAsync(conn);
        var now = await LocalNowAsync(conn, tz);
        var today = DateOnly.FromDateTime(now);
        int queued = 0;
        foreach (var c in await Sql.RowsAsync(conn, null,
            "SELECT *, report_from::text AS report_from_day FROM integrations WHERE kind = 'PERFORMANCE' AND enabled AND saved_at IS NOT NULL AND archived_at IS NULL AND report_period <> 'OFF'"))
        {
            string code = (string)c["code"], kind = (string)c["report_period"];
            if (c["report_from_day"] is not string fromText ||   // a date column read as text: a DateTime would be shifted by the machine's zone
                 !DateOnly.TryParseExact(fromText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from))
            {
                await Sql.ExecAsync(conn, null, "UPDATE integrations SET report_from = @f WHERE code = @c AND report_from IS NULL", ("f", PeriodOf(kind, today).Start), ("c", code));
                continue;
            }
            var p = PeriodOf(kind, from);
            for (int n = 0; n < 24; n++, p = PeriodOf(kind, p.End))
            {
                if (p.End.ToDateTime(TimeOnly.MinValue).AddHours((int)(long)c["report_delay_hours"]) > now) break;
                if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM performance_deliveries WHERE connection_code = @c AND period_kind = @k AND period_start = @s", ("c", code), ("k", kind), ("s", p.Start)) > 0) continue;
                if ((await EnqueueAsync(conn, code, kind, p.Start, "schedule", "scheduled", false)).Status == 200) queued++;
            }
        }
        return queued;
    }

    /// <summary>Sends due deliveries. Each is bound at its first attempt to the connection that receives it.</summary>
    public static async Task<int> SendDueAsync(NpgsqlConnection conn, HttpClient http, ILogger log, CancellationToken ct, int batch = 10)
    {
        int maxAttempts = await ItmsRelay.MaxAttemptsAsync(conn, MaxAttemptsKey, DefaultMaxAttempts), sent = 0;
        for (int i = 0; i < batch; i++)
        {
            Dictionary<string, object> d, dest; bool backup;
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                var due = await Sql.RowsAsync(conn, tx,
                    @"SELECT * FROM performance_deliveries
                      WHERE (state IN ('PENDING', 'RETRY_SCHEDULED') AND next_attempt_at <= now()) OR (state = 'PROCESSING' AND lease_until < now())
                      ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED");
                if (due.Count == 0) { await tx.RollbackAsync(ct); break; }
                d = due[0];
                string id = (string)d["delivery_id"], bound = d["sent_to_code"] as string ?? (string)d["connection_code"];
                var main = (await Sql.RowsAsync(conn, tx, "SELECT * FROM integrations WHERE code = @c", ("c", bound))).FirstOrDefault();
                var alt = (bool)d["used_backup"] ? null : await ItmsRelay.BackupForAsync(conn, tx, "PERFORMANCE", id, main);
                string why = alt != null ? null : ItmsRelay.Unusable(main);
                dest = alt ?? (why == null ? main : null); backup = alt != null || (bool)d["used_backup"];
                if (dest == null)
                {
                    await Sql.ExecAsync(conn, tx,
                        "UPDATE performance_deliveries SET state = CASE WHEN state = 'PROCESSING' THEN 'RETRY_SCHEDULED' ELSE state END, next_attempt_at = now() + interval '5 minutes', last_error = @e WHERE delivery_id = @i",
                        ("e", why ?? ""), ("i", Guid.Parse(id)));
                    await tx.CommitAsync(ct);
                    continue;
                }
                await Sql.ExecAsync(conn, tx,
                    "UPDATE performance_deliveries SET state = 'PROCESSING', lease_until = now() + make_interval(secs => @l), sent_to_code = @c, used_backup = @b WHERE delivery_id = @i",
                    ("l", (double)((int)(long)dest["timeout_seconds"] + 60)), ("c", dest["code"]), ("b", backup), ("i", Guid.Parse(id)));
                await tx.CommitAsync(ct);
            }

            int attempts = (int)(long)d["attempts"] + 1, status = 0; string body = null, category = null; bool certain = false;
            var clock = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, ((string)dest["base_url"]).TrimEnd('/') + (string)dest["endpoint_path"]);
                req.Options.Set(Outbound.AllowInternal, (bool)dest["allow_internal"]);
                IntegrationStore.Authorize(req, (string)dest["auth_type"], (string)dest["auth_header"], (string)dest["auth_user"], IntegrationStore.KeyOf(dest));
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("Idempotency-Key", (string)d["idempotency_key"]);
                req.Headers.TryAddWithoutValidation("X-BBTech-Delivery-Id", (string)d["delivery_id"]);
                req.Headers.TryAddWithoutValidation("X-BBTech-Schema", Schema);
                req.Content = new StringContent((string)d["payload_json"], new UTF8Encoding(false), "application/json");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds((int)(long)dest["timeout_seconds"]));
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                status = (int)resp.StatusCode;
                body = await Outbound.ReadAnswerAsync(resp, cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { (category, certain) = Outbound.Classify(ex); }
            clock.Stop();

            // What the answer means. A 2xx is success unless the answer itself says it was not accepted.
            bool refusedInBody = status is >= 200 and < 300 && SaysNotAccepted(body);
            string result = status == 0 ? (certain ? (category == "BLOCKED_ADDRESS" ? "BLOCKED_ADDRESS" : "NOT_DELIVERED") : "NO_ANSWER")
                : status is >= 200 and < 300 && !refusedInBody ? "SUCCEEDED" : status == 409 ? "ALREADY_RECEIVED"
                : refusedInBody || status is 400 or 404 or 405 or 410 or 413 or 415 or 422 ? "REJECTED"
                : status is 401 or 403 ? "AUTH_FAILED" : status >= 500 || status is 408 or 425 or 429 ? "SERVER_ERROR" : "UNEXPECTED";
            bool ok = result is "SUCCEEDED" or "ALREADY_RECEIVED";
            string state = ok ? "SUCCEEDED" : result == "REJECTED" || attempts >= maxAttempts ? "FAILED" : "RETRY_SCHEDULED";
            string error = ok ? "" : Explain(result, status) + (state == "FAILED" && result != "REJECTED" ? " Stopped after " + attempts + " attempts." : "");
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                await Sql.ExecAsync(conn, tx,
                    @"UPDATE performance_deliveries SET state = @s, attempts = @n, last_attempt_at = now(), lease_until = NULL, last_http_status = @h, last_error = @e,
                             next_attempt_at = CASE WHEN @s = 'RETRY_SCHEDULED' THEN now() + @wait ELSE now() END,
                             completed_at = CASE WHEN @s IN ('SUCCEEDED', 'FAILED') THEN now() END
                      WHERE delivery_id = @i",
                    ("s", state), ("n", attempts), ("h", status == 0 ? null : (object)status), ("e", error), ("wait", ItmsRelay.Backoff(attempts)), ("i", Guid.Parse((string)d["delivery_id"])));
                await Sql.ExecAsync(conn, tx,
                    @"INSERT INTO integration_attempts (queue, item_ref, connection_code, environment, used_backup, duration_ms, http_status, result, detail)
                      VALUES ('PERFORMANCE', @ref, @c, @e, @b, @ms, @h, @res, @d)",
                    ("ref", (string)d["delivery_id"]), ("c", dest["code"]), ("e", dest["environment"]), ("b", backup), ("ms", (int)clock.ElapsedMilliseconds),
                    ("h", status == 0 ? null : (object)status), ("res", result), ("d", error.Length > 300 ? error.Substring(0, 300) : error));
                await Sql.ExecAsync(conn, tx,
                    @"UPDATE integrations SET last_sync_at = now(), last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                             last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END, last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
                    ("ok", ok), ("e", result), ("c", dest["code"]));
                await tx.CommitAsync(ct);
            }
            sent++;
            log?.LogInformation("Performance report {Delivery} -> {State} via {Connection} (attempt {Attempt})", d["delivery_id"], state, dest["code"], attempts);
        }
        return sent;
    }

    /// <summary>A JSON answer that states the report was not accepted ({"success": false} or {"accepted": false}).</summary>
    private static bool SaysNotAccepted(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.TrimStart()[0] != '{') return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var name in new[] { "success", "accepted" })
                if (doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.False) return true;
        }
        catch (JsonException) { }
        return false;
    }

    public static string Explain(string result, int status) => result switch
    {
        "SUCCEEDED" => "Delivered.",
        "ALREADY_RECEIVED" => "The system already had this report (same idempotency key).",
        "REJECTED" => "The system refused the report (" + status + "). Check the endpoint and the format it expects.",
        "AUTH_FAILED" => "The system did not accept the key (" + status + ").",
        "SERVER_ERROR" => "The system answered with an error (" + status + "). It is tried again later.",
        "NOT_DELIVERED" => "The system could not be reached. It is tried again later.",
        "BLOCKED_ADDRESS" => "The address is on this server or an internal network, which is not allowed for this connection.",
        "NO_ANSWER" => "No answer in time. The system may have received it; it is sent again with the same idempotency key.",
        _ => "Unexpected answer (" + status + ").",
    };

    public static async Task<ApiReply> RetryAsync(NpgsqlConnection conn, Guid id, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        int n = await Sql.ExecAsync(conn, null,
            "UPDATE performance_deliveries SET state = 'RETRY_SCHEDULED', attempts = 0, next_attempt_at = now(), completed_at = NULL WHERE delivery_id = @i AND state IN ('FAILED', 'RETRY_SCHEDULED')", ("i", id));
        if (n == 0) return ApiReply.Error(409, "NOT_RETRYABLE", "Only a report that failed or is waiting for a retry can be sent again now.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "DELIVERY_RETRY", "performance:" + id, "", "retry now", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["queued"] = true });
    }

    public static async Task<ApiReply> CancelAsync(NpgsqlConnection conn, Guid id, string reason, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        reason = (reason ?? "").Trim();
        if (reason.Length is < 3 or > 300) return ApiReply.Error(400, "REASON_REQUIRED", "Give a reason (3 to 300 characters).");
        int n = await Sql.ExecAsync(conn, null,
            "UPDATE performance_deliveries SET state = 'CANCELLED', cancelled_at = now(), cancelled_by = @b, reason = @r, completed_at = now() WHERE delivery_id = @i AND state IN ('PENDING', 'RETRY_SCHEDULED', 'FAILED')",
            ("b", by.UserId), ("r", reason), ("i", id));
        if (n == 0) return ApiReply.Error(409, "NOT_CANCELLABLE", "Only a report that is waiting or failed can be cancelled. One being sent right now cannot.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "DELIVERY_CANCELLED", "performance:" + id, "", "cancelled", reason, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["cancelled"] = true });
    }
}

/// <summary>Runs the performance schedule and its queue inside the Hub, apart from page requests. The ITMS relay has its own worker.</summary>
public sealed class PerformanceWorker : BackgroundService
{
    private readonly Database _db; private readonly IntegrationHttp _http; private readonly ILogger<PerformanceWorker> _log;
    public PerformanceWorker(Database db, IntegrationHttp http, ILogger<PerformanceWorker> log) { _db = db; _http = http; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await _db.OpenAsync(stoppingToken);
                await PerformanceReporting.ScheduleAsync(conn);
                await PerformanceReporting.SendDueAsync(conn, _http.Client, _log, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Performance reporting pass failed; reports stay queued."); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
