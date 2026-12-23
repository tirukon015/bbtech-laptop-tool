using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// The departments and employees administrators register in the Hub, delivered to desktop apps as a
/// <see cref="StaffDirectory"/>. Employees never register themselves.
/// </summary>
public static class StaffDirectoryStore
{
    public static async Task<StaffDirectory> BuildAsync(NpgsqlConnection conn)
    {
        var d = new StaffDirectory();
        foreach (var r in await Sql.RowsAsync(conn, null, "SELECT code, name, workflow, sort_order FROM departments WHERE active ORDER BY sort_order, code"))
            d.Departments.Add(new DirectoryDepartment { Code = (string)r["code"], Name = (string)r["name"], Workflow = (string)r["workflow"], SortOrder = (int)(long)r["sort_order"] });
        var active = d.Departments.Select(x => x.Code).ToHashSet(StringComparer.Ordinal);
        var depts = (await Sql.RowsAsync(conn, null, "SELECT user_id, department_code FROM user_departments"))
            .GroupBy(r => (string)r["user_id"]).ToDictionary(g => g.Key, g => g.Select(r => (string)r["department_code"]).Where(active.Contains).ToList());
        foreach (var r in await Sql.RowsAsync(conn, null,
                     "SELECT user_id, employee_number, name FROM users WHERE active AND deleted_at IS NULL AND employee_kind = 'EMPLOYEE' ORDER BY user_id"))
            d.Employees.Add(new DirectoryEmployee
            {
                EmployeeId = (string)r["employee_number"], Ref = (string)r["user_id"], Name = (string)r["name"],
                Departments = depts.GetValueOrDefault((string)r["user_id"]) ?? new List<string>(),
            });
        var changed = await Sql.ScalarAsync(conn, null,
            "SELECT greatest((SELECT max(updated_at) FROM users), (SELECT max(updated_at) FROM departments))");
        d.PublishedAt = changed is DateTime t ? RecordTime.Utc(t.ToUniversalTime()) : "";
        return d;
    }

    public static async Task<List<Dictionary<string, object>>> DepartmentsAsync(NpgsqlConnection conn) =>
        await Sql.RowsAsync(conn, null,
            @"SELECT d.code, d.name, d.workflow, d.sort_order, d.active, d.updated_at, d.updated_by,
                     (SELECT count(*) FROM user_departments ud JOIN users u ON u.user_id = ud.user_id WHERE ud.department_code = d.code AND u.active) AS employees
              FROM departments d ORDER BY d.active DESC, d.sort_order, d.code");

    /// <summary>Adds or edits a department. The code never changes once created (records refer to it).</summary>
    public static async Task<ApiReply> UpsertDepartmentAsync(NpgsqlConnection conn, string code, string name, string workflow, int sortOrder, bool active, string by)
    {
        code = (code ?? "").Trim(); name = (name ?? "").Trim(); workflow = (workflow ?? "").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(code, "^[A-Za-z0-9][A-Za-z0-9 ._-]{0,39}$")) return ApiReply.Error(400, "INVALID_CODE", "Department code: 1 to 40 letters, digits, spaces, '.', '_' or '-'.");
        if (name.Length is 0 or > 80) return ApiReply.Error(400, "INVALID_NAME", "Give the department a name (at most 80 characters).");
        if (!DepartmentWorkflow.IsValid(workflow)) return ApiReply.Error(400, "INVALID_WORKFLOW", "Workflow must be one of " + string.Join(", ", DepartmentWorkflow.All) + ".");
        if (sortOrder is < 0 or > 1000) return ApiReply.Error(400, "INVALID_ORDER", "Order must be 0 to 1000.");
        await using var tx = await conn.BeginTransactionAsync();
        var old = await Sql.RowsAsync(conn, tx, "SELECT name, workflow, active FROM departments WHERE code = @c FOR UPDATE", ("c", code));
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO departments (code, name, workflow, sort_order, active, updated_by, updated_at) VALUES (@c, @n, @w, @o, @a, @b, now())
              ON CONFLICT (code) DO UPDATE SET name = EXCLUDED.name, workflow = EXCLUDED.workflow, sort_order = EXCLUDED.sort_order,
                  active = EXCLUDED.active, updated_by = EXCLUDED.updated_by, updated_at = now()",
            ("c", code), ("n", name), ("w", workflow), ("o", sortOrder), ("a", active), ("b", by ?? ""));
        string before = old.Count == 0 ? "" : old[0]["name"] + " / " + old[0]["workflow"] + ((bool)old[0]["active"] ? "" : " (inactive)");
        await ServerAudit.WriteAsync(conn, tx, by, by, old.Count == 0 ? "DEPARTMENT_CREATED" : "DEPARTMENT_UPDATED", code, before,
            name + " / " + workflow + (active ? "" : " (inactive)"), "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["code"] = code });
    }

