using System.Globalization;
using System.Text;
using System.Text.Json;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.12.2: where a laptop is in the business process after ITMS received it. ITMS decides and records every stage
/// (initial QC, inventory, E-commerce, Final Inspection, Final QC, delivery); the Hub only asks each ITMS website
/// for the stage of the requests that website confirmed, and shows the answer. Nothing is guessed: a request ITMS
/// has not answered for stays "not known". The inspection itself never passes through here: the question carries
/// request ids, the answer a stage word and the QC channel.
/// </summary>
public static class ItmsStatusSync
{
    /// <summary>The stages ITMS can report, in the order work moves, with what the Hub calls them.</summary>
    public static readonly (string Code, string Label, string Meaning)[] Stages =
    {
        ("PENDING_INITIAL_QC", "Pending initial QC", "In the ITMS Inspection Queue; QC has not reviewed it yet."),
        ("HARDWARE", "Hardware", "Registered in ITMS inventory: Incoming Stock or Hardware Check."),
        ("SOFTWARE", "Software", "ITMS stage Software Check."),
        ("QC", "QC", "ITMS stage QC Check."),
        ("ECOMMERCE", "E-commerce", "Initial QC passed; with E-commerce (E-Comm or Posted), no final check in progress."),
        ("PENDING_FINAL_INSPECTION", "Pending Final Inspection", "Sent to the Final Inspector."),
        ("PENDING_FINAL_QC", "Pending Final QC", "Final Inspection passed; waiting for Final QC."),
        ("FINAL_CHECK_FAILED", "Final check failed", "Final Inspection failed or Final QC rejected or returned it; correction and reinspection are needed."),
        ("APPROVED_FOR_DELIVERY", "Approved for delivery", "Final QC approved it for sale and delivery."),
        ("DELIVERED", "Delivered", "Sold in ITMS."),
        ("REJECTED", "Rejected at initial QC", "The reviewer rejected the inspection in ITMS."),
        ("REMOVED", "Removed in ITMS", "The device record was deleted in ITMS."),
    };

    /// <summary>Stages after which ITMS is not asked again.</summary>
    private static readonly string[] Final = { "DELIVERED", "REJECTED", "REMOVED" };
    public const int BatchSize = 200;
    public const string Path = "/api/devices/requests/status";

    public static string Label(string code) => string.IsNullOrEmpty(code) ? "Not known" : Stages.FirstOrDefault(s => s.Code == code).Label ?? "Not known";

    /// <summary>Why a stage is not known, in words.</summary>
    public static string ErrorText(string error) => error switch
    {
        "" => "ITMS has not been asked yet.",
        "NOT_SUPPORTED" => "This ITMS website does not report stages yet (it needs the status update).",
        "UNAUTHORIZED" => "ITMS refused the Hub's credential.",
        "NOT_FOUND_IN_ITMS" => "ITMS has no inspection with this request.",
        "TIMEOUT" => "ITMS did not answer in time.",
        "UNREACHABLE" => "ITMS could not be reached.",
        "BLOCKED_ADDRESS" => "The ITMS address is internal and not allowed for this connection.",
        _ => "ITMS gave an unexpected answer.",
    };

