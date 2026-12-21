using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Security;
using BBTech.Core.Settings;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.14: the flexible test selection of the first version, brought back on the laptop's append-only records.
    /// Which tests an inspection shows (Required / All tests / Add More Tests / remove), tests created on the laptop
    /// (Add New Test), and several testers in one inspection (Add Tester). Everything is derived from the records, and
    /// no change of the selection or of the tester touches a record that already exists.
    /// </summary>
    public sealed class TestSelectionTests : IDisposable
    {
        private const string H = Departments.Hardware, S = Departments.Software, Q = Departments.Qc;
        private static readonly string[] Required = TestCatalog.RequiredTests.Select(t => t.ToString()).ToArray();
        private static readonly string[] Optional = { "Camera", "Microphone", "Speaker", "WiFi", "Usb", "Ram", "Headphone", "Bluetooth" };

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-selection-" + Guid.NewGuid().ToString("N"));
        private readonly QcRepository _repo;
        private readonly DeviceRecord _device;
        private readonly QcRequirements _req = QcRequirements.Default();
        private DateTime _now = new DateTime(2026, 12, 21, 9, 0, 0);

        public TestSelectionTests()
        {
            Directory.CreateDirectory(_dir);
            var open = QcRepository.Open(_dir, new FakeMachine(5), QcStoreTests.LaptopA, () => _now);
            Assert.True(open.Ok, open.Message);
            _repo = open.Repository;
            _device = _repo.RegisterDevice(QcStoreTests.LaptopA, new DeviceSpecs());
        }

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private List<TestResultRecord> History() => _repo.GetDeviceHistory(_device.DeviceId);

        /// <summary>One record, written the way the desktop writes it: through the lifecycle rule, then appended.</summary>
        private TestResultRecord Rec(string dept, string testId, string status, string comment = null, string details = null, string name = null)
        {
            Assert.Null(LaptopLifecycle.CheckEvent(LaptopLifecycle.Evaluate(History(), _req), dept, testId, status, _req));
            _now = _now.AddMinutes(1);
            return _repo.RecordTest(_device.DeviceId, testId, name ?? QcGate.Label(testId), status, dept, dept, comment, details, operatorId: "dept:" + dept);
        }

        /// <summary>A result recorded while a tester is set with Add Tester.</summary>
        private TestResultRecord RecBy(string tester, string dept, string testId, string status, string comment = null) =>
            Rec(dept, testId, status, comment, InspectionSessions.StampTester(null, testId, tester, "BBE-" + tester, dept));

        private TestSelection Save(TestSelection next, bool general = false)
        {
            Rec(next.Department, LifecycleEvents.TestSelection, "PASS", next.Summary(), general ? InspectionSessions.AsGeneral(next.ToDetails()) : next.ToDetails(), TestSelections.RecordName);
            return TestSelections.Current(History(), next.Department, general);
        }

        private TestSelection Current(string dept = H, bool general = false) => TestSelections.Current(History(), dept, general);
        private void NewInspection() => Rec(Q, InspectionSessions.NewInspection, "PASS", "Returned by customer", InspectionSessions.MarkerDetails(Guid.NewGuid().ToString("D"), ""));
        private TestResultRecord SaveHardware(string by) => Rec(H, LifecycleEvents.HardwareInspectionSaved, "PASS", null, InspectionSessions.WithEmployee("saved", by, "BBE-" + by, H));

        /// <summary>Every record as stored, by id: what "nothing was changed" is checked against.</summary>
        private Dictionary<string, string> Stored() => History().ToDictionary(r => r.TestResultId, r => Encoding.UTF8.GetString(Json.ToBytes(r)));

        private static void AssertUnchanged(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            foreach (var kv in before)
            {
                Assert.True(after.ContainsKey(kv.Key), "A record disappeared: " + kv.Value);
                Assert.Equal(kv.Value, after[kv.Key]);
            }
        }

        // ---------------------------------------------------------------- the selection

        [Fact]
        public void Without_any_choice_the_selection_is_the_required_tests_only()
        {
            var s = Current();
            Assert.Equal(TestMode.Required, s.Mode);
            Assert.Empty(s.Added);
            Assert.Null(s.Record);
            Assert.Equal(Required, s.Shown(Required, Optional));
            Assert.Equal("Required tests only", s.Summary());
        }

        [Fact]
        public void Added_tests_are_shown_after_the_required_ones_in_the_departments_own_order()
        {
            // Chosen in another order than the department lists them: the list does not jump about.
            var s = Save(Current().With(new[] { "Usb", "Camera" }));
            Assert.Equal(Required.Concat(new[] { "Camera", "Usb" }), s.Shown(Required, Optional));
            s = Save(s.With(new[] { "Speaker", "Camera" }));                      // adding one that is there keeps it once
            Assert.Equal(Required.Concat(new[] { "Camera", "Speaker", "Usb" }), s.Shown(Required, Optional));
            Assert.Equal(new[] { "Usb", "Camera", "Speaker" }, s.Added);          // what was added, in the order it was added
            Assert.NotNull(s.Record);
            Assert.Equal("Required tests and USB, Camera, Sound", s.Summary());
        }

        [Fact]
        public void An_added_test_can_be_removed_again_and_a_required_test_never()
        {
            var s = Save(Current().With(new[] { "Camera", "Usb" }));
            s = Save(s.Without("Camera", Required, Optional));
            Assert.Equal(Required.Concat(new[] { "Usb" }), s.Shown(Required, Optional));
            Assert.True(s.CanRemove("Usb", Required));

            foreach (string id in Required)
            {
                Assert.False(s.CanRemove(id, Required));
                var same = s.Without(id, Required, Optional);
                Assert.Same(s, same);                                             // nothing changes, so nothing is saved
                Assert.Contains(id, same.Shown(Required, Optional));
            }
        }

        [Fact]
        public void All_tests_shows_everything_and_removing_one_keeps_the_others_selected()
        {
            var s = Save(Current().With(new[] { "Camera" }).WithMode(TestMode.AllTests));
            Assert.Equal(TestMode.AllTests, s.Mode);
            Assert.Equal(Required.Concat(Optional), s.Shown(Required, Optional));

            s = Save(s.Without("Bluetooth", Required, Optional));                 // as in the first version: no longer "all"
            Assert.Equal(TestMode.Required, s.Mode);
            Assert.Equal(Required.Concat(Optional.Where(id => id != "Bluetooth")), s.Shown(Required, Optional));

            s = Save(s.WithMode(TestMode.AllTests));
            Assert.Contains("Bluetooth", s.Shown(Required, Optional));
            s = Save(s.WithMode(TestMode.Required));                              // back: the tests added one by one are still there
            Assert.DoesNotContain("Bluetooth", s.Shown(Required, Optional));
            Assert.Contains("Camera", s.Shown(Required, Optional));
        }

        [Fact]
        public void The_selection_is_read_from_the_records_and_survives_reopening_the_store()
        {
            Save(Current().With(new[] { "Camera", CustomTests.IdFor("Hinge cover") }));
            var reopened = QcRepository.Open(_dir, new FakeMachine(5), QcStoreTests.LaptopA, () => _now);
            Assert.True(reopened.Ok, reopened.Message);
            var s = TestSelections.Current(reopened.Repository.GetDeviceHistory(_device.DeviceId), H);
            Assert.Equal(Required.Concat(new[] { "Camera", "Custom:Hinge cover" }), s.Shown(Required, Optional));
        }

        [Fact]
        public void A_new_inspection_starts_with_the_required_tests_again()
        {
            Rec(H, "Keyboard", "PASS");
            Save(Current().With(new[] { "Camera", CustomTests.IdFor("Hinge cover") }).WithMode(TestMode.AllTests));
            NewInspection();
            var s = Current();
            Assert.Equal(TestMode.Required, s.Mode);
            Assert.Equal(Required, s.Shown(Required, Optional));
            // The custom test is still known to the laptop, so it can be added again without typing it.
            Assert.Equal(new[] { "Custom:Hinge cover" }, TestSelections.KnownCustomTests(History(), H));
        }

        [Fact]
        public void Each_department_and_General_Testing_have_their_own_selection()
        {
            Save(Current(H).With(new[] { "Camera" }));
            Save(Current(Q).With(new[] { CustomTests.IdFor("Box label") }));
            Save(Current(H, general: true).WithMode(TestMode.AllTests), general: true);

            Assert.Equal(new[] { "Camera" }, Current(H).Added);
            Assert.Equal(TestMode.Required, Current(H).Mode);
            Assert.Equal(new[] { "Custom:Box label" }, Current(Q).Added);
            Assert.Empty(Current(S).Added);
            Assert.Equal(TestMode.AllTests, Current(H, general: true).Mode);
            Assert.Empty(Current(H, general: true).Added);
        }

        [Fact]
        public void A_selection_record_is_evidence_never_a_test()
        {
            var record = Rec(H, LifecycleEvents.TestSelection, "PASS", "Required tests and Camera", Current().With(new[] { "Camera" }).ToDetails(), TestSelections.RecordName);
            Assert.True(LifecycleEvents.IsEvidence(record.TestId));
            Assert.False(LifecycleEvents.IsPlainTest(record.TestId));
            Assert.NotNull(ResultAuthorization.CheckDelete(new OperatorRecord { Active = true, Permissions = new List<string> { AppPermissions.All } }, record.TestId));

            // It starts no department, completes none and is in no sealed inspection.
            var session = InspectionSessions.Latest(History(), _req);
            Assert.Equal(DepartmentState.Pending, session.Hardware.State);
            Rec(H, "Keyboard", "PASS");
            var saved = SaveHardware("Riyad");
            var hw = InspectionSealer.HardwareSession(History(), saved, "2.14.0", Required).Value;
            Assert.DoesNotContain(hw.Results, r => r.TestId == LifecycleEvents.TestSelection);
            var entry = LaptopLifecycle.Timeline(History()).Single(e => e.Kind == "TEST_SELECTION");
            Assert.Equal("Test selection changed", entry.Title);
            Assert.Equal("Required tests and Camera", entry.Notes);
        }

        // ---------------------------------------------------------------- a test created on the laptop

        [Theory]
        [InlineData("Hinge cover", "Custom:Hinge cover")]
        [InlineData("  Hinge \t cover \r\n", "Custom:Hinge cover")]
        [InlineData("Left|right speaker", "Custom:Left/right speaker")]
        [InlineData("   ", null)]
        [InlineData(null, null)]
        public void A_custom_test_id_is_its_cleaned_title(string title, string id)
        {
            Assert.Equal(id, CustomTests.IdFor(title));
            if (id != null) { Assert.True(CustomTests.IsCustom(id)); Assert.Equal(id.Substring(7), CustomTests.Title(id)); Assert.Equal(CustomTests.Title(id), QcGate.Label(id)); }
        }

        [Fact]
        public void A_custom_title_is_checked_before_it_is_used()
        {
            Assert.NotNull(CustomTests.Check("ab"));
            Assert.NotNull(CustomTests.Check("keyboard", new[] { "Keyboard", "Touchpad" }));        // a built-in test already has this name
            Assert.Null(CustomTests.Check("Hinge cover", new[] { "Keyboard", "Touchpad" }));
            Assert.True(CustomTests.IdFor(new string('x', 200)).Length <= CustomTests.Prefix.Length + CustomTests.MaxTitle);
            Assert.False(CustomTests.IsCustom("Keyboard"));
            Assert.False(CustomTests.IsCustom("Custom:"));
            Assert.Equal("Keyboard", CustomTests.Title("Keyboard"));
        }

        [Fact]
        public void A_custom_test_is_recorded_like_any_other_test_and_read_back_whole()
        {
            string id = CustomTests.IdFor("Hinge cover");
            var department = new OperatorRecord { OperatorId = "dept:Hardware", Name = "Hardware", Active = true, Permissions = new List<string> { AppPermissions.HardwareTest } };
            Assert.Null(ResultAuthorization.CheckRecord(department, H, id));                         // the department session may record it
            Assert.Null(LaptopLifecycle.CheckEvent(LaptopLifecycle.Evaluate(History(), _req), H, id, "FAIL", _req));
            Assert.True(LifecycleEvents.IsPlainTest(id));

            Save(Current().With(new[] { id }));
            var written = RecBy("Riyad", H, id, "FAIL", "Left hinge cover is cracked");

            var read = History().Single(r => r.TestId == id);
            Assert.Equal(written.TestResultId, read.TestResultId);
            Assert.Equal("FAIL", read.Status);
            Assert.Equal("Left hinge cover is cracked", read.Comment);
            Assert.Equal(H, read.Department);
            Assert.Equal("Hinge cover", read.TestName);
            Assert.Equal(_device.DeviceId, read.DeviceId);
            Assert.Equal(_now, read.CompletedAt);
            var tester = TesterAttribution.For(read, History());
            Assert.Equal("Riyad", tester.Name);
            Assert.Equal("BBE-Riyad", tester.EmployeeRef);
            Assert.Equal(H, tester.Department);
            Assert.True(tester.OwnRecord);
            Assert.Equal("", InspectionSessions.ReadableDetails(read.Details));                      // the tester mark is not shown as evidence

            // It belongs to the inspection it was recorded in, and to no other.
            NewInspection();
            var sessions = InspectionSessions.Split(History(), _req);
            Assert.Contains(sessions[0].Records, r => r.TestResultId == read.TestResultId);
            Assert.DoesNotContain(sessions[1].Records, r => r.TestResultId == read.TestResultId);
            Assert.Single(_repo.GetTestHistory(_device.DeviceId, id, H));
        }

        [Fact]
        public void A_custom_test_is_part_of_the_sealed_inspection_and_of_what_ITMS_receives()
        {
            string id = CustomTests.IdFor("Hinge cover");
            foreach (string t in Required) Rec(H, t, "PASS");
            Rec(H, id, "FAIL", "Left hinge cover is cracked");
            var saved = SaveHardware("Riyad");

            var hw = InspectionSealer.HardwareSession(History(), saved, "2.14.0", Required).Value;
            var row = hw.Results.Single(r => r.TestId == id);
            Assert.False(row.Required);                                                              // never mandatory: it cannot make an inspection incomplete

            var detection = new DetectionResult
            {
                Brand = "Lenovo", Model = "ThinkPad T14 Gen 2", ModelNumber = "20W0",
                System = new SystemDetails { RawManufacturer = "LENOVO", SerialNumber = "SERIALEX01", SystemUuid = "6A3F2C10-1B2D-11B2-A85C-D5A1A3B0C9E1", ComputerName = "DESKTOP-1" },
            };
            var op = InspectionSealer.Attribution(new SealerOperator { EmployeeId = "riyad", Name = "Riyad", ListedDepartments = new[] { H } }, H);
            var sealedRecord = SealedInspection.Seal(InspectionSealer.Build(hw.Inspection, hw.Results, detection, null, op, null, null, InspectionMode.Hardware, "2.14.0", 480));
            var test = sealedRecord.Document.Tests.Single(t => t.TestId == id);
            Assert.Equal("Hinge cover", test.Name);
            Assert.Equal(TestStatus.Fail, test.Status);
            Assert.Equal("Left hinge cover is cracked", test.Comment);
            Assert.False(test.Mandatory);
            Assert.Equal(InspectionOutcome.Failed, sealedRecord.Document.Outcome);                   // a failed test fails the inspection, custom or not
            // The sealed record opens again unchanged: the test added on the laptop is part of what the seal covers.
            var opened = SealedInspection.Open(sealedRecord.ToEnvelopeJson());
            Assert.Equal(sealedRecord.Sha256, opened.Sha256);
            Assert.Contains(opened.Document.Tests, t => t.TestId == id && t.Status == TestStatus.Fail);

            var payload = ItmsPayloadBuilder.Build(sealedRecord);
            var sent = ((List<object>)payload["tests"]).Cast<Dictionary<string, object>>().Single(t => (string)t["test_id"] == id);
            Assert.Equal("Hinge cover", sent["name"]);
            Assert.Equal("FAIL", sent["status"]);
        }

        [Fact]
        public void A_failed_custom_test_is_shown_to_QC_but_is_never_a_missing_requirement()
        {
            foreach (string t in _req.Required(H)) Rec(H, t, "PASS");
            Rec(H, CustomTests.IdFor("Hinge cover"), "FAIL", "cracked");
            var gate = LaptopLifecycle.Evaluate(History(), _req).Gate.Hardware;
            Assert.Empty(gate.Missing);
            Assert.Contains(gate.Failed, f => f.TestId == "Custom:Hinge cover");
        }

        // ---------------------------------------------------------------- who tested (Add Tester)

        [Fact]
        public void The_tester_named_on_a_result_wins_over_whoever_saves_the_inspection()
        {
            var keyboard = RecBy("Riyad", H, "Keyboard", "PASS");
            var usb = RecBy("John", H, "Usb", "PASS");                            // a second tester, without saving in between
            var display = Rec(H, "Display", "PASS");                              // nobody was set: attributed as before 2.14
            Assert.Equal("Riyad", TesterAttribution.For(keyboard, History()).Name);
            Assert.Equal("John", TesterAttribution.For(usb, History()).Name);
            Assert.False(TesterAttribution.For(display, History()).Known);

            SaveHardware("Chen");
            var h = History();
            Assert.Equal("Riyad", TesterAttribution.For(keyboard, h).Name);
            Assert.Equal("John", TesterAttribution.For(usb, h).Name);
            Assert.Equal("Chen", TesterAttribution.For(display, h).Name);
            Assert.False(TesterAttribution.For(display, h).OwnRecord);
            Assert.NotNull(TesterAttribution.For(display, h).SavedAt);

            var testers = InspectionTesters.Of(InspectionSessions.Latest(h, _req).Records, h, out int unnamed);
            Assert.Equal(new[] { "Riyad", "John", "Chen" }, testers.Select(t => t.Name));
            Assert.All(testers, t => Assert.Equal(1, t.Results));
            Assert.Equal(0, unnamed);
            Assert.Equal("Riyad (Hardware, 1 result)", testers[0].Label);
        }

        [Fact]
        public void Only_results_are_marked_with_the_tester_and_a_record_that_names_its_employee_is_left_alone()
        {
            Assert.Equal("performed_by=Riyad|BBE-1|Hardware", InspectionSessions.StampTester(null, "Keyboard", "Riyad", "BBE-1", H));
            Assert.Equal("keys=84\nperformed_by=Riyad|BBE-1|Hardware", InspectionSessions.StampTester("keys=84", CustomTests.IdFor("Hinge"), "Riyad", "BBE-1", H));
            Assert.Null(InspectionSessions.StampTester(null, "Keyboard", "  ", "BBE-1", H));                       // nobody is set
            foreach (string id in new[] { LifecycleEvents.TestSelection, LifecycleEvents.HardwareInspectionSaved, LifecycleEvents.QcDecision, LifecycleEvents.Transfer,
                                          LifecycleEvents.SalesChannel, LifecycleEvents.DeviceSnapshot, InspectionSessions.NewInspection })
                Assert.Equal("x", InspectionSessions.StampTester("x", id, "Riyad", "BBE-1", H));
            string closing = InspectionSessions.WithEmployee("saved", "Chen", "BBE-2", H);
            Assert.Equal(closing, InspectionSessions.StampTester(closing, "Keyboard", "Riyad", "BBE-1", H));
        }

        [Fact]
        public void The_selected_tests_show_what_is_done_and_what_remains_with_tester_and_time()
        {
            string custom = CustomTests.IdFor("Hinge cover");
            var s = Save(Current().With(new[] { "Camera", custom }));
            RecBy("Riyad", H, "Keyboard", "PASS");
            RecBy("Riyad", H, "Display", "FAIL", "Dead pixel");
            RecBy("John", H, "Display", "WARNING", "One dead pixel, accepted");   // the latest result of a test is the one shown
            RecBy("John", H, custom, "PASS");
            Rec(S, "Camera", "PASS");                                             // another department's result is not this department's

            var view = SelectedTests.Build(s.Shown(Required, Optional), Required, H, InspectionSessions.Latest(History(), _req).Records, History(),
                id => CustomTests.IsCustom(id) ? CustomTests.Title(id) : QcGate.Label(id));
            Assert.Equal(Required.Length + 2, view.Selected);
            Assert.Equal(3, view.Done);
            Assert.Equal(view.Selected - 3, view.Remaining);
            Assert.Equal(2, view.Passed);
            Assert.Equal(0, view.Failed);
            Assert.Equal((Required.Length + 2) + " selected, 3 done, " + (Required.Length - 1) + " remaining", view.CountsText);

            var display = view.Rows.Single(r => r.TestId == "Display");
            Assert.True(display.Required);
            Assert.Equal("Warning", display.StateWord);
            Assert.Equal("Warn", display.Tone);
            Assert.Equal("John", display.Tester.Name);
            Assert.Equal(_now.AddMinutes(-2), display.At);
            var camera = view.Rows.Single(r => r.TestId == "Camera");
            Assert.False(camera.Done);
            Assert.Equal("Pending", camera.StateWord);
            Assert.Null(camera.Tester);
            Assert.Null(camera.At);
            Assert.Equal("Hinge cover", view.Rows.Single(r => r.TestId == custom).Name);
            Assert.False(view.Rows.Single(r => r.TestId == custom).Required);
        }

        // ---------------------------------------------------------------- nothing that exists is changed

        [Fact]
        public void Adding_tests_removing_them_and_adding_testers_leaves_every_earlier_record_as_it_was()
        {
            foreach (string t in Required.Take(3)) Rec(H, t, "PASS", "first pass");
            RecBy("Riyad", H, "Camera", "FAIL", "No picture");
            string journal = Path.Combine(_dir, EncryptedJournal.FileName);
            byte[] fileBefore = File.ReadAllBytes(journal);
            var before = Stored();

            // Everything the toolbar can do, in one inspection.
            var s = Save(Current().With(new[] { "Camera", "Usb" }));
            s = Save(s.With(new[] { CustomTests.IdFor("Hinge cover") }));
            RecBy("John", H, CustomTests.IdFor("Hinge cover"), "PASS");
            s = Save(s.Without("Camera", Required, Optional));                    // the test that already has a result is taken out
            s = Save(s.WithMode(TestMode.AllTests));
            RecBy("Chen", H, "Usb", "PASS");
            SaveHardware("Chen");

            var after = Stored();
            AssertUnchanged(before, after);
            Assert.Equal(before.Count + 7, after.Count);
            // The stored file itself only grew: what was written before is the same, byte for byte.
            byte[] fileAfter = File.ReadAllBytes(journal);
            Assert.True(fileAfter.Length > fileBefore.Length);
            Assert.Equal(fileBefore, fileAfter.Take(fileBefore.Length).ToArray());

            // The result of the removed test is still there, still Riyad's, and still in the saved inspection.
            var camera = History().Single(r => r.TestId == "Camera");
            Assert.Equal("FAIL", camera.Status);
            Assert.Equal("Riyad", TesterAttribution.For(camera, History()).Name);
            Assert.Single(_repo.GetTestHistory(_device.DeviceId, "Camera", H));
            var hw = InspectionSealer.HardwareSession(History(), History().Last(), "2.14.0", Required).Value;
            Assert.Contains(hw.Results, r => r.TestId == "Camera" && r.Status == "FAIL");
        }

        [Fact]
        public void Records_made_before_Add_Tester_existed_are_attributed_exactly_as_before()
        {
            var keyboard = Rec(H, "Keyboard", "PASS");
            var usb = Rec(H, "Usb", "FAIL");
            SaveHardware("Riyad");
            var usbAgain = Rec(H, "Usb", "PASS");
            SaveHardware("John");
            var h = History();
            Assert.Equal("Riyad", TesterAttribution.For(keyboard, h).Name);
            Assert.Equal("Riyad", TesterAttribution.For(usb, h).Name);
            Assert.Equal("John", TesterAttribution.For(usbAgain, h).Name);
            Assert.All(new[] { keyboard, usb, usbAgain }, r => Assert.False(TesterAttribution.For(r, h).OwnRecord));
            Assert.Equal(new[] { "Riyad", "John" }, InspectionTesters.Of(h, h, out int unnamed).Select(t => t.Name));
            Assert.Equal(0, unnamed);
        }
    }
}