    /// <summary>Enables or disables an employee. History keeps the name the inspections were sealed with.</summary>
    public static async Task<ApiReply> SetEmployeeActiveAsync(NpgsqlConnection conn, string userId, bool active, string by)
    {
        int n = await Sql.ExecAsync(conn, null, "UPDATE users SET active = @a, updated_at = now(), updated_by = @b WHERE user_id = @u AND deleted_at IS NULL",
            ("a", active), ("b", by ?? ""), ("u", userId ?? ""));
        if (n == 0) return ApiReply.Error(404, "NOT_FOUND", "No such employee.");
        await ServerAudit.WriteAsync(conn, null, by, by, active ? "EMPLOYEE_ENABLED" : "EMPLOYEE_DISABLED", userId, active ? "inactive" : "active", active ? "active" : "inactive", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["user_id"] = userId, ["active"] = active });
    }

    /// <summary>
    /// 2.18.2: deletes an employee for good. The person leaves every list (Employees, the Laptop Tool's name list at
    /// its next sync, accounts, roles) and can never sign in or be enabled again: sign-in is switched off, sessions
    /// and open links end, the password, the Google link and the email address are removed so they are free for a
    /// new account. What the person already did is NOT erased: inspections, the activity history and the audit log
    /// keep their name, which is why the row itself stays, marked deleted. Refused for yourself and when it would
    /// leave the Hub without a Super Admin who can sign in. There is no undo.
    /// </summary>
    public static async Task<ApiReply> DeleteEmployeeAsync(NpgsqlConnection conn, string userId, ServerUser by)
    {
        userId = (userId ?? "").Trim();
        if (string.Equals(userId, by.UserId, StringComparison.Ordinal)) return ApiReply.Error(409, "OWN_RECORD", "You cannot delete your own record. Ask another Super Admin.");
        await using var tx = await conn.BeginTransactionAsync();
        var who = await Sql.RowsAsync(conn, tx, "SELECT user_id, employee_number, name, role_code, active FROM users WHERE user_id = @u AND deleted_at IS NULL FOR UPDATE", ("u", userId));
        if (who.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such employee.");
        if ((string)who[0]["role_code"] == "Super Admin")
        {
            long others = (long)await Sql.ScalarAsync(conn, tx,
                @"SELECT count(*) FROM users u LEFT JOIN hub_accounts a ON a.user_id = u.user_id
                  WHERE u.user_id <> @u AND u.active AND u.deleted_at IS NULL AND u.role_code = @r AND coalesce(a.sign_in_enabled, true)
                    AND (EXISTS (SELECT 1 FROM dashboard_credentials c WHERE c.user_id = u.user_id) OR EXISTS (SELECT 1 FROM auth_identities i WHERE i.user_id = u.user_id))",
                ("u", userId), ("r", "Super Admin"));
            if (others == 0) return ApiReply.Error(409, "LAST_SUPER_ADMIN", "Refused: no other Super Admin could sign in afterwards. Nothing was changed.");
        }
        int sessions = await Sql.ExecAsync(conn, tx, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u AND NOT revoked", ("u", userId));
        await Sql.ExecAsync(conn, tx, "UPDATE auth_tokens SET used_at = now() WHERE user_id = @u AND used_at IS NULL", ("u", userId));
        await Sql.ExecAsync(conn, tx, "DELETE FROM dashboard_credentials WHERE user_id = @u", ("u", userId));
        await Sql.ExecAsync(conn, tx, "DELETE FROM auth_identities WHERE user_id = @u", ("u", userId));
        await Sql.ExecAsync(conn, tx, "UPDATE hub_accounts SET sign_in_enabled = false, email = NULL, email_verified_at = NULL, pending_email = NULL, updated_at = now() WHERE user_id = @u", ("u", userId));
        await Sql.ExecAsync(conn, tx, "UPDATE users SET active = false, deleted_at = now(), updated_at = now(), updated_by = @b WHERE user_id = @u", ("u", userId), ("b", by.UserId));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "EMPLOYEE_DELETED", userId,
            who[0]["name"] + " / " + who[0]["role_code"] + ((bool)who[0]["active"] ? "" : " (inactive)"), "deleted", sessions > 0 ? sessions + " session(s) ended" : "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["user_id"] = userId, ["name"] = (string)who[0]["name"] });
    }
}

/// <summary>
/// Computer activation. A USB's credential works only on computers an administrator activated for it: the
/// computer that redeemed the enrollment code is activated by that code; any other computer is recorded as
/// PENDING until approved in the Hub (unless the administrator switched approval off). The computer id is a
/// hash the app derives from firmware and Windows identifiers; it is evidence, not a secret, and the server
/// never relies on it alone: the USB credential is still required.
/// </summary>
public static class Installations
{
    public const string ComputerHeader = "X-BBTech-Computer";
    public const string ComputerNameHeader = "X-BBTech-Computer-Name";
    public const string ComputerModelHeader = "X-BBTech-Computer-Model";
    public const string RequireApproval = "activation.require_computer_approval";
    public const string MaxComputers = "activation.max_computers_per_usb";
    public const string OfflineDays = "activation.offline_days";
    private const long MaxNewPerDay = 300;
    public const string MinimumVersion = "updates.minimum_version";

    public static bool ValidComputerId(string id) => id != null && Regex.IsMatch(id, "^[0-9a-f]{64}$");

    /// <summary>The short reference shown on both sides so an administrator approves the right computer.</summary>
    public static string Reference(string computerId) =>
        computerId == null || computerId.Length < 8 ? "" : (computerId.Substring(0, 4) + "-" + computerId.Substring(4, 4)).ToUpperInvariant();

    private static string Clip(string s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length > n ? s.Substring(0, n) : s;

    /// <summary>Null when the computer may act for this USB; otherwise the refusal to return.</summary>
    public static async Task<ApiReply> CheckAsync(NpgsqlConnection conn, string registrationId, string computerId, string name, string model, string appVersion)
    {
        if (!ValidComputerId(computerId))
            return ApiReply.Error(428, "COMPUTER_ID_REQUIRED", "This version of the app does not identify the computer. Install the current BBTech Laptop Tool.");
        var settings = await PlatformSettings.AllAsync(conn);
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT installation_id, status FROM installations WHERE registration_id = @r AND computer_id = @c FOR UPDATE",
            ("r", registrationId), ("c", computerId));
        string status;
        if (rows.Count == 0)
        {
            bool approval = string.Equals(settings.GetValueOrDefault(RequireApproval), "true", StringComparison.OrdinalIgnoreCase);   // portable unless switched on
            long max = long.TryParse(settings.GetValueOrDefault(MaxComputers), out long m) ? m : 0;
            if ((long)await Sql.ScalarAsync(conn, tx, "SELECT count(*) FROM installations WHERE registration_id = @r AND first_seen_at > now() - interval '1 day'", ("r", registrationId)) >= MaxNewPerDay)
                return ApiReply.Error(429, "TOO_MANY_COMPUTERS", "This USB was used on an unusual number of new computers today. Ask an administrator.");
            long activeCount = (long)await Sql.ScalarAsync(conn, tx, "SELECT count(*) FROM installations WHERE registration_id = @r AND status = 'ACTIVE'", ("r", registrationId));
            status = approval || (max > 0 && activeCount >= max) ? "PENDING" : "ACTIVE";
            await Sql.ExecAsync(conn, tx,
                @"INSERT INTO installations (installation_id, registration_id, computer_id, computer_name, computer_model, status, activated_by, activated_at, app_version, status_reason)
                  VALUES (@id, @r, @c, @n, @m, @s, @by, CASE WHEN @s = 'ACTIVE' THEN now() END, @v, @why)",
                ("id", Guid.NewGuid()), ("r", registrationId), ("c", computerId), ("n", Clip(name, 80)), ("m", Clip(model, 120)), ("s", status),
                ("by", status == "ACTIVE" ? "policy (approval not required)" : ""), ("v", Clip(appVersion, 40)),
                ("why", status == "PENDING" && !approval ? "limit of " + max + " computer(s) reached" : ""));
            await Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) SELECT @r, generation, @t, 'server', @d FROM usb_devices WHERE registration_id = @r",
                ("r", registrationId), ("t", status == "ACTIVE" ? "COMPUTER_ACTIVATED" : "COMPUTER_PENDING"), ("d", Reference(computerId) + " " + Clip(name, 80)));
        }
        else
        {
            status = (string)rows[0]["status"];
            await Sql.ExecAsync(conn, tx, "UPDATE installations SET last_seen_at = now(), app_version = COALESCE(NULLIF(@v, ''), app_version), computer_name = COALESCE(NULLIF(@n, ''), computer_name) WHERE installation_id = @id",
                ("v", Clip(appVersion, 40)), ("n", Clip(name, 80)), ("id", Guid.Parse(Convert.ToString(rows[0]["installation_id"], CultureInfo.InvariantCulture)!)));
        }
        await tx.CommitAsync();
        string reference = Reference(computerId);
        return status switch
        {
            "ACTIVE" => null,
            "REVOKED" => ApiReply.Error(403, "COMPUTER_REVOKED", "An administrator revoked this computer for this USB (computer " + reference + ")."),
            _ => ApiReply.Error(403, "COMPUTER_NOT_ACTIVATED",
                "This computer is not activated for this USB yet. Ask an administrator to approve computer " + reference + " in the bbtech Inspection Hub (Activations)."),
        };
    }

    /// <summary>Activates the computer that redeemed an enrollment code (the code is the administrator's authorization).</summary>
    public static async Task ActivateForEnrollmentAsync(NpgsqlConnection conn, string registrationId, string computerId, string name, string model, string appVersion, string codeCreatedBy)
    {
        if (!ValidComputerId(computerId)) return;
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO installations (installation_id, registration_id, computer_id, computer_name, computer_model, status, activated_by, activated_at, app_version)
              VALUES (@id, @r, @c, @n, @m, 'ACTIVE', @by, now(), @v)
              ON CONFLICT (registration_id, computer_id) DO UPDATE SET status = 'ACTIVE', activated_by = EXCLUDED.activated_by, activated_at = now(),
                  status_reason = '', computer_name = EXCLUDED.computer_name, last_seen_at = now(), app_version = EXCLUDED.app_version",
            ("id", Guid.NewGuid()), ("r", registrationId), ("c", computerId), ("n", Clip(name, 80)), ("m", Clip(model, 120)),
            ("by", "enrollment code from " + (codeCreatedBy ?? "an administrator")), ("v", Clip(appVersion, 40)));
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) SELECT @r, generation, 'COMPUTER_ACTIVATED', @a, @d FROM usb_devices WHERE registration_id = @r",
            ("r", registrationId), ("a", codeCreatedBy ?? ""), ("d", Reference(computerId) + " " + Clip(name, 80) + " (enrollment)"));
    }

    public static async Task<ApiReply> SetStatusAsync(NpgsqlConnection conn, string installationId, string status, string reason, string by)
    {
        if (!Guid.TryParse(installationId, out var id)) return ApiReply.Error(400, "INVALID_ID", "Not an installation id.");
        status = (status ?? "").Trim().ToUpperInvariant();
        if (status is not ("ACTIVE" or "REVOKED")) return ApiReply.Error(400, "INVALID_STATUS", "Status must be ACTIVE or REVOKED.");
        if (status == "REVOKED" && string.IsNullOrWhiteSpace(reason)) return ApiReply.Error(400, "REASON_REQUIRED", "Give a reason for revoking.");
        var rows = await Sql.RowsAsync(conn, null, "SELECT registration_id, computer_id, computer_name, status FROM installations WHERE installation_id = @id", ("id", id));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "No such installation.");
        await Sql.ExecAsync(conn, null,
            @"UPDATE installations SET status = @s, status_reason = @why,
                     activated_by = CASE WHEN @s = 'ACTIVE' THEN @b ELSE activated_by END, activated_at = CASE WHEN @s = 'ACTIVE' THEN now() ELSE activated_at END
              WHERE installation_id = @id",
            ("s", status), ("why", reason ?? ""), ("b", by ?? ""), ("id", id));
        string reg = (string)rows[0]["registration_id"], what = Reference((string)rows[0]["computer_id"]) + " " + rows[0]["computer_name"];
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) SELECT @r, generation, @t, @a, @d FROM usb_devices WHERE registration_id = @r",
            ("r", reg), ("t", status == "ACTIVE" ? "COMPUTER_ACTIVATED" : "COMPUTER_REVOKED"), ("a", by ?? ""), ("d", what + (string.IsNullOrEmpty(reason) ? "" : ": " + reason)));
        await ServerAudit.WriteAsync(conn, null, by, by, status == "ACTIVE" ? "COMPUTER_ACTIVATED" : "COMPUTER_REVOKED", reg + " " + what, (string)rows[0]["status"], status, reason ?? "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["installation_id"] = id.ToString("D"), ["status"] = status });
    }

    public static async Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn, string registrationId = null)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT installation_id::text AS installation_id, registration_id, computer_id, computer_name, computer_model, status, status_reason,
                     activated_by, activated_at, first_seen_at, last_seen_at, app_version
              FROM installations WHERE (@r::text IS NULL OR registration_id = @r)
              ORDER BY CASE status WHEN 'PENDING' THEN 0 WHEN 'ACTIVE' THEN 1 ELSE 2 END, last_seen_at DESC LIMIT 500",
            ("r", (object)registrationId ?? DBNull.Value));
        foreach (var r in rows) r["reference"] = Reference((string)r["computer_id"]);
        return rows;
    }
}

