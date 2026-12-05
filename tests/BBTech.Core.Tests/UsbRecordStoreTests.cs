using System;
using System.IO;
using System.Linq;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    public sealed class UsbRecordStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-usbstore-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = InspectionDocumentTests.T0.AddDays(1);
        private UsbRecordStore NewStore() => new UsbRecordStore(_dir, () => _now);

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static SealedInspection Sealed() => SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());

        private static BackupReceipt ReceiptFor(SealedInspection s) => new BackupReceipt
        {
            ReceiptId = "rcpt_" + s.InspectionId, InspectionId = s.InspectionId.ToString(), Revision = s.Revision, Sha256 = s.Sha256, StoredAt = RecordTime.Utc(DateTime.UtcNow),
        };

        [Fact]
        public void Registration_RoundTrips_AndHoldsNoSecret()
        {
            var store = NewStore();
            Assert.Null(store.ReadRegistration());
            store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.FromNumber(7), Generation = 2, Label = "Bench 3" });
            var back = store.ReadRegistration();
            Assert.Equal("BBT-USB-0007", back.RegistrationId.ToString());
            Assert.Equal(2, back.Generation);
            string text = File.ReadAllText(Path.Combine(_dir, UsbRecordStore.RegistrationFile));
            Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Save_WritesReadsBackAndMarksSaved_InAYearMonthFolder()
        {
            var store = NewStore();
            var s = Sealed();
            var stored = store.Save(s, "Employee A");
            Assert.True(stored.Status.SavedOnUsb);
            Assert.Equal(BackupState.NotBackedUp, stored.Status.Backup);
            Assert.Contains(Path.Combine("records", "2026", "12"), stored.RecordPath);
            Assert.EndsWith(s.InspectionId + ".r1.json", stored.RecordPath);
            Assert.True(File.Exists(stored.LedgerPath));

            var reopened = NewStore().Find(s.InspectionId, 1);
            Assert.Equal(s.Sha256, reopened.Record.Sha256);
            Assert.True(reopened.Status.SavedOnUsb);
        }

        [Fact]
        public void SavingTwice_IsHarmless_ButADifferentRecordUnderTheSameIdIsRefused()
        {
            var store = NewStore();
            var doc = InspectionDocumentTests.NewHardwareDocument();
            var s = SealedInspection.Seal(doc);
            store.Save(s, "A");
            store.Save(s, "A");
            Assert.Single(store.All(out _));
            doc.Notes = "changed";
            Assert.Throws<InvalidOperationException>(() => store.Save(SealedInspection.Seal(doc), "A"));
        }

        [Fact]
        public void Correction_IsSavedBesideTheOriginal_AndMustFollowIt()
        {
            var store = NewStore();
            var r1 = Sealed();
            var r2 = SealedInspection.Seal(r1.Revise("typo"));
            Assert.Throws<InvalidOperationException>(() => store.Save(r2, "A"));
            store.Save(r1, "A");
            store.Save(r2, "A");
            Assert.Equal(2, store.All(out _).Count);
            Assert.Equal(2, store.Latest(r1.InspectionId).Record.Revision);
        }

        [Fact]
        public void TamperedRecordFile_IsQuarantined_NotDeleted_AndNotSynced()
        {
            var store = NewStore();
            var stored = store.Save(Sealed(), "A");
            File.WriteAllText(stored.RecordPath, File.ReadAllText(stored.RecordPath).Replace("Employee A", "Employee B"));

            var all = store.All(out var damaged);
            Assert.Empty(all);
            Assert.Single(damaged);
            Assert.True(File.Exists(damaged[0].Path));
            Assert.StartsWith(store.QuarantineDir, damaged[0].Path);
            Assert.False(File.Exists(stored.RecordPath));
        }

        [Fact]
        public void MissingLedger_IsRebuilt_AsSavedOnly_NeverAsBackedUp()
        {
            var store = NewStore();
            var stored = store.Save(Sealed(), "A");
            stored.Ledger.RecordBackupReceipt(ReceiptFor(stored.Record), _now);
            store.SaveLedger(stored);
            File.Delete(stored.LedgerPath);

            var again = store.All(out _).Single();
            Assert.True(again.Status.SavedOnUsb);
            Assert.Equal(BackupState.NotBackedUp, again.Status.Backup);
        }

        [Fact]
        public void Cleanup_RemovesOnlyOldRecordsWithAVerifiedBackup_AndKeepsTheirLedger()
        {
            var store = NewStore();
            var backedUp = store.Save(Sealed(), "A");
            backedUp.Ledger.RecordBackupReceipt(ReceiptFor(backedUp.Record), _now);
            store.SaveLedger(backedUp);
            var notBackedUp = store.Save(Sealed(), "A");
            var failedReceipt = store.Save(Sealed(), "A");
            var bad = ReceiptFor(failedReceipt.Record); bad.Sha256 = new string('0', 64);
            failedReceipt.Ledger.RecordBackupReceipt(bad, _now);
            store.SaveLedger(failedReceipt);

            var policy = new RetentionPolicy { KeepDays = 30 };
            var tooEarly = store.Cleanup(policy, dryRun: false);
            Assert.Empty(tooEarly.Removed);
            Assert.Equal(1, tooEarly.KeptRecent);

            _now = _now.AddDays(45);
            var preview = store.Cleanup(policy, dryRun: true);
            Assert.Single(preview.Removed);
            Assert.True(File.Exists(backedUp.RecordPath));

            var report = store.Cleanup(policy, dryRun: false);
            Assert.Single(report.Removed);
            Assert.Equal(2, report.KeptUnsafe);
            Assert.False(File.Exists(backedUp.RecordPath));
            Assert.True(File.Exists(backedUp.LedgerPath));
            Assert.True(File.Exists(notBackedUp.RecordPath));
            Assert.True(File.Exists(failedReceipt.RecordPath));
            var ledger = DeliveryLedger.FromJson(File.ReadAllText(backedUp.LedgerPath));
            Assert.True(ledger.Status().LocalCopyCleaned);
            Assert.Equal(BackupState.Verified, ledger.Status().Backup);
        }

        [Fact]
        public void CleanupRequiringItms_KeepsRecordsItmsHasNotAccepted()
        {
            var store = NewStore();
            var s = store.Save(Sealed(), "A");
            s.Ledger.RecordBackupReceipt(ReceiptFor(s.Record), _now);
            store.SaveLedger(s);
            _now = _now.AddDays(90);
            var report = store.Cleanup(new RetentionPolicy { KeepDays = 30, RequireItmsAccepted = true }, false);
            Assert.Empty(report.Removed);
            Assert.Equal(1, report.KeptUnsafe);
        }

        [Fact]
        public void Restore_PutsBackOnlyTheRecordTheLedgerNames()
        {
            var store = NewStore();
            var s = store.Save(Sealed(), "A");
            s.Ledger.RecordBackupReceipt(ReceiptFor(s.Record), _now);
            store.SaveLedger(s);
            _now = _now.AddDays(60);
            store.Cleanup(new RetentionPolicy { KeepDays = 30 }, false);
            Assert.Empty(store.All(out _));

            var impostor = InspectionDocumentTests.NewHardwareDocument(id: s.Record.InspectionId);
            impostor.Notes = "not the original";
            Assert.Throws<InvalidOperationException>(() => store.Restore(SealedInspection.Seal(impostor)));
            var restored = store.Restore(s.Record);
            Assert.Equal(s.Record.Sha256, restored.Record.Sha256);
            Assert.True(restored.Status.LocalCopyCleaned); // history is kept
            Assert.Single(store.All(out _));
        }

        [Fact]
        public void CorrectionAfterTheOriginalWasCleanedUp_IsStillAccepted()
        {
            var store = NewStore();
            var s = store.Save(Sealed(), "A");
            s.Ledger.RecordBackupReceipt(ReceiptFor(s.Record), _now);
            store.SaveLedger(s);
            _now = _now.AddDays(60);
            store.Cleanup(new RetentionPolicy { KeepDays = 30 }, false);
            var r2 = SealedInspection.Seal(s.Record.Revise("late correction"));
            Assert.Equal(2, store.Save(r2, "A").Record.Revision);
        }

        [Fact]
        public void UnreportedEvents_AreOnlyLocalOnes_AndOnlyNewOnes()
        {
            var store = NewStore();
            var s = store.Save(Sealed(), "A");
            Assert.Single(s.Ledger.UnreportedClientEvents());
            s.Ledger.RecordBackupReceipt(ReceiptFor(s.Record), _now);
            s.Ledger.ReportedEventCount = s.Ledger.Events.Count;
            s.Ledger.RecordQrGenerated(_now, "A");
            store.SaveLedger(s);
            var reloaded = store.Find(s.Record.InspectionId, 1);
            Assert.Equal(DeliveryEventType.QrGenerated, reloaded.Ledger.UnreportedClientEvents().Single().Type);
        }

        [Fact]
        public void ServerItmsEvents_AreMergedOnce_AndOtherServerClaimsAreIgnored()
        {
            var s = Sealed();
            var ledger = new DeliveryLedger(s);
            var events = new[]
            {
                new DeliveryEvent { Type = DeliveryEventType.ItmsSystemAccepted, At = "2026-12-06T01:00:00Z", Reference = "REQ-1", ItemId = "item-1", Path = ItmsPath.Relay },
                new DeliveryEvent { Type = DeliveryEventType.BackupVerified, At = "2026-12-06T01:00:00Z", Reference = "x" },
                new DeliveryEvent { Type = DeliveryEventType.QrGenerated, At = "2026-12-06T01:00:00Z" },
            };
            Assert.Equal(1, ledger.MergeServerItmsEvents(events));
            Assert.Equal(0, ledger.MergeServerItmsEvents(events));
            Assert.Equal(ItmsState.SystemAccepted, ledger.Status().Itms);
            Assert.Equal(BackupState.NotBackedUp, ledger.Status().Backup);
        }
    }
}
