using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// Platform 1.8 rules on the desktop side: the session is a department (no person, no PIN), the performer is
    /// chosen at Finish Inspection with the mismatch check, offline use is limited to the confirmed computer and
    /// stick for the administrator's number of days, the admin PIN lockout escalates and survives restarts, and
    /// backup states never claim a backup without a receipt. Test-only names and identifiers.
    /// </summary>
    public class DepartmentWorkflowAndActivationTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-deptflow-" + Guid.NewGuid().ToString("N"));
        private string FilePath => Path.Combine(_dir, "config", "settings.dat");
        public void Dispose() { try { System.IO.Directory.Delete(_dir, true); } catch { } }

        private static StaffDirectory Staff()
        {
            var d = new StaffDirectory();
            d.Departments.Add(new DirectoryDepartment { Code = "Laptop Service", Name = "Laptop Service", Workflow = DepartmentWorkflow.Hardware, SortOrder = 1 });
            d.Departments.Add(new DirectoryDepartment { Code = "Quality Control", Name = "Quality Control", Workflow = DepartmentWorkflow.Qc, SortOrder = 2 });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "t-svc", Name = "Test Service", Departments = { "Laptop Service" } });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "t-qc", Name = "Test Checker", Departments = { "Quality Control" } });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "t-both", Name = "Test Both", Departments = { "Laptop Service", "Quality Control" } });
            return d;
        }

        // ------------------------------------------------------------------ department session

        [Fact]
        public void TheSessionIsTheDepartment_AContextNotAPermission_AndSurvivesARestart()
        {
            // Platform 2.0: every employee may do General Testing and any department's work; the department chosen
            // is the work's context. Nothing administrative comes with it.
            var s = SettingsStore.Load(FilePath);
            var op = s.StartDepartmentSession("Laptop Service", "Laptop Service", DepartmentWorkflow.Hardware);
            Assert.Equal("dept:Laptop Service", op.OperatorId);
            Assert.True(op.CanAccessHardware);
            Assert.True(op.CanAccessQc);
            Assert.True(op.CanAccessSoftware);
            Assert.False(op.IsAdmin);
            Assert.False(op.CanViewAudit);
            Assert.False(s.InGeneralTesting);
            Assert.Equal("Hardware", s.CurrentDepartment);

            var reopened = SettingsStore.Load(FilePath);
            Assert.True(reopened.InDepartmentSession);
            Assert.Equal("Laptop Service", reopened.SessionDepartmentName);
            Assert.Equal("dept:Laptop Service", reopened.CurrentOperator.OperatorId);

            reopened.ResetSession();   // after Finish Inspection: back to "Choose your department"
            Assert.False(reopened.InDepartmentSession);
            Assert.Null(reopened.CurrentOperator);
        }

        [Fact]
        public void ADepartmentSession_LastsAWorkingDay_ButNotLonger()
        {
            var now = new DateTime(2026, 12, 5, 8, 0, 0, DateTimeKind.Local);
            var s = SettingsStore.Load(FilePath, () => now);
            s.StartDepartmentSession("Quality Control", "Quality Control", DepartmentWorkflow.Qc);
            now = now.AddHours(11);
            Assert.True(SettingsStore.Load(FilePath, () => now).InDepartmentSession);
            now = now.AddHours(2);
            Assert.False(SettingsStore.Load(FilePath, () => now).InDepartmentSession);
        }

        // ------------------------------------------------------------------ finish attribution

        [Fact]
        public void FinishAttribution_SameDepartment_HasNoMismatch()
        {
            var d = Staff();
            var a = FinishAttribution.Create(d, d.Department("Laptop Service"), d.Employee("t-svc"), false, DateTime.UtcNow);
            var op = a.ToOperator();
            Assert.False(op.DepartmentMismatch);
            Assert.False(op.MismatchOverride);
            Assert.Equal("Laptop Service", op.Department);
            Assert.Equal("Laptop Service", op.DepartmentCode);
            Assert.Equal("t-svc", op.EmployeeId);
            Assert.Equal(OperatorAttribution.SelectedAtFinish, op.IdentityAssurance);
        }

        [Fact]
        public void FinishAttribution_OtherDepartment_NeedsProceedAnyway_AndRecordsBothDepartments()
        {
            var d = Staff();
            var qcPerson = d.Employee("t-qc");
            Assert.Throws<InvalidOperationException>(() => FinishAttribution.Create(d, d.Department("Laptop Service"), qcPerson, false, DateTime.UtcNow));
            var op = FinishAttribution.Create(d, d.Department("Laptop Service"), qcPerson, true, DateTime.UtcNow).ToOperator();
            Assert.True(op.DepartmentMismatch);
            Assert.True(op.MismatchOverride);
            Assert.Equal("Laptop Service", op.Department);            // inspection department
            Assert.Equal("Quality Control", op.ExpectedDepartment);   // performer's registered department
            Assert.False(string.IsNullOrWhiteSpace(op.MismatchReason));

            // Round trip through the record map keeps every field (the record's hash depends on it).
            var back = OperatorAttribution.FromMap(op.ToMap());
            Assert.True(back.MismatchOverride);
            Assert.Equal("Laptop Service", back.DepartmentCode);
            Assert.Equal(op.AttributedAt, back.AttributedAt);
            Assert.True(back.DepartmentMismatch);
        }

        [Fact]
        public void AnEmployeeInSeveralDepartments_IsNotAMismatchInAnyOfThem()
        {
            var d = Staff();
            Assert.False(FinishAttribution.Create(d, d.Department("Quality Control"), d.Employee("t-both"), false, DateTime.UtcNow).DepartmentMismatch);
            Assert.False(FinishAttribution.Create(d, d.Department("Laptop Service"), d.Employee("t-both"), false, DateTime.UtcNow).DepartmentMismatch);
        }

        [Fact]
        public void TheFinishList_ShowsTheInspectionDepartmentsEmployeesFirst()
        {
            var list = Staff().ForFinish("Quality Control").Select(e => e.EmployeeId).ToList();
            Assert.Equal(new[] { "t-both", "t-qc", "t-svc" }, list);
        }

        [Fact]
        public void AnOldRecordsOperator_StillReadsAsBefore()
        {
            var old = new Dictionary<string, object>
            {
                ["employee_id"] = "E-1", ["name"] = "Employee A", ["department"] = "Hardware", ["identity_assurance"] = "self_selected",
                ["department_mismatch"] = false, ["expected_department"] = "Hardware",
            };
            var op = OperatorAttribution.FromMap(old);
            Assert.Null(op.DepartmentCode);
            Assert.Equal(old.Keys.OrderBy(k => k), op.ToMap().Keys.OrderBy(k => k));   // no new keys added to old records
        }

        // ------------------------------------------------------------------ offline activation

        private static LocalAuthorization Confirmed(DateTime at, int days = 7) =>
            new LocalAuthorization { ComputerId = "pc-a", UsbVolumeSerial = "AAAA-1111", ConfirmedAtUtc = at, OfflineDays = days };

        [Fact]
        public void Offline_TheConfirmedComputerAndStick_WorkUntilThePolicyRunsOut()
        {
            var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(ActivationState.OfflineAllowed, ActivationPolicy.Offline(Confirmed(at, 3), "pc-a", "AAAA-1111", at.AddDays(2), "1.8.0").State);
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(Confirmed(at, 3), "pc-a", "AAAA-1111", at.AddDays(3), "1.8.0").State);
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(Confirmed(at, 0), "pc-a", "AAAA-1111", at.AddMinutes(1), "1.8.0").State);
        }

        [Fact]
        public void Offline_ACopiedStick_NeverInheritsTheConfirmation_AndANewComputerOnlyWhenBindingIsOn()
        {
            var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            // Portable by default: the confirmed USB keeps working offline on another computer...
            Assert.Equal(ActivationState.OfflineAllowed, ActivationPolicy.Offline(Confirmed(at), "pc-b", "AAAA-1111", at.AddHours(1), "1.8.0").State);
            // ...unless the administrator binds USBs to approved computers.
            var bound = Confirmed(at); bound.BindComputer = true;
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(bound, "pc-b", "AAAA-1111", at.AddHours(1), "1.8.0").State);
            Assert.Equal(ActivationState.OfflineAllowed, ActivationPolicy.Offline(bound, "pc-a", "AAAA-1111", at.AddHours(1), "1.8.0").State);
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(Confirmed(at), "pc-a", "BBBB-2222", at.AddHours(1), "1.8.0").State);
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(null, "pc-a", "AAAA-1111", at, "1.8.0").State);
            // A clock moved back is not a way around the limit.
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(Confirmed(at), "pc-a", "AAAA-1111", at.AddDays(-1), "1.8.0").State);
        }

        [Fact]
        public void TheMinimumVersion_BlocksOlderApps_OnlineAndOffline()
        {
            Assert.True(ActivationPolicy.IsBelow("1.7.0", "1.8.0"));
            Assert.False(ActivationPolicy.IsBelow("1.8.0", "1.8.0"));
            Assert.False(ActivationPolicy.IsBelow("1.10.0", "1.9.2"));
            Assert.False(ActivationPolicy.IsBelow("1.7.0", ""));
            Assert.False(ActivationPolicy.IsBelow("1.8.0+abc", "1.8.0"));
            var a = Confirmed(DateTime.UtcNow.AddHours(-1));
            a.MinimumVersion = "2.0.0";
            Assert.Equal(ActivationState.UpdateRequired, ActivationPolicy.Offline(a, "pc-a", "AAAA-1111", DateTime.UtcNow, "1.8.0").State);

            var online = new SyncPassResult { Reachable = true, Heartbeat = new HeartbeatInfo { Status = "ACTIVE" } };
            Assert.Equal(ActivationState.UpdateRequired, ActivationPolicy.Online(online, null, "1.8.0", "1.9.0").State);
            Assert.Equal(ActivationState.Activated, ActivationPolicy.Online(online, null, "1.8.0", "").State);
        }

        [Fact]
        public void TheHubsRefusals_MapToTheirOwnScreens()
        {
            ActivationState Of(string code) { var r = new SyncPassResult { Reachable = true, UsbBlocked = true, RefusalCode = code }; r.Errors.Add("test"); return ActivationPolicy.Online(r, null, "1.8.0", "").State; }
            Assert.Equal(ActivationState.ComputerPending, Of("COMPUTER_NOT_ACTIVATED"));
            Assert.Equal(ActivationState.ComputerRevoked, Of("COMPUTER_REVOKED"));
            Assert.Equal(ActivationState.UsbHeld, Of("USB_IDENTITY_CHANGED"));
            Assert.Equal(ActivationState.UsbBlocked, Of("USB_NOT_ACTIVE"));
            Assert.Null(ActivationPolicy.Online(new SyncPassResult(), null, "1.8.0", ""));   // unreachable: decided offline
        }

        [Fact]
        public void TheComputerId_IsAHash_StableForTheSameEvidence_AndIgnoresPlaceholders()
        {
            var a = ComputerIdentity.FromEvidence("4C4C4544-0042-4410-8030-B4C04F333233", "BOARD-1", "guid-1", "PC", "Test model");
            var b = ComputerIdentity.FromEvidence("4C4C4544-0042-4410-8030-B4C04F333233", "BOARD-1", "guid-1", "Other name", "Test model");
            Assert.Equal(a.Id, b.Id);                // the computer name is not part of the id
            Assert.Matches("^[0-9a-f]{64}$", a.Id);
            Assert.DoesNotContain("BOARD-1", a.Id);
            var placeholder = ComputerIdentity.FromEvidence("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "To be filled by O.E.M.", "guid-1", "PC", "");
            Assert.Equal("windows", placeholder.Sources);
            Assert.Throws<InvalidOperationException>(() => ComputerIdentity.FromEvidence("00000000-0000-0000-0000-000000000000", "", null, "PC", ""));
        }

        // ------------------------------------------------------------------ admin PIN

        [Fact]
        public void WrongPins_LockForLongerEachTime_AndTheLockoutSurvivesARestart()
        {
            Assert.Equal(TimeSpan.Zero, PinLockout.After(4));
            Assert.Equal(TimeSpan.FromMinutes(1), PinLockout.After(5));
            Assert.Equal(TimeSpan.Zero, PinLockout.After(6));
            Assert.Equal(TimeSpan.FromMinutes(5), PinLockout.After(10));
            Assert.Equal(TimeSpan.FromMinutes(30), PinLockout.After(15));
            Assert.Equal(TimeSpan.FromHours(2), PinLockout.After(20));

            var now = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
            var s = SettingsStore.Load(FilePath);
            for (int i = 0; i < 4; i++) Assert.Equal(TimeSpan.Zero, s.RecordPinFailure(now));
            Assert.Equal(TimeSpan.FromMinutes(1), s.RecordPinFailure(now));
            Assert.Equal(now.AddMinutes(1), SettingsStore.Load(FilePath).PinLockedUntilUtc);
            var reopened = SettingsStore.Load(FilePath);
            reopened.RecordPinSuccess();
            Assert.Null(SettingsStore.Load(FilePath).PinLockedUntilUtc);
        }

        [Fact]
        public void AnAdminPin_CanBeSetOnlyDuringActivationOrWithAHubResetCode()
        {
            var now = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
            var s = SettingsStore.Load(FilePath);
            Assert.Throws<InvalidOperationException>(() => s.SetPinWithAuthorization("4821", now));
            Assert.False(s.HasPin);
            s.AllowPinSet(now, TimeSpan.FromMinutes(30));
            Assert.Throws<InvalidOperationException>(() => s.SetPinWithAuthorization("4821", now.AddMinutes(31)));
            s.SetPinWithAuthorization("4821", now.AddMinutes(5));
            Assert.True(s.VerifyPin("4821"));
            // The window is used up: a second change needs a new authorization.
            Assert.Throws<InvalidOperationException>(() => s.SetPinWithAuthorization("9999", now.AddMinutes(6)));
            Assert.True(SettingsStore.Load(FilePath).VerifyPin("4821"));
        }

        // ------------------------------------------------------------------ backup states

        [Fact]
        public void BackupStates_ComeFromTheLedger_AndOnlyAReceiptConfirmsABackup()
        {
            var at = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
            DeliveryStatus After(Action<DeliveryLedger> act) { var l = new DeliveryLedger(SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument())); l.RecordSavedOnUsb(at, "test"); act(l); return l.Status(); }

            Assert.Equal(UploadState.Pending, After(l => { }).UploadState());
            Assert.Equal(UploadState.Uploading, After(l => { }).UploadState(uploadingNow: true));
            Assert.Equal(UploadState.RetryRequired, After(l => l.RecordBackupFailed(at, "Server not reachable: timeout")).UploadState());
            Assert.Equal(UploadState.RetryRequired, After(l => l.RecordBackupFailed(at, "HTTP 503: unavailable")).UploadState());
            Assert.Equal(UploadState.ServerRejected, After(l => l.RecordBackupFailed(at, "HTTP 403 COMPUTER_REVOKED: revoked")).UploadState());
            Assert.Equal(UploadState.IntegrityFailure, After(l => l.RecordBackupFailed(at, "HTTP 409 HASH_MISMATCH: differs")).UploadState());
            Assert.Equal(6, UploadState.All.Length);
        }
    }
}
