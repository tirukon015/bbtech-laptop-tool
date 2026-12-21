using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BBTech.Core.Security;
using BBTech.Core.Storage;
using BBTech.Core.Testing;

namespace BBTech.Core.Records
{
    /// <summary>Where a test event comes from: recorded just now, or an older row sent after the update.</summary>
    public static class TestEventOrigin
    {
        public const string Live = "LIVE";
        /// <summary>A row that was already in the laptop's own journal.</summary>
        public const string Journal = "BACKFILL_JOURNAL";
        /// <summary>A row that came back from the USB's carried copy of the laptop's history.</summary>
        public const string Carrier = "BACKFILL_CARRIER";
    }

    public static class TestEventKind
    {
        public const string Test = "TEST", Repair = "REPAIR", QcDecision = "QC_DECISION", Selection = "SELECTION", Lifecycle = "LIFECYCLE", Evidence = "EVIDENCE";

        /// <summary>From the journal's own id classes (<see cref="LifecycleEvents"/>); nothing is guessed from names or comments.</summary>
        public static string Of(string testId)
        {
            if (LifecycleEvents.IsRepair(testId)) return Repair;
            if (testId == LifecycleEvents.TestSelection) return Selection;
            if (testId == LifecycleEvents.QcDecision || testId == LifecycleEvents.DeliveryDecision || testId == LifecycleEvents.QcReturn) return QcDecision;
            if (LifecycleEvents.IsStageEvent(testId) || testId == LifecycleEvents.HardwareInspectionSaved || testId == InspectionSessions.NewInspection
                || testId == InspectionSessions.SoftwareInspectionSaved) return Lifecycle;
            if (LifecycleEvents.IsEvidence(testId)) return Evidence;
            return Test;
        }
    }

    public static class TestEventCategory
    {
        public const string Hardware = "HARDWARE", Software = "SOFTWARE", Qc = "QC", Delivery = "DELIVERY", Custom = "CUSTOM", Other = "OTHER";

        /// <summary>
        /// The kind of test, from its id: the built-in tests by their names, a repair note by the test it repairs, a test
        /// created on the laptop as CUSTOM, and everything that is not a test (decisions, handovers, evidence) as OTHER.
        /// </summary>
        public static string Of(string testId)
        {
            string id = testId ?? "";
            if (LifecycleEvents.IsRepair(id)) id = id.Substring(LifecycleEvents.RepairPrefix.Length);
            string kind = TestEventKind.Of(id);
            if (kind != TestEventKind.Test) return Other;
            if (id.StartsWith("Delivery", StringComparison.Ordinal)) return Delivery;
            if (id.StartsWith("Software", StringComparison.Ordinal)) return Software;
            if (id.StartsWith("Qc", StringComparison.Ordinal) && Enum.TryParse(id, out HardwareTest _)) return Qc;
            if (Enum.TryParse(id, out HardwareTest _) && !int.TryParse(id, out _)) return Hardware;
            return Custom;
        }
    }

    /// <summary>What the builder knows besides the journal rows. Anything left null is sent as null: nothing is made up.</summary>
    public sealed class TestEventContext
    {
        /// <summary>The laptop, exactly as a sealed inspection of it would describe it.</summary>
        public LaptopInfo Laptop { get; set; }
        public string ToolVersion { get; set; }
        public string UsbRegistrationId { get; set; }
        public string WorkstationId { get; set; }
        /// <summary>The origin of every row, unless <see cref="OriginOf"/> says otherwise for one.</summary>
        public string Origin { get; set; } = TestEventOrigin.Live;
        public Func<TestResultRecord, string> OriginOf { get; set; }
        /// <summary>
        /// The test definitions in force at the moment of recording. Only given for a row recorded just now: for an older
        /// row the definitions of that day are not known, and today's are not used in their place.
        /// </summary>
        public TestDefinitionSet Definitions { get; set; }
        /// <summary>The department's code for its name, for a row recorded just now; null when not known.</summary>
        public Func<string, string> DepartmentCode { get; set; }
        /// <summary>The UTC offset of this computer at a moment (minutes). Default: the computer's time zone.</summary>
        public Func<DateTime, int> UtcOffsetMinutes { get; set; }
    }

