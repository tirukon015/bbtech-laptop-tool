using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Security;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Something the Hub must know about a laptop's inspection that is not a sealed inspection record: a new inspection
    /// was started, or the Software inspection was saved. Sent to the Hub after each sync; kept on the USB until the
    /// Hub has confirmed it. It carries no test data.
    /// </summary>
    public sealed class WorkEvent
    {
        public const string NewInspection = "NEW_INSPECTION", SoftwareSaved = "SOFTWARE_SAVED", DeliveryCheck = "DELIVERY_CHECK";
        /// <summary>2.11: a handover between departments, and an issue a tester reported. A Hub older than 2.11 does not know them.</summary>
        public const string Transfer = "TRANSFER", IssueReport = "ISSUE_REPORT";
        /// <summary>True for the types a Hub older than 2.11 refuses: they wait on the USB without holding back the others.</summary>
        public static bool AddedIn211(string type) => type == Transfer || type == IssueReport;
        public string FromDepartment { get; set; } = "";
        public string ToDepartment { get; set; } = "";
        /// <summary>FORWARD, BACKWARD or TRANSFER.</summary>
        public string Direction { get; set; } = "";
        /// <summary>The person the laptop was handed to, when one was named.</summary>
        public string ToPerson { get; set; } = "";
        /// <summary>The test or inspection section a transfer or issue is about.</summary>
        public string Section { get; set; } = "";

        public string EventId { get; set; }
        public string Type { get; set; }
        public string IdentityKey { get; set; } = "";
        public string IdentityMethod { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        public string Model { get; set; } = "";
        public string SerialNumber { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string PreviousSessionId { get; set; } = "";
        public int SessionNumber { get; set; }
        /// <summary>UTC, the moment of the record on the USB.</summary>
        public string OccurredAt { get; set; } = "";
        /// <summary>PASS, FAIL or INCOMPLETE for a saved Software inspection; empty for a new inspection.</summary>
        public string Result { get; set; } = "";
        public string EmployeeRef { get; set; } = "";
        public string EmployeeName { get; set; } = "";
        public string Department { get; set; } = "";
        public string Note { get; set; } = "";

        public Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["event_id"] = EventId ?? "", ["type"] = Type ?? "", ["identity_key"] = IdentityKey ?? "", ["identity_method"] = IdentityMethod ?? "",
            ["manufacturer"] = Manufacturer ?? "", ["model"] = Model ?? "", ["serial_number"] = SerialNumber ?? "",
            ["session_id"] = SessionId ?? "", ["previous_session_id"] = PreviousSessionId ?? "", ["session_number"] = (long)SessionNumber,
            ["occurred_at"] = OccurredAt ?? "", ["result"] = Result ?? "", ["employee_ref"] = EmployeeRef ?? "", ["employee_name"] = EmployeeName ?? "",
            ["department"] = Department ?? "", ["note"] = Note ?? "",
            ["from_department"] = FromDepartment ?? "", ["to_department"] = ToDepartment ?? "", ["direction"] = Direction ?? "", ["to_person"] = ToPerson ?? "", ["section"] = Section ?? "",
        };

        public static WorkEvent FromMap(Dictionary<string, object> m)
        {
            if (m == null) return null;
            string S(string k) => m.TryGetValue(k, out object v) ? v as string ?? "" : "";
            return new WorkEvent
            {
                EventId = S("event_id"), Type = S("type"), IdentityKey = S("identity_key"), IdentityMethod = S("identity_method"), Manufacturer = S("manufacturer"), Model = S("model"),
                SerialNumber = S("serial_number"), SessionId = S("session_id"), PreviousSessionId = S("previous_session_id"),
                SessionNumber = m.TryGetValue("session_number", out object n) && n is long l ? (int)l : 0,
                OccurredAt = S("occurred_at"), Result = S("result"), EmployeeRef = S("employee_ref"), EmployeeName = S("employee_name"), Department = S("department"), Note = S("note"),
                FromDepartment = S("from_department"), ToDepartment = S("to_department"), Direction = S("direction"), ToPerson = S("to_person"), Section = S("section"),
            };
        }
    }

    /// <summary>Work events waiting for the Hub: one small file each under <c>work-events</c>, removed when the Hub confirmed it.</summary>
    public sealed class WorkEventOutbox
    {
        public const string Folder = "work-events";
        private readonly string _dir;

        public WorkEventOutbox(string dataRoot) { _dir = Path.Combine(dataRoot ?? "", Folder); }

        private string PathOf(string eventId) => Path.Combine(_dir, new string((eventId ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()) + ".json");

        public void Enqueue(WorkEvent e)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.EventId)) throw new ArgumentException("A work event needs an id.");
            Directory.CreateDirectory(_dir);
            SafeFile.WriteAllBytesAtomic(PathOf(e.EventId), Encoding.UTF8.GetBytes(CanonicalJson.Write(e.ToMap())));
        }

        /// <summary>Oldest first, so a new inspection reaches the Hub before the work saved in it.</summary>
        public List<WorkEvent> All()
        {
            var list = new List<WorkEvent>();
            if (!Directory.Exists(_dir)) return list;
            foreach (string f in Directory.GetFiles(_dir, "*.json"))
            {
                try { var e = WorkEvent.FromMap(CanonicalJson.Parse(File.ReadAllText(f, Encoding.UTF8)) as Dictionary<string, object>); if (e != null && !string.IsNullOrEmpty(e.EventId)) list.Add(e); }
                catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException)
                {
                    try { File.Move(f, f + ".damaged"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            return list.OrderBy(e => e.OccurredAt, StringComparer.Ordinal).ToList();
        }

        public int Count => Directory.Exists(_dir) ? Directory.GetFiles(_dir, "*.json").Length : 0;

        public void Remove(string eventId) { try { File.Delete(PathOf(eventId)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>
    /// Inspections known to be General Testing although their records carry no mark (made by 2.4.0 or older): found
    /// from the sealed records on the USB and remembered in <c>general-inspections.json</c>, so the knowledge outlives
    /// the clean-up of old records.
    /// </summary>
    public static class GeneralInspectionIndex
    {
        public const string FileName = "general-inspections.json";

        public static HashSet<string> Load(string dataRoot)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = Path.Combine(dataRoot ?? "", FileName);
                if (!File.Exists(path)) return set;
                if (CanonicalJson.Parse(File.ReadAllText(path, Encoding.UTF8)) is Dictionary<string, object> m && m.TryGetValue("ids", out object ids) && ids is List<object> list)
                    foreach (object id in list) if (id is string s && s.Length > 0) set.Add(s);
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { }
            return set;
        }

        /// <summary>Adds the ids; returns the whole set. Never removes one.</summary>
        public static HashSet<string> Remember(string dataRoot, IEnumerable<string> generalInspectionIds)
        {
            var set = Load(dataRoot);
            int before = set.Count;
            foreach (string id in generalInspectionIds ?? Enumerable.Empty<string>()) if (!string.IsNullOrWhiteSpace(id)) set.Add(id.Trim());
            if (set.Count != before)
            {
                Directory.CreateDirectory(dataRoot);
                SafeFile.WriteAllBytesAtomic(Path.Combine(dataRoot, FileName), Encoding.UTF8.GetBytes(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["format"] = "bbtech-general-inspections/1", ["ids"] = set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Cast<object>().ToList(),
                })));
            }
            return set;
        }
    }

    /// <summary>
    /// What the Hub last said about a laptop (department states, the Final QC entered in the Hub), kept per laptop in
    /// <c>hub-laptop-status.json</c> so it is still shown offline and after a restart. Never the source of local results.
    /// </summary>
    public sealed class HubLaptopStatus
    {
        public const string FileName = "hub-laptop-status.json";
        private const int Keep = 200;

        public string IdentityKey { get; set; } = "";
        public string Status { get; set; } = "";
        public string Hardware { get; set; } = "";
        public string Software { get; set; } = "";
        public string Qc { get; set; } = "";
        public string Ecommerce { get; set; } = "";
        public string Overall { get; set; } = "";
        public int InspectionNumber { get; set; } = 1;
        public string FinalQcOutcome { get; set; } = "";
        public string FinalQcAt { get; set; } = "";
        public string FinalQcBy { get; set; } = "";
        public string FetchedAt { get; set; } = "";

        public DateTime? FinalQcAtLocal => RecordTime.TryParse(FinalQcAt, out DateTime t) ? t.ToLocalTime() : (DateTime?)null;

        public static HubLaptopStatus FromReply(string identityKey, Dictionary<string, object> m, DateTime nowUtc)
        {
            if (m == null) return null;
            string S(string k) => m.TryGetValue(k, out object v) ? v as string ?? "" : "";
            return new HubLaptopStatus
            {
                IdentityKey = identityKey ?? "", Status = S("status"), Hardware = S("hardware_state"), Software = S("software_state"), Qc = S("qc_state"),
                Ecommerce = S("ecommerce_state"), Overall = S("overall_state"), InspectionNumber = m.TryGetValue("inspection_number", out object n) && n is long l ? (int)l : 1,
                FinalQcOutcome = S("final_qc_outcome"), FinalQcAt = S("final_qc_at"), FinalQcBy = S("final_qc_by"), FetchedAt = RecordTime.Utc(nowUtc),
            };
        }

        private Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["status"] = Status, ["hardware_state"] = Hardware, ["software_state"] = Software, ["qc_state"] = Qc, ["ecommerce_state"] = Ecommerce, ["overall_state"] = Overall,
            ["inspection_number"] = (long)InspectionNumber, ["final_qc_outcome"] = FinalQcOutcome, ["final_qc_at"] = FinalQcAt, ["final_qc_by"] = FinalQcBy, ["fetched_at"] = FetchedAt,
        };

        private static Dictionary<string, object> ReadAll(string dataRoot)
        {
            try
            {
                string path = Path.Combine(dataRoot ?? "", FileName);
                if (File.Exists(path) && CanonicalJson.Parse(File.ReadAllText(path, Encoding.UTF8)) is Dictionary<string, object> m) return m;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { }
            return new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public static HubLaptopStatus Load(string dataRoot, string identityKey)
        {
            if (string.IsNullOrEmpty(identityKey)) return null;
            if (!(ReadAll(dataRoot).TryGetValue(identityKey, out object v) && v is Dictionary<string, object> m)) return null;
            var st = FromReply(identityKey, m, DateTime.UtcNow);
            st.FetchedAt = m.TryGetValue("fetched_at", out object f) ? f as string ?? "" : "";
            return st;
        }

        public void Save(string dataRoot)
        {
            if (string.IsNullOrEmpty(IdentityKey)) return;
            var all = ReadAll(dataRoot);
            all[IdentityKey] = ToMap();
            if (all.Count > Keep)   // the oldest answers go first
                foreach (string old in all.OrderBy(p => (p.Value as Dictionary<string, object>)?.TryGetValue("fetched_at", out object f) == true ? f as string ?? "" : "", StringComparer.Ordinal)
                                          .Take(all.Count - Keep).Select(p => p.Key).ToList()) all.Remove(old);
            Directory.CreateDirectory(dataRoot);
            SafeFile.WriteAllBytesAtomic(Path.Combine(dataRoot, FileName), Encoding.UTF8.GetBytes(CanonicalJson.Write(all)));
        }
    }
}
