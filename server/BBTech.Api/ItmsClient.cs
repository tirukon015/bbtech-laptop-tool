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
        string key = IntegrationStore.KeyOf(site);
        if (key == null && (string)site["auth_type"] != "NONE") return new(null, "NO_KEY", 0);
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
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            int status = (int)resp.StatusCode;
            if (status is 401 or 403) return new(null, "UNAUTHORIZED", status);
            if (status is 404 or 405) return new(null, "NOT_SUPPORTED", status);
            if (status is 400 or 422) return new(null, "INVALID_REQUEST", status);
            if (status >= 500) return new(null, "SERVER_ERROR", status);
            if (status != 200) return new(null, "UNEXPECTED", status);
            return new(await resp.Content.ReadAsStringAsync(cts.Token), "", status);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, "TIMEOUT", 0); }
        catch (HttpRequestException ex) when (Outbound.Classify(ex).Category == "BLOCKED_ADDRESS") { return new(null, "BLOCKED_ADDRESS", 0); }
        catch (HttpRequestException) { return new(null, "UNREACHABLE", 0); }
    }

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
