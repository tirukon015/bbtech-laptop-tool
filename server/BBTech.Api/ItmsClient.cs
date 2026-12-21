using System.Text;
using System.Text.Json;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: the one place the Hub talks to an ITMS website from. Every call goes through <see cref="ItmsApi.SendAsync"/>:
/// the connection's own address and key (never another connection's), the guarded outbound client
/// (<see cref="Outbound"/>: no redirects, internal addresses only when the connection allows them), a timeout on
/// every call, and one set of error categories. The key is put on the request and nowhere else: not in the answer,
/// not in a log, not in an exception.
///
/// One small class per group of ITMS operations sits on top of it:
///   <see cref="ItmsRequestsApi"/>   POST /api/devices/requests/status   (stage of requests ITMS received)
///   <see cref="ItmsLifecycleApi"/>  POST /api/devices/lifecycle          (counts per stage, laptops of a stage)
///   <see cref="ItmsTraceabilityApi"/> POST /api/devices/traceability      (what ITMS knows about one laptop)
///                                   POST /api/devices/traceability/references (a pointer to a Hub record, sent on purpose)
/// A new operation group is a new class like these two: build the body, call SendAsync, read the answer.
/// Parsing and storing stay with the feature (<see cref="ItmsStatusSync"/>, <see cref="ItmsLifecycle"/>); actions a
/// person starts are written to the audit log by the route that starts them.
/// </summary>
public static class ItmsApi
{
    /// <summary>The answer of one call: the text when ITMS answered 200, otherwise a category (and the HTTP status when there was one).</summary>
    public readonly record struct Answer(string Json, string Error, int HttpStatus)
    {
        public bool Ok => Json != null;
    }

    public const int MinTimeoutSeconds = 5, MaxTimeoutSeconds = 60;

    /// <summary>The categories every ITMS call can end in, in words. Never an address or a key.</summary>
    public static string ErrorText(string error) => error switch
    {
        "" or null => "",
        "NOT_SUPPORTED" => "This ITMS website does not have this function yet (it needs an update).",
        "UNAUTHORIZED" => "ITMS refused the Hub's API key for this connection.",
        "TIMEOUT" => "ITMS did not answer in time.",
        "UNREACHABLE" => "ITMS could not be reached.",
        "BLOCKED_ADDRESS" => "The ITMS address is on the Hub's own network and this connection is not allowed to use it.",
        "NO_KEY" => "The API key of this connection cannot be read. Enter it again under ITMS API Connections.",
        "DISABLED" => "This connection is switched off, so ITMS is not asked.",
        "NO_CONNECTION" => "This ITMS connection does not exist any more.",
        "INVALID_REQUEST" => "ITMS did not accept the request.",
        "SERVER_ERROR" => "ITMS answered with an error of its own.",
        "LAPTOP_NOT_FOUND" => "ITMS does not have this laptop.",
        "SERIAL_MISMATCH" => "ITMS refused it: the Stock ID does not belong to that ITMS laptop.",
        "RECORD_CONFLICT" => "ITMS refused it: this reference was already used for another laptop.",
        "WRONG_CONNECTION" => "This laptop has no submission to that ITMS website, so it is not asked.",
        _ => "ITMS gave an answer the Hub did not expect.",
    };

    /// <summary>
    /// Posts a JSON body to one path of one ITMS connection (<paramref name="site"/> is its integrations row).
    /// 200 gives the answer text; anything else a category: UNAUTHORIZED (401, 403), NOT_SUPPORTED (404, 405: an older
    /// ITMS without this address), INVALID_REQUEST (400, 422), SERVER_ERROR (5xx), TIMEOUT, UNREACHABLE,
    /// BLOCKED_ADDRESS, NO_KEY, UNEXPECTED.
    /// </summary>
    public static async Task<Answer> SendAsync(HttpClient http, Dictionary<string, object> site, string path, object body, CancellationToken ct)
    {
        var raw = await RawAsync(http, site, path, body, ct);
        if (raw.Error.Length > 0) return new(null, raw.Error, raw.Status);
        int status = raw.Status;
        if (status is 401 or 403) return new(null, "UNAUTHORIZED", status);
        if (status is 404 or 405) return new(null, "NOT_SUPPORTED", status);
        if (status is 400 or 422) return new(null, "INVALID_REQUEST", status);
        if (status >= 500) return new(null, "SERVER_ERROR", status);
        if (status != 200) return new(null, "UNEXPECTED", status);
        return new(raw.Text, "", status);
    }

