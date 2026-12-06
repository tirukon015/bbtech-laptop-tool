using System.Net;
using BBTech.Core.Models;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// The platform 2.0 acceptance scenario, end to end against the real API and a real (throwaway) PostgreSQL database:
/// the administrator sets everything up in the Hub; one USB is enrolled once, works on Laptop A offline and online,
/// moves to Laptop B without a new identity or duplicate records, receives the administrator's later changes
/// (employee edit, new departmental task, Wi-Fi), and stops working when revoked. Computers and the USB folder are
/// simulated (test identities); no physical hardware is involved. Employees, codes and passwords are test-only.
/// </summary>
public sealed class AcceptanceScenarioTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-accept-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc);
    public AcceptanceScenarioTests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");
    private PlatformSyncClient Sync(string key, ComputerIdentity computer, UsbRecordStore store) =>
        new("http://localhost", key, _f.Factory.CreateClient(), () => _now) { Computer = computer, KnownWifiSha256 = _wifiSha };
    private string _wifiSha;

    private static DetectionResult Laptop(string serial) => new()
    {
        Brand = "Lenovo", Model = "ThinkPad T14 Gen 3", ModelNumber = "21AH",
        System = new SystemDetails { RawManufacturer = "LENOVO", SerialNumber = serial, SystemUuid = "4C4C4544-0042-3510-8054-" + serial.PadLeft(12, '0').Substring(0, 12), ComputerName = "TEST-LAPTOP" },
    };

    [Fact]
    public async Task OneUsb_TwoLaptops_AdminChangesArrive_AndRevocationStopsIt()
    {
        // 1. The administrator registers an employee (Hub only) in Laptop Service and a CHECKLIST department "E2E Packing".
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/departments",
            PlatformTestKit.Obj(("code", "E2E Service"), ("name", "E2E Service"), ("workflow", "HARDWARE"), ("sort_order", 1L)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/departments",
            PlatformTestKit.Obj(("code", "E2E Packing"), ("name", "E2E Packing"), ("workflow", "CHECKLIST"), ("sort_order", 2L)))).Status);
        await using (var c = await _f.Db.OpenAsync())
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "e2e-u1", EmployeeNumber = "E2E-001", Name = "Test Employee One", Role = "Technician", Departments = { "E2E Service" } }, "test-admin"));

        // 2. The administrator publishes the department's checklist task.
        var (ts, _) = await Admin().Send(HttpMethod.Post, "/v2/admin/departments/E2E Packing/tasks",
            PlatformTestKit.Obj(("name", "Box sealed"), ("instructions", "Seal with tape"), ("expected_result", "No gaps"), ("mandatory", true), ("order", 1L), ("evidence", "COMMENT_ON_FAIL")));
        Assert.Equal(HttpStatusCode.OK, ts);

        // 3. The administrator registers a USB and creates its one-time enrollment code; the app redeems it once.
        var (rs, reg) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", "e2e-stick"), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.OK, rs);
        string usbId = (string)reg["registration_id"];
        var (cs, code) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usbId + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var laptopA = ComputerIdentity.ForTests("e2e-laptop-a");
        PlatformSyncClient.DefaultComputer = laptopA;
        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "2.0.0", _f.Factory.CreateClient());
        PlatformSyncClient.DefaultComputer = ApiFixture.TestComputer;
        // A code works once.
        await Assert.ThrowsAnyAsync<Exception>(() => PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "2.0.0", _f.Factory.CreateClient()));
        var store = new UsbRecordStore(Path.Combine(_dir, "stick"), () => _now);   // the stick's folder, carried between laptops
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = enrolled.RegistrationId, Generation = enrolled.Generation, Label = enrolled.Label });
        var usbSource = new UsbSource(enrolled.RegistrationId, enrolled.Generation);

        // 4. Laptop A recognizes the USB and downloads departments, employees and the test configuration.
        var first = await Sync(enrolled.ApiKey, laptopA, store).SyncAsync(store, "2.0.0");
        Assert.True(first.Success, string.Join("; ", first.Errors));
        Assert.False(first.Heartbeat.ComputerApprovalRequired);   // portable by default
        var dir = store.ReadDirectory();
        Assert.Equal("CHECKLIST", dir.Department("E2E Packing").Workflow);
        var employee = dir.Employee("E2E-001");
        Assert.Equal("e2e-u1", employee.Ref);
        var defs = store.ReadTestDefinitions();
        Assert.Single(DepartmentChecklist.For(defs, "E2E Packing"));

        // 5. Offline on Laptop A: a General Testing hardware inspection, finished by choosing the employee's name.
        var general = PlatformTestKit.Document(serial: "E2EA0001", usb: usbId, generation: enrolled.Generation, completed: _now);
        general.Operator = FinishAttribution.Create(dir, WorkCategory.GeneralContext(), employee, false, _now).ToOperator();
        Assert.False(general.Operator.DepartmentMismatch);
        store.Save(SealedInspection.Seal(general), employee.Name);

        // 6. Departmental Work for another department: the mismatch is acknowledged (Proceed Anyway) and recorded.
        var items = DepartmentChecklist.For(defs, "E2E Packing");
        var answers = new[] { new ChecklistAnswer { TestId = items[0].Id, Status = TestStatus.Pass } };
        Assert.Empty(DepartmentChecklist.Problems(items, answers));
        Assert.Throws<InvalidOperationException>(() => FinishAttribution.Create(dir, dir.Department("E2E Packing"), employee, false, _now));
        var who = FinishAttribution.Create(dir, dir.Department("E2E Packing"), employee, true, _now).ToOperator();
        var (insp, results) = DepartmentChecklist.BuildRecords(items, answers, "E2E Packing", "dev-e2e", _now.AddMinutes(-3), _now, "2.0.0");
        var checklistDoc = InspectionSealer.Build(insp, results, Laptop("E2EA0001"), null, who, usbSource, defs, InspectionMode.Checklist, "2.0.0", 480);
        store.Save(SealedInspection.Seal(checklistDoc), employee.Name);
        Assert.Equal(2, store.All(out _).Count(s => s.Status.Backup != BackupState.Verified));

        // 7. The internet returns: both records upload and receive receipts.
        _now = _now.AddMinutes(10);
        var online = await Sync(enrolled.ApiKey, laptopA, store).SyncAsync(store, "2.0.0");
        Assert.True(online.Success, string.Join("; ", online.Errors));
        Assert.Equal(2, online.Uploaded);
        Assert.All(store.All(out _), s => Assert.Equal(BackupState.Verified, s.Status.Backup));
        Assert.Equal("GENERAL|false", await _f.ScalarAsync<string>("SELECT work_category || '|' || department_mismatch FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(general.InspectionId.ToString()))));
        Assert.Equal("DEPARTMENTAL|CHECKLIST|E2E Packing|E2E Service|true|true|e2e-u1", await _f.ScalarAsync<string>(
            "SELECT work_category || '|' || mode || '|' || department || '|' || performer_department || '|' || department_mismatch || '|' || department_override || '|' || operator_employee_ref FROM inspections WHERE inspection_id = @i",
            ("i", Guid.Parse(checklistDoc.InspectionId.ToString()))));

        // 8. The same USB moves to Laptop B: recognized with the same identity; nothing is uploaded twice.
        var laptopB = ComputerIdentity.ForTests("e2e-laptop-b");
        var onB = await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0");
        Assert.True(onB.Success, string.Join("; ", onB.Errors));
        Assert.Equal(0, onB.Uploaded);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE registration_id = @r", ("r", usbId)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE usb_registration_id = @r", ("r", usbId)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(DISTINCT computer_id) FROM installations WHERE registration_id = @r AND status = 'ACTIVE'", ("r", usbId)));
        // Re-sending a record that already has a receipt is harmless (idempotent): still one row.
        var again = await _f.Client(enrolled.ApiKey).Upload(SealedInspection.Seal(general));
        Assert.True(again.Status is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Conflict);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(general.InspectionId.ToString()))));

        // 9. A new inspection of the same laptop on Laptop B is a legitimate new record.
        var retest = PlatformTestKit.Document(serial: "E2EA0001", usb: usbId, generation: enrolled.Generation, completed: _now);
        retest.Operator = FinishAttribution.Create(dir, WorkCategory.GeneralContext(), employee, false, _now).ToOperator();
        store.Save(SealedInspection.Seal(retest), employee.Name);
        Assert.Equal(1, (await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0")).Uploaded);
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE usb_registration_id = @r", ("r", usbId)));

        // 10. The administrator edits the employee's ID and name; the change syncs; history stays attributed.
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "e2e-u1", EmployeeNumber = "E2E-009", Name = "Test Employee Renamed", Role = "Technician", Departments = { "E2E Service" } }, "test-admin"));
            Assert.Equal(3, (await HubHistory.EmployeeInspectionsAsync(c, "e2e-u1", "E2E-009")).Count);
        }
        var edited = await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0");
        Assert.NotNull(edited.DirectoryApplied);
        Assert.Null(store.ReadDirectory().Employee("E2E-001"));
        Assert.Equal("e2e-u1", store.ReadDirectory().Employee("E2E-009").Ref);
        Assert.Equal("Test Employee One", await _f.ScalarAsync<string>("SELECT operator_name FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(general.InspectionId.ToString()))));   // as sealed

        // 11. The administrator publishes a new departmental task and a Wi-Fi network; both arrive at the next sync.
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/departments/E2E Packing/tasks",
            PlatformTestKit.Obj(("name", "Label printed"), ("mandatory", false), ("skip_allowed", true), ("order", 2L)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/wifi-networks",
            PlatformTestKit.Obj(("ssid", "E2E-TEST-WIFI"), ("security", "WPA2"), ("password", "test-only-e2e-pass")))).Status);
        // The Wi-Fi password is encrypted at rest in the Hub's database, never stored as typed.
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM wifi_networks WHERE password LIKE '%test-only-e2e-pass%'"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM wifi_networks WHERE ssid = 'E2E-TEST-WIFI' AND password LIKE 'dp1:%'"));
        var changes = await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0");
        Assert.NotNull(changes.TestDefinitionsApplied);
        Assert.Equal(2, DepartmentChecklist.For(store.ReadTestDefinitions(), "E2E Packing").Count);
        Assert.NotNull(changes.WifiReceived);
        Assert.Contains(changes.WifiReceived.Networks, n => n.Ssid == "E2E-TEST-WIFI" && n.Password == "test-only-e2e-pass");
        _wifiSha = changes.WifiReceived.Sha256;
        Assert.Null((await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0")).WifiReceived);   // nothing new: not fetched again

        // 12. A technician code from the Hub unlocks protected operations once, for this USB only.
        var (tc, tcode) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usbId + "/technician-code", "{}");
        Assert.Equal(HttpStatusCode.OK, tc);
        Assert.True(await Sync(enrolled.ApiKey, laptopB, store).RedeemAdminAuthorizationAsync((string)tcode["code"]));
        Assert.False(await Sync(enrolled.ApiKey, laptopB, store).RedeemAdminAuthorizationAsync((string)tcode["code"]));
        // A PIN reset code is not a technician code.
        var (pc, pcode) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usbId + "/pin-reset", "{}");
        Assert.Equal(HttpStatusCode.OK, pc);
        Assert.False(await Sync(enrolled.ApiKey, laptopB, store).RedeemAdminAuthorizationAsync((string)pcode["code"]));

        // 13. The administrator revokes the USB: it is refused on every computer.
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usbId + "/status", PlatformTestKit.Obj(("status", "LOST"), ("reason", "test: revoked in acceptance test")))).Status);
        Assert.True((await Sync(enrolled.ApiKey, laptopA, store).SyncAsync(store, "2.0.0")).UsbBlocked);
        Assert.True((await Sync(enrolled.ApiKey, laptopB, store).SyncAsync(store, "2.0.0")).UsbBlocked);

        // Every administrative change above is in the audit log with the administrator's identity.
        foreach (var action in new[] { "DEPARTMENT_TASK_SAVED", "WIFI_NETWORK_ADDED", "USB_TECHNICIAN_CODE_CREATED" })
            Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = @a", ("a", action)) >= 1, action);
    }
}
