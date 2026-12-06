using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// The desktop tool's USB store and sync client against the real server and database:
/// save on USB → sync → verified receipt → events → cleanup → format → recover from the server.
/// </summary>
public sealed class UsbSyncEndToEndTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-e2e-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = DateTime.UtcNow;

    public UsbSyncEndToEndTests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private PlatformSyncClient Client(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now);

    private SealedInspection NewRecord(string usbId, int generation, string serial, DateTime completed) =>
        SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usbId, generation: generation, completed: completed));

    [Fact]
    public async Task FullCycle_SaveSyncCleanupFormatRecover()
    {
        var usb = await _f.NewUsb("Bench E2E");
        var store = new UsbRecordStore(Path.Combine(_dir, "usb"), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.Parse(usb.Id), Generation = 1 });
        var sync = Client(usb.Key);

        // Three inspections made offline, one of them corrected afterwards.
        var old = store.Save(NewRecord(usb.Id, 1, "E2E-OLD-001", _now.AddDays(-40)), "Employee A");
        var recent = store.Save(NewRecord(usb.Id, 1, "E2E-NEW-001", _now.AddHours(-1)), "Employee A");
        var original = store.Save(NewRecord(usb.Id, 1, "E2E-COR-001", _now.AddHours(-2)), "Employee A");
        store.Save(SealedInspection.Seal(original.Record.Revise("wrong keyboard result")), "Employee A");
        recent.Ledger.RecordQrGenerated(_now, "Employee A");
        store.SaveLedger(recent);

        var pass = await sync.SyncAsync(store, "1.7.0");
        Assert.True(pass.Success, string.Join("; ", pass.Errors));
        Assert.Equal(4, pass.Uploaded);
        Assert.All(store.All(out _), s => Assert.Equal(BackupState.Verified, s.Status.Backup));
        Assert.True(pass.EventsReported > 0, "events reported: " + pass.EventsReported);
        Assert.Single(pass.Cleanup.Removed);                  // only the 40-day-old, backed-up record
        Assert.False(File.Exists(old.RecordPath));

        // The server saw the local events, including the QR, and the cleanup.
        Guid recentId = Guid.Parse(recent.Record.InspectionId.ToString());
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspection_events WHERE inspection_id = @i AND type = 'QR_GENERATED'", ("i", recentId)));
        var second = await sync.SyncAsync(store, "1.7.0");
        Assert.True(second.Success);
        Assert.Equal(0, second.Uploaded);                      // nothing is sent twice
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspection_events WHERE inspection_id = @i AND type = 'LOCAL_COPY_CLEANED'",
            ("i", Guid.Parse(old.Record.InspectionId.ToString()))));
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT local_records::bigint FROM usb_devices WHERE registration_id = @r", ("r", usb.Id))); // reported at the second heartbeat

        // The USB is formatted: everything local is gone. An admin reissues it as generation 2.
        Directory.Delete(store.Root, true);
        var (status, re) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/reissue", PlatformTestKit.Obj(("reason", "formatted")));
        Assert.Equal(HttpStatusCode.OK, status);
        var fresh = new UsbRecordStore(Path.Combine(_dir, "usb"), () => _now);
        fresh.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.Parse(usb.Id), Generation = 2 });
        var sync2 = Client((string)re["api_key"]);

        var manifest = await sync2.ManifestAsync();
        Assert.Equal(4, manifest.Count);
        foreach (var (id, rev, sha) in manifest.OrderBy(m => m.Revision))
        {
            var rec = await sync2.DownloadAsync(id, rev);
            Assert.Equal(sha, rec.Sha256);
            fresh.Restore(rec);
        }
        Assert.Equal(4, fresh.All(out _).Count);

        // The old key no longer works.
        var dead = await sync.SyncAsync(store, "1.7.0");
        Assert.True(dead.UsbBlocked);
    }

    [Fact]
    public async Task OneRefusedRecord_DoesNotBlockTheUsb_AndIsRetriedOnlyAfterBackoff()
    {
        var usb = await _f.NewUsb("Refusal isolation");
        var other = await _f.NewUsb("Other stick");
        var store = new UsbRecordStore(Path.Combine(_dir, "isolate"), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.Parse(usb.Id), Generation = 1 });
        var foreign = store.Save(NewRecord(other.Id, 1, "ISO-FOREIGN1", _now.AddHours(-2)), "A");   // names another USB: USB_MISMATCH
        store.Save(NewRecord(usb.Id, 1, "ISO-GOOD-001", _now.AddHours(-1)), "A");
        var sync = Client(usb.Key);

        var pass = await sync.SyncAsync(store, "2.1.1");
        Assert.False(pass.UsbBlocked);                       // one bad record must not lock the USB out
        Assert.Equal(1, pass.Uploaded);
        Assert.Equal(1, pass.Failed);
        var refused = store.All(out _).Single(x => x.Record.InspectionId.Equals(foreign.Record.InspectionId));
        Assert.Equal("REJECTED", refused.Status.LastFailureKind);

        var soon = await sync.SyncAsync(store, "2.1.1");     // immediately again: not re-sent
        Assert.Equal(1, soon.Deferred);
        Assert.Equal(0, soon.Failed);

        _now = _now.AddHours(25);                            // a refusal is retried daily
        var later = await sync.SyncAsync(store, "2.1.1");
        Assert.Equal(0, later.Deferred);
        Assert.Equal(1, later.Failed);
    }

    [Fact]
    public async Task ServerDown_LeavesEverythingPending_AndNothingIsCleaned()
    {
        var usb = await _f.NewUsb();
        var store = new UsbRecordStore(Path.Combine(_dir, "down"), () => _now);
        var s = store.Save(NewRecord(usb.Id, 1, "DOWN-00001", _now.AddDays(-90)), "A");
        var offline = new PlatformSyncClient("http://127.0.0.1:1", usb.Key, new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, () => _now);

        var pass = await offline.SyncAsync(store, "1.7.0");
        Assert.False(pass.Success);
        Assert.False(pass.Reachable);
        Assert.True(File.Exists(s.RecordPath));
        Assert.Equal(BackupState.NotBackedUp, store.All(out _).Single().Status.Backup);
    }

    [Fact]
    public async Task SuspendedUsb_IsToldSo_AndKeepsItsRecords()
    {
        var usb = await _f.NewUsb();
        var store = new UsbRecordStore(Path.Combine(_dir, "suspended"), () => _now);
        var s = store.Save(NewRecord(usb.Id, 1, "SUSP-00001", _now.AddDays(-90)), "A");
        await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "SUSPENDED")));

        var pass = await Client(usb.Key).SyncAsync(store, "1.7.0");
        Assert.True(pass.UsbBlocked);
        Assert.Equal(0, pass.Uploaded);
        Assert.True(File.Exists(s.RecordPath));
    }

    [Fact]
    public async Task SendToItms_OnlyQueuesOnTheServer_AndTheUsbNeverClaimsDelivery()
    {
        var usb = await _f.NewUsb();
        var store = new UsbRecordStore(Path.Combine(_dir, "itms"), () => _now);
        var s = store.Save(SealedInspection.Seal(PlatformTestKit.Document(serial: "ITMSREQ001", usb: usb.Id, mode: InspectionMode.SoftwareQc)), "A");
        var sync = Client(usb.Key);
        await sync.SyncAsync(store, "1.7.0");

        var (queued, relay, message) = await sync.RequestItmsAsync(s.Record.InspectionId, "Employee A");
        Assert.True(queued);
        Assert.False(relay);
        Assert.Contains("nothing has been sent", message);
        await sync.SyncAsync(store, "1.7.0");
        Assert.Equal(ItmsState.NotSubmitted, store.All(out _).Single().Status.Itms);
    }
}
