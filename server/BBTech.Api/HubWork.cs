using System.Globalization;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// General Testing and Departmental Work configuration, edited as forms in the Hub and published as a new,
/// immutable version of the test definitions (the desktop receives it at its next sync and verifies its hash).
/// Built-in tests keep their ids; a departmental task is a definition assigned to that department.
/// </summary>
public static class WorkConfig
{
    /// <summary>The departments General Testing uses for its built-in tests.</summary>
    public static readonly string[] GeneralDepartments = { "Hardware", "Software", "QC" };

    private static async Task<ApiReply> EditAsync(NpgsqlConnection conn, string by, Func<List<TestDefinition>, string> mutate)
    {
        var current = await TestDefinitionStore.CurrentAsync(conn);
        var defs = TestDefinitionSet.FromJson(current.ToJson()).Definitions.ToList();
        string problem = mutate(defs);
        if (problem != null) return ApiReply.Error(400, "INVALID_TASK", problem);
        TestDefinitionSet edited;
        try { edited = new TestDefinitionSet(current.Version, current.PublishedAt, current.Author, defs); }
        catch (ArgumentException ex) { return ApiReply.Error(400, "INVALID_TASK", ex.Message); }
        return await TestDefinitionStore.PublishAsync(conn, edited.ToJson(), by);
    }

    public sealed class TaskForm
    {
        public string Department { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; } = "";
        public string Instructions { get; set; } = "";
        public string ExpectedResult { get; set; } = "";
        public bool Mandatory { get; set; }
        public bool SkipAllowed { get; set; }
        public int Order { get; set; }
        public string Evidence { get; set; } = EvidenceRequirement.None;
        public bool Enabled { get; set; } = true;
    }

    /// <summary>Adds a task to a department's checklist, or edits one (a changed task gets a new definition version).</summary>
    public static async Task<ApiReply> SaveTaskAsync(NpgsqlConnection conn, TaskForm f, string by)
    {
        string dept = (f.Department ?? "").Trim();
        if (await Sql.ScalarAsync(conn, null, "SELECT 1 FROM departments WHERE code = @c", ("c", dept)) == null)
            return ApiReply.Error(404, "NO_DEPARTMENT", "No such department.");
        string name = (f.Name ?? "").Trim();
        if (name.Length is 0 or > 120) return ApiReply.Error(400, "INVALID_TASK", "Give the task a name (at most 120 characters).");
        if (!EvidenceRequirement.IsKnown(f.Evidence)) return ApiReply.Error(400, "INVALID_TASK", "Unknown evidence requirement.");
        if (f.Order is < 0 or > 10000) return ApiReply.Error(400, "INVALID_TASK", "Order must be 0 to 10000.");
        string id = string.IsNullOrWhiteSpace(f.Id) ? NewId(dept, name) : f.Id.Trim();
        var reply = await EditAsync(conn, by, defs =>
        {
            var d = defs.FirstOrDefault(x => x.Id == id);
            if (d == null)
            {
                if (!string.IsNullOrWhiteSpace(f.Id)) return "No such task.";
                d = new TestDefinition { Id = id };
                defs.Add(d);
            }
            if (d.Retired) return "This task is retired and cannot be edited.";
            if (d.IsBuiltIn && !string.Equals(d.Name, name, StringComparison.Ordinal) && string.IsNullOrWhiteSpace(name)) return "A name is required.";
            d.Name = name; d.Description = (f.Description ?? "").Trim(); d.Instructions = (f.Instructions ?? "").Trim();
            d.ExpectedResult = (f.ExpectedResult ?? "").Trim(); d.EvidenceRequirement = f.Evidence;
            var a = d.AssignmentFor(dept);
            if (a == null) { a = new TestAssignment { Department = dept }; d.Assignments.Add(a); }
            a.Mandatory = f.Mandatory; a.SkipAllowed = f.SkipAllowed; a.Order = f.Order; a.Advanced = false;
            if (f.Enabled) d.Enabled = true;
            else if (d.Assignments.Count == 1) d.Enabled = false;
            else d.Assignments.Remove(a);
            return null;
        });
        if (reply.Status < 300)
            await ServerAudit.WriteAsync(conn, null, by, by, "DEPARTMENT_TASK_SAVED", dept + "/" + id, "", name + (f.Mandatory ? " (mandatory)" : " (optional)"), "", null);
        return reply;
    }

