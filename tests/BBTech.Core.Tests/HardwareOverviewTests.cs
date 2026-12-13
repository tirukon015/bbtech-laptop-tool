using System;
using System.IO;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    public class HardwareOverviewTests
    {
        private static DetectionResult Laptop()
        {
            var r = new DetectionResult { Brand = "Lenovo", Model = "ThinkPad T14 Gen 2", ModelNumber = "20W0S22200", Cpu = "Core i5-1145G7", Generation = "11th Gen", Ram = "16 GB", Storage = "512 GB SSD" };
            r.System = new SystemDetails { RawManufacturer = "LENOVO", RawModel = "20W0S22200", SerialNumber = "PF3ABCDE", OperatingSystem = "Microsoft Windows 11 Pro 10.0.26100",
                WindowsVersion = "24H2", WindowsBuild = "26100.2314", BiosVersion = "N34ET60W", BiosReleaseDate = "20230517000000.000000+000" };
            r.CpuDetails = new CpuDetails { FullName = "11th Gen Intel(R) Core(TM) i5-1145G7 @ 2.60GHz", Cores = 4, LogicalProcessors = 8, MaxClockMhz = 2600 };
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 8L << 30, Type = "DDR4", RatedMts = 3200, ConfiguredMts = 2667, Slot = "ChannelA-DIMM0", Manufacturer = "Samsung" });
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 8L << 30, Type = "DDR4", RatedMts = 3200, ConfiguredMts = 2667, Slot = "ChannelB-DIMM0", Manufacturer = "Samsung" });
            r.StorageDevices.Add(new StorageDevice { Model = "Samsung PM9A1", CapacityLabel = "512 GB", MediaType = "SSD", BusType = "NVMe", HealthPercent = 97, HealthAssessment = "Healthy", PowerOnHours = 3120 });
            r.Battery = new BatteryDetails { Present = true, HealthPercent = 84.44, FullChargeCapacityMWh = 42220, DesignCapacityMWh = 50000, CycleCount = 212 };
            r.Peripherals.SecureBootEnabled = true; r.Peripherals.TpmVersion = "2.0, 0, 1.38"; r.Peripherals.WifiAdapter = "Intel(R) Wi-Fi 6 AX201";
            r.Display.Resolution = "1920 x 1080"; r.Display.RefreshRateHz = 60;
            return r;
        }

        private static string Value(HardwareOverview o, string label) => o.Groups.SelectMany(g => g.Rows).Single(x => x.Label == label).Value;

        [Fact]
        public void ShowsWhatWasDetected()
        {
            var o = HardwareOverview.Build(Laptop());
            Assert.Equal("Lenovo ThinkPad T14 Gen 2 20W0S22200", o.Title);
            Assert.Equal("4 / 8", Value(o, "Cores / threads"));
            Assert.Equal("2667 MT/s (rated 3200)", Value(o, "Speed"));
            Assert.Equal("512 GB SSD · NVMe · Samsung PM9A1", Value(o, "Drive"));
            Assert.Equal("97% · Healthy · 3,120 h in use", Value(o, "Drive health"));
            Assert.Equal("84.4%", Value(o, "Health"));
            Assert.Equal("42,220 of 50,000 mWh", Value(o, "Capacity"));
            Assert.Equal("24H2 (build 26100.2314)", Value(o, "Windows version"));
            Assert.Equal("17 May 2023", Value(o, "BIOS date"));
            Assert.Equal("On", Value(o, "Secure Boot"));
            Assert.Equal("Version 2.0", Value(o, "TPM"));
            Assert.Equal("S/N PF3ABCDE  ·  Core i5-1145G7  ·  16 GB  ·  512 GB SSD", o.Summary);
            Assert.Contains("  Serial number: PF3ABCDE\r\n", o.ToText());
        }

        [Fact]
        public void NothingDetected_IsNotAvailableEverywhere_NeverInvented()
        {
            foreach (var o in new[] { HardwareOverview.Build(null), HardwareOverview.Build(new DetectionResult()) })
            {
                Assert.All(o.Groups.SelectMany(g => g.Rows), row => { Assert.Equal("Not available", row.Value); Assert.False(row.Available); });
                Assert.Equal("Laptop not identified", o.Title);
                Assert.Equal("", o.Summary);
            }
        }

        [Fact]
        public void FirmwarePlaceholdersAreNotShownAsValues()
        {
            var r = Laptop();
            r.System.SerialNumber = "To be filled by O.E.M.";
            Assert.Equal("Not available", Value(HardwareOverview.Build(r), "Serial number"));
            Assert.Null(HardwareOverview.Build(r).Serial);
        }

        [Fact]
        public void TheModelCodeIsNotShownTwice_AndLabelsAreUniquePerGroup()
        {
            var r = Laptop();
            Assert.DoesNotContain(HardwareOverview.Build(r).Groups[0].Rows, x => x.Label == "System model");
            r.System.RawModel = "T14G2";
            Assert.Equal("T14G2", Value(HardwareOverview.Build(r), "System model"));
            r.StorageDevices.Add(new StorageDevice { Model = "WD", CapacityLabel = "1 TB", MediaType = "HDD", BusType = "SATA" });
            foreach (var g in HardwareOverview.Build(r).Groups) Assert.Equal(g.Rows.Count, g.Rows.Select(x => x.Label).Distinct().Count());
        }

        [Fact]
        public void UnreadSsdHealth_IsNotAvailable_NotHealthy()
        {
            var r = Laptop();
            r.StorageDevices[0].HealthPercent = null; r.StorageDevices[0].HealthAssessment = ""; r.StorageDevices[0].PowerOnHours = null;
            Assert.Equal("Not available", Value(HardwareOverview.Build(r), "Drive health"));
        }

        [Theory]
        [InlineData("2023-05-17", "17 May 2023")]
        [InlineData("20239917", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void FirmwareDates(string raw, string expected) => Assert.Equal(expected, HardwareOverview.FirmwareDate(raw));
    }
}
