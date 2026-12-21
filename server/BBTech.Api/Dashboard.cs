using System.Globalization;
using Npgsql;

namespace BBTech.Api;

/// <summary>A reporting period as local dates [From, To) in the reporting time zone.</summary>
public sealed record ReportPeriod(string Name, DateOnly From, DateOnly ToExclusive)
{
    public string Label => ToExclusive.DayNumber - From.DayNumber == 1
        ? From.ToString("d MMM yyyy", CultureInfo.InvariantCulture)
        : From.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + " to " + ToExclusive.AddDays(-1).ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>today, yesterday, week (Monday start), month, year, or custom (from/to inclusive, yyyy-MM-dd).</summary>
    public static ReportPeriod Parse(string name, string from, string to, DateOnly today)
    {
        switch ((name ?? "today").Trim().ToLowerInvariant())
        {
            case "yesterday": return new("yesterday", today.AddDays(-1), today);
            case "week":
                int sinceMonday = ((int)today.DayOfWeek + 6) % 7;
                return new("week", today.AddDays(-sinceMonday), today.AddDays(7 - sinceMonday));
            case "month": var m = new DateOnly(today.Year, today.Month, 1); return new("month", m, m.AddMonths(1));
            case "year": var y = new DateOnly(today.Year, 1, 1); return new("year", y, y.AddYears(1));
            case "custom":
                if (!DateOnly.TryParseExact(from ?? "", "yyyy-MM-dd", out var f) || !DateOnly.TryParseExact(to ?? "", "yyyy-MM-dd", out var t) || t < f || t.DayNumber - f.DayNumber > 3660)
                    throw new ArgumentException("A custom period needs from and to dates (yyyy-MM-dd), to not before from.");
                return new("custom", f, t.AddDays(1));
            default: return new("today", today, today.AddDays(1));
        }
    }
}

/// <summary>
/// Every dashboard figure is a query over the stored inspections; nothing is counted in advance.
/// Only the latest revision of each inspection counts, so a correction never adds an inspection.
/// The time used is the inspection's own completion time, in the reporting time zone.
/// </summary>
public static class Dashboard
{
    public static async Task<string> TimeZoneAsync(NpgsqlConnection conn) =>
        (await PlatformSettings.AllAsync(conn)).GetValueOrDefault(PlatformSettings.Timezone, "Asia/Kuala_Lumpur");

    public static async Task<DateOnly> TodayAsync(NpgsqlConnection conn, string tz, DateTime? nowUtc = null)
    {
        object v = await Sql.ScalarAsync(conn, null, "SELECT ((@now::timestamptz) AT TIME ZONE @tz)::date", ("now", nowUtc ?? DateTime.UtcNow), ("tz", tz));
        return DateOnly.FromDateTime((DateTime)v);
    }

    // Records in the period: latest revisions whose completion time, in the reporting zone, falls inside it.
    private const string InPeriod =
        "i.is_latest AND i.completed_at >= (@from::timestamp AT TIME ZONE @tz) AND i.completed_at < (@to::timestamp AT TIME ZONE @tz)";

    private static (string, object)[] P(ReportPeriod p, string tz, params (string, object)[] more) =>
        new (string, object)[] { ("from", p.From.ToDateTime(TimeOnly.MinValue)), ("to", p.ToExclusive.ToDateTime(TimeOnly.MinValue)), ("tz", tz) }.Concat(more).ToArray();