    /// <summary>What ITMS answered, whatever the status: for operations whose answers other than 200 carry a meaning (see <see cref="ItmsTraceabilityApi"/>).</summary>
    public readonly record struct Raw(int Status, string Text, string Error);

    /// <summary>
    /// The call itself. Error is set only when there was no answer to read: TIMEOUT, UNREACHABLE, BLOCKED_ADDRESS, NO_KEY.
    /// The answer text is read up to 4 MB; a larger one counts as unexpected.
    /// </summary>
    public static async Task<Raw> RawAsync(HttpClient http, Dictionary<string, object> site, string path, object body, CancellationToken ct)
    {
        string key = IntegrationStore.KeyOf(site);
        if (key == null && (string)site["auth_type"] != "NONE") return new(0, null, "NO_KEY");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ((string)site["base_url"]).TrimEnd('/') + path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            req.Options.Set(Outbound.AllowInternal, (bool)site["allow_internal"]);
            IntegrationStore.Authorize(req, (string)site["auth_type"], (string)site["auth_header"], (string)site["auth_user"], key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp((int)(long)site["timeout_seconds"], MinTimeoutSeconds, MaxTimeoutSeconds)));
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            int status = (int)resp.StatusCode;
            if (resp.Content.Headers.ContentLength > MaxAnswerBytes) return new(status, null, "");
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, cts.Token)) > 0)
            {
                if (ms.Length + n > MaxAnswerBytes) return new(status == 200 ? 0 : status, null, status == 200 ? "UNEXPECTED" : "");
                ms.Write(buffer, 0, n);
            }
            return new(status, Encoding.UTF8.GetString(ms.ToArray()), "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(0, null, "TIMEOUT"); }
        catch (HttpRequestException ex) when (Outbound.Classify(ex).Category == "BLOCKED_ADDRESS") { return new(0, null, "BLOCKED_ADDRESS"); }
        catch (HttpRequestException) { return new(0, null, "UNREACHABLE"); }
        catch (IOException) { return new(0, null, "UNREACHABLE"); }
    }

    public const int MaxAnswerBytes = 4 * 1024 * 1024;

    /// <summary>The integrations row of an ITMS connection that is not removed. Null when there is none.</summary>
    public static async Task<Dictionary<string, object>> SiteAsync(Npgsql.NpgsqlConnection conn, string code) =>
        (await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE code = @c AND kind = 'ITMS' AND archived_at IS NULL", ("c", code ?? ""))).FirstOrDefault();

    /// <summary>Every ITMS connection that is switched on and has an address: the ones the workers ask.</summary>
    public static Task<List<Dictionary<string, object>>> EnabledSitesAsync(Npgsql.NpgsqlConnection conn) =>
        Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE kind = 'ITMS' AND enabled AND archived_at IS NULL AND base_url <> '' ORDER BY code");
}

/// <summary>ITMS operations about requests (laptops sent to ITMS): where each one is now.</summary>
public static class ItmsRequestsApi
{
    public const string StatusPath = "/api/devices/requests/status";

    /// <summary>Asks one ITMS website for the stage of up to 200 request ids it received.</summary>
    public static Task<ItmsApi.Answer> StatusAsync(HttpClient http, Dictionary<string, object> site, string[] requestIds, CancellationToken ct) =>
        ItmsApi.SendAsync(http, site, StatusPath, new Dictionary<string, object> { ["request_ids"] = requestIds }, ct);
}

/// <summary>ITMS operations about the lifecycle: laptops per stage, and the laptops of one stage.</summary>
public static class ItmsLifecycleApi
{
    public const string Path = "/api/devices/lifecycle";

    public static Task<ItmsApi.Answer> CountsAsync(HttpClient http, Dictionary<string, object> site, CancellationToken ct) =>
        ItmsApi.SendAsync(http, site, Path, new Dictionary<string, object>(), ct);

