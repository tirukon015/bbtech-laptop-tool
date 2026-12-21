using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>A reply of the v2 API: an HTTP status and a JSON object written with sorted, snake_case keys.</summary>
public sealed record ApiReply(int Status, Dictionary<string, object> Body)
{
    public static ApiReply Ok(Dictionary<string, object> body) => new(200, body);
    public static ApiReply Error(int status, string code, string message) =>
        new(status, new Dictionary<string, object> { ["error"] = code, ["message"] = message });
    public IResult ToResult() => Results.Text(CanonicalJson.Write(Body), "application/json", Encoding.UTF8, Status);
}

/// <summary>What one request cost: how many database statements and how long they took. Reported in the Server-Timing header and the slow-request log.</summary>
internal sealed class RequestCost
{
    private static readonly AsyncLocal<RequestCost> Now = new();
    public int Queries; public long DbTicks;
    public static RequestCost Begin() => Now.Value = new RequestCost();
    public static long Start() => Now.Value == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
    public static void Stop(long started)
    {
        var c = Now.Value; if (c == null || started == 0) return;
        Interlocked.Increment(ref c.Queries); Interlocked.Add(ref c.DbTicks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
    }
    public double DbMs => DbTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
}

internal static class Sql
{
    public static NpgsqlCommand Cmd(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object Value)[] p)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in p) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static async Task<int> ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string, object)[] p)
    {
        await using var cmd = Cmd(conn, tx, sql, p);
        long t = RequestCost.Start();
        try { return await cmd.ExecuteNonQueryAsync(); } finally { RequestCost.Stop(t); }
    }

    public static async Task<object> ScalarAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string, object)[] p)
    {
        await using var cmd = Cmd(conn, tx, sql, p);
        long t = RequestCost.Start();
        try { object v = await cmd.ExecuteScalarAsync(); return v is DBNull ? null : v; } finally { RequestCost.Stop(t); }
    }

    /// <summary>Runs a query and returns each row as a column-name to value map (DBNull becomes null).</summary>
    public static async Task<List<Dictionary<string, object>>> RowsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string, object)[] p)
    {
        await using var cmd = Cmd(conn, tx, sql, p);
        long t = RequestCost.Start();
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            var rows = new List<Dictionary<string, object>>();
            while (await r.ReadAsync())
            {
                var row = new Dictionary<string, object>(StringComparer.Ordinal);
                for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : Wire(r.GetValue(i));
                rows.Add(row);
            }
            return rows;
        }
        finally { RequestCost.Stop(t); }
    }

    /// <summary>Converts a database value to something the canonical JSON writer accepts.</summary>
    public static object Wire(object v) => v switch
    {
        null => null,
        DateTime d => RecordTime.Utc(d.ToUniversalTime()),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        int i => (long)i,
        short s => (long)s,
        long l => l,
        bool b => b,
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        double f => f.ToString("0.####", CultureInfo.InvariantCulture),
        _ => v.ToString(),
    };
}

/// <summary>Non-secret platform switches kept in the database.</summary>
public static class PlatformSettings
{
    public const string RelayEnabled = "itms.relay.enabled";
    public const string RelayAuto = "itms.relay.auto";
    public const string RelayAutoModes = "itms.relay.auto_modes";
    public const string Timezone = "reporting.timezone";
    public const string RetentionDays = "retention.local.days";
    public const string RetentionRequireItms = "retention.local.require_itms";

    public static async Task<Dictionary<string, string>> AllAsync(NpgsqlConnection conn, NpgsqlTransaction tx = null)
    {
        var rows = await Sql.RowsAsync(conn, tx, "SELECT key, value FROM platform_settings");
        return rows.ToDictionary(r => (string)r["key"], r => (string)r["value"], StringComparer.Ordinal);
    }

    /// <summary>Non-secret switches an administrator may change. Secrets live in the server's environment, never here.</summary>
    // 2.12.0: the Hub relay's switches are no longer settings. Laptops send directly to their USB's ITMS website.
    public static readonly string[] Editable = { RetentionDays, RetentionRequireItms,
        Installations.RequireApproval, Installations.MaxComputers, Installations.OfflineDays, Installations.MinimumVersion };

    /// <summary>Null when the value may be stored; otherwise why not.</summary>
    public static string EditProblem(string key, string value)
    {
        if (!Editable.Contains(key)) return "This setting cannot be changed here.";
        if (value == null || value.Length > 200) return "Send {\"value\": \"...\"}.";
        if ((key.EndsWith(".enabled") || key.EndsWith(".auto") || key.EndsWith("require_itms")) && value is not ("true" or "false")) return "Use true or false.";
        if (key == RetentionDays && !(int.TryParse(value, out int days) && days >= 1 && days <= 3650)) return "Retention must be 1 to 3650 days.";
        if (key == Installations.RequireApproval && value is not ("true" or "false")) return "Use true or false.";
        if (key == Installations.MaxComputers && !(int.TryParse(value, out int mc) && mc >= 0 && mc <= 1000)) return "Use 0 (no limit) to 1000.";
        if (key == Installations.OfflineDays && !(int.TryParse(value, out int off) && off >= 0 && off <= 365)) return "Offline days must be 0 to 365 (0 = always check online).";
        if (key == Installations.MinimumVersion && value.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9]{1,4}\\.[0-9]{1,4}\\.[0-9]{1,6}$")) return "Use a version like 1.8.0, or leave empty.";
        if (key == RelayAutoModes && value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(m => m is not ("HARDWARE" or "SOFTWARE_QC")))
            return "Modes are HARDWARE and/or SOFTWARE_QC, separated by commas.";
        return null;
    }

    public static bool IsTrue(Dictionary<string, string> s, string key) => s.TryGetValue(key, out string v) && string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);

    public static async Task SetAsync(NpgsqlConnection conn, string key, string value, string by) =>
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO platform_settings (key, value, updated_by) VALUES (@k, @v, @b)
              ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_by = EXCLUDED.updated_by, updated_at = now()",
            ("k", key), ("v", value), ("b", by ?? ""));
}

/// <summary>The registered USB a request was made with, or null for a workstation that is not a USB.</summary>
public sealed record UsbRow(string RegistrationId, int Generation, string Status, string Label, string Department);

