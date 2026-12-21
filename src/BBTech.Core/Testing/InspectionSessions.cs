using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Storage;

namespace BBTech.Core.Testing
{
    /// <summary>Where one department stands inside one inspection.</summary>
    public static class DepartmentState
    {
        public const string Pending = "PENDING";
        public const string InProgress = "IN_PROGRESS";
        public const string Completed = "COMPLETED";
        /// <summary>Saved with a failure, or a QC FAIL / delivery hold: rework, never a successful completion.</summary>
        public const string Failed = "FAILED";

        /// <summary>Result of a department whose finished work was opened again by a transfer back to it (2.11).</summary>
        public const string Returned = "RETURNED";

        public static string Label(string state)
        {
            switch (state)
            {
                case InProgress: return "In progress";
                case Completed: return "Completed";
                case Failed: return "Failed: rework";
                default: return "Pending";
            }
        }
    }

    /// <summary>One department's work in one inspection: its state, and who finished it, for which department, when, with what result.</summary>
    public sealed class DepartmentProgress
    {
        public string Department { get; set; }
        public string State { get; set; } = DepartmentState.Pending;
        public string Label => DepartmentState.Label(State);
        /// <summary>PASS, FAIL, INCOMPLETE or HOLD of the saved work; empty while nothing was saved.</summary>
        public string Result { get; set; } = "";
        /// <summary>The employee chosen when the work was saved (not the USB, not the department).</summary>
        public string CompletedBy { get; set; } = "";
        public string EmployeeRef { get; set; } = "";
        /// <summary>The department the work was done for (the responsibility).</summary>
        public string Responsibility { get; set; } = "";
        public DateTime? CompletedAt { get; set; }
        /// <summary>The record that ended the work (saved event or decision); null while open.</summary>
        public TestResultRecord Closing { get; set; }

        /// <summary>
        /// 2.11: the transfer that opened this department's finished work again; null otherwise. The earlier save
        /// (<see cref="CompletedBy"/>, <see cref="CompletedAt"/>, <see cref="Closing"/>) is kept beside it.
        /// </summary>
        public DepartmentTransfer Reopened { get; set; }
    }

    /// <summary>
    /// One inspection of a laptop. The laptop is the master asset and keeps one history; an inspection is one pass
    /// through the departments. A laptop may have many inspections; each has its own department results.
    /// </summary>
    public sealed class InspectionSession
    {
        public string Id { get; set; }
        /// <summary>1 for the laptop's first inspection, 2 for the next…</summary>
        public int Number { get; set; }
        /// <summary>The inspection this one followed (empty for the first).</summary>
        public string PreviousId { get; set; } = "";
        public DateTime? StartedAt { get; set; }
        /// <summary>Who chose "Save as new inspection" (empty for the first inspection, which starts by itself).</summary>
        public string CreatedBy { get; set; } = "";
        public string Reason { get; set; } = "";
        public bool IsLatest { get; set; }
        /// <summary>Every record of this inspection, oldest first. Records are never moved between inspections.</summary>
        public List<TestResultRecord> Records { get; set; } = new List<TestResultRecord>();
        public DepartmentProgress Hardware { get; set; }
        public DepartmentProgress Software { get; set; }
        public DepartmentProgress Qc { get; set; }
        public DepartmentProgress Ecommerce { get; set; }
        public IEnumerable<DepartmentProgress> Departments => new[] { Hardware, Software, Qc, Ecommerce };

        /// <summary>2.11: which department holds the laptop now (the latest transfer, otherwise the order of work).</summary>
        public Responsibility Responsible { get; set; } = new Responsibility();
        /// <summary>2.11: every handover between departments in this inspection, oldest first.</summary>
        public List<DepartmentTransfer> Transfers { get; set; } = new List<DepartmentTransfer>();

        /// <summary>
        /// Derived from the required departments (Hardware, Software, QC): COMPLETED only when all three are completed,
        /// FAILED when any of them failed, otherwise IN_PROGRESS or PENDING. E-Commerce is reported beside it.
        /// </summary>
        public string Overall
        {
            get
            {
                var required = new[] { Hardware, Software, Qc };
                if (required.Any(d => d.State == DepartmentState.Failed)) return DepartmentState.Failed;
                if (required.All(d => d.State == DepartmentState.Completed)) return DepartmentState.Completed;
                return Departments.Any(d => d.State != DepartmentState.Pending) ? DepartmentState.InProgress : DepartmentState.Pending;
            }
        }
        public string OverallLabel => Overall == DepartmentState.Completed ? "All departments completed" : DepartmentState.Label(Overall);
    }

