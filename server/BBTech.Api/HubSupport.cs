using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Help &amp; Support (2.18.0). Every signed-in person can report a problem, ask for a feature or give feedback,
/// follow their own reports, comment and say that a resolved problem is still happening. The people who may
/// change the Hub (<see cref="HubAccess.Manage"/>) read every report and handle it: status, priority, assignment,
/// an update to the reporter, an internal note. The rules are decided here, on the server, for every request:
/// a report that is not the caller's answers exactly like a number that does not exist.
/// </summary>
public static class Support
{
    public static readonly (string Code, string Label)[] Types =
    {
        ("BUG", "Bug report"), ("USB", "USB or Laptop Tool problem"), ("ACCOUNT", "Sign-in or account problem"), ("DATA", "Data problem"),
        ("FEATURE_REQUEST", "Feature request"), ("FEEDBACK", "Feedback"), ("SUGGESTION", "Suggestion"), ("OTHER", "Other"),
    };
    public static readonly (string Code, string Label)[] Urgencies = { ("normal", "Normal"), ("important", "Important"), ("blocking", "Blocking my work") };
    public static readonly (string Code, string Label)[] Statuses =
    {
        ("new", "New"), ("acknowledged", "Acknowledged"), ("investigating", "Investigating"), ("in_progress", "In progress"), ("resolved", "Resolved"),
        ("closed", "Closed"), ("reopened", "Reopened"), ("rejected", "Rejected"), ("duplicate", "Duplicate"),
    };
    public static readonly (string Code, string Label)[] Priorities = { ("low", "Low"), ("medium", "Medium"), ("high", "High"), ("critical", "Critical") };
    /// <summary>Statuses that wait for someone: what "Open" counts.</summary>
    public static readonly string[] Open = { "new", "acknowledged", "investigating", "in_progress", "reopened" };
    /// <summary>Finished: the reporter cannot comment any more (a new report is the way on).</summary>
    public static readonly string[] Final = { "closed", "rejected", "duplicate" };

    public const int SubjectMin = 3, SubjectMax = 120, DescriptionMin = 10, DescriptionMax = 5000, MessageMax = 2000;
    public const int MaxAttachments = 5, MaxAttachmentBytes = 4 * 1024 * 1024, PageSize = 25;
    public const int ReportsPerWindow = 10, MessagesPerWindow = 60, UploadsPerWindow = 30;   // per person, per ten minutes

    public static string Label((string Code, string Label)[] list, string code) => list.FirstOrDefault(x => x.Code == code).Label ?? code ?? "";
    private static bool Known((string Code, string Label)[] list, string code) => list.Any(x => x.Code == code);

    private static readonly Regex NumberRe = new("^HUB-REP-[0-9]{6,12}$", RegexOptions.CultureInvariant);
    public static string Number(string raw) { string v = (raw ?? "").Trim().ToUpperInvariant(); return NumberRe.IsMatch(v) ? v : null; }

    /// <summary>A handler corrects a mistaken status freely, but "reopened" is reached only from a finished report.</summary>
    public static bool HandlerMaySet(string from, string to) =>
        from != to && Known(Statuses, to) && (to != "reopened" || from == "resolved" || Final.Contains(from));

    public static bool MayHandle(ServerUser u) => u != null && u.MayHub(HubAccess.Manage);

    // ---------------------------------------------------------------- technical context

    private static readonly Regex PathRe = new("^/dashboard[A-Za-z0-9/_\\-.]{0,140}$", RegexOptions.CultureInvariant);

    /// <summary>A Hub page path with no query string or fragment (they may carry ids), or null.</summary>
    public static string CleanPath(string raw)
    {
        string p = (raw ?? "").Split('?', '#')[0].Trim();
        return PathRe.IsMatch(p) && !p.Contains("..", StringComparison.Ordinal) && !p.StartsWith("/dashboard/support", StringComparison.Ordinal) ? p : null;
    }