public static class UsbRegistry
{
    public static async Task<UsbRow> ForWorkstationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid workstationId)
    {
        var rows = await Sql.RowsAsync(conn, tx, "SELECT registration_id, generation, status, label, department FROM usb_devices WHERE workstation_id = @w", ("w", workstationId));
        return rows.Count == 0 ? null : new UsbRow((string)rows[0]["registration_id"], (int)(long)rows[0]["generation"], (string)rows[0]["status"], (string)rows[0]["label"], (string)rows[0]["department"]);
    }

    private static string NewKey() => "bbt_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static async Task<Guid> InsertWorkstationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string name, string key)
    {
        var id = Guid.NewGuid();
        await Sql.ExecAsync(conn, tx, "INSERT INTO workstations (workstation_id, name, key_hash, is_admin) VALUES (@id, @n, @h, false)",
            ("id", id), ("n", name), ("h", Database.Sha256Hex(key)));
        return id;
    }

    private static Task EventAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string regId, int generation, string type, string actor, string detail) =>
        Sql.ExecAsync(conn, tx, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, @t, @a, @d)",
            ("r", regId), ("g", generation), ("t", type), ("a", actor ?? ""), ("d", detail ?? ""));

    /// <summary>
    /// Registers a new USB: allocates the next BBT-USB number and creates its credential. The API key is
    /// returned once and only its hash is stored.
    /// </summary>
    public static async Task<ApiReply> RegisterAsync(NpgsqlConnection conn, string label, string department, string assignedTo, string notes, string by)
    {
        // 2.15.0: a name that a USB in use already has is that USB. The existing registration is named in the answer
        // and nothing is created or changed. The check here gives the plain answer; the unique index
        // ux_usb_devices_name decides when two requests arrive together.
        if (await ExistingByNameAsync(conn, null, label) is string taken) return AlreadyRegistered(taken, label);
        await using var tx = await conn.BeginTransactionAsync();
        int number = (int)(long)await Sql.ScalarAsync(conn, tx, "SELECT nextval('usb_registration_seq')");
        string regId = UsbRegistrationId.FromNumber(number).ToString();
        string key = NewKey();
        Guid ws = await InsertWorkstationAsync(conn, tx, regId + " g1", key);
        try
        {
            await Sql.ExecAsync(conn, tx,
                @"INSERT INTO usb_devices (registration_id, number, label, workstation_id, department, assigned_to, notes, registered_by)
                  VALUES (@r, @n, @l, @w, @d, @a, @no, @b)",
                ("r", regId), ("n", number), ("l", label ?? ""), ("w", ws), ("d", department ?? ""), ("a", assignedTo ?? ""), ("no", notes ?? ""), ("b", by ?? ""));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == NameIndex)
        {
            // Another request registered this name a moment ago. Nothing of this attempt is kept.
            await tx.RollbackAsync();
            return AlreadyRegistered(await ExistingByNameAsync(conn, null, label) ?? "", label);
        }
        await EventAsync(conn, tx, regId, 1, "REGISTERED", by, label);
        await ServerAudit.WriteAsync(conn, tx, by, by, "USB_REGISTERED", regId, "", "generation 1", label ?? "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = regId, ["generation"] = 1L, ["api_key"] = key, ["workstation_id"] = ws.ToString("D") });
    }

    public const string NameIndex = "ux_usb_devices_name", FingerprintIndex = "ux_usb_devices_fingerprint", AlreadyRegisteredCode = "USB_ALREADY_REGISTERED";

    /// <summary>The USB in use (not retired) that already has this name, compared without regard to case and spacing. Null when the name is free.</summary>
    public static async Task<string> ExistingByNameAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string label, string except = null) =>
        (string)await Sql.ScalarAsync(conn, tx,
            @"SELECT registration_id FROM usb_devices
              WHERE status <> 'RETIRED' AND NOT name_exempt AND bbtech_usb_name_key(@l) <> '' AND bbtech_usb_name_key(label) = bbtech_usb_name_key(@l)
                AND registration_id <> @x ORDER BY number LIMIT 1", ("l", label ?? ""), ("x", except ?? ""));

    /// <summary>The refusal of a second registration: it names the existing one, which is left exactly as it is.</summary>
    public static ApiReply AlreadyRegistered(string existingId, string label)
    {
        var r = ApiReply.Error(409, AlreadyRegisteredCode, "A USB named \"" + (label ?? "").Trim() + "\" is already registered" + (existingId.Length == 0 ? "" : " as " + existingId) +
            ". Nothing was created or changed. Open the existing registration to edit it, or choose another name.");
        r.Body["existing_registration_id"] = existingId;
        return r;
    }

    /// <summary>
    /// Starts a new generation of an existing registration (after formatting or replacing the stick).
    /// The previous credential stops working immediately; the registration id and its history are kept.
    /// </summary>
    public static async Task<ApiReply> ReissueAsync(NpgsqlConnection conn, string registrationId, string reason, string by, bool keepStatus = false)
    {
        if (!UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        await using var tx = await conn.BeginTransactionAsync();
        var reply = await ReissueInTxAsync(conn, tx, id.ToString(), reason, by, keepStatus);
        if (reply.Status < 300) await tx.CommitAsync();
        return reply;
    }

    /// <summary>The reissue itself, inside the caller's transaction (also used by enrollment).</summary>
    internal static async Task<ApiReply> ReissueInTxAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id, string reason, string by, bool keepStatus = false)
    {
        var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, workstation_id, status FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", id));
        if (rows.Count == 0) { return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id."); }
        if ((string)rows[0]["status"] == "RETIRED") return ApiReply.Error(409, "USB_RETIRED", "A retired USB cannot be reissued.");
        int generation = (int)(long)rows[0]["generation"] + 1;
        if (rows[0]["workstation_id"] is string oldWs)
            await Sql.ExecAsync(conn, tx, "UPDATE workstations SET active = false WHERE workstation_id = @w", ("w", Guid.Parse(oldWs)));
        string key = NewKey();
        Guid ws = await InsertWorkstationAsync(conn, tx, id + " g" + generation.ToString(CultureInfo.InvariantCulture), key);
        await Sql.ExecAsync(conn, tx, "UPDATE usb_devices SET generation = @g, workstation_id = @w, status = CASE WHEN @k THEN status ELSE 'ACTIVE' END, identity_hold = '' WHERE registration_id = @r", ("k", keepStatus), ("g", generation), ("w", ws), ("r", id));
        await EventAsync(conn, tx, id, generation, "REISSUED", by, reason);
        await ServerAudit.WriteAsync(conn, tx, by, by, "USB_REISSUED", id, "generation " + (generation - 1), "generation " + generation, reason ?? "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id, ["generation"] = (long)generation, ["api_key"] = key, ["workstation_id"] = ws.ToString("D") });
    }

    /// <summary>ACTIVE, SUSPENDED, LOST or RETIRED. Anything but ACTIVE blocks uploads; LOST and RETIRED also disable the credential.</summary>
    public static async Task<ApiReply> SetStatusAsync(NpgsqlConnection conn, string registrationId, string status, string reason, string by)
    {
        if (!UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        status = (status ?? "").Trim().ToUpperInvariant();
        if (status is not ("ACTIVE" or "SUSPENDED" or "LOST" or "RETIRED")) return ApiReply.Error(400, "INVALID_STATUS", "Status must be ACTIVE, SUSPENDED, LOST or RETIRED.");
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, workstation_id, status FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", id.ToString()));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        string old = (string)rows[0]["status"];
        if (old == "RETIRED" && status != "RETIRED") return ApiReply.Error(409, "USB_RETIRED", "A retired USB cannot be reactivated; register a new one.");
        await Sql.ExecAsync(conn, tx, "UPDATE usb_devices SET status = @s WHERE registration_id = @r", ("s", status), ("r", id.ToString()));
        if (rows[0]["workstation_id"] is string ws)
            await Sql.ExecAsync(conn, tx, "UPDATE workstations SET active = @a WHERE workstation_id = @w", ("a", status is "ACTIVE" or "SUSPENDED"), ("w", Guid.Parse(ws)));
        // A code made before this decision must not undo it.
        if (status != "ACTIVE") await Sql.ExecAsync(conn, tx, "UPDATE usb_enrollments SET expires_at = now() WHERE registration_id = @r AND used_at IS NULL AND expires_at > now()", ("r", id.ToString()));
        await EventAsync(conn, tx, id.ToString(), (int)(long)rows[0]["generation"], "STATUS_" + status, by, reason);
        await ServerAudit.WriteAsync(conn, tx, by, by, "USB_STATUS_CHANGED", id.ToString(), old, status, reason ?? "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["status"] = status });
    }

    /// <summary>
    /// Changes what administrators entered for a USB: name, home department, assignee (kept from before 2.2.0) and notes.
    /// A null value is left as it is. The id, credential, status, ITMS website and history are never touched here. Each
    /// change is written to the USB's history and the audit log with the value before and after.
    /// </summary>
    public static async Task<ApiReply> UpdateAsync(NpgsqlConnection conn, string registrationId, string label, string department, string assignedTo, string notes, string by, string byName = null)
    {
        if (!UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT generation, label, department, assigned_to, notes FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", id.ToString()));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        var old = rows[0];
        var changed = new List<(string Field, string Old, string New)>();
        void Note(string field, string column, string value) { if (value != null && value != (old[column] as string ?? "")) changed.Add((field, old[column] as string ?? "", value)); }
        Note("name", "label", label); Note("department", "department", department); Note("assigned to", "assigned_to", assignedTo); Note("notes", "notes", notes);
        if (changed.Count == 0) return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["changed"] = new List<object>() });
        bool renamed = changed.Any(c => c.Field == "name");
        try
        {
            await Sql.ExecAsync(conn, tx,
                @"UPDATE usb_devices SET label = COALESCE(@l, label), department = COALESCE(@d, department),
                         assigned_to = COALESCE(@a, assigned_to), notes = COALESCE(@n, notes),
                         name_exempt = CASE WHEN @renamed THEN false ELSE name_exempt END WHERE registration_id = @r",
                ("l", label), ("d", department), ("a", assignedTo), ("n", notes), ("renamed", renamed), ("r", id.ToString()));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == NameIndex)
        {
            await tx.RollbackAsync();
            return AlreadyRegistered(await ExistingByNameAsync(conn, null, label, id.ToString()) ?? "", label);
        }
        string before = string.Join("; ", changed.Select(c => c.Field + ": " + (c.Old.Length == 0 ? "none" : c.Old))), after = string.Join("; ", changed.Select(c => c.Field + ": " + (c.New.Length == 0 ? "none" : c.New)));
        await EventAsync(conn, tx, id.ToString(), (int)(long)old["generation"], "REGISTRATION_EDITED", by, before + " -> " + after);
        await ServerAudit.WriteAsync(conn, tx, by, byName ?? by, "USB_UPDATED", id.ToString(), before, after, "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = id.ToString(), ["changed"] = changed.Select(c => (object)c.Field).ToList() });
    }

    /// <summary>The USB reports its state; the reply tells it who it is and what the server expects of it.</summary>
    public static async Task<ApiReply> HeartbeatAsync(NpgsqlConnection conn, WorkstationIdentity ws, Dictionary<string, object> body)
    {
        var usb = await ForWorkstationAsync(conn, null, ws.Id);
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        long? L(string k) => body != null && body.TryGetValue(k, out object v) && v is long l && l >= 0 ? l : null;
        string version = body != null && body.TryGetValue("app_version", out object av) && av is string s ? s : "";
        if (version.Length > 40) version = version.Substring(0, 40);
        await Sql.ExecAsync(conn, null,
            @"UPDATE usb_devices SET last_seen_at = now(), last_sync_at = now(), app_version = @v, config_version = COALESCE(@c, config_version),
                     storage_total_bytes = COALESCE(@t, storage_total_bytes), storage_free_bytes = COALESCE(@f, storage_free_bytes),
                     local_records = COALESCE(@lr, local_records), pending_records = COALESCE(@pr, pending_records)
              WHERE registration_id = @r",
            ("v", version), ("c", L("config_version")), ("t", L("storage_total_bytes")), ("f", L("storage_free_bytes")),
            ("lr", (object)(int?)L("local_records")), ("pr", (object)(int?)L("pending_records")), ("r", usb.RegistrationId));
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO usb_sync_log (registration_id, generation, app_version, config_version, local_records, pending_records, storage_free_bytes, storage_total_bytes)
              VALUES (@r, @g, @v, @c, @lr, @pr, @f, @t)",
            ("r", usb.RegistrationId), ("g", usb.Generation), ("v", version), ("c", L("config_version")), ("lr", (object)(int?)L("local_records")),
            ("pr", (object)(int?)L("pending_records")), ("f", L("storage_free_bytes")), ("t", L("storage_total_bytes")));
        if (body != null && body.TryGetValue("usb_identity", out object ui) && ui is Dictionary<string, object> identity)
        {
            var held = await RecordUsbIdentityAsync(conn, usb, identity);
            if (held != null) return held;
        }
        var settings = await PlatformSettings.AllAsync(conn);
        var directory = await StaffDirectoryStore.BuildAsync(conn);
        var defs = await TestDefinitionStore.CurrentAsync(conn);
        var config = await RemoteConfigStore.EffectiveAsync(conn, usb.RegistrationId, usb.Department);
        return ApiReply.Ok(new Dictionary<string, object>
        {
            ["config_version"] = config.Version, ["config_sha256"] = config.Sha256,
            ["registration_id"] = usb.RegistrationId, ["generation"] = (long)usb.Generation, ["status"] = usb.Status,
            ["label"] = usb.Label, ["department"] = usb.Department, ["server_time"] = RecordTime.Utc(DateTime.UtcNow),
            ["test_definitions_version"] = (long)defs.Version, ["test_definitions_sha256"] = defs.Sha256,
            ["retention_days"] = config.ExplicitKeys.Contains(RemoteSettings.RetentionKeepDays) ? RemoteSettings.Int(config.Settings, RemoteSettings.RetentionKeepDays)
                : long.TryParse(settings.GetValueOrDefault(PlatformSettings.RetentionDays), out long d) ? d : 30L,
            ["retention_require_itms"] = config.ExplicitKeys.Contains(RemoteSettings.RetentionRequireItms) ? RemoteSettings.Bool(config.Settings, RemoteSettings.RetentionRequireItms)
                : PlatformSettings.IsTrue(settings, PlatformSettings.RetentionRequireItms),
            ["itms_relay_enabled"] = PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled),
            ["directory_sha256"] = directory.Sha256,
            ["computer_activated"] = true,
            ["offline_days"] = long.TryParse(settings.GetValueOrDefault(Installations.OfflineDays), out long od) && od >= 0 ? od : 7L,
            ["minimum_version"] = settings.GetValueOrDefault(Installations.MinimumVersion) ?? "",
            ["computer_approval_required"] = string.Equals(settings.GetValueOrDefault(Installations.RequireApproval), "true", StringComparison.OrdinalIgnoreCase),
            ["wifi_sha256"] = (await WifiStore.BuildAsync(conn)).Sha256,
            ["itms"] = ItmsPermission.Public(await ItmsPermission.StateAsync(conn, usb)),
            // 2.4.0: who may record a Departmental QC PASS (permanent employee references). Older USBs ignore it.
            ["qc_approvers"] = (await LaptopWork.QcApproverRefsAsync(conn)).Cast<object>().ToList(),
        });
    }

    private static readonly string[] IdentityFields = { "manufacturer", "product", "hardware_serial", "volume_serial", "instance_id", "pnp_device_id", "size_bytes", "file_system" };

    /// <summary>
    /// Keeps the USB's hardware evidence. Within one credential generation the stick must stay the same: if the
    /// volume serial or the hardware serial changes without a new enrollment (for example the app's folder was
    /// copied to another stick), the USB is held until an administrator accepts it on the USB page. Formatting
    /// erases the credential, so a formatted stick comes back through enrollment, which starts a new generation.
    /// Returns the refusal, or null.
    /// </summary>
    public static async Task<ApiReply> RecordUsbIdentityAsync(NpgsqlConnection conn, UsbRow usb, Dictionary<string, object> identity)
    {
        var clean = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var f in IdentityFields)
            if (identity.TryGetValue(f, out object v) && (v is string str && str.Length <= 200 || v is long)) clean[f] = v;
        string json = CanonicalJson.Write(clean);
        var prevRows = await Sql.RowsAsync(conn, null, "SELECT hardware_identity::text AS j, hardware_identity_generation AS g, identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.RegistrationId));
        if (prevRows.Count == 0) return null;
        if (prevRows[0]["identity_hold"] is string held && held.Length > 0)
            return held.StartsWith(DuplicateHoldPrefix, StringComparison.Ordinal) ? IdentityHeld(usb, held.Substring(DuplicateHoldPrefix.Length)) : IdentityHeld(usb);
        Dictionary<string, object> old = null;
        try { old = prevRows[0]["j"] is string pj ? CanonicalJson.ParseLenient(pj) as Dictionary<string, object> : null; } catch (FormatException) { }
        bool sameGeneration = prevRows[0]["g"] is long pg ? pg == usb.Generation : prevRows[0]["g"] is int pi && pi == usb.Generation;
        var changed = old == null ? new List<string>() : new[] { "hardware_serial", "volume_serial" }
            .Where(f => old.TryGetValue(f, out object a) && a is string sa && sa.Length > 0 && clean.TryGetValue(f, out object b) && b is string sb && sb.Length > 0 && sa != sb).ToList();
        if (changed.Count > 0 && sameGeneration)
        {
            string detail = string.Join("; ", changed.Select(f => f + ": " + old[f] + " -> " + clean[f]));
            await Sql.ExecAsync(conn, null, "UPDATE usb_devices SET identity_hold = @d WHERE registration_id = @r", ("d", detail), ("r", usb.RegistrationId));
            await Sql.ExecAsync(conn, null, "UPDATE usb_enrollments SET expires_at = now() WHERE registration_id = @r AND used_at IS NULL AND expires_at > now()", ("r", usb.RegistrationId));
            await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'USB_IDENTITY_CHANGED', 'server', @d)",
                ("r", usb.RegistrationId), ("g", usb.Generation), ("d", detail + " (held for an administrator)"));
            return IdentityHeld(usb);
        }
        try
        {
            await Sql.ExecAsync(conn, null,
                "UPDATE usb_devices SET hardware_identity = @j::jsonb, hardware_identity_at = now(), hardware_identity_generation = @g, hardware_fingerprint = bbtech_usb_fingerprint(@j::jsonb) WHERE registration_id = @r",
                ("j", json), ("g", usb.Generation), ("r", usb.RegistrationId));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == FingerprintIndex)
        {
            // 2.15.0: this stick already belongs to another registration in use. That registration is left exactly as it
            // is (its ITMS website, permission, status and history); this one is held until a Super Admin settles it.
            string other = (string)await Sql.ScalarAsync(conn, null,
                @"SELECT registration_id FROM usb_devices WHERE status <> 'RETIRED' AND NOT fingerprint_exempt AND hardware_fingerprint = bbtech_usb_fingerprint(@j::jsonb)
                    AND registration_id <> @r ORDER BY number LIMIT 1", ("j", json), ("r", usb.RegistrationId)) ?? "";
            string detail = DuplicateHoldPrefix + (other.Length == 0 ? "another registration" : other);
            await Sql.ExecAsync(conn, null, "UPDATE usb_devices SET identity_hold = @d, duplicate_of = NULLIF(@o, ''), hardware_identity = @j::jsonb, hardware_identity_at = now(), hardware_identity_generation = @g WHERE registration_id = @r",
                ("d", detail), ("o", other), ("j", json), ("g", usb.Generation), ("r", usb.RegistrationId));
            await Sql.ExecAsync(conn, null, "UPDATE usb_enrollments SET expires_at = now() WHERE registration_id = @r AND used_at IS NULL AND expires_at > now()", ("r", usb.RegistrationId));
            await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'USB_DUPLICATE_BLOCKED', 'server', @d)",
                ("r", usb.RegistrationId), ("g", usb.Generation), ("d", detail + " (held for a Super Admin; the existing registration was not changed)"));
            await ServerAudit.WriteAsync(conn, null, "server", "server", "USB_DUPLICATE_BLOCKED", usb.RegistrationId, "", other, "same hardware serial number", null);
            return IdentityHeld(usb, other);
        }
        return null;
    }

    public const string DuplicateHoldPrefix = "Duplicate registration: this physical USB is already registered as ";

    public static ApiReply IdentityHeld(UsbRow usb, string duplicateOf = null) => ApiReply.Error(403, "USB_IDENTITY_CHANGED", duplicateOf != null
        ? "This USB is already registered in the bbtech Inspection Hub" + (duplicateOf.Length == 0 ? "" : " as " + duplicateOf) + ". The second registration " + usb.RegistrationId + " is on hold. Ask a Super Admin to open it in the Inspection Hub."
        : "This USB's credential is being used from a different stick than the one it was enrolled on. Ask an administrator to check " + usb.RegistrationId + " in the bbtech Inspection Hub.");

    /// <summary>The administrator accepts the stick now reporting (clears the hold; the next report becomes the evidence).</summary>
    public static async Task<ApiReply> AcceptIdentityAsync(NpgsqlConnection conn, string registrationId, string by)
    {
        int n = await Sql.ExecAsync(conn, null, "UPDATE usb_devices SET identity_hold = '', hardware_identity = NULL, hardware_identity_generation = NULL, hardware_fingerprint = '', duplicate_of = CASE WHEN name_exempt OR fingerprint_exempt THEN duplicate_of END WHERE registration_id = @r", ("r", registrationId ?? ""));
        if (n == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) SELECT @r, generation, 'USB_IDENTITY_ACCEPTED', @a, '' FROM usb_devices WHERE registration_id = @r",
            ("r", registrationId), ("a", by ?? ""));
        await ServerAudit.WriteAsync(conn, null, by, by, "USB_IDENTITY_ACCEPTED", registrationId, "", "", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = registrationId });
    }
}

