using System.Net;
using System.Text;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Builds sealed inspections and talks to the v2 API the way the desktop tool does.</summary>
public static class PlatformTestKit
{
    public static readonly DateTime T0 = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc);

    public static InspectionDocument Document(string serial = "PF3ABCDE", string usb = null, int generation = 1, string mode = InspectionMode.Hardware,
        DateTime? completed = null, string op = "Employee A", string manufacturer = "LENOVO", string failTest = null)
    {
        var set = TestDefinitionSet.BuiltIn();
        var done = completed ?? T0.AddMinutes(12);
        string dept = mode == InspectionMode.Hardware ? Departments.Hardware : Departments.Qc;
        var doc = new InspectionDocument
        {
            InspectionId = InspectionId.New(), Mode = mode,
            StartedAt = RecordTime.Utc(done.AddMinutes(-12)), CompletedAt = RecordTime.Utc(done), UtcOffsetMinutes = 480, ToolVersion = "1.7.0",
            Usb = usb == null ? null : new UsbSource(UsbRegistrationId.Parse(usb), generation),
            TestDefinitionsVersion = set.Version, TestDefinitionsSha256 = set.Sha256,
            Operator = new OperatorAttribution { EmployeeId = "E-1", Name = op, Department = dept, ExpectedDepartment = dept },
            Laptop = new LaptopInfo { Manufacturer = manufacturer, Model = "ThinkPad T14 Gen 3", SerialNumber = serial, Hostname = "DESKTOP-X" }.DeriveIdentity(),
        };
        foreach (var d in set.ForDepartment(dept))
        {
            var r = RecordTestResult.For(d, dept);
            r.Status = d.Id == failTest ? TestStatus.Fail : TestStatus.Pass;
            r.CompletedAt = RecordTime.Utc(done);
            doc.Tests.Add(r);
        }
        var inv = new TechnicalInventory { CapturedAt = done };
        inv.Add("storage", "Samsung PM9A1", "NVMe identify").Set("bus_type", "NVMe").SetUnknown("percentage_used", UnknownReason.ReadFailed);
        doc.Components = InventoryMapper.FromTechnicalInventory(inv);
        return doc;
    }

    public static async Task<(HttpStatusCode Status, Dictionary<string, object> Body)> Send(this HttpClient http, HttpMethod method, string url, string json = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        var resp = await http.SendAsync(req);
        string text = await resp.Content.ReadAsStringAsync();
        Dictionary<string, object> body = null;
        try { body = LenientJson.ParseObject(text); } catch (FormatException) { }
        return (resp.StatusCode, body);
    }

    public static Task<(HttpStatusCode Status, Dictionary<string, object> Body)> Upload(this HttpClient http, SealedInspection s) =>
        http.Send(HttpMethod.Post, "/v2/inspections", s.ToEnvelopeJson());

    private static int _usbNumber;

    public static string Obj(params (string, object)[] kv) => CanonicalJson.Write(kv.ToDictionary(x => x.Item1, x => x.Item2));

    /// <summary>Registers a USB through the admin API and returns its id and a client using its key.</summary>
    /// <remarks>
    /// 2.15.0: a name belongs to one USB in use, so every test USB gets a name of its own: the default name is numbered,
    /// and a name another test of the same class already used gets a number added.
    /// </remarks>
    public static async Task<(string Id, string Key, HttpClient Http)> NewUsb(this ApiFixture f, string label = null, string department = "Hardware")
    {
        label ??= "Bench " + Interlocked.Increment(ref _usbNumber);
        var (status, body) = await f.Client(f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb", Obj(("label", label), ("department", department)));
        if (status == HttpStatusCode.Conflict && (string)body["error"] == UsbRegistry.AlreadyRegisteredCode)
            (status, body) = await f.Client(f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb", Obj(("label", label + " #" + Interlocked.Increment(ref _usbNumber)), ("department", department)));
        Assert.Equal(HttpStatusCode.OK, status);
        string key = (string)body["api_key"];
        return ((string)body["registration_id"], key, f.Client(key));
    }

    private sealed class AcceptingItms : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{}") });   // what ITMS answers to the empty test request once it accepted the key
    }

    /// <summary>
    /// 2.12.0: a USB is activated only with an ITMS website. Makes the connection every Hub is installed with ("itms")
    /// usable, the way a Super Admin does: address and key (made-up test values), a test (answered here, nothing leaves
    /// the process), then switched on. Returns its code.
    /// </summary>
    public static async Task<string> ItmsWebsite(this ApiFixture f)
    {
        var boss = new ServerUser { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
        await using var c = await f.Db.OpenAsync();
        if (await f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = 'itms'")) return "itms";
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", "test-only-itms-key-0123456789abcd", boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, boss)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", new HttpClient(new AcceptingItms()), boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "itms", true, boss)).Status);
        return "itms";
    }

    public static Dictionary<string, object> M(this object o) => (Dictionary<string, object>)o;
    public static List<object> L(this object o) => (List<object>)o;
}

