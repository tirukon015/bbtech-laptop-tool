using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Storage;

namespace BBTech.Core.Testing
{
    /// <summary>Small "key=value" lines kept in a record's Details (the same form <see cref="InspectionSessions"/> uses).</summary>
    internal static class DetailLines
    {
        public static string Clean(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        public static string Value(string details, string key)
        {
            foreach (string line in (details ?? "").Split('\n'))
                if (line.StartsWith(key, StringComparison.Ordinal)) return line.Substring(key.Length).Trim();
            return "";
        }

        public static string Build(params KeyValuePair<string, string>[] lines) =>
            string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Select(l => l.Key + Clean(l.Value)));

        public static KeyValuePair<string, string> L(string key, string value) => new KeyValuePair<string, string>(key, value);
    }

    /// <summary>One handover of a laptop from a department to another, as read from its record.</summary>
    public sealed class DepartmentTransfer
    {
        public string RecordId { get; set; } = "";
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        /// <summary><see cref="DepartmentTransfers.Forward"/>, <see cref="DepartmentTransfers.Backward"/> or <see cref="DepartmentTransfers.Sideways"/>.</summary>
        public string Direction { get; set; } = "";
        public string Reason { get; set; } = "";
        /// <summary>Who had the laptop before (the employee who last saved work in the sending department), when known.</summary>
        public string FromPerson { get; set; } = "";
        /// <summary>The person the laptop was handed to, when one was named.</summary>
        public string ToPerson { get; set; } = "";
        /// <summary>The test or inspection the transfer is about, when given.</summary>
        public string Related { get; set; } = "";
        public string InitiatedBy { get; set; } = "";
        public string InitiatorRef { get; set; } = "";
        public DateTime? At { get; set; }
        public bool IsBackward => Direction == DepartmentTransfers.Backward;
    }

    /// <summary>Which department holds the laptop now, and why.</summary>
    public sealed class Responsibility
    {
        public string Department { get; set; } = "";
        /// <summary>The named person, when a transfer named one.</summary>
        public string Person { get; set; } = "";
        public DateTime? Since { get; set; }
        /// <summary>The transfer that put the laptop there; null when it follows from the ordinary order of work.</summary>
        public DepartmentTransfer Transfer { get; set; }
    }

    /// <summary>
    /// Handover between departments in any direction (2.11). A transfer is one more record in the laptop's history;
    /// it never edits an earlier one. A transfer to a department that had already finished its work opens that
    /// work again (see <see cref="InspectionSessions"/>) until the department saves it once more.
    /// </summary>
    public static class DepartmentTransfers
    {
        public const string Forward = "FORWARD", Backward = "BACKWARD", Sideways = "TRANSFER";

        /// <summary>The ordinary order of work. A department that is not one of these has no direction.</summary>
        public static readonly string[] Order = { Departments.Hardware, Departments.Software, Departments.Qc, Departments.Ecommerce };

        private const string FromKey = "from=", ToKey = "to=", DirectionKey = "direction=", FromPersonKey = "from_person=", ToPersonKey = "to_person=", RelatedKey = "related=";