/// <summary>Versioned test definitions. Version 1 is the built-in set until an administrator publishes another.</summary>
public static class TestDefinitionStore
{
    public static async Task<TestDefinitionSet> CurrentAsync(NpgsqlConnection conn, NpgsqlTransaction tx = null)
    {
        string json = (string)await Sql.ScalarAsync(conn, tx, "SELECT json FROM test_definition_sets ORDER BY version DESC LIMIT 1");
        return json == null ? TestDefinitionSet.BuiltIn() : TestDefinitionSet.FromJson(json);
    }

    public static async Task<TestDefinitionSet> VersionAsync(NpgsqlConnection conn, int version)
    {
        string json = (string)await Sql.ScalarAsync(conn, null, "SELECT json FROM test_definition_sets WHERE version = @v", ("v", version));
        if (json != null) return TestDefinitionSet.FromJson(json);
        var builtIn = TestDefinitionSet.BuiltIn();
        return version == builtIn.Version ? builtIn : null;
    }

    /// <summary>Publishes an edited list as the next version. Existing versions are never changed.</summary>
    public static async Task<ApiReply> PublishAsync(NpgsqlConnection conn, string definitionsJson, string by)
    {
        TestDefinitionSet edited;
        try { edited = TestDefinitionSet.FromJson(definitionsJson); }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return ApiReply.Error(400, "INVALID_DEFINITIONS", ex.Message); }

        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(727002)");
        var current = await CurrentAsync(conn, tx);
        if (edited.Version != current.Version)
            return ApiReply.Error(409, "STALE_VERSION", "The definitions were edited from version " + edited.Version + " but the current version is " + current.Version + ".");
        TestDefinitionSet next;
        try { next = current.Publish(edited.Definitions, by, DateTime.UtcNow); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return ApiReply.Error(422, "REJECTED", ex.Message); }
        if (next.Sha256 == current.Sha256 || next.Version == current.Version)
            return ApiReply.Ok(new Dictionary<string, object> { ["version"] = (long)current.Version, ["sha256"] = current.Sha256, ["changed"] = false });
        // Keep the built-in set as a row too, so every version an inspection can name is stored.
        if (current.Version == 1)
            await Sql.ExecAsync(conn, tx, "INSERT INTO test_definition_sets (version, sha256, json, published_by) VALUES (1, @s, @j, 'built-in') ON CONFLICT DO NOTHING", ("s", current.Sha256), ("j", current.ToJson()));
        await Sql.ExecAsync(conn, tx, "INSERT INTO test_definition_sets (version, sha256, json, published_by) VALUES (@v, @s, @j, @b)",
            ("v", next.Version), ("s", next.Sha256), ("j", next.ToJson()), ("b", by ?? ""));
        await ServerAudit.WriteAsync(conn, tx, by, by, "TEST_DEFINITIONS_PUBLISHED", "test_definitions", "version " + current.Version, "version " + next.Version, next.Sha256, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["version"] = (long)next.Version, ["sha256"] = next.Sha256, ["changed"] = true });
    }
}