    public static async Task<Dictionary<string, object>> SummaryAsync(NpgsqlConnection conn, ReportPeriod p, string tz)
    {
        var row = (await Sql.RowsAsync(conn, null, $@"
            SELECT count(*)                                                           AS total_inspections,
                   count(DISTINCT i.laptop_id)                                        AS unique_laptops,
                   count(*) FILTER (WHERE i.laptop_id IS NULL)                        AS identity_unverified,
                   count(*) FILTER (WHERE i.laptop_id IS NOT NULL)                    AS verified_inspections,
                   count(*) FILTER (WHERE i.mode = 'HARDWARE')                        AS hardware_inspections,
                   count(DISTINCT i.laptop_id) FILTER (WHERE i.mode = 'HARDWARE')     AS hardware_unique_laptops,
                   count(*) FILTER (WHERE i.mode = 'SOFTWARE_QC')                     AS software_qc_inspections,
                   count(DISTINCT i.laptop_id) FILTER (WHERE i.mode = 'SOFTWARE_QC')  AS software_qc_unique_laptops,
                   count(*) FILTER (WHERE i.mode = 'CHECKLIST')                       AS checklist_inspections,
                   count(*) FILTER (WHERE i.work_category = 'GENERAL')                AS general_testing_inspections,
                   count(*) FILTER (WHERE i.work_category = 'DEPARTMENTAL')           AS departmental_inspections,
                   count(*) FILTER (WHERE i.outcome = 'PASSED')                       AS passed,
                   count(*) FILTER (WHERE i.outcome = 'FAILED')                       AS failed,
                   count(*) FILTER (WHERE i.outcome = 'INCOMPLETE')                   AS incomplete,
                   count(*) FILTER (WHERE i.outcome = 'UNKNOWN')                      AS unknown,
                   count(*) FILTER (WHERE i.department_mismatch)                      AS department_mismatches,
                   count(*) FILTER (WHERE i.clock_suspect)                            AS clock_suspect,
                   count(*) FILTER (WHERE o.state = 'WAITING') AS pending_itms
            FROM inspections i {ItmsSent.Join}
            WHERE {InPeriod}", P(p, tz)))[0];

        long verified = (long)row["verified_inspections"], unique = (long)row["unique_laptops"];
        row["repeat_inspections"] = verified - unique;
        row["average_per_laptop"] = unique == 0 ? "0" : (verified / (decimal)unique).ToString("0.##", CultureInfo.InvariantCulture);
        row.Remove("verified_inspections");

        var usb = (await Sql.RowsAsync(conn, null, @"
            SELECT max(last_sync_at) AS as_of,
                   count(*) FILTER (WHERE status = 'ACTIVE' AND (last_sync_at IS NULL OR last_sync_at < date_trunc('day', now() AT TIME ZONE @tz) AT TIME ZONE @tz)) AS usbs_not_synced_today,
                   coalesce(sum(pending_records) FILTER (WHERE status = 'ACTIVE'), 0) AS pending_backup_reported
            FROM usb_devices", P(p, tz)))[0];
        return new Dictionary<string, object>
        {
            ["period"] = p.Name, ["from"] = p.From.ToString("yyyy-MM-dd"), ["to"] = p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd"),
            ["timezone"] = tz, ["figures"] = row, ["as_of"] = usb["as_of"],
            ["usbs_not_synced_today"] = usb["usbs_not_synced_today"], ["pending_backup_reported"] = usb["pending_backup_reported"],
        };
    }

    /// <summary>The figures a list can be opened for, and the filter each uses. A list's length equals its figure.</summary>
    public static readonly Dictionary<string, string> Figures = new(StringComparer.Ordinal)
    {
        ["total_inspections"] = "TRUE",
        ["identity_unverified"] = "i.laptop_id IS NULL",
        ["hardware_inspections"] = "i.mode = 'HARDWARE'",
        ["software_qc_inspections"] = "i.mode = 'SOFTWARE_QC'",
        ["checklist_inspections"] = "i.mode = 'CHECKLIST'",
        ["general_testing_inspections"] = "i.work_category = 'GENERAL'",
        ["departmental_inspections"] = "i.work_category = 'DEPARTMENTAL'",
        ["passed"] = "i.outcome = 'PASSED'",
        ["failed"] = "i.outcome = 'FAILED'",
        ["incomplete"] = "i.outcome = 'INCOMPLETE'",
        ["unknown"] = "i.outcome = 'UNKNOWN'",
        ["department_mismatches"] = "i.department_mismatch",
        ["clock_suspect"] = "i.clock_suspect",
        ["pending_itms"] = "o.state = 'WAITING'",
    };

    public static readonly Dictionary<string, string> LaptopFigures = new(StringComparer.Ordinal)
    {
        ["unique_laptops"] = "TRUE",
        ["hardware_unique_laptops"] = "i.mode = 'HARDWARE'",
        ["software_qc_unique_laptops"] = "i.mode = 'SOFTWARE_QC'",
    };

    public static async Task<List<Dictionary<string, object>>> InspectionListAsync(NpgsqlConnection conn, ReportPeriod p, string tz, string figure,
        string usb = null, string serial = null, string op = null, int limit = 5000)
    {
        if (!Figures.TryGetValue(figure ?? "total_inspections", out string filter)) throw new ArgumentException("Unknown figure.");
        return await Sql.RowsAsync(conn, null, $@"
            SELECT i.inspection_id, i.revision, i.mode, i.outcome, i.completed_at, ((i.completed_at AT TIME ZONE @tz)::date)::text AS local_date,
                   i.usb_registration_id, i.operator_name, i.department, i.department_mismatch, i.manufacturer, i.model, i.serial_number,
                   i.identity_method, i.laptop_id, i.clock_suspect, coalesce(o.state, 'NOT_SENT') AS itms_state
            FROM inspections i {ItmsSent.Join}
            WHERE {InPeriod} AND ({filter})
              AND (@usb::text IS NULL OR i.usb_registration_id = @usb)
              AND (@serial::text IS NULL OR upper(i.serial_number) LIKE '%' || upper(@serial) || '%')
              AND (@op::text IS NULL OR i.operator_name ILIKE '%' || @op || '%')
            ORDER BY i.completed_at DESC LIMIT @limit", P(p, tz, ("usb", usb), ("serial", serial), ("op", op), ("limit", limit)));
    }

    public static async Task<List<Dictionary<string, object>>> LaptopListAsync(NpgsqlConnection conn, ReportPeriod p, string tz, string figure)
    {
        if (!LaptopFigures.TryGetValue(figure ?? "unique_laptops", out string filter)) throw new ArgumentException("Unknown figure.");
        return await Sql.RowsAsync(conn, null, $@"
            SELECT l.laptop_id, l.identity_key, l.identity_method, l.manufacturer, l.model, l.serial_number,
                   count(*) AS inspections, max(i.completed_at) AS last_inspected
            FROM inspections i JOIN laptops l USING (laptop_id)
            WHERE {InPeriod} AND ({filter})
            GROUP BY l.laptop_id ORDER BY count(*) DESC, max(i.completed_at) DESC", P(p, tz));
    }

    /// <summary>Total and unique per local day. Unique is counted per day, never summed.</summary>
    public static Task<List<Dictionary<string, object>>> DailyAsync(NpgsqlConnection conn, ReportPeriod p, string tz) =>
        Sql.RowsAsync(conn, null, $@"
            SELECT ((i.completed_at AT TIME ZONE @tz)::date)::text AS day, count(*) AS total_inspections,
                   count(DISTINCT i.laptop_id) AS unique_laptops, count(*) FILTER (WHERE i.laptop_id IS NULL) AS identity_unverified
            FROM inspections i WHERE {InPeriod} GROUP BY 1 ORDER BY 1", P(p, tz));

    /// <summary>
    /// Devices that need an administrator, from stored facts only: records waiting for backup for more than a day,
    /// refused uploads in the last 7 days, identity holds, low USB storage, computers waiting for approval.
    /// </summary>
    public static Task<List<Dictionary<string, object>>> AttentionAsync(NpgsqlConnection conn) => Sql.RowsAsync(conn, null, @"
        SELECT * FROM (
        SELECT d.registration_id, d.label, 'Backup waiting' AS reason,
               d.pending_records || ' record(s) not backed up; last sync ' || coalesce(to_char(d.last_sync_at AT TIME ZONE 'UTC', 'YYYY-MM-DD""T""HH24:MI:SS""Z""'), 'never') AS detail
          FROM usb_devices d WHERE d.status = 'ACTIVE' AND coalesce(d.pending_records, 0) > 0 AND (d.last_sync_at IS NULL OR d.last_sync_at < now() - interval '1 day')
        UNION ALL
        SELECT e.registration_id, d.label, 'Uploads refused',
               count(*) || ' in 7 days; last: ' || (array_agg(e.detail ORDER BY e.occurred_at DESC))[1]
          FROM usb_events e JOIN usb_devices d USING (registration_id)
         WHERE e.type = 'UPLOAD_REJECTED' AND e.occurred_at > now() - interval '7 days' GROUP BY e.registration_id, d.label
        UNION ALL
        SELECT d.registration_id, d.label, 'Identity held', d.identity_hold FROM usb_devices d WHERE d.identity_hold <> ''
        UNION ALL
        SELECT d.registration_id, d.label, 'USB storage low',
               round(d.storage_free_bytes / 1073741824.0, 1) || ' GB free of ' || round(d.storage_total_bytes / 1073741824.0, 0) || ' GB'
          FROM usb_devices d WHERE d.status = 'ACTIVE' AND d.storage_total_bytes > 0 AND d.storage_free_bytes < greatest(d.storage_total_bytes / 10, 536870912)
        UNION ALL
        SELECT i.registration_id, d.label, 'Computer waiting for approval', i.computer_name || ' ' || i.computer_model
          FROM installations i JOIN usb_devices d USING (registration_id) WHERE i.status = 'PENDING'
        ) a ORDER BY registration_id, reason");

    public static Task<List<Dictionary<string, object>>> UsbTableAsync(NpgsqlConnection conn, ReportPeriod p, string tz) =>
        Sql.RowsAsync(conn, null, $@"
            SELECT u.registration_id, u.label, u.status, u.generation, u.department, u.last_seen_at, u.last_sync_at, u.app_version, u.registered_at,
                   u.storage_free_bytes, u.storage_total_bytes, u.pending_records, u.group_id,
                   u.identity_hold, u.name_exempt, u.fingerprint_exempt, u.duplicate_note, u.hardware_fingerprint,
                   (SELECT g.name FROM usb_groups g WHERE g.group_id = u.group_id AND g.archived_at IS NULL) AS group_name,
                   count(i.inspection_id) AS inspections, count(DISTINCT i.laptop_id) AS unique_laptops,
                   count(i.inspection_id) FILTER (WHERE o.state = 'WAITING') AS pending_itms,
                   (u.last_sync_at IS NULL OR u.last_sync_at < date_trunc('day', now() AT TIME ZONE @tz) AT TIME ZONE @tz) AS not_synced_today
            FROM usb_devices u
            LEFT JOIN inspections i ON i.usb_registration_id = u.registration_id AND {InPeriod}
            {ItmsSent.Join}
            GROUP BY u.registration_id ORDER BY u.number", P(p, tz));

    public static async Task<Dictionary<string, object>> LaptopAsync(NpgsqlConnection conn, Guid laptopId, string tz)
    {
        var l = await Sql.RowsAsync(conn, null, "SELECT * FROM laptops WHERE laptop_id = @l", ("l", laptopId));
        if (l.Count == 0) return null;
        var inspections = await Sql.RowsAsync(conn, null, $@"
            SELECT i.inspection_id, i.revision, i.mode, i.outcome, i.completed_at, ((i.completed_at AT TIME ZONE @tz)::date)::text AS local_date,
                   i.usb_registration_id, i.operator_name, i.department, coalesce(o.state, 'NOT_SENT') AS itms_state
            FROM inspections i {ItmsSent.Join}
            WHERE i.laptop_id = @l AND i.is_latest ORDER BY i.completed_at", ("l", laptopId), ("tz", tz));
        var r = l[0];
        r["inspections"] = inspections.Cast<object>().ToList();
        return r;
    }

    public static async Task<Dictionary<string, object>> InspectionAsync(NpgsqlConnection conn, Guid inspectionId)
    {
        var rows = await Sql.RowsAsync(conn, null, @"SELECT inspection_id, revision, sha256, receipt_id, is_latest, mode, outcome, department, operator_name,
                 department_mismatch, department_override, performer_department, operator_employee_id, operator_employee_ref, work_category, usb_registration_id, usb_generation, laptop_id, identity_method, manufacturer, model, serial_number,
                 started_at, completed_at, received_at, clock_suspect, tool_version, test_definitions_version, itms_request_id, record_json
            FROM inspections WHERE inspection_id = @i ORDER BY revision", ("i", inspectionId));
        if (rows.Count == 0) return null;
        foreach (var r in rows)
        {
            r["tests"] = (await Sql.RowsAsync(conn, null, "SELECT test_id, name, status, mandatory FROM inspection_tests WHERE inspection_id = @i AND revision = @r ORDER BY test_id",
                ("i", inspectionId), ("r", (int)(long)r["revision"]))).Cast<object>().ToList();
            var status = await InspectionStore.RevisionStatusAsync(conn, inspectionId, r);
            r["delivery"] = status;
            // Where this revision was sent by the Laptop Tool itself: the ITMS website, its environment, and how it ended.
            r["itms_sent"] = (await Sql.RowsAsync(conn, null,
                @"SELECT s.registration_id, s.outcome, s.error_category, s.attempts, s.last_reported_at, s.environment, coalesce(n.name, s.integration_code) AS connection_name
                  FROM itms_submissions s LEFT JOIN integrations n ON n.code = s.integration_code WHERE s.request_id = @q ORDER BY s.last_reported_at DESC", ("q", Guid.Parse(Convert.ToString(r["itms_request_id"]))))).Cast<object>().ToList();
        }
        return new Dictionary<string, object> { ["inspection_id"] = inspectionId.ToString("D"), ["revisions"] = rows.Cast<object>().ToList() };
    }
}
