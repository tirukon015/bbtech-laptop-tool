using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BBTech.Core.Storage;

namespace BBTech.Core.Testing
{
    /// <summary>
    /// 2.14: a test created on the laptop ("Add New Test"). The employee types its title; the result is an ordinary
    /// result record of the department (Pass, Fail, Warning, Could not check or Skipped, with a comment). Its id is
    /// the prefix and the title, so the same title is the same test in every inspection of the laptop and every list
    /// that shows a test id stays readable.
    /// </summary>
    public static class CustomTests
    {
        public const string Prefix = "Custom:";
        public const int MaxTitle = 60;

        public static bool IsCustom(string testId) => testId != null && testId.Length > Prefix.Length && testId.StartsWith(Prefix, StringComparison.Ordinal);

        /// <summary>The title as it is stored: one line, single spaces, no separator characters, at most <see cref="MaxTitle"/> characters.</summary>
        public static string CleanTitle(string title)
        {
            var sb = new StringBuilder();
            bool space = false;
            foreach (char c in title ?? "")
            {
                char x = c == '|' ? '/' : c;
                if (char.IsControl(x) || char.IsWhiteSpace(x)) { space = sb.Length > 0; continue; }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(x);
            }
            string clean = sb.ToString();
            return clean.Length > MaxTitle ? clean.Substring(0, MaxTitle).TrimEnd() : clean;
        }

        /// <summary>The test id of a title; null when the title is empty.</summary>
        public static string IdFor(string title)
        {
            string clean = CleanTitle(title);
            return clean.Length == 0 ? null : Prefix + clean;
        }

        /// <summary>The title of a custom test id (the id itself for any other test).</summary>
        public static string Title(string testId) => IsCustom(testId) ? testId.Substring(Prefix.Length) : testId ?? "";

        /// <summary>Why a title cannot be used (shown to the employee), or null. <paramref name="existingNames"/> are the names of the tests the screen already offers.</summary>
        public static string Check(string title, IEnumerable<string> existingNames = null)
        {
            string clean = CleanTitle(title);
            if (clean.Length < 3) return "Type a name for the test (at least 3 characters).";
            if ((existingNames ?? Enumerable.Empty<string>()).Any(n => string.Equals((n ?? "").Trim(), clean, StringComparison.OrdinalIgnoreCase)))
                return "A test named \"" + clean + "\" already exists. Use it, or choose another name.";
            return null;
        }
    }

    /// <summary>
    /// 2.14: which tests one department shows in one inspection. The required tests are always shown and are not part
    /// of the stored selection; "All tests" shows every test the department offers; otherwise the optional tests the
    /// employee added are shown, in the order they were added. Immutable: every change gives a new selection, which
    /// the caller saves as a new record.
    /// </summary>
    public sealed class TestSelection
    {
        public string Department { get; }
        public TestMode Mode { get; }
        /// <summary>The optional tests added to the selection (built-in ids and custom test ids), in the order they were added.</summary>
        public IReadOnlyList<string> Added { get; }
        /// <summary>The record this selection was read from; null for the default (nothing chosen yet in this inspection).</summary>
        public TestResultRecord Record { get; }

        public TestSelection(string department, TestMode mode = TestMode.Required, IEnumerable<string> added = null, TestResultRecord record = null)
        {
            Department = department ?? "";
            Mode = mode;
            var list = new List<string>();
            foreach (string id in added ?? Enumerable.Empty<string>())
                if (!string.IsNullOrWhiteSpace(id) && !list.Contains(id.Trim(), StringComparer.Ordinal)) list.Add(id.Trim());
            Added = list.AsReadOnly();
            Record = record;
        }

        public bool IsAdded(string testId) => Added.Contains(testId, StringComparer.Ordinal);

        public TestSelection WithMode(TestMode mode) => new TestSelection(Department, mode, Added);

        /// <summary>Adds tests; one that is already selected keeps its place.</summary>
        public TestSelection With(IEnumerable<string> testIds) => new TestSelection(Department, Mode, Added.Concat(testIds ?? Enumerable.Empty<string>()));

        /// <summary>
        /// Removes one optional test from the selection. Required tests cannot be removed (the selection is returned
        /// unchanged). Removing a test while every test is shown leaves "All tests": the other optional tests stay
        /// selected one by one, as in the first version. Results are never touched by this.
        /// </summary>
        public TestSelection Without(string testId, IEnumerable<string> required, IEnumerable<string> optional)
        {
            if ((required ?? Enumerable.Empty<string>()).Contains(testId, StringComparer.Ordinal)) return this;
            var added = Mode == TestMode.AllTests ? (optional ?? Enumerable.Empty<string>()).Concat(Added) : Added;
            return new TestSelection(Department, TestMode.Required, added.Where(id => !string.Equals(id, testId, StringComparison.Ordinal)));
        }