/// <summary>
/// One-time codes an administrator creates so a USB's local admin PIN can be reset (forgotten PIN). The
/// desktop sends the code with the USB's own credential; the Hub checks it belongs to that USB.
/// </summary>
public static class PinResets
{
    private static string Hash(string normalized) => Database.Sha256Hex("bbtech-usb-pin-reset/1:" + normalized);

    public const string PinReset = "PIN_RESET";
    /// <summary>Platform 2.0: authorizes protected technical operations on the desktop (there is no USB PIN).</summary>
    public const string Technician = "TECHNICIAN";

    public static Task<ApiReply> CreateAsync(NpgsqlConnection conn, string registrationId, string by) => CreateAsync(conn, registrationId, by, PinReset);

    public static async Task<ApiReply> CreateAsync(NpgsqlConnection conn, string registrationId, string by, string purpose)
    {
        if (purpose is not (PinReset or Technician)) return ApiReply.Error(400, "INVALID_PURPOSE", "Unknown code purpose.");
        if (!UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM usb_devices WHERE registration_id = @r", ("r", id.ToString())) == null)
            return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        string code = UsbEnrollment.NewCode();
        await Sql.ExecAsync(conn, null, "UPDATE usb_pin_resets SET expires_at = now() WHERE registration_id = @r AND purpose = @p AND used_at IS NULL AND expires_at > now()", ("r", id.ToString()), ("p", purpose));
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_pin_resets (code_hash, registration_id, created_by, expires_at, purpose) VALUES (@h, @r, @b, now() + interval '30 minutes', @p)",
            ("h", Hash(UsbEnrollment.Normalize(code))), ("r", id.ToString()), ("b", by ?? ""), ("p", purpose));
        await ServerAudit.WriteAsync(conn, null, by, by, purpose == Technician ? "USB_TECHNICIAN_CODE_CREATED" : "USB_PIN_RESET_CODE_CREATED", id.ToString(), "", "", "30 minutes", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["code"] = code, ["expires_in_minutes"] = 30L });
    }

    public const int MaxWrongCodes = 5;

    public static Task<ApiReply> RedeemAsync(NpgsqlConnection conn, UsbRow usb, string code) => RedeemAsync(conn, usb, code, PinReset);

    public static async Task<ApiReply> RedeemAsync(NpgsqlConnection conn, UsbRow usb, string code, string purpose)
    {
        // Guessing is pointless (12 random characters), but wrong codes are still limited per USB: 5 per 15 minutes.
        string refused = purpose == Technician ? "TECHNICIAN_REFUSED" : "ADMIN_PIN_RESET_REFUSED";
        long recent = Convert.ToInt64(await Sql.ScalarAsync(conn, null,
            "SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = @t AND occurred_at > now() - interval '15 minutes'",
            ("r", usb.RegistrationId), ("t", refused)));
        if (recent >= MaxWrongCodes)
            return ApiReply.Error(429, "TOO_MANY_ATTEMPTS", "Too many wrong codes for this USB. Wait 15 minutes and try again.");
        string normalized = UsbEnrollment.Normalize(code);
        int n = normalized == null ? 0 : await Sql.ExecAsync(conn, null,
            "UPDATE usb_pin_resets SET used_at = now() WHERE code_hash = @h AND registration_id = @r AND purpose = @p AND used_at IS NULL AND expires_at > now()",
            ("h", Hash(normalized)), ("r", usb.RegistrationId), ("p", purpose));
        string evt = purpose == Technician ? (n == 1 ? "TECHNICIAN_AUTHORIZED" : "TECHNICIAN_REFUSED") : (n == 1 ? "ADMIN_PIN_RESET_ALLOWED" : "ADMIN_PIN_RESET_REFUSED");
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, @t, 'desktop', '')",
            ("r", usb.RegistrationId), ("g", usb.Generation), ("t", evt));
        return n == 1 ? ApiReply.Ok(new Dictionary<string, object> { ["allowed"] = true, ["valid_minutes"] = 15L })
                      : ApiReply.Error(400, "INVALID_CODE", "This code is not valid for this USB, already used or expired.");
    }
}

