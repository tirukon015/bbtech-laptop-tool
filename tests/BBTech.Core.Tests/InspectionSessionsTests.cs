using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// A laptop is the master asset; an inspection is one pass through the departments. Each department is completed
    /// by its own saved record, by the employee who did it, and "Save as new inspection" starts a fresh inspection
    /// without touching the earlier ones.
    /// </summary>
    public sealed class InspectionSessionsTests : IDisposable
    {
        private const string H = Departments.Hardware, S = Departments.Software, Q = Departments.Qc;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-sessions-" + Guid.NewGuid().ToString("N"));
        private QcRepository _repo;
        private readonly DeviceRecord _device;
        private readonly QcRequirements _req = QcRequirements.Default();
        private DateTime _now = new DateTime(2026, 12, 15, 9, 0, 0);

        public InspectionSessionsTests()
        {
            Directory.CreateDirectory(_dir);
            _repo = Open();
            _device = _repo.RegisterDevice(QcStoreTests.LaptopA, new DeviceSpecs());
        }

        private QcRepository Open()
        {
            var open = QcRepository.Open(_dir, new FakeMachine(3), QcStoreTests.LaptopA, () => _now);
            Assert.True(open.Ok, open.Message);
            return open.Repository;
        }

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private List<TestResultRecord> History() => _repo.GetDeviceHistory(_device.DeviceId);
        private InspectionSession Latest() => InspectionSessions.Latest(History(), _req);

        private TestResultRecord Rec(string dept, string testId, string status, string details = null, string comment = null)
        {
            _now = _now.AddMinutes(1);
            return _repo.RecordTest(_device.DeviceId, testId, QcGate.Label(testId), status, "USB session", dept, comment, details, operatorId: "usb");
        }

        private void Tests(string dept, string status = "PASS") { foreach (var t in _req.Required(dept)) Rec(dept, t, status); }
        private void SaveHardware(string by) => Rec(H, LifecycleEvents.HardwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("All default tests recorded", by, "BBE-" + by, "Hardware"));
        private void SaveSoftware(string by) => Rec(S, InspectionSessions.SoftwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("saved", by, "BBE-" + by, "Software"));
        private void Decide(string outcome, string by) => Rec(Q, LifecycleEvents.QcDecision, outcome, InspectionSessions.WithEmployee("snapshot", by, "BBE-" + by, "QC"));
        private string NewInspection(string by, string reason)
        {
            string id = Guid.NewGuid().ToString("D");
            Rec(Q, InspectionSessions.NewInspection, "PASS", InspectionSessions.WithEmployee(InspectionSessions.MarkerDetails(id, Latest().Id), by, "BBE-" + by, "QC"), reason);
            return id;
        }

        [Fact]
        public void Hardware_completes_while_Software_and_QC_stay_pending_and_the_employee_is_recorded()
        {
            Assert.Equal(DepartmentState.Pending, Latest().Hardware.State);
            Tests(H);
            Assert.Equal(DepartmentState.InProgress, Latest().Hardware.State);   // tested, not saved: not completed yet
            SaveHardware("Amina");
            var s = Latest();
            Assert.Equal(DepartmentState.Completed, s.Hardware.State);
            Assert.Equal("PASS", s.Hardware.Result);
            Assert.Equal("Amina", s.Hardware.CompletedBy);                       // the employee, not the USB session
            Assert.Equal("BBE-Amina", s.Hardware.EmployeeRef);
            Assert.Equal("Hardware", s.Hardware.Responsibility);
            Assert.Equal(_now, s.Hardware.CompletedAt);
            Assert.Equal(DepartmentState.Pending, s.Software.State);
            Assert.Equal(DepartmentState.Pending, s.Qc.State);
            Assert.Equal(DepartmentState.Pending, s.Ecommerce.State);
            Assert.Equal(DepartmentState.InProgress, s.Overall);                 // one department never completes the laptop
        }

        [Fact]
        public void Software_completes_on_its_own_in_any_order()
        {
            Tests(S);
            SaveSoftware("Bilal");
            var s = Latest();
            Assert.Equal(DepartmentState.Completed, s.Software.State);
            Assert.Equal("Bilal", s.Software.CompletedBy);
            Assert.Equal(DepartmentState.Pending, s.Hardware.State);
            Assert.Equal(DepartmentState.Pending, s.Qc.State);
            Assert.NotEqual(DepartmentState.Completed, s.Overall);
        }

        [Fact]
        public void QC_stays_open_until_an_authorized_QC_employee_decides()
        {
            Tests(H); SaveHardware("Amina"); Tests(S); SaveSoftware("Bilal"); Tests(Q);
            Assert.Equal(DepartmentState.InProgress, Latest().Qc.State);         // the checklist alone is not a decision

            // The desktop asks this before a QC PASS is written; a non-approver is refused and nothing is recorded.
            var dir = new StaffDirectory
            {
                Departments = { new DirectoryDepartment { Code = "Hardware", Name = "Hardware", Workflow = DepartmentWorkflow.Hardware }, new DirectoryDepartment { Code = "QC", Name = "QC", Workflow = DepartmentWorkflow.Qc } },
                Employees = { new DirectoryEmployee { EmployeeId = "E1", Ref = "u1", Name = "Amina", Departments = { "Hardware" } }, new DirectoryEmployee { EmployeeId = "E2", Ref = "u2", Name = "Chen", Departments = { "QC" } } },
            };
            var approvers = QcApprovers.Unknown();
            Assert.False(approvers.MayPass(dir, dir.Employee("E1")));
            Assert.Equal(DepartmentState.InProgress, Latest().Qc.State);
            Assert.NotEqual(DepartmentState.Completed, Latest().Overall);

            Assert.True(approvers.MayPass(dir, dir.Employee("E2")));
            Decide("PASS", "Chen");
            var s = Latest();
            Assert.Equal(DepartmentState.Completed, s.Qc.State);
            Assert.Equal("Chen", s.Qc.CompletedBy);
            Assert.Equal(DepartmentState.Completed, s.Overall);
            Assert.Equal("All departments completed", s.OverallLabel);
        }

        [Fact]
        public void A_failed_QC_or_a_failed_department_is_never_a_successful_completion()
        {
            Tests(H); SaveHardware("Amina"); Tests(S); SaveSoftware("Bilal"); Tests(Q);
            Decide("FAIL", "Chen");
            var s = Latest();
            Assert.Equal(DepartmentState.Failed, s.Qc.State);
            Assert.Equal("FAIL", s.Qc.Result);
            Assert.Equal(DepartmentState.Failed, s.Overall);
            Assert.Equal(DepartmentState.Completed, s.Hardware.State);           // the other departments keep what they did

            // Hardware saved with a failed required test is Failed, not Completed.
            NewInspection("Chen", "rework");
            foreach (var t in _req.Required(H)) Rec(H, t, t == _req.Required(H).First() ? "FAIL" : "PASS");
            SaveHardware("Amina");
            Assert.Equal(DepartmentState.Failed, Latest().Hardware.State);
            Assert.Equal("FAIL", Latest().Hardware.Result);

            // The retest is a new record; the failure stays in the history. Until it is saved again the work is open.
            Rec(H, _req.Required(H).First(), "PASS");
            Assert.Equal(DepartmentState.InProgress, Latest().Hardware.State);
            Assert.Equal("RETEST", Latest().Hardware.Result);
            SaveHardware("Amina");
            Assert.Equal(DepartmentState.Completed, Latest().Hardware.State);
            Assert.Contains(History(), r => r.TestId == _req.Required(H).First() && r.Status == "FAIL");
        }

        [Fact]
        public void Saved_incomplete_is_not_completed()
        {
            Rec(H, _req.Required(H).First(), "PASS");
            SaveHardware("Amina");
            Assert.Equal(DepartmentState.InProgress, Latest().Hardware.State);
            Assert.Equal("INCOMPLETE", Latest().Hardware.Result);
            Assert.Equal("Amina", Latest().Hardware.CompletedBy);
        }

        [Fact]
        public void Save_as_new_inspection_makes_a_new_latest_inspection_and_leaves_the_old_one_untouched()
        {
            Tests(H); SaveHardware("Amina"); Tests(S); SaveSoftware("Bilal"); Tests(Q); Decide("PASS", "Chen");
            var before = InspectionSessions.Split(History(), _req);
            Assert.Single(before);
            string firstId = before[0].Id;
            var oldRecords = History().Select(r => r.TestResultId + "|" + r.Status + "|" + r.Details + "|" + r.CompletedAt).ToList();

            string newId = NewInspection("Dana", "returned by customer");
            var all = InspectionSessions.Split(History(), _req);
            Assert.Equal(2, all.Count);
            Assert.NotEqual(firstId, newId);
            Assert.True(Guid.TryParse(newId, out _));

            // The new one: latest, linked to the one before, created by the chosen employee, nothing carried over as a result.
            var fresh = all[1];
            Assert.True(fresh.IsLatest); Assert.False(all[0].IsLatest);
            Assert.Equal(newId, fresh.Id); Assert.Equal(2, fresh.Number);
            Assert.Equal(firstId, fresh.PreviousId);
            Assert.Equal("Dana", fresh.CreatedBy); Assert.Equal("returned by customer", fresh.Reason); Assert.Equal(_now, fresh.StartedAt);
            Assert.All(fresh.Departments, d => Assert.Equal(DepartmentState.Pending, d.State));
            Assert.Equal(DepartmentState.Pending, fresh.Overall);
            Assert.Equal(_device.DeviceId, fresh.Records.Select(r => r.DeviceId).Distinct().Single());   // same laptop

            // The old one: still there, still completed, every record byte for byte as it was.
            Assert.Equal(DepartmentState.Completed, all[0].Overall);
            Assert.Equal("Chen", all[0].Qc.CompletedBy);
            Assert.Equal(oldRecords, History().Take(oldRecords.Count).Select(r => r.TestResultId + "|" + r.Status + "|" + r.Details + "|" + r.CompletedAt).ToList());

            // The lifecycle of the new inspection does not see the old PASS results.
            Assert.Equal(LifecycleStatus.Received, LaptopLifecycle.Evaluate(fresh.Records, _req).Status);

            // New work goes to the new inspection only.
            Tests(H); SaveHardware("Emre");
            all = InspectionSessions.Split(History(), _req);
            Assert.Equal("Emre", all[1].Hardware.CompletedBy); Assert.Equal("Amina", all[0].Hardware.CompletedBy);
            Assert.Equal(DepartmentState.Pending, all[1].Qc.State); Assert.Equal(DepartmentState.Completed, all[0].Qc.State);

            // A third one links to the second.
            string third = NewInspection("Dana", "");
            all = InspectionSessions.Split(History(), _req);
            Assert.Equal(new[] { 1, 2, 3 }, all.Select(x => x.Number));
            Assert.Equal(newId, all[2].PreviousId); Assert.Equal(third, all[2].Id);
            Assert.Contains(LaptopLifecycle.Timeline(History()), e => e.Kind == "NEW_INSPECTION");
        }

        [Fact]
        public void Restarting_the_program_keeps_every_inspection_and_state()
        {
            Tests(H); SaveHardware("Amina"); Tests(S); SaveSoftware("Bilal"); Tests(Q); Decide("PASS", "Chen");
            string second = NewInspection("Dana", "second pass");
            Tests(S); SaveSoftware("Bilal");

            _repo = Open();   // the same store read again from disk
            var all = InspectionSessions.Split(History(), _req);
            Assert.Equal(2, all.Count);
            Assert.Equal(DepartmentState.Completed, all[0].Overall);
            Assert.Equal(second, all[1].Id); Assert.True(all[1].IsLatest);
            Assert.Equal(DepartmentState.Completed, all[1].Software.State); Assert.Equal("Bilal", all[1].Software.CompletedBy);
            Assert.Equal(DepartmentState.Pending, all[1].Hardware.State);
            Assert.Equal("Dana", all[1].CreatedBy);
        }

        [Fact]
        public void General_Testing_results_never_start_or_complete_a_department()
        {
            foreach (var t in _req.Required(H)) Rec(H, t, "PASS", InspectionSessions.AsGeneral(null));
            Rec(H, LifecycleEvents.HardwareInspectionSaved, "PASS", InspectionSessions.AsGeneral(InspectionSessions.WithEmployee("x", "Amina", "BBE-1", "General Testing")));
            var s = Latest();
            Assert.Equal(DepartmentState.Pending, s.Hardware.State);
            Assert.Equal(DepartmentState.Pending, s.Overall);
            Assert.Equal("x", InspectionSessions.ReadableDetails(History().Last().Details));
        }

        [Fact]
        public void Dashboard_counts_follow_the_departments_of_each_laptops_latest_inspection()
        {
            // Laptop A: Hardware completed, Software in progress.
            Tests(H); SaveHardware("Amina"); Rec(S, _req.Required(S).First(), "PASS");
            var a = Latest();

            // Laptop B (its own history): everything completed, then a new inspection with a QC FAIL.
            var t0 = new DateTime(2026, 12, 15, 12, 0, 0); int n = 0;
            TestResultRecord B(string dept, string id, string status, string details = null) =>
                new TestResultRecord { TestResultId = "b" + n, DeviceId = "B", Department = dept, TestId = id, Status = status, Details = details, CompletedAt = t0.AddMinutes(n++), OperatorName = "USB" };
            var b = new List<TestResultRecord>();
            b.AddRange(_req.Required(H).Select(t => B(H, t, "PASS"))); b.Add(B(H, LifecycleEvents.HardwareInspectionSaved, "PASS"));
            b.AddRange(_req.Required(S).Select(t => B(S, t, "PASS"))); b.Add(B(S, InspectionSessions.SoftwareInspectionSaved, "PASS"));
            b.Add(B(Q, LifecycleEvents.QcDecision, "PASS"));
            var counts = InspectionSessions.Counts(new[] { a, InspectionSessions.Latest(b, _req) });
            Assert.Equal(2, counts["Hardware:COMPLETED"]);
            Assert.Equal(1, counts["Software:COMPLETED"]); Assert.Equal(1, counts["Software:IN_PROGRESS"]);
            Assert.Equal(1, counts["QC:COMPLETED"]); Assert.Equal(1, counts["QC:PENDING"]);
            Assert.Equal(1, counts["Overall:COMPLETED"]); Assert.Equal(1, counts["Overall:IN_PROGRESS"]);

            b.Add(B(Q, InspectionSessions.NewInspection, "PASS", InspectionSessions.MarkerDetails("22222222-2222-2222-2222-222222222222", "x")));
            b.Add(B(Q, LifecycleEvents.QcDecision, "FAIL"));
            counts = InspectionSessions.Counts(new[] { a, InspectionSessions.Latest(b, _req) });
            Assert.Equal(1, counts["Hardware:COMPLETED"]); Assert.Equal(1, counts["Hardware:PENDING"]);
            Assert.Equal(1, counts["QC:FAILED"]);
            Assert.Equal(1, counts["Overall:FAILED"]); Assert.False(counts.ContainsKey("Overall:COMPLETED"));
        }
    }
}
