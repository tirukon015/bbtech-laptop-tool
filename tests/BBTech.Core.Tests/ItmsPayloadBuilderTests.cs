using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    public class ItmsPayloadBuilderTests
    {
        private static SealedInspection WithInventory(Action<TechnicalInventory> fill, Action<InspectionDocument> edit = null)
        {
            var doc = InspectionDocumentTests.NewHardwareDocument();
            var inv = new TechnicalInventory { CapturedAt = InspectionDocumentTests.T0 };
            fill(inv);
            doc.Components = InventoryMapper.FromTechnicalInventory(inv);
            edit?.Invoke(doc);
            return SealedInspection.Seal(doc);
        }

        private static Dictionary<string, object> Device(Dictionary<string, object> p) => (Dictionary<string, object>)p["device"];
        private static List<Dictionary<string, object>> Drives(Dictionary<string, object> p) => ((List<object>)p["storage_devices"]).Cast<Dictionary<string, object>>().ToList();

        [Fact]
        public void Payload_PassesTheItmsValidatorShape()
        {
            var s = SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());
            var p = ItmsPayloadBuilder.Build(s);
            Assert.Equal("1.0", p["schema_version"]);
            Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", (string)p["request_id"]);
            Assert.All(Device(p).Values, v => Assert.IsType<string>(v));
            Assert.Equal("PF3ABCDE", Device(p)["serial_number"]);
            Assert.Equal("Employee A", p["tested_by"]);
            Assert.Equal("PASS", p["overall_result"]);
            var test = ((List<object>)p["tests"]).Cast<Dictionary<string, object>>().First();
            Assert.True(test.ContainsKey("test_id") && test.ContainsKey("name") && test.ContainsKey("notes"));
            Assert.Equal(s.Sha256, CanonicalJson.Sha256Hex(p["bbtech_record"]));
        }

        [Fact]
        public void MissingMeasurements_AreOmitted_NotInvented()
        {
            var s = WithInventory(inv =>
            {
                inv.Add("storage", "Unknown disk", "WMI").SetUnknown("percentage_used", UnknownReason.ReadFailed).SetUnknown("health_status", UnknownReason.ReadFailed);
                inv.Add("battery", "Battery", "WMI").SetUnknown("health_percent", UnknownReason.ReadFailed);
            });
            var p = ItmsPayloadBuilder.Build(s);
            Assert.False(Device(p).ContainsKey("battery_health"));
            Assert.False(Device(p).ContainsKey("ram"));
            Assert.False(p.ContainsKey("battery_details"));
            Assert.Equal("READ ERROR", Device(p)["ssd_health"]);
            var d = Drives(p).Single();
            Assert.Equal("READ ERROR", d["health_assessment"]);   // explicit, so ITMS's "GOOD" default never applies
            Assert.False(d.ContainsKey("health_percent"));
            Assert.False(d.ContainsKey("wear_percent"));
            Assert.Null(d["is_system_drive"]);
        }

        [Fact]
        public void SystemDriveIsFirst_AndWearBecomesRemainingLife()
        {
            var s = WithInventory(inv =>
            {
                inv.Add("storage", "Data HDD", "WMI").Set("system_disk", "false").Set("media_type", "HDD").Set("capacity_label", "1 TB");
                inv.Add("storage", "System NVMe", "WMI").Set("system_disk", "true").Set("media_type", "SSD").Set("capacity_label", "512 GB")
                   .Set("percentage_used", 7).SetCalculated("health_status", "HEALTHY", "rules");
            });
            var p = ItmsPayloadBuilder.Build(s);
            var drives = Drives(p);
            Assert.Equal("System NVMe", drives[0]["model"]);
            Assert.Equal(true, drives[0]["is_system_drive"]);
            Assert.Equal(93L, drives[0]["health_percent"]);
            Assert.Equal("93% (HEALTHY)", Device(p)["ssd_health"]);
            Assert.Equal("512 GB SSD + 1 TB HDD", Device(p)["storage"]);
        }

        [Fact]
        public void RamAndBattery_AreSummarisedOnlyFromMeasuredValues()
        {
            var s = WithInventory(inv =>
            {
                inv.Add("ram_module", "A", "SMBIOS").Set("capacity_bytes", 8589934592L).Set("memory_type", "DDR4");
                inv.Add("ram_module", "B", "SMBIOS").Set("capacity_bytes", 8589934592L).Set("memory_type", "DDR4");
                inv.Add("battery", "Battery", "WMI").SetCalculated("health_percent", "84.6", "full / design");
            });
            var p = ItmsPayloadBuilder.Build(s);
            Assert.Equal("16GB DDR4", Device(p)["ram"]);
            Assert.Equal("85%", Device(p)["battery_health"]);
            Assert.Equal(85L, ((Dictionary<string, object>)p["battery_details"])["health_percent"]);
        }

        [Theory]
        [InlineData(TestStatus.Pass, "PASS")]
        [InlineData(TestStatus.Fail, "FAIL")]
        [InlineData(TestStatus.CouldNotCheck, "COULD NOT CHECK")]
        [InlineData(TestStatus.NotTested, "NOT TESTED")]
        public void TestStatuses_UseWordsItmsShowsCorrectly(string status, string expected) =>
            Assert.Equal(expected, ItmsPayloadBuilder.ItmsTestStatus(status));

        [Fact]
        public void CorrectionUsesItsOwnRequestId()
        {
            var s = SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());
            var r2 = SealedInspection.Seal(s.Revise("fix"));
            Assert.NotEqual(ItmsPayloadBuilder.Build(s)["request_id"], ItmsPayloadBuilder.Build(r2)["request_id"]);
            Assert.Equal(2L, ItmsPayloadBuilder.Build(r2)["inspection_revision"]);
        }
    }
}