        /// <summary>
        /// The tests to show, in a stable order: the required tests as given, then the optional built-in tests in the
        /// order the department lists them, then the custom tests in the order they were added.
        /// </summary>
        public IReadOnlyList<string> Shown(IEnumerable<string> required, IEnumerable<string> optional)
        {
            var req = (required ?? Enumerable.Empty<string>()).ToList();
            var opt = (optional ?? Enumerable.Empty<string>()).Where(id => !req.Contains(id, StringComparer.Ordinal)).ToList();
            var shown = new List<string>(req);
            shown.AddRange(Mode == TestMode.AllTests ? opt : opt.Where(IsAdded));
            shown.AddRange(Added.Where(id => CustomTests.IsCustom(id) && !shown.Contains(id, StringComparer.Ordinal)));
            return shown;
        }

        /// <summary>True for a shown test that may be taken out of the selection again (every shown test that is not required).</summary>
        public bool CanRemove(string testId, IEnumerable<string> required) => !(required ?? Enumerable.Empty<string>()).Contains(testId, StringComparer.Ordinal);

        // ---- the stored form (Details of a LifecycleEvents.TestSelection record)

        internal const string ModeKey = "selection_mode=", TestKey = "selected=";
        internal const string RequiredWord = "REQUIRED", AllWord = "ALL";

        public string ToDetails() =>
            string.Join("\n", new[] { ModeKey + (Mode == TestMode.AllTests ? AllWord : RequiredWord) }.Concat(Added.Select(id => TestKey + DetailLines.Clean(id))));

        /// <summary>The selection in words (the record's Comment, shown in the laptop's history).</summary>
        public string Summary(Func<string, string> name = null)
        {
            name = name ?? QcGate.Label;
            if (Mode == TestMode.AllTests) return "All tests" + (Added.Any(CustomTests.IsCustom) ? ", with " + string.Join(", ", Added.Where(CustomTests.IsCustom).Select(name)) : "");
            return Added.Count == 0 ? "Required tests only" : "Required tests and " + string.Join(", ", Added.Select(name));
        }
    }

    /// <summary>
    /// Reads the test selection from a laptop's records. Nothing is stored as a setting: the selection of a department
    /// is its latest <see cref="LifecycleEvents.TestSelection"/> record in the latest inspection, so it survives a
    /// restart, travels with the laptop's history and starts fresh with every new inspection.
    /// </summary>
    public static class TestSelections
    {
        public const string RecordName = "Test selection";

        public static bool IsSelection(TestResultRecord r) => r != null && r.TestId == LifecycleEvents.TestSelection;

        /// <summary>The selection one record holds; null for any other record.</summary>
        public static TestSelection Parse(TestResultRecord r)
        {
            if (!IsSelection(r)) return null;
            var added = new List<string>();
            var mode = TestMode.Required;
            foreach (string raw in (r.Details ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith(TestSelection.ModeKey, StringComparison.Ordinal)) mode = line.Substring(TestSelection.ModeKey.Length).Trim() == TestSelection.AllWord ? TestMode.AllTests : TestMode.Required;
                else if (line.StartsWith(TestSelection.TestKey, StringComparison.Ordinal)) added.Add(line.Substring(TestSelection.TestKey.Length));
            }
            return new TestSelection(r.Department, mode, added, r);
        }

        /// <summary>
        /// The selection of <paramref name="department"/> in the laptop's latest inspection. General Testing and
        /// departmental work each have their own. The default (required tests only) when nothing was chosen.
        /// </summary>
        public static TestSelection Current(IEnumerable<TestResultRecord> history, string department, bool general = false)
        {
            var record = SalesChannels.LatestInspection(history)
                .LastOrDefault(r => IsSelection(r) && string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase) && InspectionSessions.IsGeneral(r) == general);
            return Parse(record) ?? new TestSelection(department);
        }