    /// <summary>
    /// One pass: for every enabled ITMS website with a readable credential, asks for the stage of up to BatchSize
    /// confirmed requests that are not finished and were not asked in the last <paramref name="minAge"/>.
    /// Returns how many rows got an answer. A website that fails is noted on its rows and the others still run.
    /// </summary>
    public static async Task<int> RunAsync(NpgsqlConnection conn, HttpClient http, ILogger log, TimeSpan minAge, CancellationToken ct)
    {
        int updated = 0;
        var sites = await Sql.RowsAsync(conn, null,
            "SELECT * FROM integrations WHERE kind = 'ITMS' AND enabled AND archived_at IS NULL AND base_url <> '' ORDER BY code");
        foreach (var site in sites)
        {
            if (ct.IsCancellationRequested) break;
            string code = (string)site["code"], key = IntegrationStore.KeyOf(site);
            if (key == null && (string)site["auth_type"] != "NONE") continue;
            var due = await Sql.RowsAsync(conn, null,
                @"SELECT DISTINCT request_id::text AS request_id, min(itms_stage_checked_at) AS t FROM itms_submissions
                  WHERE integration_code = @c AND outcome IN ('RECEIVED', 'ALREADY_RECEIVED') AND NOT (itms_stage = ANY (@f))
                    AND (itms_stage_checked_at IS NULL OR itms_stage_checked_at < now() - @age)
                  GROUP BY request_id ORDER BY t NULLS FIRST LIMIT @n",
                ("c", code), ("f", Final), ("age", minAge), ("n", BatchSize));
            if (due.Count == 0) continue;
            var ids = due.Select(r => (string)r["request_id"]).ToArray();
            var (answers, error) = await AskAsync(http, site, key, ids, ct);
            if (answers == null)
            {
                await Sql.ExecAsync(conn, null,
                    "UPDATE itms_submissions SET itms_stage_checked_at = now(), itms_stage_error = @e WHERE integration_code = @c AND request_id = ANY (@ids::uuid[])",
                    ("e", error), ("c", code), ("ids", ids));
                log.LogWarning("ITMS stage check for {Connection} did not succeed: {Category}", code, error);
                continue;
            }
            foreach (string id in ids)
            {
                answers.TryGetValue(id, out var a);
                bool known = a.Received && Stages.Any(s => s.Code == a.Stage);
                updated += await Sql.ExecAsync(conn, null,
                    @"UPDATE itms_submissions SET itms_stage_checked_at = now(),
                             itms_stage = CASE WHEN @known THEN @s ELSE itms_stage END,
                             itms_channel = CASE WHEN @known THEN @ch ELSE itms_channel END,
                             itms_stage_at = CASE WHEN @known AND itms_stage IS DISTINCT FROM @s THEN coalesce(@at, now()) ELSE itms_stage_at END,
                             itms_stage_error = @e
                      WHERE integration_code = @c AND request_id = @id::uuid",
                    ("known", known), ("s", known ? a.Stage : ""), ("ch", known && a.Channel is "FC" or "SHP" ? a.Channel : ""),
                    ("at", (object)a.UpdatedAt ?? DBNull.Value), ("e", known ? "" : a.Received ? "UNEXPECTED" : "NOT_FOUND_IN_ITMS"), ("c", code), ("id", id));
            }
        }
        return updated;
    }

    internal readonly record struct Answer(bool Received, string Stage, string Channel, DateTime? UpdatedAt);

