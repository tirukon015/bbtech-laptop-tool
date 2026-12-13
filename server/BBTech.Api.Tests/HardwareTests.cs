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

    // ------------------------------------------------------------------ over HTTP
    private static Dictionary<string, object> Laptop(string serial) => new() { ["manufacturer"] = "LENOVO", ["model"] = "ThinkPad T14", ["serial_number"] = serial };
    private static Dictionary<string, object> Snap(string serial, TechnicalInventory inv, DateTime at, Guid? id = null, string scan = null)
    {
        string json = inv.ToJson();
        return new() { ["schema"] = HardwareStore.Schema, ["snapshot_id"] = (id ?? Guid.NewGuid()).ToString(), ["captured_at"] = RecordTime.Utc(at), ["stage"] = "QC", ["collector_version"] = "2.3.0", ["inspection_id"] = null, ["scan_request_id"] = scan, ["laptop"] = Laptop(serial), ["inventory_json"] = json, ["sha256"] = Database.Sha256Hex(json) };
    }
    private async Task<(HttpStatusCode Code, Dictionary<string, object> Body)> Send(string method, string url, Dictionary<string, object> body, string key, bool bearer = false)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), url);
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
        Assert.Null((await Usb("scan-requests/claim", new() { ["laptop"] = Laptop("PF0OTHER") })).Body["request"]);
        var claim = O((await Usb("scan-requests/claim", new() { ["laptop"] = Laptop("PF0SCAN1") })).Body["request"]);
        Assert.Equal(("HARDWARE_SCAN", req, "ITMS"), ((string)claim["operation"], (string)claim["request_id"], (string)claim["requested_by"]));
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
