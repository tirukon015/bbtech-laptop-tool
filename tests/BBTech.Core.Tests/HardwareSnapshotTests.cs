using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Models;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Value states, "unreadable is not removed", the snapshot queue and its upload rules, and remote scan requests.</summary>
    public sealed class HardwareSnapshotTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-snap-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
        public HardwareSnapshotTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static TechnicalInventory Inv(string battery = "B-1", string ram = "R-1", string ssd = "S-1")
        {
            var inv = new TechnicalInventory { CapturedAt = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc), ToolVersion = "2.3.0", Stage = "PERIODIC" };
            inv.Add("baseboard", "LENOVO 20W0", "SMBIOS", DataConfidence.Detected, "BB-1");
            inv.Add("cpu", "Intel Core i5-1145G7", "WMI", DataConfidence.Detected, "Intel Core i5-1145G7|BFEBFBFF000806C1");
            if (ram != null) inv.Add("ram_module", "Samsung M471", "SMBIOS", DataConfidence.Detected, ram);
            if (ssd != null) inv.Add("storage", "Micron 512", "WMI", DataConfidence.Detected, ssd);
            if (battery != null) inv.Add("battery", "5B10", "WMI", DataConfidence.Measured, battery);
            inv.Add("network", "Intel AX201", "WMI", DataConfidence.Detected, "AA:BB:CC:00:11:22");
            return inv;
        }

        // ------------------------------------------------------------------ states

        [Theory]
        [InlineData("16", null, CollectionStatus.Collected)]
        [InlineData("UNKNOWN", UnknownReason.AdminRequired, CollectionStatus.PermissionDenied)]
        [InlineData("UNKNOWN", UnknownReason.ReadFailed, CollectionStatus.CollectionError)]
        [InlineData("UNKNOWN", UnknownReason.NotExposed, CollectionStatus.NotExposed)]
        [InlineData("UNKNOWN", UnknownReason.NotReported, CollectionStatus.NotExposed)]
        [InlineData("UNKNOWN", UnknownReason.NotPresent, CollectionStatus.NotAvailable)]
        [InlineData("UNKNOWN", UnknownReason.NotConnected, CollectionStatus.NotAvailable)]
        [InlineData("UNKNOWN", UnknownReason.Unsupported, CollectionStatus.Unsupported)]
        [InlineData("UNKNOWN", null, CollectionStatus.NotAvailable)]
        public void Status_IsDerivedFromTheExistingReason(string value, string reason, string expected) =>
            Assert.Equal(expected, new InventoryValue { Value = value, Reason = reason }.Status);

        [Fact]
        public void Status_FollowsAReasonSetLater_AndStaleSurvivesARoundTrip()
        {
            var inv = new TechnicalInventory();
            inv.Add("network", "AX201", "WMI").Set("ipv4", null).Reason(UnknownReason.NotConnected, "ipv4");
            inv.Add("battery", "5B10", "WMI").Set("charge_percent", 80).Set("cycle_count", null).MarkStale("charge_percent", "cycle_count");
            var back = TechnicalInventory.FromJson(inv.ToJson());
            Assert.Equal(CollectionStatus.NotAvailable, back.Of("network").Single().Values.Single().Status);
            var b = back.Of("battery").Single();
            Assert.Equal(CollectionStatus.Stale, b.Values.Single(v => v.Key == "charge_percent").Status);
            Assert.Equal("80", b.Get("charge_percent"));
            Assert.Equal(CollectionStatus.NotExposed, b.Values.Single(v => v.Key == "cycle_count").Status);   // a missing value is never "stale"
        }

        [Fact]
        public void SnapshotsFromOlderVersions_StillLoad_AndKeepTheirSignature()
        {
            const string old = "{\"Items\":[{\"Category\":\"storage\",\"Confidence\":\"DETECTED\",\"IdentityKey\":\"S-1\",\"Name\":\"Micron 512\",\"Source\":\"WMI\"," +
                               "\"Values\":[{\"Key\":\"wear\",\"Reason\":\"ADMIN_REQUIRED\",\"Value\":\"UNKNOWN\"}]}],\"Stage\":\"PERIODIC\",\"ToolVersion\":\"2.2.0\"}";
            var inv = TechnicalInventory.FromJson(old);
            Assert.Null(inv.Collection);
            Assert.Equal(CollectionStatus.PermissionDenied, inv.Items[0].Values[0].Status);
            // Fixed value: the signature of existing records must never change. SHA-256 of "storage=S-1".
            Assert.Equal(CanonicalJson.Sha256Hex(Encoding.UTF8.GetBytes("storage=S-1")), inv.HardwareSignature());
        }

        [Fact]
        public void SnapshotOnlyCategories_StayOutOfTheJournalCopyAndItms()
        {
            var inv = Inv();
            inv.Add("software", "7-Zip", "Registry").Set("version", "24.08");
            inv.SetCollection("software", CollectionStatus.Collected);
            string signature = inv.HardwareSignature();
            var compact = inv.Compact();
            Assert.Empty(compact.Of("software"));
            Assert.Empty(compact.Collection);
            Assert.Equal(signature, compact.HardwareSignature());
            Assert.Single(inv.Of("software"));
            Assert.DoesNotContain("7-Zip", BBTech.Core.Export.JsonWriter.Serialize(inv.ToItmsObject(), false));
        }

        // ------------------------------------------------------------------ comparison

        [Theory]
        [InlineData(CollectionStatus.CollectionError)]
        [InlineData(CollectionStatus.PermissionDenied)]
        [InlineData(CollectionStatus.Unsupported)]
        public void ACategoryThatCouldNotBeRead_IsUnavailable_NotRemoved(string status)
        {
            var after = Inv(battery: null);
            after.SetCollection("battery", status);
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(), after));
            Assert.Contains(TechnicalInventory.ComparisonGaps(Inv(), after), g => g.StartsWith("Battery: information unavailable in the newer"));
            Assert.Empty(TechnicalInventory.StructuredChanges(after, Inv()));      // and it is not "added" when it can be read again
        }

        [Fact]
        public void OlderSnapshots_WithoutCategoryStates_DoNotTurnAnEmptyCategoryIntoARemoval() =>
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(), Inv(ram: null)));

        [Fact]
        public void AnUnreadableBatteryEntry_IsUnavailable_ButAnAbsentBatteryIsARemoval()
        {
            var unread = Inv(battery: null);
            unread.Add("battery", "Battery", "Battery providers", DataConfidence.Unknown).SetUnknown("present", UnknownReason.ReadFailed);
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(), unread));

            var absent = Inv(battery: null);
            absent.Add("battery", "Battery", "Battery providers").Set("present", "false");
            var change = Assert.Single(TechnicalInventory.StructuredChanges(Inv(), absent));
            Assert.Equal("Battery removed: 5B10 (B-1)", change.Describe());
            Assert.Empty(TechnicalInventory.StructuredChanges(absent, absent));
        }

        [Fact]
        public void AnIdentityMissingOnOneSide_IsNotAReplacement_ButTwoKnownIdentitiesAre()
        {
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(battery: "B-1"), Inv(battery: "")));
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(battery: ""), Inv(battery: "B-1")));
            Assert.Single(TechnicalInventory.ComparisonGaps(Inv(battery: "B-1"), Inv(battery: "")));
            Assert.Equal("replaced", Assert.Single(TechnicalInventory.StructuredChanges(Inv(battery: "B-1"), Inv(battery: "B-2"))).Change);
        }

        [Fact]
        public void RamSerialMissingOnce_IsUnavailable_AndARemovedModuleIsStillFound()
        {
            Assert.Empty(TechnicalInventory.StructuredChanges(Inv(ram: "R-1"), Inv(ram: "ChannelA-DIMM0|M471|17179869184")));
            var two = Inv();
            two.Add("ram_module", "Samsung M471", "SMBIOS", DataConfidence.Detected, "R-2");
            var change = Assert.Single(TechnicalInventory.StructuredChanges(two, Inv()));
            Assert.Equal("removed", change.Change);
            Assert.Contains("R-2", change.Old);
        }

        [Fact]
        public void ADifferentProcessor_IsAChange_EvenWhenItsIdIsMissing()
        {
            TechnicalInventory Cpu(string name, string id) { var i = new TechnicalInventory(); i.Add("cpu", name, "WMI", DataConfidence.Detected, name + "|" + id); return i; }
            Assert.Single(TechnicalInventory.StructuredChanges(Cpu("Core i5-1145G7", "BFEB1"), Cpu("Core i7-1185G7", "")));
            Assert.Empty(TechnicalInventory.StructuredChanges(Cpu("Core i5-1145G7", "BFEB1"), Cpu("Core i5-1145G7", "")));
        }

        [Fact]
        public void ACollectedEmptyCategory_IsARealRemoval()
        {
            var after = Inv(ssd: null);
            after.SetCollection("storage", CollectionStatus.Collected);
            Assert.Equal("removed", Assert.Single(TechnicalInventory.StructuredChanges(Inv(), after)).Change);
        }

        [Fact]
        public void ACollectionFailure_IsNotHiddenByALaterSuccess()
        {
            var inv = new TechnicalInventory();
            inv.SetCollection("gpu", CollectionStatus.CollectionError, "timeout");
            inv.SetCollection("gpu", CollectionStatus.Collected);
            Assert.Equal(CollectionStatus.CollectionError, inv.CollectionOf("gpu"));
        }

        // ------------------------------------------------------------------ installed software

        [Fact]
        public void InstalledSoftware_IsDeduplicated_AndHiddenEntriesAreLeftOut()
        {
            var list = CollectedSoftware.Normalize(new[]
            {
                new InstalledProgram { Name = " Zoom ", Version = "6.1", Publisher = "" }, new InstalledProgram { Name = "Zoom", Version = "6.1", Publisher = "Zoom Video" },
                new InstalledProgram { Name = "7-Zip", Version = "24.08" }, new InstalledProgram { Name = "KB5031455", Hidden = true }, new InstalledProgram { Name = "" }, null,
            });
            Assert.Equal(new[] { "7-Zip", "Zoom" }, list.Select(p => p.Name));
            Assert.Equal("Zoom Video", list[1].Publisher);
        }

        [Theory]
        [InlineData(397568L, "on", true)]      // 0x61100: Defender, on and up to date
        [InlineData(397584L, "on", false)]     // 0x61110: definitions out of date
        [InlineData(393472L, "off", true)]     // 0x60100: off
        public void AntivirusProductState_IsDecoded(long state, string expected, bool upToDate)
        {
            Assert.Equal(expected, CollectedSoftware.AntivirusState(state));
            Assert.Equal(upToDate, CollectedSoftware.AntivirusUpToDate(state));
            Assert.Null(CollectedSoftware.AntivirusState(null));
        }

        // ------------------------------------------------------------------ queue on the USB

        private static readonly SnapshotLaptop Laptop = new SnapshotLaptop { Manufacturer = "LENOVO", Model = "20W0S22200", SerialNumber = "PF3ABCDE", SystemUuid = "4C4C4544-0042-3510-8054-B7C04F503033", BoardSerial = "Default string" };
        private HardwareSnapshotStore Queue() => new HardwareSnapshotStore(_dir, () => _now);

        [Fact]
        public void Snapshot_IsStoredExactly_AndReadBackWithItsHash()
        {
            var inv = Inv(); inv.Add("gpu", "Iris® Xe \"G7\" – ünï", "WMI");
            var snap = HardwareSnapshot.Create(inv, Laptop, inspectionId: "0f8fad5bd9cb469fa16570867728950e");
            Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", snap.InspectionId);
            Assert.Null(snap.ScanRequestId);
            Assert.Null(snap.Laptop["board_serial"]);           // a firmware placeholder is not an identifier
            Queue().Save(snap);
            Queue().Save(snap);                                  // again: harmless
            var back = Assert.Single(Queue().All());
            Assert.Equal(inv.ToJson(), back.Snapshot.InventoryJson);
            Assert.Equal(CanonicalJson.Sha256Hex(Encoding.UTF8.GetBytes(inv.ToJson())), back.Snapshot.Sha256);
            Assert.Equal(snap.SnapshotId, back.Snapshot.SnapshotId);
            Assert.Throws<InvalidOperationException>(() => Queue().Save(HardwareSnapshot.Create(Inv(battery: "B-9"), Laptop, id: snap.SnapshotId)));
        }

        [Fact]
        public void ADamagedSnapshot_IsQuarantined_AndADamagedStateMeansSendAgain()
        {
            var a = Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            var b = Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            Queue().MarkSent(b, "L1", "now");
            File.WriteAllText(a.Path, File.ReadAllText(a.Path).Replace("B-1", "B-X"));
            File.WriteAllText(b.Path.Replace(".json", ".state.json"), "{broken");
            var left = Assert.Single(Queue().All());
            Assert.Equal(b.Snapshot.SnapshotId, left.Snapshot.SnapshotId);
            Assert.Equal(SnapshotState.Queued, left.State);
            Assert.Contains(Directory.GetFiles(Path.Combine(_dir, "quarantine")), f => f.EndsWith(a.Snapshot.SnapshotId + ".json"));
        }

        [Fact]
        public void Cleanup_RemovesOnlyOldConfirmedSnapshots()
        {
            var q = Queue();
            var sent = q.Save(HardwareSnapshot.Create(Inv(), Laptop)); q.MarkSent(sent, "L", "t");
            q.Save(HardwareSnapshot.Create(Inv(), Laptop));
            _now = _now.AddDays(40);
            Assert.Equal(1, q.Cleanup(new RetentionPolicy { KeepDays = 30 }));
            Assert.Equal(SnapshotState.Queued, Assert.Single(q.All()).State);
            Assert.Equal(1, new UsbRecordStore(_dir, () => _now).FormatReadiness().SnapshotsNotSent);
        }

        // ------------------------------------------------------------------ upload

        private sealed class Hub : HttpMessageHandler
        {
            public readonly List<string> Calls = new List<string>();
            public readonly List<string> Bodies = new List<string>();
            public Func<string, string, HttpResponseMessage> Answer;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                string path = request.RequestUri.AbsolutePath, body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
                Calls.Add(path); Bodies.Add(body);
                if (path == "/v2/usb/heartbeat") return Json(200, "{\"status\":\"ACTIVE\",\"retention_days\":30}");
                return Answer(path, body) ?? Json(404, "{\"error\":\"NOT_FOUND\"}");
            }
            public int Count(string path) => Calls.Count(c => c == path);
        }

        private static HttpResponseMessage Json(int status, string json) => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        private const string SnapshotsPath = "/v2/hardware/snapshots", ClaimPath = "/v2/hardware/scan-requests/claim";

        private static HttpResponseMessage Receipt(string body, int status = 201, string sha = null)
        {
            var m = LenientJson.ParseObject(body);
            return Json(status, "{\"snapshot_id\":\"" + m["snapshot_id"] + "\",\"sha256\":\"" + (sha ?? m["sha256"]) + "\",\"laptop_id\":\"L-7\",\"received_at\":\"2026-12-13T10:00:01Z\"}");
        }

        private (PlatformSyncClient Client, Hub Hub) Server(Func<string, string, HttpResponseMessage> answer)
        {
            var hub = new Hub { Answer = answer };
            return (new PlatformSyncClient("https://hub.test", "key", new HttpClient(hub), () => _now), hub);
        }

        private Task<SyncPassResult> Sync(PlatformSyncClient c) => c.SyncAsync(new UsbRecordStore(_dir, () => _now), "2.3.0");

        [Theory]
        [InlineData(201)]
        [InlineData(200)]   // sent before, the answer was lost: the Hub already has it
        public async Task AConfirmedSnapshot_IsMarkedSent_AndNotSentAgain(int status)
        {
            Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            var (c, hub) = Server((p, b) => p == SnapshotsPath ? Receipt(b, status) : null);
            var r = await Sync(c);
            Assert.True(r.Success, string.Join(";", r.Errors));
            Assert.Equal(1, r.SnapshotsUploaded);
            Assert.Equal(0, r.SnapshotsPending);
            var s = Assert.Single(Queue().All());
            Assert.Equal(SnapshotState.Sent, s.State);
            Assert.Equal("L-7", s.LaptopId);
            await Sync(c);
            Assert.Equal(1, hub.Count(SnapshotsPath));

            var sent = LenientJson.ParseObject(hub.Bodies[hub.Calls.IndexOf(SnapshotsPath)]);
            Assert.Equal("bbtech.hardware-snapshot/1", sent["schema"]);
            Assert.Equal(new[] { "asset_tag", "board_serial", "manufacturer", "model", "serial_number", "system_uuid" }, ((Dictionary<string, object>)sent["laptop"]).Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(sent["sha256"], CanonicalJson.Sha256Hex(Encoding.UTF8.GetBytes((string)sent["inventory_json"])));
        }

        [Fact]
        public async Task AReceiptForOtherContent_DoesNotCountAsSent()
        {
            Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            var r = await Sync(Server((p, b) => p == SnapshotsPath ? Receipt(b, sha: new string('0', 64)) : null).Client);
            Assert.Equal(0, r.SnapshotsUploaded);
            Assert.Equal(SnapshotState.Queued, Assert.Single(Queue().All()).State);
            Assert.True(r.Success);
        }

        [Fact]
        public async Task AnOlderHub_KeepsSnapshotsQueued_WithoutAnErrorOrAnAttempt()
        {
            Queue().Save(HardwareSnapshot.Create(Inv(), Laptop)); Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            var (c, hub) = Server((p, b) => null);
            c.Laptop = Laptop;
            var r = await Sync(c);
            Assert.True(r.Success);
            Assert.True(r.SnapshotsUnsupported);
            Assert.Null(r.SnapshotMessage);
            Assert.Null(r.ScanRequested);
            Assert.Equal(2, r.SnapshotsPending);
            Assert.Equal(1, hub.Count(SnapshotsPath));
            Assert.All(Queue().All(), s => Assert.Equal(0, s.Attempts));
        }

        [Theory]
        [InlineData(500)]
        [InlineData(503)]
        [InlineData(429)]
        [InlineData(0)]     // no answer
        public async Task ATemporaryFailure_DoesNotFailTheSync_AndIsRetriedAfterAWait(int status)
        {
            Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            bool down = true;
            var (c, hub) = Server((p, b) => p != SnapshotsPath ? null : !down ? Receipt(b) : status == 0 ? throw new HttpRequestException("no route") : Json(status, "{}"));
            var r = await Sync(c);
            Assert.True(r.Success);
            Assert.NotNull(r.SnapshotMessage);
            Assert.Equal(1, Assert.Single(Queue().All()).Attempts);
            await Sync(c);                                                    // too early
            Assert.Equal(1, hub.Count(SnapshotsPath));
            down = false; _now = _now.AddMinutes(1);
            Assert.Equal(1, (await Sync(c)).SnapshotsUploaded);
        }

        [Theory]
        [InlineData(400)]
        [InlineData(409)]
        [InlineData(413)]
        public async Task APermanentRefusal_KeepsTheFile_AndIsNotRetried_AndTheNextOneIsStillSent(int status)
        {
            var bad = Queue().Save(HardwareSnapshot.Create(Inv(battery: "BAD"), Laptop));
            Queue().Save(HardwareSnapshot.Create(Inv(), Laptop));
            var (c, hub) = Server((p, b) => p != SnapshotsPath ? null : b.Contains("BAD") ? Json(status, "{\"message\":\"refused\"}") : Receipt(b));
            var r = await Sync(c);
            Assert.True(r.Success);
            Assert.Equal(1, r.SnapshotsRefused);
            Assert.Equal(1, r.SnapshotsUploaded);
            Assert.True(File.Exists(bad.Path));
            _now = _now.AddDays(3);
            await Sync(c);
            Assert.Equal(2, hub.Count(SnapshotsPath));
        }

        [Fact]
        public void Backoff_DoublesUpToThirtyMinutes_AndIgnoresAClockSetBack()
        {
            var q = Queue(); var s = q.Save(HardwareSnapshot.Create(Inv(), Laptop));
            for (int i = 0; i < 8; i++) q.MarkFailed(s, "x", false);
            Assert.False(s.Due(_now.AddMinutes(29)));
            Assert.True(s.Due(_now.AddMinutes(30)));
            Assert.True(s.Due(_now.AddYears(-2)));
        }

        // ------------------------------------------------------------------ remote scan requests

        private static string RequestJson(string operation = "HARDWARE_SCAN", string expires = "2026-12-13T11:00:00Z", string by = "Admin") =>
            "{\"request\":{\"request_id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"operation\":\"" + operation + "\",\"expires_at\":\"" + expires + "\",\"requested_by\":\"" + by + "\"}}";

        private async Task<ScanRequest> Claim(string json, DateTimeOffset? hubTime = null)
        {
            var (c, _) = Server((p, b) => { var r = Json(200, json); r.Headers.Date = hubTime; return p == ClaimPath ? r : null; });
            c.Laptop = Laptop;
            return (await Sync(c)).ScanRequested;
        }

        [Fact]
        public async Task ANormalSync_ClaimsARequest_WithTheLaptopIdentity()
        {
            var q = await Claim(RequestJson());
            Assert.Equal(ScanDecision.Run, q.Decide(_now));
            Assert.Equal("Admin", q.RequestedBy);
            Assert.Null(await Claim("{\"request\":null}"));
            Assert.Null(await Claim("{\"request\":{\"request_id\":5}}"));      // malformed: nothing runs
        }

        [Theory]
        [InlineData("RUN_COMMAND")]
        [InlineData("hardware_scan")]
        [InlineData("")]
        public async Task AnyOtherOperation_IsNotAllowed(string operation) =>
            Assert.Equal(ScanDecision.NotAllowed, (await Claim(RequestJson(operation))).Decide(_now));

        [Fact]
        public async Task ExpiredRequests_AreIgnored_UsingTheHubsClock()
        {
            Assert.Equal(ScanDecision.Expired, (await Claim(RequestJson(expires: "2026-12-13T09:59:00Z"))).Decide(_now));
            Assert.Equal(ScanDecision.Expired, (await Claim(RequestJson(expires: "soon"))).Decide(_now));
            // The laptop's clock is two hours fast; by the Hub's clock the request is still valid for 30 minutes.
            var hub = new DateTimeOffset(_now.AddHours(-2));
            var q = await Claim(RequestJson(expires: "2026-12-13T08:30:00Z"), hub);
            Assert.Equal(ScanDecision.Run, q.Decide(_now));
            Assert.Equal(ScanDecision.Expired, q.Decide(_now.AddMinutes(31)));
        }

        [Fact]
        public async Task AnUnidentifiedLaptop_DoesNotClaim()
        {
            var (c, hub) = Server((p, b) => Json(200, RequestJson()));
            Assert.Null(await c.ClaimScanRequestAsync(new SnapshotLaptop { Manufacturer = "LENOVO", SerialNumber = "Default string" }));
            Assert.Empty(hub.Calls);
        }

        [Fact]
        public async Task ScanStatus_IsRunningOrFailed_WithAShortPlainError()
        {
            var (c, hub) = Server((p, b) => Json(200, "{}"));
            var q = ScanRequest.FromMap(LenientJson.ParseObject("{\"request_id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"requested_by\":\"A\\u0007dmin\"}"));
            Assert.Equal("Admin", q.RequestedBy);
            Assert.True(await c.ReportScanStatusAsync(q, "FAILED", new string('x', 900)));
            Assert.Equal("/v2/hardware/scan-requests/0f8fad5b-d9cb-469f-a165-70867728950e/status", hub.Calls.Single());
            Assert.Equal(200, ((string)LenientJson.ParseObject(hub.Bodies.Single())["error"]).Length);
            await Assert.ThrowsAsync<ArgumentException>(() => c.ReportScanStatusAsync(q, "COMPLETED"));
        }
    }
}
