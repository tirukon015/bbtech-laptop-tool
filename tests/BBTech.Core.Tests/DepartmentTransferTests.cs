using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.11: handover between departments in any direction, reopening finished work, who actually tested, and each
    /// department being complete with its own tests. Everything is derived from the append-only history.
    /// </summary>
    public sealed class DepartmentTransferTests
    {
        private const string H = Departments.Hardware, S = Departments.Software, Q = Departments.Qc, E = Departments.Ecommerce;
        private readonly List<TestResultRecord> _history = new List<TestResultRecord>();
        private readonly QcRequirements _req = QcRequirements.Default();
        private DateTime _now = new DateTime(2026, 12, 20, 9, 0, 0);
        private static readonly string[] SixDefaults = TestCatalog.RequiredTests.Select(t => t.ToString()).ToArray();

        private TestResultRecord Rec(string dept, string testId, string status, string details = null, string comment = null)
        {
            _now = _now.AddMinutes(1);
            var r = new TestResultRecord
            {
                TestResultId = Guid.NewGuid().ToString("N"), TestId = testId, TestName = QcGate.Label(testId), Status = status, Department = dept,
                Details = details, Comment = comment, CompletedAt = _now, OperatorName = dept, OperatorId = "dept:" + dept,
            };
            _history.Add(r);
            return r;
        }

        private void Tests(string dept, string status = "PASS") { foreach (var t in _req.Required(dept)) Rec(dept, t, status); }
        private TestResultRecord SaveHardware(string by) => Rec(H, LifecycleEvents.HardwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("saved", by, "BBE-" + by, "Hardware"));
        private TestResultRecord SaveSoftware(string by) => Rec(S, InspectionSessions.SoftwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("saved", by, "BBE-" + by, "Software"));
        private TestResultRecord Decide(string outcome, string by) => Rec(Q, LifecycleEvents.QcDecision, outcome, InspectionSessions.WithEmployee("snapshot", by, "BBE-" + by, "QC"));
        private TestResultRecord Transfer(string from, string to, string by, string reason, string toPerson = null, string related = null) =>
            Rec(from, LifecycleEvents.Transfer, DepartmentTransfers.DirectionOf(from, to) == DepartmentTransfers.Backward ? "FAIL" : "PASS",
                InspectionSessions.WithEmployee(DepartmentTransfers.Details(from, to, "", toPerson, related), by, "BBE-" + by, from), reason);
        private InspectionSession Latest(ICollection<string> hardwareMandatory = null) => InspectionSessions.Split(_history, _req, null, hardwareMandatory).Last();

        // ---------------------------------------------------------------- direction and rules

        [Theory]
        [InlineData(H, S, "FORWARD")] [InlineData(H, E, "FORWARD")] [InlineData(S, Q, "FORWARD")]
        [InlineData(E, H, "BACKWARD")] [InlineData(Q, S, "BACKWARD")] [InlineData(S, H, "BACKWARD")]
        [InlineData("Packing", H, "TRANSFER")] [InlineData(H, "Packing", "TRANSFER")]
        public void Direction_follows_the_ordinary_order_and_any_pair_of_departments_is_allowed(string from, string to, string direction)
        {
            Assert.Equal(direction, DepartmentTransfers.DirectionOf(from, to));
            Assert.Null(DepartmentTransfers.Check(from, to, "the hinge is loose"));
            Assert.Null(LaptopLifecycle.CheckEvent(new LifecycleState(), from, LifecycleEvents.Transfer, "PASS", _req));
        }

        [Fact]
        public void A_return_needs_a_reason_and_a_laptop_is_not_sent_to_where_it_already_is()
        {
            Assert.NotNull(DepartmentTransfers.Check(Q, H, "  "));
            Assert.Null(DepartmentTransfers.Check(H, S, ""));          // the ordinary next step needs no explanation
            Assert.NotNull(DepartmentTransfers.Check(H, "hardware", "x"));
            Assert.NotNull(DepartmentTransfers.Check(H, "", "x"));
            Assert.Equal(S, DepartmentTransfers.Next(H));
            Assert.Equal(E, DepartmentTransfers.Next(Q));
            Assert.Null(DepartmentTransfers.Next(E));
        }

        [Fact]
        public void A_transfer_record_keeps_everything_that_has_to_be_tracked()
        {
            var r = Transfer(Q, H, "Chen", "Left hinge is loose", toPerson: "Amina", related: "Physical Inspection");
            var t = DepartmentTransfers.Parse(r);
            Assert.Equal(Q, t.From); Assert.Equal(H, t.To); Assert.True(t.IsBackward);
            Assert.Equal("Left hinge is loose", t.Reason);
            Assert.Equal("Amina", t.ToPerson);
            Assert.Equal("Physical Inspection", t.Related);
            Assert.Equal("Chen", t.InitiatedBy); Assert.Equal("BBE-Chen", t.InitiatorRef);
            Assert.Equal(_now, t.At);
            Assert.True(LifecycleEvents.IsStageEvent(r.TestId));       // a lifecycle event: never a test result, never deletable
            Assert.False(LifecycleEvents.IsPlainTest(r.TestId));
        }

        // ---------------------------------------------------------------- responsibility

        [Fact]
        public void The_laptop_is_always_with_one_department_and_a_transfer_moves_it()
        {
            Assert.Equal(H, Latest().Responsible.Department);
            Tests(H); SaveHardware("Amina");
            Transfer(H, S, "Amina", "");
            Assert.Equal(S, Latest().Responsible.Department);
            Tests(S); SaveSoftware("Bilal");
            Transfer(S, Q, "Bilal", "", toPerson: "Chen");
            var s = Latest();
            Assert.Equal(Q, s.Responsible.Department);
            Assert.Equal("Chen", s.Responsible.Person);
            Transfer(Q, H, "Chen", "Keyboard key N sticks");
            s = Latest();
            Assert.Equal(H, s.Responsible.Department);
            Assert.Equal(3, s.Transfers.Count);                        // the history is added to, never replaced
            Assert.Equal(new[] { "FORWARD", "FORWARD", "BACKWARD" }, s.Transfers.Select(t => t.Direction).ToArray());
        }

        // ---------------------------------------------------------------- reopening

        [Fact]
        public void A_return_opens_the_finished_department_again_and_keeps_the_first_testers_work()
        {
            Tests(H); var firstSave = SaveHardware("Amina");
            Tests(S); SaveSoftware("Bilal");
            Assert.Equal(DepartmentState.Completed, Latest().Hardware.State);
            int before = _history.Count;

            Transfer(Q, H, "Chen", "Keyboard key N sticks", related: "Keyboard");
            var s = Latest();
            Assert.Equal(DepartmentState.InProgress, s.Hardware.State);           // open again, not permanently finished
            Assert.Equal(DepartmentState.Returned, s.Hardware.Result);
            Assert.Equal("Chen", s.Hardware.Reopened.InitiatedBy);                // who reopened it
            Assert.Equal("Keyboard key N sticks", s.Hardware.Reopened.Reason);    // and why
            Assert.Equal("Amina", s.Hardware.CompletedBy);                        // the original tester's save is still there
            Assert.Same(firstSave, s.Hardware.Closing);
            Assert.Equal(DepartmentState.Completed, s.Software.State);            // other departments are untouched
            Assert.Equal(before + 1, _history.Count);                             // one record added, none changed

            // Another tester corrects the one test and saves: a new revision; the original results are all still there.
            Rec(H, "Keyboard", "PASS", comment: "key replaced");
            Assert.Equal(DepartmentState.Returned, Latest().Hardware.Result);     // still open until saved
            SaveHardware("Dawit");
            s = Latest();
            Assert.Equal(DepartmentState.Completed, s.Hardware.State);
            Assert.Equal("Dawit", s.Hardware.CompletedBy);
            Assert.Null(s.Hardware.Reopened);
            Assert.Contains(_history, r => ReferenceEquals(r, firstSave));
            Assert.Equal(2, _history.Count(r => r.TestId == "Keyboard" && r.Department == H));
        }

        [Fact]
        public void QC_and_ECommerce_can_be_reopened_too()
        {
            Tests(H); SaveHardware("Amina"); Tests(S); SaveSoftware("Bilal"); Tests(Q); Decide("PASS", "Chen");
            Assert.Equal(DepartmentState.Completed, Latest().Qc.State);
            Transfer(E, Q, "Esi", "Charger missing from the box");
            var s = Latest();
            Assert.Equal(DepartmentState.InProgress, s.Qc.State);
            Assert.Equal("Chen", s.Qc.CompletedBy);
            Assert.Equal("Esi", s.Qc.Reopened.InitiatedBy);
            Decide("PASS", "Chen");
            Assert.Equal(DepartmentState.Completed, Latest().Qc.State);
        }

        [Fact]
        public void A_forward_transfer_does_not_reopen_a_department_that_has_not_finished()
        {
            Tests(H); SaveHardware("Amina");
            Transfer(H, S, "Amina", "");
            var s = Latest();
            Assert.Equal(DepartmentState.Completed, s.Hardware.State);
            Assert.Equal(DepartmentState.Pending, s.Software.State);
            Assert.Null(s.Software.Reopened);
        }

        [Fact]
        public void In_the_ordered_workflow_a_transfer_back_counts_as_a_return()
        {
            _req.RequireHandoverOrder = true;
            Tests(H); Rec(H, LifecycleEvents.HardwareHandover, "PASS");
            Tests(S); Rec(S, LifecycleEvents.SoftwareHandover, "PASS");
            Assert.Equal(LifecycleStatus.ReadyForQc, LaptopLifecycle.Evaluate(_history, _req).Status);
            Transfer(Q, H, "Chen", "Battery swells");
            var state = LaptopLifecycle.Evaluate(_history, _req);
            Assert.Equal(LifecycleStatus.HardwareRework, state.Status);
            Assert.Equal(H, state.PendingReturnTarget);
            Assert.Equal(1, state.ReturnCount);
            Rec(H, LifecycleEvents.HardwareHandover, "PASS");                     // Hardware hands over again: back on its way
            Assert.NotEqual(LifecycleStatus.HardwareRework, LaptopLifecycle.Evaluate(_history, _req).Status);
        }

        [Fact]
        public void A_transfer_appears_in_the_laptops_timeline()
        {
            Transfer(Q, S, "Chen", "Windows is not activated", toPerson: "Bilal");
            var e = LaptopLifecycle.Timeline(_history).Single();
            Assert.Equal("RETURN", e.Kind);
            Assert.Contains("QC → Software", e.Title);
            Assert.Contains("Bilal", e.Title);
            Assert.Equal("Chen", e.Operator);
            Assert.Equal("Windows is not activated", e.Notes);
        }

        // ---------------------------------------------------------------- who actually tested

        [Fact]
        public void Each_test_belongs_to_the_employee_who_saved_it_not_to_whoever_saved_later()
        {
            var keyboard = Rec(H, "Keyboard", "PASS");
            var usb = Rec(H, "Usb", "FAIL");
            Assert.False(TesterAttribution.For(keyboard, _history).Known);        // not saved under a name yet
            Assert.Equal("not saved yet", TesterAttribution.Short(TesterAttribution.For(keyboard, _history)));
            SaveHardware("Riyad");

            Transfer(Q, H, "Chen", "USB port dead");
            var usbAgain = Rec(H, "Usb", "PASS");
            SaveHardware("John");

            var who = TesterAttribution.For(keyboard, _history);
            Assert.Equal("Riyad", who.Name);                                      // preserved after John reopened and saved
            Assert.Equal("BBE-Riyad", who.EmployeeRef);
            Assert.Equal("Hardware", who.Department);
            Assert.Equal("Riyad", TesterAttribution.For(usb, _history).Name);
            Assert.Equal("John", TesterAttribution.For(usbAgain, _history).Name);
        }

        [Fact]
        public void Software_and_QC_tests_are_attributed_by_their_own_saves_and_a_new_inspection_is_a_boundary()
        {
            var sw = Rec(S, "SoftwareDrivers", "PASS");
            SaveHardware("Riyad");                                                // another department's save says nothing about it
            Assert.False(TesterAttribution.For(sw, _history).Known);
            SaveSoftware("Bilal");
            Assert.Equal("Bilal", TesterAttribution.For(sw, _history).Name);
            var qc = Rec(Q, "QcOverall", "PASS");
            Decide("PASS", "Chen");
            Assert.Equal("Chen", TesterAttribution.For(qc, _history).Name);

            var orphan = Rec(H, "Keyboard", "PASS");
            Rec(Q, InspectionSessions.NewInspection, "PASS", InspectionSessions.MarkerDetails("n2", "n1"));
            SaveHardware("John");
            Assert.False(TesterAttribution.For(orphan, _history).Known);          // never saved in its own inspection
        }

        // ---------------------------------------------------------------- department-specific completion

        [Fact]
        public void Hardware_is_complete_with_its_own_six_tests_without_Software_or_QC_work()
        {
            foreach (string id in SixDefaults) Rec(H, id, "PASS");
            SaveHardware("Amina");
            // Measured against the long list QC wants to see, it used to read "saved incomplete".
            Assert.Equal("INCOMPLETE", Latest().Hardware.Result);
            var s = Latest(SixDefaults);
            Assert.Equal(DepartmentState.Completed, s.Hardware.State);
            Assert.Equal("PASS", s.Hardware.Result);
            Assert.Equal(DepartmentState.Pending, s.Software.State);              // nobody else's work is implied
            Assert.Equal(DepartmentState.Pending, s.Qc.State);
            Assert.Equal(DepartmentState.InProgress, s.Overall);                  // the whole inspection still follows the workflow
        }

        [Fact]
        public void Hardware_with_one_of_its_own_tests_missing_or_failed_is_not_complete()
        {
            foreach (string id in SixDefaults.Skip(1)) Rec(H, id, "PASS");
            SaveHardware("Amina");
            Assert.Equal("INCOMPLETE", Latest(SixDefaults).Hardware.Result);
            Rec(H, SixDefaults[0], "FAIL");
            SaveHardware("Amina");
            Assert.Equal(DepartmentState.Failed, Latest(SixDefaults).Hardware.State);
        }

        [Fact]
        public void A_warning_is_a_finished_test_not_a_missing_one()
        {
            foreach (string id in SixDefaults) Rec(H, id, id == "Battery" ? "WARNING" : "PASS");
            SaveHardware("Amina");
            Assert.Equal(DepartmentState.Completed, Latest(SixDefaults).Hardware.State);
            var gate = QcGate.Evaluate(H, _history.Where(r => LifecycleEvents.IsPlainTest(r.TestId)), SixDefaults);
            Assert.Empty(gate.Missing);
            Assert.Empty(gate.Failed);
        }

        // ---------------------------------------------------------------- issue reports

        [Fact]
        public void An_issue_report_is_traceable_to_the_laptops_inspection_and_never_counts_as_a_test()
        {
            var r = Rec(H, LifecycleEvents.IssueReport, "FAIL",
                InspectionSessions.WithEmployee(IssueReports.Details("Keyboard", "Keyboard", "FAIL"), "Riyad", "BBE-Riyad", "Hardware"), "Three keys do not register");
            var issue = IssueReports.All(_history).Single();
            Assert.Equal("Keyboard", issue.Section); Assert.Equal("FAIL", issue.RelatedResult);
            Assert.Equal("Three keys do not register", issue.Description);
            Assert.Equal("Riyad", issue.ReportedBy); Assert.Equal(H, issue.Department); Assert.Equal(_now, issue.At);
            Assert.False(LifecycleEvents.IsPlainTest(r.TestId));
            Assert.Equal(DepartmentState.Pending, Latest().Hardware.State);       // reporting is not testing
            Assert.Equal("ISSUE", LaptopLifecycle.Timeline(_history).Single().Kind);
        }
    }
}