    /// <summary>
    /// Splits a laptop's history into inspections and works out each department's state from the saved records.
    /// Nothing is stored as a status: it is recomputed from the history every time, so it survives a restart and can
    /// never disagree with the records.
    /// </summary>
    public static class InspectionSessions
    {
        /// <summary>"Save as new inspection": starts a new inspection of the same laptop. Details hold the ids.</summary>
        public const string NewInspection = "LC_NEW_INSPECTION";
        /// <summary>The employee saved the Software inspection (PASS = saved; Details = summary).</summary>
        public const string SoftwareInspectionSaved = "LC_SOFTWARE_SAVED";

        private const string ById = "performed_by=", NewIdKey = "inspection=", PreviousKey = "previous=";
        /// <summary>A line in the Details of every record made in General Testing: such records never count for a department.</summary>
        public const string GeneralLine = "category=GENERAL";

        public static bool IsGeneral(TestResultRecord r) => r?.Details != null && r.Details.Split('\n').Any(l => l.Trim() == GeneralLine);
        public static string AsGeneral(string details) => string.IsNullOrEmpty(details) ? GeneralLine : details + "\n" + GeneralLine;

        private static DateTime T(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;

        /// <summary>The Details of a "new inspection" record.</summary>
        public static string MarkerDetails(string newId, string previousId) => NewIdKey + newId + "\n" + PreviousKey + (previousId ?? "");

        /// <summary>Adds the employee who did the work to a closing record's Details (name, Hub reference, department).</summary>
        public static string WithEmployee(string details, string name, string employeeRef, string department) =>
            string.IsNullOrWhiteSpace(name) ? details ?? "" :
            (string.IsNullOrEmpty(details) ? "" : details + "\n") + ById + Clean(name) + "|" + Clean(employeeRef) + "|" + Clean(department);

        /// <summary>
        /// 2.14: marks one result with the employee who is testing now ("Add Tester"), so several employees can work on
        /// the same inspection without saving in between. Only results are marked (tests, repair notes, delivery checks);
        /// a record that already names its employee, a lifecycle event or evidence is returned unchanged.
        /// </summary>
        public static string StampTester(string details, string testId, string name, string employeeRef, string department)
        {
            if (string.IsNullOrWhiteSpace(name)) return details;
            if (!(LifecycleEvents.IsPlainTest(testId) || LifecycleEvents.IsRepair(testId) || LifecycleEvents.IsDeliveryItem(testId))) return details;
            return PerformedBy(details).Name.Length > 0 ? details : WithEmployee(details, name, employeeRef, department);
        }

        private static string Clean(string s) => (s ?? "").Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();

        /// <summary>The employee written by <see cref="WithEmployee"/>; empty values when the Details carry none.</summary>
        public static (string Name, string EmployeeRef, string Department) PerformedBy(string details)
        {
            string[] by = Value(details, ById).Split('|');
            return (by[0], by.Length > 1 ? by[1] : "", by.Length > 2 ? by[2] : "");
        }

        private static string Value(string details, string key)
        {
            foreach (string line in (details ?? "").Split('\n'))
                if (line.StartsWith(key, StringComparison.Ordinal)) return line.Substring(key.Length).Trim();
            return "";
        }

        /// <summary>The Details without the lines this class added (for showing to people).</summary>
        public static string ReadableDetails(string details) =>
            string.Join("\n", (details ?? "").Split('\n').Where(l => !l.StartsWith(ById, StringComparison.Ordinal) && !l.StartsWith(NewIdKey, StringComparison.Ordinal) && !l.StartsWith(PreviousKey, StringComparison.Ordinal) && l.Trim() != GeneralLine)).Trim();

        private static void Attribute(DepartmentProgress p, TestResultRecord closing, string department)
        {
            string[] by = Value(closing.Details, ById).Split('|');
            p.Closing = closing;
            p.CompletedAt = closing.CompletedAt ?? closing.StartedAt;
            p.CompletedBy = by.Length > 0 && by[0].Length > 0 ? by[0] : closing.OperatorName ?? "";
            p.EmployeeRef = by.Length > 1 ? by[1] : "";
            p.Responsibility = by.Length > 2 && by[2].Length > 0 ? by[2] : department;
        }

        /// <summary>Every inspection of the laptop, oldest first. The last one is the latest.</summary>
        /// <param name="legacyGeneral">Ids of records that are General Testing although they carry no mark (see <see cref="LegacyGeneral"/>).</param>
        /// <param name="hardwareMandatory">
        /// The tests the Hardware department must have done (its own checklist). When given, Hardware is complete
        /// with exactly these, as its sealed record is; when null, the requirement list's Hardware tests apply.
        /// </param>
        public static List<InspectionSession> Split(IEnumerable<TestResultRecord> history, QcRequirements requirements = null, ICollection<string> legacyGeneral = null,
            ICollection<string> hardwareMandatory = null)
        {
            var req = requirements != null && requirements.IsValid ? requirements : QcRequirements.Default();
            var all = (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted).OrderBy(T).ToList();
            var sessions = new List<InspectionSession>();
            var current = new InspectionSession { Number = 1 };
            foreach (var r in all)
            {
                if (r.TestId == NewInspection)
                {
                    if (current.Id == null) current.Id = "first-" + (current.Records.FirstOrDefault()?.TestResultId ?? r.TestResultId);
                    sessions.Add(current);
                    string id = Value(r.Details, NewIdKey);
                    current = new InspectionSession
                    {
                        Number = sessions.Count + 1, Id = id.Length > 0 ? id : r.TestResultId, PreviousId = Value(r.Details, PreviousKey),
                        StartedAt = r.CompletedAt ?? r.StartedAt, Reason = r.Comment ?? "",
                    };
                    string[] by = Value(r.Details, ById).Split('|');
                    current.CreatedBy = by[0].Length > 0 ? by[0] : r.OperatorName ?? "";
                    if (current.PreviousId.Length == 0) current.PreviousId = sessions[sessions.Count - 1].Id;
                }
                current.Records.Add(r);
            }
            if (current.Id == null) current.Id = "first-" + (current.Records.FirstOrDefault()?.TestResultId ?? "none");
            if (current.StartedAt == null && current.Records.Count > 0) current.StartedAt = current.Records[0].CompletedAt ?? current.Records[0].StartedAt;
            sessions.Add(current);
            foreach (var s in sessions)
            {
                if (s.StartedAt == null && s.Records.Count > 0) s.StartedAt = s.Records[0].CompletedAt ?? s.Records[0].StartedAt;
                Evaluate(s, req, legacyGeneral, hardwareMandatory);
            }
            sessions[sessions.Count - 1].IsLatest = true;
            return sessions;
        }

        /// <summary>The inspection that new work belongs to.</summary>
        public static InspectionSession Latest(IEnumerable<TestResultRecord> history, QcRequirements requirements = null, ICollection<string> legacyGeneral = null)
        {
            var all = Split(history, requirements, legacyGeneral);
            return all[all.Count - 1];
        }

        /// <summary>
        /// Records made in General Testing by 2.4.0 or older carry no mark. They are recognised by the inspection they were
        /// saved in: when that sealed inspection is known to be General Testing, its closing record and every result it
        /// covered (same department, since the closing record before it) are General Testing too.
        /// </summary>
        /// <param name="generalInspectionIds">Ids of sealed inspections with work category GENERAL (the closing record's id).</param>
        public static HashSet<string> LegacyGeneral(IEnumerable<TestResultRecord> history, ICollection<string> generalInspectionIds)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (generalInspectionIds == null || generalInspectionIds.Count == 0) return found;
            var known = new HashSet<string>(generalInspectionIds.Select(Canonical), StringComparer.OrdinalIgnoreCase);
            var all = (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted).OrderBy(T).ToList();
            foreach (string closingId in new[] { LifecycleEvents.HardwareInspectionSaved, LifecycleEvents.QcDecision })
            {
                bool hardware = closingId == LifecycleEvents.HardwareInspectionSaved;
                DateTime previous = DateTime.MinValue;
                foreach (var closing in all.Where(r => r.TestId == closingId))
                {
                    if (known.Contains(Canonical(closing.TestResultId)))
                    {
                        found.Add(closing.TestResultId);
                        foreach (var r in all.Where(r => T(r) > previous && T(r) <= T(closing) && r.TestId != NewInspection &&
                                     (hardware ? string.Equals(r.Department, Testing.Departments.Hardware, StringComparison.OrdinalIgnoreCase)
                                               : !string.Equals(r.Department, Testing.Departments.Hardware, StringComparison.OrdinalIgnoreCase)) &&
                                     (LifecycleEvents.IsPlainTest(r.TestId) || LifecycleEvents.IsRepair(r.TestId) || r.TestId == LifecycleEvents.QcReturn)))
                            found.Add(r.TestResultId);
                    }
                    previous = T(closing);
                }
            }
            return found;
        }

