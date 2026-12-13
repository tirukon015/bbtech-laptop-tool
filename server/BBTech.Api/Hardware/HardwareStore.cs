using BBTech.Api.Data;
using BBTech.Core.Models;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>Stores hardware snapshots and everything derived from them: changes, scan requests, returns and references.</summary>
public static class HardwareStore
{
    public const string Schema = "bbtech.hardware-snapshot/1";
    public const int MaxBytes = 2 * 1024 * 1024, MaxItems = 3000, MaxParts = 200, MaxPerHour = 600;
    public static readonly TimeSpan ScanLife = TimeSpan.FromDays(7), ScanRunLimit = TimeSpan.FromMinutes(30);

    private static string S(Dictionary<string, object> m, string k) => (m?.GetValueOrDefault(k) as string)?.Trim();
    private static string Cut(string v, int n) => string.IsNullOrEmpty(v) ? "" : v.Length <= n ? v : v.Substring(0, n);

    private static LaptopIdentityKey Identity(Dictionary<string, object> body, out Dictionary<string, object> laptop)
    {
        laptop = body?.GetValueOrDefault("laptop") as Dictionary<string, object>;
        return LaptopIdentityKey.From(S(laptop, "manufacturer"), S(laptop, "serial_number"), S(laptop, "system_uuid"), S(laptop, "board_serial"));
    }

    /// <summary>A suspended, lost or retired USB keeps its key, so every hardware route asks this first (inspections have the same rule).</summary>
    private static async Task<ApiReply> BlockedAsync(NpgsqlConnection conn, WorkstationIdentity ws)
    {
        var usb = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
        return usb == null || usb.Status == "ACTIVE" ? null : ApiReply.Error(403, "USB_NOT_ACTIVE", "USB " + usb.RegistrationId + " is " + usb.Status + ". Ask an administrator.");
    }

    /// <summary>Snapshots can never be deleted, so one that later code could not read must not be stored.</summary>
    private static bool Readable(TechnicalInventory inv) =>
        inv?.Items != null && inv.Items.Count is > 0 and <= MaxItems
        && inv.Items.All(i => i != null && !string.IsNullOrEmpty(i.Category) && i.Values != null && i.Values.All(v => v != null && !string.IsNullOrEmpty(v.Key)))
        && (inv.Collection == null || inv.Collection.All(c => c != null))
        && inv.Items.Count(i => TechnicalInventory.ReplaceableCategories.Contains(i.Category)) <= MaxParts;

