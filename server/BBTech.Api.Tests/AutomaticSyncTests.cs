using BBTech.Core.Records;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.2.0 automatic synchronisation, driven with the desktop's own sync client against a real Hub: the first pass at
/// start-up brings everything needed to work, an offline start keeps the cached configuration and the queued records,
/// a record is backed up only on a matching receipt, retries never duplicate, and every pass checks for updates.
/// </summary>
public sealed class AutomaticSyncTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-autosync-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = DateTime.UtcNow;
    public AutomaticSyncTests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private PlatformSyncClient Online(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now) { Computer = ApiFixture.TestComputer };

    /// <summary>The same USB credential, but the Hub cannot be reached (nothing listens on this port).</summary>
    private PlatformSyncClient Offline(string key) =>
        new("http://127.0.0.1:9", key, new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, () => _now) { Computer = ApiFixture.TestComputer };

    private UsbRecordStore Store(string usbId, string name)
    {
        var store = new UsbRecordStore(Path.Combine(_dir, name), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.Parse(usbId), Generation = 1 });
        return store;
    }

    private SealedInspection NewRecord(string usbId, string serial) =>
        SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usbId, generation: 1, completed: _now.AddMinutes(-5)));

    [Fact]
    public async Task TheFirstPassAtStartUp_BringsEverythingNeededToWork_AndChecksForUpdates()
    {
        var usb = await _f.NewUsb("Startup USB");
        var store = Store(usb.Id, "startup");
        Assert.Null(store.ReadDirectory());
        Assert.Null(store.ReadTestDefinitions());

        var r = await Online(usb.Key).SyncAsync(store, "2.2.0", checkUpdates: true);

        Assert.True(r.Success, string.Join("; ", r.Errors));
        Assert.Equal("ACTIVE", r.Heartbeat.Status);                                   // authorization verified
        Assert.NotNull(store.ReadConfig());                                            // policies
        Assert.NotNull(store.ReadDirectory());                                         // employees and departments
        Assert.NotEmpty(store.ReadDirectory().Departments);
        Assert.NotNull(store.ReadTestDefinitions());                                   // General Testing + checklists
        Assert.True(r.UpdateChecked);
        Assert.Null(r.UpdateOffered);                                                  // nothing newer published
    }

    [Fact]
    public async Task ANewerApprovedVersion_IsOfferedByTheSyncPass_ButNeverInstalledByIt()
    {
        var usb = await _f.NewUsb("Update USB");
        string exe = Path.Combine(_dir, "update", "BBTech.LaptopTool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.Copy(SigningFixtures.Path("signed-by-test-publisher.exe"), exe, true);
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Equal(200, (await AppReleases.SetPublisherAsync(c, SigningFixtures.TestPublisher, "test")).Status);
            var pub = await AppReleases.PublishAsync(c, AppReleases.StoreDir(_f.Factory.Services.GetRequiredService<IConfiguration>()), exe, "7.3.1", "stable", "test", "test");
            Assert.Equal(200, pub.Status);
        }
        var store = Store(usb.Id, "update");
        var r = await Online(usb.Key).SyncAsync(store, "2.2.0", checkUpdates: true);
        Assert.True(r.Success, string.Join("; ", r.Errors));
        Assert.Equal("7.3.1", r.UpdateOffered?.Version);
        Assert.Equal(File.ReadAllBytes(SigningFixtures.Path("signed-by-test-publisher.exe")), File.ReadAllBytes(exe));                            // the pass only reports the offer

        // A USB already on that version is offered nothing.
        var again = await Online(usb.Key).SyncAsync(store, "7.3.1", checkUpdates: true);
        Assert.True(again.UpdateChecked);
        Assert.Null(again.UpdateOffered);
    }

    [Fact]
    public async Task AnOfflineStart_KeepsTheCachedConfiguration_AndTheQueuedRecords()
    {
        var usb = await _f.NewUsb("Offline USB");
        var store = Store(usb.Id, "offline");
        Assert.True((await Online(usb.Key).SyncAsync(store, "2.2.0")).Success);        // was online once: configuration cached
        string dirSha = store.ReadDirectory().Sha256, defsSha = store.ReadTestDefinitions().Sha256;
        var saved = store.Save(NewRecord(usb.Id, "AUTO-OFF-1"), "Employee A");

        var r = await Offline(usb.Key).SyncAsync(store, "2.2.0", checkUpdates: true);

        Assert.False(r.Reachable);
        Assert.False(r.UpdateChecked);
        Assert.Equal(0, r.Uploaded);
        Assert.Equal(dirSha, store.ReadDirectory().Sha256);                            // still usable
        Assert.Equal(defsSha, store.ReadTestDefinitions().Sha256);
        var pending = store.PendingBackup();
        Assert.Single(pending);
        Assert.Equal(saved.Record.InspectionId, pending[0].Record.InspectionId);
        Assert.NotEqual(BackupState.Verified, pending[0].Status.Backup);              // an attempt is never a backup
        Assert.Equal("Offline: using the saved configuration", AutoSync.Describe(false, false, null, 0, _now));
    }

    [Fact]
    public async Task WhenTheConnectionReturns_TheQueuedRecordIsBackedUpOnce_WithAMatchingReceipt()
    {
        var usb = await _f.NewUsb("Return USB");
        var store = Store(usb.Id, "return");
        var saved = store.Save(NewRecord(usb.Id, "AUTO-RET-1"), "Employee A");

        var offline = await Offline(usb.Key).SyncAsync(store, "2.2.0");
        Assert.False(offline.Reachable);
        _now = _now.AddMinutes(2);                                                     // past the first retry backoff

        var online = await Online(usb.Key).SyncAsync(store, "2.2.0");
        Assert.True(online.Success, string.Join("; ", online.Errors));
        Assert.Equal(1, online.Uploaded);
        var stored = store.Latest(saved.Record.InspectionId);
        Assert.Equal(BackupState.Verified, stored.Status.Backup);
        Assert.Equal(saved.Record.Sha256, await _f.ScalarAsync<string>("SELECT sha256 FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(saved.Record.InspectionId.ToString()))));

        // Later passes (periodic timer, network change) never send it again, and the server holds one copy.
        _now = _now.AddMinutes(15);
        var later = await Online(usb.Key).SyncAsync(store, "2.2.0");
        Assert.Equal(0, later.Uploaded);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(saved.Record.InspectionId.ToString()))));
    }

    [Theory]
    [InlineData(null, 15)]
    [InlineData(0L, 15)]
    [InlineData(1L, 5)]
    [InlineData(15L, 15)]
    [InlineData(30L, 30)]
    [InlineData(600L, 60)]
    public void ThePeriodicInterval_IsFifteenMinutes_UnlessTheHubSetsAnotherWithinLimits(long? hubMinutes, int expected) =>
        Assert.Equal(TimeSpan.FromMinutes(expected), AutoSync.Interval(hubMinutes));

    [Fact]
    public void TheStatusLine_SaysWhetherItIsSyncedOrOffline_FromRealResultsOnly()
    {
        var t = new DateTime(2026, 12, 6, 2, 42, 0, DateTimeKind.Utc);
        string local = t.ToLocalTime().ToString("HH:mm");
        Assert.Equal("Synced " + local, AutoSync.Describe(true, true, t, 0, t));
        Assert.Equal("Hub not reachable: using the saved configuration (last sync " + local + ")", AutoSync.Describe(false, true, t, 0, t));
        Assert.Equal("Offline: using the saved configuration (last sync " + local + "); 2 inspection(s) waiting for backup", AutoSync.Describe(false, false, t, 2, t));
    }
}
