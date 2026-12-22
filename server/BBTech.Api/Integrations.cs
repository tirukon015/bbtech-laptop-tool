using BBTech.Core.Integration;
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

    /// <summary>Null when the address may be used; otherwise why not. HTTPS only; plain HTTP only for this computer (tests) or a connection authorised as an internal service.</summary>
    public static string AddressProblem(string baseUrl, bool allowInternal = false)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return "Enter the address.";
        if (baseUrl.Length > 300 || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
            return "The address must look like https://example.com.";
        if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback && !allowInternal) return "The address must use HTTPS.";
        if (!string.IsNullOrEmpty(u.UserInfo) || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return "The address must not contain a user name, a query or a fragment.";
        return null;
    }

    public const string PathKey = "itms.path", Direct = "DIRECT", Relay = "RELAY";
    public static readonly string[] Environments = { "test", "staging", "production", "cloud", "custom" };
    public static readonly string[] Kinds = { "ITMS", "PERFORMANCE", "HUB", "CLOUD", "OTHER" };
    public static readonly string[] AuthTypes = { "API_KEY", "BEARER", "BASIC", "NONE" };

    /// <summary>What each kind of endpoint is, in plain words, for the page.</summary>
    public static string KindText(string kind) => kind switch
    {
        "ITMS" => "ITMS (laptops are sent here)",
        "PERFORMANCE" => "Employee performance reporting",
        "HUB" => "Inspection Hub",
        "CLOUD" => "Cloud service",
        _ => "Other system",
    };

    /// <summary>The further fields of a profile. Null members keep the stored value.</summary>
    public sealed record ProfileEdit(string Name, string ApiVersion, string AuthType, string AuthHeader, string AuthUser, string Timeout, string TestPath, string EndpointPath = null);

    /// <summary>The one way of sending to ITMS: DIRECT (the laptop sends, 2.4) or RELAY (the Hub forwards, 1.7). Never both.</summary>
    public static async Task<string> PathAsync(NpgsqlConnection conn) =>
        string.Equals((string)await Sql.ScalarAsync(conn, null, "SELECT value FROM platform_settings WHERE key = @k", ("k", PathKey)), Relay, StringComparison.OrdinalIgnoreCase) ? Relay : Direct;

    public static async Task<ApiReply> SetPathAsync(NpgsqlConnection conn, string path, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        path = (path ?? "").Trim().ToUpperInvariant();
        if (path is not (Direct or Relay)) return ApiReply.Error(400, "INVALID_PATH", "Choose direct sending or the Hub relay.");
        string old = await PathAsync(conn);
        if (old == path) return ApiReply.Error(409, "NO_CHANGE", "This is already the chosen way.");
        await PlatformSettings.SetAsync(conn, PathKey, path, by.UserId);
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONFIG_CHANGED", PathKey, old, path, "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["path"] = path });
    }

    /// <summary>Rows for the Hub page. The stored secret never leaves this method.</summary>
    public static async Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn, bool archived = false)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT i.*, (SELECT count(*) FROM usb_devices u WHERE u.integration_code = i.code) AS usbs
              FROM integrations i WHERE (@all OR i.archived_at IS NULL) ORDER BY i.archived_at NULLS FIRST, i.kind, i.name", ("all", archived));
        foreach (var r in rows)
        {
            string stored = (string)r["secret"];
            r.Remove("secret");
            r["credential"] = stored.Length == 0 ? "NOT_SET" : Unprotect(stored) == null ? "UNREADABLE" : "SET";
        }
        return rows;
    }

    public static async Task<Dictionary<string, object>> FindAsync(NpgsqlConnection conn, string code) =>
        (await ListAsync(conn, true)).FirstOrDefault(r => (string)r["code"] == code);

    private static string Slug(string name)
    {
        string s = Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (s.Length > 40) s = s.Substring(0, 40).Trim('-');
        return s.Length == 0 || s is "new" or "path" or "permission-hours" or "queue" ? "profile-" + (s.Length == 0 ? "1" : s) : s;   // never the name of a page
    }

    /// <summary>A new, disabled profile. (The is_default flag it still sets is not read since 2.12.0: nothing falls back to a default.)</summary>
    public static async Task<ApiReply> CreateAsync(NpgsqlConnection conn, string name, string kind, string environment, ServerUser by, bool draft = false)
    {
        if (!MayManage(by)) return Forbidden();
        name = Regex.Replace((name ?? "").Trim(), "\\s+", " "); kind = (kind ?? "").Trim().ToUpperInvariant(); environment = (environment ?? "").Trim().ToLowerInvariant();
        if (name.Length is < 2 or > 60) return ApiReply.Error(400, "INVALID_NAME", "Give the profile a name (2 to 60 characters).");
        if (!Kinds.Contains(kind)) return ApiReply.Error(400, "INVALID_KIND", "Choose what this address is.");
        if (!Environments.Contains(environment)) return ApiReply.Error(400, "INVALID_ENVIRONMENT", "Choose the environment.");
        if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM integrations WHERE lower(name) = lower(@n) AND archived_at IS NULL", ("n", name)) > 0)
            return ApiReply.Error(409, "NAME_IN_USE", "A profile with this name already exists.");
        string code = Slug(name);
        for (int i = 2; (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM integrations WHERE code = @c", ("c", code)) > 0; i++) code = Slug(name) + "-" + i;
        // The first saved connection of a kind becomes its default. A draft of the guided set-up does so when it is saved.
        bool first = !draft && (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM integrations WHERE kind = @k AND is_default AND archived_at IS NULL", ("k", kind)) == 0;
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO integrations (code, name, service, kind, environment, auth_type, auth_header, is_default, updated_by, created_by, saved_at)
              VALUES (@c, @n, @s, @k, @e, @t, @h, @d, @b, @b, CASE WHEN @draft THEN NULL ELSE now() END)",
            ("c", code), ("n", name), ("s", kind == "ITMS" ? "ITMS" : kind == "PERFORMANCE" ? "Employee performance" : name), ("k", kind), ("e", environment),
            ("t", kind == "ITMS" ? "API_KEY" : "BEARER"), ("h", kind == "ITMS" ? "x-itms-api-key" : "x-api-key"), ("d", first), ("b", by.UserId), ("draft", draft));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_PROFILE_CREATED", code, "", name + " (" + KindText(kind) + ", " + environment + ")", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    public static async Task<ApiReply> SaveAsync(NpgsqlConnection conn, string code, string baseUrl, string environment, bool enabled, ServerUser by, ProfileEdit more = null)
    {
        if (!MayManage(by)) return Forbidden();
        baseUrl = (baseUrl ?? "").Trim().TrimEnd('/'); environment = (environment ?? "").Trim().ToLowerInvariant();
        if (!Environments.Contains(environment)) return ApiReply.Error(400, "INVALID_ENVIRONMENT", "Environment must be test, staging, production, cloud or custom.");
        var old = await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE code = @c", ("c", code));
        if (old.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        var o = old[0];
        bool internalOk = (bool)o["allow_internal"];
        if (baseUrl.Length > 0 || enabled)
        {
            string p = AddressProblem(baseUrl, internalOk) ?? Outbound.SaveProblem(baseUrl, internalOk);
            if (p != null) return ApiReply.Error(400, "INVALID_ADDRESS", p);
        }
        if (o["archived_at"] != null) return ApiReply.Error(409, "ARCHIVED", "This profile is archived. Create a new one.");
        string kind = (string)o["kind"];
        // Production data and its key never travel unencrypted, whatever else is allowed for this connection.
        if (environment == "production" && baseUrl.Length > 0 && !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return ApiReply.Error(400, "INVALID_ADDRESS", "A production address must start with https://.");
        string name = (string)o["name"], apiVersion = (string)o["api_version"], authType = (string)o["auth_type"], header = (string)o["auth_header"], user = (string)o["auth_user"], testPath = (string)o["test_path"], endpoint = (string)o["endpoint_path"];
        int timeout = (int)(long)o["timeout_seconds"];
        if (more != null)
        {
            if (more.Name != null) name = Regex.Replace(more.Name.Trim(), "\\s+", " ");
            if (name.Length is < 2 or > 60) return ApiReply.Error(400, "INVALID_NAME", "Give the profile a name (2 to 60 characters).");
            if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM integrations WHERE lower(name) = lower(@n) AND code <> @c AND archived_at IS NULL", ("n", name), ("c", code)) > 0)
                return ApiReply.Error(409, "NAME_IN_USE", "Another profile has this name.");
            if (more.ApiVersion != null) apiVersion = more.ApiVersion.Trim();
            if (!Regex.IsMatch(apiVersion, "^[A-Za-z0-9._-]{0,20}$")) return ApiReply.Error(400, "INVALID_API_VERSION", "The API version is at most 20 letters, digits, dots or dashes, for example 1.0 or v2.");
            if (more.AuthType != null) authType = more.AuthType.Trim().ToUpperInvariant();
            if (!AuthTypes.Contains(authType)) return ApiReply.Error(400, "INVALID_AUTH_TYPE", "Choose how the system checks the credential.");
            if (kind == "ITMS" && authType == "NONE") return ApiReply.Error(400, "INVALID_AUTH_TYPE", "ITMS always needs a credential.");
            if (more.AuthHeader != null) header = more.AuthHeader.Trim();
            if (authType == "API_KEY" && !Regex.IsMatch(header, "^[A-Za-z][A-Za-z0-9-]{1,59}$")) return ApiReply.Error(400, "INVALID_HEADER", "Give the name of the header that carries the key, for example x-api-key.");
            if (authType == "API_KEY" && header.ToLowerInvariant() is "host" or "content-length" or "content-type" or "cookie" or "user-agent")
                return ApiReply.Error(400, "INVALID_HEADER", "This header cannot carry a key.");
            if (more.AuthUser != null) user = more.AuthUser.Trim();
            if (authType == "BASIC" && (user.Length is < 1 or > 100 || user.Contains(':') || user.Any(ch => ch < 0x21 || ch > 0x7e)))
                return ApiReply.Error(400, "INVALID_USER", "Give the user name for basic authentication (no spaces or colon).");
            if (more.Timeout != null && (!int.TryParse(more.Timeout, out timeout) || timeout < 3 || timeout > 120)) return ApiReply.Error(400, "INVALID_TIMEOUT", "The timeout is 3 to 120 seconds.");
            if (more.TestPath != null) testPath = more.TestPath.Trim();
            if (testPath.Length > 0 && (testPath.Length > 200 || !testPath.StartsWith("/", StringComparison.Ordinal) || testPath.Contains("//") || testPath.Any(ch => ch <= 0x20 || ch > 0x7e)))
                return ApiReply.Error(400, "INVALID_TEST_PATH", "The test path starts with / and has no spaces, for example /health.");
            if (more.EndpointPath != null) endpoint = more.EndpointPath.Trim();
            if (kind == "ITMS") endpoint = "";   // ITMS contract 1.0 fixes it: /api/devices/requests
            if (PathProblem(endpoint) is string ep) return ApiReply.Error(400, "INVALID_ENDPOINT", ep);
        }
        if (enabled && authType != "NONE" && Unprotect((string)o["secret"]) == null) return ApiReply.Error(409, "NO_CREDENTIAL", "Save the credential before enabling this integration.");
        if (baseUrl.Length > 0)
        {
            // One address is one environment: a staging profile can never point at the production system by a slip.
            var clash = await Sql.RowsAsync(conn, null,
                "SELECT name, environment FROM integrations WHERE code <> @c AND archived_at IS NULL AND lower(base_url) = lower(@u) AND environment <> @e LIMIT 1",
                ("c", code), ("u", baseUrl), ("e", environment));
            if (clash.Count > 0) return ApiReply.Error(409, "ADDRESS_IN_OTHER_ENVIRONMENT",
                "This address is already saved as \"" + clash[0]["name"] + "\" (" + clash[0]["environment"] + "). One address cannot be two environments.");
        }
        bool same = string.Equals((string)o["base_url"], baseUrl, StringComparison.OrdinalIgnoreCase) && (string)o["auth_type"] == authType && (string)o["auth_header"] == header && (string)o["auth_user"] == user
            && (string)o["endpoint_path"] == endpoint && (string)o["test_path"] == testPath;
        // It stays on when nothing a test speaks for was changed; it is switched on only with a test that succeeded for
        // exactly this address and sign-in. Saving never makes a connection live on a guess.
        if (enabled && !(same && ((bool)o["enabled"] || o["last_test_ok"] is true)))
            return ApiReply.Error(409, "NOT_TESTED", "Save the connection switched off, test it, then enable it. It can be on only after a test that succeeded.");
        await Sql.ExecAsync(conn, null,
            @"UPDATE integrations SET base_url = @u, environment = @e, enabled = @on, name = @n, api_version = @v, auth_type = @t, auth_header = @h, auth_user = @au,
                     timeout_seconds = @to, test_path = @tp, endpoint_path = @ep, updated_at = now(), updated_by = @b,
                     last_test_at = CASE WHEN @same THEN last_test_at END, last_test_ok = CASE WHEN @same THEN last_test_ok END WHERE code = @c",
            // A test speaks for the address and sign-in it was made with: change either, and the connection is "not tested" again.
            ("same", same),
            ("ep", endpoint),
            ("u", baseUrl), ("e", environment), ("on", enabled), ("n", name), ("v", apiVersion), ("t", authType), ("h", header), ("au", user), ("to", timeout), ("tp", testPath),
            ("b", by.UserId), ("c", code));
        string Describe(string url, object ep, object env, bool on, object type, object to) => url + ep + " (" + env + ", " + (on ? "enabled" : "disabled") + ", " + type + ", " + to + " s)";
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONFIG_CHANGED", code,
            Describe((string)o["base_url"], o["endpoint_path"], o["environment"], (bool)o["enabled"], o["auth_type"], o["timeout_seconds"]), Describe(baseUrl, endpoint, environment, enabled, authType, timeout), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>Takes a profile out of use. The row and its history stay; the credential is erased.</summary>
    public static async Task<ApiReply> ArchiveAsync(NpgsqlConnection conn, string code, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        var rows = await Sql.RowsAsync(conn, null, "SELECT name, is_default, archived_at FROM integrations WHERE code = @c", ("c", code));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such profile.");
        if (rows[0]["archived_at"] != null) return ApiReply.Error(409, "NO_CHANGE", "This profile is already archived.");
        // A retired USB sends nothing and can never be given a website again: it does not keep a connection alive. It is released below.
        long usbs = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_devices WHERE integration_code = @c AND status <> 'RETIRED'", ("c", code));
        if (usbs > 0) return ApiReply.Error(409, "IN_USE", (usbs == 1 ? "1 USB that is in use sends" : usbs + " USBs that are in use send") + " to this ITMS website. Give " + (usbs == 1 ? "it" : "them") + " another ITMS website (or no permission) on the USB's page first, then delete the connection.");
        // Work bound to this connection would otherwise wait forever, or (worse) reach another system under the same id.
        long queued = (long)await Sql.ScalarAsync(conn, null,
            @"SELECT (SELECT count(*) FROM itms_outbox WHERE connection_code = @c AND state IN ('PENDING', 'PROCESSING', 'FAILED', 'UNCONFIRMED'))
                   + (SELECT count(*) FROM performance_deliveries WHERE coalesce(sent_to_code, connection_code) = @c AND state IN ('PENDING', 'PROCESSING', 'RETRY_SCHEDULED'))", ("c", code));
        if (queued > 0) return ApiReply.Error(409, "IN_USE", queued + " item(s) are still waiting to be delivered to this connection. Let them finish, or cancel them in the delivery queue, first.");
        await using var tx = await conn.BeginTransactionAsync();
        foreach (var r in await Sql.RowsAsync(conn, tx, "UPDATE integrations SET backup_code = NULL, failover_after = 0, updated_at = now(), updated_by = @b WHERE backup_code = @c RETURNING code", ("b", by.UserId), ("c", code)))
            await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "API_ROUTING_CHANGED", (string)r["code"], "backup " + code, "no backup (backup archived)", "", null);
        await Sql.ExecAsync(conn, tx,
            "UPDATE integrations SET archived_at = now(), enabled = false, is_default = false, secret = '', secret_hint = '', secret_set_at = NULL, secret_set_by = NULL, report_period = 'OFF', updated_at = now(), updated_by = @b WHERE code = @c",
            ("b", by.UserId), ("c", code));
        await Sql.ExecAsync(conn, tx, "UPDATE usb_groups SET integration_code = NULL WHERE integration_code = @c", ("c", code));   // left from before 2.12; no longer read
        foreach (var r in await Sql.RowsAsync(conn, tx,
            "UPDATE usb_devices SET integration_code = NULL, itms_submit = false, itms_revoked_by = @b, itms_revoked_at = now(), itms_reason = 'ITMS connection deleted' WHERE integration_code = @c AND status = 'RETIRED' RETURNING registration_id, generation",
            ("b", by.UserId), ("c", code)))
        {
            await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'ITMS_PROFILE_ASSIGNED', @a, 'none')", ("r", (string)r["registration_id"]), ("g", Convert.ToInt32(r["generation"])), ("a", by.UserId));
            await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "USB_ITMS_DESTINATION", (string)r["registration_id"], code, "none", "retired USB released: its ITMS connection was deleted", null);
        }
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "API_PROFILE_ARCHIVED", code, (string)rows[0]["name"], "removed, credential erased", "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>
    /// The one ITMS website a USB sends to (2.12.0). Having one is the USB's authorisation to send; an empty code takes
    /// it away. Only a Super Admin decides this, and only a connection that is switched on can be chosen. The change is
    /// kept in the USB's history and the audit log, and reaches the Laptop Tool at its next sync.
    /// </summary>
    public static Task<ApiReply> AssignAsync(NpgsqlConnection conn, string registrationId, string code, ServerUser by) => AssignAsync(conn, null, registrationId, code, by);

    internal static async Task<ApiReply> AssignAsync(NpgsqlConnection conn, NpgsqlTransaction outer, string registrationId, string code, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        if (!BBTech.Core.Records.UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        code = (code ?? "").Trim();
        var tx = outer ?? await conn.BeginTransactionAsync();
        try
        {
            var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, status, integration_code FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", id.ToString()));
            if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
            string old = rows[0]["integration_code"] as string ?? "";
            if (old == code) return ApiReply.Error(409, "NO_CHANGE", code.Length == 0 ? "ITMS submission is already disabled for this USB." : "This USB already sends to that ITMS website.");
            string name = "", environment = "";
            if (code.Length > 0)
            {
                if ((string)rows[0]["status"] == "RETIRED") return ApiReply.Error(409, "USB_RETIRED", "A retired USB cannot be given an ITMS website.");
                var target = await Sql.RowsAsync(conn, tx, "SELECT name, environment, enabled FROM integrations WHERE code = @c AND kind = 'ITMS' AND archived_at IS NULL AND saved_at IS NOT NULL", ("c", code));
                if (target.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such ITMS connection.");
                if (!(bool)target[0]["enabled"]) return ApiReply.Error(409, "CONNECTION_DISABLED", "\"" + target[0]["name"] + "\" is switched off. Enable it under API Connections first.");
                name = (string)target[0]["name"]; environment = (string)target[0]["environment"];
            }
            string oldText = old.Length == 0 ? "none" : old, newText = code.Length == 0 ? "none" : code + " (" + name + ", " + environment + ")";
            await Sql.ExecAsync(conn, tx, code.Length > 0
                ? "UPDATE usb_devices SET integration_code = @c, itms_submit = true, itms_granted_by = @b, itms_granted_at = now(), itms_reason = @n WHERE registration_id = @r"
                : "UPDATE usb_devices SET integration_code = NULL, itms_submit = false, itms_revoked_by = @b, itms_revoked_at = now(), itms_reason = @n WHERE registration_id = @r",
                ("c", code), ("b", by.UserId), ("n", code.Length > 0 ? "Sends to " + name + " (" + environment + ")" : "ITMS submission disabled"), ("r", id.ToString()));
            await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'ITMS_PROFILE_ASSIGNED', @a, @d)",
                ("r", id.ToString()), ("g", (int)(long)rows[0]["generation"]), ("a", by.UserId), ("d", newText));
            await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "USB_ITMS_DESTINATION", id.ToString(), oldText, newText, "", null);
            if (outer == null) await tx.CommitAsync();
            return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["profile"] = code, ["name"] = name, ["environment"] = environment });
        }
        finally { if (outer == null) await tx.DisposeAsync(); }
    }

    /// <summary>Null when the text can be a key or password; otherwise why not.</summary>
    public static string CredentialProblem(string secret) =>
        string.IsNullOrEmpty(secret) ? "Enter the key." :
        secret.Length is < 16 or > 500 || secret.Any(char.IsWhiteSpace) || secret.Any(ch => ch < 0x21 || ch > 0x7e) ? "A credential is 16 to 500 printable characters without spaces." : null;

    /// <summary>
    /// Switches a connection on or off, and nothing else. Switching on needs an address, a readable key and a test that
    /// succeeded since either was last changed: a connection is never live on the strength of a guess.
    /// </summary>
    public static async Task<ApiReply> SetEnabledAsync(NpgsqlConnection conn, string code, bool on, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        var rows = await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE code = @c", ("c", code));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
        var r = rows[0];
        if (r["archived_at"] != null) return ApiReply.Error(409, "ARCHIVED", "This connection is archived.");
        if ((bool)r["enabled"] == on) return ApiReply.Error(409, "NO_CHANGE", on ? "The connection is already switched on." : "The connection is already switched off.");
        if (on)
        {
            if (r["saved_at"] == null) return ApiReply.Error(409, "NOT_SAVED", "Save the connection first. It can be activated after it is saved.");
            if (AddressProblem((string)r["base_url"], (bool)r["allow_internal"]) != null) return ApiReply.Error(409, "NOT_CONFIGURED", "Enter the server URL first.");
            if ((string)r["kind"] == "PERFORMANCE" && ((string)r["endpoint_path"]).Length == 0) return ApiReply.Error(409, "NOT_CONFIGURED", "Enter the endpoint that receives the reports first.");
            if ((string)r["auth_type"] != "NONE" && Unprotect((string)r["secret"]) == null) return ApiReply.Error(409, "NO_CREDENTIAL", "Save the key first.");
            if (r["last_test_ok"] is not true) return ApiReply.Error(409, "NOT_TESTED", "Test the connection first. It can be activated only after a test that succeeded.");
        }
        await Sql.ExecAsync(conn, null, "UPDATE integrations SET enabled = @on, updated_at = now(), updated_by = @b WHERE code = @c", ("on", on), ("b", by.UserId), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, on ? "API_CONNECTION_ACTIVATED" : "API_CONNECTION_DISABLED", code, on ? "disabled" : "enabled", on ? "enabled" : "disabled",
            (string)r["base_url"] + " (" + r["environment"] + ")", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>
    /// Stores a new secret (rotation). Only its last four characters are kept readable, and never the secret in the audit.
    /// The connection is switched off until the new key has passed a test (2.12.0): no USB is handed an unchecked key.
    /// </summary>
    public static async Task<ApiReply> RotateAsync(NpgsqlConnection conn, string code, string secret, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        secret = (secret ?? "").Trim();
        if (CredentialProblem(secret) is string bad) return ApiReply.Error(400, "INVALID_CREDENTIAL", bad);
        bool had = (string)await Sql.ScalarAsync(conn, null, "SELECT secret FROM integrations WHERE code = @c", ("c", code)) is { Length: > 0 };
        int n = await Sql.ExecAsync(conn, null,
            "UPDATE integrations SET secret = @s, secret_hint = @h, secret_set_at = now(), secret_set_by = @b, last_test_at = NULL, last_test_ok = NULL, enabled = false, updated_at = now(), updated_by = @b WHERE code = @c AND archived_at IS NULL",
            ("s", Protect(secret)), ("h", secret.Substring(secret.Length - 4)), ("b", by.UserId), ("c", code));
        if (n == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, had ? "API_CREDENTIAL_ROTATED" : "API_CREDENTIAL_SET", code, "", "ends in " + secret.Substring(secret.Length - 4), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>Puts the credential on a request the way the profile says. Never logged.</summary>
    public static void Authorize(HttpRequestMessage req, string authType, string header, string user, string key)
    {
        if (authType == "NONE" || string.IsNullOrEmpty(key)) return;
        if (authType == "BEARER") req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        else if (authType == "BASIC") req.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + key)));
        else req.Headers.TryAddWithoutValidation(string.IsNullOrEmpty(header) ? "x-itms-api-key" : header, key);
    }

    /// <summary>The stored key of a profile for the Hub's own use (test, relay). Null when there is none or it cannot be read.</summary>
    internal static string KeyOf(Dictionary<string, object> row) => Unprotect(row["secret"] as string);

    /// <summary>
    /// Asks the system whether it accepts the stored credential, without creating anything there. ITMS: an empty object
    /// is sent, which ITMS refuses as invalid (422) after it has accepted the key, or as unauthorised (401) when it has
    /// not. Any other system: a plain GET of the address and test path.
    /// </summary>
    public static async Task<ApiReply> TestAsync(NpgsqlConnection conn, string code, HttpClient http, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        var rows = await Sql.RowsAsync(conn, null, "SELECT * FROM integrations WHERE code = @c", ("c", code));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such integration.");
        var r = rows[0];
        string url = (string)r["base_url"], key = Unprotect((string)r["secret"]), kind = (string)r["kind"], authType = (string)r["auth_type"], what = kind == "ITMS" ? "ITMS" : "The system";
        bool internalOk = (bool)r["allow_internal"];
        string problem = AddressProblem(url, internalOk) ?? Outbound.SaveProblem(url, internalOk), category = problem == null ? "" : "INVALID_ADDRESS";
        if (problem == null && kind == "PERFORMANCE" && ((string)r["endpoint_path"]).Length == 0 && ((string)r["test_path"]).Length == 0) { problem = "Enter the endpoint first."; category = "NOT_CONFIGURED"; }
        if (problem == null && key == null && authType != "NONE") { problem = "No readable credential is saved."; category = "NOT_CONFIGURED"; }
        if (problem == null)
        {
            try
            {
                // Performance: the test page when one is set, otherwise the endpoint itself, read with GET: nothing is written there.
                string target = kind == "PERFORMANCE" && ((string)r["test_path"]).Length == 0 ? (string)r["endpoint_path"] : (string)r["test_path"];
                using var req = kind == "ITMS"
                    ? new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/api/devices/requests") { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                    : new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + target);
                req.Options.Set(Outbound.AllowInternal, internalOk);
                Authorize(req, authType, (string)r["auth_header"], (string)r["auth_user"], key);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds((int)(long)r["timeout_seconds"]));
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                int status = (int)resp.StatusCode;
                if (status == 401) { problem = what + " refused the credential."; category = "UNAUTHORIZED"; }
                else if (status == 403) { problem = what + " knows the credential but does not allow it."; category = "FORBIDDEN"; }
                else if (kind == "ITMS" && status is 400 or 422) problem = null;   // the key was accepted; the empty test body was refused, as intended
                else if (status >= 500) { problem = what + " answered with a server error (" + status + ")."; category = "SERVER_ERROR"; }
                else if (status is >= 200 and < 300) problem = null;
                else if (status == 404) { problem = what + " has nothing at this address (404). Check the address" + (kind == "ITMS" ? "." : " and the test path."); category = "NOT_FOUND"; }
                else if (status == 405) { problem = what + " is reachable, but this address only accepts sending, so the key could not be checked."; category = "NEEDS_TEST_PATH"; }
                else { problem = what + " gave an unexpected answer (" + status + ")."; category = "UNEXPECTED"; }
            }
            catch (OperationCanceledException) { problem = what + " did not answer in time."; category = "TIMEOUT"; }
            catch (HttpRequestException ex) when (Outbound.Classify(ex).Category == "BLOCKED_ADDRESS") { problem = "The address is on this server or an internal network, which is not allowed for this connection."; category = "BLOCKED_ADDRESS"; }
            catch (HttpRequestException) { problem = what + " could not be reached."; category = "UNREACHABLE"; }
        }
        await Sql.ExecAsync(conn, null,
            @"UPDATE integrations SET last_test_at = now(), last_test_ok = @ok,
                     last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                     last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END,
                     last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
            ("ok", problem == null), ("e", category), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_CONNECTION_TESTED", code, "", problem == null ? "ok" : category, "", null);
        return problem == null ? ApiReply.Ok(new Dictionary<string, object> { ["code"] = code }) : ApiReply.Error(409, category, problem);
    }

    /// <summary>Null when the text can be an endpoint path (empty allowed); otherwise why not.</summary>
    public static string PathProblem(string path) =>
        path.Length > 0 && (path.Length > 200 || !path.StartsWith("/", StringComparison.Ordinal) || path.Contains("//") || path.Contains("..") || path.Contains('?') || path.Contains('#') || path.Any(ch => ch <= 0x20 || ch > 0x7e))
            ? "The endpoint starts with / and has no spaces, for example /api/performance." : null;

    private static async Task<Dictionary<string, object>> LiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string code) =>
        (await Sql.RowsAsync(conn, tx, "SELECT * FROM integrations WHERE code = @c AND archived_at IS NULL", ("c", code ?? ""))).FirstOrDefault();

    /// <summary>
    /// A backup connection for Hub deliveries: same kind and same environment only (production never falls back to
    /// staging), used only after the given number of attempts that certainly did not reach the main connection.
    /// 0 attempts, or no backup, switches it off.
    /// </summary>
    public static async Task<ApiReply> SetBackupAsync(NpgsqlConnection conn, string code, string backupCode, int failoverAfter, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        backupCode = string.IsNullOrWhiteSpace(backupCode) ? null : backupCode.Trim();
        if (failoverAfter is < 0 or > 10) return ApiReply.Error(400, "INVALID_FAILOVER", "Use 1 to 10 failed attempts, or no backup.");
        await using var tx = await conn.BeginTransactionAsync();
        var main = await LiveAsync(conn, tx, code);
        if (main == null) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
        if ((string)main["kind"] is not ("ITMS" or "PERFORMANCE")) return ApiReply.Error(409, "NOT_SUPPORTED", "Only ITMS and employee performance connections deliver data, so only they can have a backup.");
        if (backupCode != null)
        {
            var b = await LiveAsync(conn, tx, backupCode);
            if (b == null || b["saved_at"] == null) return ApiReply.Error(404, "NOT_FOUND", "No such saved connection to use as backup.");
            if (backupCode == code) return ApiReply.Error(409, "SAME_CONNECTION", "A connection cannot be its own backup.");
            if ((string)b["kind"] != (string)main["kind"]) return ApiReply.Error(409, "OTHER_SERVICE", "The backup must be the same kind of service.");
            if ((string)b["environment"] != (string)main["environment"])
                return ApiReply.Error(409, "OTHER_ENVIRONMENT", "The backup must be in the same environment (" + main["environment"] + "). Data never moves between production and staging by itself.");
            if (failoverAfter == 0) failoverAfter = 3;
        }
        else failoverAfter = 0;
        string before = main["backup_code"] is string old ? old + " after " + main["failover_after"] : "no backup";
        await Sql.ExecAsync(conn, tx, "UPDATE integrations SET backup_code = @b, failover_after = @n, updated_at = now(), updated_by = @u WHERE code = @c",
            ("b", (object)backupCode), ("n", failoverAfter), ("u", by.UserId), ("c", code));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "API_ROUTING_CHANGED", code, before, backupCode == null ? "no backup" : backupCode + " after " + failoverAfter, "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>What a performance connection receives and when. Names are off by default: they go out only when switched on here.</summary>
    public static async Task<ApiReply> SetReportingAsync(NpgsqlConnection conn, string code, string period, int delayHours, bool names, bool departments, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        period = (period ?? "").Trim().ToUpperInvariant();
        if (period is not ("OFF" or "DAILY" or "WEEKLY" or "MONTHLY")) return ApiReply.Error(400, "INVALID_PERIOD", "Choose daily, weekly, monthly or off.");
        if (delayHours is < 0 or > 168) return ApiReply.Error(400, "INVALID_DELAY", "Wait 0 to 168 hours after a period ends.");
        var r = await LiveAsync(conn, null, code);
        if (r == null) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
        if ((string)r["kind"] != "PERFORMANCE") return ApiReply.Error(409, "NOT_SUPPORTED", "Only an employee performance connection receives reports.");
        string Describe(object p, object d, bool n, bool dep) => p + ", " + d + " h after the period, names " + (n ? "on" : "off") + ", departments " + (dep ? "on" : "off");
        await Sql.ExecAsync(conn, null,
            @"UPDATE integrations SET report_period = @p, report_delay_hours = @d, report_names = @n, report_departments = @dep,
                     report_from = CASE WHEN report_period = @p THEN report_from END, updated_at = now(), updated_by = @b WHERE code = @c",
            ("p", period), ("d", delayHours), ("n", names), ("dep", departments), ("b", by.UserId), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_REPORTING_CHANGED", code,
            Describe(r["report_period"], r["report_delay_hours"], (bool)r["report_names"], (bool)r["report_departments"]), Describe(period, delayHours, names, departments), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>
    /// Authorises (or withdraws) a connection to a service on this server or an internal network, which is refused by
    /// default. Needs a reason, is audited, and makes the connection "not tested" again.
    /// </summary>
    public static async Task<ApiReply> SetInternalAsync(NpgsqlConnection conn, string code, bool allow, string reason, ServerUser by)
    {
        if (!MayManage(by)) return Forbidden();
        reason = Regex.Replace((reason ?? "").Trim(), "\\s+", " ");
        if (allow && reason.Length is < 5 or > 300) return ApiReply.Error(400, "REASON_REQUIRED", "Say which internal service this is and why (5 to 300 characters).");
        var r = await LiveAsync(conn, null, code);
        if (r == null) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
        if ((bool)r["allow_internal"] == allow) return ApiReply.Error(409, "NO_CHANGE", allow ? "Already authorised." : "Not authorised.");
        if (!allow && ((string)r["base_url"]).Length > 0 && (AddressProblem((string)r["base_url"]) ?? Outbound.SaveProblem((string)r["base_url"], false)) is string p)
            return ApiReply.Error(409, "ADDRESS_IS_INTERNAL", "The saved address needs this authorisation: " + p + " Change the address first.");
        await Sql.ExecAsync(conn, null,
            "UPDATE integrations SET allow_internal = @a, allow_internal_reason = @r, enabled = CASE WHEN @a THEN enabled ELSE false END, last_test_at = NULL, last_test_ok = NULL, updated_at = now(), updated_by = @b WHERE code = @c",
            ("a", allow), ("r", allow ? reason : ""), ("b", by.UserId), ("c", code));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "API_INTERNAL_ADDRESS", code, allow ? "internet only" : "internal allowed", allow ? "internal allowed" : "internet only", reason, null);
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    public static async Task<int> PermissionHoursAsync(NpgsqlConnection conn)
    {
        string v = (string)await Sql.ScalarAsync(conn, null, "SELECT value FROM platform_settings WHERE key = @k", ("k", PermissionHoursKey));
        return int.TryParse(v, out int h) && h >= 1 && h <= 720 ? h : DefaultPermissionHours;
    }

}

/// <summary>What a USB is told about sending to ITMS. <see cref="Allowed"/> is false with a plain reason, or true with the fingerprint of the current address and key.</summary>
public sealed record ItmsPermissionState(bool Allowed, string Reason, string Sha256, int Hours, string BaseUrl, string Environment, string Key,
    string Profile = "", string ProfileName = "", string ApiVersion = "", string AuthType = "API_KEY", string AuthHeader = "x-itms-api-key", string AuthUser = "", int TimeoutSeconds = 15);

/// <summary>
/// 2.10.0: whether a USB can send to ITMS right now, and if not, the one thing to fix first. The permission (an
/// administrator's decision about this USB) is kept apart from the connection (where ITMS is, its key, its test and its
/// switch) and from the way of sending (from the laptop, or by the Hub relay). One function for the Laptop Tool's
/// answer, the USB list and the USB page, so they can never disagree.
/// </summary>
public static class ItmsReadiness
{
    public const string NotAuthorised = ItmsStatus.NotAuthorised, Suspended = ItmsStatus.Suspended, SendingDisabled = ItmsStatus.SendingDisabled,
        ConnectionNotConfigured = ItmsStatus.ConnectionNotConfigured, ConnectionTestRequired = ItmsStatus.ConnectionTestRequired,
        ConnectionInactive = ItmsStatus.ConnectionInactive, Ready = ItmsStatus.Ready;

    /// <summary>
    /// The reason code (empty when ready), in the order an administrator fixes things: the USB itself, its permission, the
    /// way of sending, then its connection: finished (address and key), tested, switched on.
    /// </summary>
    public static string ReasonFor(string usbStatus, string identityHold, bool permitted, string path, Dictionary<string, object> connection, bool keyUsable)
    {
        if (usbStatus != "ACTIVE") return "USB_NOT_ACTIVE";
        if (!string.IsNullOrEmpty(identityHold)) return "USB_HELD";
        if (!permitted) return "NOT_PERMITTED";
        if (path != IntegrationStore.Direct) return "PATH_RELAY";
        if (connection == null) return "NO_PROFILE";
        if (connection["saved_at"] == null || !keyUsable || IntegrationStore.AddressProblem((string)connection["base_url"], connection["allow_internal"] is true) != null) return "NOT_CONFIGURED";
        // Switched off: it is switched on only after a passing test, so say which of the two is next. A connection that is
        // already switched on keeps sending as before (a later failed test is shown on its own page, not here).
        if (!(bool)connection["enabled"]) return connection["last_test_ok"] is true ? "INTEGRATION_DISABLED" : "TEST_REQUIRED";
        return "";
    }

    // The words are shared with the Laptop Tool (BBTech.Core), so both programs always say the same.
    public static string PermissionOf(string reason) => ItmsStatus.PermissionOf(reason);
    public static string StatusOf(string reason) => ItmsStatus.StatusOf(reason);
    public static string StatusText(string status) => ItmsStatus.StatusText(status);
    public static string PermissionText(string permission) => ItmsStatus.PermissionText(permission);

    /// <summary>The exact reason, for staff and administrators. Never an address or a key.</summary>
    public static string Message(string reason) => reason switch
    {
        "" => "This USB sends to its ITMS website and the connection is ready.",
        "NOT_PERMITTED" => ItmsStatus.NotEnabledSentence + " A Super Admin can enable it on the USB's page in the Inspection Hub.",
        "USB_NOT_ACTIVE" => "This USB is not active (suspended, lost or retired), so it cannot send to ITMS.",
        "USB_HELD" => "This USB is held until an administrator checks it, so it cannot send to ITMS.",
        "PATH_RELAY" => "Sending from this program is switched off in the Inspection Hub.",
        "NO_PROFILE" => "The ITMS website assigned to this USB no longer exists. A Super Admin can assign another on the USB's page in the Inspection Hub.",
        "NOT_CONFIGURED" => "This USB's ITMS connection is not finished: its address or key is missing in the Inspection Hub (System Settings, API Connections).",
        "TEST_REQUIRED" => "This USB's ITMS connection has not passed a connection test yet (Inspection Hub, System Settings, API Connections).",
        "INTEGRATION_DISABLED" => "This USB's ITMS connection is switched off in the Inspection Hub (System Settings, API Connections).",
        _ => "Only a registered BBTECH USB can send to ITMS.",
    };
}

/// <summary>Whether one USB may send specifications directly to ITMS, and where: it may when a Super Admin assigned it an ITMS website.</summary>
public static class ItmsPermission
{
    /// <summary>
    /// Decides, for the USB that is asking now, whether it may send. The caller has already passed the gate
    /// (active, not held), but status is checked again here because the heartbeat is also open to inactive USBs.
    /// </summary>
    public static async Task<ItmsPermissionState> StateAsync(NpgsqlConnection conn, UsbRow usb)
    {
        int hours = await IntegrationStore.PermissionHoursAsync(conn);
        ItmsPermissionState No(string reason) => new(false, reason, "", hours, "", "", null);
        if (usb == null) return No("NOT_A_USB");
        var row = await Sql.RowsAsync(conn, null, "SELECT status, integration_code, identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.RegistrationId));
        if (row.Count == 0) return No("NOT_A_USB");
        var p = await ProfileOfAsync(conn, usb.RegistrationId);
        string key = p == null ? null : UnprotectForDelivery((string)p["secret"]);
        string reason = ItmsReadiness.ReasonFor(usb.Status, row[0]["identity_hold"] as string, row[0]["integration_code"] != null, await IntegrationStore.PathAsync(conn), p,
            key != null || (p != null && (string)p["auth_type"] == "NONE"));
        if (reason.Length > 0) return No(reason) with { Profile = p?["code"] as string ?? "", ProfileName = p?["name"] as string ?? "", Environment = p?["environment"] as string ?? "" };
        string url = (string)p["base_url"];
        string code = (string)p["code"], env = (string)p["environment"], type = (string)p["auth_type"], header = (string)p["auth_header"], user = (string)p["auth_user"], version = (string)p["api_version"];
        int timeout = (int)(long)p["timeout_seconds"];
        // Everything a laptop needs to know has changed when this value changes: it then fetches the details again.
        string sha = Database.Sha256Hex(string.Join("\n", "bbtech.itms.v2", code, env, url, key, type, header, user, timeout, version));
        return new(true, "", sha, hours, url, env, key, code, (string)p["name"], version, type, header, user, timeout);
    }

    /// <summary>One USB's readiness to send, with the connection it would use (null when none). For the USB's page.</summary>
    public static async Task<(string Reason, Dictionary<string, object> Connection)> ReadinessAsync(NpgsqlConnection conn, string registrationId) =>
        (await ReadinessAllAsync(conn, registrationId)).GetValueOrDefault(registrationId, ("NOT_A_USB", null));

    /// <summary>
    /// Every USB's readiness in one query, for the USB list (no query per USB). A saved key counts as usable here; the
    /// Laptop Tool's own answer also decrypts it, so a key that can no longer be read shows there as not configured.
    /// </summary>
    public static async Task<Dictionary<string, (string Reason, Dictionary<string, object> Connection)>> ReadinessAllAsync(NpgsqlConnection conn, string only = null)
    {
        string path = await IntegrationStore.PathAsync(conn);
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT u.registration_id, u.status AS usb_status, u.identity_hold, (u.integration_code IS NOT NULL) AS assigned, i.code, i.name, i.environment, i.enabled, i.base_url, i.saved_at, i.allow_internal,
                     i.last_test_ok, i.auth_type, (i.secret <> '') AS has_key
              FROM usb_devices u
              LEFT JOIN integrations i ON i.code = u.integration_code AND i.kind = 'ITMS' AND i.archived_at IS NULL
              WHERE @only::text IS NULL OR u.registration_id = @only", ("only", only));
        var d = new Dictionary<string, (string, Dictionary<string, object>)>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var connection = r["code"] == null ? null : r;
            d[(string)r["registration_id"]] = (ItmsReadiness.ReasonFor((string)r["usb_status"], r["identity_hold"] as string, (bool)r["assigned"], path, connection,
                connection != null && (connection["has_key"] is true || (string)connection["auth_type"] == "NONE")), connection);
        }
        return d;
    }

    /// <summary>The ITMS connection assigned to a USB. Null when it has none: nothing is resolved through a group or a default.</summary>
    public static async Task<Dictionary<string, object>> ProfileOfAsync(NpgsqlConnection conn, string registrationId)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT i.* FROM usb_devices u JOIN integrations i ON i.code = u.integration_code
              WHERE u.registration_id = @r AND i.kind = 'ITMS' AND i.archived_at IS NULL", ("r", registrationId ?? ""));
        return rows.Count == 0 ? null : rows[0];
    }

    private static string UnprotectForDelivery(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith("dp1:", StringComparison.Ordinal) || IntegrationStore.Protector == null) return null;
        try { return IntegrationStore.Protector.Unprotect(stored.Substring(4)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public static string Plain(string reason) => ItmsReadiness.Message(reason);

    /// <summary>The public part, for the heartbeat and the permission check: never the address or the key.</summary>
    public static Dictionary<string, object> Public(ItmsPermissionState s) => new()
    {
        ["allowed"] = s.Allowed, ["reason"] = s.Reason, ["message"] = s.Allowed ? "" : Plain(s.Reason),
        // 2.10.0: the permission and the readiness to send, kept apart (older Laptop Tools read only "allowed" and "message").
        ["permission"] = ItmsReadiness.PermissionOf(s.Reason), ["status"] = ItmsReadiness.StatusOf(s.Reason), ["status_text"] = ItmsReadiness.StatusText(ItmsReadiness.StatusOf(s.Reason)),
        ["sha256"] = s.Sha256, ["valid_hours"] = (long)s.Hours, ["checked_at"] = BBTech.Core.Records.RecordTime.Utc(DateTime.UtcNow),
        ["environment"] = s.Environment, ["profile"] = s.Profile, ["profile_name"] = s.ProfileName,
    };

    /// <summary>The address and key, for a permitted USB only. Each delivery is written to the USB's history.</summary>
    public static async Task<ApiReply> CredentialAsync(NpgsqlConnection conn, UsbRow usb)
    {
        var s = await StateAsync(conn, usb);
        if (!s.Allowed) return ApiReply.Error(403, "ITMS_" + s.Reason, Plain(s.Reason));
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'ITMS_CREDENTIAL_DELIVERED', @a, @d)",
            ("r", usb.RegistrationId), ("g", usb.Generation), ("a", usb.RegistrationId), ("d", s.Environment + " (" + s.Profile + ")"));
        var body = Public(s);
        body["base_url"] = s.BaseUrl; body["environment"] = s.Environment; body["api_key"] = s.Key;
        body["api_version"] = s.ApiVersion; body["auth_type"] = s.AuthType; body["auth_header"] = s.AuthHeader; body["auth_user"] = s.AuthUser; body["timeout_seconds"] = (long)s.TimeoutSeconds;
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
        // Where it went: the profile the laptop names (2.5), else the one this USB uses now.
        string profile = S("profile", 60), environment = "";
        var named = profile.Length == 0 ? new List<Dictionary<string, object>>() : await Sql.RowsAsync(conn, null, "SELECT code, environment FROM integrations WHERE code = @c AND kind = 'ITMS'", ("c", profile));
        if (named.Count > 0) environment = (string)named[0]["environment"];
        else { var now = await ProfileOfAsync(conn, usb.RegistrationId); profile = now?["code"] as string ?? ""; environment = now?["environment"] as string ?? ""; }
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO itms_submissions (registration_id, request_id, outcome, error_category, http_status, serial_number, integration_code, environment)
              VALUES (@r, @q, @o, @c, @h, @s, @p, @e)
              ON CONFLICT (registration_id, request_id) DO UPDATE SET outcome = EXCLUDED.outcome, error_category = EXCLUDED.error_category,
                  http_status = EXCLUDED.http_status, attempts = itms_submissions.attempts + 1, last_reported_at = now(),
                  integration_code = CASE WHEN itms_submissions.integration_code = '' THEN EXCLUDED.integration_code ELSE itms_submissions.integration_code END,
                  environment = CASE WHEN itms_submissions.environment = '' THEN EXCLUDED.environment ELSE itms_submissions.environment END",
            ("r", usb.RegistrationId), ("q", requestId), ("o", outcome), ("c", category), ("h", (object)http), ("s", S("serial_number", 80)), ("p", profile), ("e", environment));
        // 2.15.0: each report is one line of the submission's history; a retry a Super Admin asked for is answered by it.
        await SubmissionStore.EventAsync(conn, usb.RegistrationId, requestId, "USB", outcome, category, http, usb.RegistrationId, "");
        await Sql.ExecAsync(conn, null, "UPDATE itms_submissions SET retry_result = 'The USB reported again after the request' WHERE registration_id = @r AND request_id = @q AND retry_requested_at IS NOT NULL AND retry_requested_at < now()",
            ("r", usb.RegistrationId), ("q", requestId));
        bool ok = outcome is "RECEIVED" or "ALREADY_RECEIVED";
        if (outcome != "PENDING" && profile.Length > 0)
            await Sql.ExecAsync(conn, null,
                @"UPDATE integrations SET last_sync_at = now(), last_ok_at = CASE WHEN @ok THEN now() ELSE last_ok_at END,
                         last_error_at = CASE WHEN @ok THEN last_error_at ELSE now() END,
                         last_error = CASE WHEN @ok THEN last_error ELSE @e END WHERE code = @c",
                ("ok", ok), ("e", category.Length > 0 ? category : outcome), ("c", profile));
        return ApiReply.Ok(new Dictionary<string, object> { ["request_id"] = requestId.ToString(), ["outcome"] = outcome });
    }

}

/// <summary>
/// 2.12.0: the ITMS connections of the one API Connections page. A connection is a name, an environment, the address of
/// an ITMS website and its API key (sent as ITMS expects it, in the x-itms-api-key header). Saving always tests it against
/// the real website; it is switched on separately and only after a test that succeeded. Everything is stored and guarded by
/// <see cref="IntegrationStore"/>: this class only removes the steps and options an ITMS connection never needed.
/// </summary>
public static class ItmsConnections
{
    public static readonly (string Code, string Text)[] Environments = { ("test", "Test"), ("staging", "Staging"), ("production", "Production") };
    public const string SameNetworkReason = "ITMS website on the Inspection Hub's own server or network";

    public static async Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn) =>
        (await IntegrationStore.ListAsync(conn)).Where(r => (string)r["kind"] == "ITMS").OrderBy(r => (string)r["environment"] == "production" ? 1 : 0).ThenBy(r => (string)r["name"], StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The connections a USB can be given: saved, switched on, not removed.</summary>
    public static async Task<List<Dictionary<string, object>>> AvailableAsync(NpgsqlConnection conn) =>
        (await ListAsync(conn)).Where(r => (bool)r["enabled"] && r["saved_at"] != null).ToList();

    public static async Task<Dictionary<string, object>> FindAsync(NpgsqlConnection conn, string code)
    {
        var r = await IntegrationStore.FindAsync(conn, code ?? "");
        return r == null || (string)r["kind"] != "ITMS" || r["archived_at"] != null ? null : r;
    }

    /// <summary>
    /// Adds a connection (code null) or changes one, then tests it. A new connection stays switched off. A changed address
    /// or key switches the connection off until the test that follows succeeds, so a key is never handed to USBs for an
    /// address nobody checked. The reply says what the test found: tested, test_ok, problem, enabled.
    /// </summary>
    public static async Task<ApiReply> SaveAsync(NpgsqlConnection conn, HttpClient http, string code, string name, string environment, string baseUrl, string secret, bool sameNetwork, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        environment = (environment ?? "").Trim().ToLowerInvariant(); baseUrl = (baseUrl ?? "").Trim().TrimEnd('/'); secret = (secret ?? "").Trim();
        name = Regex.Replace((name ?? "").Trim(), "\\s+", " ");
        if (name.Length is < 2 or > 60) return ApiReply.Error(400, "INVALID_NAME", "Give the connection a name (2 to 60 characters), for example House Test or Vercel Production.");
        if (!Environments.Any(e => e.Code == environment)) return ApiReply.Error(400, "INVALID_ENVIRONMENT", "Choose the environment.");
        if ((IntegrationStore.AddressProblem(baseUrl, sameNetwork) ?? Outbound.SaveProblem(baseUrl, sameNetwork)) is string bad)
            return ApiReply.Error(400, "INVALID_ADDRESS", bad.Contains("internal network") ? "This address is on the Inspection Hub's own server or network. If that is right, tick \"This ITMS is on the same server or network as the Inspection Hub\"." : bad);
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.AbsolutePath.Trim('/').Length > 0)
            return ApiReply.Error(400, "INVALID_ADDRESS", "Enter only the website address, for example https://" + uri.Host + ", with nothing after it.");

        Dictionary<string, object> old = null;
        if (code != null)
        {
            old = await FindAsync(conn, code);
            if (old == null) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
            if (environment != (string)old["environment"] && await InUseAsync(conn, code) is string use)
                return ApiReply.Error(409, "ENVIRONMENT_IN_USE", "The environment cannot be changed: " + use + ". Add a new connection for the other environment instead.");
        }
        bool hasKey = old != null && (string)old["credential"] == "SET";
        if ((secret.Length > 0 || !hasKey) && IntegrationStore.CredentialProblem(secret) is string badKey)
            return ApiReply.Error(400, "INVALID_CREDENTIAL", secret.Length == 0 ? "Enter the API key of this ITMS website." : badKey);

        bool created = old == null, wasEnabled = old != null && (bool)old["enabled"];
        // All steps of one save are kept together or not at all: a refused save leaves the connection exactly as it was.
        await using var tx = await conn.BeginTransactionAsync();
        if (created)
        {
            var made = await IntegrationStore.CreateAsync(conn, name, "ITMS", environment, by);
            if (made.Status != 200) return made;
            code = (string)made.Body["code"];
            old = await FindAsync(conn, code);
        }
        bool changed = created || secret.Length > 0 || !string.Equals((string)old["base_url"], baseUrl, StringComparison.OrdinalIgnoreCase) || (bool)old["allow_internal"] != sameNetwork;
        var r = ApiReply.Ok(new Dictionary<string, object>());
        if (sameNetwork && !(bool)old["allow_internal"]) r = await IntegrationStore.SetInternalAsync(conn, code, true, SameNetworkReason, by);
        if (r.Status == 200) r = await IntegrationStore.SaveAsync(conn, code, baseUrl, environment, wasEnabled && !changed, by, new IntegrationStore.ProfileEdit(name, null, "API_KEY", "x-itms-api-key", null, null, null));
        if (r.Status == 200 && !sameNetwork && (bool)old["allow_internal"]) r = await IntegrationStore.SetInternalAsync(conn, code, false, "", by);
        if (r.Status == 200 && secret.Length > 0) r = await IntegrationStore.RotateAsync(conn, code, secret, by);
        if (r.Status != 200) { await tx.RollbackAsync(); return r; }
        await tx.CommitAsync();

        var body = new Dictionary<string, object> { ["code"] = code, ["created"] = created, ["tested"] = changed, ["test_ok"] = false, ["problem"] = "", ["enabled"] = wasEnabled && !changed };
        if (!changed) { body["test_ok"] = old["last_test_ok"] is true; return ApiReply.Ok(body); }
        var test = await IntegrationStore.TestAsync(conn, code, http, by);
        body["test_ok"] = test.Status == 200;
        body["problem"] = test.Status == 200 ? "" : test.Body.GetValueOrDefault("error") as string ?? "UNEXPECTED";
        // It was sending before and the changed address and key work: it carries on. Otherwise it waits for a Super Admin.
        if (test.Status == 200 && wasEnabled) body["enabled"] = (await IntegrationStore.SetEnabledAsync(conn, code, true, by)).Status == 200;
        return ApiReply.Ok(body);
    }

    /// <summary>Why a connection's environment is fixed: USBs send to it, or laptops were already sent to it. Null when it is free.</summary>
    private static async Task<string> InUseAsync(NpgsqlConnection conn, string code)
    {
        long usbs = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_devices WHERE integration_code = @c", ("c", code));
        if (usbs > 0) return usbs + " USB(s) send to this connection";
        long sent = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM itms_submissions WHERE integration_code = @c", ("c", code));
        return sent > 0 ? "laptops were already sent to it" : null;
    }

    public static Task<List<Dictionary<string, object>>> UsbsAsync(NpgsqlConnection conn, string code) =>
        Sql.RowsAsync(conn, null, "SELECT registration_id, label, status, last_seen_at FROM usb_devices WHERE integration_code = @c ORDER BY registration_id", ("c", code));

    public static Task<List<Dictionary<string, object>>> HistoryAsync(NpgsqlConnection conn, string code) =>
        Sql.RowsAsync(conn, null, "SELECT occurred_at, actor_name, action, old_value, new_value FROM audit_logs WHERE target = @c AND action LIKE 'API\\_%' ORDER BY occurred_at DESC LIMIT 50", ("c", code));

    /// <summary>Laptops that USBs reported sending, newest first: what, where to (connection and environment), and how it ended.</summary>
    public static async Task<(List<Dictionary<string, object>> Rows, long Total, Dictionary<string, long> Counts)> SubmissionsAsync(NpgsqlConnection conn, string code, string outcome, string usb, int limit, int offset)
    {
        code ??= ""; usb ??= "";
        string group = outcome switch { "received" => "RECEIVED,ALREADY_RECEIVED", "waiting" => "PENDING,FAILED,UNAUTHORIZED", "rejected" => "REJECTED", _ => "" };
        var counts = new Dictionary<string, long> { ["received"] = 0, ["waiting"] = 0, ["rejected"] = 0 };
        foreach (var r in await Sql.RowsAsync(conn, null,
            @"SELECT CASE WHEN outcome IN ('RECEIVED', 'ALREADY_RECEIVED') THEN 'received' WHEN outcome = 'REJECTED' THEN 'rejected' ELSE 'waiting' END AS k, count(*) AS n
              FROM itms_submissions WHERE (@c = '' OR integration_code = @c) AND (@u = '' OR registration_id = @u) GROUP BY 1", ("c", code), ("u", usb)))
            counts[(string)r["k"]] = (long)r["n"];
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT s.registration_id, s.request_id::text AS request_id, s.serial_number, s.outcome, s.error_category, s.http_status, s.attempts, s.last_reported_at, s.integration_code, s.environment,
                     s.itms_stage, s.itms_channel, s.itms_stage_error, s.itms_stage_checked_at,
                     s.itms_final_testing_status, s.itms_final_tested_at, s.itms_shipment_status, s.itms_shipped_at, s.itms_reported_at,
                     coalesce(i.name, s.integration_code) AS connection_name,
                     CASE WHEN s.outcome IN ('RECEIVED', 'ALREADY_RECEIVED') AND s.serial_number <> '' THEN
                         (SELECT count(*) FROM itms_submissions o WHERE o.serial_number = s.serial_number AND o.integration_code = s.integration_code AND o.outcome IN ('RECEIVED', 'ALREADY_RECEIVED')
                              AND (o.registration_id, o.request_id) <> (s.registration_id, s.request_id)) ELSE 0 END AS also_received
              FROM itms_submissions s LEFT JOIN integrations i ON i.code = s.integration_code
              WHERE (@c = '' OR s.integration_code = @c) AND (@u = '' OR s.registration_id = @u) AND (@g = '' OR s.outcome = ANY (string_to_array(@g, ',')))
              ORDER BY s.last_reported_at DESC LIMIT @n OFFSET @o", ("c", code), ("u", usb), ("g", group), ("n", limit), ("o", offset));
        long total = group.Length == 0 ? counts.Values.Sum() : counts[outcome];
        return (rows, total, counts);
    }
}

/// <summary>
/// 2.12.0: whether an inspection reached ITMS, from what the Laptop Tools reported about their own sendings (the Hub
/// sends nothing itself). Joined on the inspection's request id: RECEIVED when any USB reported ITMS has it, REJECTED
/// when ITMS refused it, WAITING while it is only saved on a USB; no row (NULL) when it was never sent.
/// </summary>
public static class ItmsSent
{
    public const string Join =
        @"LEFT JOIN LATERAL (SELECT CASE WHEN bool_or(s.outcome IN ('RECEIVED', 'ALREADY_RECEIVED')) THEN 'RECEIVED' WHEN bool_or(s.outcome = 'REJECTED') THEN 'REJECTED' ELSE 'WAITING' END AS state
                             FROM itms_submissions s WHERE s.request_id = i.itms_request_id HAVING count(*) > 0) o ON true";
}

/// <summary>The HTTP client used to test an integration from the Hub. It never follows a redirect, so a key is not carried to another address.</summary>
public sealed record IntegrationHttp(HttpClient Client);
