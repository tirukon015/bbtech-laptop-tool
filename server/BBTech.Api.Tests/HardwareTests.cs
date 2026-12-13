using System.Net;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Models;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Invented laptops only: these prove the rules, not that any real laptop model reports its parts this way.</summary>
public sealed class HardwareTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public HardwareTests(ApiFixture f) => _f = f;

    private static TechnicalInventory Inv(string ram = "RAM1", string ssd = "SSD1", string battery = "BAT1", double health = 90, bool readDrive = true, string bios = "1.0", int life = 99)
    {
        var i = new TechnicalInventory { CapturedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), ToolVersion = "2.3.0" };
        i.Add("bios", bios, "t").SetId("version", bios);
        i.Add("baseboard", "Lenovo 20XX", "t", identityKey: "MB1").SetId("serial_number", "MB1");
        i.Add("cpu", "Intel i5", "t", identityKey: "Intel i5|BFEB");
        if (ram != null) i.Add("ram_module", "Samsung M471", "t", identityKey: ram.Length == 0 ? "DIMM0|M471|8" : ram).SetId("slot", "DIMM0").SetId("serial_number", ram);
        if (readDrive) i.Add("storage", "Samsung 980", "t", identityKey: ssd).SetId("serial_number", ssd).Set("derived_remaining_life_percent", life).Set("health_status", "GOOD");
        else i.Add("storage", "Drives", "t", DataConfidence.Unknown).SetUnknown("raw_metrics", UnknownReason.ReadFailed);
        if (battery == "none") i.Add("battery", "Battery", "t").Set("present", "false");
        else i.Add("battery", "LNV-5B10", "t", identityKey: battery).SetId("serial_number", battery).Set("health_percent", health);
        return i;
    }
    private static List<HardwareDifference> Diff(TechnicalInventory a, TechnicalInventory b) => HardwareCompare.Compare(a, b);

    [Fact] public void SameHardware_HasNoDifferences() => Assert.Empty(Diff(Inv(), Inv()));
    [Fact] public void ReplacedDrive_IsReportedWithBothSerials() { var d = Assert.Single(Diff(Inv(), Inv(ssd: "SSD2"))); Assert.Equal(("REPLACED", "HIGH"), (d.Kind, d.Confidence)); Assert.Contains("SSD1", d.Old); Assert.Contains("SSD2", d.New); }
    [Fact] public void UnreadableDrive_IsNotAMissingDrive() { Assert.Equal("UNAVAILABLE", Assert.Single(Diff(Inv(), Inv(readDrive: false))).Kind); Assert.Empty(Diff(Inv(readDrive: false), Inv())); }
    [Fact] public void MissingSerial_IsNotAReplacement() { Assert.Equal("INCONSISTENT", Assert.Single(Diff(Inv(), Inv(battery: ""))).Kind); Assert.Empty(Diff(Inv(battery: ""), Inv(battery: ""))); Assert.Equal("INCONSISTENT", Assert.Single(Diff(Inv(), Inv(ram: ""))).Kind); }
    [Fact] public void BatteryThatIsReallyGone_IsRemoved() => Assert.Equal("REMOVED", Assert.Single(Diff(Inv(), Inv(battery: "none"))).Kind);
    [Fact] public void WornBattery_IsDeteriorated_AndSmallDropsAreNot() { Assert.Equal("DETERIORATED", Assert.Single(Diff(Inv(health: 90), Inv(health: 78))).Kind); Assert.Empty(Diff(Inv(health: 90), Inv(health: 84))); }
    [Fact] public void BiosUpdate_LowersTheConfidenceOfOtherChanges() { var d = Diff(Inv(), Inv(ram: "RAM2", bios: "1.1")); Assert.Contains(d, x => x.Kind == "FIRMWARE"); Assert.Equal("MEDIUM", d.Single(x => x.Kind == "REPLACED").Confidence); }
    [Fact]
    public void AddedAndRemovedMemory()
    {
        var two = Inv(); two.Add("ram_module", "Samsung M471", "t", identityKey: "RAM9").SetId("slot", "DIMM1").SetId("serial_number", "RAM9");
        Assert.Equal("ADDED", Assert.Single(Diff(Inv(), two)).Kind); Assert.Equal("REMOVED", Assert.Single(Diff(two, Inv())).Kind);
    }

    [Fact]
    public void ACategoryThatCouldNotBeReadCompletely_SaysNothingAboutItsParts()
    {
        var failed = Inv(ssd: "SSD2"); failed.SetCollection("storage", CollectionStatus.CollectionError, "one drive did not answer");
        Assert.Equal("UNAVAILABLE", Assert.Single(Diff(Inv(), failed)).Kind);
        Assert.Empty(Diff(failed, Inv()));
        var read = Inv(ssd: "SSD2"); read.SetCollection("storage", CollectionStatus.Collected);
        Assert.Equal("REPLACED", Assert.Single(Diff(Inv(), read)).Kind);
    }
    [Fact] public void AnOlderMeasurement_IsMarkedAsSuch() => Assert.Contains("older measurement", HardwarePages.Value(new InventoryValue { Key = "health_percent", Value = "88", Unit = "percent", Status = CollectionStatus.Stale }));

    // ------------------------------------------------------------------ over HTTP
    [Fact]
    public async Task ASuspendedUsb_CannotUseAnyHardwareRoute()
    {
        var usb = await _f.NewUsb("Suspended hardware");
        Task<(HttpStatusCode Code, Dictionary<string, object> Body)> As(string url, Dictionary<string, object> b) => Send("POST", "/v2/hardware/" + url, b, usb.Key);
        var before = await As("snapshots", Snap("PF0SUSP1", Inv(), T0));
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await UsbRegistry.SetStatusAsync(c, usb.Id, "SUSPENDED", "lost for a day", "touhidul")).Status);
        foreach (var (url, body) in new[] { ("snapshots", Snap("PF0SUSP1", Inv(ssd: "X"), T0.AddDays(1))), ("scan-requests/claim", new() { ["laptop"] = Laptop("PF0SUSP1") }), ("scan-requests/" + Guid.NewGuid() + "/status", new() { ["status"] = "RUNNING" }) })
            Assert.Equal(HttpStatusCode.Forbidden, (await As(url, body)).Code);
        Assert.Equal(HttpStatusCode.Created, before.Code);
    }

    [Fact]
    public async Task SnapshotsThatCouldNotBeReadLater_AreNeverStored()
    {
        Dictionary<string, object> Raw(string json) { var s = Snap("PF0RAW01", Inv(), T0); s["inventory_json"] = json; s["sha256"] = Database.Sha256Hex(json); return s; }
        foreach (string bad in new[] { "{\"Items\":[null]}", "{\"Items\":[]}", "{\"Items\":[{\"Category\":\"storage\",\"Name\":\"x\",\"Values\":null}]}", "{\"Items\":[{\"Category\":\"windows\",\"Name\":\"x\",\"Values\":[null]}]}", "{\"Items\":[{\"Name\":\"x\",\"Values\":[]}]}", "{\"Items\":[{\"Category\":\"windows\",\"Name\":\"x\",\"Values\":[]}],\"Collection\":[null]}" })
            Assert.Equal("INVALID_INVENTORY", (await Usb("snapshots", Raw(bad))).Body["error"]);
        var many = Inv(); for (int i = 0; i <= HardwareStore.MaxParts; i++) many.Add("storage", "Drive " + i, "t", identityKey: "S" + i);
        Assert.Equal("INVALID_INVENTORY", (await Usb("snapshots", Snap("PF0RAW01", many, T0))).Body["error"]);
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await Sql.ScalarAsync(c, null, "SELECT 1 FROM laptops WHERE serial_number = 'PF0RAW01'"));
    }

    /// <summary>The desktop's own sync client against the real Hub: upload, receipt, a requested scan, its completion.</summary>
    [Fact]
    public async Task TheDesktopClient_UploadsItsQueue_AndAnswersAScanRequest()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bbtech-hw-" + Guid.NewGuid().ToString("N"));
        try
        {
            var usb = await _f.NewUsb("Desktop client");
            var client = new PlatformSyncClient("http://localhost", usb.Key, _f.Factory.CreateClient()) { Computer = ApiFixture.TestComputer };
            var laptop = new SnapshotLaptop { Manufacturer = "LENOVO", Model = "ThinkPad T14", SerialNumber = "PF0DESK1" };
            var queue = new HardwareSnapshotStore(dir);
            var first = Inv(); first.CapturedAt = DateTime.UtcNow.AddMinutes(-10); first.SetCollection("storage", CollectionStatus.Collected);
            queue.Save(HardwareSnapshot.Create(first, laptop));
            var pass = new SyncPassResult();
            await client.UploadSnapshotsAsync(queue, pass);
            Assert.True(pass.SnapshotsUploaded == 1, pass.SnapshotMessage); Assert.Equal(0, queue.PendingCount());
            string id = Assert.Single(queue.All()).LaptopId;

            Assert.Null(await client.ClaimScanRequestAsync(laptop));
            var asked = await Send("POST", "/api/v1/hardware/devices/" + id + "/scan-requests", new() { ["reason"] = "Customer return" }, await Key(true), true);
            var request = await client.ClaimScanRequestAsync(laptop);
            Assert.Equal((string)O(asked.Body["request"])["request_id"], request.RequestId); Assert.Equal(ScanRequest.HardwareScan, request.Operation); Assert.Equal(ScanDecision.Run, request.Decide(DateTime.UtcNow));
            Assert.True(await client.ReportScanStatusAsync(request, "RUNNING"));
            var second = Inv(ssd: "SSD2"); second.CapturedAt = DateTime.UtcNow;
            queue.Save(HardwareSnapshot.Create(second, laptop, scanRequestId: request.RequestId));
            pass = new SyncPassResult(); await client.UploadSnapshotsAsync(queue, pass);
            Assert.True(pass.SnapshotsUploaded == 1, pass.SnapshotMessage);
            string key = await Key(false);
            Assert.Equal("COMPLETED", (await Send("GET", "/api/v1/hardware/scan-requests/" + request.RequestId, null, key, true)).Body["request"] is var done ? O(done)["status"] : null);
            Assert.Contains(L((await Send("GET", "/api/v1/hardware/devices/" + id + "/changes", null, key, true)).Body["changes"]), x => (string)x["kind"] == "REPLACED");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static Dictionary<string, object> Laptop(string serial) => new() { ["manufacturer"] = "LENOVO", ["model"] = "ThinkPad T14", ["serial_number"] = serial };
    private static Dictionary<string, object> Snap(string serial, TechnicalInventory inv, DateTime at, Guid? id = null, string scan = null)
    {
        string json = inv.ToJson();
        return new() { ["schema"] = HardwareStore.Schema, ["snapshot_id"] = (id ?? Guid.NewGuid()).ToString(), ["captured_at"] = RecordTime.Utc(at), ["stage"] = "QC", ["collector_version"] = "2.3.0", ["inspection_id"] = null, ["scan_request_id"] = scan, ["laptop"] = Laptop(serial), ["inventory_json"] = json, ["sha256"] = Database.Sha256Hex(json) };
    }
    private async Task<(HttpStatusCode Code, Dictionary<string, object> Body)> Send(string method, string url, Dictionary<string, object> body, string key, bool bearer = false)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), url);
        r.Headers.Add(PlatformSyncClient.ComputerHeader, ApiFixture.TestComputer.Id);
        if (key != null) r.Headers.TryAddWithoutValidation(bearer ? "Authorization" : "X-BBTech-Api-Key", bearer ? "Bearer " + key : key);
        if (body != null) r.Content = new StringContent(CanonicalJson.Write(body), Encoding.UTF8, "application/json");
        var a = await _f.Factory.CreateClient().SendAsync(r);
        string text = await a.Content.ReadAsStringAsync();
        return (a.StatusCode, text.StartsWith('{') ? LenientJson.ParseObject(text) : null);
    }
    private Task<(HttpStatusCode Code, Dictionary<string, object> Body)> Usb(string url, Dictionary<string, object> b) => Send("POST", "/v2/hardware/" + url, b, _f.WorkstationKey);
    private async Task<string> Key(bool write) { await using var c = await _f.Db.OpenAsync(); return await IntegrationAuth.CreateAsync(c, write ? "ITMS" : "ITMS read", write, "touhidul", "Test"); }
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    private static Dictionary<string, object> O(object v) => (Dictionary<string, object>)v;
    private static List<Dictionary<string, object>> L(object v) => ((IEnumerable<object>)v).Select(O).ToList();

    [Fact]
    public async Task Snapshots_AreStoredOnce_AndRefusedWhenAltered()
    {
        var s = Snap("PF0SNAP1", Inv(), T0);
        var first = await Usb("snapshots", s);
        Assert.Equal(HttpStatusCode.Created, first.Code); Assert.Equal(s["sha256"], first.Body["sha256"]);
        Assert.Equal(HttpStatusCode.OK, (await Usb("snapshots", s)).Code);
        Assert.Equal(HttpStatusCode.Conflict, (await Usb("snapshots", Snap("PF0SNAP1", Inv(ssd: "X"), T0, Guid.Parse((string)s["snapshot_id"])))).Code);
        var bad = Snap("PF0SNAP1", Inv(), T0); bad["sha256"] = new string('0', 64);
        Assert.Equal(HttpStatusCode.BadRequest, (await Usb("snapshots", bad)).Code);
        Assert.Equal("LAPTOP_UNVERIFIED", (await Usb("snapshots", Snap("To be filled by O.E.M.", Inv(), T0))).Body["error"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("POST", "/v2/hardware/snapshots", s, "wrong")).Code);
        await using var c = await _f.Db.OpenAsync();
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecAsync(c, null, "UPDATE hardware_snapshots SET stage = 'x'"));
    }

    [Fact]
    public async Task AScanThatArrivesLate_IsComparedInTheRightOrder()
    {
        string id = (string)(await Usb("snapshots", Snap("PF0LATE1", Inv(ssd: "A"), T0))).Body["laptop_id"];
        await Usb("snapshots", Snap("PF0LATE1", Inv(ssd: "C"), T0.AddDays(2)));
        await Usb("snapshots", Snap("PF0LATE1", Inv(ssd: "B"), T0.AddDays(1)));
        var ch = L((await Send("GET", "/api/v1/hardware/devices/" + id + "/changes", null, await Key(false), true)).Body["changes"]);
        Assert.Equal(2, ch.Count);
        Assert.Contains(ch, x => ((string)x["old_value"]).Contains("S/N A") && ((string)x["new_value"]).Contains("S/N B"));
        Assert.Contains(ch, x => ((string)x["old_value"]).Contains("S/N B") && ((string)x["new_value"]).Contains("S/N C"));
    }

    [Fact]
    public async Task RemoteScan_GoesFromRequestToResult_OnlyForThatLaptopAndUsb()
    {
        string id = (string)(await Usb("snapshots", Snap("PF0SCAN1", Inv(), T0))).Body["laptop_id"], key = await Key(true), url = "/api/v1/hardware/devices/" + id + "/scan-requests";
        var made = await Send("POST", url, new() { ["reason"] = "Customer call" }, key, true);
        Assert.Equal(HttpStatusCode.Created, made.Code);
        string req = (string)O(made.Body["request"])["request_id"];
        var again = await Send("POST", url, new(), key, true);
        Assert.Equal(HttpStatusCode.OK, again.Code); Assert.Equal(req, O(again.Body["request"])["request_id"]);
        async Task<object> Online() => O((await Send("GET", "/api/v1/hardware/devices/" + id, null, key, true)).Body["device"])["online"];
        Assert.Null((await Usb("scan-requests/claim", new() { ["laptop"] = Laptop("PF0OTHER") })).Body["request"]);
        Assert.Equal(false, await Online());   // the request waits for the laptop
        var claim = O((await Usb("scan-requests/claim", new() { ["laptop"] = Laptop("PF0SCAN1") })).Body["request"]);
        Assert.Equal(("HARDWARE_SCAN", req, "ITMS"), ((string)claim["operation"], (string)claim["request_id"], (string)claim["requested_by"]));
        Assert.Equal(true, await Online());
        await using (var c = await _f.Db.OpenAsync()) await Sql.ExecAsync(c, null, "UPDATE laptops SET last_contact_at = now() - interval '6 minutes' WHERE laptop_id = @l", ("l", Guid.Parse(id)));
        Assert.Equal(false, await Online());
        Assert.Equal(HttpStatusCode.Conflict, (await Send("POST", "/v2/hardware/scan-requests/" + req + "/status", new() { ["status"] = "RUNNING" }, _f.AdminKey)).Code);
        Assert.Equal(HttpStatusCode.BadRequest, (await Usb("scan-requests/" + req + "/status", new() { ["status"] = "COMPLETED" })).Code);
        Assert.Equal(HttpStatusCode.OK, (await Usb("scan-requests/" + req + "/status", new() { ["status"] = "RUNNING" })).Code);
        await Usb("snapshots", Snap("PF0SCAN1", Inv(), T0.AddDays(1), scan: req));
        Assert.Equal("COMPLETED", O((await Send("GET", "/api/v1/hardware/scan-requests/" + req, null, key, true)).Body["request"])["status"]);
    }

    [Fact]
    public async Task ScanRequests_Expire_AndAStalledScanFails()
    {
        string id = (string)(await Usb("snapshots", Snap("PF0EXPI1", Inv(), T0))).Body["laptop_id"], key = await Key(true), url = "/api/v1/hardware/devices/" + id + "/scan-requests";
        async Task<string> New() => (string)O((await Send("POST", url, new(), key, true)).Body["request"])["request_id"];
        async Task<string> Status(string r) => (string)O((await Send("GET", "/api/v1/hardware/scan-requests/" + r, null, key, true)).Body["request"])["status"];
        async Task Do(string sql) { await using var c = await _f.Db.OpenAsync(); await Sql.ExecAsync(c, null, sql); }
        string a = await New(); await Do("UPDATE hardware_scan_requests SET expires_at = now() - interval '1 minute' WHERE request_id = '" + a + "'");
        Assert.Equal("EXPIRED", await Status(a));
        string b = await New(); await Usb("scan-requests/claim", new() { ["laptop"] = Laptop("PF0EXPI1") });
        await Do("UPDATE hardware_scan_requests SET assigned_at = now() - interval '2 hours' WHERE request_id = '" + b + "'");
        Assert.Equal("FAILED", await Status(b));
    }

    [Fact]
    public async Task Return_ComparesTheOriginalHardwareWithTheNewScan_AndAPersonReviewsIt()
    {
        string id = (string)(await Usb("snapshots", Snap("PF0RETN1", Inv(), T0))).Body["laptop_id"], key = await Key(true);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("POST", "/api/v1/hardware/devices/" + id + "/returns", new() { ["reference"] = "R-1" }, key, true)).Code);
        string ret = (string)O((await Send("POST", "/api/v1/hardware/devices/" + id + "/returns", new() { ["reference"] = "R-1", ["reason"] = "Does not start" }, key, true)).Body["return"])["return_id"];
        Assert.Null(O((await Send("GET", "/api/v1/hardware/returns/" + ret, null, key, true)).Body["return"])["differences"]);
        await Usb("snapshots", Snap("PF0RETN1", Inv(ram: "SWAPPED"), DateTime.UtcNow.AddMinutes(1)));
        var r = O((await Send("GET", "/api/v1/hardware/returns/" + ret, null, key, true)).Body["return"]);
        Assert.Equal("REPLACED", Assert.Single(L(r["differences"]))["kind"]); Assert.Equal("OPEN", r["status"]);
        await Send("POST", "/api/v1/hardware/devices/" + id + "/references", new() { ["kind"] = "SALE", ["reference"] = "S-77" }, key, true);
        r = O((await Send("GET", "/api/v1/hardware/returns/" + ret, null, key, true)).Body["return"]);
        Assert.Equal("S-77", Assert.Single(L(r["references"]))["reference"]); Assert.Null(r["original_inspection_id"]);
        await using var c = await _f.Db.OpenAsync();
        var by = await ServerUser.LoadAsync(c, "touhidul");
        Assert.Equal(400, (await HardwareStore.ReviewReturnAsync(c, Guid.Parse(ret), " ", by)).Status);
        Assert.Equal(200, (await HardwareStore.ReviewReturnAsync(c, Guid.Parse(ret), "Memory differs; customer to be asked.", by)).Status);
        Assert.Equal(409, (await HardwareStore.ReviewReturnAsync(c, Guid.Parse(ret), "again", by)).Status);
    }

    [Fact]
    public async Task IntegrationKeys_OpenOnlyTheHardwareApi()
    {
        string id = (string)(await Usb("snapshots", Snap("PF0KEYS1", Inv(ssd: "TRACE-ME"), T0))).Body["laptop_id"], read = await Key(false), write = await Key(true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("GET", "/api/v1/hardware/devices", null, null)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("GET", "/api/v1/hardware/devices", null, _f.WorkstationKey, true)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("POST", "/api/v1/hardware/devices/" + id + "/scan-requests", new(), read, true)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("GET", "/v2/directory", null, write)).Code);
        Assert.Equal(HttpStatusCode.OK, (await Send("POST", "/api/v1/hardware/devices/" + id + "/references", new() { ["kind"] = "ASSET", ["reference"] = "BB-00123" }, write, true)).Code);
        foreach (string q in new[] { "trace-me", "bb-00123", "PF0KEYS1" })
            Assert.Equal(id, Assert.Single(L((await Send("GET", "/api/v1/hardware/devices?q=" + q, null, read, true)).Body["devices"]))["laptop_id"]);
        Assert.Empty(L((await Send("GET", "/api/v1/hardware/devices?q=%25", null, read, true)).Body["devices"]));   // wildcards are plain text
        var d = (await Send("GET", "/api/v1/hardware/devices/" + id, null, read, true)).Body;
        Assert.NotNull(O(d["latest_snapshot"])["inventory"]);
    }
}