        private static int Index(string department) => Array.FindIndex(Order, d => string.Equals(d, (department ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>FORWARD when the destination comes later in the ordinary order, BACKWARD when earlier.</summary>
        public static string DirectionOf(string from, string to)
        {
            int a = Index(from), b = Index(to);
            return a < 0 || b < 0 || a == b ? Sideways : b > a ? Forward : Backward;
        }

        /// <summary>The department that ordinarily comes next, or null after the last one (or for a department outside the order).</summary>
        public static string Next(string department)
        {
            int i = Index(department);
            return i < 0 || i + 1 >= Order.Length ? null : Order[i + 1];
        }

        /// <summary>Why this transfer cannot be recorded, or null.</summary>
        public static string Check(string from, string to, string reason)
        {
            if (string.IsNullOrWhiteSpace(from)) return "The sending department is not known.";
            if (string.IsNullOrWhiteSpace(to)) return "Choose the department that receives the laptop.";
            if (string.Equals(from.Trim(), to.Trim(), StringComparison.OrdinalIgnoreCase)) return "The laptop is already with " + to.Trim() + ".";
            if (DirectionOf(from, to) != Forward && string.IsNullOrWhiteSpace(reason)) return "Say why the laptop goes back, so the other department knows what to check.";
            return null;
        }

        /// <summary>The Details of a transfer record (the employee who did it is added by <see cref="InspectionSessions.WithEmployee"/>).</summary>
        public static string Details(string from, string to, string fromPerson, string toPerson, string related) => DetailLines.Build(
            DetailLines.L(FromKey, from), DetailLines.L(ToKey, to), DetailLines.L(DirectionKey, DirectionOf(from, to)),
            DetailLines.L(FromPersonKey, fromPerson), DetailLines.L(ToPersonKey, toPerson), DetailLines.L(RelatedKey, related));

        public static DepartmentTransfer Parse(TestResultRecord r)
        {
            if (r == null || r.TestId != LifecycleEvents.Transfer) return null;
            var by = InspectionSessions.PerformedBy(r.Details);
            string from = DetailLines.Value(r.Details, FromKey), to = DetailLines.Value(r.Details, ToKey);
            string direction = DetailLines.Value(r.Details, DirectionKey);
            return new DepartmentTransfer
            {
                RecordId = r.TestResultId ?? "", From = from.Length > 0 ? from : r.Department ?? "", To = to,
                Direction = direction.Length > 0 ? direction : DirectionOf(from, to), Reason = r.Comment ?? "",
                FromPerson = DetailLines.Value(r.Details, FromPersonKey), ToPerson = DetailLines.Value(r.Details, ToPersonKey),
                Related = DetailLines.Value(r.Details, RelatedKey),
                InitiatedBy = by.Name.Length > 0 ? by.Name : r.OperatorName ?? "", InitiatorRef = by.EmployeeRef,
                At = r.CompletedAt ?? r.StartedAt,
            };
        }

        /// <summary>Every transfer in these records, oldest first.</summary>
        public static List<DepartmentTransfer> All(IEnumerable<TestResultRecord> records) =>
            (records ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && r.TestId == LifecycleEvents.Transfer)
            .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).Select(Parse).ToList();

        /// <summary>
        /// The department a record sends the laptop BACK to: QC's own return (its Details name the target), or a
        /// backward transfer. Null for every other record.
        /// </summary>
        public static string ReturnTarget(TestResultRecord r)
        {
            if (r == null) return null;
            if (r.TestId == LifecycleEvents.QcReturn) return r.Details;
            if (r.TestId != LifecycleEvents.Transfer) return null;
            var t = Parse(r);
            return t.IsBackward ? t.To : null;
        }

        /// <summary>
        /// Who holds the laptop now: the destination of the latest transfer of the inspection, otherwise the
        /// department the ordinary order of work says (<paramref name="ownerByStatus"/>).
        /// </summary>
        public static Responsibility Current(IEnumerable<TestResultRecord> inspectionRecords, string ownerByStatus)
        {
            var last = All(inspectionRecords).LastOrDefault(t => t.To.Length > 0);
            return last == null
                ? new Responsibility { Department = ownerByStatus ?? "" }
                : new Responsibility { Department = last.To, Person = last.ToPerson, Since = last.At, Transfer = last };
        }
    }

    /// <summary>A problem a tester reported about a laptop, as read from its record.</summary>
    public sealed class IssueReport
    {
        public string RecordId { get; set; } = "";
        public string Department { get; set; } = "";
        /// <summary>The test or part of the inspection the issue is about.</summary>
        public string Section { get; set; } = "";
        public string TestId { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>The latest result of that test when the issue was reported (PASS, FAIL…), when there was one.</summary>
        public string RelatedResult { get; set; } = "";
        public string ReportedBy { get; set; } = "";
        public string ReporterRef { get; set; } = "";
        public DateTime? At { get; set; }
    }

    /// <summary>Issue reports (2.11): kept in the laptop's history and queued for the Inspection Hub like other work notes.</summary>
    public static class IssueReports
    {
        private const string SectionKey = "section=", TestKey = "test=", ResultKey = "result=";

        public static string Details(string section, string testId, string relatedResult) => DetailLines.Build(
            DetailLines.L(SectionKey, section), DetailLines.L(TestKey, testId), DetailLines.L(ResultKey, relatedResult));

        public static IssueReport Parse(TestResultRecord r)
        {
            if (r == null || r.TestId != LifecycleEvents.IssueReport) return null;
            var by = InspectionSessions.PerformedBy(r.Details);
            return new IssueReport
            {
                RecordId = r.TestResultId ?? "", Department = r.Department ?? "", Section = DetailLines.Value(r.Details, SectionKey),
                TestId = DetailLines.Value(r.Details, TestKey), RelatedResult = DetailLines.Value(r.Details, ResultKey), Description = r.Comment ?? "",
                ReportedBy = by.Name.Length > 0 ? by.Name : r.OperatorName ?? "", ReporterRef = by.EmployeeRef, At = r.CompletedAt ?? r.StartedAt,
            };
        }

        public static List<IssueReport> All(IEnumerable<TestResultRecord> records) =>
            (records ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && r.TestId == LifecycleEvents.IssueReport)
            .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).Select(Parse).ToList();
    }

    /// <summary>Who performed one test.</summary>
    public sealed class TesterInfo
    {
        public string Name { get; set; } = "";
        /// <summary>The employee's permanent reference or number from the Hub; empty when the record has none.</summary>
        public string EmployeeRef { get; set; } = "";
        public string Department { get; set; } = "";
        /// <summary>When the work that contains the test was saved under this name; null while it is not saved.</summary>
        public DateTime? SavedAt { get; set; }
        /// <summary>False while the test has not been saved under anybody's name yet.</summary>
        public bool Known => Name.Length > 0;
        /// <summary>2.14: true when the result itself names its tester ("Add Tester"), not the save that closed the work.</summary>
        public bool OwnRecord { get; set; }
    }

    /// <summary>
    /// Who actually performed a test. The desktop asks "Who performed this inspection?" when work is saved, so a
    /// test belongs to the employee named on the first save of its department that follows it. A later save by
    /// another employee (after a return, or a retest) covers only the tests run after the earlier save, so the
    /// first tester keeps the tests they did. Never the name of whoever is looking at the laptop.
    /// 2.14: a result made after "Add Tester" names its tester itself; that name wins over any later save.
    /// </summary>
    public static class TesterAttribution
    {
        private static DateTime T(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;

        private static bool Closes(TestResultRecord closing, TestResultRecord test)
        {
            bool Dept(string d) => string.Equals(test.Department, d, StringComparison.OrdinalIgnoreCase);
            if (LifecycleEvents.IsDeliveryItem(test.TestId)) return closing.TestId == LifecycleEvents.DeliveryDecision;
            if (Dept(Departments.Hardware)) return closing.TestId == LifecycleEvents.HardwareInspectionSaved;
            if (Dept(Departments.Software)) return closing.TestId == InspectionSessions.SoftwareInspectionSaved || closing.TestId == LifecycleEvents.QcDecision;
            if (Dept(Departments.Qc)) return closing.TestId == LifecycleEvents.QcDecision;
            return false;
        }

        private static bool IsClosing(string testId) =>
            testId == LifecycleEvents.HardwareInspectionSaved || testId == InspectionSessions.SoftwareInspectionSaved || testId == LifecycleEvents.QcDecision || testId == LifecycleEvents.DeliveryDecision;

        /// <summary>The tester of <paramref name="test"/>, from the laptop's history. Never null; <see cref="TesterInfo.Known"/> says whether a name exists.</summary>
        public static TesterInfo For(TestResultRecord test, IEnumerable<TestResultRecord> history)
        {
            var none = new TesterInfo { Department = test?.Department ?? "" };
            if (test == null) return none;
            // 2.14: a result that names its own tester keeps that name, whoever saves the inspection later. Records made
            // before 2.14 carry no name of their own and are attributed by the closing save, exactly as before.
            var own = InspectionSessions.PerformedBy(test.Details);
            if (own.Name.Length > 0)
                return new TesterInfo
                {
                    Name = own.Name, EmployeeRef = own.EmployeeRef, Department = own.Department.Length > 0 ? own.Department : test.Department ?? "",
                    OwnRecord = !IsClosing(test.TestId), SavedAt = IsClosing(test.TestId) ? test.CompletedAt ?? test.StartedAt : null,
                };
            bool general = InspectionSessions.IsGeneral(test);
            foreach (var r in (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && T(r) >= T(test)).OrderBy(T))
            {
                if (ReferenceEquals(r, test) || r.TestResultId == test.TestResultId) continue;
                if (r.TestId == InspectionSessions.NewInspection) return none;      // a new inspection began before anyone saved it
                if (!Closes(r, test) || InspectionSessions.IsGeneral(r) != general) continue;
                var by = InspectionSessions.PerformedBy(r.Details);
                return new TesterInfo
                {
                    Name = by.Name.Length > 0 ? by.Name : r.OperatorName ?? "", EmployeeRef = by.EmployeeRef,
                    Department = by.Department.Length > 0 ? by.Department : test.Department ?? "", SavedAt = r.CompletedAt ?? r.StartedAt,
                };
            }
            return none;
        }

        /// <summary>"Riyad", or "not saved yet" while nobody has saved the work under their name.</summary>
        public static string Short(TesterInfo t) => t != null && t.Known ? t.Name : "not saved yet";
    }
}