    /// <summary>Stores one snapshot. Sending the same one again is harmless; the same id with other content is refused.</summary>
    public static async Task<ApiReply> SubmitAsync(NpgsqlConnection conn, WorkstationIdentity ws, Dictionary<string, object> b)
    {
        if (await BlockedAsync(conn, ws) is { } blocked) return blocked;
        if (!await AuthThrottle.AllowAsync(conn, "hardware-snapshot", ws.Id.ToString(), MaxPerHour, TimeSpan.FromHours(1))) return ApiReply.Error(429, "TOO_MANY_SNAPSHOTS", "Too many hardware snapshots in one hour. The rest will be accepted later.");
        if (b == null || S(b, "schema") != Schema) return ApiReply.Error(400, "UNSUPPORTED_SCHEMA", "Send a " + Schema + " object.");
        if (!Guid.TryParse(S(b, "snapshot_id"), out var id)) return ApiReply.Error(400, "INVALID_SNAPSHOT_ID", "snapshot_id must be a UUID.");
        if (!RecordTime.TryParse(S(b, "captured_at"), out DateTime captured) || captured > DateTime.UtcNow.AddDays(1) || captured.Year < 2020) return ApiReply.Error(400, "INVALID_TIME", "captured_at must be a UTC time that is not in the future.");
        string json = b.GetValueOrDefault("inventory_json") as string ?? "", sha = S(b, "sha256") ?? "";
        if (Database.Sha256Hex(json) != sha) return ApiReply.Error(400, "HASH_MISMATCH", "sha256 does not match inventory_json.");
        var inv = TechnicalInventory.FromJson(json);
        if (!Readable(inv)) return ApiReply.Error(400, "INVALID_INVENTORY", "inventory_json is not a technical inventory.");
        Guid? inspection = null, scan = null;
        if (S(b, "inspection_id") is { Length: > 0 } i) { if (!Guid.TryParse(i, out var g)) return ApiReply.Error(400, "INVALID_INSPECTION_ID", "inspection_id must be a UUID."); inspection = g; }
        if (S(b, "scan_request_id") is { Length: > 0 } q) { if (!Guid.TryParse(q, out var g)) return ApiReply.Error(400, "INVALID_SCAN_REQUEST_ID", "scan_request_id must be a UUID."); scan = g; }
        var key = Identity(b, out var l);
        if (!key.IsVerified) return ApiReply.Error(400, "LAPTOP_UNVERIFIED", "The laptop reports no reliable serial number or system UUID, so its hardware history cannot be kept: " + key.Reason);

        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@k, 16))", ("k", key.Key));   // one snapshot per laptop at a time, so each is compared with the right one
        var existing = await Sql.RowsAsync(conn, tx, "SELECT sha256, laptop_id, received_at FROM hardware_snapshots WHERE snapshot_id = @i", ("i", id));
        if (existing.Count > 0)
            return (string)existing[0]["sha256"] == sha ? Receipt(200, id, sha, existing[0]["laptop_id"], existing[0]["received_at"]) : ApiReply.Error(409, "SNAPSHOT_CONFLICT", "This snapshot_id was already used for different content.");

        var laptopId = (Guid)await Sql.ScalarAsync(conn, tx,
            @"INSERT INTO laptops (laptop_id, identity_key, identity_method, manufacturer, model, serial_number, first_seen_at, last_seen_at) VALUES (@id, @k, @m, @mf, @mo, @sn, @t, @t)
              ON CONFLICT (identity_key) DO UPDATE SET first_seen_at = LEAST(laptops.first_seen_at, EXCLUDED.first_seen_at), last_seen_at = GREATEST(laptops.last_seen_at, EXCLUDED.last_seen_at) RETURNING laptop_id",
            ("id", Guid.NewGuid()), ("k", key.Key), ("m", key.Method), ("mf", Cut(S(l, "manufacturer"), 200)), ("mo", Cut(S(l, "model"), 200)), ("sn", Cut(S(l, "serial_number"), 200)), ("t", captured));

        // Only a request for this laptop that this USB took can be completed; otherwise the snapshot is kept without the link.
        if (scan != null && await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM hardware_scan_requests WHERE request_id = @r AND laptop_id = @l AND assigned_to = @w", ("r", scan), ("l", laptopId), ("w", ws.Id)) == null) scan = null;
        // The neighbours in time: a snapshot that arrives late from an offline USB must not be compared backwards.
        var previous = await Sql.RowsAsync(conn, tx, "SELECT snapshot_id, inventory_json FROM hardware_snapshots WHERE laptop_id = @l AND captured_at <= @t ORDER BY captured_at DESC, received_at DESC LIMIT 1", ("l", laptopId), ("t", captured));
        var next = await Sql.RowsAsync(conn, tx, "SELECT snapshot_id, inventory_json FROM hardware_snapshots WHERE laptop_id = @l AND captured_at > @t ORDER BY captured_at LIMIT 1", ("l", laptopId), ("t", captured));
        object received = await Sql.ScalarAsync(conn, tx,
            @"INSERT INTO hardware_snapshots (snapshot_id, laptop_id, schema_version, stage, captured_at, collector_version, inspection_id, scan_request_id, workstation_id, sha256, inventory_json)
              VALUES (@i, @l, @s, @st, @t, @v, @in, @sc, @w, @h, @j) RETURNING received_at",
            ("i", id), ("l", laptopId), ("s", Schema), ("st", Cut(S(b, "stage"), 40)), ("t", captured), ("v", Cut(S(b, "collector_version"), 40)), ("in", (object)inspection ?? DBNull.Value), ("sc", (object)scan ?? DBNull.Value), ("w", ws.Id), ("h", sha), ("j", json));
        int n = 0;
        foreach (var part in inv.Items.Where(p => TechnicalInventory.ReplaceableCategories.Contains(p.Category)))
            await Sql.ExecAsync(conn, tx, "INSERT INTO hardware_components (snapshot_id, ordinal, category, name, serial) VALUES (@i, @o, @c, @n, @s)", ("i", id), ("o", n++), ("c", part.Category), ("n", Cut(part.Name, 300)), ("s", Cut(HardwareCompare.Serial(part), 200)));
        if (next.Count > 0 && previous.Count > 0)   // this one now sits between two that were compared with each other; reviewed findings stay
            await Sql.ExecAsync(conn, tx, "DELETE FROM hardware_changes WHERE previous_snapshot_id = @p AND snapshot_id = @n AND reviewed_at IS NULL", ("p", Guid.Parse((string)previous[0]["snapshot_id"])), ("n", Guid.Parse((string)next[0]["snapshot_id"])));
        if (previous.Count > 0) await RecordAsync(conn, tx, laptopId, Guid.Parse((string)previous[0]["snapshot_id"]), id, HardwareCompare.Compare(TechnicalInventory.FromJson((string)previous[0]["inventory_json"]), inv));
        if (next.Count > 0) await RecordAsync(conn, tx, laptopId, id, Guid.Parse((string)next[0]["snapshot_id"]), HardwareCompare.Compare(inv, TechnicalInventory.FromJson((string)next[0]["inventory_json"])));
        if (scan != null) await Sql.ExecAsync(conn, tx, "UPDATE hardware_scan_requests SET status = 'COMPLETED', finished_at = now(), snapshot_id = @i, error = '' WHERE request_id = @r AND status <> 'CANCELLED'", ("i", id), ("r", scan));
        // An open return takes the first scan made after it was opened.
        await Sql.ExecAsync(conn, tx, "UPDATE laptop_returns SET return_snapshot_id = @i WHERE laptop_id = @l AND status = 'OPEN' AND return_snapshot_id IS NULL AND opened_at <= @t", ("i", id), ("l", laptopId), ("t", captured));
        await tx.CommitAsync();
        return Receipt(201, id, sha, laptopId.ToString("D"), Sql.Wire(received));
    }

    private static ApiReply Receipt(int status, Guid id, string sha, object laptop, object received) => new(status, new() { ["snapshot_id"] = id.ToString("D"), ["sha256"] = sha, ["laptop_id"] = laptop, ["received_at"] = received });

    private static async Task RecordAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid laptop, Guid from, Guid to, List<HardwareDifference> changes)
    {
        foreach (var c in changes)
            await Sql.ExecAsync(conn, tx, "INSERT INTO hardware_changes (laptop_id, previous_snapshot_id, snapshot_id, component, kind, old_value, new_value, confidence, note) VALUES (@l, @p, @s, @c, @k, @o, @n, @f, @x)",
                ("l", laptop), ("p", from), ("s", to), ("c", c.Component), ("k", c.Kind), ("o", Cut(c.Old, 500)), ("n", Cut(c.New, 500)), ("f", c.Confidence), ("x", c.Note));
    }

    // ------------------------------------------------------------------ remote scan
    private static Task ExpireAsync(NpgsqlConnection conn) => Sql.ExecAsync(conn, null,
        @"UPDATE hardware_scan_requests SET status = CASE WHEN status = 'PENDING' OR expires_at < now() THEN 'EXPIRED' ELSE 'FAILED' END, finished_at = now(),
                 error = CASE WHEN status = 'PENDING' OR expires_at < now() THEN 'The laptop was not connected in time.' ELSE 'The laptop stopped responding during the scan.' END
          WHERE status IN ('PENDING', 'ASSIGNED', 'RUNNING') AND (expires_at < now() OR (status <> 'PENDING' AND assigned_at < now() - @l))", ("l", ScanRunLimit));

    /// <summary>Asks for a fresh scan. It waits until the desktop app is open on that laptop; a second request returns the open one.</summary>
    public static async Task<ApiReply> RequestScanAsync(NpgsqlConnection conn, Guid laptop, string by, string actorId, string reason)
    {
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM laptops WHERE laptop_id = @l", ("l", laptop)) == null) return ApiReply.Error(404, "NOT_FOUND", "There is no such laptop.");
        await ExpireAsync(conn);
        object made = await Sql.ScalarAsync(conn, null,
            "INSERT INTO hardware_scan_requests (request_id, laptop_id, reason, requested_by, expires_at) VALUES (@i, @l, @r, @b, now() + @e) ON CONFLICT (laptop_id) WHERE status IN ('PENDING', 'ASSIGNED', 'RUNNING') DO NOTHING RETURNING request_id",
            ("i", Guid.NewGuid()), ("l", laptop), ("r", Cut(reason, 300)), ("b", Cut(by, 100)), ("e", ScanLife));
        if (made != null) await ServerAudit.WriteAsync(conn, null, actorId, by, "HARDWARE_SCAN_REQUESTED", laptop.ToString("D"), "", made.ToString(), Cut(reason, 300), null);
        var r = await Sql.RowsAsync(conn, null, "SELECT * FROM hardware_scan_requests WHERE laptop_id = @l ORDER BY created_at DESC LIMIT 1", ("l", laptop));
        return new ApiReply(made != null ? 201 : 200, new() { ["request"] = r[0] });
    }

    public static async Task<Dictionary<string, object>> ScanAsync(NpgsqlConnection conn, Guid request)
    {
        await ExpireAsync(conn);
        return (await Sql.RowsAsync(conn, null, "SELECT * FROM hardware_scan_requests WHERE request_id = @r", ("r", request))).FirstOrDefault();
    }

    public static async Task<ApiReply> CancelScanAsync(NpgsqlConnection conn, Guid request, ServerUser by)
    {
        if (await Sql.ExecAsync(conn, null, "UPDATE hardware_scan_requests SET status = 'CANCELLED', finished_at = now() WHERE request_id = @r AND status IN ('PENDING', 'ASSIGNED', 'RUNNING')", ("r", request)) == 0)
            return ApiReply.Error(409, "NOT_OPEN", "This scan request is already finished.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "HARDWARE_SCAN_CANCELLED", request.ToString("D"), "", "", "", null);
        return ApiReply.Ok(new());
    }

    /// <summary>The desktop app on a laptop asks whether a scan is wanted. The only operation that exists is a hardware scan.</summary>
    public static async Task<ApiReply> ClaimAsync(NpgsqlConnection conn, WorkstationIdentity ws, Dictionary<string, object> b)
    {
        if (await BlockedAsync(conn, ws) is { } blocked) return blocked;
        var key = Identity(b, out _);
        if (!key.IsVerified) return ApiReply.Ok(new() { ["request"] = null });
        await Sql.ExecAsync(conn, null, "UPDATE laptops SET last_contact_at = now() WHERE identity_key = @k", ("k", key.Key));
        await ExpireAsync(conn);
        var r = await Sql.RowsAsync(conn, null,
            @"UPDATE hardware_scan_requests SET status = 'ASSIGNED', assigned_to = @w, assigned_at = now()
              WHERE request_id = (SELECT q.request_id FROM hardware_scan_requests q JOIN laptops l USING (laptop_id) WHERE l.identity_key = @k AND (q.status = 'PENDING' OR (q.status = 'ASSIGNED' AND q.assigned_to = @w)) LIMIT 1 FOR UPDATE OF q SKIP LOCKED)
              RETURNING request_id, expires_at, requested_by", ("w", ws.Id), ("k", key.Key));
        if (r.Count == 0) return ApiReply.Ok(new() { ["request"] = null });
        r[0]["operation"] = "HARDWARE_SCAN";
        return ApiReply.Ok(new() { ["request"] = r[0] });
    }

    public static async Task<ApiReply> ScanStatusAsync(NpgsqlConnection conn, WorkstationIdentity ws, string id, Dictionary<string, object> b)
    {
        if (await BlockedAsync(conn, ws) is { } blocked) return blocked;
        string status = S(b, "status");
        if (!Guid.TryParse(id, out var request) || status is not ("RUNNING" or "FAILED")) return ApiReply.Error(400, "INVALID_STATUS", "Send status RUNNING or FAILED.");
        int n = await Sql.ExecAsync(conn, null,
            @"UPDATE hardware_scan_requests SET status = @s, error = @e, finished_at = CASE WHEN @s = 'FAILED' THEN now() END WHERE request_id = @r AND assigned_to = @w AND status IN ('ASSIGNED', 'RUNNING')",
            ("s", status), ("e", status == "FAILED" ? Cut(S(b, "error"), 300) : ""), ("r", request), ("w", ws.Id));
        return n == 0 ? ApiReply.Error(409, "NOT_ASSIGNED", "This scan request is not open for this USB.") : ApiReply.Ok(new() { ["status"] = status });
    }

    // ------------------------------------------------------------------ reading
    private const string LaptopColumns = @"l.laptop_id, l.manufacturer, l.model, l.serial_number, l.identity_method, l.first_seen_at, l.last_seen_at,
        l.last_contact_at, coalesce(l.last_contact_at > now() - interval '5 minutes', false) AS online,
        (SELECT reference FROM laptop_references x WHERE x.laptop_id = l.laptop_id AND x.kind = 'ASSET') AS asset_reference,
        (SELECT count(*) FROM hardware_snapshots s WHERE s.laptop_id = l.laptop_id) AS snapshots, (SELECT max(captured_at) FROM hardware_snapshots s WHERE s.laptop_id = l.laptop_id) AS last_scan_at,
        (SELECT count(*) FROM hardware_changes c WHERE c.laptop_id = l.laptop_id AND c.reviewed_at IS NULL AND c.kind IN ('REPLACED', 'ADDED', 'REMOVED', 'DETERIORATED')) AS open_changes";

    /// <summary>Laptops by serial number, asset reference, model, or the serial of a part that is or was inside.</summary>
    public static Task<List<Dictionary<string, object>>> SearchAsync(NpgsqlConnection conn, string q, bool onlyChanged, int limit, int offset) => Sql.RowsAsync(conn, null,
        "SELECT * FROM (SELECT " + LaptopColumns + @", count(*) OVER () AS total FROM laptops l WHERE (@q = '' OR upper(l.serial_number) LIKE @p OR upper(l.manufacturer || ' ' || l.model) LIKE @p
            OR EXISTS (SELECT 1 FROM laptop_references x WHERE x.laptop_id = l.laptop_id AND upper(x.reference) LIKE @p)
            OR EXISTS (SELECT 1 FROM hardware_components k JOIN hardware_snapshots s USING (snapshot_id) WHERE s.laptop_id = l.laptop_id AND k.serial <> '' AND upper(k.serial) = @u))
          AND (NOT @c OR EXISTS (SELECT 1 FROM hardware_changes c WHERE c.laptop_id = l.laptop_id AND c.reviewed_at IS NULL AND c.kind IN ('REPLACED', 'ADDED', 'REMOVED', 'DETERIORATED')))) z
          ORDER BY last_scan_at DESC NULLS LAST, last_seen_at DESC LIMIT @l OFFSET @o",
        ("q", q ?? ""), ("u", (q ?? "").ToUpperInvariant()), ("p", "%" + (q ?? "").ToUpperInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"), ("c", onlyChanged), ("l", limit), ("o", offset));

    public static async Task<Dictionary<string, object>> LaptopAsync(NpgsqlConnection conn, Guid id)
    {
        var l = (await Sql.RowsAsync(conn, null, "SELECT " + LaptopColumns + " FROM laptops l WHERE l.laptop_id = @i", ("i", id))).FirstOrDefault();
        if (l != null) l["references"] = await ReferencesAsync(conn, id);
        return l;
    }

    private static Task<List<Dictionary<string, object>>> ReferencesAsync(NpgsqlConnection conn, Guid laptop) =>
        Sql.RowsAsync(conn, null, "SELECT kind, reference, source, updated_at FROM laptop_references WHERE laptop_id = @i ORDER BY kind", ("i", laptop));

    public static Task<List<Dictionary<string, object>>> SnapshotsAsync(NpgsqlConnection conn, Guid laptop, int limit = 200) => Sql.RowsAsync(conn, null,
        @"SELECT s.snapshot_id, s.stage, s.captured_at, s.received_at, s.collector_version, s.inspection_id, s.scan_request_id, s.sha256, coalesce(u.registration_id, w.name) AS source
          FROM hardware_snapshots s JOIN workstations w USING (workstation_id) LEFT JOIN usb_devices u ON u.workstation_id = w.workstation_id WHERE s.laptop_id = @l ORDER BY s.captured_at DESC LIMIT @n", ("l", laptop), ("n", limit));

    /// <summary>One snapshot of this laptop with its inventory; the latest when <paramref name="snapshot"/> is null.</summary>
    public static async Task<(Dictionary<string, object> Row, TechnicalInventory Inventory)> SnapshotAsync(NpgsqlConnection conn, Guid laptop, Guid? snapshot)
    {
        var r = await Sql.RowsAsync(conn, null, "SELECT snapshot_id, stage, captured_at, received_at, collector_version, inspection_id, sha256, inventory_json FROM hardware_snapshots WHERE laptop_id = @l AND (@s::uuid IS NULL OR snapshot_id = @s::uuid) ORDER BY captured_at DESC LIMIT 1",
            ("l", laptop), ("s", (object)snapshot?.ToString() ?? DBNull.Value));
        if (r.Count == 0) return (null, null);
        var inv = TechnicalInventory.FromJson((string)r[0]["inventory_json"]);
        r[0].Remove("inventory_json");
        return (r[0], inv);
    }

    public static Task<List<Dictionary<string, object>>> ChangesAsync(NpgsqlConnection conn, Guid laptop) => Sql.RowsAsync(conn, null,
        "SELECT c.change_id, c.component, c.kind, c.old_value, c.new_value, c.confidence, c.note, c.previous_snapshot_id, c.snapshot_id, s.captured_at, c.detected_at, c.reviewed_by, c.reviewed_at, c.review_note FROM hardware_changes c JOIN hardware_snapshots s ON s.snapshot_id = c.snapshot_id WHERE c.laptop_id = @l ORDER BY s.captured_at DESC, c.change_id DESC LIMIT 500", ("l", laptop));

    public static async Task<ApiReply> ReviewAsync(NpgsqlConnection conn, Guid laptop, long change, string note, ServerUser by)
    {
        if (await Sql.ExecAsync(conn, null, "UPDATE hardware_changes SET reviewed_by = @u, reviewed_at = now(), review_note = @n WHERE change_id = @c AND laptop_id = @l AND reviewed_at IS NULL", ("u", by.Name), ("n", Cut(note?.Trim(), 500)), ("c", change), ("l", laptop)) == 0)
            return ApiReply.Error(409, "ALREADY_REVIEWED", "This change was already reviewed.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "HARDWARE_CHANGE_REVIEWED", change.ToString(), "", "", Cut(note, 300), null);
        return ApiReply.Ok(new());
    }

    // ------------------------------------------------------------------ references and returns
    public static async Task<ApiReply> SetReferenceAsync(NpgsqlConnection conn, Guid laptop, string kind, string reference, string actorId, string by)
    {
        kind = (kind ?? "").ToUpperInvariant(); reference = (reference ?? "").Trim();
        if (kind is not ("ASSET" or "SALE" or "WARRANTY") || reference.Length is 0 or > 100) return ApiReply.Error(400, "INVALID_REFERENCE", "Send kind ASSET, SALE or WARRANTY and a reference of 1 to 100 characters.");
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM laptops WHERE laptop_id = @l", ("l", laptop)) == null) return ApiReply.Error(404, "NOT_FOUND", "There is no such laptop.");
        string old = await Sql.ScalarAsync(conn, null, "SELECT reference FROM laptop_references WHERE laptop_id = @l AND kind = @k", ("l", laptop), ("k", kind)) as string;
        if (old == reference) return ApiReply.Ok(new() { ["kind"] = kind, ["reference"] = reference });
        await Sql.ExecAsync(conn, null, "INSERT INTO laptop_references (laptop_id, kind, reference, source) VALUES (@l, @k, @r, @s) ON CONFLICT (laptop_id, kind) DO UPDATE SET reference = EXCLUDED.reference, source = EXCLUDED.source, updated_at = now()", ("l", laptop), ("k", kind), ("r", reference), ("s", by));
        await ServerAudit.WriteAsync(conn, null, actorId, by, "LAPTOP_REFERENCE_SET", laptop.ToString("D"), old ?? "", reference, kind, null);
        return ApiReply.Ok(new() { ["kind"] = kind, ["reference"] = reference });
    }

    private const string ReturnColumns = @"r.return_id, r.laptop_id, r.reference, r.reason, r.status, r.baseline_snapshot_id, r.return_snapshot_id, r.inspection_id, r.findings, r.opened_by, r.opened_at, r.reviewed_by, r.reviewed_at, l.manufacturer, l.model, l.serial_number,
        coalesce((SELECT b.inspection_id FROM hardware_snapshots b JOIN inspections i ON i.inspection_id = b.inspection_id AND i.is_latest WHERE b.snapshot_id = r.baseline_snapshot_id),
                 (SELECT i.inspection_id FROM inspections i WHERE i.laptop_id = r.laptop_id AND i.is_latest AND i.completed_at < r.opened_at ORDER BY i.completed_at LIMIT 1)) AS original_inspection_id";

    /// <summary>Opens a return. The original hardware is the oldest snapshot unless staff choose another, for example the one taken at the sale.</summary>
    public static async Task<ApiReply> OpenReturnAsync(NpgsqlConnection conn, Guid laptop, string reference, string reason, string actorId, string by)
    {
        if (string.IsNullOrWhiteSpace(reason)) return ApiReply.Error(400, "REASON_REQUIRED", "Say why the laptop came back.");
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM laptops WHERE laptop_id = @l", ("l", laptop)) == null) return ApiReply.Error(404, "NOT_FOUND", "There is no such laptop.");
        object made = await Sql.ScalarAsync(conn, null,
            @"INSERT INTO laptop_returns (return_id, laptop_id, reference, reason, opened_by, baseline_snapshot_id)
              VALUES (@i, @l, @f, @r, @b, (SELECT snapshot_id FROM hardware_snapshots WHERE laptop_id = @l ORDER BY captured_at LIMIT 1)) ON CONFLICT (laptop_id) WHERE status = 'OPEN' DO NOTHING RETURNING return_id",
            ("i", Guid.NewGuid()), ("l", laptop), ("f", Cut(reference?.Trim(), 100)), ("r", Cut(reason.Trim(), 1000)), ("b", by));
        if (made != null) await ServerAudit.WriteAsync(conn, null, actorId, by, "RETURN_OPENED", laptop.ToString("D"), "", made.ToString(), Cut(reason, 300), null);
        var open = await Sql.RowsAsync(conn, null, "SELECT " + ReturnColumns + " FROM laptop_returns r JOIN laptops l USING (laptop_id) WHERE r.laptop_id = @l AND r.status = 'OPEN'", ("l", laptop));
        return new ApiReply(made != null ? 201 : 200, new() { ["return"] = open.FirstOrDefault() });
    }

    public static Task<List<Dictionary<string, object>>> ReturnsAsync(NpgsqlConnection conn, Guid? laptop, int limit = 200) => Sql.RowsAsync(conn, null,
        "SELECT " + ReturnColumns + " FROM laptop_returns r JOIN laptops l USING (laptop_id) WHERE (@l::uuid IS NULL OR r.laptop_id = @l::uuid) ORDER BY (r.status = 'OPEN') DESC, r.opened_at DESC LIMIT @n", ("l", (object)laptop?.ToString() ?? DBNull.Value), ("n", limit));

    public static async Task<Dictionary<string, object>> ReturnAsync(NpgsqlConnection conn, Guid id)
    {
        var r = (await Sql.RowsAsync(conn, null, "SELECT " + ReturnColumns + " FROM laptop_returns r JOIN laptops l USING (laptop_id) WHERE r.return_id = @i", ("i", id))).FirstOrDefault();
        if (r == null) return null;
        var laptop = Guid.Parse((string)r["laptop_id"]);
        r["references"] = await ReferencesAsync(conn, laptop);
        r["differences"] = r["baseline_snapshot_id"] is string a && r["return_snapshot_id"] is string b && a != b ? await CompareAsync(conn, laptop, Guid.Parse(a), Guid.Parse(b)) : null;
        return r;
    }

    public static async Task<List<Dictionary<string, object>>> CompareAsync(NpgsqlConnection conn, Guid laptop, Guid from, Guid to)
    {
        var a = await SnapshotAsync(conn, laptop, from); var b = await SnapshotAsync(conn, laptop, to);
        return a.Inventory == null || b.Inventory == null ? null : HardwareCompare.Compare(a.Inventory, b.Inventory).Select(d => new Dictionary<string, object>
            { ["component"] = d.Component, ["kind"] = d.Kind, ["old_value"] = d.Old, ["new_value"] = d.New, ["confidence"] = d.Confidence, ["note"] = d.Note }).ToList();
    }

    /// <summary>Staff choose which snapshots and inspection the return refers to.</summary>
    public static async Task<ApiReply> SetReturnEvidenceAsync(NpgsqlConnection conn, Guid id, string baseline, string current, string inspection, ServerUser by)
    {
        var r = (await Sql.RowsAsync(conn, null, "SELECT laptop_id, status FROM laptop_returns WHERE return_id = @i", ("i", id))).FirstOrDefault();
        if (r == null) return ApiReply.Error(404, "NOT_FOUND", "There is no such return.");
        if ((string)r["status"] != "OPEN") return ApiReply.Error(409, "ALREADY_REVIEWED", "This return was already reviewed.");
        var laptop = Guid.Parse((string)r["laptop_id"]);
        async Task<(bool Ok, object Id)> Own(string v, string sql) => string.IsNullOrWhiteSpace(v) ? (true, DBNull.Value) : Guid.TryParse(v, out var g) && await Sql.ScalarAsync(conn, null, sql, ("g", g), ("l", laptop)) != null ? (true, g) : (false, null);
        const string snap = "SELECT 1 FROM hardware_snapshots WHERE snapshot_id = @g AND laptop_id = @l";
        var a = await Own(baseline, snap); var b = await Own(current, snap); var c = await Own(inspection, "SELECT 1 FROM inspections WHERE inspection_id = @g AND laptop_id = @l LIMIT 1");
        if (!a.Ok || !b.Ok || !c.Ok) return ApiReply.Error(400, "NOT_THIS_LAPTOP", "Choose a scan and an inspection of this laptop.");
        await Sql.ExecAsync(conn, null, "UPDATE laptop_returns SET baseline_snapshot_id = @a, return_snapshot_id = @b, inspection_id = @c WHERE return_id = @i AND status = 'OPEN'", ("a", a.Id), ("b", b.Id), ("c", c.Id), ("i", id));
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "RETURN_EVIDENCE_SET", id.ToString("D"), "", "", "", null);
        return ApiReply.Ok(new());
    }

    /// <summary>A person records the findings. Nothing here decides about warranty.</summary>
    public static async Task<ApiReply> ReviewReturnAsync(NpgsqlConnection conn, Guid id, string findings, ServerUser by)
    {
        if (string.IsNullOrWhiteSpace(findings)) return ApiReply.Error(400, "FINDINGS_REQUIRED", "Write down what was found.");
        if (await Sql.ExecAsync(conn, null, "UPDATE laptop_returns SET status = 'REVIEWED', findings = @f, reviewed_by = @u, reviewed_at = now() WHERE return_id = @i AND status = 'OPEN'", ("f", Cut(findings.Trim(), 4000)), ("u", by.Name), ("i", id)) == 0)
            return ApiReply.Error(409, "ALREADY_REVIEWED", "This return was already reviewed.");
        await ServerAudit.WriteAsync(conn, null, by.UserId, by.Name, "RETURN_REVIEWED", id.ToString("D"), "", "", Cut(findings, 300), null);
        return ApiReply.Ok(new());
    }
}