        public const string ConfirmedByQc = "Confirmed by the QC PASS";

        /// <summary>
        /// The Final QC entered in the Inspection Hub counts for E-Commerce like the delivery check recorded here: the later
        /// of the two decides, and only after this inspection's QC decision.
        /// </summary>
        public static void ApplyHubFinalQc(InspectionSession session, string outcome, DateTime? atLocal, string by)
        {
            if (session == null || atLocal == null || string.IsNullOrEmpty(outcome)) return;
            var decision = session.Records.LastOrDefault(r => r.TestId == LifecycleEvents.QcDecision && !r.Deleted);
            if (decision == null || atLocal.Value < T(decision) || atLocal.Value < session.StartedAt) return;
            if (session.Ecommerce.CompletedAt != null && session.Ecommerce.CompletedAt.Value >= atLocal.Value) return;
            session.Ecommerce = new DepartmentProgress
            {
                Department = Testing.Departments.Ecommerce, State = outcome == "PASS" ? DepartmentState.Completed : DepartmentState.Failed,
                Result = outcome == "PASS" ? "PASS" : "HOLD", CompletedAt = atLocal, CompletedBy = by ?? "", Responsibility = "Final QC in the Inspection Hub",
            };
        }

        private static string Canonical(string id) => Guid.TryParse(id, out Guid g) ? g.ToString("D") : (id ?? "").Trim();

