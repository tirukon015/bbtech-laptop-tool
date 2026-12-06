using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// The whole product path against the real server and database, with two independent USB identities:
/// enrollment → Hardware and Software/QC inspections saved on the USB → offline → sync with receipts →
/// dashboard figures → QR → JSON export → ITMS relay queue → repeat and duplicate handling → format →
/// recovery from the server → cleanup eligibility → credential revocation → analytics accuracy.
/// Simulated USB folders; no physical device and no real ITMS are used.
/// </summary>
public sealed class PlatformEndToEndTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-platform-e2e-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new DateTime(2023, 6, 20, 6, 0, 0, DateTimeKind.Utc);   // 14:00 in Kuala Lumpur, its own month
    public PlatformEndToEndTests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");
    private PlatformSyncClient Client(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now);

    private async Task<(string Id, EnrollmentResult Enrolled, UsbRecordStore Store)> EnrolledUsb(string label, string folder)
    {
        var (s, reg) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", label), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.OK, s);
        string id = (string)reg["registration_id"];
        var (cs, code) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + id + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "1.7.0", _f.Factory.CreateClient());
        var store = new UsbRecordStore(Path.Combine(_dir, folder), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = enrolled.RegistrationId, Generation = enrolled.Generation, Label = enrolled.Label });
        return (id, enrolled, store);
    }

    private SealedInspection Inspect(string usb, int gen, string serial, string mode, DateTime at, string op = "Employee A", string fail = null) =>
        SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usb, generation: gen, mode: mode, completed: at, op: op, failTest: fail));

    private async Task<Dictionary<string, object>> Figures(string from, string to)
    {
        var (s, b) = await Admin().Send(HttpMethod.Get, "/v2/admin/dashboard/summary?period=custom&from=" + from + "&to=" + to);
        Assert.Equal(HttpStatusCode.OK, s);
        return b["figures"].M();
    }

    [Fact]
    public async Task TwoUsbs_FromEnrollmentToRecovery_EveryStepVerified()
    {
        // 1. New USB enrollment (two independent identities, each with its own credential).
        var a = await EnrolledUsb("Bench A", "usb-a");
        var b = await EnrolledUsb("Bench B", "usb-b");
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(2, a.Enrolled.Generation);   // registration created generation 1; the code issued generation 2
        var syncA = Client(a.Enrolled.ApiKey);
        var syncB = Client(b.Enrolled.ApiKey);

        // 2-4. Hardware and Software/QC inspections, sealed and saved on the USB.
        var day = _now.AddHours(-3);
        var hwA1 = a.Store.Save(Inspect(a.Id, 2, "E2E-LAP-001", InspectionMode.Hardware, day, "Employee A", fail: "Keyboard"), "Employee A");
        var qcA1 = a.Store.Save(Inspect(a.Id, 2, "E2E-LAP-001", InspectionMode.SoftwareQc, day.AddMinutes(30), "Employee Q"), "Employee Q");
        var hwB1 = b.Store.Save(Inspect(b.Id, 2, "E2E-LAP-002", InspectionMode.Hardware, day.AddMinutes(5), "Employee B"), "Employee B");
        Assert.Equal(InspectionOutcome.Failed, hwA1.Record.Document.Outcome);
        Assert.All(new[] { hwA1, qcA1, hwB1 }, s => Assert.Equal(BackupState.NotBackedUp, s.Status.Backup));

        // 5. Offline: nothing is lost, nothing is claimed.
        var offline = await new PlatformSyncClient("http://127.0.0.1:1", a.Enrolled.ApiKey, new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, () => _now).SyncAsync(a.Store, "1.7.0");
        Assert.False(offline.Reachable);
        Assert.Equal(2, a.Store.PendingBackup().Count);

        // 9. QR generated offline from the sealed record: same request id, no credentials, recorded as an event.
        var qr = RecordHandover.QrPayload(hwA1.Record);
        Assert.Equal(hwA1.Record.Document.ItmsRequestId, qr.RequestId);
        Assert.DoesNotContain(a.Enrolled.ApiKey, qr.Json);
        Assert.DoesNotContain("api_key", qr.Json);
        hwA1.Ledger.RecordQrGenerated(_now, "Employee A");
        a.Store.SaveLedger(hwA1);

        // 6-7. Sync and server backup receipts, verified against each record's hash.
        var passA = await syncA.SyncAsync(a.Store, "1.7.0");
        var passB = await syncB.SyncAsync(b.Store, "1.7.0");
        Assert.True(passA.Success, string.Join("; ", passA.Errors));
        Assert.True(passB.Success, string.Join("; ", passB.Errors));
        Assert.Equal(2, passA.Uploaded);
        Assert.Equal(1, passB.Uploaded);
        Assert.All(a.Store.All(out _).Concat(b.Store.All(out _)), s => Assert.Equal(BackupState.Verified, s.Status.Backup));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspection_events WHERE inspection_id = @i AND type = 'QR_GENERATED'", ("i", Guid.Parse(hwA1.Record.InspectionId.ToString()))));

        // 12. Repeat inspection of the same laptop: a new inspection id is a new inspection, not a duplicate.
        var hwA2 = a.Store.Save(Inspect(a.Id, 2, "E2E-LAP-001", InspectionMode.Hardware, day.AddHours(1), "Employee A"), "Employee A");
        Assert.Equal(1, (await syncA.SyncAsync(a.Store, "1.7.0")).Uploaded);

        // 13. Duplicate upload of the same inspection: accepted idempotently, stored once.
        var (dupStatus, dup) = await _f.Client(a.Enrolled.ApiKey).Upload(hwA2.Record);
        Assert.True(dupStatus is HttpStatusCode.OK or HttpStatusCode.Created, "duplicate upload → " + dupStatus);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(hwA2.Record.InspectionId.ToString()))));
        Assert.Equal(0, (await syncA.SyncAsync(a.Store, "1.7.0")).Uploaded);

        // 8 and 18. Dashboard figures: 4 inspections, 2 unique laptops, 1 repeat; per USB; lists match figures.
        string d = "2023-06-20";
        var fig = await Figures(d, d);
        Assert.Equal(4L, fig["total_inspections"]);
        Assert.Equal(2L, fig["unique_laptops"]);
        Assert.Equal(3L, fig["hardware_inspections"]);
        Assert.Equal(1L, fig["software_qc_inspections"]);
        Assert.Equal(1L, fig["failed"]);
        Assert.Equal(2L, fig["repeat_inspections"]);   // verified inspections 4 − unique laptops 2
        var (ls, list) = await Admin().Send(HttpMethod.Get, "/v2/admin/dashboard/list?period=custom&from=" + d + "&to=" + d + "&figure=total_inspections");
        Assert.Equal(HttpStatusCode.OK, ls);
        Assert.Equal(4, list["rows"].L().Count);
        var (us, usbs) = await Admin().Send(HttpMethod.Get, "/v2/admin/dashboard/usbs?period=custom&from=" + d + "&to=" + d);
        var rowA = usbs["usbs"].L().Select(x => x.M()).Single(r => (string)r["registration_id"] == a.Id);
        Assert.Equal(3L, rowA["inspections"]);
        Assert.Equal(1L, rowA["unique_laptops"]);

        // 10. Complete JSON export: versioned, carries the record, its hash and the delivery state at export time.
        var stored = a.Store.Latest(hwA1.Record.InspectionId);
        var export = LenientJson.ParseObject(RecordHandover.ExportJson(stored, _now, "Employee A"));
        Assert.Equal(RecordHandover.ExportFormat, export["format"]);
        Assert.Equal(hwA1.Record.Sha256, export["sha256"]);
        Assert.Equal(false, export["itms_import_verified"]);
        string exportText = CanonicalJson.Write(export);
        Assert.Contains(hwA1.Record.InspectionId.ToString(), exportText);
        Assert.Contains(a.Id, exportText);
        Assert.Contains("E2E-LAP-001", exportText);
        Assert.DoesNotContain(a.Enrolled.ApiKey, exportText);

        // 11. ITMS through the relay only: queued on the server, never claimed by the USB.
        var (queued, relayOn, message) = await syncA.RequestItmsAsync(qcA1.Record.InspectionId, "Employee Q");
        Assert.True(queued);
        Assert.False(relayOn);
        Assert.Contains("nothing has been sent", message);
        await syncA.SyncAsync(a.Store, "1.7.0");
        Assert.Equal(ItmsState.NotSubmitted, a.Store.Latest(qcA1.Record.InspectionId).Status.Itms);

        // 16. Cleanup eligibility: only backed-up records past retention leave the USB; a pending one stays.
        var pendingOld = b.Store.Save(Inspect(b.Id, 2, "E2E-LAP-009", InspectionMode.Hardware, _now.AddDays(-60), "Employee B"), "Employee B");
        _now = _now.AddDays(45);
        var dry = b.Store.Cleanup(new RetentionPolicy { KeepDays = 30 }, dryRun: true);
        Assert.Contains(dry.Removed, r => r.Contains(hwB1.Record.InspectionId.ToString()));
        Assert.DoesNotContain(dry.Removed, r => r.Contains(pendingOld.Record.InspectionId.ToString()));
        Assert.True(File.Exists(pendingOld.RecordPath));

        // 14. Formatting simulation for USB A: the pre-format check says nothing would be lost, then it is erased.
        var before = a.Store.FormatReadiness();
        Assert.Equal(0, before.NotBackedUp);
        Assert.True(before.SafeToFormat);
        Assert.True(await syncA.ReportUsbEventAsync("FORMAT_PREPARED", before.TotalRecords + " records, all backed up"));
        Directory.Delete(a.Store.Root, true);

        // 15 and 17. Recovery: a new code re-enrolls the same USB id with a new credential; the old key stops;
        // the history comes back from the server, hash-checked.
        var (cs2, code2) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + a.Id + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs2);
        var again = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code2["code"], "1.7.0", _f.Factory.CreateClient());
        Assert.Equal(a.Id, again.RegistrationId.ToString());
        Assert.Equal(3, again.Generation);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client(a.Enrolled.ApiKey).Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);
        var fresh = new UsbRecordStore(Path.Combine(_dir, "usb-a-recovered"), () => _now);
        fresh.WriteRegistration(new UsbRegistrationInfo { RegistrationId = again.RegistrationId, Generation = again.Generation });
        var newClient = Client(again.ApiKey);
        var report = await UsbRecovery.RestoreHistoryAsync(newClient, fresh);
        Assert.Equal(3, report.OnServer);
        Assert.Equal(3, report.Restored);
        Assert.Empty(report.Problems);
        Assert.Equal(new[] { hwA1.Record.Sha256, qcA1.Record.Sha256, hwA2.Record.Sha256 }.OrderBy(x => x), fresh.All(out _).Select(s => s.Record.Sha256).OrderBy(x => x));
        Assert.Equal(0, (await UsbRecovery.RestoreHistoryAsync(newClient, fresh)).Restored);   // running it again changes nothing
        Assert.True(await newClient.ReportUsbEventAsync("RECORDS_RESTORED", report.Summary));

        // 17 (admin revocation). Revoking B's credential stops it at once; B's records stay on the server.
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + b.Id + "/reissue", PlatformTestKit.Obj(("reason", "revoked in test")))).Status);
        var blocked = await syncB.SyncAsync(b.Store, "1.7.0");
        Assert.True(blocked.UsbBlocked);
        Assert.True(File.Exists(pendingOld.RecordPath));                                // nothing local is deleted when blocked
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE usb_registration_id = @u", ("u", b.Id)));

        // The Hub's history shows formatting and recovery for USB A.
        var (es, ev) = await Admin().Send(HttpMethod.Get, "/v2/admin/usb/" + a.Id + "/events");
        var types = ev["events"].L().Select(e => (string)e.M()["type"]).ToList();
        Assert.Contains("FORMAT_PREPARED", types);
        Assert.Contains("RECORDS_RESTORED", types);
        Assert.Contains("REISSUED", types);

        // 18. Figures are unchanged by recovery (restoring is not inspecting).
        var after = await Figures(d, d);
        Assert.Equal(4L, after["total_inspections"]);
        Assert.Equal(2L, after["unique_laptops"]);
    }
}