    /// <summary>One event of the upload <c>bbtech-test-events/1</c>: a journal row, or the deletion of one.</summary>
    public sealed class TestEvent
    {
        public Dictionary<string, object> Map { get; }
        public TestEvent(Dictionary<string, object> map) { Map = map ?? throw new ArgumentNullException(nameof(map)); }

        private string S(string key) => Map.TryGetValue(key, out object v) ? v as string : null;
        public string EventId => S("event_id") ?? "";
        public string ContentSha256 => S("content_sha256") ?? "";
        public string CompletedAt => S("completed_at");
        public string StartedAt => S("started_at");
        public bool Deleted => Map.TryGetValue("deleted", out object v) && v is bool b && b;
        public long Sequence => Map.TryGetValue("sequence", out object v) && v is long l ? l : 0;
    }

    /// <summary>
    /// Turns the laptop's journal rows into test events. Every attempt is one event with the row's own id, so sending it
    /// twice is harmless. A deleted row gives two events: the attempt as it was recorded, and a deletion event with an id
    /// of its own that names the attempt. Statuses are sent as recorded; a value the journal does not hold is null.
    /// </summary>
    public static class TestEventBuilder
    {
        public const string Format = "bbtech-test-events/1";
        public const int MaxPerRequest = 200;

        /// <summary>The row's id in the dashed form. A row id that is not a GUID gets a fixed id derived from it.</summary>
        public static string EventId(string testResultId) =>
            Guid.TryParse((testResultId ?? "").Trim(), out Guid g) && g != Guid.Empty ? g.ToString("D").ToLowerInvariant() : Derived("bbtech-test-event:" + testResultId);

        /// <summary>The id of the deletion event of a row: always the same for the same row, on every USB.</summary>
        public static string DeletionEventId(string testResultId) => Derived("bbtech-test-event-deleted:" + EventId(testResultId));

        private static string Derived(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Take(16).ToArray();
                b[6] = (byte)((b[6] & 0x0F) | 0x50); b[8] = (byte)((b[8] & 0x3F) | 0x80);   // marked as a name-based id
                string h = string.Concat(b.Select(x => x.ToString("x2", CultureInfo.InvariantCulture)));
                return h.Substring(0, 8) + "-" + h.Substring(8, 4) + "-" + h.Substring(12, 4) + "-" + h.Substring(16, 4) + "-" + h.Substring(20, 12);
            }
        }

        public static string Status(string journalStatus)
        {
            string s = (journalStatus ?? "").Trim().ToUpperInvariant().Replace(' ', '_');
            return s.Length == 0 ? TestStatus.NotTested : s;   // "NOT TESTED" -> NOT_TESTED, "COULD NOT CHECK" -> COULD_NOT_CHECK, the others as they are
        }

