using System.Security.Cryptography;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>Versioned remote configuration with targeting: ALL, then a department, then one USB (later wins).</summary>
public static class RemoteConfigStore
{
    public static readonly string[] Scopes = { "ALL", "DEPARTMENT", "USB" };

    public static async Task<ApiReply> PublishAsync(NpgsqlConnection conn, string scope, string target, IDictionary<string, object> raw, string note, string by)
    {
        scope = (scope ?? "").Trim().ToUpperInvariant();
        target = (target ?? "").Trim();
        if (Array.IndexOf(Scopes, scope) < 0) return ApiReply.Error(400, "INVALID_SCOPE", "Scope must be ALL, DEPARTMENT or USB.");
        if (scope == "ALL") target = "";
        else if (target.Length == 0) return ApiReply.Error(400, "INVALID_TARGET", "Name the department or USB this applies to.");
        if (scope == "USB")
        {
            if (!UsbRegistrationId.TryParse(target, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
            target = id.ToString();
            if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM usb_devices WHERE registration_id = @r", ("r", target)) == null)
                return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        }
        var errors = new List<string>();
        var clean = RemoteSettings.Validate(raw, errors);
        if (clean == null) return ApiReply.Error(400, "INVALID_SETTINGS", string.Join(" ", errors));
        // The new layer must still give a consistent result on top of what applies to everything.
        var all = scope == "ALL" ? null : await LatestLayerAsync(conn, "ALL", "");
        RemoteSettings.Merge(new[] { all?.Settings, clean }, errors);
        if (errors.Count > 0) return ApiReply.Error(400, "INVALID_SETTINGS", string.Join(" ", errors));

        string json = CanonicalJson.Write(new Dictionary<string, object>(clean, StringComparer.Ordinal));
        await using var tx = await conn.BeginTransactionAsync();
        long version = (long)await Sql.ScalarAsync(conn, tx,
            "INSERT INTO remote_configs (scope, target, settings_json, sha256, note, published_by) VALUES (@s, @t, @j, @h, @n, @b) RETURNING version",
            ("s", scope), ("t", target), ("j", json), ("h", CanonicalJson.Sha256Hex(clean)), ("n", (note ?? "").Trim()), ("b", by));
        await ServerAudit.WriteAsync(conn, tx, by, by, "REMOTE_CONFIG_PUBLISHED", scope + (target == "" ? "" : ":" + target), "", json, "version " + version, null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["version"] = version, ["scope"] = scope, ["target"] = target, ["settings"] = clean });
    }

    public static async Task<ApiReply> DeactivateAsync(NpgsqlConnection conn, long version, string by)
    {
        int n = await Sql.ExecAsync(conn, null, "UPDATE remote_configs SET active = false WHERE version = @v AND active", ("v", version));
        if (n == 0) return ApiReply.Error(404, "CONFIG_NOT_FOUND", "No active configuration with that version.");
        await ServerAudit.WriteAsync(conn, null, by, by, "REMOTE_CONFIG_DEACTIVATED", "version " + version, "active", "inactive", "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["version"] = version, ["active"] = false });
    }

    private sealed record Layer(long Version, Dictionary<string, object> Settings);

    private static async Task<Layer> LatestLayerAsync(NpgsqlConnection conn, string scope, string target)
    {
        var rows = await Sql.RowsAsync(conn, null,
            "SELECT version, settings_json FROM remote_configs WHERE active AND scope = @s AND lower(target) = lower(@t) ORDER BY version DESC LIMIT 1",
            ("s", scope), ("t", target ?? ""));
        if (rows.Count == 0) return null;
        return new Layer((long)rows[0]["version"], LenientJson.ParseObject((string)rows[0]["settings_json"]));
    }

    /// <summary>What a USB should run with now. Version is the newest layer used (0 = defaults only).</summary>
    public static async Task<EffectiveConfig> EffectiveAsync(NpgsqlConnection conn, string registrationId, string department)
    {
        var layers = new List<Layer>
        {
            await LatestLayerAsync(conn, "ALL", ""),
            string.IsNullOrWhiteSpace(department) ? null : await LatestLayerAsync(conn, "DEPARTMENT", department),
            await LatestLayerAsync(conn, "USB", registrationId),
        }.Where(l => l != null).ToList();
        var settings = RemoteSettings.Merge(layers.Select(l => (IDictionary<string, object>)l.Settings));
        return new EffectiveConfig
        {
            Version = layers.Count == 0 ? 0 : layers.Max(l => l.Version), Settings = settings,
            Sha256 = EffectiveConfig.HashOf(settings), Layers = layers.Select(l => l.Version).ToList(),
            ExplicitKeys = new HashSet<string>(layers.SelectMany(l => l.Settings.Keys), StringComparer.Ordinal),
        };
    }

    public static Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn, int limit = 200) =>
        Sql.RowsAsync(conn, null, "SELECT version, scope, target, settings_json, sha256, note, active, published_by, published_at FROM remote_configs ORDER BY version DESC LIMIT @l", ("l", limit));
}

/// <summary>Desktop releases. The Hub stores the file and computes its SHA-256; a USB installs only a file that matches.</summary>
public static class AppReleases
{
    public static string StoreDir(IConfiguration config) =>
        config["Hub:ReleaseStore"] is { Length: > 0 } d ? d : Path.Combine(AppContext.BaseDirectory, "data", "releases");

