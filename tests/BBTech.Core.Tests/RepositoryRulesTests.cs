using System;
using System.IO;
using System.Linq;
using BBTech.Core.Identity;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Input rules of the laptop's QC repository (invalid calls fail clearly and write nothing).</summary>
    public class RepositoryRulesTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-reporules-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static readonly OperatorSnapshot Op = new OperatorSnapshot { OperatorId = "op-1", Name = "Operator One", Role = "QC" };
        private static readonly DeviceSpecs Specs = new DeviceSpecs { Cpu = "i5", Ram = "16 GB" };

        private QcRepository Open()
        {
            var r = QcRepository.Open(_dir, new FakeMachine(7), QcStoreTests.LaptopA);
            Assert.True(r.Ok, r.Message);
            return r.Repository;
        }

        [Fact]
        public void Updating_an_unknown_device_fails_with_a_clear_message()
        {
            var repo = Open();
            var ex = Assert.Throws<InvalidOperationException>(() => repo.UpdateDevice("missing", QcStoreTests.LaptopA, Specs));
            Assert.Equal("Unknown device.", ex.Message);
            Assert.Throws<InvalidOperationException>(() => repo.UpdateDevice(null, QcStoreTests.LaptopA, Specs));
        }

        [Fact]
        public void Results_with_an_unknown_status_or_missing_test_id_are_rejected_and_not_stored()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs);
            Assert.Throws<ArgumentException>(() => repo.SaveResult(insp.InspectionId, "Display", "Display", "OK", true, ""));
            Assert.Throws<ArgumentException>(() => repo.SaveResult(insp.InspectionId, "Display", "Display", "pass", true, ""));
            Assert.Throws<ArgumentException>(() => repo.SaveResult(insp.InspectionId, "", "Display", "PASS", true, ""));
            Assert.Empty(repo.GetResults(insp.InspectionId));
            foreach (var s in QcRepository.ResultStatuses)
            {
                repo.SaveResult(insp.InspectionId, "Display", "Display", s, true, "");
                Assert.Equal(s, repo.GetResults(insp.InspectionId).Single().Status);
            }
        }

        [Theory]
        [InlineData("WARNING", "Battery worn", "NOT TESTED", "[WARNING] Battery worn")]
        [InlineData("COULD NOT CHECK", null, "NOT TESTED", "[COULD NOT CHECK]")]
        [InlineData("PASS", "fine", "PASS", "fine")]
        [InlineData("NOT TESTED", "", "NOT TESTED", "")]
        public void Results_the_v1_server_does_not_know_are_sent_as_a_note_and_restored(string result, string note, string sent, string sentNote)
        {
            var item = BBTech.Core.Sync.SyncQueueItem.FromTestResult("D", "O", "Op", "Hardware", "Battery", "Battery", result, note, "2.3.0");
            Assert.Equal(sent, item.Result);
            Assert.Equal(sentNote, item.Notes);
            Assert.True(item.VerifyIntegrity());
            var back = new BBTech.Core.Sync.DeviceHistoryRecord { RecordId = "R", Status = item.Result, Notes = item.Notes, TestedAt = DateTime.UtcNow }.ToRecord();
            Assert.Equal(result, back.Status);
            Assert.Equal(note ?? "", back.Comment);
            Assert.Equal(result == "NOT TESTED", back.CompletedAt == null);
        }

        [Fact]
        public void Every_result_the_test_window_can_record_is_storable()
        {
            foreach (BBTech.Core.Testing.TestState state in Enum.GetValues(typeof(BBTech.Core.Testing.TestState)))
                Assert.Contains(BBTech.Core.Testing.TestText.Label(state), QcRepository.ResultStatuses);
        }

        [Fact]
        public void Completing_with_an_unknown_overall_result_is_rejected_and_the_inspection_stays_open()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs);
            Assert.Throws<ArgumentException>(() => repo.CompleteInspection(insp.InspectionId, "OK"));
            Assert.Throws<ArgumentException>(() => repo.CompleteInspection(insp.InspectionId, null));
            Assert.True(repo.GetInspection(insp.InspectionId).IsOpen);
            Assert.Empty(repo.SyncRecords);
        }

        [Fact]
        public void Null_ids_give_clear_errors_or_empty_results_instead_of_crashing()
        {
            var repo = Open();
            Assert.Equal("Unknown device.", Assert.Throws<InvalidOperationException>(() => repo.StartInspection(null, Op, "1.0.0", Specs)).Message);
            Assert.Equal("Unknown inspection.", Assert.Throws<InvalidOperationException>(() => repo.SaveResult(null, "Display", "Display", "PASS", true, "")).Message);
            Assert.Throws<InvalidOperationException>(() => repo.CompleteInspection(null, "PASS"));
            Assert.Throws<InvalidOperationException>(() => repo.AbandonInspection(null));
            Assert.Null(repo.GetInspection(null));
            Assert.Empty(repo.GetResults(null));
        }

        [Fact]
        public void Wifi_state_needs_an_ssid_and_round_trips_without_a_password()
        {
            var repo = Open();
            Assert.Null(repo.GetWifiState(null));
            Assert.Throws<ArgumentNullException>(() => repo.SetWifiState(null));
            Assert.Throws<ArgumentException>(() => repo.SetWifiState(new WifiProvisionRecord { Ssid = "" }));
            repo.SetWifiState(new WifiProvisionRecord { Ssid = "BBTECH_EXAMPLE", SettingsFingerprint = "fp-1", AllUsers = true });
            var again = Open().GetWifiState("BBTECH_EXAMPLE");
            Assert.Equal("fp-1", again.SettingsFingerprint);
            Assert.True(again.AllUsers);
        }

        [Fact]
        public void A_second_record_for_the_same_laptop_is_refused_unless_a_conflict_is_confirmed()
        {
            var repo = Open();
            repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            Assert.Throws<InvalidOperationException>(() => repo.RegisterDevice(QcStoreTests.LaptopA, Specs));
            Assert.Throws<InvalidOperationException>(() => repo.RegisterDevice(QcStoreTests.LaptopA, Specs, "note"));
            Assert.Single(repo.Devices);

            // Same serial, different motherboard: a conflict that staff may override with a note.
            var swapped = new DeviceIdentity("LENOVO", "ThinkPad", "T14 Gen 2", "SERIALEX01", "11111111-2222-3333-4444-555555555555", "BRD-NEW");
            Assert.Throws<InvalidOperationException>(() => repo.RegisterDevice(swapped, Specs));
            var flagged = repo.RegisterDevice(swapped, Specs, "Created despite identity conflict");
            Assert.Equal("Created despite identity conflict", flagged.IdentityNote);
            Assert.Equal(2, repo.Devices.Count);
        }

        [Fact]
        public void Inspection_numbers_count_up_per_laptop()
        {
            var repo = Open();
            var a = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var b = repo.RegisterDevice(QcStoreTests.LaptopB, Specs);
            var a1 = repo.StartInspection(a.DeviceId, Op, "1.0.0", Specs);
            repo.CompleteInspection(a1.InspectionId, "PASS");
            var b1 = repo.StartInspection(b.DeviceId, Op, "1.0.0", Specs);
            var a2 = repo.StartInspection(a.DeviceId, Op, "1.0.0", Specs);
            Assert.Equal(1, a1.Number);
            Assert.Equal(1, b1.Number);
            Assert.Equal(2, a2.Number);
        }

        [Fact]
        public void Starting_an_inspection_without_an_operator_name_fails()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            Assert.Throws<InvalidOperationException>(() => repo.StartInspection(dev.DeviceId, null, "1.0.0", Specs));
            Assert.Throws<InvalidOperationException>(() => repo.StartInspection(dev.DeviceId, new OperatorSnapshot { Name = "  " }, "1.0.0", Specs));
            Assert.Empty(repo.GetHistory(dev.DeviceId));
        }

        [Fact]
        public void Re_running_a_test_replaces_its_result_but_keeps_id_and_start_time()
        {
            var t = new DateTime(2026, 10, 5, 9, 0, 0);
            var r = QcRepository.Open(_dir, new FakeMachine(7), QcStoreTests.LaptopA, () => t);
            var repo = r.Repository;
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs);
            var first = repo.SaveResult(insp.InspectionId, "Keyboard", "Keyboard", "FAIL", true, "Q key dead");
            t = t.AddMinutes(5);
            var second = repo.SaveResult(insp.InspectionId, "Keyboard", "Keyboard", "PASS", true, "replaced keyboard");
            Assert.Equal(first.TestResultId, second.TestResultId);
            Assert.Equal(first.StartedAt, second.StartedAt);
            Assert.Equal(t, second.CompletedAt);
            Assert.Equal("PASS", repo.GetResults(insp.InspectionId).Single().Status);
        }

        [Fact]
        public void Not_tested_and_running_results_have_no_completion_time()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs);
            var notTested = repo.SaveResult(insp.InspectionId, "Camera", "Camera", "NOT TESTED", false, "");
            var running = repo.SaveResult(insp.InspectionId, "Display", "Display", "TESTING", true, "");
            Assert.Null(notTested.StartedAt);
            Assert.Null(notTested.CompletedAt);
            Assert.NotNull(running.StartedAt);
            Assert.Null(running.CompletedAt);
        }

        [Fact]
        public void The_test_selection_of_a_completed_inspection_cannot_change()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs, "Required", new[] { "Display" });
            repo.CompleteInspection(insp.InspectionId, "PASS");
            Assert.Throws<InvalidOperationException>(() => repo.UpdateTestSelection(insp.InspectionId, "AllTests", new[] { "Display", "Camera" }));
            Assert.Equal(new[] { "Display" }, Open().GetInspection(insp.InspectionId).SelectedTests);
        }

        [Fact]
        public void Updating_a_device_fills_missing_identifiers_and_keeps_existing_ones()
        {
            var repo = Open();
            var serialOnly = new DeviceIdentity("LENOVO", "ThinkPad", "T14 Gen 2", "SERIALEX01", null, null);
            var dev = repo.RegisterDevice(serialOnly, Specs);
            var updated = repo.UpdateDevice(dev.DeviceId, QcStoreTests.LaptopA, new DeviceSpecs { Cpu = "i7" });
            Assert.Equal(QcStoreTests.LaptopA.UuidHash, updated.UuidHash);
            Assert.Equal(QcStoreTests.LaptopA.BoardSerialHash, updated.BoardSerialHash);
            Assert.Equal(dev.SerialHash, updated.SerialHash);
            Assert.Equal("i7", Open().Devices.Single().Specs.Cpu);
        }

        [Fact]
        public void No_open_inspection_remains_after_completion()
        {
            var repo = Open();
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var insp = repo.StartInspection(dev.DeviceId, Op, "1.0.0", Specs);
            Assert.NotNull(repo.GetOpenInspection(dev.DeviceId));
            repo.CompleteInspection(insp.InspectionId, "FAIL");
            Assert.Null(repo.GetOpenInspection(dev.DeviceId));
            Assert.Equal("FAIL", Open().GetHistory(dev.DeviceId).Single().Inspection.OverallStatus);
        }

        [Fact]
        public void Each_inspection_keeps_the_hardware_summary_of_its_time()
        {
            var t = new DateTime(2026, 10, 5, 9, 0, 0);
            var repo = QcRepository.Open(_dir, new FakeMachine(7), QcStoreTests.LaptopA, () => t).Repository;
            var dev = repo.RegisterDevice(QcStoreTests.LaptopA, Specs);
            var first = repo.StartInspection(dev.DeviceId, Op, "1.0.0", new DeviceSpecs { Ram = "8 GB" });
            repo.CompleteInspection(first.InspectionId, "PASS");
            t = t.AddHours(1);
            repo.StartInspection(dev.DeviceId, Op, "1.0.1", new DeviceSpecs { Ram = "16 GB" });
            var history = Open().GetHistory(dev.DeviceId);
            Assert.Equal(new[] { "16 GB", "8 GB" }, history.Select(h => h.Inspection.Specs.Ram));
            Assert.Equal(new[] { "1.0.1", "1.0.0" }, history.Select(h => h.Inspection.AppVersion));
        }

        [Fact]
        public void A_read_only_open_on_an_untested_laptop_creates_nothing()
        {
            var r = QcRepository.Open(_dir, new FakeMachine(7), QcStoreTests.LaptopA, null, createIfMissing: false);
            Assert.True(r.NoStore);
            Assert.False(r.Ok);
            Assert.Equal("No QC inspection found for this device.", r.Message);
            Assert.False(Directory.Exists(_dir));
        }

        [Fact]
        public void The_key_file_contains_no_identifiers()
        {
            Open().RegisterDevice(QcStoreTests.LaptopA, Specs);
            string raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_dir, "qc.key")));
            Assert.DoesNotContain("SERIALEX01", raw);
            Assert.DoesNotContain("6A3F2C10", raw);
            Assert.DoesNotContain("RecoveryWraps", raw);
        }
    }
}