    /// <summary>Page, browser with its major version, operating system, device kind and the Hub's version. Nothing else is kept.</summary>
    public static Dictionary<string, string> Context(string userAgent, string page, string hubVersion)
    {
        string ua = userAgent ?? "";
        var o = new Dictionary<string, string>(StringComparer.Ordinal);
        if (CleanPath(page) is { } p) o["page"] = p;
        string browser = null;
        foreach (var (pattern, name) in new[] { ("Edg(?:e|A|iOS)?/([0-9]{1,4})", "Edge"), ("OPR/([0-9]{1,4})", "Opera"), ("Firefox/([0-9]{1,4})", "Firefox"), ("Chrome/([0-9]{1,4})", "Chrome"), ("Version/([0-9]{1,4})[0-9.]* .*Safari", "Safari") })
        {
            var m = Regex.Match(ua, pattern, RegexOptions.CultureInvariant);
            if (m.Success) { browser = name + " " + m.Groups[1].Value; break; }
        }
        if (browser != null) o["browser"] = browser;
        string os = ua.Contains("Windows", StringComparison.Ordinal) ? "Windows" : ua.Contains("Android", StringComparison.Ordinal) ? "Android"
            : ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal) ? "iOS"
            : ua.Contains("Mac OS X", StringComparison.Ordinal) ? "macOS" : ua.Contains("CrOS", StringComparison.Ordinal) ? "ChromeOS" : ua.Contains("Linux", StringComparison.Ordinal) ? "Linux" : null;
        if (os != null) o["os"] = os;
        if (ua.Length > 0) o["device"] = ua.Contains("iPad", StringComparison.Ordinal) || ua.Contains("Tablet", StringComparison.Ordinal) ? "tablet" : ua.Contains("Mobi", StringComparison.Ordinal) ? "phone" : "desktop";
        if (!string.IsNullOrEmpty(hubVersion)) o["hubVersion"] = hubVersion;
        return o;
    }

    public static readonly (string Key, string Label)[] ContextLabels = { ("page", "Page"), ("browser", "Browser"), ("os", "Operating system"), ("device", "Device"), ("hubVersion", "Hub version") };

    // ---------------------------------------------------------------- images

    public sealed record Upload(string FileName, byte[] Bytes);

    /// <summary>PNG, JPEG or WebP, recognised by the first bytes of the file; never by its name or what the browser called it.</summary>
    public static string Sniff(byte[] b)
    {
        if (b == null || b.Length < 12) return null;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    private static string CleanFileName(string name)
    {
        string n = Path.GetFileName((name ?? "").Replace('\\', '/'));
        n = new string(n.Where(ch => !char.IsControl(ch) && ch != '"' && ch != '<' && ch != '>').ToArray()).Trim();
        return n.Length > 120 ? n.Substring(n.Length - 120) : n;
    }

    private static string CheckUploads(IReadOnlyList<Upload> files, long already)
    {
        if (files.Count + already > MaxAttachments) return "A report can carry at most " + MaxAttachments + " images.";
        foreach (var f in files)
        {
            if (f.Bytes.Length > MaxAttachmentBytes) return "An image may be at most 4 MB. \"" + CleanFileName(f.FileName) + "\" is larger.";
            if (Sniff(f.Bytes) == null) return "Only PNG, JPEG and WebP images can be attached. \"" + CleanFileName(f.FileName) + "\" is not one of them.";
        }
        return null;
    }

    private static async Task InsertUploadAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid report, Upload f, ServerUser by)
    {
        string name = CleanFileName(f.FileName);
        await Sql.ExecAsync(c, tx,
            @"INSERT INTO support_report_attachments (report_id, mime_type, file_size, sha256, file_name, uploaded_by, uploaded_by_name, content)
              VALUES (@r, @m, @s, @h, @n, @u, @un, @b)",
            ("r", report), ("m", Sniff(f.Bytes)), ("s", f.Bytes.Length), ("h", Convert.ToHexString(SHA256.HashData(f.Bytes)).ToLowerInvariant()), ("n", name), ("u", by.UserId), ("un", by.Name), ("b", f.Bytes));
        await EventAsync(c, tx, report, by, "attachment", "public", name);
    }

    // ---------------------------------------------------------------- writing

    public sealed record Outcome(int Status, string Message, string Number = null)
    {
        public bool Ok => Status < 300;
        public static Outcome NotFound => new(404, "Report not found.");
    }

    private static Task EventAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid report, ServerUser by, string kind, string visibility, string body, string oldValue = "", string newValue = "") =>
        Sql.ExecAsync(c, tx,
            "INSERT INTO support_report_events (report_id, actor_user_id, actor_name, kind, visibility, body, old_value, new_value) VALUES (@r, @u, @n, @k, @v, @b, @o, @nv)",
            ("r", report), ("u", by.UserId), ("n", by.Name), ("k", kind), ("v", visibility), ("b", body ?? ""), ("o", oldValue ?? ""), ("nv", newValue ?? ""));

    private static async Task<bool> TooManyAsync(NpgsqlConnection c, string sql, string user, int limit) =>
        Convert.ToInt64(await Sql.ScalarAsync(c, null, sql, ("u", user)), CultureInfo.InvariantCulture) >= limit;

    private static string Clean(string v) => (v ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "").Trim();

    public static async Task<Outcome> CreateAsync(NpgsqlConnection c, ServerUser by, string type, string subject, string description, string urgency,
        Dictionary<string, string> context, Guid? clientRequest, IReadOnlyList<Upload> files, HubEmail mail = null)
    {
        subject = Regex.Replace(Clean(subject), "\\s+", " "); description = Clean(description);
        if (!Known(Types, type)) return new(400, "Choose what the report is about.");
        if (!Known(Urgencies, urgency)) urgency = "normal";
        if (subject.Length < SubjectMin || subject.Length > SubjectMax) return new(400, "The subject needs " + SubjectMin + " to " + SubjectMax + " characters.");
        if (description.Length < DescriptionMin || description.Length > DescriptionMax) return new(400, "The description needs " + DescriptionMin + " to " + DescriptionMax + " characters.");
        if (CheckUploads(files, 0) is { } bad) return new(400, bad);
        if (clientRequest.HasValue)
        {
            // The same form sent twice (a double click, a reload): the report it already made.
            var was = await Sql.RowsAsync(c, null, "SELECT report_number, owner_user_id FROM support_reports WHERE client_request_id = @k", ("k", clientRequest.Value));
            if (was.Count > 0) return (string)was[0]["owner_user_id"] == by.UserId ? new(200, "", (string)was[0]["report_number"]) : new(400, "This form was already used. Open a new one.");
        }
        if (await TooManyAsync(c, "SELECT count(*) FROM support_reports WHERE owner_user_id = @u AND created_at > now() - interval '10 minutes'", by.UserId, ReportsPerWindow))
            return new(429, "You sent many reports in a short time. Wait a few minutes and try again.");
        if (files.Count > 0 && await TooManyAsync(c, "SELECT count(*) FROM support_report_attachments WHERE uploaded_by = @u AND created_at > now() - interval '10 minutes'", by.UserId, UploadsPerWindow))
            return new(429, "You uploaded many images in a short time. Wait a few minutes and try again.");
        await using var tx = await c.BeginTransactionAsync();
        var row = (await Sql.RowsAsync(c, tx,
            @"INSERT INTO support_reports (owner_user_id, reporter_name, reporter_role, type, subject, description, urgency, context, client_request_id)
              VALUES (@u, @n, @r, @t, @s, @d, @g, @c::jsonb, @k) RETURNING id, report_number",
            ("u", by.UserId), ("n", by.Name), ("r", by.Role ?? ""), ("t", type), ("s", subject), ("d", description), ("g", urgency),
            ("c", JsonSerializer.Serialize(context ?? new Dictionary<string, string>())), ("k", clientRequest.HasValue ? (object)clientRequest.Value : null)))[0];
        var id = Guid.Parse((string)row["id"]); string number = (string)row["report_number"];
        await EventAsync(c, tx, id, by, "submitted", "public", "");
        foreach (var f in files) await InsertUploadAsync(c, tx, id, f, by);
        await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_CREATED", number, "", Label(Types, type), files.Count == 0 ? "" : files.Count + " image(s)", null);
        await NotifyHandlersAsync(c, tx, mail, by, number, type, urgency, subject, description);
        await tx.CommitAsync();
        return new(201, "Report " + number + " was sent. You can follow it here.", number);
    }

    public const string EmailKind = "SUPPORT_REPORT";
    public const int EmailRecipientsMax = 25, EmailExcerpt = 600;

    /// <summary>
    /// 2.18.1: a new report is announced by email to the people who handle reports and have a confirmed address,
    /// except the person who sent it. One queued message each, saved with the report (so a repeated submission,
    /// which makes no second report, makes no second email). Nothing is queued when email is not set up, and a
    /// problem here never loses the report. Images are not attached: they stay in the Hub behind sign-in.
    /// </summary>
    private static async Task NotifyHandlersAsync(NpgsqlConnection c, NpgsqlTransaction tx, HubEmail mail, ServerUser by, string number, string type, string urgency, string subject, string description)
    {
        if (mail == null || !mail.Available) return;
        await tx.SaveAsync("support_mail");
        try
        {
            var people = await Sql.RowsAsync(c, tx,
                @"SELECT u.user_id, u.name, a.email FROM users u JOIN roles r ON r.code = u.role_code JOIN hub_accounts a ON a.user_id = u.user_id
                  WHERE u.active AND u.deleted_at IS NULL AND a.email IS NOT NULL AND a.sign_in_enabled AND u.user_id <> @me
                    AND (r.code = 'Super Admin' OR (r.is_admin AND EXISTS (SELECT 1 FROM hub_role_access x WHERE x.role_code = r.code AND x.access_code = 'MANAGE')))
                  ORDER BY u.user_id LIMIT " + EmailRecipientsMax, ("me", by.UserId));
            foreach (var p in people)
                await mail.QueueAsync(c, tx, EmailKind, (string)p["user_id"], (string)p["email"], NewReportEmail((string)p["name"], by.Name, number, type, urgency, subject, description, mail.Url("/dashboard/support/" + number)));
            await tx.ReleaseAsync("support_mail");
        }
        catch (Exception ex) when (ex is PostgresException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            await tx.RollbackAsync("support_mail");   // the report is kept; only the email is given up
        }
    }

    public static (string Subject, string Text, string Html) NewReportEmail(string to, string reporter, string number, string type, string urgency, string subject, string description, string url)
    {
        string flag = urgency == "blocking" ? "[Blocking] " : urgency == "important" ? "[Important] " : "";
        string excerpt = description.Length > EmailExcerpt ? description.Substring(0, EmailExcerpt) + "…" : description;
        return EmailTemplates.Build(flag + number + ": " + subject, "Hello " + to + ",", new[]
        {
            reporter + " sent a new Help & Support report.",
            "About: " + Label(Types, type) + " · Urgency: " + Label(Urgencies, urgency),
            "Subject: " + subject,
            excerpt,
            "You get this message because you handle Help & Support reports in the Inspection Hub. Screenshots are in the report.",
        }, "Open the report", url);
    }

    /// <summary>The report, when the caller may read it: their own, or any for a handler. Null otherwise, whatever the reason.</summary>
    public static async Task<Dictionary<string, object>> FindAsync(NpgsqlConnection c, NpgsqlTransaction tx, string number, ServerUser by, bool forUpdate = false)
    {
        string n = Number(number);
        if (n == null || by == null) return null;
        var rows = await Sql.RowsAsync(c, tx, "SELECT * FROM support_reports WHERE report_number = @n AND (@h OR owner_user_id = @u)" + (forUpdate ? " FOR UPDATE" : ""),
            ("n", n), ("h", MayHandle(by)), ("u", by.UserId));
        return rows.Count == 0 ? null : rows[0];
    }

    private static Task TouchAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, bool visibleToReporter, bool byOwner) =>
        Sql.ExecAsync(c, tx,
            "UPDATE support_reports SET updated_at = now(), public_updated_at = CASE WHEN @p THEN now() ELSE public_updated_at END, owner_seen_at = CASE WHEN @o THEN now() ELSE owner_seen_at END WHERE id = @id",
            ("p", visibleToReporter), ("o", byOwner), ("id", id));

    /// <summary>A comment from the reporter, or from a handler an update to the reporter or an internal note; an image may come with it.</summary>
    public static async Task<Outcome> MessageAsync(NpgsqlConnection c, ServerUser by, string number, string body, bool internalNote, Upload file)
    {
        body = Clean(body);
        await using var tx = await c.BeginTransactionAsync();
        var r = await FindAsync(c, tx, number, by, true);
        if (r == null) return Outcome.NotFound;
        bool handler = MayHandle(by), owner = (string)r["owner_user_id"] == by.UserId;
        var id = Guid.Parse((string)r["id"]); string n = (string)r["report_number"];
        if (!handler && Final.Contains((string)r["status"])) return new(409, "This report is finished. Send a new report if you need more help.", n);
        if (body.Length == 0 && file == null) return new(400, "Write a message or choose an image.", n);
        if (body.Length > MessageMax) return new(400, "A message can be at most " + MessageMax + " characters.", n);
        bool note = handler && internalNote;
        if (file != null)
        {
            if (note) return new(400, "An image is shown to the reporter, so it cannot be part of an internal note.", n);
            long have = Convert.ToInt64(await Sql.ScalarAsync(c, tx, "SELECT count(*) FROM support_report_attachments WHERE report_id = @r", ("r", id)), CultureInfo.InvariantCulture);
            if (CheckUploads(new[] { file }, have) is { } bad) return new(400, bad, n);
            if (await TooManyAsync(c, "SELECT count(*) FROM support_report_attachments WHERE uploaded_by = @u AND created_at > now() - interval '10 minutes'", by.UserId, UploadsPerWindow))
                return new(429, "You uploaded many images in a short time. Wait a few minutes and try again.", n);
        }
        if (body.Length > 0 && await TooManyAsync(c, "SELECT count(*) FROM support_report_events WHERE actor_user_id = @u AND kind IN ('comment', 'update', 'note') AND at > now() - interval '10 minutes'", by.UserId, MessagesPerWindow))
            return new(429, "You sent many messages in a short time. Wait a few minutes and try again.", n);
        string kind = note ? "note" : handler ? "update" : "comment";
        if (body.Length > 0) await EventAsync(c, tx, id, by, kind, note ? "internal" : "public", body);
        if (file != null) await InsertUploadAsync(c, tx, id, file, by);
        await TouchAsync(c, tx, id, !note, owner);
        await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_MESSAGE", n, "", note ? "internal note" : handler ? "update to the reporter" : "comment", file == null ? "" : "with an image", null);
        await tx.CommitAsync();
        return new(200, note ? "The internal note was added." : file != null && body.Length == 0 ? "The image was added." : "Your message was added.", n);
    }

    /// <summary>The reporter's only status action: "still happening" on a resolved report, with a reason.</summary>
    public static async Task<Outcome> ReopenAsync(NpgsqlConnection c, ServerUser by, string number, string reason)
    {
        reason = Clean(reason);
        await using var tx = await c.BeginTransactionAsync();
        var r = await FindAsync(c, tx, number, by, true);
        if (r == null || (string)r["owner_user_id"] != by.UserId) return Outcome.NotFound;
        string n = (string)r["report_number"];
        if ((string)r["status"] != "resolved") return new(409, "Only a resolved report can be reopened.", n);
        if (reason.Length == 0 || reason.Length > MessageMax) return new(400, "Say what is still happening (at most " + MessageMax + " characters).", n);
        var id = Guid.Parse((string)r["id"]);
        await Sql.ExecAsync(c, tx, "UPDATE support_reports SET status = 'reopened', resolved_at = NULL WHERE id = @id", ("id", id));
        await EventAsync(c, tx, id, by, "status", "public", reason, "resolved", "reopened");
        await TouchAsync(c, tx, id, true, true);
        await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_STATUS", n, "Resolved", "Reopened", "by the reporter", null);
        await tx.CommitAsync();
        return new(200, "The report was reopened.", n);
    }

    /// <summary>People a report can be assigned to: active people who may change the Hub.</summary>
    public static Task<List<Dictionary<string, object>>> HandlersAsync(NpgsqlConnection c, NpgsqlTransaction tx = null) => Sql.RowsAsync(c, tx,
        @"SELECT u.user_id, u.name FROM users u JOIN roles r ON r.code = u.role_code
          WHERE u.active AND u.deleted_at IS NULL
            AND (r.code = 'Super Admin' OR (r.is_admin AND EXISTS (SELECT 1 FROM hub_role_access a WHERE a.role_code = r.code AND a.access_code = 'MANAGE')))
          ORDER BY u.name, u.user_id");

    /// <summary>Status, priority and assignment as the handler's form sent them; each change is one event. Handlers only.</summary>
    public static async Task<Outcome> ManageAsync(NpgsqlConnection c, ServerUser by, string number, string status, string priority, string assignee, string duplicateOf)
    {
        if (!MayHandle(by)) return Outcome.NotFound;
        await using var tx = await c.BeginTransactionAsync();
        var r = await FindAsync(c, tx, number, by, true);
        if (r == null) return Outcome.NotFound;
        var id = Guid.Parse((string)r["id"]); string n = (string)r["report_number"];
        string was = (string)r["status"], wasPriority = r["priority"] as string ?? "", wasAssignee = r["assigned_user_id"] as string ?? "", wasDuplicate = r["duplicate_of"] as string ?? "";
        status = string.IsNullOrEmpty(status) ? was : status; priority ??= ""; assignee ??= "";
        int changes = 0; bool seen = false;

        string original = wasDuplicate;
        if (status == "duplicate")
        {
            original = Number(duplicateOf);
            if (original == null) return new(400, "A duplicate needs the number of the original report (HUB-REP-000000).", n);
            if (original == n) return new(400, "A report cannot be a duplicate of itself.", n);
            if (await Sql.ScalarAsync(c, tx, "SELECT 1 FROM support_reports WHERE report_number = @n", ("n", original)) == null) return new(400, "There is no report " + original + ".", n);
        }
        if (status != was || (status == "duplicate" && original != wasDuplicate))
        {
            if (status != was && !HandlerMaySet(was, status)) return new(409, Label(Statuses, was) + " cannot become " + Label(Statuses, status) + ".", n);
            await Sql.ExecAsync(c, tx,
                @"UPDATE support_reports SET status = @s, duplicate_of = @d,
                         resolved_at = CASE WHEN @s = 'resolved' THEN now() WHEN @s IN ('closed', 'rejected', 'duplicate') THEN resolved_at ELSE NULL END,
                         closed_at = CASE WHEN @s = 'closed' THEN now() ELSE NULL END WHERE id = @id",
                ("s", status), ("d", status == "duplicate" ? original : null), ("id", id));
            await EventAsync(c, tx, id, by, "status", "public", status == "duplicate" ? "Original: " + original : "", was, status);
            await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_STATUS", n, Label(Statuses, was), Label(Statuses, status), status == "duplicate" ? "of " + original : "", null);
            changes++; seen = true;
        }
        if (priority != wasPriority)
        {
            if (priority.Length > 0 && !Known(Priorities, priority)) return new(400, "Unknown priority.", n);
            await Sql.ExecAsync(c, tx, "UPDATE support_reports SET priority = @p WHERE id = @id", ("p", priority.Length == 0 ? null : priority), ("id", id));
            await EventAsync(c, tx, id, by, "priority", "internal", "", wasPriority, priority);
            await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_PRIORITY", n, Label(Priorities, wasPriority), Label(Priorities, priority), "", null);
            changes++;
        }
        if (assignee != wasAssignee)
        {
            string name = "";
            if (assignee.Length > 0)
            {
                // Whatever the form offered, the person must be able to handle reports now.
                var person = (await HandlersAsync(c, tx)).FirstOrDefault(h => (string)h["user_id"] == assignee);
                if (person == null) return new(400, "That person cannot handle reports.", n);
                name = (string)person["name"];
            }
            await Sql.ExecAsync(c, tx, "UPDATE support_reports SET assigned_user_id = @a, assigned_name = @n WHERE id = @id", ("a", assignee.Length == 0 ? null : assignee), ("n", name), ("id", id));
            await EventAsync(c, tx, id, by, "assignment", "internal", "", r["assigned_name"] as string ?? "", name);
            await ServerAudit.WriteAsync(c, tx, by.UserId, by.Name, "SUPPORT_REPORT_ASSIGNED", n, r["assigned_name"] as string ?? "", name, "", null);
            changes++;
        }
        if (changes == 0) return new(200, "Nothing was changed.", n);
        await TouchAsync(c, tx, id, seen, false);
        await tx.CommitAsync();
        return new(200, "Saved.", n);
    }

    // ---------------------------------------------------------------- reading

    public static Task<List<Dictionary<string, object>>> EventsAsync(NpgsqlConnection c, Guid report, bool handler) => Sql.RowsAsync(c, null,
        "SELECT kind, visibility, actor_user_id, actor_name, at, body, old_value, new_value FROM support_report_events WHERE report_id = @r AND (@h OR visibility = 'public') ORDER BY seq",
        ("r", report), ("h", handler));

    public static Task<List<Dictionary<string, object>>> AttachmentsAsync(NpgsqlConnection c, Guid report) => Sql.RowsAsync(c, null,
        "SELECT id, file_name, mime_type, file_size, uploaded_by_name, created_at FROM support_report_attachments WHERE report_id = @r ORDER BY created_at, id", ("r", report));

    /// <summary>An image, when the caller may read its report. Null otherwise: the same answer as an id that does not exist.</summary>
    public static async Task<(string Mime, byte[] Bytes)?> AttachmentAsync(NpgsqlConnection c, Guid id, ServerUser by)
    {
        await using var cmd = Sql.Cmd(c, null,
            @"SELECT a.mime_type, a.content, a.sha256 FROM support_report_attachments a JOIN support_reports r ON r.id = a.report_id
              WHERE a.id = @id AND (@h OR r.owner_user_id = @u)", ("id", id), ("h", MayHandle(by)), ("u", by.UserId));
        await using var rd = await cmd.ExecuteReaderAsync();
        if (!await rd.ReadAsync()) return null;
        var bytes = (byte[])rd.GetValue(1);
        // What is served is what was stored: a file that no longer matches its hash is not sent.
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == rd.GetString(2) ? (rd.GetString(0), bytes) : null;
    }

    public static Task<List<Dictionary<string, object>>> MineAsync(NpgsqlConnection c, string user, int page) => Sql.RowsAsync(c, null,
        @"SELECT report_number, subject, type, status, created_at, updated_at, public_updated_at > owner_seen_at AS updated, count(*) OVER () AS total,
                 count(*) FILTER (WHERE status = ANY(@open)) OVER () AS open, count(*) FILTER (WHERE status = 'resolved') OVER () AS resolved,
                 count(*) FILTER (WHERE public_updated_at > owner_seen_at) OVER () AS news
          FROM support_reports WHERE owner_user_id = @u ORDER BY created_at DESC LIMIT @l OFFSET @o",
        ("u", user), ("open", Open), ("l", PageSize), ("o", (Math.Max(1, page) - 1) * PageSize));

    public sealed record Filter(string Status, string Type, string Priority, string Assignee, string Query, int Page);

    public static Task<List<Dictionary<string, object>>> AllAsync(NpgsqlConnection c, Filter f)
    {
        string q = (f.Query ?? "").Trim();
        if (q.Length > 100) q = q.Substring(0, 100);
        string like = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return Sql.RowsAsync(c, null,
            @"SELECT report_number, subject, type, status, urgency, priority, assigned_name, reporter_name, updated_at, count(*) OVER () AS total
              FROM support_reports
              WHERE (@st = '' OR (@st = 'open' AND status = ANY(@open)) OR status = @st)
                AND (@ty = '' OR type = @ty)
                AND (@pr = '' OR (@pr = 'none' AND priority IS NULL) OR priority = @pr)
                AND (@as = '' OR (@as = 'none' AND assigned_user_id IS NULL) OR assigned_user_id = @as)
                AND (@q = '' OR report_number = @qn OR subject ILIKE @like OR description ILIKE @like OR reporter_name ILIKE @like)
              ORDER BY updated_at DESC, report_seq DESC LIMIT @l OFFSET @o",
            ("st", f.Status), ("open", Open), ("ty", f.Type), ("pr", f.Priority), ("as", f.Assignee), ("q", q), ("qn", Number(q) ?? ""), ("like", like),
            ("l", PageSize), ("o", (Math.Max(1, f.Page) - 1) * PageSize));
    }

    public static async Task<Dictionary<string, object>> CountsAsync(NpgsqlConnection c) => (await Sql.RowsAsync(c, null,
        @"SELECT count(*) FILTER (WHERE status = ANY(@open)) AS open, count(*) FILTER (WHERE status = ANY(@open) AND assigned_user_id IS NULL) AS unassigned,
                 count(*) FILTER (WHERE status = ANY(@open) AND urgency = 'blocking') AS blocking, count(*) FILTER (WHERE status = 'resolved') AS resolved, count(*) AS total
          FROM support_reports", ("open", Open)))[0];

    public static Task SeenAsync(NpgsqlConnection c, Guid report) =>
        Sql.ExecAsync(c, null, "UPDATE support_reports SET owner_seen_at = now() WHERE id = @id AND public_updated_at > owner_seen_at", ("id", report));
}

/// <summary>The Help &amp; Support pages. Plain server-rendered HTML in the Hub's own page shell; every form works without scripts.</summary>
public static class SupportPages
{
    private static string E(object v) => System.Net.WebUtility.HtmlEncode(v?.ToString() ?? "");
    private static string U(string v) => Uri.EscapeDataString(v ?? "");
    private static string S(Dictionary<string, object> r, string k) => r.GetValueOrDefault(k) as string ?? "";
    private static long L(object v) => v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
    private const string Root = "/dashboard/support";

    /// <summary>The page a person came from, carried in ?at= so the report can say where the problem was seen.</summary>
    public static string AtOf(string pathAndQuery)
    {
        int q = (pathAndQuery ?? "").IndexOf('?');
        if (q < 0) return null;
        foreach (string part in pathAndQuery.Substring(q + 1).Split('&'))
            if (part.StartsWith("at=", StringComparison.Ordinal)) return Support.CleanPath(Uri.UnescapeDataString(part.Substring(3)));
        return null;
    }

    private static string Flash(string message, bool good) =>
        string.IsNullOrEmpty(message) ? "" : "<p class=\"" + (good ? "good" : "bad") + "\" role=\"status\">" + E(message) + "</p>";

    public static string StatusPill(string status) =>
        "<span class=\"pill st-" + E(status) + (status is "resolved" or "closed" ? " ok" : status is "new" or "reopened" ? " warn" : status == "rejected" ? " bad" : "") + "\">" + E(Support.Label(Support.Statuses, status)) + "</span>";

    private static string UrgencyPill(string urgency) => urgency == "blocking" ? "<span class=\"pill bad\">Blocking</span>" : urgency == "important" ? "<span class=\"pill warn\">Important</span>" : "<span class=\"muted\">Normal</span>";

    private static string PriorityText(string p) => string.IsNullOrEmpty(p) ? "<span class=\"muted\">not set</span>"
        : p is "critical" or "high" ? "<span class=\"pill " + (p == "critical" ? "bad" : "warn") + "\">" + E(Support.Label(Support.Priorities, p)) + "</span>" : E(Support.Label(Support.Priorities, p));

    private static string Options((string Code, string Label)[] list, string selected, string first = null)
    {
        var sb = new StringBuilder();
        if (first != null) sb.Append("<option value=\"\">").Append(E(first)).Append("</option>");
        foreach (var (code, label) in list) sb.Append("<option value=\"").Append(E(code)).Append('"').Append(code == selected ? " selected" : "").Append('>').Append(E(label)).Append("</option>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- my reports

    public static string Mine(List<Dictionary<string, object>> rows, int page, string at, string message, bool good, string tz, bool handler)
    {
        string newHref = Root + "/new" + (at == null ? "" : "?at=" + U(at));
        var sb = new StringBuilder("<h2>Help &amp; Support</h2><p class=\"lead\">Report a problem, ask for a feature or tell us what could be better. Every report gets a number, and you can follow it here until it is solved.</p>");
        sb.Append(Flash(message, good));
        long total = rows.Count == 0 ? 0 : L(rows[0]["total"]), open = rows.Count == 0 ? 0 : L(rows[0]["open"]), resolved = rows.Count == 0 ? 0 : L(rows[0]["resolved"]), news = rows.Count == 0 ? 0 : L(rows[0]["news"]);
        sb.Append("<div class=\"suphead\"><div class=\"kv\"><div><b>").Append(open).Append("</b><span>Open</span></div><div class=\"g\"><b>").Append(resolved).Append("</b><span>Resolved</span></div><div")
          .Append(news > 0 ? " class=\"w\"" : "").Append("><b>").Append(news).Append("</b><span>With news for you</span></div><div><b>").Append(total).Append("</b><span>All my reports</span></div></div>")
          .Append("<a class=\"btn primary\" href=\"").Append(E(newHref)).Append("\">").Append(HubIcons.Svg("plus", 16)).Append("New report</a></div>");
        if (rows.Count == 0)
            return sb.Append("<div class=\"empty\">").Append(page > 1 ? "No reports on this page." : "You have not sent a report yet. <a href=\"" + E(newHref) + "\">Send the first one</a>.").Append("</div>").ToString();
        sb.Append("<div class=\"tablewrap\"><table class=\"support\"><thead><tr><th scope=\"col\">Report</th><th scope=\"col\">Subject</th><th scope=\"col\">About</th><th scope=\"col\">Status</th><th scope=\"col\">Sent</th><th scope=\"col\">Last change</th></tr></thead><tbody>");
        foreach (var r in rows)
            sb.Append("<tr><td class=\"nowrap\"><a href=\"").Append(Root).Append('/').Append(E(r["report_number"])).Append("\"><b>").Append(E(r["report_number"])).Append("</b></a></td><td class=\"subject\">")
              .Append(E(r["subject"])).Append(r["updated"] is true ? " <span class=\"pill warn\">Updated</span>" : "").Append("</td><td class=\"nowrap\">").Append(E(Support.Label(Support.Types, S(r, "type")))).Append("</td><td>")
              .Append(StatusPill(S(r, "status"))).Append("</td><td class=\"nowrap\">").Append(E(HubTime.Show(r["created_at"], tz, "d MMM yyyy"))).Append("</td><td class=\"nowrap\">").Append(E(HubTime.Show(r["updated_at"], tz))).Append("</td></tr>");
        sb.Append("</tbody></table></div>").Append(HardwarePages.Pager(Root, page, Support.PageSize, rows.Count, total));
        if (handler) sb.Append("<p class=\"muted\">These are the reports you sent yourself. Everyone's reports are under <a href=\"").Append(Root).Append("/all\">All reports</a>.</p>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- new report

    public sealed record Draft(string Type = "", string Subject = "", string Description = "", string Urgency = "normal", string At = null, string RequestId = null);

    public static string New(string csrf, Draft d, string error)
    {
        var sb = new StringBuilder("<h2>New report</h2><p class=\"lead\">Say what happened and what you expected. A screenshot helps. You get a number and can follow the report under My reports.</p>");
        sb.Append(Flash(error, false));
        sb.Append("<form method=\"post\" action=\"").Append(Root).Append("/new\" enctype=\"multipart/form-data\" class=\"block supform\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
          .Append("<input type=\"hidden\" name=\"request_id\" value=\"").Append(E(d.RequestId ?? Guid.NewGuid().ToString())).Append("\"><input type=\"hidden\" name=\"at\" value=\"").Append(E(d.At ?? "")).Append("\">");
        sb.Append("<label>What is it about <select name=\"type\" required>").Append(Options(Support.Types, d.Type, "Choose…")).Append("</select></label>");
        sb.Append("<label>How urgent is it <select name=\"urgency\">").Append(Options(Support.Urgencies, d.Urgency)).Append("</select></label>");
        sb.Append("<label class=\"wide\">Subject <input name=\"subject\" required minlength=\"").Append(Support.SubjectMin).Append("\" maxlength=\"").Append(Support.SubjectMax).Append("\" autocomplete=\"off\" placeholder=\"One line: what is wrong or what you would like\" value=\"").Append(E(d.Subject)).Append("\"></label>");
        sb.Append("<label class=\"wide\">Description <textarea class=\"text\" name=\"description\" rows=\"8\" required minlength=\"").Append(Support.DescriptionMin).Append("\" maxlength=\"").Append(Support.DescriptionMax)
          .Append("\" placeholder=\"What did you do, what happened, and what did you expect? For a laptop or USB, add its serial number or USB name.\">").Append(E(d.Description)).Append("</textarea></label>");
        sb.Append("<label class=\"wide\">Screenshots or photos <input type=\"file\" name=\"images\" accept=\"image/png,image/jpeg,image/webp\" multiple data-max-files=\"").Append(Support.MaxAttachments).Append("\" data-max-bytes=\"").Append(Support.MaxAttachmentBytes)
          .Append("\"><span class=\"hint\">Optional. Up to ").Append(Support.MaxAttachments).Append(" images (PNG, JPEG or WebP), 4 MB each.</span></label>");
        if (d.At != null) sb.Append("<p class=\"muted wide\">Sent with the report: the page you came from (").Append(E(d.At)).Append("), your browser and the Hub version. Nothing else.</p>");
        else sb.Append("<p class=\"muted wide\">Sent with the report: your browser and the Hub version. Nothing else.</p>");
        sb.Append("<div class=\"wide supacts\"><button type=\"submit\" class=\"primary\" data-busy=\"Sending…\">Send report</button><a class=\"btn\" href=\"").Append(Root).Append("\">Cancel</a></div></form>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- all reports

    public static string All(List<Dictionary<string, object>> rows, Dictionary<string, object> counts, Support.Filter f, List<Dictionary<string, object>> handlers, string tz, string me)
    {
        var sb = new StringBuilder("<h2>All reports</h2><p class=\"lead\">Every report people sent from the Hub. Open one to answer it, set its status and priority, or assign it.</p>");
        sb.Append("<div class=\"kv\"><a href=\"").Append(Root).Append("/all\"><b>").Append(L(counts["open"])).Append("</b><span>Open</span></a><a class=\"").Append(L(counts["unassigned"]) > 0 ? "w" : "").Append("\" href=\"").Append(Root).Append("/all?assignee=none\"><b>")
          .Append(L(counts["unassigned"])).Append("</b><span>Open, not assigned</span></a><div class=\"").Append(L(counts["blocking"]) > 0 ? "b" : "").Append("\"><b>").Append(L(counts["blocking"])).Append("</b><span>Open, blocking work</span></div><a class=\"g\" href=\"")
          .Append(Root).Append("/all?status=resolved\"><b>").Append(L(counts["resolved"])).Append("</b><span>Resolved</span></a><a href=\"").Append(Root).Append("/all?status=all\"><b>").Append(L(counts["total"])).Append("</b><span>All</span></a></div>");
        var statuses = new[] { ("open", "Open") }.Concat(Support.Statuses).Append(("all", "Every status")).ToArray();
        var people = new[] { ("", "Anyone"), ("none", "Not assigned") }.Concat(handlers.Select(h => ((string)h["user_id"], (string)h["user_id"] == me ? (string)h["name"] + " (me)" : (string)h["name"]))).ToArray();
        sb.Append("<form class=\"filters supfilters\" method=\"get\" action=\"").Append(Root).Append("/all\" role=\"search\">")
          .Append("<label>Find <input type=\"search\" name=\"q\" maxlength=\"100\" placeholder=\"Number, subject or person\" value=\"").Append(E(f.Query)).Append("\"></label>")
          .Append("<label>Status <select name=\"status\">").Append(Options(statuses, f.Status.Length == 0 ? "all" : f.Status)).Append("</select></label>")
          .Append("<label>About <select name=\"type\">").Append(Options(Support.Types, f.Type, "Everything")).Append("</select></label>")
          .Append("<label>Priority <select name=\"priority\">").Append(Options(new[] { ("none", "Not set") }.Concat(Support.Priorities).ToArray(), f.Priority, "Any")).Append("</select></label>")
          .Append("<label>Assigned to <select name=\"assignee\">").Append(Options(people, f.Assignee)).Append("</select></label><button type=\"submit\">Show</button></form>");
        if (rows.Count == 0) return sb.Append("<div class=\"empty\">No report matches. <a href=\"").Append(Root).Append("/all?status=all\">Show every report</a>.</div>").ToString();
        sb.Append("<div class=\"tablewrap\"><table class=\"support\"><thead><tr><th scope=\"col\">Report</th><th scope=\"col\">Subject</th><th scope=\"col\">From</th><th scope=\"col\">Status</th><th scope=\"col\">Urgency</th><th scope=\"col\">Priority</th><th scope=\"col\">Assigned to</th><th scope=\"col\">Last change</th></tr></thead><tbody>");
        foreach (var r in rows)
            sb.Append("<tr><td class=\"nowrap\"><a href=\"").Append(Root).Append('/').Append(E(r["report_number"])).Append("\"><b>").Append(E(r["report_number"])).Append("</b></a></td><td class=\"subject\">").Append(E(r["subject"]))
              .Append("<br><span class=\"muted\">").Append(E(Support.Label(Support.Types, S(r, "type")))).Append("</span></td><td class=\"nowrap\">").Append(E(r["reporter_name"])).Append("</td><td>").Append(StatusPill(S(r, "status"))).Append("</td><td>")
              .Append(UrgencyPill(S(r, "urgency"))).Append("</td><td>").Append(PriorityText(S(r, "priority"))).Append("</td><td>").Append(S(r, "assigned_name").Length == 0 ? "<span class=\"muted\">nobody</span>" : E(r["assigned_name"]))
              .Append("</td><td class=\"nowrap\">").Append(E(HubTime.Show(r["updated_at"], tz))).Append("</td></tr>");
        string query = "status=" + U(f.Status.Length == 0 ? "all" : f.Status) + "&type=" + U(f.Type) + "&priority=" + U(f.Priority) + "&assignee=" + U(f.Assignee) + "&q=" + U(f.Query);
        return sb.Append("</tbody></table></div>").Append(HardwarePages.Pager(Root + "/all?" + query, f.Page, Support.PageSize, rows.Count, L(rows[0]["total"]))).ToString();
    }

    // ---------------------------------------------------------------- one report

    private static string EventLine(Dictionary<string, object> e, string tz, bool handlerView, string ownerId)
    {
        string kind = S(e, "kind"), who = S(e, "actor_name"), body = S(e, "body"), from = S(e, "old_value"), to = S(e, "new_value");
        bool byReporter = S(e, "actor_user_id") == ownerId;
        string what = kind switch
        {
            "submitted" => "sent the report",
            "status" => to == "reopened" && byReporter ? "said it is still happening" : "set the status to <b>" + E(Support.Label(Support.Statuses, to)) + "</b>",
            "priority" => to.Length == 0 ? "removed the priority" : "set the priority to <b>" + E(Support.Label(Support.Priorities, to)) + "</b>",
            "assignment" => to.Length == 0 ? "removed the assignment" : "assigned the report to <b>" + E(to) + "</b>",
            "comment" => "wrote",
            "update" => "answered",
            "note" => "added an internal note",
            "attachment" => "added an image" + (body.Length > 0 ? ": " + E(body) : ""),
            _ => E(kind),
        };
        string text = kind == "attachment" || body.Length == 0 ? "" : "<div class=\"evbody\">" + E(body) + "</div>";
        bool isInternal = S(e, "visibility") == "internal";
        return "<li class=\"ev ev-" + E(kind) + (isInternal ? " internal" : "") + "\"><span class=\"avatar\" aria-hidden=\"true\">" + E(DashboardPages.Initials(who)) + "</span><div class=\"evmain\"><div class=\"evhead\"><b>" + E(who) + "</b> " + what +
               (isInternal && handlerView ? " <span class=\"pill\">Internal</span>" : "") + "<time>" + E(HubTime.Show(e["at"], tz)) + "</time></div>" + text + "</div></li>";
    }

    public static string Detail(string csrf, Dictionary<string, object> r, List<Dictionary<string, object>> events, List<Dictionary<string, object>> files, List<Dictionary<string, object>> handlers,
        ServerUser me, string tz, string message, bool good)
    {
        bool handler = Support.MayHandle(me), owner = S(r, "owner_user_id") == me.UserId;
        string number = S(r, "report_number"), status = S(r, "status"), action = Root + "/" + number;
        bool final = Support.Final.Contains(status), maySay = handler || !final;
        var sb = new StringBuilder("<h2>").Append(E(number)).Append("</h2><p class=\"lead\">").Append(E(r["subject"])).Append("</p>").Append(Flash(message, good));
        sb.Append("<p class=\"supback\"><a href=\"").Append(handler && !owner ? Root + "/all" : Root).Append("\">").Append(handler && !owner ? "‹ All reports" : "‹ My reports").Append("</a></p>");
        sb.Append("<div class=\"supgrid\"><div class=\"supmain\">");

        // What was reported.
        sb.Append("<section class=\"card\"><h3>What was reported</h3><div class=\"suptext\">").Append(E(r["description"])).Append("</div>");
        if (files.Count > 0)
        {
            sb.Append("<div class=\"supimgs\">");
            foreach (var f in files)
                sb.Append("<a href=\"").Append(Root).Append("/attachments/").Append(E(f["id"])).Append("\" target=\"_blank\" rel=\"noopener\" title=\"").Append(E(S(f, "file_name").Length == 0 ? "Image" : f["file_name"])).Append(", from ").Append(E(f["uploaded_by_name"]))
                  .Append("\"><img src=\"").Append(Root).Append("/attachments/").Append(E(f["id"])).Append("\" alt=\"").Append(E(S(f, "file_name").Length == 0 ? "Attached image" : f["file_name"])).Append("\" loading=\"lazy\" width=\"160\" height=\"120\"></a>");
            sb.Append("</div>");
        }
        sb.Append("</section>");

        // The timeline.
        sb.Append("<section class=\"card\"><h3>What happened so far</h3><ol class=\"timeline\">");
        foreach (var e in events) sb.Append(EventLine(e, tz, handler, S(r, "owner_user_id")));
        sb.Append("</ol></section>");

        // Reply.
        if (maySay)
        {
            sb.Append("<section class=\"card\"><h3>").Append(handler ? "Answer" : "Add a comment").Append("</h3><form method=\"post\" action=\"").Append(action).Append("/message\" enctype=\"multipart/form-data\" class=\"block supform\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
              .Append("<label class=\"wide\">Message <textarea class=\"text\" name=\"body\" rows=\"4\" maxlength=\"").Append(Support.MessageMax).Append("\" placeholder=\"").Append(handler ? "What you found, what was done, or what you need to know" : "More details, or an answer to a question").Append("\"></textarea></label>");
            if (files.Count < Support.MaxAttachments)
                sb.Append("<label class=\"wide\">Image <input type=\"file\" name=\"image\" accept=\"image/png,image/jpeg,image/webp\" data-max-files=\"1\" data-max-bytes=\"").Append(Support.MaxAttachmentBytes).Append("\"><span class=\"hint\">Optional. PNG, JPEG or WebP, at most 4 MB. ")
                  .Append(Support.MaxAttachments - files.Count).Append(" more can be added to this report.</span></label>");
            sb.Append("<div class=\"wide supacts\">");
            if (handler)
                sb.Append("<button type=\"submit\" class=\"primary\" name=\"kind\" value=\"update\" data-busy=\"Sending…\">Send to the reporter</button><button type=\"submit\" name=\"kind\" value=\"note\" data-busy=\"Saving…\" title=\"Only people who handle reports see it\">Save as internal note</button>");
            else sb.Append("<button type=\"submit\" class=\"primary\" data-busy=\"Sending…\">Send</button>");
            sb.Append("</div></form></section>");
        }
        else sb.Append("<p class=\"muted\">This report is finished, so it takes no more comments. If you need more help, <a href=\"").Append(Root).Append("/new\">send a new report</a>.</p>");
        sb.Append("</div><aside class=\"supside\">");

        // Facts.
        sb.Append("<section class=\"card\"><h3>Details</h3><dl class=\"supfacts\"><dt>Status</dt><dd>").Append(StatusPill(status));
        if (S(r, "duplicate_of").Length > 0) sb.Append(handler ? " of <a href=\"" + Root + "/" + E(r["duplicate_of"]) + "\">" + E(r["duplicate_of"]) + "</a>" : " of " + E(r["duplicate_of"]));
        sb.Append("</dd><dt>About</dt><dd>").Append(E(Support.Label(Support.Types, S(r, "type")))).Append("</dd><dt>Urgency</dt><dd>").Append(UrgencyPill(S(r, "urgency")))
          .Append("</dd><dt>From</dt><dd>").Append(E(r["reporter_name"])).Append(S(r, "reporter_role").Length > 0 ? "<br><span class=\"muted\">" + E(r["reporter_role"]) + "</span>" : "")
          .Append("</dd><dt>Sent</dt><dd>").Append(E(HubTime.Show(r["created_at"], tz))).Append("</dd>");
        if (handler)
            sb.Append("<dt>Priority</dt><dd>").Append(PriorityText(S(r, "priority"))).Append("</dd><dt>Assigned to</dt><dd>").Append(S(r, "assigned_name").Length == 0 ? "<span class=\"muted\">nobody</span>" : E(r["assigned_name"])).Append("</dd>");
        sb.Append("</dl></section>");

        if (owner && status == "resolved")
            sb.Append("<section class=\"card\"><h3>Still happening?</h3><form method=\"post\" action=\"").Append(action).Append("/reopen\" class=\"block supform\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
              .Append("<label class=\"wide\">What is still wrong <textarea class=\"text\" name=\"reason\" rows=\"3\" required maxlength=\"").Append(Support.MessageMax).Append("\"></textarea></label><div class=\"wide supacts\"><button type=\"submit\" data-busy=\"Reopening…\">Reopen the report</button></div></form></section>");

        if (handler)
        {
            var people = new[] { ("", "Nobody") }.Concat(handlers.Select(h => ((string)h["user_id"], (string)h["name"]))).ToList();
            string assigned = S(r, "assigned_user_id");
            if (assigned.Length > 0 && people.All(p => p.Item1 != assigned)) people.Add((assigned, S(r, "assigned_name") + " (can no longer handle reports)"));
            var offered = Support.Statuses.Where(s => s.Code == status || Support.HandlerMaySet(status, s.Code)).ToArray();
            sb.Append("<section class=\"card\"><h3>Handle</h3><form method=\"post\" action=\"").Append(action).Append("/manage\" class=\"block supform\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">")
              .Append("<label class=\"wide\">Status <select name=\"status\">").Append(Options(offered, status)).Append("</select></label>")
              .Append("<label class=\"wide\">Original report, for a duplicate <input name=\"duplicate_of\" maxlength=\"20\" placeholder=\"HUB-REP-000000\" autocomplete=\"off\" value=\"").Append(E(r.GetValueOrDefault("duplicate_of") as string ?? "")).Append("\"></label>")
              .Append("<label class=\"wide\">Priority <select name=\"priority\">").Append(Options(Support.Priorities, S(r, "priority"), "Not set")).Append("</select></label>")
              .Append("<label class=\"wide\">Assigned to <select name=\"assignee\">").Append(Options(people.ToArray(), assigned)).Append("</select></label>")
              .Append("<div class=\"wide supacts\"><button type=\"submit\" class=\"primary\" data-busy=\"Saving…\">Save</button></div></form>")
              .Append("<p class=\"muted\">The reporter sees the status. Priority, assignment and internal notes stay with the people who handle reports.</p></section>");

            var ctx = new Dictionary<string, string>();
            try { ctx = JsonSerializer.Deserialize<Dictionary<string, string>>(r["context"] as string ?? "{}") ?? ctx; } catch (JsonException) { }
            if (ctx.Count > 0)
            {
                sb.Append("<section class=\"card\"><h3>Sent with the report</h3><dl class=\"supfacts\">");
                foreach (var (key, label) in Support.ContextLabels)
                    if (ctx.TryGetValue(key, out string v) && !string.IsNullOrEmpty(v)) sb.Append("<dt>").Append(E(label)).Append("</dt><dd>").Append(E(v)).Append("</dd>");
                sb.Append("</dl></section>");
            }
        }
        return sb.Append("</aside></div>").ToString();
    }
}

public static class SupportRoutes
{
    private const string Root = "/dashboard/support";

    private static IResult Back(string path, Support.Outcome o) =>
        Results.Redirect(path + (path.Contains('?') ? "&" : "?") + "ok=" + (o.Ok ? "1" : "0") + "&msg=" + Uri.EscapeDataString(o.Message ?? ""));

    private static int PageOf(HttpContext ctx) => int.TryParse(V2.Q(ctx, "page"), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is > 0 and < 100000 ? n : 1;

    /// <summary>The image a form sent, read whole only when it is small enough to keep. Null when no file was chosen.</summary>
    private static async Task<Support.Upload> ReadAsync(IFormFile f)
    {
        if (f == null || f.Length == 0) return null;
        if (f.Length > Support.MaxAttachmentBytes) return new Support.Upload(f.FileName, new byte[Support.MaxAttachmentBytes + 1]);   // refused by size, without reading it
        using var ms = new MemoryStream((int)f.Length);
        await using (var s = f.OpenReadStream()) await s.CopyToAsync(ms);
        return new Support.Upload(f.FileName, ms.ToArray());
    }

    public static void Map(RouteGroupBuilder web,
        Func<HttpContext, Database, Func<ServerUser, NpgsqlConnection, ReportPeriod, string, Task<IResult>>, Task<IResult>> signed,
        Func<HttpContext, Database, Func<ServerUser, NpgsqlConnection, IFormCollection, Task<IResult>>, Task<IResult>> posted)
    {
        string hubVersion = typeof(SupportRoutes).Assembly.GetName().Version?.ToString(3) ?? "";

        web.MapGet("/support", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            int page = PageOf(ctx);
            return DashboardPages.Page("Help & Support", SupportPages.Mine(await Support.MineAsync(c, u.UserId, page), page, Support.CleanPath(V2.Q(ctx, "at")), V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0", tz, Support.MayHandle(u)), u);
        }));

        web.MapGet("/support/new", (HttpContext ctx, Database db) => signed(ctx, db, (u, c, p, tz) =>
            Task.FromResult(DashboardPages.Page("New report", SupportPages.New(DashboardAuth.Csrf(ctx), new SupportPages.Draft(At: Support.CleanPath(V2.Q(ctx, "at"))), null), u))));

        web.MapPost("/support/new", (HttpContext ctx, Database db, HubEmail mail) => posted(ctx, db, async (u, c, f) =>
        {
            var draft = new SupportPages.Draft(f["type"].ToString(), f["subject"].ToString(), f["description"].ToString(), f["urgency"].ToString(), Support.CleanPath(f["at"].ToString()),
                Guid.TryParse(f["request_id"].ToString(), out Guid rid) ? rid.ToString() : null);
            var files = new List<Support.Upload>();
            Support.Outcome o = null;
            if (f.Files.Count(x => x.Length > 0) > Support.MaxAttachments) o = new(400, "A report can carry at most " + Support.MaxAttachments + " images.");
            else foreach (var file in f.Files) if (await ReadAsync(file) is { } up) files.Add(up);
            o ??= await Support.CreateAsync(c, u, draft.Type, draft.Subject, draft.Description, draft.Urgency,
                Support.Context(ctx.Request.Headers.UserAgent.ToString(), draft.At, hubVersion), draft.RequestId == null ? null : Guid.Parse(draft.RequestId), files, mail);
            if (o.Number != null) return Back(Root + "/" + o.Number, o);
            // Nothing was saved: the form again with what was typed (the images have to be chosen again).
            return DashboardPages.Page("New report", SupportPages.New(DashboardAuth.Csrf(ctx), draft, o.Message), u, o.Status);
        }));

        web.MapGet("/support/all", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!Support.MayHandle(u)) return HubAccess.NotFound(u);
            string Pick((string Code, string Label)[] list, string v, params string[] also) => v != null && (list.Any(x => x.Code == v) || also.Contains(v)) ? v : "";
            string status = V2.Q(ctx, "status") switch { null => "open", "all" => "", var s => Pick(Support.Statuses, s, "open") };
            string assignee = V2.Q(ctx, "assignee") ?? "";
            var handlers = await Support.HandlersAsync(c);
            if (assignee != "none" && handlers.All(h => (string)h["user_id"] != assignee)) assignee = "";
            var filter = new Support.Filter(status, Pick(Support.Types, V2.Q(ctx, "type")), Pick(Support.Priorities, V2.Q(ctx, "priority"), "none"), assignee, V2.Q(ctx, "q") ?? "", PageOf(ctx));
            return DashboardPages.Page("All reports", SupportPages.All(await Support.AllAsync(c, filter), await Support.CountsAsync(c), filter, handlers, tz, u.UserId), u);
        }));

        web.MapGet("/support/attachments/{id}", (HttpContext ctx, string id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var a = Guid.TryParse(id, out Guid key) ? await Support.AttachmentAsync(c, key, u) : null;
            if (a is not { } image) return HubAccess.NotFound(u);
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
            ctx.Response.Headers["Cache-Control"] = "private, no-store";
            ctx.Response.Headers["Content-Disposition"] = "inline";
            ctx.Response.Headers.Remove("Speculation-Rules");
            return Results.Bytes(image.Bytes, image.Mime);
        }));

        web.MapGet("/support/{number}", (HttpContext ctx, string number, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var r = await Support.FindAsync(c, null, number, u);
            if (r == null) return HubAccess.NotFound(u);
            var id = Guid.Parse((string)r["id"]);
            bool handler = Support.MayHandle(u);
            if ((string)r["owner_user_id"] == u.UserId) await Support.SeenAsync(c, id);
            return DashboardPages.Page((string)r["report_number"], SupportPages.Detail(DashboardAuth.Csrf(ctx), r, await Support.EventsAsync(c, id, handler), await Support.AttachmentsAsync(c, id),
                handler ? await Support.HandlersAsync(c) : new List<Dictionary<string, object>>(), u, tz, V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0"), u);
        }));

        // A refused change to a report the caller may not read answers like a page that does not exist.
        IResult After(ServerUser u, string number, Support.Outcome o) => o.Number == null ? HubAccess.NotFound(u) : Back(Root + "/" + o.Number, o);

        web.MapPost("/support/{number}/message", (HttpContext ctx, string number, Database db) => posted(ctx, db, async (u, c, f) =>
            After(u, number, await Support.MessageAsync(c, u, number, f["body"].ToString(), f["kind"] == "note", await ReadAsync(f.Files.GetFile("image"))))));

        web.MapPost("/support/{number}/reopen", (HttpContext ctx, string number, Database db) => posted(ctx, db, async (u, c, f) =>
            After(u, number, await Support.ReopenAsync(c, u, number, f["reason"].ToString()))));

        web.MapPost("/support/{number}/manage", (HttpContext ctx, string number, Database db) => posted(ctx, db, async (u, c, f) =>
            After(u, number, await Support.ManageAsync(c, u, number, f["status"].ToString(), f["priority"].ToString(), f["assignee"].ToString(), f["duplicate_of"].ToString()))));
    }
}