    public static async Task<ApiReply> PublishAsync(NpgsqlConnection conn, string storeDir, string sourcePath, string version, string channel, string notes, string by)
    {
        if (!AppUpdater.TryParse(version, out var v) || v.ToString(3) != version) return ApiReply.Error(400, "INVALID_VERSION", "Version must be like 1.7.0.");
        channel = string.IsNullOrWhiteSpace(channel) ? "stable" : channel.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(channel, "^[a-z]{1,20}$")) return ApiReply.Error(400, "INVALID_CHANNEL", "Channel is lower-case letters only.");
        if (!File.Exists(sourcePath)) return ApiReply.Error(400, "FILE_NOT_FOUND", "The release file does not exist.");
        if (!string.Equals(Path.GetExtension(sourcePath), ".exe", StringComparison.OrdinalIgnoreCase)) return ApiReply.Error(400, "INVALID_FILE", "A desktop release is an .exe file.");
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM app_releases WHERE version = @v", ("v", version)) != null)
            return ApiReply.Error(409, "VERSION_EXISTS", "That version is already published. Publish a new version number instead.");

        // The digital signature decides what may be offered. The stable channel (what every USB is offered) takes only a
        // program signed by the organisation's certificate; an unsigned build can go to a trial channel and is shown as such.
        var sig = BBTech.Core.Security.Authenticode.Inspect(await File.ReadAllBytesAsync(sourcePath));
        string expected = await PublisherAsync(conn);
        if (sig.Signed && !sig.Valid) return ApiReply.Error(422, "SIGNATURE_INVALID", "The file's digital signature does not hold: " + sig.Problem + " Nothing was published.");
        if (sig.Valid && expected.Length > 0 && !sig.IsBy(expected))
            return ApiReply.Error(422, "WRONG_PUBLISHER", "The file is signed by \"" + sig.Publisher + "\", not by \"" + expected + "\". Nothing was published.");
        if (channel == "stable")
        {
            if (!sig.Valid) return ApiReply.Error(422, "UNSIGNED_RELEASE", "The stable channel takes only a digitally signed program, and this file is not signed. Sign it first (docs/CODE-SIGNING.md), or publish it to the preview channel for a trial.");
            if (expected.Length == 0) return ApiReply.Error(422, "PUBLISHER_NOT_SET", "The Hub does not know BBTech's publisher name yet. Set it once: BBTech.Api set-release-publisher \"<name on the certificate>\".");
        }

        string dir = Path.Combine(storeDir, version);
        Directory.CreateDirectory(dir);
        string fileName = "BBTech.LaptopTool.exe", dest = Path.Combine(dir, fileName);
        File.Copy(sourcePath, dest, overwrite: true);
        string sha = AppUpdater.HashFile(dest);
        long size = new FileInfo(dest).Length;
        await Sql.ExecAsync(conn, null,
            "INSERT INTO app_releases (version, channel, file_name, sha256, size_bytes, notes, published_by, signed, publisher, signature_time) VALUES (@v, @c, @f, @h, @s, @n, @b, @g, @p, @t)",
            ("v", version), ("c", channel), ("f", fileName), ("h", sha), ("s", size), ("n", notes ?? ""), ("b", by), ("g", sig.Valid), ("p", sig.Valid ? sig.Publisher : ""), ("t", sig.Valid ? sig.TimestampUtc : null));
        await ServerAudit.WriteAsync(conn, null, by, by, "APP_RELEASE_PUBLISHED", version, "", sha, channel + ", " + size + " bytes, " + (sig.Valid ? "signed by " + sig.Publisher : "UNSIGNED"), null);
        return ApiReply.Ok(new Dictionary<string, object> { ["version"] = version, ["channel"] = channel, ["sha256"] = sha, ["size_bytes"] = size, ["signed"] = sig.Valid, ["publisher"] = sig.Valid ? sig.Publisher : "" });
    }