        /// <summary>General Testing: by its mark, or by being one of the older records known to be General Testing.</summary>
        public static bool IsGeneral(TestResultRecord r, ICollection<string> legacyGeneral) =>
            IsGeneral(r) || legacyGeneral != null && r?.TestResultId != null && legacyGeneral.Contains(r.TestResultId);

        private static void Evaluate(InspectionSession s, QcRequirements req, ICollection<string> legacyGeneral, ICollection<string> hardwareMandatory)
        {
            // General Testing has its own results; they never start, complete or fail a department.
            var records = s.Records.Where(r => !IsGeneral(r, legacyGeneral)).ToList();
            List<TestResultRecord> Tests(string dept) =>
                records.Where(r => string.Equals(r.Department, dept, StringComparison.OrdinalIgnoreCase) && LifecycleEvents.IsPlainTest(r.TestId) && r.Status != "NOT TESTED").ToList();
            var hw = Tests(Testing.Departments.Hardware); var sw = Tests(Testing.Departments.Software); var qc = Tests(Testing.Departments.Qc);
            var gate = QcGate.Evaluate(hw, sw, qc, req, hardwareFailuresOnly: !req.RequireHandoverOrder);

            // Each department is complete with its own required tests: Hardware is not asked for the Software or QC lists,
            // nor for the hardware tests QC wants to see (those belong to the QC gate, not to Hardware's own completion).
            var hardwareOwn = hardwareMandatory == null ? gate.Hardware
                : QcGate.Evaluate(Testing.Departments.Hardware, hw, hardwareMandatory, id => req.SkipAllowed(Testing.Departments.Hardware, id));
            s.Hardware = Saved(records, Testing.Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, hw, hardwareOwn);
            s.Software = Saved(records, Testing.Departments.Software, SoftwareInspectionSaved, sw, gate.Software);

            // QC: only the decision completes it. PASS is completed; FAIL is rework. Checklist work without a decision is in progress.
            s.Qc = new DepartmentProgress { Department = Testing.Departments.Qc };
            var decision = records.LastOrDefault(r => r.TestId == LifecycleEvents.QcDecision);
            var change = records.LastOrDefault(r => r.TestId == LifecycleEvents.HardwareChanged);
            if (decision != null && decision.Status == "PASS" && change != null && T(change) > T(decision))
            {
                s.Qc.State = DepartmentState.InProgress; s.Qc.Result = "RECHECK";   // a part was changed after QC PASS: QC has not seen this hardware
            }
            else if (decision != null)
            {
                s.Qc.State = decision.Status == "PASS" ? DepartmentState.Completed : DepartmentState.Failed;
                s.Qc.Result = decision.Status;
                Attribute(s.Qc, decision, Testing.Departments.Qc);
            }
            else if (qc.Count > 0) s.Qc.State = DepartmentState.InProgress;

            // Software without a save of its own is confirmed by the QC PASS: QC PASS is only possible when every required
            // Software test passed. (Inspections made before 2.4.2 have no Software save at all.) The Hub applies the same rule.
            if (s.Qc.State == DepartmentState.Completed && !records.Any(r => r.TestId == SoftwareInspectionSaved))
            {
                s.Software = new DepartmentProgress { Department = Testing.Departments.Software, State = DepartmentState.Completed, Result = "PASS" };
                Attribute(s.Software, decision, Testing.Departments.Software);
                s.Software.Responsibility = ConfirmedByQc;
            }

            // E-Commerce: the final check before delivery, possible only after QC PASS.
            s.Ecommerce = new DepartmentProgress { Department = Testing.Departments.Ecommerce };
            var delivery = decision == null ? null : records.LastOrDefault(r => r.TestId == LifecycleEvents.DeliveryDecision && T(r) > T(decision));
            if (delivery != null)
            {
                s.Ecommerce.State = delivery.Status == "PASS" ? DepartmentState.Completed : DepartmentState.Failed;
                s.Ecommerce.Result = delivery.Status == "PASS" ? "PASS" : "HOLD";
                Attribute(s.Ecommerce, delivery, Testing.Departments.Ecommerce);
            }
            else if (decision != null && records.Any(r => LifecycleEvents.IsDeliveryItem(r.TestId) && T(r) > T(decision))) s.Ecommerce.State = DepartmentState.InProgress;

            // 2.11 handovers: a transfer to a department that had finished opens its work again until it saves once more.
            // The earlier save stays on the department (who, when, the closing record); nothing is removed.
            s.Transfers = DepartmentTransfers.All(records);
            foreach (var p in s.Departments)
            {
                if (p.Closing == null) continue;
                var back = s.Transfers.LastOrDefault(t => string.Equals(t.To, p.Department, StringComparison.OrdinalIgnoreCase) && t.At > T(p.Closing));
                if (back == null) continue;
                p.Reopened = back;
                p.State = DepartmentState.InProgress;
                p.Result = DepartmentState.Returned;
            }
            string owner = s.Ecommerce.State != DepartmentState.Pending || s.Qc.State == DepartmentState.Completed ? Testing.Departments.Ecommerce
                         : s.Qc.State != DepartmentState.Pending ? Testing.Departments.Qc
                         : s.Software.State != DepartmentState.Pending ? Testing.Departments.Software : Testing.Departments.Hardware;
            s.Responsible = DepartmentTransfers.Current(records, owner);
        }