    /// <summary>
    /// Makes an earlier test-configuration version current again by publishing its content as a new version (history is
    /// never rewritten). Tests added after that version are taken out of every checklist; retired tests stay retired.
    /// </summary>
    public static async Task<ApiReply> RestoreVersionAsync(NpgsqlConnection conn, int version, string by)
    {
        var old = await TestDefinitionStore.VersionAsync(conn, version);
        if (old == null) return ApiReply.Error(404, "NO_VERSION", "No such test-configuration version.");
        var reply = await EditAsync(conn, by, defs =>
        {
            var restored = new List<TestDefinition>();
            foreach (var cur in defs)
            {
                var o = old.Find(cur.Id);
                if (cur.Retired || o == null || o.Retired)
                {
                    var keep = cur.Copy();
                    if (!keep.Retired) { keep.Assignments.Clear(); if (!keep.IsBuiltIn) keep.Enabled = false; }
                    restored.Add(keep);
                }
                else restored.Add(o.Copy());
            }
            defs.Clear(); defs.AddRange(restored);
            return null;
        });
        if (reply.Status < 300)
            await ServerAudit.WriteAsync(conn, null, by, by, "TEST_DEFINITIONS_RESTORED", "test_definitions", "", "content of version " + version, "", null);
        return reply;
    }

    public static Task<List<Dictionary<string, object>>> VersionsAsync(NpgsqlConnection conn) => Sql.RowsAsync(conn, null,
        "SELECT version, published_by, published_at, left(sha256, 12) AS sha FROM test_definition_sets ORDER BY version DESC LIMIT 15");

    /// <summary>Removes a task from a department's checklist. Its definition stays for history (never deleted).</summary>
    public static async Task<ApiReply> RemoveTaskAsync(NpgsqlConnection conn, string department, string id, string by)
    {
        var reply = await EditAsync(conn, by, defs =>
        {
            var d = defs.FirstOrDefault(x => x.Id == id);
            var a = d?.AssignmentFor(department);
            if (a == null) return "The task is not in this department's checklist.";
            d.Assignments.Remove(a);
            if (d.Assignments.Count == 0 && !d.IsBuiltIn) d.Enabled = false;
            return null;
        });
        if (reply.Status < 300)
            await ServerAudit.WriteAsync(conn, null, by, by, "DEPARTMENT_TASK_REMOVED", department + "/" + id, "", "", "", null);
        return reply;
    }

    /// <summary>General Testing: a built-in test's place in the Hardware, Software or QC checklist.</summary>
    public static async Task<ApiReply> SetGeneralAsync(NpgsqlConnection conn, string id, string department, bool enabled, bool mandatory, bool advanced, bool skipAllowed, int order, string by)
    {
        if (!GeneralDepartments.Contains(department)) return ApiReply.Error(400, "INVALID_TASK", "General Testing covers Hardware, Software and QC.");
        if (mandatory && advanced) return ApiReply.Error(400, "INVALID_TASK", "A mandatory test cannot be Advanced-only.");
        var reply = await EditAsync(conn, by, defs =>
        {
            var d = defs.FirstOrDefault(x => x.Id == id);
            if (d == null) return "No such test.";
            var a = d.AssignmentFor(department);
            if (!enabled) { if (a != null) d.Assignments.Remove(a); return null; }
            if (a == null) { a = new TestAssignment { Department = department }; d.Assignments.Add(a); }
            a.Mandatory = mandatory; a.Advanced = advanced; a.SkipAllowed = skipAllowed; a.Order = Math.Clamp(order, 0, 10000);
            d.Enabled = true;
            return null;
        });
        if (reply.Status < 300)
            await ServerAudit.WriteAsync(conn, null, by, by, "GENERAL_TEST_SET", department + "/" + id, "",
                enabled ? (mandatory ? "mandatory" : advanced ? "advanced" : "optional") + ", order " + order : "removed", "", null);
        return reply;
    }