/// <summary>The staff pages for hardware history, returns and connected systems, as an administrator uses them.</summary>
public sealed class HardwarePageTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public HardwarePageTests(ApiFixture f) => _f = f;

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", "hardware pages test", "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = "hardware pages test" }));
        return b;
    }
    private static string Csrf(string html) => System.Text.RegularExpressions.Regex.Match(html, "name=\"csrf\" value=\"([^\"]+)\"").Groups[1].Value;
    private static async Task<HttpResponseMessage> Post(HttpClient b, string page, string url, params (string, string)[] fields) =>
        await b.PostAsync(url, new FormUrlEncodedContent(fields.Append(("csrf", Csrf(await b.GetStringAsync(page)))).ToDictionary(x => x.Item1, x => x.Item2)));

    private async Task<string> Laptop(string serial, string note = "")
    {
        foreach (var (ram, day) in new[] { ("R1", 1), ("R2", 5) })
        {
            var inv = new TechnicalInventory { CapturedAt = DateTime.UtcNow };
            inv.Add("ram_module", "Samsung " + note, "t", identityKey: ram).SetId("slot", "DIMM0").SetId("serial_number", ram).Set("capacity_bytes", 8589934592);
            inv.Add("battery", "LNV", "t").SetUnknown("cycle_count", UnknownReason.NotExposed);
            string json = inv.ToJson();
            var r = new HttpRequestMessage(HttpMethod.Post, "/v2/hardware/snapshots") { Content = new StringContent(CanonicalJson.Write(new Dictionary<string, object> {
                ["schema"] = HardwareStore.Schema, ["snapshot_id"] = Guid.NewGuid().ToString(), ["captured_at"] = RecordTime.Utc(new DateTime(2026, 12, day, 8, 0, 0, DateTimeKind.Utc)), ["stage"] = "PERIODIC", ["collector_version"] = "2.3.0", ["inspection_id"] = null, ["scan_request_id"] = null,
                ["laptop"] = new Dictionary<string, object> { ["manufacturer"] = "LENOVO", ["model"] = "T14", ["serial_number"] = serial }, ["inventory_json"] = json, ["sha256"] = Database.Sha256Hex(json) }), Encoding.UTF8, "application/json") };
            r.Headers.Add("X-BBTech-Api-Key", _f.WorkstationKey);
            Assert.Equal(HttpStatusCode.Created, (await _f.Factory.CreateClient().SendAsync(r)).StatusCode);
        }
        return (await _f.ScalarAsync<Guid>("SELECT laptop_id FROM laptops WHERE serial_number = @s", ("s", serial))).ToString();
    }

    [Fact]
    public async Task AChange_IsFound_Reviewed_AndLeavesTheList()
    {
        string id = await Laptop("PF0PAGE1", "<script>alert(1)</script>"); var b = await SignedIn();
        Assert.Contains("PF0PAGE1", await b.GetStringAsync("/dashboard/hardware?changed=1&q=PF0PAGE1"));
        string page = await b.GetStringAsync("/dashboard/hardware/" + id);
        Assert.Contains("Changes to review", page); Assert.Contains("title=\"REPLACED\"", page); Assert.Contains("8 GB", page); Assert.Contains("Not reported by this laptop", page);
        Assert.DoesNotContain("<script>alert", page);
        long change = await _f.ScalarAsync<long>("SELECT change_id FROM hardware_changes WHERE laptop_id = @l AND kind = 'REPLACED'", ("l", Guid.Parse(id)));
        Assert.Contains("ok=1", (await Post(b, "/dashboard/hardware/" + id, $"/dashboard/hardware/{id}/changes/{change}/review", ("note", "by us"))).Headers.Location!.OriginalString);
        Assert.Contains("No laptop matches", await b.GetStringAsync("/dashboard/hardware?changed=1&q=PF0PAGE1"));
        Assert.Contains("ok=0", (await Post(b, "/dashboard/hardware/" + id, $"/dashboard/hardware/{id}/changes/{change}/review", ("note", "again"))).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task AReturn_IsCompared_AndClosedWithFindings()
    {
        string id = await Laptop("PF0PAGE2"), other = await Laptop("PF0PAGE3"); var b = await SignedIn();
        Assert.Contains("ok=0", (await Post(b, "/dashboard/hardware/" + id, $"/dashboard/hardware/{id}/return", ("reason", " "))).Headers.Location!.OriginalString);
        string url = (await Post(b, "/dashboard/hardware/" + id, $"/dashboard/hardware/{id}/return", ("reason", "Slow"), ("reference", "RMA-7"))).Headers.Location!.OriginalString.Split('?')[0];
        Assert.StartsWith("/dashboard/returns/", url);
        Assert.Contains("Offline", await b.GetStringAsync(url));
        Assert.StartsWith(url + "?ok=1", (await Post(b, url, $"/dashboard/hardware/{id}/scan", ("return", url.Split('/')[^1]))).Headers.Location!.OriginalString);
        Assert.Equal("Customer return", await _f.ScalarAsync<string>("SELECT reason FROM hardware_scan_requests WHERE laptop_id = @l", ("l", Guid.Parse(id))));
        Task<Guid> Snap(string laptop, string order) => _f.ScalarAsync<Guid>("SELECT snapshot_id FROM hardware_snapshots WHERE laptop_id = @l ORDER BY captured_at " + order + " LIMIT 1", ("l", Guid.Parse(laptop)));
        string first = (await Snap(id, "ASC")).ToString(), last = (await Snap(id, "DESC")).ToString();
        Assert.Contains("ok=0", (await Post(b, url, url + "/evidence", ("baseline", first), ("current", (await Snap(other, "DESC")).ToString()))).Headers.Location!.OriginalString);   // another laptop's scan
        Assert.Contains("ok=1", (await Post(b, url, url + "/evidence", ("baseline", first), ("current", last))).Headers.Location!.OriginalString);
        string page = await b.GetStringAsync(url); Assert.Contains("RMA-7", page); Assert.Contains("title=\"REPLACED\"", page);
        Assert.Contains("ok=1", (await Post(b, url, url + "/review", ("findings", "Memory replaced by us"))).Headers.Location!.OriginalString);
        page = await b.GetStringAsync(url); Assert.Contains("Memory replaced by us", page); Assert.DoesNotContain("name=\"findings\"", page);
    }

    [Fact]
    public async Task AnIntegrationKey_IsShownOnce_AndStopsWhenRevoked()
    {
        var b = await SignedIn();
        string made = await (await Post(b, "/dashboard/connections", "/dashboard/connections", ("name", "ITMS page test"), ("access", "read"))).Content.ReadAsStringAsync();
        string key = System.Text.RegularExpressions.Regex.Match(made, "bbi_[A-Za-z0-9_-]+").Value; Assert.True(key.Length > 30);
        Assert.DoesNotContain(key, await b.GetStringAsync("/dashboard/connections")); Assert.DoesNotContain(key, await b.GetStringAsync("/dashboard/audit"));
        async Task<HttpStatusCode> Use() { var r = new HttpRequestMessage(HttpMethod.Get, "/api/v1/hardware/devices"); r.Headers.Authorization = new("Bearer", key); return (await _f.Factory.CreateClient().SendAsync(r)).StatusCode; }
        Assert.Equal(HttpStatusCode.OK, await Use());
        var id = await _f.ScalarAsync<Guid>("SELECT key_id FROM integration_keys WHERE name = 'ITMS page test'");
        await Post(b, "/dashboard/connections", $"/dashboard/connections/{id}/revoke");
        Assert.Equal(HttpStatusCode.Unauthorized, await Use());
    }

    [Fact]
    public async Task HardwarePages_NeedASession_AndAFormToken()
    {
        string id = await Laptop("PF0PAGE4"); var anyone = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var p in new[] { "/dashboard/hardware", "/dashboard/hardware/" + id, "/dashboard/returns", "/dashboard/connections", "/dashboard/inspections.csv", "/dashboard/audit.csv" })
            Assert.StartsWith("/dashboard/login", (await anyone.GetAsync(p)).Headers.Location!.OriginalString);
        var b = await SignedIn();
        await b.PostAsync($"/dashboard/hardware/{id}/scan", new FormUrlEncodedContent(new Dictionary<string, string> { ["reason"] = "no token" }));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hardware_scan_requests WHERE laptop_id = @l", ("l", Guid.Parse(id))));
    }

    [Fact]
    public async Task InspectionHistory_FiltersByLocalDate_Pages_AndExports()
    {
        var usb = await _f.NewUsb("Export");
        // 17:30 UTC on 1 March is already 2 March in Kuala Lumpur.
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: "CSV0001", usb: usb.Id, completed: new DateTime(2026, 3, 1, 17, 30, 0, DateTimeKind.Utc), op: "=HYPERLINK(1)")))).Status);
        var b = await SignedIn();
        Assert.Contains("CSV0001", await b.GetStringAsync("/dashboard/inspections?from=2026-03-02&to=2026-03-02"));
        Assert.DoesNotContain("CSV0001", await b.GetStringAsync("/dashboard/inspections?from=2026-03-01&to=2026-03-01"));
        Assert.Contains("No inspection matches", await b.GetStringAsync("/dashboard/inspections?q=CSV0001&outcome=FAILED"));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/inspections?from=nonsense&mode=x&page=99999999999")).StatusCode);
        string csv = await b.GetStringAsync("/dashboard/inspections.csv?q=CSV0001");
        Assert.Contains("\"2 Mar 2026, 01:30\"", csv); Assert.Contains("\"'=HYPERLINK(1)\"", csv);
    }
}