    /// <summary>The publisher name every stable release must be signed by. Empty until the certificate exists.</summary>
    public static async Task<string> PublisherAsync(NpgsqlConnection conn) =>
        ((string)await Sql.ScalarAsync(conn, null, "SELECT value FROM platform_settings WHERE key = 'release.publisher'") ?? "").Trim();

    public static async Task<ApiReply> SetPublisherAsync(NpgsqlConnection conn, string name, string by)
    {
        name = (name ?? "").Trim();
        if (name.Length < 2 || name.Length > 200) return ApiReply.Error(400, "INVALID_PUBLISHER", "Give the organisation name exactly as it is on the certificate.");
        string old = await PublisherAsync(conn);
        await Sql.ExecAsync(conn, null, "INSERT INTO platform_settings (key, value, updated_by) VALUES ('release.publisher', @v, @b) ON CONFLICT (key) DO UPDATE SET value = @v, updated_by = @b, updated_at = now()", ("v", name), ("b", by));
        await ServerAudit.WriteAsync(conn, null, by, by, "RELEASE_PUBLISHER_SET", "release.publisher", old, name, "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["publisher"] = name });
    }

    public static async Task<ApiReply> SetStatusAsync(NpgsqlConnection conn, string version, string status, string reason, string by)
    {
        status = (status ?? "").ToUpperInvariant();
        if (status is not ("ACTIVE" or "WITHDRAWN")) return ApiReply.Error(400, "INVALID_STATUS", "Status is ACTIVE or WITHDRAWN.");
        if (status == "WITHDRAWN" && string.IsNullOrWhiteSpace(reason)) return ApiReply.Error(400, "REASON_REQUIRED", "Say why the release is withdrawn.");
        var old = (string)await Sql.ScalarAsync(conn, null, "SELECT status FROM app_releases WHERE version = @v", ("v", version));
        if (old == null) return ApiReply.Error(404, "RELEASE_NOT_FOUND", "No release with that version.");
        await Sql.ExecAsync(conn, null, "UPDATE app_releases SET status = @s, status_reason = @r WHERE version = @v", ("s", status), ("r", reason ?? ""), ("v", version));
        await ServerAudit.WriteAsync(conn, null, by, by, "APP_RELEASE_" + status, version, old, status, reason ?? "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["version"] = version, ["status"] = status });
    }

    /// <summary>
    /// The release a USB on <paramref name="current"/> should run: the highest ACTIVE version in the channel.
    /// If the current version was withdrawn, the answer may be lower (a rollback).
    /// </summary>
    public static async Task<ApiReply> LatestAsync(NpgsqlConnection conn, string channel, string current)
    {
        channel = string.IsNullOrWhiteSpace(channel) ? "stable" : channel.Trim().ToLowerInvariant();
        var rows = await Sql.RowsAsync(conn, null, "SELECT version, channel, sha256, size_bytes, notes, published_at, status, signed, publisher FROM app_releases WHERE channel = @c", ("c", channel));
        bool currentWithdrawn = rows.Any(r => (string)r["version"] == current && (string)r["status"] == "WITHDRAWN");
        var best = rows.Where(r => (string)r["status"] == "ACTIVE")
                       .OrderByDescending(r => AppUpdater.TryParse((string)r["version"], out var v) ? v : new Version(0, 0, 0)).FirstOrDefault();
        var body = new Dictionary<string, object> { ["channel"] = channel, ["current"] = current ?? "", ["current_withdrawn"] = currentWithdrawn };
        if (best == null) { body["release"] = null; body["action"] = "NONE"; return ApiReply.Ok(body); }
        body["release"] = new Dictionary<string, object>
        {
            ["version"] = best["version"], ["sha256"] = best["sha256"], ["size_bytes"] = best["size_bytes"], ["signed"] = best["signed"], ["publisher"] = best["publisher"],
            ["notes"] = best["notes"], ["published_at"] = best["published_at"],
        };
        string bv = (string)best["version"];
        body["action"] = AppUpdater.IsNewer(bv, current) ? "UPDATE" : currentWithdrawn && bv != current ? "ROLLBACK" : "NONE";
        return ApiReply.Ok(body);
    }

    public static async Task<(string Path, long Size)?> FileAsync(NpgsqlConnection conn, string storeDir, string version)
    {
        var rows = await Sql.RowsAsync(conn, null, "SELECT file_name, sha256, size_bytes FROM app_releases WHERE version = @v AND status = 'ACTIVE'", ("v", version));
        if (rows.Count == 0 || !AppUpdater.TryParse(version, out var v) || v.ToString(3) != version) return null;
        string path = Path.Combine(storeDir, version, (string)rows[0]["file_name"]);
        if (!File.Exists(path) || AppUpdater.HashFile(path) != (string)rows[0]["sha256"]) return null; // a changed file is never served
        return (path, (long)rows[0]["size_bytes"]);
    }

    public static Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn) =>
        Sql.RowsAsync(conn, null, "SELECT version, channel, sha256, size_bytes, notes, status, status_reason, published_by, published_at, signed, publisher FROM app_releases ORDER BY published_at DESC");
}

/// <summary>Things a USB reports about itself: formatting, recovery, cleanup, updates, configuration.</summary>
public static class UsbClientEvents
{
    public static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "FORMAT_PREPARED", "RECOVERED", "RECORDS_RESTORED", "CLEANUP", "INSTALLED",
        "UPDATE_STAGED", "UPDATE_INSTALLED", "UPDATE_REJECTED", "UPDATE_ROLLED_BACK", "CONFIG_APPLIED",
        "CONFIG_REJECTED", "DIRECTORY_APPLIED", "DIRECTORY_REJECTED", "TEST_DEFINITIONS_APPLIED", "TEST_DEFINITIONS_REJECTED", "WIFI_APPLIED", "TECHNICIAN_UNLOCKED", "USB_STORAGE_LOW", "ADMIN_PIN_SET", "ADMIN_PIN_CHANGED", "ADMIN_PIN_FAILED", "ADMIN_PIN_LOCKED",
        "ADMIN_PIN_RESET", "STORAGE_LOW", "OFFLINE_EXPIRED",
    };