/// <summary>The same gate for the legacy /v1 API (see <see cref="InstallationGate.Gate"/>).</summary>
public sealed class LegacyUsbGate : IEndpointFilter
{
    public ValueTask<object> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) => InstallationGate.Gate(context, next, legacy: true);
}

/// <summary>Every /v2 call from a USB credential must come from a computer activated for that USB.</summary>
public sealed class InstallationGate : IEndpointFilter
{
    public ValueTask<object> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) => Gate(context, next, legacy: false);

    /// <summary>
    /// /v2: USB keys must be ACTIVE (except to report in) and get the identity-hold and computer checks below. /v1 (legacy API, still used by the desktop for master data and
    /// history): a USB key gets the same identity-hold and computer checks and must also be ACTIVE, so a suspended, lost
    /// or held USB cannot use the older API to get around /v2's controls.
    /// </summary>
    internal static async ValueTask<object> Gate(EndpointFilterInvocationContext context, EndpointFilterDelegate next, bool legacy)
    {
        var ctx = context.HttpContext;
        var ws = WorkstationAuth.Current(ctx);
        if (ws == null) return Results.Unauthorized();
        var db = ctx.RequestServices.GetRequiredService<Database>();
        await using (var conn = await db.OpenAsync())
        {
            var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
            // Wi-Fi passwords go only to registered USBs (and admin keys), never to a legacy workstation key.
            if (usb == null && !legacy && !ws.IsAdmin && ctx.Request.Path.StartsWithSegments("/v2/wifi-networks"))
                return ApiReply.Error(403, "NOT_A_USB_KEY", "Wi-Fi networks are sent only to registered BBTECH USBs.").ToResult();
            // A USB that is not active may only report in (the reply tells it its status) and offer inspections, which are refused and
            // recorded with the reason. Everything else, the Wi-Fi passwords above all, needs an active USB.
            bool reportsIn = !legacy && (ctx.Request.Path.Equals("/v2/usb/heartbeat", StringComparison.OrdinalIgnoreCase) || ctx.Request.Path.Equals("/v2/inspections", StringComparison.OrdinalIgnoreCase));
            if (usb != null && usb.Status != "ACTIVE" && !reportsIn)
                return ApiReply.Error(403, "USB_NOT_ACTIVE", "This USB is " + usb.Status.ToLowerInvariant() + ".").ToResult();
            if (usb != null)
            {
                string hold = (string)await Sql.ScalarAsync(conn, null, "SELECT identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.RegistrationId));
                if (!string.IsNullOrEmpty(hold)) return UsbRegistry.IdentityHeld(usb).ToResult();
                string H(string h) => ctx.Request.Headers[h].ToString();
                var refusal = await Installations.CheckAsync(conn, usb.RegistrationId, H(Installations.ComputerHeader).Trim().ToLowerInvariant(),
                    H(Installations.ComputerNameHeader), H(Installations.ComputerModelHeader), H("X-BBTech-App-Version"));
                if (refusal != null)
                {
                    refusal.Body["computer_reference"] = Installations.Reference(H(Installations.ComputerHeader).Trim().ToLowerInvariant());
                    return refusal.ToResult();
                }
            }
        }
        return await next(context);
    }
}
