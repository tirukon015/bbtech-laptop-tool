using System.Text;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Outgoing integrations managed in the Hub ("API management"). Today there is one: ITMS laptop intake.
/// A secret is stored only encrypted ("dp1:" + ciphertext, ASP.NET Core Data Protection, keys in Hub:KeyDirectory),
/// is never returned to a browser, a log or the audit trail, and is handed only to a registered, active USB that
/// holds the separate permission to send to ITMS. The Hub never carries the specifications themselves.
/// </summary>
public static class IntegrationStore
{
    public const string Itms = "itms";
    public const string SuperAdmin = "Super Admin";
    public const string PermissionHoursKey = "itms.permission_hours";
    public const int DefaultPermissionHours = 24;

    /// <summary>Set at start, like the Wi-Fi protector, with its own purpose so the two can never decrypt each other.</summary>
    public static IDataProtector Protector { get; set; }
    private const string Prefix = "dp1:";

    /// <summary>Only a signed-in Super Admin manages integrations, credentials and the ITMS permission.</summary>
    public static bool MayManage(ServerUser user) => user != null && user.Active && string.Equals(user.Role, SuperAdmin, StringComparison.Ordinal);
    public static ApiReply Forbidden() => ApiReply.Error(403, "SUPER_ADMIN_REQUIRED", "Only a Super Admin can change API settings, credentials or the permission to send to ITMS.");

    private static string Protect(string secret)
    {
        if (Protector == null) throw new InvalidOperationException("Credential encryption is not configured.");
        return Prefix + Protector.Protect(secret);
    }