    public static async Task<ApiReply> RecordAsync(NpgsqlConnection conn, WorkstationIdentity ws, Dictionary<string, object> body)
    {
        var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
        if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.");
        string type = body?.GetValueOrDefault("type") as string ?? "";
        if (!Types.Contains(type)) return ApiReply.Error(400, "INVALID_EVENT", "Unknown USB event type.");
        if ((long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_events WHERE registration_id = @r AND actor = 'usb' AND occurred_at > now() - interval '1 hour'", ("r", usb.RegistrationId)) >= 1000)
            return ApiReply.Error(429, "TOO_MANY_EVENTS", "This USB reported too many events in the last hour.");
        string detail = body.GetValueOrDefault("detail") as string ?? "";
        if (detail.Length > 1000) detail = detail.Substring(0, 1000);
        await Sql.ExecAsync(conn, null, "INSERT INTO usb_events (registration_id, generation, type, actor, detail) VALUES (@r, @g, @t, 'usb', @d)",
            ("r", usb.RegistrationId), ("g", usb.Generation), ("t", type), ("d", detail));
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = usb.RegistrationId, ["type"] = type });
    }
}

/// <summary>Read-only queries behind the Hub's monitoring and analytics pages. All figures come from stored rows.</summary>
public static class HubQueries
{
    private const string InPeriod =
        "i.is_latest AND i.completed_at >= (@from::timestamp AT TIME ZONE @tz) AND i.completed_at < (@to::timestamp AT TIME ZONE @tz)";

    private static (string, object)[] P(ReportPeriod p, string tz, params (string, object)[] more) =>
        new (string, object)[] { ("from", p.From.ToDateTime(TimeOnly.MinValue)), ("to", p.ToExclusive.ToDateTime(TimeOnly.MinValue)), ("tz", tz) }.Concat(more).ToArray();