public sealed class PlatformApiTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public PlatformApiTests(ApiFixture f) { _f = f; }

    [Fact]
    public async Task RegisteringUsbs_GivesSequentialApplicationIds_AndAKeyShownOnce()
    {
        var a = await _f.NewUsb();
        var b = await _f.NewUsb();
        Assert.Matches("^BBT-USB-[0-9]{4}$", a.Id);
        Assert.Equal(UsbRegistrationId.Parse(a.Id).Number + 1, UsbRegistrationId.Parse(b.Id).Number);
        Assert.NotEqual(a.Key, b.Key);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM workstations WHERE key_hash = @k", ("k", a.Key))); // only the hash is stored

        var (status, hb) = await a.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat",
            PlatformTestKit.Obj(("app_version", "1.7.0"), ("storage_total_bytes", 64_000_000_000L), ("storage_free_bytes", 60_000_000_000L), ("local_records", 3L), ("pending_records", 1L)));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(a.Id, hb["registration_id"]);
        Assert.Equal(1L, hb["generation"]);
        Assert.Equal("ACTIVE", hb["status"]);
        Assert.Equal(60_000_000_000L, await _f.ScalarAsync<long>("SELECT storage_free_bytes FROM usb_devices WHERE registration_id = @r", ("r", a.Id)));

        var (plain, _) = await _f.Client(_f.WorkstationKey).Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.NotFound, plain); // a key that is not a registered USB
        var (anon, _) = await _f.Client().Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.Unauthorized, anon);
        var (notAdmin, _) = await a.Http.Send(HttpMethod.Post, "/v2/admin/usb", "{}");
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin);
    }

    [Fact]
    public async Task Upload_ReturnsAReceiptThatTheClientLedgerAccepts_AndIsIdempotent()
    {
        var usb = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "IDEMPOTENT1", usb: usb.Id));

        var (status, r) = await usb.Http.Upload(s);
        Assert.Equal(HttpStatusCode.Created, status);
        var receipt = new BackupReceipt { ReceiptId = (string)r["receipt_id"], InspectionId = (string)r["inspection_id"], Revision = (int)(long)r["revision"], Sha256 = (string)r["sha256"], StoredAt = (string)r["stored_at"] };
        var ledger = new DeliveryLedger(s);
        Assert.True(ledger.RecordBackupReceipt(receipt, DateTime.UtcNow));
        Assert.Equal(BackupState.Verified, ledger.Status().Backup);

        // Sent five more times (lost replies, retries): still one record, same receipt.
        for (int i = 0; i < 5; i++)
        {
            var (again, r2) = await usb.Http.Upload(s);
            Assert.Equal(HttpStatusCode.OK, again);
            Assert.Equal(r["receipt_id"], r2["receipt_id"]);
            Assert.Equal(true, r2["duplicate"]);
        }
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString()))));
        Assert.Equal(s.RecordJson, await _f.ScalarAsync<string>("SELECT record_json FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString()))));
    }

    [Fact]
    public async Task TamperedOrMalformedUploads_AreRefused_AndNothingIsStored()
    {
        var usb = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "TAMPER0001", usb: usb.Id));
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM inspections");

        var (a, body) = await usb.Http.Send(HttpMethod.Post, "/v2/inspections", s.ToEnvelopeJson().Replace("Employee A", "Employee Z"));
        Assert.Equal(HttpStatusCode.BadRequest, a);
        Assert.Equal("INVALID_RECORD", body["error"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/inspections", "not json")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/inspections", "{}")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client().Upload(s)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client("bbt_wrong").Upload(s)).Status);
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections"));
    }

    [Fact]
    public async Task SameIdWithDifferentContent_IsAConflict_NotAnOverwrite()
    {
        var usb = await _f.NewUsb();
        var doc = PlatformTestKit.Document(serial: "CONFLICT01", usb: usb.Id);
        var first = SealedInspection.Seal(doc);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(first)).Status);

        doc.Notes = "edited afterwards";
        var (status, body) = await usb.Http.Upload(SealedInspection.Seal(doc));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("REVISION_CONFLICT", body["error"]);
        Assert.Equal(first.Sha256, await _f.ScalarAsync<string>("SELECT sha256 FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(first.InspectionId.ToString()))));
    }

    [Fact]
    public async Task Correction_IsStoredAsANewRevision_AndTheOriginalStays()
    {
        var usb = await _f.NewUsb();
        var r1 = SealedInspection.Seal(PlatformTestKit.Document(serial: "REVISION01", usb: usb.Id));
        var draft = r1.Revise("Battery result was entered wrongly");
        draft.Tests.Single(t => t.TestId == "Battery").Status = TestStatus.Fail;
        var r2 = SealedInspection.Seal(draft);
        Guid id = Guid.Parse(r1.InspectionId.ToString());

        var (early, e) = await usb.Http.Upload(r2);
        Assert.Equal(HttpStatusCode.Conflict, early);
        Assert.Equal("PREVIOUS_REVISION_MISSING", e["error"]);

        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(r1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(r2)).Status);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", id)));
        Assert.Equal(2, await _f.ScalarAsync<int>("SELECT revision FROM inspections WHERE inspection_id = @i AND is_latest", ("i", id)));
        Assert.Equal(r1.RecordJson, await _f.ScalarAsync<string>("SELECT record_json FROM inspections WHERE inspection_id = @i AND revision = 1", ("i", id)));
        Assert.Equal("FAILED", await _f.ScalarAsync<string>("SELECT outcome FROM inspections WHERE inspection_id = @i AND is_latest", ("i", id)));
        // The correction is not sent to ITMS on its own: it would create a second ITMS request.
        Assert.Equal("HELD", await _f.ScalarAsync<string>("SELECT state FROM itms_outbox WHERE inspection_id = @i AND revision = 2", ("i", id)));

        var other = r1.Revise("unrelated"); other.SupersedesSha256 = new string('a', 64); other.Revision = 3;
        var (bad, b) = await usb.Http.Upload(SealedInspection.Seal(other));
        Assert.Equal(HttpStatusCode.Conflict, bad);
        Assert.Equal("SUPERSEDES_MISMATCH", b["error"]);
    }

    [Fact]
    public async Task ARecordCanOnlyBeUploadedByTheUsbItNames()
    {
        var a = await _f.NewUsb();
        var b = await _f.NewUsb();
        var madeOnA = SealedInspection.Seal(PlatformTestKit.Document(serial: "OWNERSHIP1", usb: a.Id));

        var (status, body) = await b.Http.Upload(madeOnA);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("USB_MISMATCH", body["error"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.WorkstationKey).Upload(madeOnA)).Status);
        Assert.Equal(HttpStatusCode.Created, (await a.Http.Upload(madeOnA)).Status);

        // An admin workstation may import a record for any registered USB (recovery), but not for an unknown one.
        var forB = SealedInspection.Seal(PlatformTestKit.Document(serial: "OWNERSHIP2", usb: b.Id));
        Assert.Equal(HttpStatusCode.Created, (await _f.Client(_f.AdminKey).Upload(forB)).Status);
        var unknown = SealedInspection.Seal(PlatformTestKit.Document(serial: "OWNERSHIP3", usb: "BBT-USB-9999"));
        Assert.Equal((HttpStatusCode)422, (await _f.Client(_f.AdminKey).Upload(unknown)).Status);

        // A record made before the USB was registered carries no USB id and is stored as such.
        var unregistered = SealedInspection.Seal(PlatformTestKit.Document(serial: "OWNERSHIP4"));
        Assert.Equal(HttpStatusCode.Created, (await _f.Client(_f.WorkstationKey).Upload(unregistered)).Status);
        Assert.True(await _f.ScalarAsync<bool>("SELECT usb_registration_id IS NULL FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(unregistered.InspectionId.ToString()))));
    }

    [Fact]
    public async Task SuspendedUsbCannotUpload_AndReissuingStartsANewGenerationWithANewKey()
    {
        var usb = await _f.NewUsb();
        var admin = _f.Client(_f.AdminKey, "touhidul");
        var beforeFormat = SealedInspection.Seal(PlatformTestKit.Document(serial: "GENERATION1", usb: usb.Id, generation: 1));

        Assert.Equal(HttpStatusCode.OK, (await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "SUSPENDED"), ("reason", "audit")))).Status);
        var (suspended, body) = await usb.Http.Upload(beforeFormat);
        Assert.Equal(HttpStatusCode.Forbidden, suspended);
        Assert.Equal("USB_NOT_ACTIVE", body["error"]);
        await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "ACTIVE")));

        var (ok, re) = await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/reissue", PlatformTestKit.Obj(("reason", "formatted")));
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal(usb.Id, re["registration_id"]);           // the registration id survives formatting
        Assert.Equal(2L, re["generation"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await usb.Http.Upload(beforeFormat)).Status); // old key is dead

        var gen2 = _f.Client((string)re["api_key"]);
        Assert.Equal(HttpStatusCode.Created, (await gen2.Upload(beforeFormat)).Status);          // an older generation's record is still accepted
        var future = SealedInspection.Seal(PlatformTestKit.Document(serial: "GENERATION2", usb: usb.Id, generation: 3));
        Assert.Equal(HttpStatusCode.Forbidden, (await gen2.Upload(future)).Status);              // a generation that does not exist yet is not

        await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "LOST")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await gen2.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", usb.Id)) >= 5);
    }

    [Fact]
    public async Task OneLaptopInspectedManyTimes_IsOneLaptop_AndUnverifiedLaptopsAreNeverMerged()
    {
        var a = await _f.NewUsb();
        var b = await _f.NewUsb();
        await a.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "UNIQ-12345", usb: a.Id)));
        await a.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "uniq12345", usb: a.Id, manufacturer: "Lenovo")));
        await b.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "UNIQ12345", usb: b.Id, mode: InspectionMode.SoftwareQc)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM laptops WHERE identity_key = 'serial:LENOVO:UNIQ12345'"));
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections i JOIN laptops l USING (laptop_id) WHERE l.identity_key = 'serial:LENOVO:UNIQ12345'"));

        // Same serial from another maker is another laptop.
        await a.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "UNIQ12345", usb: a.Id, manufacturer: "HP")));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM laptops WHERE identity_key LIKE 'serial:%:UNIQ12345'"));

        long laptopsBefore = await _f.ScalarAsync<long>("SELECT count(*) FROM laptops");
        var u1 = SealedInspection.Seal(PlatformTestKit.Document(serial: "Default string", usb: a.Id));
        var u2 = SealedInspection.Seal(PlatformTestKit.Document(serial: "Default string", usb: a.Id));
        await a.Http.Upload(u1); await a.Http.Upload(u2);
        Assert.Equal(laptopsBefore, await _f.ScalarAsync<long>("SELECT count(*) FROM laptops"));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE laptop_id IS NULL AND identity_method = 'UNVERIFIED' AND inspection_id IN (@a, @b)",
            ("a", Guid.Parse(u1.InspectionId.ToString())), ("b", Guid.Parse(u2.InspectionId.ToString()))));
    }

    [Fact]
    public async Task ReportingDay_IsTheKualaLumpurDay_NotTheUtcDay()
    {
        var usb = await _f.NewUsb();
        // 17:30 UTC on 5 December is 01:30 on 6 December in Kuala Lumpur.
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "MIDNIGHT01", usb: usb.Id, completed: new DateTime(2026, 12, 5, 17, 30, 0, DateTimeKind.Utc)));
        await usb.Http.Upload(s);
        Assert.Equal("2026-12-06", await _f.ScalarAsync<string>("SELECT local_date::text FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString()))));
    }

    [Fact]
    public async Task Status_ShowsEachDeliveryStateSeparately_AndNeverClaimsItmsFromABackup()
    {
        var usb = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "STATUS0001", usb: usb.Id));
        string id = s.InspectionId.ToString();
        Assert.Equal(HttpStatusCode.NotFound, (await usb.Http.Send(HttpMethod.Get, "/v2/inspections/" + id)).Status);
        await usb.Http.Upload(s);

        string at = RecordTime.Utc(PlatformTestKit.T0.AddMinutes(20));
        string events = CanonicalJson.Write(new Dictionary<string, object> { ["events"] = new List<object> {
            new Dictionary<string, object> { ["type"] = "SAVED_ON_USB", ["at"] = at, ["actor"] = "Employee A" },
            new Dictionary<string, object> { ["type"] = "QR_GENERATED", ["at"] = at, ["actor"] = "Employee A" },
            new Dictionary<string, object> { ["type"] = "JSON_EXPORTED", ["at"] = at, ["actor"] = "Employee A", ["reference"] = "inspection.json" } } });
        var (e1, added) = await usb.Http.Send(HttpMethod.Post, "/v2/inspections/" + id + "/revisions/1/events", events);
        Assert.Equal(HttpStatusCode.OK, e1);
        Assert.Equal(3L, added["added"]);
        Assert.Equal(0L, (await usb.Http.Send(HttpMethod.Post, "/v2/inspections/" + id + "/revisions/1/events", events)).Body["added"]); // a retry adds nothing

        // A client cannot report server or ITMS facts.
        string forged = CanonicalJson.Write(new Dictionary<string, object> { ["events"] = new List<object> {
            new Dictionary<string, object> { ["type"] = "ITMS_SYSTEM_ACCEPTED", ["at"] = at, ["actor"] = "x" } } });
        Assert.Equal(HttpStatusCode.BadRequest, (await usb.Http.Send(HttpMethod.Post, "/v2/inspections/" + id + "/revisions/1/events", forged)).Status);

        var (status, body) = await usb.Http.Send(HttpMethod.Get, "/v2/inspections/" + id);
        Assert.Equal(HttpStatusCode.OK, status);
        var rev = body["revisions"].L().Single().M();
        Assert.Equal(s.Sha256, rev["sha256"]);
        Assert.Equal(true, rev["saved_on_usb"]);
        Assert.Equal(BackupState.Verified, rev["backup"]);
        Assert.Equal(1L, rev["qr_generated"]);
        Assert.Equal(1L, rev["json_exported"]);
        var itms = rev["itms"].M();
        Assert.Equal(ItmsState.NotSubmitted, itms["state"]);
        Assert.Equal(false, itms["system_accepted"]);
        Assert.Equal(s.Document.ItmsRequestId, itms["request_id"]);

        var (many, mb) = await usb.Http.Send(HttpMethod.Post, "/v2/inspections/status",
            CanonicalJson.Write(new Dictionary<string, object> { ["inspection_ids"] = new List<object> { id, InspectionId.New().ToString() } }));
        Assert.Equal(HttpStatusCode.OK, many);
        Assert.Single(mb["inspections"].L());
        Assert.Single(mb["unknown"].L());
    }

    [Fact]
    public async Task StoredRecordCanBeReadBackIntact_ByItsOwnUsbOrAnAdmin_ButNotByAnotherUsb()
    {
        var a = await _f.NewUsb();
        var b = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: "RECOVER001", usb: a.Id));
        await a.Http.Upload(s);
        string url = "/v2/inspections/" + s.InspectionId + "/revisions/1/record";

        var resp = await a.Http.GetAsync(url);
        var restored = SealedInspection.Open(await resp.Content.ReadAsStringAsync());
        Assert.Equal(s.Sha256, restored.Sha256);
        Assert.Equal(s.RecordJson, restored.RecordJson);

        Assert.Equal(HttpStatusCode.Forbidden, (await b.Http.Send(HttpMethod.Get, url)).Status);
        Assert.Equal(HttpStatusCode.OK, (await _f.Client(_f.AdminKey).Send(HttpMethod.Get, url)).Status);

        var (ms, manifest) = await a.Http.Send(HttpMethod.Get, "/v2/usb/inspections");
        Assert.Equal(HttpStatusCode.OK, ms);
        Assert.Equal(1L, manifest["total"]);
        Assert.Equal(s.Sha256, manifest["records"].L().Single().M()["sha256"]);
        Assert.Equal(0L, (await b.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Body["total"]);
    }

    [Fact]
    public async Task ItmsQueue_FollowsTheSettings_AndSendOnRequestOnlyQueues()
    {
        var usb = await _f.NewUsb();
        var hw = SealedInspection.Seal(PlatformTestKit.Document(serial: "QUEUE00001", usb: usb.Id));
        var qc = SealedInspection.Seal(PlatformTestKit.Document(serial: "QUEUE00002", usb: usb.Id, mode: InspectionMode.SoftwareQc));
        await usb.Http.Upload(hw); await usb.Http.Upload(qc);
        Assert.Equal("PENDING", await _f.ScalarAsync<string>("SELECT state FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(hw.InspectionId.ToString()))));
        Assert.Equal("HELD", await _f.ScalarAsync<string>("SELECT state FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(qc.InspectionId.ToString()))));

        var (status, body) = await usb.Http.Send(HttpMethod.Post, "/v2/inspections/" + qc.InspectionId + "/itms", PlatformTestKit.Obj(("requested_by", "Employee A")));
        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Equal(true, body["queued"]);
        Assert.Equal(false, body["relay_enabled"]); // queued is all that happened; nothing was sent
        Assert.Equal("PENDING", await _f.ScalarAsync<string>("SELECT state FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(qc.InspectionId.ToString()))));
        Assert.Equal("RELAY_ON_REQUEST", await _f.ScalarAsync<string>("SELECT path FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(qc.InspectionId.ToString()))));

        var st = (await usb.Http.Send(HttpMethod.Get, "/v2/inspections/" + qc.InspectionId)).Body["revisions"].L().Single().M()["itms"].M();
        Assert.Equal(ItmsState.NotSubmitted, st["state"]);
        Assert.Equal(HttpStatusCode.NotFound, (await usb.Http.Send(HttpMethod.Post, "/v2/inspections/" + InspectionId.New() + "/itms", "{}")).Status);
    }

    [Fact]
    public async Task TestDefinitions_ArePublishedAsNewVersions_AndOldVersionsStayReadable()
    {
        var http = _f.Client(_f.WorkstationKey);
        var admin = _f.Client(_f.AdminKey, "touhidul");
        var current = TestDefinitionSet.FromJson(await (await http.GetAsync("/v2/test-definitions")).Content.ReadAsStringAsync());
        Assert.Equal(TestDefinitionSet.BuiltIn().Sha256, current.Sha256);

        var edited = TestDefinitionSet.FromJson(current.ToJson());
        edited.Definitions.Single(d => d.Id == "SoftwareDrivers").Instructions = "Open Device Manager and check for warnings.";
        var (status, body) = await admin.Send(HttpMethod.Put, "/v2/admin/test-definitions", edited.ToJson());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2L, body["version"]);

        var v2 = TestDefinitionSet.FromJson(await (await http.GetAsync("/v2/test-definitions")).Content.ReadAsStringAsync());
        Assert.Equal(2, v2.Version);
        Assert.Equal(2, v2.Find("SoftwareDrivers").Version);
        var v1 = TestDefinitionSet.FromJson(await (await http.GetAsync("/v2/test-definitions?version=1")).Content.ReadAsStringAsync());
        Assert.Equal("", v1.Find("SoftwareDrivers").Instructions);

        // An edit made from the old version is refused instead of silently overwriting version 2.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Send(HttpMethod.Put, "/v2/admin/test-definitions", edited.ToJson())).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.Send(HttpMethod.Put, "/v2/admin/test-definitions", v2.ToJson())).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Send(HttpMethod.Put, "/v2/admin/test-definitions", "{}")).Status);

        // An inspection made with version 1 is still accepted after version 2 exists.
        var usb = await _f.NewUsb();
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "OLDDEFS001", usb: usb.Id)))).Status);
    }
}