    private static string NewId(string dept, string name)
    {
        string slug(string s) => Regex.Replace(s, "[^A-Za-z0-9]+", "-").Trim('-');
        string id = "dept." + slug(dept) + "." + slug(name);
        if (id.Length > 56) id = id.Substring(0, 56).TrimEnd('-', '.');
        return id + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
    }
}

/// <summary>BBTECH Wi-Fi networks, managed only in the Hub and delivered to USBs (hash-checked).</summary>
public static class WifiStore
{
    /// <summary>
    /// Encrypts Wi-Fi passwords at rest (ASP.NET Core Data Protection; keys in Hub:KeyDirectory, outside the
    /// releases). Set at start. A password is kept only as "dp1:" + ciphertext; it is decrypted only to build
    /// the list a registered USB downloads over HTTPS, and never shown in the Hub again.
    /// </summary>
    public static Microsoft.AspNetCore.DataProtection.IDataProtector Protector { get; set; }
    private const string Prefix = "dp1:";

    public static string Protect(string password)
    {
        if (string.IsNullOrEmpty(password)) return "";
        if (Protector == null) throw new InvalidOperationException("Wi-Fi password encryption is not configured.");
        return Prefix + Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Protect(Protector, password);
    }

    /// <summary>The password, or null when it cannot be decrypted (the keys were lost: an administrator enters it again).</summary>
    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return null;   // never stored unencrypted by this version
        try { return Protector == null ? null : Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Unprotect(Protector, stored.Substring(Prefix.Length)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public static async Task<WorkplaceWifi> BuildAsync(NpgsqlConnection conn)
    {
        var w = new WorkplaceWifi();
        foreach (var r in await Sql.RowsAsync(conn, null, "SELECT ssid, security, password, hidden FROM wifi_networks WHERE active ORDER BY ssid"))
        {
            string security = (string)r["security"];
            string password = security == "OPEN" ? "" : Unprotect((string)r["password"]);
            if (password == null) continue;   // undecryptable: not delivered until an administrator re-enters it (shown on the page)
            w.Networks.Add(new WorkplaceWifiNetwork { Ssid = (string)r["ssid"], Security = security, Password = password, Hidden = (bool)r["hidden"] });
        }
        return w;
    }

    /// <summary>The list for the Hub page. Passwords are never returned to the browser.</summary>
    public static Task<List<Dictionary<string, object>>> ListAsync(NpgsqlConnection conn) =>
        Sql.RowsAsync(conn, null, "SELECT ssid, security, hidden, active, password, updated_at, updated_by FROM wifi_networks ORDER BY active DESC, ssid")
           .ContinueWith(t =>
           {
               foreach (var r in t.Result)
               {
                   string stored = (string)r["password"];
                   r.Remove("password");   // never leaves this method
                   r["has_password"] = stored.Length > 0;
                   r["password_problem"] = (string)r["security"] != "OPEN" && (stored.Length == 0 || Unprotect(stored) == null);
               }
               return t.Result;
           }, TaskScheduler.Default);

    public static async Task<ApiReply> UpsertAsync(NpgsqlConnection conn, string ssid, string security, string password, bool hidden, bool active, string by)
    {
        ssid = (ssid ?? "").Trim(); security = (security ?? "").Trim().ToUpperInvariant();
        if (ssid.Length is 0 or > 32) return ApiReply.Error(400, "INVALID_SSID", "The network name must be 1 to 32 characters.");
        if (security is not ("OPEN" or "WPA2" or "WPA3")) return ApiReply.Error(400, "INVALID_SECURITY", "Security must be OPEN, WPA2 or WPA3.");
        bool exists = await Sql.ScalarAsync(conn, null, "SELECT 1 FROM wifi_networks WHERE ssid = @s", ("s", ssid)) != null;
        if (security != "OPEN" && !exists && (password ?? "").Length is < 8 or > 63) return ApiReply.Error(400, "INVALID_PASSWORD", "A WPA password is 8 to 63 characters.");
        if (security != "OPEN" && !string.IsNullOrEmpty(password) && password.Length is < 8 or > 63) return ApiReply.Error(400, "INVALID_PASSWORD", "A WPA password is 8 to 63 characters.");
        await Sql.ExecAsync(conn, null,
            @"INSERT INTO wifi_networks (ssid, security, password, hidden, active, updated_by, updated_at) VALUES (@s, @sec, @p, @h, @a, @b, now())
              ON CONFLICT (ssid) DO UPDATE SET security = EXCLUDED.security, hidden = EXCLUDED.hidden, active = EXCLUDED.active,
                  password = CASE WHEN EXCLUDED.security = 'OPEN' THEN '' WHEN @p = '' THEN wifi_networks.password ELSE EXCLUDED.password END,
                  updated_by = EXCLUDED.updated_by, updated_at = now()",
            ("s", ssid), ("sec", security), ("p", security == "OPEN" || string.IsNullOrEmpty(password) ? "" : Protect(password)), ("h", hidden), ("a", active), ("b", by ?? ""));
        await ServerAudit.WriteAsync(conn, null, by, by, exists ? "WIFI_NETWORK_UPDATED" : "WIFI_NETWORK_ADDED", ssid, "",
            security + (hidden ? ", hidden" : "") + (active ? "" : ", inactive") + (string.IsNullOrEmpty(password) ? "" : ", password changed"), "", null);
        return ApiReply.Ok(new Dictionary<string, object> { ["ssid"] = ssid });
    }
}

/// <summary>Read-only history pages: inspections, one inspection, one employee, server backups.</summary>
public static class HubHistory
{
    public static Task<List<Dictionary<string, object>>> InspectionsAsync(NpgsqlConnection conn, string q, string category, string mode, int limit) =>
        Sql.RowsAsync(conn, null,
            @"SELECT i.inspection_id, i.revision, i.mode, i.work_category, i.outcome, i.department, i.operator_name, i.operator_employee_id,
                     i.performer_department, i.department_mismatch, i.department_override, i.usb_registration_id, i.manufacturer, i.model,
                     i.serial_number, i.completed_at, i.received_at, i.receipt_id, o.state AS itms_status
              FROM inspections i LEFT JOIN itms_outbox o ON o.inspection_id = i.inspection_id AND o.revision = i.revision
              WHERE (@q = '' OR i.serial_number ILIKE '%' || @q || '%' OR i.operator_name ILIKE '%' || @q || '%' OR i.operator_employee_id ILIKE '%' || @q || '%'
                     OR i.department ILIKE '%' || @q || '%' OR i.usb_registration_id ILIKE '%' || @q || '%' OR i.inspection_id::text = @q)
                AND (@c = '' OR i.work_category = @c) AND (@m = '' OR i.mode = @m)
              ORDER BY i.completed_at DESC LIMIT @l",
            ("q", q ?? ""), ("c", category ?? ""), ("m", mode ?? ""), ("l", Math.Clamp(limit, 1, 1000)));

    /// <summary>
    /// Inspections that match the filter, newest first; "total" is the number of all matches. The latest revision of each
    /// inspection is listed (as every figure counts them); with AllRevisions every stored revision is, for traceability.
    /// </summary>
    public static Task<List<Dictionary<string, object>>> SearchAsync(NpgsqlConnection conn, InspectionFilter f, string tz, int limit, int offset) =>
        Sql.RowsAsync(conn, null,
            // The filter and the count read the inspections alone; the ITMS state and revision count are added for the one page shown.
            @"WITH m AS (
                  SELECT i.inspection_id, i.revision, i.completed_at, count(*) OVER () AS total
                  FROM inspections i
              WHERE (@q = '' OR i.serial_number ILIKE '%' || @q || '%' OR i.model ILIKE '%' || @q || '%' OR i.operator_name ILIKE '%' || @q || '%' OR i.operator_employee_id ILIKE '%' || @q || '%'
                         OR i.department ILIKE '%' || @q || '%' OR i.usb_registration_id ILIKE '%' || @q || '%' OR i.inspection_id::text = @q)
                    AND (@c = '' OR i.work_category = @c) AND (@m = '' OR i.mode = @m) AND (@r = '' OR i.outcome = @r) AND (@all OR i.is_latest)
                    AND (@from::text = '' OR i.completed_at >= (nullif(@from::text, '')::timestamp AT TIME ZONE @tz)) AND (@to::text = '' OR i.completed_at < ((nullif(@to::text, '')::date + 1)::timestamp AT TIME ZONE @tz))
                  ORDER BY i.completed_at DESC, i.inspection_id LIMIT @l OFFSET @o)
              SELECT i.inspection_id, i.revision, i.mode, i.work_category, i.outcome, i.department, i.operator_name, i.operator_employee_id,
                     i.performer_department, i.department_mismatch, i.department_override, i.usb_registration_id, i.manufacturer, i.model,
                     i.serial_number, i.completed_at, i.received_at, i.receipt_id, o.state AS itms_status, m.total,
                     i.is_latest, CASE WHEN i.is_latest THEN 'yes' ELSE 'no (superseded)' END AS current, i.operator_employee_ref,
                     (SELECT count(*) FROM inspections r WHERE r.inspection_id = i.inspection_id) AS revisions
              FROM m JOIN inspections i ON i.inspection_id = m.inspection_id AND i.revision = m.revision
                     LEFT JOIN itms_outbox o ON o.inspection_id = i.inspection_id AND o.revision = i.revision
              ORDER BY i.completed_at DESC, i.inspection_id",
            ("q", f.Q), ("c", f.Category), ("m", f.Mode), ("r", f.Outcome), ("from", f.From), ("to", f.To), ("tz", tz), ("l", limit), ("o", offset), ("all", f.AllRevisions));

    public static async Task<(Dictionary<string, object> row, InspectionDocument doc)> InspectionAsync(NpgsqlConnection conn, Guid id)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT i.*, o.state AS itms_status FROM inspections i LEFT JOIN itms_outbox o ON o.inspection_id = i.inspection_id AND o.revision = i.revision
              WHERE i.inspection_id = @i ORDER BY i.revision DESC LIMIT 1", ("i", id));
        if (rows.Count == 0) return (null, null);
        InspectionDocument doc = null;
        try { doc = InspectionDocument.FromMap((Dictionary<string, object>)CanonicalJson.Parse((string)rows[0]["record_json"])); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException) { }
        return (rows[0], doc);
    }