    /// <summary>The secret, or null when there is none or it cannot be decrypted (keys lost: an administrator enters it again).</summary>
    private static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal) || Protector == null) return null;
        try { return Protector.Unprotect(stored.Substring(Prefix.Length)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>Null when the address may be used; otherwise why not. HTTPS only, except this computer for tests.</summary>
    public static string AddressProblem(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return "Enter the address.";
        if (baseUrl.Length > 300 || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
            return "The address must look like https://example.com.";
        if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback) return "The address must use HTTPS.";
        if (!string.IsNullOrEmpty(u.UserInfo) || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return "The address must not contain a user name, a query or a fragment.";
        return null;
    }

    /// <summary>Rows for the Hub page. The stored secret never leaves this method.</summary>
    public static async Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, null, "SELECT * FROM integrations ORDER BY name");
        foreach (var r in rows)
        {
            string stored = (string)r["secret"];
            r.Remove("secret");
            r["credential"] = stored.Length == 0 ? "NOT_SET" : Unprotect(stored) == null ? "UNREADABLE" : "SET";
        }
        return rows;
    }

    public static async Task<ApiReply> SaveAsync(NpgsqlConnection conn, string code, string baseUrl, string environment, bool enabled, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        baseUrl = (baseUrl ?? "").Trim().TrimEnd('/'); environment = (environment ?? "").Trim().ToLowerInvariant();
        if (environment is not ("test" or "staging" or "production")) return ApiReply.Error(400, "INVALID_ENVIRONMENT", "Environment must be test, staging or production.");
        if (baseUrl.Length > 0 || enabled) { string p = AddressProblem(baseUrl); if (p != null) return ApiReply.Error(400, "INVALID_ADDRESS", p); }
        var old = await Sql.RowsAsync(conn, null, "SELECT base_url, environment, enabled, secret FROM integrations WHERE code = @c", ("c", code));
        if (old.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        if (enabled && Unprotect((string)old[0]["secret"]) == null) return ApiReply.Error(409, "NO_CREDENTIAL", "Save the credential before enabling this integration.");
        await Sql.ExecAsync(conn, null, "UPDATE integrations SET base_url = @u, environment = @e, enabled = @on, updated_at = now(), updated_by = @b WHERE code = @c",
            ("u", baseUrl), ("e", environment), ("on", enabled), ("b", by.UserId), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONFIG_CHANGED", code,
            old[0]["base_url"] + " (" + old[0]["environment"] + ", " + ((bool)old[0]["enabled"] ? "enabled" : "disabled") + ")",
            baseUrl + " (" + environment + ", " + (enabled ? "enabled" : "disabled") + ")", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>Stores a new secret (rotation). Only its last four characters are kept readable, and never the secret in the audit.</summary>
    public static async Task<ApiReply> RotateAsync(NpgsqlConnection conn, string code, string secret, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        secret = (secret ?? "").Trim();
        if (secret.Length is < 16 or > 500 || secret.Any(char.IsWhiteSpace) || secret.Any(ch => ch < 0x21 || ch > 0x7e))
            return ApiReply.Error(400, "INVALID_CREDENTIAL", "A credential is 16 to 500 printable characters without spaces.");
        bool had = (string)await Sql.ScalarAsync(conn, null, "SELECT secret FROM integrations WHERE code = @c", ("c", code)) is { Length: > 0 };
        int n = await Sql.ExecAsync(conn, null,
            "UPDATE integrations SET secret = @s, secret_hint = @h, secret_set_at = now(), secret_set_by = @b, last_test_at = NULL, last_test_ok = NULL, updated_at = now(), updated_by = @b WHERE code = @c",
            ("s", Protect(secret)), ("h", secret.Substring(secret.Length - 4)), ("b", by.UserId), ("c", code));
        if (n == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, had ? "API_CREDENTIAL_ROTATED" : "API_CREDENTIAL_SET", code, "", "ends in " + secret.Substring(secret.Length - 4), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    public static async Task<ApiReply> ClearAsync(NpgsqlConnection conn, string code, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        int n = await Sql.ExecAsync(conn, null,
            "UPDATE integrations SET secret = '', secret_hint = '', secret_set_at = NULL, secret_set_by = NULL, enabled = false, updated_at = now(), updated_by = @b WHERE code = @c", ("b", by.UserId), ("c", code));
        if (n == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CREDENTIAL_REMOVED", code, "", "integration disabled", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>
    /// Asks ITMS whether it accepts the stored key, without creating anything there: an empty object is sent, which ITMS
    /// refuses as invalid (422) after it has accepted the key, or as unauthorised (401) when it has not.
    /// </summary>
    public static async Task<ApiReply> TestAsync(NpgsqlConnection conn, string code, HttpClient http, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        var rows = await Sql.RowsAsync(conn, null, "SELECT base_url, secret FROM integrations WHERE code = @c", ("c", code));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        string url = (string)rows[0]["base_url"], key = Unprotect((string)rows[0]["secret"]);
        string problem = AddressProblem(url) ?? (key == null ? "No readable credential is saved." : null);
        string category = "";
        if (problem == null)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/api/devices/requests") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                req.Headers.TryAddWithoutValidation("x-itms-api-key", key);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                int status = (int)resp.StatusCode;
                if (status is 401 or 403) { problem = "ITMS refused the credential."; category = "UNAUTHORIZED"; }
                else if (status is 400 or 422) problem = null;   // the key was accepted; the empty test body was refused, as intended
                else if (status >= 500) { problem = "ITMS answered with a server error (" + status + ")."; category = "SERVER_ERROR"; }
                else if (status is >= 200 and < 300) problem = null;
                else { problem = "ITMS gave an unexpected answer (" + status + ")."; category = "UNEXPECTED"; }
            }
            catch (OperationCanceledException) { problem = "ITMS did not answer in time."; category = "TIMEOUT"; }
            catch (HttpRequestException) { problem = "ITMS could not be reached."; category = "UNREACHABLE"; }
        }
        else category = "NOT_CONFIGURED";
        await Sql.ExecAsync(conn, null,
            @"UPDATE integrations SET last_test_at = now(), last_test_ok = @ok,
                     last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                     last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END,
                     last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
            ("ok", problem == null), ("e", category), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONNECTION_TESTED", code, "", problem == null ? "ok" : category, "", null);
        return problem == null ? ApiReply.Ok(new Dictionary<string, object> { ["code"] = code }) : ApiReply.Error(409, category, problem);
    }

    public static async Task<int> PermissionHoursAsync(NpgsqlConnection conn)
    {
        string v = (string)await Sql.ScalarAsync(conn, null, "SELECT value FROM platform_settings WHERE key = @k", ("k", PermissionHoursKey));
        return int.TryParse(v, out int h) && h >= 1 && h <= 720 ? h : DefaultPermissionHours;
    }

    public static async Task<ApiReply> SetPermissionHoursAsync(NpgsqlConnection conn, string value, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        if (!int.TryParse(value, out int h) || h < 1 || h > 720) return ApiReply.Error(400, "INVALID_HOURS", "Use 1 to 720 hours.");
        int old = await PermissionHoursAsync(conn);
        await PlatformSettings.SetAsync(conn, PermissionHoursKey, h.ToString(), by.UserId);
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONFIG_CHANGED", PermissionHoursKey, old.ToString(), h.ToString(), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["hours"] = (long)h });
    }
}

/// <summary>What a USB is told about sending to ITMS. <see cref="Allowed"/> is false with a plain reason, or true with the fingerprint of the current address and key.</summary>
public sealed record ItmsPermissionState(bool Allowed, string Reason, string Sha256, int Hours, string BaseUrl, string Environment, string Key);

/// <summary>The permission of one USB to send specifications directly to ITMS: separate from activation, off by default.</summary>
public static class ItmsPermission
{
    /// <summary>Grants or withdraws the permission. A reason is always required and the change is kept in the USB's history and the audit log.</summary>
    public static async Task<ApiReply> SetAsync(NpgsqlConnection conn, string registrationId, bool allow, string reason, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        if (!BBTech.Core.Records.UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        reason = Regex.Replace((reason ?? "").Trim(), "\\s+", " ");
        if (reason.Length is < 3 or > 300) return ApiReply.Error(400, "REASON_REQUIRED", "Give a reason (3 to 300 characters).");
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, status, itms_submit FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", id.ToString()));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        bool was = (bool)rows[0]["itms_submit"];
        if (was == allow) return ApiReply.Error(409, "NO_CHANGE", allow ? "This USB already has the permission." : "This USB does not have the permission.");
        if (allow && (string)rows[0]["status"] != "ACTIVE") return ApiReply.Error(409, "USB_NOT_ACTIVE", "Only an active USB can be given the permission.");
        await Sql.ExecAsync(conn, tx, allow
            ? "UPDATE usb_devices SET itms_submit = true, itms_granted_by = @b, itms_granted_at = now(), itms_reason = @n WHERE registration_id = @r"
            : "UPDATE usb_devices SET itms_submit = false, itms_revoked_by = @b, itms_revoked_at = now(), itms_reason = @n WHERE registration_id = @r",
            ("b", by.UserId), ("n", reason), ("r", id.ToString()));
        await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, @t, @a, @d)",
            ("r", id.ToString()), ("g", (int)(long)rows[0]["generation"]), ("t", allow ? "ITMS_PERMISSION_GRANTED" : "ITMS_PERMISSION_REVOKED"), ("a", by.UserId), ("d", reason));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, allow ? "ITMS_PERMISSION_GRANTED" : "ITMS_PERMISSION_REVOKED", id.ToString(), was ? "allowed" : "not allowed", allow ? "allowed" : "not allowed", reason, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["itms_submit"] = allow });
    }

    /// <summary>
    /// Decides, for the USB that is asking now, whether it may send. The caller has already passed the gate
    /// (active, not held), but status is checked again here because the heartbeat is also open to inactive USBs.
    /// </summary>
    public static async Task<ItmsPermissionState> StateAsync(NpgsqlConnection conn, UsbRow usb)
    {
        int hours = await IntegrationStore.PermissionHoursAsync(conn);
        ItmsPermissionState No(string reason) => new(false, reason, "", hours, "", "", null);
        if (usb == null) return No("NOT_A_USB");
        if (usb.Status != "ACTIVE") return No("USB_NOT_ACTIVE");
        var row = await Sql.RowsAsync(conn, null, "SELECT itms_submit, identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.RegistrationId));
        if (row.Count == 0) return No("NOT_A_USB");
        if (!string.IsNullOrEmpty(row[0]["identity_hold"] as string)) return No("USB_HELD");
        if (!(bool)row[0]["itms_submit"]) return No("NOT_PERMITTED");
        var i = await Sql.RowsAsync(conn, null, "SELECT base_url, environment, enabled, secret FROM integrations WHERE code = @c", ("c", IntegrationStore.Itms));
        if (i.Count == 0 || !(bool)i[0]["enabled"]) return No("INTEGRATION_DISABLED");
        string url = (string)i[0]["base_url"], key = UnprotectForDelivery((string)i[0]["secret"]);
        if (key == null || IntegrationStore.AddressProblem(url) != null) return No("NOT_CONFIGURED");
        return new(true, "", Database.Sha256Hex("bbtech.itms.v1\n" + url + "\n" + key), hours, url, (string)i[0]["environment"], key);
    }

    private static string UnprotectForDelivery(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith("dp1:", StringComparison.Ordinal) || IntegrationStore.Protector == null) return null;
        try { return IntegrationStore.Protector.Unprotect(stored.Substring(4)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public static string Plain(string reason) => reason switch
    {
        "NOT_PERMITTED" => "This USB is not allowed to send to ITMS.",
        "USB_NOT_ACTIVE" => "This USB is not active.",
        "USB_HELD" => "This USB is held until an administrator checks it.",
        "INTEGRATION_DISABLED" => "Sending to ITMS is switched off in the Inspection Hub.",
        "NOT_CONFIGURED" => "ITMS is not set up in the Inspection Hub yet.",
        _ => "Only a registered BBTECH USB can send to ITMS.",
    };

    /// <summary>The public part, for the heartbeat and the permission check: never the address or the key.</summary>
    public static Dictionary<string, object> Public(ItmsPermissionState s) => new()
    {
        ["allowed"] = s.Allowed, ["reason"] = s.Reason, ["message"] = s.Allowed ? "" : Plain(s.Reason),
        ["sha256"] = s.Sha256, ["valid_hours"] = (long)s.Hours, ["checked_at"] = BBTech.Core.Records.RecordTime.Utc(DateTime.UtcNow),
    };

    /// <summary>The address and key, for a permitted USB only. Each delivery is written to the USB's history.</summary>
    public static async Task<ApiReply> CredentialAsync(NpgsqlConnection conn, UsbRow usb)
    {
        var s = await StateAsync(conn, usb);
        if (!s.Allowed) return ApiReply.Error(403, "ITMS_" + s.Reason, Plain(s.Reason));
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'ITMS_CREDENTIAL_DELIVERED', @a, @d)",
            ("r", usb.RegistrationId), ("g", usb.Generation), ("a", usb.RegistrationId), ("d", s.Environment));
        var body = Public(s);
        body["base_url"] = s.BaseUrl; body["environment"] = s.Environment; body["api_key"] = s.Key;
        return ApiReply.Ok(body);
    }

    private static readonly string[] Outcomes = { "RECEIVED", "ALREADY_RECEIVED", "FAILED", "REJECTED", "UNAUTHORIZED", "PENDING" };

    /// <summary>The USB reports how its own direct sending ended. Only the outcome is kept, never the specifications.</summary>
    public static async Task<ApiReply> ReportAsync(NpgsqlConnection conn, UsbRow usb, Dictionary<string, object> body)
    {
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        string S(string k, int max) { string v = (body?.GetValueOrDefault(k) as string ?? "").Trim(); return v.Length > max ? v.Substring(0, max) : v; }
        if (!Guid.TryParse(S("request_id", 40), out var requestId)) return ApiReply.Error(400, "INVALID_REQUEST_ID", "request_id must be a UUID.");
        string outcome = S("outcome", 20).ToUpperInvariant();
        if (!Outcomes.Contains(outcome)) return ApiReply.Error(400, "INVALID_OUTCOME", "Unknown outcome.");
        string category = Regex.Replace(S("error_category", 40).ToUpperInvariant(), "[^A-Z0-9_]", "");
        int? http = body != null && body.GetValueOrDefault("http_status") is long l && l is >= 100 and <= 599 ? (int)l : null;
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO itms_submissions (registration_id, request_id, outcome, error_category, http_status, serial_number)
              VALUES (@r, @q, @o, @c, @h, @s)
              ON CONFLICT (registration_id, request_id) DO UPDATE SET outcome = EXCLUDED.outcome, error_category = EXCLUDED.error_category,
                  http_status = EXCLUDED.http_status, attempts = itms_submissions.attempts + 1, last_reported_at = now()",
            ("r", usb.RegistrationId), ("q", requestId), ("o", outcome), ("c", category), ("h", (object)http), ("s", S("serial_number", 80)));
        bool ok = outcome is "RECEIVED" or "ALREADY_RECEIVED";
        if (outcome != "PENDING")
            await Sql.ExecAsync(conn, null,
                @"UPDATE integrations SET last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                         last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END,
                         last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
                ("ok", ok), ("e", category.Length > 0 ? category : outcome), ("c", IntegrationStore.Itms));
        return ApiReply.Ok(new Dictionary<string, object> { ["request_id"] = requestId.ToString(), ["outcome"] = outcome });
    }

    public static Task<List<Dictionary<string, object>>> RecentAsync(NpgsqlConnection conn, string registrationId, int limit) =>
        Sql.RowsAsync(conn, null,
            @"SELECT registration_id, request_id::text AS request_id, serial_number, outcome, error_category, http_status, attempts, last_reported_at
              FROM itms_submissions WHERE (@r = '' OR registration_id = @r) ORDER BY last_reported_at DESC LIMIT @n", ("r", registrationId ?? ""), ("n", limit));
}

/// <summary>The HTTP client used to test an integration from the Hub. It never follows a redirect, so a key is not carried to another address.</summary>
public sealed record IntegrationHttp(HttpClient Client);
