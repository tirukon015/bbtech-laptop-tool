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

    public async Task<RelayPassResult> RunOnceAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var settings = await PlatformSettings.AllAsync(conn);
        if (!PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled)) return new(0, 0, 0, 0, "relay switched off");
        // One way of sending to ITMS: while laptops send directly, the relay sends nothing.
        if (await IntegrationStore.PathAsync(conn) != IntegrationStore.Relay) return new(0, 0, 0, 0, "laptops send directly to ITMS; the relay is not the chosen way");
        // Where to: the default ITMS profile of API & Environments. The server's own Itms settings (older installations)
        // are used only when they are complete.
        string baseUrl = _opt.BaseUrl, apiKey = _opt.ApiKey, authType = "API_KEY", authHeader = "x-itms-api-key", authUser = "";
        int timeoutSeconds = _opt.TimeoutSeconds;
        string problem = _opt.Problem();
        if (problem != null)
        {
            var profile = (await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE kind = 'ITMS' AND is_default AND archived_at IS NULL")).FirstOrDefault();
            string key = profile == null ? null : IntegrationStore.KeyOf(profile);
            if (profile != null && (bool)profile["enabled"] && key != null && IntegrationStore.AddressProblem((string)profile["base_url"]) == null)
            {
                baseUrl = (string)profile["base_url"]; apiKey = key; authType = (string)profile["auth_type"]; authHeader = (string)profile["auth_header"];
                authUser = (string)profile["auth_user"]; timeoutSeconds = (int)(long)profile["timeout_seconds"]; problem = null;
            }
        }
        if (problem != null) return new(0, 0, 0, 0, problem);

        int attempted = 0, accepted = 0, unconfirmed = 0, failed = 0;
        for (int i = 0; i < Math.Max(1, _opt.BatchSize); i++)
        {
            // Claim one due entry. SKIP LOCKED lets several server instances share the queue.
            await using var tx = await conn.BeginTransactionAsync(ct);
            var due = await Sql.RowsAsync(conn, tx,
                @"SELECT o.inspection_id, o.revision, o.path, o.attempts, i.record_json, i.sha256
                  FROM itms_outbox o JOIN inspections i USING (inspection_id, revision)
                  WHERE o.state IN ('PENDING', 'FAILED', 'UNCONFIRMED') AND o.next_attempt_at <= now()
                  ORDER BY o.next_attempt_at LIMIT 1 FOR UPDATE OF o SKIP LOCKED");
            if (due.Count == 0) { await tx.RollbackAsync(ct); break; }
            var row = due[0];
            Guid id = Guid.Parse((string)row["inspection_id"]);
            int revision = (int)(long)row["revision"];
            int attempts = (int)(long)row["attempts"] + 1;
            string path = (string)row["path"];

            var record = SealedInspection.FromRecord((Dictionary<string, object>)CanonicalJson.Parse((string)row["record_json"]), (string)row["sha256"]);
            var ledger = new DeliveryLedger(record);
            int status = 0; string body = null, failure = null;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/devices/requests");
                IntegrationStore.Authorize(req, authType, authHeader, authUser, apiKey);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Content = new StringContent(ItmsPayloadBuilder.ToJson(record), new UTF8Encoding(false), "application/json");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds)));
                using var resp = await _http.SendAsync(req, cts.Token);
                status = (int)resp.StatusCode;
                body = await resp.Content.ReadAsStringAsync(cts.Token);
                if (status < 200 || status > 299) failure = ErrorCode(body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                failure = "ITMS not reachable: " + ex.GetType().Name;
            }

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
            string newState = outcome switch
            {
                DeliveryEventType.ItmsSystemAccepted => st.Itms,          // SYSTEM_ACCEPTED or a reviewer decision already present
                DeliveryEventType.ItmsSubmittedUnconfirmed => "UNCONFIRMED",
                _ => "FAILED",
            };
            bool final = outcome == DeliveryEventType.ItmsSystemAccepted;
            var reply = ItmsReply.TryParse(body);
            await Sql.ExecAsync(conn, tx,
                @"UPDATE itms_outbox SET state = @s, attempts = @n, last_attempt_at = now(), updated_at = now(),
                         next_attempt_at = @next, last_error = @err,
                         request_no = COALESCE(@no, request_no), item_id = COALESCE(@item, item_id), item_status = COALESCE(@ist, item_status),
                         path = COALESCE(@path, path)
                  WHERE inspection_id = @i AND revision = @r",
                ("s", newState), ("n", attempts), ("next", final ? DateTime.UtcNow.AddYears(100) : DateTime.UtcNow + Backoff(attempts)),
                ("err", final ? null : Clip(st.LastError ?? failure, 500)),
                ("no", final ? reply?.RequestNo : null), ("item", final ? reply?.ItemId : null), ("ist", final ? reply?.ItemStatus : null),
                ("path", final ? st.ItmsPathUsed : null), ("i", id), ("r", revision));
            await tx.CommitAsync(ct);

            attempted++;
            if (final) accepted++; else if (newState == "UNCONFIRMED") unconfirmed++; else failed++;
            _log.LogInformation("ITMS relay: {Inspection} r{Revision} -> {State} (attempt {Attempt})", id, revision, newState, attempts);
        }
        return new(attempted, accepted, unconfirmed, failed, null);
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
