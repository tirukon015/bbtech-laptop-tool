using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.15: every test attempt is sent to the Inspection Hub (<c>bbtech-test-events/1</c>). The wire examples are the
    /// files in <c>tests/fixtures/test-events</c>; the Hub's tests read the same files, so the two sides cannot drift.
    /// Set BBTECH_WRITE_FIXTURES=1 to write the files again from the builder (then review the difference).
    /// </summary>
    public sealed class TestEventTests : IDisposable
    {
        private const string H = Departments.Hardware, Q = Departments.Qc;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-test-events-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 21, 1, 0, 0, DateTimeKind.Utc);

        public TestEventTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        // ------------------------------------------------------------------ made-up journal rows with fixed ids

        private static readonly DetectionResult Detection = new DetectionResult
        {
            Brand = "Lenovo", Model = "ThinkPad T14 Gen 2", ModelNumber = "20W0",
            System = new SystemDetails { RawManufacturer = "LENOVO", SerialNumber = "SERIALEX01", SystemUuid = "6A3F2C10-1B2D-11B2-A85C-D5A1A3B0C9E1", BoardSerial = "L1HF0001", ComputerName = "DESKTOP-1" },
        };

        private static TestEventContext Context(string origin = TestEventOrigin.Live, bool withDefinitions = true) => new TestEventContext
        {
            Laptop = InspectionSealer.LaptopFrom(Detection), ToolVersion = "2.15.0", UsbRegistrationId = "BBT-USB-0007", WorkstationId = "a1b2c3d4e5f60718",
            Origin = origin, UtcOffsetMinutes = _ => 480,
            Definitions = withDefinitions ? TestDefinitionSet.BuiltIn() : null,
            DepartmentCode = withDefinitions ? (Func<string, string>)(name => name == H ? "HARDWARE" : name == Q ? "QC" : null) : null,
        };

        private static string Id(int n) => "00000000-0000-4000-8000-" + n.ToString("D12");

        private static TestResultRecord Row(int n, string testId, string name, string status, string dept, int minute, string comment = "", string details = null,
                                            string opName = "Hardware bench 1", string opId = "dept:Hardware", int? startedSecondsBefore = null, string inspection = "insp-local-1")
        {
            var done = new DateTime(2026, 12, 21, 1, 0, 0, DateTimeKind.Utc).AddMinutes(minute);
            bool finished = status != "TESTING" && status != "NOT TESTED";
            return new TestResultRecord
            {
                TestResultId = Guid.Parse(Id(n)).ToString("N"), InspectionId = inspection, TestId = testId, TestName = name, Status = status, Required = true, Comment = comment, Details = details,
                StartedAt = startedSecondsBefore == null ? done : done.AddSeconds(-startedSecondsBefore.Value), CompletedAt = finished ? done : (DateTime?)null,
                OperatorName = opName, OperatorId = opId, Department = dept, DeviceId = "bbt-sample",
            };
        }

        private static string By(string name, string dept = H) => InspectionSessions.WithEmployee(null, name, "BBE-" + name.ToUpperInvariant(), dept);

        private static string FixtureDir
        {
            get
            {
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                while (d != null && !Directory.Exists(Path.Combine(d.FullName, "tests", "fixtures"))) d = d.Parent;
                Assert.NotNull(d);
                return Path.Combine(d.FullName, "tests", "fixtures", "test-events");
            }
        }

        private static string ReadFixture(string name) => File.ReadAllText(Path.Combine(FixtureDir, name), Encoding.UTF8);

        /// <summary>The builder's output is exactly the example file (compared as canonical JSON, so layout does not matter).</summary>
        private static List<TestEvent> AssertFixture(string name, List<TestEvent> events)
        {
            string built = TestEventBuilder.RequestJson(events);
            string path = Path.Combine(FixtureDir, name);
            if (Environment.GetEnvironmentVariable("BBTECH_WRITE_FIXTURES") == "1") { Directory.CreateDirectory(FixtureDir); File.WriteAllText(path, built, new UTF8Encoding(false)); }
            Assert.True(File.Exists(path), "Missing example file " + path);
            Assert.Equal(CanonicalJson.Write(LenientJson.ParseObject(File.ReadAllText(path, Encoding.UTF8))), built);
            foreach (var e in events) Assert.Equal(TestEventBuilder.ContentSha256(e.Map), e.ContentSha256);
            return events;
        }

        private static Dictionary<string, object> Tester(TestEvent e) => (Dictionary<string, object>)e.Map["tester"];

        // ------------------------------------------------------------------ the builder, field by field

        [Fact]
        public void ANormalAttempt_CarriesEveryFieldOfTheRow_AndWhatIsKnownAtThatMoment()
        {
            var rows = new[] { Row(1, "Touchpad", "Touchpad", "PASS", H, 5, "Two-finger scroll and both buttons work", startedSecondsBefore: 95) };
            var e = AssertFixture("normal-attempt.json", TestEventBuilder.Build(rows, Context())).Single();
            var m = e.Map;
            Assert.Equal(Id(1), m["event_id"]);
            Assert.Equal(false, m["deleted"]); Assert.Null(m["deletes_event_id"]);
            var laptop = (Dictionary<string, object>)m["laptop"];
            var identity = InspectionSealer.LaptopFrom(Detection).Identity;
            Assert.Equal(identity.Key, laptop["identity_key"]); Assert.Equal(identity.Method, laptop["identity_method"]);          // the identity a sealed inspection uses
            Assert.Equal("SERIALEX01", laptop["serial_number"]); Assert.Equal("6A3F2C10-1B2D-11B2-A85C-D5A1A3B0C9E1", laptop["system_uuid"]);
            Assert.Equal("L1HF0001", laptop["board_serial"]); Assert.Equal("LENOVO", laptop["manufacturer"]); Assert.Equal("ThinkPad T14 Gen 2", laptop["model"]);
            Assert.Equal("insp-local-1", m["local_inspection_id"]); Assert.Null(m["sealed_inspection_id"]);
            Assert.Equal("first-" + rows[0].TestResultId, m["session_id"]); Assert.Equal(1L, m["session_number"]);
            Assert.Equal("Touchpad", m["test_id"]); Assert.Equal("Touchpad", m["test_name"]);
            Assert.Equal("TEST", m["kind"]); Assert.Equal("HARDWARE", m["category"]);
            Assert.Equal("Hardware", m["department"]); Assert.Equal("HARDWARE", m["department_code"]);
            Assert.Equal("PASS", m["status"]);
            Assert.Equal(true, m["required"]); Assert.Equal(false, m["skip_allowed"]);                                               // from the definitions in force when it was recorded
            Assert.Equal(1L, m["definition_version"]); Assert.Equal(TestDefinitionSet.BuiltIn().Sha256, m["definitions_sha256"]);
            Assert.Equal(TestDefinitionSet.BuiltIn().Version.ToString(), m["definitions_version"]);
            Assert.Equal("Two-finger scroll and both buttons work", m["comment"]); Assert.Null(m["details"]);
            Assert.Equal("SESSION_OPERATOR", m["tester_source"]);
            Assert.Equal("dept:Hardware", Tester(e)["employee_id"]); Assert.Equal("Hardware bench 1", Tester(e)["name"]); Assert.Null(Tester(e)["employee_ref"]);
            Assert.Equal("2026-12-21T01:03:25Z", m["started_at"]); Assert.Equal("2026-12-21T01:05:00Z", m["completed_at"]);
            Assert.Equal(480L, m["utc_offset_minutes"]); Assert.Equal(1L, m["sequence"]);
            Assert.Equal("2.15.0", m["tool_version"]); Assert.Equal("BBT-USB-0007", m["usb_registration_id"]); Assert.Equal("a1b2c3d4e5f60718", m["workstation_id"]);
            Assert.Equal("LIVE", m["origin"]);
        }

        [Fact]
        public void ARepeatedTest_IsThreeEvents_EachWithItsOwnResultTesterAndTime()
        {
            var rows = new[]
            {
                Row(11, "Keyboard", "Keyboard", "PASS", H, 10, "", By("Riyad")),
                Row(12, "Keyboard", "Keyboard", "FAIL", H, 40, "Key F5 does not register", By("Salma")),
                Row(13, "Keyboard", "Keyboard", "PASS", H, 95, "Keyboard replaced, every key registers", By("Tanvir")),
            };
            var events = AssertFixture("repeated-three-attempts.json", TestEventBuilder.Build(rows, Context()));
            Assert.Equal(new[] { "PASS", "FAIL", "PASS" }, events.Select(e => (string)e.Map["status"]));                           // nothing is merged, nothing is upgraded
            Assert.Equal(new[] { "Riyad", "Salma", "Tanvir" }, events.Select(e => (string)Tester(e)["name"]));
            Assert.Equal(new[] { "BBE-RIYAD", "BBE-SALMA", "BBE-TANVIR" }, events.Select(e => (string)Tester(e)["employee_ref"]));
            Assert.All(events, e => Assert.Equal("PER_TEST", e.Map["tester_source"]));
            Assert.All(events, e => Assert.Equal("Hardware bench 1", ((Dictionary<string, object>)e.Map["operator"])["name"]));    // who was signed in is kept beside the tester
            Assert.Equal(new[] { 1L, 2L, 3L }, events.Select(e => e.Sequence));
            Assert.Equal(3, events.Select(e => e.EventId).Distinct().Count());
            Assert.All(events, e => Assert.Null(e.Map["started_at"]));                                                              // saved in one step: no start was measured
        }

        [Fact]
        public void ARepairRow_IsSentAsARepair_OfTheTestItRepairs()
        {
            var rows = new[]
            {
                Row(21, "Keyboard", "Keyboard", "FAIL", H, 10, "Key F5 does not register"),
                Row(22, LifecycleEvents.RepairPrefix + "Keyboard", "Keyboard", "PASS", H, 60, "Keyboard replaced", "Previous failure: Key F5 does not register"),
            };
            var e = AssertFixture("repair-row.json", TestEventBuilder.Build(rows, Context(), new[] { rows[1].TestResultId })).Single();
            Assert.Equal("REPAIR", e.Map["kind"]); Assert.Equal("HARDWARE", e.Map["category"]); Assert.Equal("Repair:Keyboard", e.Map["test_id"]);
            Assert.Equal(2L, e.Sequence);                                                                                           // its place in the journal, although only this row was asked for
            Assert.Equal("Previous failure: Key F5 does not register", e.Map["details"]);
        }

        [Fact]
        public void ASelectionRow_IsSentWithTheSelectedTestList()
        {
            var selection = new TestSelection(H, TestMode.Required, new[] { "Camera", "Microphone" });
            var rows = new[] { Row(31, LifecycleEvents.TestSelection, TestSelections.RecordName, "PASS", H, 2, selection.Summary(), selection.ToDetails()) };
            var e = AssertFixture("selection-row.json", TestEventBuilder.Build(rows, Context())).Single();
            Assert.Equal("SELECTION", e.Map["kind"]); Assert.Equal("OTHER", e.Map["category"]);
            Assert.Equal(selection.ToDetails(), e.Map["details"]);                                                                  // the list itself, as the journal holds it
            Assert.Null(e.Map["required"]); Assert.Null(e.Map["definition_version"]);                                               // not a test: there is no definition to quote
        }

        [Fact]
        public void ASkippedTest_StaysSkipped()
        {
            var rows = new[] { Row(41, "Camera", "Camera", "SKIPPED", H, 12, "No camera fitted on this model") };
            var e = AssertFixture("skipped-test.json", TestEventBuilder.Build(rows, Context())).Single();
            Assert.Equal("SKIPPED", e.Map["status"]);
            Assert.Equal(false, e.Map["required"]);
        }

        [Fact]
        public void ADeletedRow_IsSentAsTheAttempt_AndADeletionEventThatNamesIt()
        {
            var row = Row(51, "Speaker", "Speaker", "FAIL", H, 20, "Recorded on the wrong laptop");
            row.Deleted = true;
            var events = AssertFixture("deleted-row.json", TestEventBuilder.Build(new[] { row }, Context()));
            Assert.Equal(2, events.Count);
            Assert.False(events[0].Deleted); Assert.Equal(Id(51), events[0].EventId);                                               // the attempt as it was recorded is never rewritten
            Assert.True(events[1].Deleted); Assert.Equal(Id(51), events[1].Map["deletes_event_id"]);
            Assert.Equal(TestEventBuilder.DeletionEventId(row.TestResultId), events[1].EventId);
            Assert.NotEqual(events[0].EventId, events[1].EventId);
            Assert.NotEqual(events[0].ContentSha256, events[1].ContentSha256);
            Assert.Equal("FAIL", events[1].Map["status"]);
        }

        [Fact]
        public void ABackfilledRow_SaysSo_AndLeavesUnknownThingsNull()
        {
            var rows = new[]
            {
                Row(61, "Battery", "Battery", "WARNING", H, 3, "Wear 31%", inspection: null),
                Row(62, "Display", "Display", "PASS", H, 4, inspection: null),
            };
            var context = Context(TestEventOrigin.Journal, withDefinitions: false);
            context.OriginOf = r => r.TestResultId == rows[1].TestResultId ? TestEventOrigin.Carrier : TestEventOrigin.Journal;
            var events = AssertFixture("backfilled-row.json", TestEventBuilder.Build(rows, context));
            Assert.Equal(new[] { "BACKFILL_JOURNAL", "BACKFILL_CARRIER" }, events.Select(e => (string)e.Map["origin"]));
            foreach (var e in events)
                foreach (string unknown in new[] { "required", "skip_allowed", "definition_version", "definitions_version", "definitions_sha256", "department_code", "started_at", "local_inspection_id", "sealed_inspection_id", "deletes_event_id" })
                    Assert.Null(e.Map[unknown]);
            Assert.Equal("WARNING", events[0].Map["status"]);
            Assert.Null(events[1].Map["comment"]);                                                                                  // an empty comment is no comment
        }

        [Fact]
        public void Statuses_AreSentAsRecorded_NeverUpgraded()
        {
            var expected = new Dictionary<string, string>
            {
                ["PASS"] = "PASS", ["FAIL"] = "FAIL", ["WARNING"] = "WARNING", ["SKIPPED"] = "SKIPPED", ["NOT TESTED"] = "NOT_TESTED", ["COULD NOT CHECK"] = "COULD_NOT_CHECK", ["TESTING"] = "TESTING",
            };
            Assert.Equal(QcRepository.ResultStatuses.OrderBy(s => s), expected.Keys.OrderBy(s => s));                               // every status the journal can hold
            int n = 70;
            foreach (var kv in expected)
            {
                var e = TestEventBuilder.Build(new[] { Row(n++, "Usb", "USB ports", kv.Key, H, 1) }, Context()).Single();
                Assert.Equal(kv.Value, e.Map["status"]);
            }
            // A test that was started and never finished has no completion time; its start is real.
            var unfinished = TestEventBuilder.Build(new[] { Row(80, LifecycleEvents.WindowsInstall, "Windows Installation", "TESTING", Departments.Software, 7) }, Context()).Single();
            Assert.Null(unfinished.Map["completed_at"]);
            Assert.Equal("2026-12-21T01:07:00Z", unfinished.Map["started_at"]);
        }

        [Fact]
        public void Kinds_And_Categories_ComeFromTheJournalsOwnIdClasses()
        {
            (string Id, string Kind, string Category)[] table =
            {
                ("Keyboard", "TEST", "HARDWARE"), ("SoftwareWindowsActivation", "TEST", "SOFTWARE"), (LifecycleEvents.WindowsInstall, "TEST", "SOFTWARE"),
                ("QcAccessories", "TEST", "QC"), ("DeliveryCharger", "TEST", "DELIVERY"), (CustomTests.IdFor("Hinge cover"), "TEST", "CUSTOM"),
                ("Repair:SoftwareAudio", "REPAIR", "SOFTWARE"),
                (LifecycleEvents.QcDecision, "QC_DECISION", "OTHER"), (LifecycleEvents.DeliveryDecision, "QC_DECISION", "OTHER"), (LifecycleEvents.QcReturn, "QC_DECISION", "OTHER"),
                (LifecycleEvents.TestSelection, "SELECTION", "OTHER"),
                (LifecycleEvents.HardwareHandover, "LIFECYCLE", "OTHER"), (LifecycleEvents.Transfer, "LIFECYCLE", "OTHER"), (LifecycleEvents.HardwareInspectionSaved, "LIFECYCLE", "OTHER"),
                (InspectionSessions.NewInspection, "LIFECYCLE", "OTHER"), (InspectionSessions.SoftwareInspectionSaved, "LIFECYCLE", "OTHER"),
                (LifecycleEvents.DeviceSnapshot, "EVIDENCE", "OTHER"), (LifecycleEvents.HardwareChanged, "EVIDENCE", "OTHER"), (LifecycleEvents.IssueReport, "EVIDENCE", "OTHER"), (LifecycleEvents.SalesChannel, "EVIDENCE", "OTHER"),
            };
            foreach (var t in table)
            {
                Assert.Equal(t.Kind, TestEventKind.Of(t.Id));
                Assert.Equal(t.Category, TestEventCategory.Of(t.Id));
            }
        }

        [Fact]
        public void TheRowThatClosesAnInspection_NamesTheSealedInspection_AndNewInspectionsAreNumbered()
        {
            var rows = new[]
            {
                Row(91, "Keyboard", "Keyboard", "PASS", H, 1),
                Row(92, LifecycleEvents.HardwareInspectionSaved, "Hardware inspection saved", "PASS", H, 2, "", By("Riyad")),
                Row(93, InspectionSessions.NewInspection, "New inspection started", "PASS", Q, 30, "Returned by customer", InspectionSessions.MarkerDetails(Id(900), "")),
                Row(94, "Keyboard", "Keyboard", "FAIL", H, 31),
            };
            var events = TestEventBuilder.Build(rows, Context());
            Assert.Null(events[0].Map["sealed_inspection_id"]);
            Assert.Equal(Id(92), events[1].Map["sealed_inspection_id"]);                                                            // the sealed record has the closing row's id
            Assert.Equal("PER_TEST", events[1].Map["tester_source"]); Assert.Equal("Riyad", Tester(events[1])["name"]);
            Assert.Equal(new long?[] { 1, 1, 2, 2 }, events.Select(e => (long?)e.Map["session_number"]));
            Assert.Equal(Id(900), events[3].Map["session_id"]);
        }

        [Fact]
        public void EventIds_AreTheRowIds_AndStable()
        {
            string n = Guid.NewGuid().ToString("N");
            Assert.Equal(Guid.Parse(n).ToString("D"), TestEventBuilder.EventId(n));
            Assert.Equal(TestEventBuilder.EventId(n), TestEventBuilder.EventId(Guid.Parse(n).ToString("D").ToUpperInvariant()));
            Assert.True(Guid.TryParse(TestEventBuilder.EventId("legacy-row-17"), out _));
            Assert.Equal(TestEventBuilder.EventId("legacy-row-17"), TestEventBuilder.EventId("legacy-row-17"));
            Assert.NotEqual(TestEventBuilder.EventId("legacy-row-17"), TestEventBuilder.EventId("legacy-row-18"));
            Assert.True(Guid.TryParse(TestEventBuilder.DeletionEventId(n), out _));
            Assert.Equal(TestEventBuilder.DeletionEventId(n), TestEventBuilder.DeletionEventId(Guid.Parse(n).ToString("D")));
        }

        [Fact]
        public void TheContentHash_IsTheSameFromAnyUsbAndOrigin_AndChangesWithTheAttempt()
        {
            var row = Row(101, "Keyboard", "Keyboard", "FAIL", H, 10, "Key F5", By("Salma"));
            var live = TestEventBuilder.Build(new[] { row }, Context()).Single();
            var other = Context(TestEventOrigin.Carrier, withDefinitions: false);
            other.UsbRegistrationId = "usb-other"; other.WorkstationId = "ffff"; other.ToolVersion = "2.16.0"; other.UtcOffsetMinutes = _ => 0;
            var later = TestEventBuilder.Build(new[] { Row(100, "Display", "Display", "PASS", H, 1), row }, other).Last();
            Assert.NotEqual(live.Map["sequence"], later.Map["sequence"]);
            Assert.Equal(live.ContentSha256, later.ContentSha256);
            var changed = Row(101, "Keyboard", "Keyboard", "PASS", H, 10, "Key F5", By("Salma"));
            Assert.NotEqual(live.ContentSha256, TestEventBuilder.Build(new[] { changed }, Context()).Single().ContentSha256);
        }

        [Fact]
        public void Building_ChangesNoRow()
        {
            var rows = new[] { Row(111, "Keyboard", "Keyboard", "FAIL", H, 10, "x", By("Salma")), Row(112, "Camera", "Camera", "SKIPPED", H, 11) };
            rows[1].Deleted = true;
            string before = string.Join("|", rows.Select(r => Encoding.UTF8.GetString(Json.ToBytes(r))));
            TestEventBuilder.Build(rows, Context());
            Assert.Equal(before, string.Join("|", rows.Select(r => Encoding.UTF8.GetString(Json.ToBytes(r)))));
        }

        // ------------------------------------------------------------------ the journal: start time, backfill, deletion

        private (QcRepository Repo, DeviceRecord Device) OpenRepo(string name)
        {
            string folder = Path.Combine(_dir, name);
            Directory.CreateDirectory(folder);
            var open = QcRepository.Open(folder, new FakeMachine(5), QcStoreTests.LaptopA, () => _now);
            Assert.True(open.Ok, open.Message);
            var device = open.Repository.FindDevice(QcStoreTests.LaptopA).Device ?? open.Repository.RegisterDevice(QcStoreTests.LaptopA, new DeviceSpecs());
            return (open.Repository, device);
        }

        private TestResultRecord Rec(QcRepository repo, DeviceRecord d, string testId, string status, string comment = null, string details = null, DateTime? startedAt = null)
        {
            _now = _now.AddMinutes(1);
            return repo.RecordTest(d.DeviceId, testId, QcGate.Label(testId), status, "Hardware bench 1", H, comment, details, operatorId: "dept:Hardware", startedAt: startedAt);
        }

        [Fact]
        public void AStartTime_IsSentOnlyWhenItWasReallyMeasured()
        {
            var (repo, d) = OpenRepo("laptop");
            var plain = Rec(repo, d, "Keyboard", "PASS");
            var measured = Rec(repo, d, "Touchpad", "PASS", startedAt: _now.AddSeconds(-30));     // _now is moved one minute on by Rec, so this is 90 seconds before the end
            var impossible = Rec(repo, d, "Display", "PASS", startedAt: _now.AddHours(3));        // a start after the end is not believed
            var unfinished = Rec(repo, d, LifecycleEvents.WindowsInstall, "TESTING", startedAt: _now.AddHours(-2));
            Assert.Equal(plain.CompletedAt, plain.StartedAt);
            Assert.True(measured.StartedAt < measured.CompletedAt);
            Assert.Equal(impossible.CompletedAt, impossible.StartedAt);
            Assert.Null(unfinished.CompletedAt);

            var events = TestEventBuilder.Build(repo.GetDeviceRows(d.DeviceId), Context()).ToDictionary(e => (string)e.Map["test_id"]);
            Assert.Null(events["Keyboard"].Map["started_at"]);
            Assert.Equal("2026-12-21T01:00:30Z", events["Touchpad"].Map["started_at"]); Assert.Equal("2026-12-21T01:02:00Z", events["Touchpad"].Map["completed_at"]);
            Assert.Null(events["Display"].Map["started_at"]);
            // The result and its place in the history are decided exactly as before: by the completion time.
            Assert.Equal(new[] { "Keyboard", "Touchpad", "Display", LifecycleEvents.WindowsInstall }, repo.GetDeviceHistory(d.DeviceId).Select(r => r.TestId));
        }

        [Fact]
        public void Backfill_IsIdempotent_AlsoAfterTheHistoryCameBackFromTheUsb()
        {
            var (repo, d) = OpenRepo("laptop");
            Rec(repo, d, "Keyboard", "PASS", details: By("Riyad"));
            Rec(repo, d, "Keyboard", "FAIL", "Key F5", By("Salma"));
            var wrong = Rec(repo, d, "Camera", "FAIL");
            Assert.True(repo.DeleteTestResult(wrong.TestResultId));
            var rows = repo.GetDeviceRows(d.DeviceId);
            Assert.Equal(3, rows.Count); Assert.True(rows[2].Deleted);                                                             // the deleted row is still there to be sent

            var box = new TestEventOutbox(_dir, () => _now);
            var first = TestEventBuilder.Build(rows, Context(TestEventOrigin.Journal, false));
            Assert.Equal(4, first.Count);                                                                                           // three attempts and one deletion
            Assert.Equal(4, box.Enqueue(d.DeviceId, first));
            Assert.Equal(0, box.Enqueue(d.DeviceId, TestEventBuilder.Build(rows, Context(TestEventOrigin.Journal, false))));        // again: nothing new
            box.MarkSent(box.Pending());
            Assert.Equal(0, box.PendingCount);
            Assert.Equal(0, box.Enqueue(d.DeviceId, TestEventBuilder.Build(rows, Context(TestEventOrigin.Journal, false))));        // after sending: nothing new

            // Windows was installed again: the laptop's journal is new and the history comes back from the USB's copy.
            HistoryCarrier.Save(Path.Combine(_dir, "carry"), QcStoreTests.LaptopA, d.DeviceId, repo.GetDeviceHistory(d.DeviceId));
            var (fresh, d2) = OpenRepo("laptop-after-reinstall");
            var carried = HistoryCarrier.Load(Path.Combine(_dir, "carry"), QcStoreTests.LaptopA);
            Assert.Equal(2, fresh.ImportHistory(d2.DeviceId, carried.Records));
            var again = TestEventBuilder.Build(fresh.GetDeviceRows(d2.DeviceId), Context(TestEventOrigin.Carrier, false));
            Assert.Equal(2, again.Count);
            foreach (var e in again)
            {
                var before = first.Single(x => x.EventId == e.EventId);
                Assert.Equal(before.ContentSha256, e.ContentSha256);                                                                // the same event, whatever journal it is read from
                Assert.Equal("BACKFILL_CARRIER", e.Map["origin"]);
            }
            Assert.Equal(0, box.Enqueue(d.DeviceId, again));
        }

        [Fact]
        public void DeletingARow_AddsOnlyTheDeletionEvent()
        {
            var (repo, d) = OpenRepo("laptop");
            var r = Rec(repo, d, "Speaker", "FAIL", "wrong laptop");
            var box = new TestEventOutbox(_dir, () => _now);
            Assert.Equal(1, box.Enqueue(d.DeviceId, TestEventBuilder.Build(repo.GetDeviceRows(d.DeviceId), Context(), new[] { r.TestResultId })));
            box.MarkSent(box.Pending());
            Assert.True(repo.DeleteTestResult(r.TestResultId));
            Assert.Equal(1, box.Enqueue(d.DeviceId, TestEventBuilder.Build(repo.GetDeviceRows(d.DeviceId), Context(), new[] { r.TestResultId })));
            var waiting = box.Pending().Single();
            Assert.True(waiting.Event.Deleted);
            Assert.Equal(TestEventBuilder.EventId(r.TestResultId), waiting.Event.Map["deletes_event_id"]);
        }

        // ------------------------------------------------------------------ the queue and the upload

        private sealed class Hub : HttpMessageHandler
        {
            public readonly List<Dictionary<string, object>> Requests = new List<Dictionary<string, object>>();
            public readonly List<string> Paths = new List<string>();
            public Func<Dictionary<string, object>, (HttpStatusCode Status, string Body)> Answer = _ => (HttpStatusCode.OK, null);
            public static List<string> Ids(Dictionary<string, object> request) => ((List<object>)request["events"]).Cast<Dictionary<string, object>>().Select(e => (string)e["event_id"]).ToList();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var body = LenientJson.ParseObject(await request.Content.ReadAsStringAsync().ConfigureAwait(false));
                Requests.Add(body); Paths.Add(request.Method + " " + request.RequestUri.AbsolutePath);
                Assert.True(request.Headers.Contains(PlatformSyncClient.ApiKeyHeader));                                             // the same sign-in as every other upload of the USB
                var a = Answer(body);
                string text = a.Body ?? "{\"accepted\":" + Ids(body).Count + ",\"already_present\":0,\"rejected\":[]}";
                return new HttpResponseMessage(a.Status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
            }
        }

        private PlatformSyncClient Client(Hub hub) => new PlatformSyncClient("http://127.0.0.1:9", "test-key", new HttpClient(hub), () => _now);

        private List<TestEvent> Many(int count, int from = 1000) =>
            TestEventBuilder.Build(Enumerable.Range(0, count).Select(i => Row(from + i, "Usb", "USB ports", i % 7 == 0 ? "FAIL" : "PASS", H, i)).ToList(), Context(TestEventOrigin.Journal, false));

        [Fact]
        public async Task Events_AreSentOldestFirst_AtMost200PerRequest_UntilNoneIsLeft()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            var all = Many(450);
            Assert.Equal(450, box.Enqueue("laptop", all.AsEnumerable().Reverse()));                                                 // queued in the wrong order on purpose
            var hub = new Hub();
            var result = new SyncPassResult();
            await Client(hub).UploadTestEventsAsync(new TestEventOutbox(_dir, () => _now), result);                                // a new object: the queue is on the USB, not in memory
            Assert.Equal(new[] { 200, 200, 50 }, hub.Requests.Select(r => Hub.Ids(r).Count));
            Assert.All(hub.Paths, p => Assert.Equal("POST /v2/laptops/test-events", p));
            Assert.All(hub.Requests, r => Assert.Equal("bbtech-test-events/1", r["format"]));
            Assert.Equal(all.Select(e => e.EventId), hub.Requests.SelectMany(Hub.Ids));                                             // oldest first, across requests
            Assert.Equal(450, result.TestEventsSent); Assert.Equal(0, result.TestEventsPending); Assert.Equal(0, result.TestEventsRejected);
            Assert.Null(result.TestEventMessage); Assert.Empty(result.Errors);

            await Client(hub).UploadTestEventsAsync(box, new SyncPassResult());                                                     // nothing waits: no request at all
            Assert.Equal(3, hub.Requests.Count);
        }

        [Fact]
        public async Task AfterAFailure_TheSameEventsAreSentAgain()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            var all = Many(3);
            box.Enqueue("laptop", all);
            var down = new Hub { Answer = _ => throw new HttpRequestException("no route") };
            var r1 = new SyncPassResult();
            await Client(down).UploadTestEventsAsync(box, r1);
            Assert.Equal(0, r1.TestEventsSent); Assert.Equal(3, r1.TestEventsPending);
            Assert.Contains("could not be reached", r1.TestEventMessage);
            Assert.Empty(r1.Errors);                                                                                                // never an error of the sync pass

            var busy = new Hub { Answer = _ => (HttpStatusCode.InternalServerError, "{\"message\":\"oops\"}") };
            var r2 = new SyncPassResult();
            await Client(busy).UploadTestEventsAsync(box, r2);
            Assert.Equal(3, r2.TestEventsPending); Assert.Single(busy.Requests);
            await Client(busy).UploadTestEventsAsync(box, new SyncPassResult());                                                    // straight away again: it waits, no tight loop
            Assert.Single(busy.Requests);

            _now = _now.AddMinutes(11);
            var up = new Hub();
            var r3 = new SyncPassResult();
            await Client(up).UploadTestEventsAsync(box, r3);
            Assert.Equal(all.Select(e => e.EventId), Hub.Ids(up.Requests.Single()));                                                // the same ids, the same content
            Assert.Equal(3, r3.TestEventsSent); Assert.Equal(0, r3.TestEventsPending);
        }

        [Fact]
        public async Task PartialAcceptance_MarksOnlyWhatTheHubHas_AndKeepsAConflictWithItsReason()
        {
            var rows = new[]
            {
                Row(11, "Keyboard", "Keyboard", "PASS", H, 10, "", By("Riyad")),
                Row(12, "Keyboard", "Keyboard", "FAIL", H, 40, "Key F5 does not register", By("Salma")),
                Row(13, "Keyboard", "Keyboard", "PASS", H, 95, "Keyboard replaced, every key registers", By("Tanvir")),
            };
            var events = TestEventBuilder.Build(rows, Context());
            var box = new TestEventOutbox(_dir, () => _now);
            box.Enqueue("laptop", events);
            // The Hub's answer to the request in repeated-three-attempts.json: one new, one it had, one with other content.
            var hub = new Hub { Answer = _ => (HttpStatusCode.OK, ReadFixture("response-partial.json")) };
            var result = new SyncPassResult();
            await Client(hub).UploadTestEventsAsync(box, result);
            Assert.Equal(2, result.TestEventsSent); Assert.Equal(0, result.TestEventsPending); Assert.Equal(1, result.TestEventsRejected);
            var kept = box.Rejected().Single();
            Assert.Equal(Id(13), kept.Event.EventId); Assert.Equal("CONFLICT", kept.Code); Assert.Contains("different content", kept.Reason);
            Assert.Equal(events[2].ContentSha256, kept.Event.ContentSha256);                                                        // the event itself is kept for review
            Assert.Contains("refused: 1", result.TestEventMessage); Assert.Contains("CONFLICT", result.TestEventMessage);
            Assert.Empty(result.Errors);

            // It is not sent again by itself, and not queued again when the laptop is met again.
            Assert.Equal(0, box.Enqueue("laptop", TestEventBuilder.Build(rows, Context(TestEventOrigin.Journal, false))));
            await Client(hub).UploadTestEventsAsync(box, new SyncPassResult());
            Assert.Single(hub.Requests);
        }

        [Fact]
        public async Task AnAnswerThatDoesNotAccountForEveryEvent_MarksNothingAsSent()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            box.Enqueue("laptop", Many(5));
            foreach (string answer in new[] { "{\"accepted\":3,\"already_present\":0,\"rejected\":[]}", "{\"ok\":true}", "{\"accepted\":9,\"already_present\":0,\"rejected\":[]}" })
            {
                var result = new SyncPassResult();
                await Client(new Hub { Answer = _ => (HttpStatusCode.OK, answer) }).UploadTestEventsAsync(box, result);
                Assert.Equal(0, result.TestEventsSent); Assert.Equal(5, result.TestEventsPending);
                Assert.Contains("did not match", result.TestEventMessage);
                _now = _now.AddMinutes(11);
            }
        }

        [Fact]
        public async Task AHubWithoutTheRoute_IsNotAnError_AndIsAskedAgainLater()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            box.Enqueue("laptop", Many(2));
            foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed })
            {
                var old = new Hub { Answer = _ => (status, "<html>not found</html>") };
                var r1 = new SyncPassResult { Reachable = true };
                await Client(old).UploadTestEventsAsync(box, r1);
                Assert.True(r1.TestEventsUnsupported); Assert.Null(r1.TestEventMessage); Assert.Empty(r1.Errors); Assert.True(r1.Success);   // nothing alarming
                Assert.Equal(2, r1.TestEventsPending); Assert.Equal(0, r1.TestEventsRejected);
                Assert.Single(old.Requests);
                var r2 = new SyncPassResult { Reachable = true };
                await Client(old).UploadTestEventsAsync(box, r2);                                                                    // the next sync: remembered, not asked, nothing slowed down
                Assert.Single(old.Requests); Assert.True(r2.TestEventsUnsupported); Assert.Null(r2.TestEventMessage);
                _now = _now.AddMinutes(61);
            }
            var updated = new Hub();
            var r3 = new SyncPassResult();
            await Client(updated).UploadTestEventsAsync(box, r3);                                                                    // later, the Hub was updated: everything goes
            Assert.Equal(2, r3.TestEventsSent); Assert.False(r3.TestEventsUnsupported); Assert.Equal(0, r3.TestEventsPending);
        }

        [Fact]
        public async Task ARequestTheHubRefusesAsAWhole_IsNarrowedDownToTheEventAtFault()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            var all = Many(6);
            box.Enqueue("laptop", all);
            string poison = all[4].EventId;
            var hub = new Hub { Answer = body => Hub.Ids(body).Contains(poison) ? (HttpStatusCode.BadRequest, "{\"message\":\"details too long\"}") : (HttpStatusCode.OK, (string)null) };
            var result = new SyncPassResult();
            await Client(hub).UploadTestEventsAsync(box, result);
            Assert.Equal(5, result.TestEventsSent); Assert.Equal(0, result.TestEventsPending); Assert.Equal(1, result.TestEventsRejected);
            var kept = box.Rejected().Single();
            Assert.Equal(poison, kept.Event.EventId); Assert.Equal("INVALID", kept.Code); Assert.Contains("details too long", kept.Reason);
            Assert.True(hub.Requests.Count <= 30);
        }

        [Fact]
        public async Task ARefusalAboutTheUsb_KeepsEverything()
        {
            var box = new TestEventOutbox(_dir, () => _now);
            box.Enqueue("laptop", Many(2));
            var result = new SyncPassResult();
            await Client(new Hub { Answer = _ => (HttpStatusCode.Forbidden, "{\"message\":\"USB suspended\"}") }).UploadTestEventsAsync(box, result);
            Assert.Equal(2, result.TestEventsPending); Assert.Equal(0, result.TestEventsRejected);
            Assert.Contains("USB suspended", result.TestEventMessage);
        }

        [Fact]
        public void TheQueue_SurvivesARestart_AndSetsADamagedFileAside()
        {
            var all = Many(3);
            new TestEventOutbox(_dir).Enqueue("laptop", all);
            string pending = Path.Combine(_dir, TestEventOutbox.Folder, "pending");
            File.WriteAllText(Path.Combine(pending, "00000000T000000Z_00000000_broken.json"), "{ not json");
            var box = new TestEventOutbox(_dir);
            Assert.Equal(all.Select(e => e.EventId), box.Pending().Select(p => p.Event.EventId));
            Assert.Equal(3, box.PendingCount);
            Assert.Single(Directory.GetFiles(pending, "*.damaged"));
            Assert.All(box.Pending(), p => Assert.Equal(all.Single(e => e.EventId == p.Event.EventId).ContentSha256, TestEventBuilder.ContentSha256(p.Event.Map)));   // read back unchanged
            Assert.Empty(Directory.GetFiles(Path.Combine(_dir, TestEventOutbox.Folder), "*.tmp", SearchOption.AllDirectories));
        }

        // ------------------------------------------------------------------ nothing else changed

        [Fact]
        public void SealedInspections_AndTheItmsPayload_AreByteForByteTheSame_WithAMeasuredStartTime()
        {
            string[] required = TestCatalog.RequiredTests.Select(t => t.ToString()).ToArray();
            (string Envelope, string Sha, string Itms) Seal(bool measuredStart)
            {
                var rows = new List<TestResultRecord>();
                int n = 200;
                foreach (string t in required) rows.Add(Row(n, t, QcGate.Label(t), t == "Keyboard" ? "FAIL" : "PASS", H, n++ - 190, "note " + t, By("Riyad"), startedSecondsBefore: measuredStart ? 45 : (int?)null));
                rows.Add(Row(n, "Keyboard", "Keyboard", "PASS", H, n++ - 190, "fixed", By("Salma"), startedSecondsBefore: measuredStart ? 30 : (int?)null));
                var saved = Row(n, LifecycleEvents.HardwareInspectionSaved, "Hardware inspection saved", "PASS", H, n - 190, "", By("Riyad"));
                rows.Add(saved);
                // Building the events for the Hub is part of the new work: it must leave the rows as they are.
                TestEventBuilder.Build(rows, Context());
                var hw = InspectionSealer.HardwareSession(rows, saved, "2.15.0", required).Value;
                var op = InspectionSealer.Attribution(new SealerOperator { EmployeeId = "riyad", Name = "Riyad", ListedDepartments = new[] { H } }, H);
                var record = SealedInspection.Seal(InspectionSealer.Build(hw.Inspection, hw.Results, Detection, null, op, null, null, InspectionMode.Hardware, "2.15.0", 480));
                return (record.ToEnvelopeJson(), record.Sha256, CanonicalJson.Write(ItmsPayloadBuilder.Build(record)));
            }
            var before = Seal(false);
            var after = Seal(true);
            Assert.Equal(before.Envelope, after.Envelope);
            Assert.Equal(before.Sha, after.Sha);
            Assert.Equal(before.Itms, after.Itms);
        }
    }
}
