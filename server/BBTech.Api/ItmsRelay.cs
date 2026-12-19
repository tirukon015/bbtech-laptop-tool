using System.Net.Http.Headers;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Where the relay sends to. The key comes from configuration (environment variable
/// <c>Itms__ApiKey</c> on the server host), never from the database, a USB or a client.
/// </summary>
public sealed class ItmsRelayOptions
{
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    /// <summary>"staging" or "production". Anything but staging is refused unless <see cref="AllowProduction"/> is true.</summary>
    public string Environment { get; set; } = "";
    public bool AllowProduction { get; set; }
    public int BatchSize { get; set; } = 20;
    public int IntervalSeconds { get; set; } = 30;
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Null when the relay may send; otherwise why it may not.</summary>
    public string Problem()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl) || !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u)) return "ITMS address not configured.";
        if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback) return "ITMS address must use HTTPS.";
        if (string.IsNullOrWhiteSpace(ApiKey)) return "ITMS key not configured.";
        bool staging = string.Equals(Environment, "staging", StringComparison.OrdinalIgnoreCase);
        if (!staging && !AllowProduction) return "ITMS environment is \"" + Environment + "\"; only staging is allowed until production is approved.";
        return null;
    }
}

public sealed record RelayPassResult(int Attempted, int Accepted, int Unconfirmed, int Failed, string Skipped);

/// <summary>
/// Sends queued inspections to ITMS and records exactly what ITMS proved. A 2xx without a validated
/// acknowledgement is "unconfirmed", never "accepted"; failures back off and retry with the same request id,
/// which ITMS treats as idempotent.
/// </summary>
public sealed class ItmsRelay
{
    private readonly Database _db;
    private readonly ItmsRelayOptions _opt;
    private readonly HttpClient _http;
    private readonly ILogger<ItmsRelay> _log;

    public ItmsRelay(Database db, ItmsRelayOptions options, HttpClient http, ILogger<ItmsRelay> log)
    {
        _db = db; _opt = options; _http = http; _log = log;
    }

    /// <summary>Retry delay after the given number of attempts: 1, 2, 4 ... minutes, at most 6 hours.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(360, Math.Pow(2, Math.Max(0, attempts - 1))));

    public const string MaxAttemptsKey = "itms.relay.max_attempts";
    public const int DefaultMaxAttempts = 12;

    /// <summary>A destination for one item: a saved connection, or the server's own Itms__* settings (older installations).</summary>
    public sealed record Destination(string Code, string Name, string Environment, string BaseUrl, string Key, string AuthType, string AuthHeader, string AuthUser,
        int TimeoutSeconds, bool AllowInternal, bool Backup);

    /// <summary>Null when the connection can carry laptops now; otherwise why not, in plain words.</summary>
    public static string Unusable(Dictionary<string, object> r)
    {
        if (r == null) return "No ITMS connection is chosen for this USB.";
        if (r["archived_at"] != null) return "The connection \"" + r["name"] + "\" is archived.";
        if (r["saved_at"] == null) return "The connection \"" + r["name"] + "\" is not set up completely.";
        if (!(bool)r["enabled"]) return "The connection \"" + r["name"] + "\" is switched off.";
        if (IntegrationStore.AddressProblem((string)r["base_url"], (bool)r["allow_internal"]) != null) return "The connection \"" + r["name"] + "\" has no valid address.";
        if ((string)r["auth_type"] != "NONE" && IntegrationStore.KeyOf(r) == null) return "The connection \"" + r["name"] + "\" has no readable key.";
        if ((string)r["kind"] == "PERFORMANCE" && ((string)r["endpoint_path"]).Length == 0) return "The connection \"" + r["name"] + "\" has no endpoint.";
        return null;
    }

    private static Destination Of(Dictionary<string, object> r, bool backup) => new((string)r["code"], (string)r["name"], (string)r["environment"], (string)r["base_url"],
        IntegrationStore.KeyOf(r), (string)r["auth_type"], (string)r["auth_header"], (string)r["auth_user"], (int)(long)r["timeout_seconds"], (bool)r["allow_internal"], backup);