    /// <summary>Asks one ITMS website. Null answers with a category when it could not be asked; the key is never logged.</summary>
    internal static async Task<(Dictionary<string, Answer> Answers, string Error)> AskAsync(HttpClient http, Dictionary<string, object> site, string key, string[] ids, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ((string)site["base_url"]).TrimEnd('/') + Path)
            {
                Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object> { ["request_ids"] = ids }), Encoding.UTF8, "application/json"),
            };
            req.Options.Set(Outbound.AllowInternal, (bool)site["allow_internal"]);
            IntegrationStore.Authorize(req, (string)site["auth_type"], (string)site["auth_header"], (string)site["auth_user"], key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp((int)(long)site["timeout_seconds"], 5, 60)));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            int status = (int)resp.StatusCode;
            if (status is 401 or 403) return (null, "UNAUTHORIZED");
            if (status is 404 or 405) return (null, "NOT_SUPPORTED");
            if (status != 200) return (null, "UNEXPECTED");
            return (Parse(await resp.Content.ReadAsStringAsync(cts.Token)), "") is (Dictionary<string, Answer> ok, _) ? (ok, "") : (null, "UNEXPECTED");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "TIMEOUT"); }
        catch (HttpRequestException ex) when (Outbound.Classify(ex).Category == "BLOCKED_ADDRESS") { return (null, "BLOCKED_ADDRESS"); }
        catch (HttpRequestException) { return (null, "UNREACHABLE"); }
    }

    /// <summary>Reads ITMS's answer. Null when it is not the expected shape (an HTML page, another API).</summary>
    internal static Dictionary<string, Answer> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("statuses", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var map = new Dictionary<string, Answer>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in list.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("request_id", out var id) || id.ValueKind != JsonValueKind.String) continue;
                string Text(string name) => s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                DateTime? at = DateTime.TryParse(Text("updated_at"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
                map[id.GetString()] = new Answer(s.TryGetProperty("received", out var r) && r.ValueKind == JsonValueKind.True, Text("stage"), Text("channel").ToUpperInvariant(), at);
            }
            return map;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Laptops by what is known about them, for the Dashboard: one per laptop and ITMS website (its latest sending),
    /// keyed "waiting", "received", "unknown" and by stage code.
    /// </summary>
    public static async Task<Dictionary<string, long>> CountsAsync(NpgsqlConnection conn)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal) { ["waiting"] = 0, ["received"] = 0, ["unknown"] = 0, ["rejected_by_itms"] = 0 };
        foreach (var s in Stages) counts[s.Code] = 0;
        foreach (var r in await Sql.RowsAsync(conn, null,
            @"WITH latest AS (
                  SELECT DISTINCT ON (integration_code, CASE WHEN serial_number <> '' THEN serial_number ELSE request_id::text END)
                         outcome, itms_stage
                  FROM itms_submissions
                  ORDER BY integration_code, CASE WHEN serial_number <> '' THEN serial_number ELSE request_id::text END,
                           (outcome IN ('RECEIVED', 'ALREADY_RECEIVED')) DESC, last_reported_at DESC)
              SELECT CASE WHEN outcome IN ('RECEIVED', 'ALREADY_RECEIVED') THEN CASE WHEN itms_stage = '' THEN 'unknown' ELSE itms_stage END
                          WHEN outcome = 'REJECTED' THEN 'rejected_by_itms' ELSE 'waiting' END AS k,
                     count(*) AS n, bool_or(outcome IN ('RECEIVED', 'ALREADY_RECEIVED')) AS got
              FROM latest GROUP BY 1"))
        {
            string k = (string)r["k"]; long n = (long)r["n"];
            counts[k] = counts.GetValueOrDefault(k) + n;
            if (r["got"] is true) counts["received"] += n;
        }
        return counts;
    }

    /// <summary>When ITMS was last asked successfully, and the most common reason stages are not known (empty when none).</summary>
    public static async Task<(DateTime? LastOk, string Problem)> HealthAsync(NpgsqlConnection conn)
    {
        var r = (await Sql.RowsAsync(conn, null,
            @"SELECT (SELECT max(itms_stage_checked_at) FROM itms_submissions WHERE itms_stage_error = '' AND itms_stage <> '') AS ok,
                     (SELECT itms_stage_error FROM itms_submissions WHERE outcome IN ('RECEIVED', 'ALREADY_RECEIVED') AND itms_stage = '' AND itms_stage_error <> ''
                      GROUP BY 1 ORDER BY count(*) DESC LIMIT 1) AS problem"))[0];
        return (r["ok"] as DateTime?, r["problem"] as string ?? "");
    }
}

/// <summary>Asks the ITMS websites for stages every few minutes, apart from page requests.</summary>
public sealed class ItmsStatusWorker : BackgroundService
{
    private readonly Database _db; private readonly IntegrationHttp _http; private readonly ILogger<ItmsStatusWorker> _log;
    public ItmsStatusWorker(Database db, IntegrationHttp http, ILogger<ItmsStatusWorker> log) { _db = db; _http = http; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await _db.OpenAsync(stoppingToken);
                await ItmsStatusSync.RunAsync(conn, _http.Client, _log, TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "ITMS stage check failed; the last known stages stay shown."); }
            try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