    /// <summary>Per test: how many latest inspections in the period recorded each status.</summary>
    public static Task<List<Dictionary<string, object>>> TestOutcomesAsync(NpgsqlConnection conn, ReportPeriod p, string tz, string mode) =>
        Sql.RowsAsync(conn, null, $@"
            SELECT t.test_id, max(t.name) AS name, count(*) AS recorded,
                   count(*) FILTER (WHERE upper(t.status) IN ('PASS', 'PASSED')) AS passed,
                   count(*) FILTER (WHERE upper(t.status) IN ('FAIL', 'FAILED')) AS failed,
                   count(*) FILTER (WHERE upper(t.status) = 'WARNING') AS warning,
                   count(*) FILTER (WHERE upper(t.status) IN ('NOT TESTED', 'NOT_TESTED', 'SKIPPED', 'NOT_RUN')) AS not_tested,
                   count(*) FILTER (WHERE upper(t.status) NOT IN ('PASS', 'PASSED', 'FAIL', 'FAILED', 'WARNING', 'NOT TESTED', 'NOT_TESTED', 'SKIPPED', 'NOT_RUN')) AS other
            FROM inspections i JOIN inspection_tests t ON t.inspection_id = i.inspection_id AND t.revision = i.revision
            WHERE {InPeriod} AND i.mode = @mode
            GROUP BY t.test_id ORDER BY count(*) FILTER (WHERE upper(t.status) IN ('FAIL', 'FAILED')) DESC, t.test_id", P(p, tz, ("mode", mode)));

    /// <summary>Grouped totals; unique laptops are distinct per group and are not additive across groups.</summary>
    public static Task<List<Dictionary<string, object>>> GroupedAsync(NpgsqlConnection conn, ReportPeriod p, string tz, string by)
    {
        string col = by switch
        {
            "department" => "nullif(i.department, '')",
            "operator" => "nullif(i.operator_name, '')",
            "model" => "nullif(trim(i.manufacturer || ' ' || i.model), '')",
            "usb" => "i.usb_registration_id",
            "work" => "CASE i.work_category WHEN 'GENERAL' THEN 'General Testing' WHEN 'DEPARTMENTAL' THEN 'Departmental Work' ELSE NULL END",
            "performer_department" => "nullif(i.performer_department, '')",
            _ => throw new ArgumentException("Unknown grouping."),
        };
        return Sql.RowsAsync(conn, null, $@"
            SELECT coalesce({col}, '(not recorded)') AS name, count(*) AS inspections, count(DISTINCT i.laptop_id) AS unique_laptops,
                   count(*) FILTER (WHERE i.mode = 'HARDWARE') AS hardware, count(*) FILTER (WHERE i.mode = 'SOFTWARE_QC') AS software_qc,
                   count(*) FILTER (WHERE i.mode = 'CHECKLIST') AS checklist, count(*) - count(DISTINCT i.laptop_id) AS repeat_inspections,
                   count(*) FILTER (WHERE i.outcome = 'PASSED') AS passed, count(*) FILTER (WHERE i.outcome = 'FAILED') AS failed,
                   count(*) FILTER (WHERE i.outcome = 'INCOMPLETE') AS incomplete, count(*) FILTER (WHERE i.department_mismatch) AS department_mismatches
            FROM inspections i WHERE {InPeriod}
            GROUP BY 1 ORDER BY count(*) DESC, 1", P(p, tz));
    }

    public static Task<List<Dictionary<string, object>>> SyncLogAsync(NpgsqlConnection conn, string usb, int limit) =>
        Sql.RowsAsync(conn, null, @"
            SELECT registration_id, generation, at, app_version, config_version, local_records, pending_records, storage_free_bytes, storage_total_bytes
            FROM usb_sync_log WHERE (@u::text IS NULL OR registration_id = @u) ORDER BY at DESC, id DESC LIMIT @l", ("u", usb), ("l", limit));

    /// <summary>Backup receipts issued (the server stored a record and returned a receipt), per local day.</summary>
    public static Task<List<Dictionary<string, object>>> ReceiptsPerDayAsync(NpgsqlConnection conn, ReportPeriod p, string tz) =>
        Sql.RowsAsync(conn, null, @"
            SELECT ((received_at AT TIME ZONE @tz)::date)::text AS day, count(*) AS receipts, count(DISTINCT usb_registration_id) AS usbs
            FROM inspections
            WHERE received_at >= (@from::timestamp AT TIME ZONE @tz) AND received_at < (@to::timestamp AT TIME ZONE @tz)
            GROUP BY 1 ORDER BY 1 DESC", P(p, tz));

    public static Task<List<Dictionary<string, object>>> RecentReceiptsAsync(NpgsqlConnection conn, string usb, int limit) =>
        Sql.RowsAsync(conn, null, @"
            SELECT inspection_id, revision, receipt_id, sha256, usb_registration_id, mode, received_at, completed_at
            FROM inspections WHERE (@u::text IS NULL OR usb_registration_id = @u) ORDER BY received_at DESC LIMIT @l", ("u", usb), ("l", limit));

    public static async Task<Dictionary<string, object>> ItmsAsync(NpgsqlConnection conn, string state, int limit, int offset = 0)
    {
        var counts = await Sql.RowsAsync(conn, null, "SELECT state, count(*) AS n FROM itms_outbox GROUP BY state ORDER BY state");
        var rows = await Sql.RowsAsync(conn, null, @"
            SELECT o.inspection_id, o.revision, o.state, o.path, o.attempts, o.last_attempt_at, o.next_attempt_at, o.last_error, o.request_no, o.item_id,
                   i.usb_registration_id, i.serial_number, i.model, i.mode
            FROM itms_outbox o JOIN inspections i USING (inspection_id, revision)
            WHERE (@s::text IS NULL OR o.state = @s) ORDER BY o.updated_at DESC, o.inspection_id, o.revision LIMIT @l OFFSET @o", ("s", state), ("l", limit), ("o", offset));
        // The total for the pager comes from the counts per state already read (a count over the join cost 30 ms at volume).
        long total = counts.Where(c => state == null || (string)c["state"] == state).Sum(c => Convert.ToInt64(c["n"]));
        return new Dictionary<string, object> { ["counts"] = counts, ["rows"] = rows, ["total"] = total };
    }

    public static Task<List<Dictionary<string, object>>> UsbEventsAsync(NpgsqlConnection conn, string usb, IEnumerable<string> types, int limit) =>
        Sql.RowsAsync(conn, null, @"
            SELECT registration_id, generation, type, occurred_at, actor, detail FROM usb_events
            WHERE (@u::text IS NULL OR registration_id = @u) AND (@t::text[] IS NULL OR type = ANY(@t))
            ORDER BY occurred_at DESC, event_id DESC LIMIT @l", ("u", usb), ("t", types?.ToArray()), ("l", limit));

    public static async Task<Dictionary<string, object>> UsbAsync(NpgsqlConnection conn, string registrationId)
    {
        var rows = await Sql.RowsAsync(conn, null, @"
            SELECT u.*, (SELECT count(*) FROM inspections i WHERE i.usb_registration_id = u.registration_id AND i.is_latest) AS inspections,
                   (SELECT count(DISTINCT laptop_id) FROM inspections i WHERE i.usb_registration_id = u.registration_id AND i.is_latest) AS unique_laptops,
                   (SELECT max(received_at) FROM inspections i WHERE i.usb_registration_id = u.registration_id) AS last_backup_at,
                   (SELECT max(expires_at) FROM usb_enrollments e WHERE e.registration_id = u.registration_id AND e.used_at IS NULL AND e.expires_at > now()) AS open_code_expires
            FROM usb_devices u WHERE u.registration_id = @r", ("r", registrationId));
        if (rows.Count == 0) return null;
        var r = rows[0];
        r.Remove("workstation_id");
        return r;
    }

    public static Task<List<Dictionary<string, object>>> AuditAsync(NpgsqlConnection conn, string action, string actor, int limit, int offset = 0) =>
        Sql.RowsAsync(conn, null, @"
            SELECT occurred_at, actor_user_id, actor_name, action, target, details, source, count(*) OVER () AS total FROM audit_logs
            WHERE (@a::text IS NULL OR action ILIKE '%' || @a || '%') AND (@u::text IS NULL OR actor_user_id ILIKE '%' || @u || '%' OR actor_name ILIKE '%' || @u || '%')
            ORDER BY occurred_at DESC LIMIT @l OFFSET @o", ("a", action), ("u", actor), ("l", limit), ("o", offset));

    public static Task<List<Dictionary<string, object>>> UsersAsync(NpgsqlConnection conn) =>
        Sql.RowsAsync(conn, null, @"
            SELECT u.user_id, u.employee_number, u.name, u.role_code, u.active, (u.deleted_at IS NOT NULL) AS removed,
                   coalesce((SELECT string_agg(department_code, ', ' ORDER BY department_code) FROM user_departments d WHERE d.user_id = u.user_id), '') AS departments
            FROM users u ORDER BY u.deleted_at IS NOT NULL, u.name");
}