    private static async Task<Dictionary<string, object>> RowAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string code) =>
        code == null ? null : (await Sql.RowsAsync(conn, tx, "SELECT * FROM integrations WHERE code = @c AND kind = 'ITMS'", ("c", code))).FirstOrDefault();

    /// <summary>
    /// The backup is used only when it is configured on the connection, is the same kind and environment, can be used now,
    /// and every earlier attempt of this item at the main connection certainly did not reach it (no connection, name unknown,
    /// TLS refused), at least as many times as configured. A timeout or any answer keeps the item at the main connection:
    /// ITMS may already hold it, and a second system must never receive the same laptop.
    /// </summary>
    public static async Task<Dictionary<string, object>> BackupForAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string queue, string itemRef, Dictionary<string, object> main)
    {
        if (main == null || main["backup_code"] is not string backupCode || (int)(long)main["failover_after"] <= 0) return null;
        var backup = (await Sql.RowsAsync(conn, tx, "SELECT * FROM integrations WHERE code = @c", ("c", backupCode))).FirstOrDefault();
        if (backup == null || (string)backup["kind"] != (string)main["kind"] || (string)backup["environment"] != (string)main["environment"] || Unusable(backup) != null) return null;
        var tries = (await Sql.RowsAsync(conn, tx,
            @"SELECT count(*) FILTER (WHERE result = 'NOT_DELIVERED') AS certain, count(*) FILTER (WHERE result <> 'NOT_DELIVERED') AS other
              FROM integration_attempts WHERE queue = @q AND item_ref = @i AND connection_code = @c", ("q", queue), ("i", itemRef), ("c", main["code"])))[0];
        return (long)tries["other"] == 0 && (long)tries["certain"] >= (int)(long)main["failover_after"] ? backup : null;
    }

    public static async Task<int> MaxAttemptsAsync(NpgsqlConnection conn, string key, int fallback)
    {
        string v = (await PlatformSettings.AllAsync(conn)).GetValueOrDefault(key);
        return int.TryParse(v, out int n) && n is >= 1 and <= 100 ? n : fallback;
    }

    public async Task<RelayPassResult> RunOnceAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var settings = await PlatformSettings.AllAsync(conn);
        if (!PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled)) return new(0, 0, 0, 0, "relay switched off");
        // One way of sending to ITMS: while laptops send directly, the relay sends nothing.
        if (await IntegrationStore.PathAsync(conn) != IntegrationStore.Relay) return new(0, 0, 0, 0, "laptops send directly to ITMS; the relay is not the chosen way");
        // The server's own Itms settings (older installations) still decide everything when they are complete.
        bool legacy = _opt.Problem() == null;
        if (!legacy && (await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE kind = 'ITMS' AND archived_at IS NULL")).All(r => Unusable(r) != null))
            return new(0, 0, 0, 0, _opt.BaseUrl.Length > 0 || _opt.ApiKey.Length > 0 ? _opt.Problem() : "no ITMS connection is switched on");
        int maxAttempts = await MaxAttemptsAsync(conn, MaxAttemptsKey, DefaultMaxAttempts);

        int attempted = 0, accepted = 0, unconfirmed = 0, failed = 0;
        for (int i = 0; i < Math.Max(1, _opt.BatchSize); i++)
        {
            // 1. Claim one due entry and decide where it goes. SKIP LOCKED lets several server instances share the queue.
            Destination dest; Guid id; int revision, attempts; string path, recordJson, sha;
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                var due = await Sql.RowsAsync(conn, tx,
                    @"SELECT o.inspection_id, o.revision, o.path, o.attempts, o.connection_code, o.used_backup, i.record_json, i.sha256, i.usb_registration_id, coalesce(i.serial_number, '') AS serial
                      FROM itms_outbox o JOIN inspections i USING (inspection_id, revision)
                      WHERE (o.state IN ('PENDING', 'FAILED', 'UNCONFIRMED') AND o.next_attempt_at <= now()) OR (o.state = 'PROCESSING' AND o.lease_until < now())
                      ORDER BY o.next_attempt_at LIMIT 1 FOR UPDATE OF o SKIP LOCKED");
                if (due.Count == 0) { await tx.RollbackAsync(ct); break; }
                var row = due[0];
                id = Guid.Parse((string)row["inspection_id"]); revision = (int)(long)row["revision"]; attempts = (int)(long)row["attempts"];
                path = (string)row["path"]; recordJson = (string)row["record_json"]; sha = (string)row["sha256"];
                string itemRef = id + "/" + revision, bound = row["connection_code"] as string;

                string why = null;
                if (legacy) dest = new(null, "server settings", _opt.Environment, _opt.BaseUrl, _opt.ApiKey, "API_KEY", "x-itms-api-key", "", _opt.TimeoutSeconds, false, false);
                else
                {
                    // Bound at the first attempt and never changed: one request id reaches one system. Before that: the USB's own, its group's, or the default connection.
                    var main = bound != null ? await RowAsync(conn, tx, bound) : await ItmsPermission.ProfileOfAsync(conn, row["usb_registration_id"] as string);
                    bool onBackup = (bool)row["used_backup"];
                    var backup = onBackup ? null : await BackupForAsync(conn, tx, "ITMS", itemRef, main);
                    why = backup != null ? null : Unusable(main);
                    dest = backup != null ? Of(backup, true) : why == null ? Of(main, onBackup) : null;
                }
                if (dest == null)
                {
                    // Nothing can carry it now (switched off, archived, no key). It waits without using up an attempt.
                    await Sql.ExecAsync(conn, tx, "UPDATE itms_outbox SET state = CASE WHEN state = 'PROCESSING' THEN 'FAILED' ELSE state END, next_attempt_at = now() + interval '5 minutes', last_error = @e, updated_at = now() WHERE inspection_id = @i AND revision = @r",
                        ("e", Clip(why, 500)), ("i", id), ("r", revision));
                    await tx.CommitAsync(ct);
                    continue;
                }
                // Reconciling the two ways of sending: a laptop that ITMS already received by direct sending to this same connection is not sent again.
                if (attempts == 0 && bound == null && dest.Code != null && ((string)row["serial"]).Length > 0)
                {
                    var direct = await Sql.RowsAsync(conn, tx,
                        "SELECT request_id::text AS request_id FROM itms_submissions WHERE serial_number = @s AND integration_code = @c AND outcome IN ('RECEIVED', 'ALREADY_RECEIVED') ORDER BY last_reported_at DESC LIMIT 1",
                        ("s", row["serial"]), ("c", dest.Code));
                    if (direct.Count > 0)
                    {
                        await Sql.ExecAsync(conn, tx,
                            "UPDATE itms_outbox SET state = 'CANCELLED', cancelled_at = now(), cancelled_by = 'itms-relay', cancel_reason = @why, connection_code = @c, environment = @e, updated_at = now() WHERE inspection_id = @i AND revision = @r",
                            ("why", "Already received by ITMS through direct sending (request " + direct[0]["request_id"] + "). Not sent again."), ("c", dest.Code), ("e", dest.Environment), ("i", id), ("r", revision));
                        await tx.CommitAsync(ct);
                        continue;
                    }
                }
                await Sql.ExecAsync(conn, tx,
                    @"UPDATE itms_outbox SET state = 'PROCESSING', lease_until = now() + make_interval(secs => @lease), connection_code = coalesce(@c, connection_code),
                             environment = @e, used_backup = @b, updated_at = now() WHERE inspection_id = @i AND revision = @r",
                    ("lease", (double)(Math.Max(5, dest.TimeoutSeconds) + 60)), ("c", (object)dest.Code), ("e", dest.Environment ?? ""), ("b", dest.Backup), ("i", id), ("r", revision));
                await tx.CommitAsync(ct);
            }
            attempts++;

            // 2. Send, outside any transaction: a slow ITMS holds no lock and no page waits for it.
            var record = SealedInspection.FromRecord((Dictionary<string, object>)CanonicalJson.Parse(recordJson), sha);
            var ledger = new DeliveryLedger(record);
            int status = 0; string body = null, failure = null, category = null; bool certain = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, dest.BaseUrl.TrimEnd('/') + "/api/devices/requests");
                req.Options.Set(Outbound.AllowInternal, dest.AllowInternal);
                IntegrationStore.Authorize(req, dest.AuthType, dest.AuthHeader, dest.AuthUser, dest.Key);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Content = new StringContent(ItmsPayloadBuilder.ToJson(record), new UTF8Encoding(false), "application/json");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, dest.TimeoutSeconds)));
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                status = (int)resp.StatusCode;
                body = await Outbound.ReadAnswerAsync(resp, cts.Token);
                if (status < 200 || status > 299) failure = ErrorCode(body);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                (category, certain) = Outbound.Classify(ex);
                failure = category == "BLOCKED_ADDRESS" ? "The address is not allowed: it is on this server or an internal network." : "ITMS not reachable: " + ex.GetType().Name;
            }
            clock.Stop();

            // 3. Record exactly what ITMS proved.
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                string outcome = status == 0
                    ? DeliveryEventType.ItmsSubmitFailed
                    : ledger.RecordItmsResponse(status, ItmsReply.TryParse(body), path, DateTime.UtcNow, failure);
                if (status == 0) ledger.RecordItmsResponse(599, null, path, DateTime.UtcNow, failure);

                foreach (var e in ledger.Events)
                    await Sql.ExecAsync(conn, tx,
                        @"INSERT INTO inspection_events (inspection_id, revision, type, occurred_at, actor, reference, item_id, path, detail)
                          VALUES (@i, @r, @t, @at, @a, @ref, @item, @p, @d)",
                        ("i", id), ("r", revision), ("t", e.Type), ("at", RecordTime.TryParse(e.At, out var at) ? at : DateTime.UtcNow),
                        ("a", "itms-relay"), ("ref", e.Reference), ("item", e.ItemId), ("p", e.Path), ("d", Clip(e.Detail, 500)));

                var st = ledger.Status();
                bool final = outcome == DeliveryEventType.ItmsSystemAccepted;
                // ITMS refused the content itself: the same record would be refused again, so it is not retried.
                bool rejected = !final && status is 400 or 404 or 413 or 422;
                string result = final ? "SUCCEEDED" : status == 0 ? (certain ? (category == "BLOCKED_ADDRESS" ? "BLOCKED_ADDRESS" : "NOT_DELIVERED") : "NO_ANSWER")
                    : rejected ? "REJECTED" : status is 401 or 403 ? "AUTH_FAILED" : status >= 500 ? "SERVER_ERROR" : outcome == DeliveryEventType.ItmsSubmittedUnconfirmed ? "UNCONFIRMED" : "UNEXPECTED";
                string newState = final ? st.Itms : rejected || attempts >= maxAttempts ? "GAVE_UP" : outcome == DeliveryEventType.ItmsSubmittedUnconfirmed ? "UNCONFIRMED" : "FAILED";
                var reply = ItmsReply.TryParse(body);
                string error = final ? null : Clip((rejected ? "Rejected by ITMS: " : newState == "GAVE_UP" ? "Stopped after " + attempts + " attempts: " : "") + (st.LastError ?? failure), 500);
                await Sql.ExecAsync(conn, tx,
                    @"UPDATE itms_outbox SET state = @s, attempts = @n, last_attempt_at = now(), updated_at = now(), lease_until = NULL,
                             next_attempt_at = @next, last_error = @err,
                             request_no = COALESCE(@no, request_no), item_id = COALESCE(@item, item_id), item_status = COALESCE(@ist, item_status),
                             path = COALESCE(@path, path)
                      WHERE inspection_id = @i AND revision = @r",
                    ("s", newState), ("n", attempts), ("next", final || newState == "GAVE_UP" ? DateTime.UtcNow.AddYears(100) : DateTime.UtcNow + Backoff(attempts)),
                    ("err", error), ("no", final ? reply?.RequestNo : null), ("item", final ? reply?.ItemId : null), ("ist", final ? reply?.ItemStatus : null),
                    ("path", final ? st.ItmsPathUsed : null), ("i", id), ("r", revision));
                await Sql.ExecAsync(conn, tx,
                    @"INSERT INTO integration_attempts (queue, item_ref, connection_code, environment, used_backup, duration_ms, http_status, result, detail)
                      VALUES ('ITMS', @ref, @c, @e, @b, @ms, @h, @res, @d)",
                    ("ref", id + "/" + revision), ("c", (object)dest.Code), ("e", dest.Environment ?? ""), ("b", dest.Backup), ("ms", (int)clock.ElapsedMilliseconds),
                    ("h", status == 0 ? null : (object)status), ("res", result), ("d", Clip(final ? "request " + reply?.RequestNo : error, 300) ?? ""));
                if (dest.Code != null)
                    await Sql.ExecAsync(conn, tx,
                        @"UPDATE integrations SET last_sync_at = now(), last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                                 last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END, last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
                        ("ok", final), ("e", result), ("c", dest.Code));
                await tx.CommitAsync(ct);

                attempted++;
                if (final) accepted++; else if (newState == "UNCONFIRMED") unconfirmed++; else failed++;
                _log.LogInformation("ITMS relay: {Inspection} r{Revision} -> {State} via {Connection} (attempt {Attempt})", id, revision, newState, dest.Code ?? "server settings", attempts);
            }
        }
        return new(attempted, accepted, unconfirmed, failed, null);
    }

    /// <summary>Sends a stopped or failed item again now, to the same connection and with the same request id. Super Admin.</summary>
    public static async Task<ApiReply> RetryAsync(NpgsqlConnection conn, Guid inspectionId, int revision, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        int n = await Sql.ExecAsync(conn, null,
            @"UPDATE itms_outbox SET state = CASE WHEN state = 'UNCONFIRMED' THEN state ELSE 'FAILED' END, attempts = 0, next_attempt_at = now(), updated_at = now()
              WHERE inspection_id = @i AND revision = @r AND state IN ('FAILED', 'UNCONFIRMED', 'GAVE_UP')", ("i", inspectionId), ("r", revision));
        if (n == 0) return ApiReply.Error(409, "NOT_RETRYABLE", "Only an item that failed or stopped can be sent again.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "DELIVERY_RETRY", "itms:" + inspectionId + "/" + revision, "", "retry now", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["queued"] = true });
    }

    /// <summary>Stops an item that has not been confirmed. It is never deleted. Super Admin, with a reason.</summary>
    public static async Task<ApiReply> CancelAsync(NpgsqlConnection conn, Guid inspectionId, int revision, string reason, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        reason = (reason ?? "").Trim();
        if (reason.Length is < 3 or > 300) return ApiReply.Error(400, "REASON_REQUIRED", "Give a reason (3 to 300 characters).");
        var rows = await Sql.RowsAsync(conn, null,
            @"UPDATE itms_outbox SET state = 'CANCELLED', cancelled_at = now(), cancelled_by = @b, cancel_reason = @why, next_attempt_at = now() + interval '100 years', updated_at = now()
              WHERE inspection_id = @i AND revision = @r AND state IN ('PENDING', 'HELD', 'FAILED', 'UNCONFIRMED', 'GAVE_UP') RETURNING attempts",
            ("b", by.UserId), ("why", reason), ("i", inspectionId), ("r", revision));
        if (rows.Count == 0) return ApiReply.Error(409, "NOT_CANCELLABLE", "Only an item that is waiting, failed or stopped can be cancelled. One being sent right now cannot.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "DELIVERY_CANCELLED", "itms:" + inspectionId + "/" + revision, "", "cancelled", reason, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["cancelled"] = true, ["was_attempted"] = (long)rows[0]["attempts"] > 0 });
    }

    private static string ErrorCode(string body)
    {
        try
        {
            var m = LenientJson.ParseObject(body ?? "");
            string code = m?.GetValueOrDefault("code") as string;
            string err = m?.GetValueOrDefault("error") as string;
            return Clip((code ?? "") + (err == null ? "" : " " + err), 300);
        }
        catch (FormatException) { return "non-JSON reply"; }
    }

    private static string Clip(string s, int max) => s == null ? null : s.Length > max ? s.Substring(0, max) : s;
}

/// <summary>Runs the relay on a timer inside the API process.</summary>
public sealed class ItmsRelayService : BackgroundService
{
    private readonly ItmsRelay _relay;
    private readonly ItmsRelayOptions _opt;
    private readonly ILogger<ItmsRelayService> _log;

    public ItmsRelayService(ItmsRelay relay, ItmsRelayOptions opt, ILogger<ItmsRelayService> log) { _relay = relay; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _relay.RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "ITMS relay pass failed; entries stay queued."); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _opt.IntervalSeconds)), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