        /// <summary>Hardware and Software: completed by their "saved" record. Results recorded after the last save reopen the work.</summary>
        private static DepartmentProgress Saved(List<TestResultRecord> records, string department, string savedId, List<TestResultRecord> tests, DepartmentStatus gate)
        {
            var p = new DepartmentProgress { Department = department };
            var saved = records.LastOrDefault(r => r.TestId == savedId);
            if (saved == null) { if (tests.Count > 0) p.State = DepartmentState.InProgress; return p; }
            if (tests.Any(r => T(r) > T(saved))) { p.State = DepartmentState.InProgress; p.Result = "RETEST"; p.Closing = saved; return p; }   // reopened: not saved again yet
            bool failed = gate.Failed.Count > 0 || gate.SkippedNotAllowed.Count > 0;
            bool incomplete = gate.Missing.Count > 0;
            p.State = failed ? DepartmentState.Failed : incomplete ? DepartmentState.InProgress : DepartmentState.Completed;
            p.Result = failed ? "FAIL" : incomplete ? "INCOMPLETE" : "PASS";
            Attribute(p, saved, department);
            return p;
        }

        /// <summary>
        /// Counts for a dashboard: one entry per department and state ("Hardware:COMPLETED" → 3), plus "Overall:…",
        /// from the latest inspection of each laptop.
        /// </summary>
        public static Dictionary<string, int> Counts(IEnumerable<InspectionSession> latestPerLaptop)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            void Add(string key) { counts.TryGetValue(key, out int n); counts[key] = n + 1; }
            foreach (var s in latestPerLaptop ?? Enumerable.Empty<InspectionSession>())
            {
                foreach (var d in s.Departments) Add(d.Department + ":" + d.State);
                Add("Overall:" + s.Overall);
            }
            return counts;
        }
    }
}