        private static DateTime? Utc(DateTime? t) => t == null ? (DateTime?)null
            : t.Value.Kind == DateTimeKind.Utc ? t.Value : (t.Value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t.Value, DateTimeKind.Local) : t.Value).ToUniversalTime();
        private static string Iso(DateTime? utc) => utc == null ? null : RecordTime.Utc(utc.Value);
        private static string N(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
        private static DateTime At(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;

        /// <summary>
        /// The events of one laptop.
        /// </summary>
        /// <param name="journalRows">Every row of the laptop in the order of its journal, deleted ones included.</param>
        /// <param name="onlyIds">Row ids to build events for (the others still count for the order and the inspections); null = all.</param>
        public static List<TestEvent> Build(IList<TestResultRecord> journalRows, TestEventContext context, ICollection<string> onlyIds = null)
        {
            var events = new List<TestEvent>();
            if (journalRows == null || context == null) return events;
            var rows = journalRows.Where(r => r != null && !string.IsNullOrEmpty(r.TestResultId) && !string.IsNullOrEmpty(r.TestId)).ToList();

            // The inspection (work session) of every row: the same ids the notes about inspections (work events) carry.
            var sessions = InspectionSessions.Split(rows);
            var sessionOf = new Dictionary<string, InspectionSession>(StringComparer.Ordinal);
            foreach (var s in sessions) foreach (var r in s.Records) sessionOf[r.TestResultId] = s;
            InspectionSession SessionAt(TestResultRecord r)
            {
                if (sessionOf.TryGetValue(r.TestResultId, out var known)) return known;
                // A deleted row is in no inspection's list: it belongs to the inspection that was open at its time.
                return rows.Any(x => !x.Deleted) ? sessions.LastOrDefault(s => s.StartedAt == null || s.StartedAt <= At(r)) ?? sessions[0] : null;
            }

            var laptop = context.Laptop ?? new LaptopInfo().DeriveIdentity();
            var laptopMap = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["identity_key"] = laptop.Identity?.Key, ["identity_method"] = laptop.Identity?.Method ?? LaptopIdentityMethod.Unverified,
                ["serial_number"] = N(laptop.SerialNumber), ["system_uuid"] = N(laptop.SystemUuid), ["board_serial"] = N(laptop.BoardSerial),
                ["manufacturer"] = N(laptop.Manufacturer), ["model"] = N(laptop.Model),
            };

            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                if (onlyIds != null && !onlyIds.Contains(r.TestResultId)) continue;
                var session = SessionAt(r);
                string origin = context.OriginOf?.Invoke(r) ?? context.Origin ?? TestEventOrigin.Live;
                events.Add(One(r, i + 1, session, laptopMap, context, origin, deletion: false));
                if (r.Deleted) events.Add(One(r, i + 1, session, laptopMap, context, origin, deletion: true));
            }
            return events;
        }

        private static TestEvent One(TestResultRecord r, long sequence, InspectionSession session, Dictionary<string, object> laptop, TestEventContext c, string origin, bool deletion)
        {
            DateTime? startedUtc = Utc(r.StartedAt), completedUtc = Utc(r.CompletedAt);
            // A start time is sent only when it was really measured. A row saved in one step has both times set to the same
            // moment, which says nothing about when the test began.
            string started = startedUtc != null && (completedUtc == null || startedUtc.Value < completedUtc.Value) ? Iso(startedUtc) : null;
            string completed = Iso(completedUtc);

            var by = InspectionSessions.PerformedBy(r.Details);
            bool perTest = by.Name.Length > 0;
            var tester = perTest
                ? new Dictionary<string, object>(StringComparer.Ordinal) { ["employee_ref"] = N(by.EmployeeRef), ["employee_id"] = null, ["name"] = by.Name, ["department"] = N(by.Department) }
                : new Dictionary<string, object>(StringComparer.Ordinal) { ["employee_ref"] = null, ["employee_id"] = N(r.OperatorId), ["name"] = N(r.OperatorName), ["department"] = N(r.Department) };
            var op = new Dictionary<string, object>(StringComparer.Ordinal) { ["employee_id"] = N(r.OperatorId), ["name"] = N(r.OperatorName) };

            // The sealed inspection is known only for the row that closes one: the sealed record has that row's id.
            bool closes = r.TestId == LifecycleEvents.HardwareInspectionSaved || r.TestId == LifecycleEvents.QcDecision;
            string attemptId = EventId(r.TestResultId);

            // Known only for a row recorded just now (see TestEventContext.Definitions).
            string testId = LifecycleEvents.IsRepair(r.TestId) ? r.TestId.Substring(LifecycleEvents.RepairPrefix.Length) : r.TestId;
            var def = c.Definitions?.Find(testId);
            string code = N(c.DepartmentCode?.Invoke(r.Department));
            var assignment = def == null ? null : def.AssignmentFor(code ?? r.Department) ?? def.AssignmentFor(r.Department);

            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["event_id"] = deletion ? DeletionEventId(r.TestResultId) : attemptId,
                ["deleted"] = deletion,
                ["deletes_event_id"] = deletion ? attemptId : null,
                ["laptop"] = laptop,
                ["local_inspection_id"] = N(r.InspectionId),
                ["sealed_inspection_id"] = closes && Guid.TryParse(r.TestResultId, out _) ? attemptId : null,
                ["session_id"] = N(session?.Id),
                ["session_number"] = session == null ? null : (object)(long)session.Number,
                ["test_id"] = r.TestId,
                ["test_name"] = N(r.TestName),
                ["kind"] = TestEventKind.Of(r.TestId),
                ["category"] = TestEventCategory.Of(r.TestId),
                ["department"] = N(r.Department),
                ["department_code"] = code,
                ["status"] = Status(r.Status),
                ["required"] = assignment == null ? null : (object)assignment.Mandatory,
                ["skip_allowed"] = assignment == null ? null : (object)assignment.SkipAllowed,
                ["definition_version"] = def == null ? null : (object)(long)def.Version,
                ["definitions_version"] = c.Definitions == null ? null : c.Definitions.Version.ToString(CultureInfo.InvariantCulture),
                ["definitions_sha256"] = c.Definitions?.Sha256,
                ["comment"] = N(r.Comment),
                ["details"] = N(r.Details),
                ["tester"] = tester,
                ["tester_source"] = perTest ? "PER_TEST" : "SESSION_OPERATOR",
                ["operator"] = op,
                ["started_at"] = started,
                ["completed_at"] = completed,
                ["utc_offset_minutes"] = (long)(c.UtcOffsetMinutes ?? (t => (int)TimeZoneInfo.Local.GetUtcOffset(t).TotalMinutes))(completedUtc ?? startedUtc ?? DateTime.UtcNow),
                ["sequence"] = sequence,
                ["tool_version"] = N(c.ToolVersion),
                ["usb_registration_id"] = N(c.UsbRegistrationId),
                ["workstation_id"] = N(c.WorkstationId),
                ["origin"] = origin,
            };
            m["content_sha256"] = ContentSha256(m);
            return new TestEvent(m);
        }

        /// <summary>The fields that are the attempt itself. They are the same whichever USB sends the row and whenever.</summary>
        public static readonly string[] ContentFields =
        {
            "event_id", "deleted", "deletes_event_id", "test_id", "test_name", "status", "department", "comment", "details",
            "tester", "tester_source", "operator", "started_at", "completed_at",
        };

        /// <summary>
        /// SHA-256 of the canonical JSON of <see cref="ContentFields"/>. Two uploads of the same event id are the same
        /// event exactly when this value is the same; the other fields describe the sending (USB, origin, order) and may differ.
        /// </summary>
        public static string ContentSha256(IDictionary<string, object> eventMap)
        {
            var core = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (string k in ContentFields) core[k] = eventMap.TryGetValue(k, out object v) ? v : null;
            return CanonicalJson.Sha256Hex(core);
        }

        /// <summary>The request body for one batch.</summary>
        public static string RequestJson(IEnumerable<TestEvent> batch) => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["format"] = Format, ["events"] = batch.Select(e => (object)e.Map).ToList(),
        });
    }

    /// <summary>An event waiting on the USB.</summary>
    public sealed class PendingTestEvent
    {
        public TestEvent Event { get; set; }
        /// <summary>Which laptop's list of sent events it belongs to (the journal's device id). Never sent.</summary>
        public string LedgerKey { get; set; } = "";
        internal string File { get; set; }
    }

    public sealed class RejectedTestEvent
    {
        public TestEvent Event { get; set; }
        public string Code { get; set; } = "";
        public string Reason { get; set; } = "";
        public string At { get; set; } = "";
    }

    /// <summary>Why the upload waits (an older Hub, a refusal, a busy Hub) and until when.</summary>
    public sealed class TestEventHold
    {
        public const string Unsupported = "UNSUPPORTED", Busy = "BUSY", Mismatch = "ANSWER_MISMATCH";
        public string Code { get; set; } = "";
        public string Message { get; set; } = "";
        public DateTime NotBeforeUtc { get; set; }
        public bool Active(DateTime nowUtc) => Code.Length > 0 && nowUtc < NotBeforeUtc;
    }

    /// <summary>
    /// Test events waiting for the Hub, in the USB's platform record area under <c>test-events</c>:
    /// <c>pending</c> (one file per event, oldest first by name), <c>sent</c> (per laptop: the ids the Hub has, with the
    /// content hash that was sent), <c>rejected</c> (what the Hub refused, with its reason; never sent again by itself)
    /// and <c>state.json</c> (why the upload waits). Every file is written in one step.
    /// </summary>
    public sealed class TestEventOutbox
    {
        public const string Folder = "test-events";
        private readonly string _dir;
        private readonly Func<DateTime> _clock;
        private static readonly object Sync = new object();

        public TestEventOutbox(string dataRoot, Func<DateTime> utcNow = null)
        {
            _dir = Path.Combine(dataRoot ?? "", Folder);
            _clock = utcNow ?? (() => DateTime.UtcNow);
        }

        private string PendingDir => Path.Combine(_dir, "pending");
        private string SentDir => Path.Combine(_dir, "sent");
        private string RejectedDir => Path.Combine(_dir, "rejected");
        private string StatePath => Path.Combine(_dir, "state.json");

        private static string Compact(string iso) => string.IsNullOrEmpty(iso) ? "00000000T000000Z" : new string(iso.Where(char.IsLetterOrDigit).ToArray());
        private static string FileName(TestEvent e) =>
            Compact(e.CompletedAt ?? e.StartedAt) + "_" + e.Sequence.ToString("D8", CultureInfo.InvariantCulture) + "_" + e.EventId + ".json";
        private static string IdOfFile(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            int at = name.LastIndexOf('_');
            return at < 0 ? name : name.Substring(at + 1);
        }

        private string LedgerPath(string ledgerKey)
        {
            using (var sha = SHA256.Create())
                return Path.Combine(SentDir, string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(ledgerKey ?? "")).Take(12).Select(b => b.ToString("x2", CultureInfo.InvariantCulture))) + ".json");
        }

        private Dictionary<string, object> ReadLedger(string ledgerKey)
        {
            try
            {
                string path = LedgerPath(ledgerKey);
                if (File.Exists(path) && CanonicalJson.Parse(File.ReadAllText(path, Encoding.UTF8)) is Dictionary<string, object> m && m.TryGetValue("events", out object e) && e is Dictionary<string, object> ids)
                    return ids;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { }
            // A lost list only means the events are offered again; the Hub answers "already present".
            return new Dictionary<string, object>(StringComparer.Ordinal);
        }

        private void WriteLedger(string ledgerKey, Dictionary<string, object> ids)
        {
            Directory.CreateDirectory(SentDir);
            SafeFile.WriteAllBytesAtomic(LedgerPath(ledgerKey), Encoding.UTF8.GetBytes(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["format"] = "bbtech-test-events-sent/1", ["events"] = ids,
            })));
        }

        private HashSet<string> IdsIn(string dir)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir, "*.json")) set.Add(IdOfFile(f));
            return set;
        }

        /// <summary>
        /// Puts the events of one laptop in the queue. One that waits already, that the Hub has with the same content, or
        /// that the Hub refused, is left out. Returns how many were added.
        /// </summary>
        public int Enqueue(string ledgerKey, IEnumerable<TestEvent> events)
        {
            lock (Sync)
            {
                var list = (events ?? Enumerable.Empty<TestEvent>()).Where(e => e != null && e.EventId.Length > 0).ToList();
                if (list.Count == 0) return 0;
                var sent = ReadLedger(ledgerKey);
                var waiting = IdsIn(PendingDir);
                var refused = IdsIn(RejectedDir);
                int added = 0;
                foreach (var e in list)
                {
                    if (waiting.Contains(e.EventId) || refused.Contains(e.EventId)) continue;
                    if (sent.TryGetValue(e.EventId, out object hash) && hash as string == e.ContentSha256) continue;
                    Directory.CreateDirectory(PendingDir);
                    SafeFile.WriteAllBytesAtomic(Path.Combine(PendingDir, FileName(e)), Encoding.UTF8.GetBytes(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["ledger"] = ledgerKey ?? "", ["event"] = e.Map,
                    })));
                    waiting.Add(e.EventId);
                    added++;
                }
                return added;
            }
        }

        public int PendingCount => Directory.Exists(PendingDir) ? Directory.GetFiles(PendingDir, "*.json").Length : 0;
        public int RejectedCount => Directory.Exists(RejectedDir) ? Directory.GetFiles(RejectedDir, "*.json").Length : 0;

        /// <summary>The oldest waiting events: at most <paramref name="max"/>, and no more than <paramref name="maxBytes"/> together (always at least one).</summary>
        public List<PendingTestEvent> Pending(int max = TestEventBuilder.MaxPerRequest, long maxBytes = 2 * 1024 * 1024)
        {
            lock (Sync)
            {
                var list = new List<PendingTestEvent>();
                if (!Directory.Exists(PendingDir)) return list;
                long bytes = 0;
                foreach (string f in Directory.GetFiles(PendingDir, "*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal))
                {
                    if (list.Count >= max) break;
                    try
                    {
                        byte[] raw = File.ReadAllBytes(f);
                        if (list.Count > 0 && bytes + raw.Length > maxBytes) break;
                        var m = CanonicalJson.Parse(raw) as Dictionary<string, object>;
                        if (m == null || !(m.TryGetValue("event", out object ev) && ev is Dictionary<string, object> map)) throw new FormatException("Not a test event.");
                        var e = new TestEvent(map);
                        if (e.EventId.Length == 0) throw new FormatException("No event id.");
                        list.Add(new PendingTestEvent { Event = e, LedgerKey = m.TryGetValue("ledger", out object l) ? l as string ?? "" : "", File = f });
                        bytes += raw.Length;
                    }
                    catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException)
                    {
                        // A damaged file is set aside so it cannot hold back the others.
                        try { File.Move(f, f + ".damaged"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
                return list;
            }
        }

        /// <summary>The Hub has these (accepted or already present): they are written to their laptops' lists, then leave the queue.</summary>
        public void MarkSent(IEnumerable<PendingTestEvent> events)
        {
            lock (Sync)
            {
                foreach (var group in (events ?? Enumerable.Empty<PendingTestEvent>()).GroupBy(e => e.LedgerKey ?? "", StringComparer.Ordinal))
                {
                    var ids = ReadLedger(group.Key);
                    foreach (var e in group) ids[e.Event.EventId] = e.Event.ContentSha256;
                    WriteLedger(group.Key, ids);   // first the list, then the removal: a crash in between only offers the event again
                    foreach (var e in group) Delete(e.File);
                }
            }
        }

        /// <summary>The Hub refused this event: it is kept with the reason and is not sent again by itself.</summary>
        public void MarkRejected(PendingTestEvent e, string code, string reason)
        {
            if (e == null) return;
            lock (Sync)
            {
                Directory.CreateDirectory(RejectedDir);
                SafeFile.WriteAllBytesAtomic(Path.Combine(RejectedDir, "r_" + e.Event.EventId + ".json"), Encoding.UTF8.GetBytes(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["ledger"] = e.LedgerKey ?? "", ["event"] = e.Event.Map, ["code"] = code ?? "", ["reason"] = reason ?? "", ["at"] = RecordTime.Utc(_clock()),
                })));
                Delete(e.File);
            }
        }

        public List<RejectedTestEvent> Rejected()
        {
            var list = new List<RejectedTestEvent>();
            if (!Directory.Exists(RejectedDir)) return list;
            foreach (string f in Directory.GetFiles(RejectedDir, "*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                try
                {
                    if (CanonicalJson.Parse(File.ReadAllBytes(f)) is Dictionary<string, object> m && m.TryGetValue("event", out object ev) && ev is Dictionary<string, object> map)
                        list.Add(new RejectedTestEvent { Event = new TestEvent(map), Code = CanonicalJson.Str(m, "code") ?? "", Reason = CanonicalJson.Str(m, "reason") ?? "", At = CanonicalJson.Str(m, "at") ?? "" });
                }
                catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { }
            }
            return list;
        }

        private static void Delete(string file) { try { if (file != null) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        public TestEventHold ReadHold()
        {
            try
            {
                if (File.Exists(StatePath) && CanonicalJson.Parse(File.ReadAllText(StatePath, Encoding.UTF8)) is Dictionary<string, object> m)
                    return new TestEventHold
                    {
                        Code = CanonicalJson.Str(m, "code") ?? "", Message = CanonicalJson.Str(m, "message") ?? "",
                        NotBeforeUtc = RecordTime.TryParse(CanonicalJson.Str(m, "not_before"), out DateTime t) ? t : DateTime.MinValue,
                    };
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { }
            return new TestEventHold();
        }

        /// <summary>The upload waits until <paramref name="wait"/> has passed; nothing is lost and nothing is tried in between.</summary>
        public void Hold(string code, string message, TimeSpan wait)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                SafeFile.WriteAllBytesAtomic(StatePath, Encoding.UTF8.GetBytes(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["code"] = code ?? "", ["message"] = message ?? "", ["not_before"] = RecordTime.Utc(_clock().Add(wait)),
                })));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void ClearHold() { if (File.Exists(StatePath)) Delete(StatePath); }
    }
}