/// <summary>Stores sealed inspections and answers questions about them.</summary>
public static class InspectionStore
{
    public const int MaxEnvelopeBytes = 4 * 1024 * 1024;
    private static readonly string[] ClientEventTypes =
        { DeliveryEventType.SavedOnUsb, DeliveryEventType.QrGenerated, DeliveryEventType.JsonExported, DeliveryEventType.LocalCopyCleaned };

    private static Dictionary<string, object> Receipt(string receiptId, SealedInspection s, DateTime storedAt, bool duplicate) => new()
    {
        ["receipt_id"] = receiptId, ["inspection_id"] = s.InspectionId.ToString(), ["revision"] = (long)s.Revision,
        ["sha256"] = s.Sha256, ["stored_at"] = RecordTime.Utc(storedAt.ToUniversalTime()), ["duplicate"] = duplicate,
    };

    /// <summary>
    /// Stores one sealed inspection. Idempotent: the same record again returns the original receipt.
    /// The receipt is issued only after the transaction that stores the record has committed.
    /// </summary>
    /// <summary>
    /// A refused upload is recorded as a USB event (UPLOAD_REJECTED, with the error code only: never the record), so the
    /// Hub can show which USBs have uploads that keep failing. Recording never changes the reply.
    /// </summary>
    public static async Task RecordRefusedUploadAsync(Database db, WorkstationIdentity ws, ApiReply reply)
    {
        try
        {
            await using var conn = await db.OpenAsync();
            var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
            if (usb == null) return;
            string code = reply.Body.GetValueOrDefault("error") as string ?? ("HTTP_" + reply.Status);
            await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, 'UPLOAD_REJECTED', 'hub', @d)",
                ("r", usb.RegistrationId), ("g", usb.Generation), ("d", code.Length > 64 ? code.Substring(0, 64) : code));
        }
        catch (Exception) { /* the reply to the USB matters more than this note */ }
    }

    public static async Task<ApiReply> IngestAsync(Database db, WorkstationIdentity ws, string envelopeJson)
    {
        SealedInspection s;
        InspectionDocument doc;
        try { s = SealedInspection.Open(envelopeJson); doc = s.Document; }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or InvalidCastException)
        { return ApiReply.Error(400, "INVALID_RECORD", ex.Message); }

        await using var conn = await db.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        Guid id = Guid.Parse(s.InspectionId.ToString());
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(hashtext(@k))", ("k", "inspection:" + id.ToString("D")));

        // The same record again: return the receipt it already has.
        var existing = await Sql.RowsAsync(conn, tx, "SELECT sha256, receipt_id, received_at FROM inspections WHERE inspection_id = @i AND revision = @r", ("i", id), ("r", s.Revision));
        if (existing.Count == 1)
        {
            if ((string)existing[0]["sha256"] != s.Sha256)
                return ApiReply.Error(409, "REVISION_CONFLICT", "A different record is already stored as revision " + s.Revision + " of this inspection. A correction must be a new revision.");
            RecordTime.TryParse((string)existing[0]["received_at"], out DateTime at);
            return ApiReply.Ok(Receipt((string)existing[0]["receipt_id"], s, at, true));
        }

        // Which USB may claim this record.
        var usb = await UsbRegistry.ForWorkstationAsync(conn, tx, ws.Id);
        if (usb != null && usb.Status != "ACTIVE")
            return ApiReply.Error(403, "USB_NOT_ACTIVE", "USB " + usb.RegistrationId + " is " + usb.Status + ". Ask an administrator.");
        string usbId = null; int? usbGeneration = null;
        if (doc.Usb != null)
        {
            usbId = doc.Usb.RegistrationId.ToString(); usbGeneration = doc.Usb.Generation;
            if (!ws.IsAdmin && (usb == null || usb.RegistrationId != usbId || doc.Usb.Generation > usb.Generation))
                return ApiReply.Error(403, "USB_MISMATCH", "The record says it was made on " + doc.Usb + ", which is not the USB this key belongs to.");
            if (await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM usb_devices WHERE registration_id = @r", ("r", usbId)) == null)
                return ApiReply.Error(422, "USB_UNKNOWN", "USB " + usbId + " is not registered on this server.");
        }

        if (s.Revision > 1)
        {
            var before = await Sql.RowsAsync(conn, tx, "SELECT sha256, usb_registration_id, workstation_id FROM inspections WHERE inspection_id = @i AND revision = @r", ("i", id), ("r", s.Revision - 1));
            if (before.Count == 0) return ApiReply.Error(409, "PREVIOUS_REVISION_MISSING", "Revision " + (s.Revision - 1) + " must be uploaded first.");
            string prev = (string)before[0]["sha256"];
            // A correction comes from where the record was made: another USB's key cannot replace it (and so become its owner).
            if (!ws.IsAdmin && !((usb != null && usb.RegistrationId == before[0]["usb_registration_id"] as string) || before[0]["workstation_id"]?.ToString() == ws.Id.ToString("D")))
                return ApiReply.Error(403, "NOT_YOUR_RECORD", "This record was made on a different USB. A correction must come from the same USB.");
            if (prev != doc.SupersedesSha256) return ApiReply.Error(409, "SUPERSEDES_MISMATCH", "This correction does not follow the stored revision " + (s.Revision - 1) + ".");
        }

        RecordTime.TryParse(doc.StartedAt, out DateTime started);
        RecordTime.TryParse(doc.CompletedAt, out DateTime completed);
        var settings = await PlatformSettings.AllAsync(conn, tx);
        string tz = settings.GetValueOrDefault(PlatformSettings.Timezone, "Asia/Kuala_Lumpur");

        Guid? laptopId = null;
        var identity = doc.Laptop.Identity;
        if (identity.IsVerified)
        {
            laptopId = (Guid)await Sql.ScalarAsync(conn, tx,
                @"INSERT INTO laptops (laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at)
                  VALUES (@id, @k, @m, @mf, @mo, @sn, @t, @t)
                  ON CONFLICT (identity_key) DO UPDATE SET
                      first_seen_at = LEAST(laptops.first_seen_at, EXCLUDED.first_seen_at),
                      last_seen_at = GREATEST(laptops.last_seen_at, EXCLUDED.last_seen_at),
                      manufacturer = CASE WHEN EXCLUDED.last_seen_at >= laptops.last_seen_at AND EXCLUDED.manufacturer <> '' THEN EXCLUDED.manufacturer ELSE laptops.manufacturer END,
                      model = CASE WHEN EXCLUDED.last_seen_at >= laptops.last_seen_at AND EXCLUDED.model <> '' THEN EXCLUDED.model ELSE laptops.model END
                  RETURNING laptop_id",
                ("id", Guid.NewGuid()), ("k", identity.Key), ("m", identity.Method), ("mf", doc.Laptop.Manufacturer ?? ""), ("mo", doc.Laptop.Model ?? ""),
                ("sn", doc.Laptop.SerialNumber ?? ""), ("t", completed));
        }

        await Sql.ExecAsync(conn, tx, "UPDATE inspections SET is_latest = false WHERE inspection_id = @i AND is_latest", ("i", id));
        string receiptId = "rcpt_" + Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        await Sql.ExecAsync(conn, tx,
            @"INSERT INTO inspections (inspection_id, revision, sha256, receipt_id, mode, outcome, department, operator_name, operator_employee_id,
                  department_mismatch, usb_registration_id, usb_generation, workstation_id, laptop_id, identity_method, manufacturer, model, serial_number,
                  started_at, completed_at, local_date, clock_suspect, tool_version, test_definitions_version, itms_request_id, record_json, record, received_at,
                  performer_department, department_override, work_category, operator_employee_ref,
                  department_code, test_definitions_sha256, mismatch_reason, config_version, qc_authorized)
              VALUES (@i, @r, @sha, @rc, @mode, @out, @dep, @op, @emp, @mm, @usb, @gen, @ws, @lap, @im, @mf, @mo, @sn,
                  @st, @ct, (@ct AT TIME ZONE @tz)::date, @cs, @tv, @tdv, @rid, @json, @json::jsonb, @now, @pd, @ov, @wc, @eref,
                  @dcode, @tdsha, @mreason, @cfgv, @qcauth)",
            ("i", id), ("r", s.Revision), ("sha", s.Sha256), ("rc", receiptId), ("mode", doc.Mode), ("out", doc.Outcome),
            ("dep", doc.Operator.Department ?? ""), ("op", doc.Operator.Name ?? ""), ("emp", doc.Operator.EmployeeId ?? ""), ("mm", doc.Operator.DepartmentMismatch),
            ("usb", usbId), ("gen", (object)usbGeneration), ("ws", ws.Id), ("lap", (object)laptopId), ("im", identity.Method),
            ("mf", doc.Laptop.Manufacturer ?? ""), ("mo", doc.Laptop.Model ?? ""), ("sn", doc.Laptop.SerialNumber ?? ""),
            ("st", started), ("ct", completed), ("tz", tz), ("cs", completed > now.AddHours(24)),
            ("tv", doc.ToolVersion ?? ""), ("tdv", doc.TestDefinitionsVersion), ("rid", Guid.Parse(doc.ItmsRequestId)), ("json", s.RecordJson), ("now", now),
            ("pd", doc.Operator.ExpectedDepartment ?? ""), ("ov", doc.Operator.MismatchOverride),
            ("wc", doc.Operator.WorkCategory ?? (doc.Mode == InspectionMode.Checklist ? WorkCategory.Departmental : "")), ("eref", doc.Operator.EmployeeRef ?? ""),
            ("dcode", doc.Operator.DepartmentCode ?? ""), ("tdsha", doc.TestDefinitionsSha256 ?? ""), ("mreason", doc.Operator.MismatchReason ?? ""),
            ("cfgv", doc.ConfigVersion.HasValue ? (object)doc.ConfigVersion.Value : DBNull.Value),
            // Fixed now and never judged again: was the named employee a QC approver when this Departmental QC decision arrived?
            ("qcauth", doc.Mode == InspectionMode.SoftwareQc && doc.Operator.WorkCategory != WorkCategory.General
                ? await LaptopWork.IsQcApproverAsync(conn, tx, doc.Operator.EmployeeRef) : DBNull.Value));

        foreach (var t in doc.Tests)
            await Sql.ExecAsync(conn, tx, "INSERT INTO inspection_tests (inspection_id, revision, test_id, name, status, mandatory) VALUES (@i, @r, @t, @n, @s, @m)",
                ("i", id), ("r", s.Revision), ("t", t.TestId), ("n", t.Name ?? ""), ("s", t.Status), ("m", t.Mandatory));

        await Sql.ExecAsync(conn, tx,
            "INSERT INTO inspection_events (inspection_id, revision, type, occurred_at, actor, reference) VALUES (@i, @r, @t, @at, 'server', @ref)",
            ("i", id), ("r", s.Revision), ("t", DeliveryEventType.BackupVerified), ("at", now), ("ref", receiptId));

        // Queue for ITMS. Only a first revision of an automatically relayed mode is queued; a correction
        // would create a second ITMS request, so it waits until somebody asks for it.
        string autoModes = settings.GetValueOrDefault(PlatformSettings.RelayAutoModes, InspectionMode.Hardware);
        bool auto = PlatformSettings.IsTrue(settings, PlatformSettings.RelayAuto) && s.Revision == 1 &&
                    autoModes.Split(',').Select(m => m.Trim()).Contains(doc.Mode, StringComparer.OrdinalIgnoreCase);
        await Sql.ExecAsync(conn, tx, "INSERT INTO itms_outbox (inspection_id, revision, request_id, state) VALUES (@i, @r, @rid, @s)",
            ("i", id), ("r", s.Revision), ("rid", Guid.Parse(doc.ItmsRequestId)), ("s", auto ? "PENDING" : "HELD"));

        if (usb != null) await Sql.ExecAsync(conn, tx, "UPDATE usb_devices SET last_sync_at = now(), last_seen_at = now() WHERE registration_id = @r", ("r", usb.RegistrationId));
        await tx.CommitAsync();
        return new ApiReply(201, Receipt(receiptId, s, now, false));
    }

    /// <summary>Appends events that happened on the USB (saved, QR shown, JSON exported, local copy cleaned).</summary>
    public static async Task<ApiReply> AddClientEventsAsync(NpgsqlConnection conn, string inspectionId, int revision, Dictionary<string, object> body)
    {
        if (!InspectionId.TryParse(inspectionId, out var iid)) return ApiReply.Error(400, "INVALID_ID", "Not an inspection id.");
        Guid id = Guid.Parse(iid.ToString());
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM inspections WHERE inspection_id = @i AND revision = @r", ("i", id), ("r", revision)) == null)
            return ApiReply.Error(404, "NOT_FOUND", "That inspection revision is not stored on the server.");
        var events = body == null ? null : CanonicalJson.Arr(body, "events");
        if (events == null || events.Count > 200) return ApiReply.Error(400, "INVALID_EVENTS", "Send between 0 and 200 events.");
        long added = 0;
        foreach (var o in events)
        {
            if (o is not Dictionary<string, object> e) return ApiReply.Error(400, "INVALID_EVENTS", "An event must be an object.");
            string type = e.GetValueOrDefault("type") as string;
            if (!ClientEventTypes.Contains(type)) return ApiReply.Error(400, "INVALID_EVENTS", "Event type \"" + type + "\" cannot be reported by a client.");
            if (!RecordTime.TryParse(e.GetValueOrDefault("at") as string, out DateTime at)) return ApiReply.Error(400, "INVALID_EVENTS", "An event has no valid time.");
            string Clip(string k, int max) { string v = e.GetValueOrDefault(k) as string; return v == null ? null : v.Length > max ? v.Substring(0, max) : v; }
            added += await Sql.ExecAsync(conn, null,
                @"INSERT INTO inspection_events (inspection_id, revision, type, occurred_at, actor, reference, detail) VALUES (@i, @r, @t, @at, @a, @ref, @d)
                  ON CONFLICT (inspection_id, revision, type, occurred_at, actor)
                      WHERE type IN ('SAVED_ON_USB', 'QR_GENERATED', 'JSON_EXPORTED', 'LOCAL_COPY_CLEANED') DO NOTHING",
                ("i", id), ("r", revision), ("t", type), ("at", at), ("a", Clip("actor", 120) ?? ""), ("ref", Clip("reference", 200)), ("d", Clip("detail", 500)));
        }
        return ApiReply.Ok(new Dictionary<string, object> { ["added"] = added });
    }

    /// <summary>Rebuilds the delivery ledger of one revision from the stored events and returns its derived status.</summary>
    public static async Task<Dictionary<string, object>> RevisionStatusAsync(NpgsqlConnection conn, Guid id, Dictionary<string, object> row)
    {
        int revision = (int)(long)row["revision"];
        var events = await Sql.RowsAsync(conn, null,
            "SELECT type, occurred_at AS at, actor, reference, item_id, path, detail FROM inspection_events WHERE inspection_id = @i AND revision = @r ORDER BY event_id",
            ("i", id), ("r", revision));
        var outbox = await Sql.RowsAsync(conn, null,
            "SELECT state, request_id, request_no, item_id, item_status, path, attempts, last_error, last_attempt_at, requested_by FROM itms_outbox WHERE inspection_id = @i AND revision = @r",
            ("i", id), ("r", revision));
        var st = DeliveryStatusFrom(events);
        var o = outbox.Count == 1 ? outbox[0] : null;
        return new Dictionary<string, object>
        {
            ["revision"] = (long)revision, ["sha256"] = row["sha256"], ["receipt_id"] = row["receipt_id"], ["stored_at"] = row["received_at"],
            ["is_latest"] = row["is_latest"], ["outcome"] = row["outcome"],
            ["saved_on_usb"] = st.SavedOnUsb, ["backup"] = st.Backup,
            ["itms"] = new Dictionary<string, object>
            {
                // The outbox is the working state of the relay; the events are its proof. Report the proved state.
                ["state"] = st.Itms, ["queue_state"] = o?["state"], ["request_id"] = o?["request_id"], ["request_no"] = st.ItmsRequestNo,
                ["item_id"] = st.ItmsItemId, ["item_status"] = o?["item_status"], ["path"] = st.ItmsPathUsed,
                ["attempts"] = o?["attempts"] ?? 0L, ["last_error"] = st.ItmsSystemAccepted ? null : o?["last_error"], ["last_attempt_at"] = o?["last_attempt_at"],
                ["system_accepted"] = st.ItmsSystemAccepted, ["reviewer_decided"] = st.ItmsReviewerDecided,
            },
            ["qr_generated"] = (long)st.QrGeneratedCount, ["json_exported"] = (long)st.JsonExportedCount, ["local_copy_cleaned"] = st.LocalCopyCleaned,
            ["events"] = events.Cast<object>().ToList(),
        };
    }

    /// <summary>Derives a status from stored event rows with the same rules the client uses.</summary>
    public static DeliveryStatus DeliveryStatusFrom(List<Dictionary<string, object>> events)
    {
        var map = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schema"] = DeliveryLedger.Schema, ["inspection_id"] = Guid.NewGuid().ToString("D"), ["revision"] = 1L,
            ["record_sha256"] = new string('0', 64), ["itms_request_id"] = "",
            ["events"] = events.Select(e => (object)e.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)).ToList(),
        };
        return DeliveryLedger.FromJson(CanonicalJson.Write(map)).Status();
    }

    public static async Task<ApiReply> StatusAsync(NpgsqlConnection conn, string inspectionId)
    {
        if (!InspectionId.TryParse(inspectionId, out var iid)) return ApiReply.Error(400, "INVALID_ID", "Not an inspection id.");
        Guid id = Guid.Parse(iid.ToString());
        var rows = await Sql.RowsAsync(conn, null, "SELECT revision, sha256, receipt_id, received_at, is_latest, outcome FROM inspections WHERE inspection_id = @i ORDER BY revision", ("i", id));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "That inspection is not stored on the server.");
        var revisions = new List<object>();
        foreach (var row in rows) revisions.Add(await RevisionStatusAsync(conn, id, row));
        return ApiReply.Ok(new Dictionary<string, object> { ["inspection_id"] = iid.ToString(), ["revisions"] = revisions });
    }

    /// <summary>Status of many inspections in one call (the USB asks this while syncing). Unknown ids are listed, not errors.</summary>
    public static async Task<ApiReply> StatusManyAsync(NpgsqlConnection conn, Dictionary<string, object> body)
    {
        var ids = body == null ? null : CanonicalJson.Arr(body, "inspection_ids");
        if (ids == null || ids.Count > 500) return ApiReply.Error(400, "INVALID_REQUEST", "Send between 0 and 500 inspection ids.");
        var found = new List<object>(); var unknown = new List<object>();
        foreach (var o in ids)
        {
            var reply = await StatusAsync(conn, o as string);
            if (reply.Status == 200) found.Add(reply.Body); else unknown.Add(o as string ?? "");
        }
        return ApiReply.Ok(new Dictionary<string, object> { ["inspections"] = found, ["unknown"] = unknown });
    }

    /// <summary>
    /// Returns a stored record as a sealed envelope, for recovery. A USB may read only records made on its own
    /// registration; an admin workstation may read any.
    /// </summary>
    public static async Task<ApiReply> RecordAsync(NpgsqlConnection conn, WorkstationIdentity ws, string inspectionId, int revision)
    {
        if (!InspectionId.TryParse(inspectionId, out var iid)) return ApiReply.Error(400, "INVALID_ID", "Not an inspection id.");
        var rows = await Sql.RowsAsync(conn, null, "SELECT sha256, record_json, usb_registration_id, workstation_id FROM inspections WHERE inspection_id = @i AND revision = @r",
            ("i", Guid.Parse(iid.ToString())), ("r", revision));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "That inspection revision is not stored on the server.");
        if (!ws.IsAdmin)
        {
            var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
            bool own = (usb != null && usb.RegistrationId == rows[0]["usb_registration_id"] as string) || (rows[0]["workstation_id"] as string) == ws.Id.ToString("D");
            if (!own) return ApiReply.Error(403, "NOT_YOUR_RECORD", "This record was made on a different USB.");
        }
        var record = (Dictionary<string, object>)CanonicalJson.Parse((string)rows[0]["record_json"]);
        return ApiReply.Ok(new Dictionary<string, object> { ["format"] = SealedInspection.EnvelopeFormat, ["sha256"] = rows[0]["sha256"], ["record"] = record });
    }

    /// <summary>
    /// Null when the caller may act on this inspection (an admin key, or the USB / workstation that uploaded it);
    /// otherwise the refusal. Unknown inspections are left to the operation itself (404).
    /// </summary>
    public static async Task<ApiReply> OwnershipRefusalAsync(NpgsqlConnection conn, WorkstationIdentity ws, string inspectionId)
    {
        if (ws.IsAdmin || !InspectionId.TryParse(inspectionId, out var iid)) return null;
        var rows = await Sql.RowsAsync(conn, null, "SELECT usb_registration_id, workstation_id FROM inspections WHERE inspection_id = @i ORDER BY revision DESC LIMIT 1",
            ("i", Guid.Parse(iid.ToString())));
        if (rows.Count == 0) return null;
        var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
        bool own = (usb != null && usb.RegistrationId == rows[0]["usb_registration_id"] as string) || (rows[0]["workstation_id"]?.ToString()) == ws.Id.ToString("D");
        return own ? null : ApiReply.Error(403, "NOT_YOUR_RECORD", "This record was made on a different USB.");
    }

    /// <summary>Everything the server holds for the calling USB, so a formatted USB can see what is safe and what to restore.</summary>
    public static async Task<ApiReply> ManifestAsync(NpgsqlConnection conn, WorkstationIdentity ws, int limit)
    {
        var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT inspection_id, revision, sha256, receipt_id, completed_at, usb_generation AS generation, mode, outcome, manufacturer, model, serial_number, operator_name
              FROM inspections WHERE usb_registration_id = @u ORDER BY completed_at DESC, revision DESC LIMIT @l",
            ("u", usb.RegistrationId), ("l", limit));
        long total = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM inspections WHERE usb_registration_id = @u", ("u", usb.RegistrationId));
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = usb.RegistrationId, ["generation"] = (long)usb.Generation, ["total"] = total, ["records"] = rows.Cast<object>().ToList() });
    }

    /// <summary>Somebody pressed "Send to ITMS": move a held or failed entry back into the relay queue.</summary>
    public static async Task<ApiReply> RequestItmsAsync(NpgsqlConnection conn, string inspectionId, string requestedBy)
    {
        if (!InspectionId.TryParse(inspectionId, out var iid)) return ApiReply.Error(400, "INVALID_ID", "Not an inspection id.");
        Guid id = Guid.Parse(iid.ToString());
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT o.revision, o.state FROM itms_outbox o JOIN inspections i USING (inspection_id, revision)
              WHERE o.inspection_id = @i AND i.is_latest", ("i", id));
        if (rows.Count == 0) return ApiReply.Error(404, "NOT_FOUND", "That inspection is not stored on the server. Sync it first.");
        string state = (string)rows[0]["state"];
        bool requeued = state is "HELD" or "FAILED" or "UNCONFIRMED" or "GAVE_UP";   // a cancelled item stays cancelled: an administrator decided that
        if (requeued)
            await Sql.ExecAsync(conn, null,
                @"UPDATE itms_outbox SET state = CASE WHEN state = 'UNCONFIRMED' THEN state ELSE 'PENDING' END, path = 'RELAY_ON_REQUEST', attempts = CASE WHEN state = 'GAVE_UP' THEN 0 ELSE attempts END,
                         requested_by = @b, next_attempt_at = now(), updated_at = now() WHERE inspection_id = @i AND revision = @r",
                ("b", requestedBy ?? ""), ("i", id), ("r", (int)(long)rows[0]["revision"]));
        var settings = await PlatformSettings.AllAsync(conn);
        return new ApiReply(202, new Dictionary<string, object>
        {
            ["inspection_id"] = iid.ToString(), ["revision"] = rows[0]["revision"], ["queued"] = requeued, ["previous_state"] = state,
            ["relay_enabled"] = PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled),
        });
    }
}
