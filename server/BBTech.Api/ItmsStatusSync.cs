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
        ("DELIVERED", "Sold", "Sold in ITMS. ITMS sends the word DELIVERED for this; whether it was shipped is reported apart."),
        ("REJECTED", "Rejected at initial QC", "The reviewer rejected the inspection in ITMS."),
        ("REMOVED", "Removed in ITMS", "The device record was deleted in ITMS."),
    };

    /// <summary>
    /// Stages after which ITMS is not asked again. One exception from 2.15.0: a sold laptop (DELIVERED) can still be
    /// shipped, so it is asked about, less often, until ITMS reports the shipment as delivered. A sold laptop whose
    /// ITMS reports no shipment at all (an older ITMS) is asked once a day, in case that ITMS is updated.
    /// </summary>
    private static readonly string[] Final = { "DELIVERED", "REJECTED", "REMOVED" };

    /// <summary>2.15.0: what ITMS can report about Final Testing, with what the Hub calls it. Anything else is "not reported".</summary>
    public static readonly (string Code, string Label)[] FinalTestingStates =
    {
        ("none", "Not started"), ("pending_final_testing", "Pending Final Testing"), ("pending_final_qc", "Pending Final QC"),
        ("approved", "Approved"), ("failed", "Failed"),
    };

    /// <summary>2.15.0: what ITMS can report about shipment. Anything else is "not reported".</summary>
    public static readonly (string Code, string Label)[] ShipmentStates = { ("not_shipped", "Not shipped"), ("shipped", "Shipped"), ("delivered", "Delivered") };

    public const string NotReported = "Not reported by ITMS";
    public static string FinalTestingLabel(string code) => FinalTestingStates.FirstOrDefault(s => s.Code == code).Label ?? NotReported;
    public static string ShipmentLabel(string code) => ShipmentStates.FirstOrDefault(s => s.Code == code).Label ?? NotReported;

    /// <summary>The word as the Hub stores it when it is one of the known ones; null (not reported) for anything else.</summary>
    internal static string Known((string Code, string Label)[] words, string value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return words.Any(w => w.Code == v) ? v : null;
    }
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
                  WHERE integration_code = @c AND outcome IN ('RECEIVED', 'ALREADY_RECEIVED')
                    AND (NOT (itms_stage = ANY (@f)) AND (itms_stage_checked_at IS NULL OR itms_stage_checked_at < now() - @age)
                         OR itms_stage = 'DELIVERED' AND itms_shipment_status IN ('not_shipped', 'shipped') AND itms_stage_checked_at < now() - @age * 12
                         OR itms_stage = 'DELIVERED' AND itms_shipment_status IS NULL AND itms_stage_checked_at < now() - interval '1 day')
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
                             itms_final_testing_status = CASE WHEN @known THEN @ft::text ELSE itms_final_testing_status END,
                             itms_final_tested_at = CASE WHEN @known THEN @ftat::timestamptz ELSE itms_final_tested_at END,
                             itms_shipment_status = CASE WHEN @known THEN @sh::text ELSE itms_shipment_status END,
                             itms_shipped_at = CASE WHEN @known THEN @shat::timestamptz ELSE itms_shipped_at END,
                             itms_reported_at = CASE WHEN @known THEN now() ELSE itms_reported_at END,
                             itms_stage_error = @e
                      WHERE integration_code = @c AND request_id = @id::uuid",
                    ("known", known), ("s", known ? a.Stage : ""), ("ch", known && a.Channel is "FC" or "SHP" ? a.Channel : ""),
                    ("at", (object)a.UpdatedAt ?? DBNull.Value),
                    // Exactly what this answer said: a field ITMS left out is "not reported", also when an earlier answer had it.
                    ("ft", (object)a.FinalTesting ?? DBNull.Value),
                    ("ftat", (object)a.FinalTestedAt ?? DBNull.Value),
                    ("sh", (object)a.Shipment ?? DBNull.Value),
                    ("shat", (object)a.ShippedAt ?? DBNull.Value),
                    ("e", known ? "" : a.Received ? "UNEXPECTED" : "NOT_FOUND_IN_ITMS"), ("c", code), ("id", id));
            }
        }
        return updated;
    }

    /// <summary>One request in ITMS's answer. FinalTesting and Shipment are null when ITMS did not report them (or sent a word the Hub does not know).</summary>
    internal readonly record struct Answer(bool Received, string Stage, string Channel, DateTime? UpdatedAt,
        string FinalTesting = null, DateTime? FinalTestedAt = null, string Shipment = null, DateTime? ShippedAt = null);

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
                DateTime? Time(string name) => DateTime.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
                // 2.15.0: four optional fields. Absent, null, not text or an unknown word all read as "not reported".
                map[id.GetString()] = new Answer(s.TryGetProperty("received", out var r) && r.ValueKind == JsonValueKind.True, Text("stage"), Text("channel").ToUpperInvariant(), Time("updated_at"),
                    Known(FinalTestingStates, Text("final_testing_status")), Time("final_tested_at"), Known(ShipmentStates, Text("shipment_status")), Time("shipped_at"));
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

    /// <summary>
    /// 2.15.0: laptops ITMS confirmed, by the Final Testing and shipment ITMS reported for them (one per laptop and ITMS
    /// website, as in <see cref="CountsAsync"/>). Keys "ft:" and "ship:" plus the stored word; "ft:" and "ship:" alone
    /// count the laptops ITMS reported nothing for.
    /// </summary>
    public static async Task<Dictionary<string, long>> ReportedAsync(NpgsqlConnection conn)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal) { ["ft:"] = 0, ["ship:"] = 0 };
        foreach (var s in FinalTestingStates) counts["ft:" + s.Code] = 0;
        foreach (var s in ShipmentStates) counts["ship:" + s.Code] = 0;
        foreach (var r in await Sql.RowsAsync(conn, null,
            @"WITH latest AS (
                  SELECT DISTINCT ON (integration_code, CASE WHEN serial_number <> '' THEN serial_number ELSE request_id::text END)
                         outcome, itms_final_testing_status AS ft, itms_shipment_status AS sh
                  FROM itms_submissions
                  ORDER BY integration_code, CASE WHEN serial_number <> '' THEN serial_number ELSE request_id::text END,
                           (outcome IN ('RECEIVED', 'ALREADY_RECEIVED')) DESC, last_reported_at DESC)
              SELECT coalesce(ft, '') AS ft, coalesce(sh, '') AS sh, count(*) AS n FROM latest WHERE outcome IN ('RECEIVED', 'ALREADY_RECEIVED') GROUP BY 1, 2"))
        {
            long n = (long)r["n"];
            string ft = "ft:" + (string)r["ft"], sh = "ship:" + (string)r["sh"];
            counts[ft] = counts.GetValueOrDefault(ft) + n;
            counts[sh] = counts.GetValueOrDefault(sh) + n;
        }
        return counts;
    }

    /// <summary>When ITMS was last asked successfully, and the most common reason stages are not known (empty when none).</summary>
    public static async Task<(DateTime? LastOk, string Problem)> HealthAsync(NpgsqlConnection conn)
    {
        var r = (await Sql.RowsAsync(conn, null,
            @"SELECT (SELECT max(itms_reported_at) FROM itms_submissions) AS ok,
                     (SELECT itms_stage_error FROM itms_submissions WHERE outcome IN ('RECEIVED', 'ALREADY_RECEIVED') AND itms_stage = '' AND itms_stage_error <> ''
                      GROUP BY 1 ORDER BY count(*) DESC LIMIT 1) AS problem"))[0];
        // Rows carry times as UTC text (Sql.Wire), so the time is read back from text. Before 2.15.0 it was cast as a
        // DateTime, was always empty, and the Dashboard never said when ITMS last answered.
        DateTime? ok = DateTime.TryParse(r["ok"] as string, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        return (ok, r["problem"] as string ?? "");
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
