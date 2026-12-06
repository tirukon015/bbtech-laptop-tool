using System.Net;
using BBTech.Core.Records;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Remote configuration, application updates, USB events, sync history and analytics, through the real API and database.</summary>
public sealed class HubOperationsTests : IClassFixture<ApiFixture>, IDisposable
{
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-hubops-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = DateTime.UtcNow;
    public HubOperationsTests(ApiFixture f) { _f = f; Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");
    private PlatformSyncClient Sync(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now);

    private static string Settings(params (string, object)[] kv) => CanonicalJson.Write(kv.ToDictionary(x => x.Item1, x => x.Item2));

    private async Task<long> Publish(string scope, string target, params (string, object)[] settings)
    {
        var (status, body) = await Admin().Send(HttpMethod.Post, "/v2/admin/config",
            "{\"scope\":\"" + scope + "\",\"target\":\"" + target + "\",\"settings\":" + Settings(settings) + "}");
        Assert.True(status == HttpStatusCode.OK, body?.GetValueOrDefault("message") as string);
        return (long)body["version"];
    }

    [Fact]
    public async Task Configuration_IsVersioned_TargetedAndReachesTheUsbOnItsNextSync()
    {
        var a = await _f.NewUsb("Cfg A", "Hardware");
        var b = await _f.NewUsb("Cfg B", "QC");
        long all = await Publish("ALL", "", (RemoteSettings.SyncIntervalMinutes, 30L), (RemoteSettings.RetentionKeepDays, 45L));
        long dept = await Publish("DEPARTMENT", "QC", (RemoteSettings.SyncIntervalMinutes, 10L));
        long one = await Publish("USB", a.Id, (RemoteSettings.AdvancedTestsVisible, false));

        var storeA = new UsbRecordStore(Path.Combine(_dir, "a"), () => _now);
        var passA = await Sync(a.Key).SyncAsync(storeA, "1.7.0");
        Assert.True(passA.Success, string.Join("; ", passA.Errors));
        var cfgA = storeA.ReadConfig();
        Assert.Equal(one, cfgA.Version);
        Assert.Equal(30L, RemoteSettings.Int(cfgA.Settings, RemoteSettings.SyncIntervalMinutes));   // ALL
        Assert.False(RemoteSettings.Bool(cfgA.Settings, RemoteSettings.AdvancedTestsVisible));      // USB
        Assert.Equal(45, passA.Heartbeat.Retention.KeepDays);                                        // explicit retention wins

        var storeB = new UsbRecordStore(Path.Combine(_dir, "b"), () => _now);
        await Sync(b.Key).SyncAsync(storeB, "1.7.0");
        var cfgB = storeB.ReadConfig();
        Assert.Equal(dept, cfgB.Version);
        Assert.Equal(10L, RemoteSettings.Int(cfgB.Settings, RemoteSettings.SyncIntervalMinutes));  // department beats ALL
        Assert.True(RemoteSettings.Bool(cfgB.Settings, RemoteSettings.AdvancedTestsVisible));       // the USB layer for A does not leak

        // A second sync with nothing new does not re-apply; the USB reported its version.
        var again = await Sync(a.Key).SyncAsync(storeA, "1.7.0");
        Assert.Null(again.ConfigApplied);
        Assert.Equal(one, await _f.ScalarAsync<long>("SELECT config_version FROM usb_devices WHERE registration_id = @r", ("r", a.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = 'CONFIG_APPLIED'", ("r", a.Id)));

        // Deactivating the USB layer falls back to the wider scopes.
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/config/" + one + "/deactivate", "{}")).Status);
        await Sync(a.Key).SyncAsync(storeA, "1.7.0");
        Assert.Equal(all, storeA.ReadConfig().Version);
        Assert.True(RemoteSettings.Bool(storeA.ReadConfig().Settings, RemoteSettings.AdvancedTestsVisible));
    }

    [Fact]
    public async Task Configuration_RefusesUnknownKeys_OutOfRangeValues_AndInconsistentThresholds()
    {
        async Task<HttpStatusCode> Try(string scope, string target, string settings) =>
            (await Admin().Send(HttpMethod.Post, "/v2/admin/config", "{\"scope\":\"" + scope + "\",\"target\":\"" + target + "\",\"settings\":" + settings + "}")).Status;
        Assert.Equal(HttpStatusCode.BadRequest, await Try("ALL", "", Settings(("itms.api_key", "x"))));
        Assert.Equal(HttpStatusCode.BadRequest, await Try("ALL", "", Settings((RemoteSettings.RetentionKeepDays, 0L))));
        Assert.Equal(HttpStatusCode.BadRequest, await Try("ALL", "", Settings((RemoteSettings.SsdWarningBelowPercent, 30L), (RemoteSettings.SsdCriticalBelowPercent, 50L))));
        Assert.Equal(HttpStatusCode.BadRequest, await Try("DEPARTMENT", "", Settings((RemoteSettings.SyncIntervalMinutes, 20L))));
        Assert.Equal(HttpStatusCode.NotFound, await Try("USB", "BBT-USB-9999", Settings((RemoteSettings.SyncIntervalMinutes, 20L))));
        var usb = await _f.NewUsb();
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Post, "/v2/admin/config", "{}")).Status);
    }

    [Fact]
    public void StoredConfiguration_ThatWasChanged_IsNotUsed()
    {
        var cfg = new EffectiveConfig { Version = 3, Settings = RemoteSettings.Merge(new[] { new Dictionary<string, object> { [RemoteSettings.RetentionKeepDays] = 60L } }) };
        cfg.Sha256 = EffectiveConfig.HashOf(cfg.Settings);
        Assert.NotNull(EffectiveConfig.FromJson(cfg.ToJson()));
        Assert.Null(EffectiveConfig.FromJson(cfg.ToJson().Replace("60", "365")));
    }

    private async Task<(string Version, string Sha)> PublishRelease(string version, string content, string channel = "stable")
    {
        string exe = Path.Combine(_dir, "BBTech.LaptopTool-" + version + ".exe");
        File.WriteAllText(exe, content);
        string store = AppReleases.StoreDir(_f.Factory.Services.GetRequiredService<IConfiguration>());
        await using var c = await _f.Db.OpenAsync();
        var r = await AppReleases.PublishAsync(c, store, exe, version, channel, "test release", "test");
        Assert.True(r.Status == 200, r.Body.GetValueOrDefault("message") as string);
        return (version, (string)r.Body["sha256"]);
    }

    [Fact]
    public async Task Updates_AreOfferedVerifiedInstalled_AndWithdrawingOneRollsUsbsBack()
    {
        var usb = await _f.NewUsb();
        var sync = Sync(usb.Key);
        Assert.Null(await sync.CheckForUpdateAsync("1.7.0", "beta"));                     // nothing published in this channel

        await PublishRelease("1.8.0", "new build 1.8.0", "beta");
        var (_, sha9) = await PublishRelease("1.9.0", "new build 1.9.0", "beta");
        var offer = await sync.CheckForUpdateAsync("1.7.0", "beta");
        Assert.Equal("1.9.0", offer.Version);
        Assert.Equal(sha9, offer.Sha256);
        Assert.False(offer.CurrentWithdrawn);

        string usbRoot = Path.Combine(_dir, "usbroot"), exe = Path.Combine(usbRoot, "BBTech.LaptopTool.exe");
        Directory.CreateDirectory(usbRoot);
        File.WriteAllText(exe, "old build 1.7.0");
        var updater = new AppUpdater(exe, usbRoot);
        await sync.DownloadUpdateAsync(offer, updater);
        updater.Install(offer);
        Assert.Equal("new build 1.9.0", File.ReadAllText(exe));
        Assert.Equal("old build 1.7.0", File.ReadAllText(updater.PreviousPath));
        Assert.Null(await sync.CheckForUpdateAsync("1.9.0", "beta"));

        // 1.9.0 is withdrawn: a USB on it is offered 1.8.0, and 1.9.0 is no longer served.
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().Send(HttpMethod.Post, "/v2/admin/releases/1.9.0/status", PlatformTestKit.Obj(("status", "WITHDRAWN"))).ConfigureAwait(false)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/releases/1.9.0/status", PlatformTestKit.Obj(("status", "WITHDRAWN"), ("reason", "crash on start")))).Status);
        var back = await sync.CheckForUpdateAsync("1.9.0", "beta");
        Assert.Equal("1.8.0", back.Version);
        Assert.True(back.CurrentWithdrawn);
        Assert.Equal(HttpStatusCode.NotFound, (await usb.Http.Send(HttpMethod.Get, "/v2/updates/1.9.0/file")).Status);
        Assert.Contains("APP_RELEASE_WITHDRAWN", await _f.ScalarAsync<string>("SELECT string_agg(action, ',') FROM audit_logs WHERE target = '1.9.0'"));
    }

    [Fact]
    public async Task ADownload_ThatDoesNotMatchThePublishedHash_IsDeletedAndNeverInstalled()
    {
        var usb = await _f.NewUsb();
        await PublishRelease("2.1.0", "genuine 2.1.0", "tamper");
        var offer = await Sync(usb.Key).CheckForUpdateAsync("2.0.0", "tamper");
        offer.Sha256 = new string('0', 64);                                     // what a tampered file would look like
        string root = Path.Combine(_dir, "tamper"), exe = Path.Combine(root, "BBTech.LaptopTool.exe");
        Directory.CreateDirectory(root);
        File.WriteAllText(exe, "current");
        var updater = new AppUpdater(exe, root);
        await Assert.ThrowsAsync<UpdateVerificationException>(() => Sync(usb.Key).DownloadUpdateAsync(offer, updater));
        Assert.Throws<UpdateVerificationException>(() => updater.Install(offer));
        Assert.Equal("current", File.ReadAllText(exe));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "updates"), "*.exe*", SearchOption.AllDirectories));
        Assert.Contains(updater.History(), l => l.Contains("REJECTED"));
    }

    [Fact]
    public async Task UsbEvents_AndConnections_AreRecorded_AndOnlyKnownEventTypesAccepted()
    {
        var usb = await _f.NewUsb("Events");
        var sync = Sync(usb.Key);
        Assert.True(await sync.ReportUsbEventAsync("FORMAT_PREPARED", "3 records, all backed up"));
        Assert.True(await sync.ReportUsbEventAsync("RECOVERED", "restored 3 records from the server"));
        Assert.False(await sync.ReportUsbEventAsync("DROP_TABLES", "x"));
        await sync.SyncAsync(new UsbRecordStore(Path.Combine(_dir, "ev"), () => _now), "1.7.0");
        await sync.SyncAsync(new UsbRecordStore(Path.Combine(_dir, "ev"), () => _now), "1.7.0");

        var (status, body) = await Admin().Send(HttpMethod.Get, "/v2/admin/usb/" + usb.Id + "/events");
        Assert.Equal(HttpStatusCode.OK, status);
        var types = body["events"].L().Select(e => (string)e.M()["type"]).ToList();
        Assert.Contains("FORMAT_PREPARED", types);
        Assert.Contains("RECOVERED", types);
        Assert.Contains("REGISTERED", types);
        Assert.DoesNotContain("DROP_TABLES", types);
        Assert.Equal(2, body["sync"].L().Count);
    }

    [Fact]
    public async Task Analytics_CountTestsDepartmentsAndEmployees_FromStoredRecords()
    {
        var usb = await _f.NewUsb();
        var day = new DateTime(2024, 3, 12, 4, 0, 0, DateTimeKind.Utc);   // its own year, so other tests do not interfere
        foreach (var (serial, op, fail) in new[] { ("AN-0001", "Employee A", "Keyboard"), ("AN-0002", "Employee A", null), ("AN-0001", "Employee B", null) })
            Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usb.Id, completed: day, op: op, failTest: fail)))).Status);

        var (status, body) = await Admin().Send(HttpMethod.Get, "/v2/admin/analytics?period=custom&from=2024-03-12&to=2024-03-12");
        Assert.Equal(HttpStatusCode.OK, status);
        var keyboard = body["hardware_tests"].L().Select(x => x.M()).Single(x => (string)x["test_id"] == "Keyboard");
        Assert.Equal(3L, keyboard["recorded"]);
        Assert.Equal(1L, keyboard["failed"]);
        Assert.Equal(2L, keyboard["passed"]);
        var empA = body["operators"].L().Select(x => x.M()).Single(x => (string)x["name"] == "Employee A");
        Assert.Equal(2L, empA["inspections"]);
        Assert.Equal(2L, empA["unique_laptops"]);
        var hw = body["departments"].L().Select(x => x.M()).Single(x => (string)x["name"] == "Hardware");
        Assert.Equal(3L, hw["inspections"]);
        Assert.Equal(2L, hw["unique_laptops"]);   // AN-0001 twice = 1 laptop
    }
}