    /// <summary>
    /// An employee's inspections: by the permanent reference (2.0 records) or, for older records, by the
    /// employee ID that was sealed. The names shown are the ones each record was sealed with.
    /// </summary>
    public static Task<List<Dictionary<string, object>>> EmployeeInspectionsAsync(NpgsqlConnection conn, string userId, string employeeNumber) =>
        Sql.RowsAsync(conn, null,
            @"SELECT inspection_id, mode, work_category, outcome, department, operator_name, operator_employee_id, performer_department,
                     department_mismatch, department_override, serial_number, model, completed_at
              FROM inspections
              WHERE operator_employee_ref = @u OR (operator_employee_ref = '' AND (operator_employee_id = @u OR operator_employee_id = @n))
              ORDER BY completed_at DESC LIMIT 500",
            ("u", userId ?? ""), ("n", employeeNumber ?? ""));

    public sealed record BackupFile(string Name, long Bytes, DateTime ModifiedUtc, bool HasChecksum);

    /// <summary>The server backups the nightly job wrote (read-only listing; the Hub never deletes or restores from here).</summary>
    public static (string dir, List<BackupFile> files, string problem) Backups(IConfiguration cfg)
    {
        string dir = cfg["Hub:BackupDirectory"];
        if (string.IsNullOrWhiteSpace(dir)) dir = "/srv/data/bbtech-inspection-hub/backups";
        try
        {
            if (!Directory.Exists(dir)) return (dir, new List<BackupFile>(), "The backup folder does not exist on this server.");
            var files = new DirectoryInfo(dir).GetFiles()
                .Where(f => f.Name.StartsWith("hub-", StringComparison.Ordinal) && f.Name.EndsWith(".dump", StringComparison.Ordinal)
                         || f.Name.StartsWith("releases-", StringComparison.Ordinal) && f.Name.EndsWith(".tar.gz", StringComparison.Ordinal))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => new BackupFile(f.Name, f.Length, f.LastWriteTimeUtc,
                    f.Name.EndsWith(".dump", StringComparison.Ordinal) && File.Exists(Path.Combine(dir, f.Name[..^5] + ".sha256"))))
                .ToList();
            return (dir, files, files.Count == 0 ? "No backups yet." : null);
        }
        catch (UnauthorizedAccessException) { return (dir, new List<BackupFile>(), "The Hub may not read the backup folder."); }
        catch (IOException ex) { return (dir, new List<BackupFile>(), ex.Message); }
    }
}