    public static Task<ItmsApi.Answer> LaptopsAsync(HttpClient http, Dictionary<string, object> site, string stage, string search, string status, string sort, int page, int pageSize, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["stage"] = stage, ["sort"] = sort, ["page"] = Math.Max(1, page), ["page_size"] = Math.Clamp(pageSize, 1, 200) };
        if (!string.IsNullOrWhiteSpace(search)) body["search"] = search.Trim().Length > 100 ? search.Trim().Substring(0, 100) : search.Trim();
        if (!string.IsNullOrWhiteSpace(status)) body["status"] = status.Trim();
        return ItmsApi.SendAsync(http, site, Path, body, ct);
    }
}

/// <summary>
/// ITMS operations about one laptop's history (contract: ITMS and Inspection Hub exchange v1).
/// Reading: what ITMS knows (stage, Initial QC reviews, Final Testing rounds, events, stage changes).
/// Writing: only a reference, a pointer to a Hub record that ITMS shows beside the laptop. It changes no ITMS field.
/// </summary>
public static class ItmsTraceabilityApi
{
    public const string Path = "/api/devices/traceability", ReferencesPath = "/api/devices/traceability/references";
    public static readonly string[] ReferenceKinds = { "inspection_history", "investigation", "issue", "final_testing", "qc", "note" };

    /// <summary>Asks by one or more of: the ITMS laptop ID, the Stock ID, the hardware serial number, request ids (at most 200). Never by model.</summary>
    public static Task<ItmsApi.Answer> HistoryAsync(HttpClient http, Dictionary<string, object> site, Guid? deviceId, string stockId, string hwSerial, IReadOnlyCollection<string> requestIds, CancellationToken ct)
    {
        var body = new Dictionary<string, object>();
        if (deviceId != null) body["device_id"] = deviceId.Value.ToString();
        if (!string.IsNullOrWhiteSpace(stockId)) body["stock_id"] = stockId.Trim();
        if (!string.IsNullOrWhiteSpace(hwSerial)) body["hw_serial"] = hwSerial.Trim();
        if (requestIds != null && requestIds.Count > 0) body["request_ids"] = requestIds.Take(200).ToArray();
        return ItmsApi.SendAsync(http, site, Path, body, ct);
    }

    /// <summary>How sending a reference ended. Error is a category of <see cref="ItmsApi.ErrorText"/>, or one of ITMS's own: LAPTOP_NOT_FOUND, SERIAL_MISMATCH, RECORD_CONFLICT, INVALID_REQUEST.</summary>
    public readonly record struct ReferenceAnswer(bool Ok, bool AlreadyRecorded, string ReceivedAt, string Error, int HttpStatus);

    public static async Task<ReferenceAnswer> SendReferenceAsync(HttpClient http, Dictionary<string, object> site, Dictionary<string, object> reference, CancellationToken ct)
    {
        var raw = await ItmsApi.RawAsync(http, site, ReferencesPath, reference, ct);
        if (raw.Error.Length > 0) return new(false, false, null, raw.Error, raw.Status);
        JsonElement root = default; bool json = false;
        try { if (!string.IsNullOrWhiteSpace(raw.Text)) { using var doc = JsonDocument.Parse(raw.Text); root = doc.RootElement.Clone(); json = root.ValueKind == JsonValueKind.Object; } }
        catch (JsonException) { json = false; }
        string Text(string name) => json && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (raw.Status is 200 or 201)
        {
            if (!json || !(root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)) return new(false, false, null, "UNEXPECTED", raw.Status);
            bool already = root.TryGetProperty("already_recorded", out var a) && a.ValueKind == JsonValueKind.True;
            return new(true, already, Text("received_at"), "", raw.Status);
        }
        string code = Text("code") ?? "";
        if (code is "LAPTOP_NOT_FOUND" or "SERIAL_MISMATCH" or "RECORD_CONFLICT" or "INVALID_REQUEST") return new(false, false, null, code, raw.Status);
        string category = raw.Status is 401 or 403 ? "UNAUTHORIZED" : raw.Status is 404 or 405 ? "NOT_SUPPORTED" : raw.Status is 400 or 422 ? "INVALID_REQUEST" : raw.Status >= 500 ? "SERVER_ERROR" : "UNEXPECTED";
        return new(false, false, null, category, raw.Status);
    }
}