        /// <summary>
        /// The custom tests this laptop already knows for a department (from results and earlier selections, in any
        /// inspection), oldest first: offered again by "Add More Tests" so a title is typed once.
        /// </summary>
        public static List<string> KnownCustomTests(IEnumerable<TestResultRecord> history, string department)
        {
            var found = new List<string>();
            void Add(string id) { if (CustomTests.IsCustom(id) && !found.Contains(id, StringComparer.Ordinal)) found.Add(id); }
            foreach (var r in (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue))
            {
                if (IsSelection(r)) foreach (string id in Parse(r).Added) Add(id);
                else Add(r.TestId);
            }
            return found;
        }
    }

    /// <summary>One selected test and where it stands in the inspection ("View Selected Tests").</summary>
    public sealed class SelectedTest
    {
        public string TestId { get; set; }
        public string Name { get; set; }
        public bool Required { get; set; }
        /// <summary>The latest result in this inspection; null while the test is pending.</summary>
        public TestResultRecord Latest { get; set; }
        /// <summary>Who performed the latest result; null while pending.</summary>
        public TesterInfo Tester { get; set; }
        public bool Done => Latest != null && ResultDisplay.For(Latest.Status).Done;
        public DateTime? At => Done ? Latest.CompletedAt ?? Latest.StartedAt : null;
        /// <summary>"Passed", "Failed", "Warning"… for a finished test; "Pending" otherwise.</summary>
        public string StateWord => Done ? ResultDisplay.For(Latest.Status).Word : "Pending";
        /// <summary>Pass, Fail, Warn or Neutral: the colour family of the state.</summary>
        public string Tone => Done ? ResultDisplay.For(Latest.Status).Tone : "Neutral";
    }

    /// <summary>The selected tests of a department with their results, and the counts shown above them.</summary>
    public sealed class SelectedTests
    {
        public List<SelectedTest> Rows { get; } = new List<SelectedTest>();
        public int Selected => Rows.Count;
        public int Done => Rows.Count(r => r.Done);
        public int Remaining => Selected - Done;
        public int Passed => Rows.Count(r => r.Done && r.Latest.Status == "PASS");
        public int Failed => Rows.Count(r => r.Done && r.Latest.Status == "FAIL");

        /// <summary>"8 selected, 5 done, 3 remaining".</summary>
        public string CountsText => Selected + " selected, " + Done + " done, " + Remaining + " remaining";

        /// <param name="shown">The selected test ids in display order (see <see cref="TestSelection.Shown"/>).</param>
        /// <param name="records">The records of the inspection being worked on (the department's latest result per test is used).</param>
        /// <param name="history">The laptop's whole history, for the tester of each result.</param>
        public static SelectedTests Build(IEnumerable<string> shown, IEnumerable<string> required, string department, IEnumerable<TestResultRecord> records,
            IEnumerable<TestResultRecord> history, Func<string, string> name = null)
        {
            name = name ?? QcGate.Label;
            var req = new HashSet<string>(required ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var all = (records ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase)).ToList();
            var whole = (history ?? all).ToList();
            var result = new SelectedTests();
            foreach (string id in shown ?? Enumerable.Empty<string>())
            {
                var latest = all.LastOrDefault(r => r.TestId == id);
                var row = new SelectedTest { TestId = id, Name = name(id), Required = req.Contains(id), Latest = latest };
                if (row.Done) row.Tester = TesterAttribution.For(latest, whole);
                result.Rows.Add(row);
            }
            return result;
        }
    }

    /// <summary>One employee who contributed results to an inspection.</summary>
    public sealed class InspectionTester
    {
        public string Name { get; set; } = "";
        public string EmployeeRef { get; set; } = "";
        /// <summary>The departments the employee's results were recorded for, in the order they first appear.</summary>
        public List<string> Departments { get; } = new List<string>();
        /// <summary>How many results of the inspection are theirs (every run counts, a retest too).</summary>
        public int Results { get; set; }
        public DateTime? First { get; set; }
        public DateTime? Last { get; set; }

        /// <summary>"Riyad (Hardware, 6 results)".</summary>
        public string Label => Name + " (" + string.Join(" and ", Departments) + ", " + Results + (Results == 1 ? " result" : " results") + ")";
    }

    /// <summary>Who worked on an inspection, from its records. Results nobody has been named for yet are counted apart.</summary>
    public static class InspectionTesters
    {
        /// <param name="inspection">The records of one inspection.</param>
        /// <param name="history">The laptop's whole history (a result may be attributed by a save that follows it).</param>
        /// <param name="unnamed">How many results have no tester yet (the name is chosen with Add Tester or when the inspection is saved).</param>
        public static List<InspectionTester> Of(IEnumerable<TestResultRecord> inspection, IEnumerable<TestResultRecord> history, out int unnamed)
        {
            unnamed = 0;
            var list = new List<InspectionTester>();
            var whole = (history ?? Enumerable.Empty<TestResultRecord>()).ToList();
            foreach (var r in (inspection ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted && ResultDisplay.For(r.Status).Done
                         && (LifecycleEvents.IsPlainTest(r.TestId) || LifecycleEvents.IsDeliveryItem(r.TestId))).OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue))
            {
                var by = TesterAttribution.For(r, whole);
                if (!by.Known) { unnamed++; continue; }
                var t = list.FirstOrDefault(x => string.Equals(x.Name, by.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(x.EmployeeRef, by.EmployeeRef, StringComparison.OrdinalIgnoreCase));
                if (t == null) list.Add(t = new InspectionTester { Name = by.Name, EmployeeRef = by.EmployeeRef });
                string dept = string.IsNullOrEmpty(r.Department) ? by.Department : r.Department;
                if (!string.IsNullOrEmpty(dept) && !t.Departments.Contains(dept, StringComparer.OrdinalIgnoreCase)) t.Departments.Add(dept);
                t.Results++;
                var at = r.CompletedAt ?? r.StartedAt;
                if (t.First == null) t.First = at;
                t.Last = at;
            }
            return list;
        }
    }
}