/// <summary>The filters of the inspection history; dates are local days, both included. Anything that is not a valid value is ignored.</summary>
public sealed record InspectionFilter(string Q, string Category, string Mode, string Outcome, string From, string To, bool AllRevisions = false)
{
    public static InspectionFilter Read(Func<string, string> q)
    {
        string One(string k, params string[] allowed) => allowed.Contains(q(k)) ? q(k) : "";
        string Day(string k) => DateOnly.TryParseExact(q(k) ?? "", "yyyy-MM-dd", out _) ? q(k) : "";
        return new((q("q") ?? "").Trim(), One("category", "GENERAL", "DEPARTMENTAL"), One("mode", "HARDWARE", "SOFTWARE_QC", "CHECKLIST"), One("outcome", "PASSED", "FAILED", "INCOMPLETE", "UNKNOWN"), Day("from"), Day("to"), q("revisions") == "all");
    }
    public bool Any => (Q + Category + Mode + Outcome + From + To).Length > 0 || AllRevisions;
    public string Query => string.Join("&", new[] { ("q", Q), ("category", Category), ("mode", Mode), ("outcome", Outcome), ("from", From), ("to", To), ("revisions", AllRevisions ? "all" : "") }.Where(x => x.Item2.Length > 0).Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2)));
}

/// <summary>CSV downloads. Times are in the reporting time zone; text a spreadsheet would run as a formula is made harmless.</summary>
public static class HubCsv
{
    public static IResult File(string name, List<Dictionary<string, object>> rows, params (string Key, string Label)[] cols)
    {
        static string Cell(object v)
        {
            string s = HubText.Times(v is DateTime d ? HubTime.Show(d, HubText.Zone) : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "");
            if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var sb = new System.Text.StringBuilder("\ufeff").Append(string.Join(",", cols.Select(c => Cell(c.Label)))).Append("\r\n");
        foreach (var r in rows) sb.Append(string.Join(",", cols.Select(c => Cell(r.GetValueOrDefault(c.Key))))).Append("\r\n");
        return Results.File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", name);
    }
}
