using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// Administrator-controlled activation and the Hub-managed staff directory: computer activation per USB,
/// approval, revocation, the computer limit, the stick-identity hold (copying the app to another stick),
/// PIN reset codes, departments and employees reaching the USB, and attribution stored as chosen at Finish.
/// Test-only computers and employees; simulated USB folders.
/// </summary>
public sealed class ActivationAndDirectoryTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-activation-" + Guid.NewGuid().ToString("N"));
    private readonly DateTime _now = new DateTime(2023, 7, 10, 6, 0, 0, DateTimeKind.Utc);
    public ActivationAndDirectoryTests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");
    private PlatformSyncClient Sync(string key, ComputerIdentity computer = null) =>
        new("http://localhost", key, _f.Factory.CreateClient(), () => _now) { Computer = computer ?? ApiFixture.TestComputer };

    private Task Setting(string key, string value) => _f.ScalarAsync<object>("UPDATE platform_settings SET value = @v WHERE key = @k RETURNING key", ("v", value), ("k", key));

    private async Task<(string Id, EnrollmentResult Enrolled, UsbRecordStore Store)> EnrolledUsb(string label)
    {
        var (s, reg) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", label), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.OK, s);
        string id = (string)reg["registration_id"];
        var (cs, code) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + id + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "1.8.0", _f.Factory.CreateClient());
        var store = new UsbRecordStore(Path.Combine(_dir, label), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = enrolled.RegistrationId, Generation = enrolled.Generation, Label = enrolled.Label });
        return (id, enrolled, store);
    }

    [Fact]
    public async Task TheEnrollingComputerIsActivated_AnotherWaitsForApproval_AndRevocationStopsIt()
    {
        await Setting(Installations.RequireApproval, "true");
        try
        {
            var usb = await EnrolledUsb("act-a");
            // The computer that redeemed the administrator's code works at once.
            var home = await Sync(usb.Enrolled.ApiKey).SyncAsync(usb.Store, "1.8.0");
            Assert.True(home.Success, string.Join("; ", home.Errors));

            // The same USB on a new computer is not silently trusted.
            var other = ComputerIdentity.ForTests("second-pc");
            var away = await Sync(usb.Enrolled.ApiKey, other).SyncAsync(usb.Store, "1.8.0");
            Assert.False(away.Success);
            Assert.True(away.ComputerNotActivated);
            Assert.Equal("COMPUTER_NOT_ACTIVATED", away.RefusalCode);
            Assert.Contains(other.Reference, away.Errors[0]);

            var (ls, list) = await Admin().Send(HttpMethod.Get, "/v2/admin/installations?usb=" + usb.Id);
            Assert.Equal(HttpStatusCode.OK, ls);
            var rows = list["installations"].L().Select(o => o.M()).ToList();
            Assert.Equal(2, rows.Count);
            var pending = rows.Single(r => (string)r["status"] == "PENDING");
            Assert.Equal(other.Reference, pending["reference"]);
            Assert.Equal(ApiFixture.TestComputer.Reference, rows.Single(r => (string)r["status"] == "ACTIVE")["reference"]);

            // Approve → works; revoke (reason required) → refused with its own code.
            var (as1, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/installations/" + pending["installation_id"] + "/status", PlatformTestKit.Obj(("status", "ACTIVE")));
            Assert.Equal(HttpStatusCode.OK, as1);
            Assert.True((await Sync(usb.Enrolled.ApiKey, other).SyncAsync(usb.Store, "1.8.0")).Success);
            var (noReason, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/installations/" + pending["installation_id"] + "/status", PlatformTestKit.Obj(("status", "REVOKED")));
            Assert.Equal(HttpStatusCode.BadRequest, noReason);
            var (rs, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/installations/" + pending["installation_id"] + "/status", PlatformTestKit.Obj(("status", "REVOKED"), ("reason", "test: laptop returned")));
            Assert.Equal(HttpStatusCode.OK, rs);
            var revoked = await Sync(usb.Enrolled.ApiKey, other).SyncAsync(usb.Store, "1.8.0");
            Assert.Equal("COMPUTER_REVOKED", revoked.RefusalCode);
            // The home computer is unaffected.
            Assert.True((await Sync(usb.Enrolled.ApiKey).SyncAsync(usb.Store, "1.8.0")).Success);

            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'COMPUTER_REVOKED'"));
            Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'COMPUTER_PENDING'", ("r", usb.Id)) == 1);
        }
        finally { await Setting(Installations.RequireApproval, "false"); }
    }

    [Fact]
    public async Task ARequestWithoutAComputerId_IsRefused_AndTheComputerLimitHoldsExtraComputers()
    {
        var usb = await EnrolledUsb("act-b");
        var bare = _f.Factory.CreateClient();
        bare.DefaultRequestHeaders.Add("X-BBTech-Api-Key", usb.Enrolled.ApiKey);
        var (s, b) = await bare.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal((HttpStatusCode)428, s);
        Assert.Equal("COMPUTER_ID_REQUIRED", b["error"]);

        // Approval off but a limit of 2 computers: the enrolling one plus one more; the third waits.
        await Setting(Installations.MaxComputers, "2");
        try
        {
            Assert.True((await Sync(usb.Enrolled.ApiKey, ComputerIdentity.ForTests("limit-2")).SyncAsync(usb.Store, "1.8.0")).Success);
            var third = await Sync(usb.Enrolled.ApiKey, ComputerIdentity.ForTests("limit-3")).SyncAsync(usb.Store, "1.8.0");
            Assert.Equal("COMPUTER_NOT_ACTIVATED", third.RefusalCode);
            Assert.Equal("limit of 2 computer(s) reached",
                await _f.ScalarAsync<string>("SELECT status_reason FROM installations WHERE registration_id = @r AND status = 'PENDING'", ("r", usb.Id)));
        }
        finally { await Setting(Installations.MaxComputers, "0"); }
    }

    [Fact]
    public async Task TheAppCopiedToAnotherStick_IsHeld_UntilAnAdministratorAcceptsIt()
    {
        var usb = await EnrolledUsb("act-c");
        var sync = Sync(usb.Enrolled.ApiKey);
        sync.UsbIdentity = new Dictionary<string, object> { ["manufacturer"] = "TestVendor", ["product"] = "Test Stick", ["hardware_serial"] = "TEST-SERIAL-1", ["volume_serial"] = "1111-AAAA" };
        Assert.True((await sync.SyncAsync(usb.Store, "1.8.0")).Success);

        // The same folder (same credential) now runs from a different stick.
        sync.UsbIdentity = new Dictionary<string, object> { ["manufacturer"] = "TestVendor", ["product"] = "Test Stick", ["hardware_serial"] = "TEST-SERIAL-2", ["volume_serial"] = "2222-BBBB" };
        var copied = await sync.SyncAsync(usb.Store, "1.8.0");
        Assert.Equal("USB_IDENTITY_CHANGED", copied.RefusalCode);
        // Every other call with that credential is refused too, not only the heartbeat.
        Assert.Equal("USB_IDENTITY_CHANGED", (await Assert.ThrowsAsync<SyncRefusedException>(() => sync.RedeemPinResetAsync("ABCD-EFGH-JKLM"))).ErrorCode);
        // Even when the original stick comes back, the hold stays until an administrator decides.
        sync.UsbIdentity = new Dictionary<string, object> { ["manufacturer"] = "TestVendor", ["product"] = "Test Stick", ["hardware_serial"] = "TEST-SERIAL-1", ["volume_serial"] = "1111-AAAA" };
        Assert.Equal("USB_IDENTITY_CHANGED", (await sync.SyncAsync(usb.Store, "1.8.0")).RefusalCode);

        var (s, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/accept-identity", "{}");
        Assert.Equal(HttpStatusCode.OK, s);
        Assert.True((await sync.SyncAsync(usb.Store, "1.8.0")).Success);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'USB_IDENTITY_CHANGED'", ("r", usb.Id)));

        // A formatted stick is re-enrolled: a new generation starts a new identity without a hold.
        var (cs, code) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var again = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "1.8.0", _f.Factory.CreateClient());
        var fresh = Sync(again.ApiKey);
        fresh.UsbIdentity = new Dictionary<string, object> { ["hardware_serial"] = "TEST-SERIAL-1", ["volume_serial"] = "3333-CCCC" };
        Assert.True((await fresh.SyncAsync(usb.Store, "1.8.0")).Success);
    }

    [Fact]
    public async Task APinResetCode_WorksOnceAndOnlyForItsOwnUsb()
    {
        var a = await EnrolledUsb("pin-a");
        var b = await EnrolledUsb("pin-b");
        var (s, r) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + a.Id + "/pin-reset", "{}");
        Assert.Equal(HttpStatusCode.OK, s);
        string code = (string)r["code"];
        Assert.False(await Sync(b.Enrolled.ApiKey).RedeemPinResetAsync(code));   // another USB's code
        Assert.True(await Sync(a.Enrolled.ApiKey).RedeemPinResetAsync(code));
        Assert.False(await Sync(a.Enrolled.ApiKey).RedeemPinResetAsync(code));   // used up
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_pin_resets WHERE code_hash LIKE @c", ("c", "%" + code + "%")));   // stored hashed only
        // Only administrators create codes.
        var (ns, _) = await _f.Client(a.Enrolled.ApiKey).Send(HttpMethod.Post, "/v2/admin/usb/" + a.Id + "/pin-reset", "{}");
        Assert.True(ns is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DepartmentsAndEmployees_FromTheHub_ReachTheUsb_AndDisabledEmployeesDisappear()
    {
        var usb = await EnrolledUsb("dir-a");
        var (ds, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/departments",
            PlatformTestKit.Obj(("code", "Laptop Service"), ("name", "Laptop Service"), ("workflow", "HARDWARE"), ("sort_order", 5L)));
        Assert.Equal(HttpStatusCode.OK, ds);
        var (bad, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/departments", PlatformTestKit.Obj(("code", "X"), ("name", "X"), ("workflow", "PAINTING")));
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        await using (var c = await _f.Db.OpenAsync())
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "test-ls-1", Name = "Test Service Tech", Role = "Technician", Departments = { "Laptop Service" } }, "test"));

        var sync = Sync(usb.Enrolled.ApiKey);
        var first = await sync.SyncAsync(usb.Store, "1.8.0");
        Assert.True(first.Success, string.Join("; ", first.Errors));
        Assert.NotNull(first.DirectoryApplied);
        var dir = usb.Store.ReadDirectory();
        Assert.Equal("HARDWARE", dir.Department("Laptop Service").Workflow);
        Assert.Null(dir.Department("Delivery"));   // a lifecycle stage, not a department to choose
        Assert.True(dir.Employee("test-ls-1").BelongsTo("Laptop Service"));
        Assert.NotNull(dir.Employee("kamal"));

        // Nothing changed → nothing fetched.
        Assert.Null((await sync.SyncAsync(usb.Store, "1.8.0")).DirectoryApplied);

        // Disable an employee and a department: the next sync removes both from new inspections.
        var (xs, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/employees/kamal/active", PlatformTestKit.Obj(("active", false)));
        Assert.Equal(HttpStatusCode.OK, xs);
        await Admin().Send(HttpMethod.Post, "/v2/admin/departments", PlatformTestKit.Obj(("code", "Laptop Service"), ("name", "Laptop Service"), ("workflow", "HARDWARE"), ("active", false)));
        var second = await sync.SyncAsync(usb.Store, "1.8.0");
        Assert.NotNull(second.DirectoryApplied);
        dir = usb.Store.ReadDirectory();
        Assert.Null(dir.Employee("kamal"));
        Assert.Null(dir.Department("Laptop Service"));
        Assert.Empty(dir.Employee("test-ls-1").Departments);   // only active departments are delivered
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action IN ('EMPLOYEE_DISABLED','DEPARTMENT_CREATED','DEPARTMENT_UPDATED')") >= 3);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'DIRECTORY_APPLIED'", ("r", usb.Id)));
        await Admin().Send(HttpMethod.Post, "/v2/admin/employees/kamal/active", PlatformTestKit.Obj(("active", true)));
    }

    [Fact]
    public void ADirectoryThatDoesNotMatchItsHash_IsRefused()
    {
        var d = StaffDirectory.BuiltIn();
        d.Employees.Add(new DirectoryEmployee { EmployeeId = "t1", Name = "Test One", Departments = { "QC" } });
        string json = d.ToJson();
        Assert.Equal(d.Sha256, StaffDirectory.FromJson(json, d.Sha256).Sha256);
        Assert.Throws<FormatException>(() => StaffDirectory.FromJson(json.Replace("Test One", "Someone Else"), d.Sha256));
    }

    [Fact]
    public async Task FinishAttribution_IsStoredWithInspectionDepartment_Performer_AndOverride()
    {
        var usb = await EnrolledUsb("attr-a");
        var dir = StaffDirectory.BuiltIn();
        var qcEmployee = new DirectoryEmployee { EmployeeId = "jimmy", Name = "Jimmy", Departments = { "QC" } };
        dir.Employees.Add(qcEmployee);

        // A QC employee performs a Hardware inspection: refused without acknowledgement, recorded with it.
        Assert.Throws<InvalidOperationException>(() => FinishAttribution.Create(dir, dir.Department("Hardware"), qcEmployee, false, _now));
        var attribution = FinishAttribution.Create(dir, dir.Department("Hardware"), qcEmployee, true, _now);
        var doc = PlatformTestKit.Document(serial: "ATTR-TEST-1", usb: usb.Id, generation: usb.Enrolled.Generation, completed: _now.AddMinutes(-5));
        doc.Operator = attribution.ToOperator();
        var sealedRecord = SealedInspection.Seal(doc);
        // The attribution survives the record's canonical form.
        var reread = SealedInspection.Seal(InspectionDocument.FromMap(doc.ToMap()));
        Assert.Equal(sealedRecord.Sha256, reread.Sha256);
        Assert.True(reread.Document.Operator.MismatchOverride);

        usb.Store.Save(sealedRecord, "Jimmy");
        var pass = await Sync(usb.Enrolled.ApiKey).SyncAsync(usb.Store, "1.8.0");
        Assert.Equal(1, pass.Uploaded);
        var row = await _f.ScalarAsync<string>(
            "SELECT department || '|' || operator_name || '|' || operator_employee_id || '|' || performer_department || '|' || department_mismatch || '|' || department_override FROM inspections WHERE laptop_id IS NOT NULL AND usb_registration_id = @r",
            ("r", usb.Id));
        Assert.Equal("Hardware|Jimmy|jimmy|QC|true|true", row);

        // Same department: no mismatch, no override.
        var own = FinishAttribution.Create(dir, dir.Department("QC"), qcEmployee, false, _now).ToOperator();
        Assert.False(own.DepartmentMismatch);
        Assert.False(own.MismatchOverride);
        Assert.Equal(OperatorAttribution.SelectedAtFinish, own.IdentityAssurance);
    }

    [Fact]
    public async Task ActivationPolicies_AreValidated_AndTheHeartbeatCarriesThem()
    {
        Assert.NotNull(PlatformSettings.EditProblem(Installations.OfflineDays, "400"));
        Assert.NotNull(PlatformSettings.EditProblem(Installations.MinimumVersion, "latest"));
        Assert.Null(PlatformSettings.EditProblem(Installations.MinimumVersion, "1.8.0"));
        Assert.NotNull(PlatformSettings.EditProblem(Installations.RequireApproval, "maybe"));

        var usb = await EnrolledUsb("pol-a");
        await Setting(Installations.OfflineDays, "3");
        await Setting(Installations.MinimumVersion, "1.8.0");
        try
        {
            var hb = await Sync(usb.Enrolled.ApiKey).HeartbeatAsync(usb.Store, "1.8.0");
            Assert.Equal(3, hb.OfflineDays);
            Assert.Equal("1.8.0", hb.MinimumVersion);
            Assert.Matches("^[0-9a-f]{64}$", hb.DirectorySha256);
        }
        finally { await Setting(Installations.OfflineDays, "7"); await Setting(Installations.MinimumVersion, ""); }
    }
}
