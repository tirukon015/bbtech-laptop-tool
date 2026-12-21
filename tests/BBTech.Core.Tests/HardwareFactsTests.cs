using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.13: memory modules, generation, speeds and slots, and the drive interface (NVMe, SATA), from what Windows
    /// reports to the request ITMS receives. These tests use made-up values: they prove the rules and the request,
    /// not that a particular laptop reports them.
    /// </summary>
    public sealed class HardwareFactsTests
    {
        private static KeyValuePair<int, int> Arr(int use, int devices) => new KeyValuePair<int, int>(use, devices);

        // ------------------------------------------------------------------ memory generation

        [Theory]
        [InlineData(26, 0, "DDR4")]
        [InlineData(34, 0, "DDR5")]
        [InlineData(24, 0, "DDR3")]
        [InlineData(30, 0, "LPDDR4")]
        [InlineData(35, 0, "LPDDR5")]
        [InlineData(0, 26, "DDR4")]      // SMBIOS silent: the older number is used
        [InlineData(2, 24, "DDR3")]      // SMBIOS "Unknown": the older number is used
        [InlineData(1, 0, "")]           // "Other" and nothing else: not reported, never a default
        [InlineData(0, 0, "")]
        [InlineData(25, 26, "")]         // a real SMBIOS type that is not a DDR generation is not overruled
        public void MemoryGeneration_FromWhatTheFirmwareReports(int smbios, int legacy, string expected) =>
            Assert.Equal(expected, HardwareFacts.MemoryGeneration(smbios, legacy));

        // ------------------------------------------------------------------ slots

        [Fact]
        public void Slots_PopulatedAndEmpty()
        {
            var m = Memory(Module(16, "DDR4", 3200, 3200), Module(8, "DDR4", 3200, 3200));
            m.TotalSlots = HardwareFacts.TotalMemorySlots(new[] { Arr(3, 4) }, m.Modules.Count);
            Assert.Equal(4, m.TotalSlots);
            Assert.Equal(2, m.PopulatedSlots);
            Assert.Equal(2, m.EmptySlots);
            Assert.Equal("2 of 4", HardwareFacts.SlotsLabel(m));
            Assert.Equal("16 GB + 8 GB", HardwareFacts.ModulesLabel(m));
        }

        [Fact]
        public void Slots_OnlySystemMemoryArraysCount()
        {
            // Use 3 = system memory; 4 = video memory, 7 = cache: those are not memory slots.
            Assert.Equal(2, HardwareFacts.TotalMemorySlots(new[] { Arr(3, 2), Arr(4, 1), Arr(7, 3) }, 1));
            Assert.Equal(4, HardwareFacts.TotalMemorySlots(new[] { Arr(3, 2), Arr(3, 2) }, 2));
            Assert.Equal(2, HardwareFacts.TotalMemorySlots(new[] { Arr(0, 2) }, 2));   // firmware left the use out
        }

        [Fact]
        public void Slots_NotReported_IsNotInvented()
        {
            Assert.Null(HardwareFacts.TotalMemorySlots(new KeyValuePair<int, int>[0], 2));
            Assert.Null(HardwareFacts.TotalMemorySlots(null, 2));
            Assert.Null(HardwareFacts.TotalMemorySlots(new[] { Arr(3, 0) }, 1));
            Assert.Null(HardwareFacts.TotalMemorySlots(new[] { Arr(3, 1) }, 2));        // fewer slots than modules cannot be right
            var m = Memory(Module(8, "DDR4", 2666, 2666));
            Assert.Null(m.EmptySlots);
            Assert.Equal("1 (total not reported)", HardwareFacts.SlotsLabel(m));
            Assert.Equal(HardwareFacts.NotReported, HardwareFacts.SlotsLabel(new MemoryDetails()));
        }

        // ------------------------------------------------------------------ speeds

        [Fact]
        public void Speed_RatedAndConfiguredAreDifferentFacts()
        {
            Assert.Equal("2667 MHz (rated 3200 MHz)", HardwareFacts.SpeedLabel(Module(16, "DDR4", 3200, 2667)));
            Assert.Equal("3200 MHz", HardwareFacts.SpeedLabel(Module(16, "DDR4", 3200, 3200)));
            Assert.Equal("4800 MHz", HardwareFacts.SpeedLabel(Module(16, "DDR5", 0, 4800)));
            Assert.Equal("3200 MHz (rated; configured speed not reported)", HardwareFacts.SpeedLabel(Module(16, "DDR4", 3200, 0)));
            Assert.Equal(HardwareFacts.NotReported, HardwareFacts.SpeedLabel(Module(16, "DDR4", 0, 0)));
        }

        [Fact]
        public void MixedModules_AreNamedAsMixed_NotAsTheFirstOne()
        {
            var m = Memory(Module(16, "DDR4", 3200, 3200), Module(8, "DDR4", 2666, 2666));
            Assert.Equal("DDR4", HardwareFacts.MemoryGenerationOf(m));
            Assert.Equal(0, HardwareFacts.OperatingSpeedOf(m));
            var mixed = Memory(Module(16, "DDR4", 3200, 3200), Module(8, "DDR5", 4800, 4800));
            Assert.Equal("Mixed", HardwareFacts.MemoryGenerationOf(mixed));
            Assert.Equal("", HardwareFacts.MemoryGenerationOf(Memory(Module(8, "", 0, 0))));
        }

        // ------------------------------------------------------------------ drive interface and kind

        [Theory]
        [InlineData("NVMe", "", "", "Samsung PM9A1", "NVMe")]
        [InlineData("SATA", "", "", "Samsung 870 EVO", "SATA")]
        [InlineData("RAID", "SCSI\\DISK&VEN_NVME&PROD_SAMSUNG_MZVL2512", "SCSI", "SAMSUNG MZVL2512HCJQ", "NVMe")]   // NVMe behind Intel RST
        [InlineData("RAID", "SCSI\\DISK&VEN_INTEL&PROD_RAID", "SCSI", "Intel Raid 0 Volume", "RAID")]               // no NVMe evidence: stays RAID
        [InlineData("SCSI", "", "SCSI", "KBG40ZNV256G KIOXIA NVMe", "NVMe")]
        [InlineData("", "IDE\\DISKST1000LM035", "IDE", "ST1000LM035-1RK172", "ATA")]     // Win32_DiskDrive names SATA and old ATA alike
        [InlineData("USB", "USBSTOR\\DISK", "USB", "SanDisk Ultra", "USB")]
        [InlineData("ATA", "", "", "Hitachi HTS5450", "ATA")]
        [InlineData("", "", "", "Mystery drive", "")]
        public void StorageInterface_FromEvidenceOnly(string bus, string pnp, string interfaceType, string model, string expected) =>
            Assert.Equal(expected, HardwareFacts.StorageInterface(bus, pnp, interfaceType, model));

        [Theory]
        [InlineData("SSD", "NVMe", false, "NVMe SSD")]
        [InlineData("SSD", "SATA", false, "SATA SSD")]     // an SSD is not NVMe because it is an SSD
        [InlineData("HDD", "SATA", false, "SATA HDD")]
        [InlineData("SSD", "", false, "SSD")]
        [InlineData("SSD", "RAID", false, "SSD")]
        [InlineData("HDD", "ATA", false, "HDD")]
        [InlineData("", "NVMe", false, "NVMe SSD")]
        [InlineData("", "SATA", false, "")]                // SATA alone does not say SSD or HDD
        [InlineData("", "", false, "")]
        [InlineData("SSD", "USB", true, "USB SSD")]
        [InlineData("", "USB", true, "USB drive")]
        public void StorageKind_NeverCallsASataDriveNvme(string media, string iface, bool external, string expected) =>
            Assert.Equal(expected, HardwareFacts.StorageKind(media, iface, external));

        [Theory]
        [InlineData("", "SAMSUNG MZVL2512HCJQ-00BL7", "Samsung")]
        [InlineData("", "WDC PC SN730 SDBQNTY-512G", "Western Digital")]
        [InlineData("", "ST1000LM035-1RK172", "Seagate")]
        [InlineData("", "CT500MX500SSD1", "Crucial")]
        [InlineData("", "KINGSTON SA400S37240G", "Kingston")]
        [InlineData("(Standard disk drives)", "SK hynix BC711", "SK hynix")]
        [InlineData("Phison", "PS5013 256GB", "Phison")]                       // what Windows reports comes first
        [InlineData("", "STORAGE DEVICE", "")]                                  // "ST" without a digit is not Seagate
        [InlineData("", "Generic Flash", "")]
        [InlineData("(Standard disk drives)", "", "")]
        public void StorageManufacturer_ReportedOrKnownFromTheModel(string reported, string model, string expected) =>
            Assert.Equal(expected, HardwareFacts.StorageManufacturer(reported, model));

        [Fact]
        public void UnknownValues_SayNotReported()
        {
            Assert.Equal("Not reported", HardwareFacts.OrNotReported(""));
            Assert.Equal("Not reported", HardwareFacts.OrNotReported(null));
            Assert.Equal("Not reported", HardwareFacts.OrNotReported("Unknown"));
            Assert.Equal("DDR4", HardwareFacts.OrNotReported(" DDR4 "));
        }

        // ------------------------------------------------------------------ the request ITMS receives

        private static DetectionResult Laptop()
        {
            var r = new DetectionResult { Brand = "Lenovo", Model = "ThinkPad", ModelNumber = "T14 Gen 2", Ram = "24 GB", Storage = "512 GB SSD + 1 TB SSD + 1 TB HDD" };
            r.Memory.TotalBytes = 24L << 30; r.Memory.FromModules = true; r.Memory.TotalSlots = 2;
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 16L << 30, SpeedMhz = 2667, RatedMts = 3200, ConfiguredMts = 2667, Type = "DDR4", Slot = "DIMM 1", Manufacturer = "Samsung", PartNumber = "M471A2K43DB1-CWE" });
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 8L << 30, SpeedMhz = 2667, RatedMts = 2667, ConfiguredMts = 2667, Type = "DDR4", Slot = "DIMM 2", Manufacturer = "Kingston", PartNumber = "KVR26S19S8/8" });
            r.StorageDevices.Add(new StorageDevice { Model = "SAMSUNG MZVL2512HCJQ", CapacityBytes = 512110190592, CapacityLabel = "512 GB", MediaType = "SSD", BusType = "NVMe", Interface = "NVMe", Manufacturer = "Samsung", IsSystemDisk = true, FirmwareVersion = "GXA7" });
            r.StorageDevices.Add(new StorageDevice { Model = "CT1000MX500SSD1", CapacityBytes = 1000204886016, CapacityLabel = "1 TB", MediaType = "SSD", BusType = "SATA", Interface = "SATA", Manufacturer = "Crucial", IsSystemDisk = false });
            r.StorageDevices.Add(new StorageDevice { Model = "ST1000LM035", CapacityBytes = 1000204886016, CapacityLabel = "1 TB", MediaType = "HDD", BusType = "SATA", Interface = "SATA", Manufacturer = "Seagate", IsSystemDisk = false });
            r.StorageDevices.Add(new StorageDevice { Model = "SanDisk Ultra", CapacityBytes = 32L << 30, CapacityLabel = "32 GB", MediaType = "", BusType = "USB", Interface = "USB", IsExternal = true });
            return r;
        }

        private const string Id = "c1b560d6-329b-4546-acd6-f6a1d3ba1756";
        private static string Flat(string json) => Regex.Replace(json, "\\s+", "");

        [Fact]
        public void DirectRequest_CarriesSlotsGenerationAndBothSpeeds()
        {
            string json = Flat(ItmsPayload.BuildInspectionPayload(Laptop(), Id));
            Assert.Contains("\"total_slots\":2", json);
            Assert.Contains("\"populated_slots\":2", json);
            Assert.Contains("\"empty_slots\":0", json);
            Assert.Contains("\"type\":\"DDR4\"", json);
            Assert.Contains("\"rated_speed_mhz\":3200", json);
            Assert.Contains("\"configured_speed_mhz\":2667", json);
            Assert.Contains("\"part_number\":\"M471A2K43DB1-CWE\"", json);
            Assert.Contains("\"manufacturer\":\"Kingston\"", json);
            // the keys ITMS already reads are still there, with the same meaning
            Assert.Contains("\"total_bytes\":" + (24L << 30), json);
            Assert.Contains("\"speed_mhz\":2667", json);
            Assert.Contains("\"from_modules\":true", json);
        }

        [Fact]
        public void DirectRequest_NamesEveryDrivesInterfaceAndKind()
        {
            string json = Flat(ItmsPayload.BuildInspectionPayload(Laptop(), Id));
            Assert.Contains("\"storage_device_count\":3", json);                       // the USB stick is not a drive of the laptop
            Assert.Equal(1, Regex.Matches(json, "\"storage_type\":\"NVMeSSD\"").Count);
            Assert.Equal(1, Regex.Matches(json, "\"storage_type\":\"SATASSD\"").Count);
            Assert.Equal(1, Regex.Matches(json, "\"storage_type\":\"SATAHDD\"").Count);
            Assert.Equal(1, Regex.Matches(json, "\"interface\":\"NVMe\"").Count);
            Assert.Equal(2, Regex.Matches(json, "\"interface\":\"SATA\"").Count);
            Assert.Contains("\"manufacturer\":\"Crucial\"", json);
            Assert.Contains("\"firmware_version\":\"GXA7\"", json);
            Assert.Contains("\"bus_type\":\"NVMe\"", json);                            // the older key stays
            Assert.Contains("\"media_type\":\"HDD\"", json);
        }

        [Fact]
        public void DirectRequest_UnknownValuesAreNotFilledIn()
        {
            var r = new DetectionResult { Brand = "Acme", Ram = "8 GB", Storage = "256 GB" };
            r.Memory.TotalBytes = 8L << 30;                                             // Windows total only: no module was listed
            r.StorageDevices.Add(new StorageDevice { Model = "Mystery", CapacityBytes = 256L << 30, CapacityLabel = "256 GB" });
            string json = Flat(ItmsPayload.BuildInspectionPayload(r, Id));
            Assert.DoesNotContain("total_slots", json);
            Assert.DoesNotContain("empty_slots", json);
            Assert.DoesNotContain("populated_slots", json);
            Assert.Contains("\"modules\":[]", json);
            Assert.Contains("\"media_type\":\"\"", json);
            Assert.Contains("\"interface\":\"\"", json);
            Assert.Contains("\"storage_type\":\"\"", json);
            Assert.Contains("\"manufacturer\":\"\"", json);
            Assert.DoesNotContain("NVMe", json);
            Assert.DoesNotContain("DDR", json);
        }

        [Fact]
        public void DirectRequest_SlotTotalNotReported_IsLeftOut()
        {
            var r = Laptop(); r.Memory.TotalSlots = null;
            string json = Flat(ItmsPayload.BuildInspectionPayload(r, Id));
            Assert.Contains("\"populated_slots\":2", json);
            Assert.DoesNotContain("total_slots", json);
            Assert.DoesNotContain("empty_slots", json);
        }

        [Fact]
        public void CompactQr_SaysWhatMemoryAndEveryDriveIs()
        {
            string json = Flat(ItmsPayload.BuildCompactInspectionPayload(Laptop(), Id));
            Assert.Contains("\"memory_details\"", json);
            Assert.Contains("\"total_slots\":2", json);
            Assert.Contains("\"type\":\"DDR4\"", json);
            Assert.Contains("\"storage_type\":\"NVMeSSD\"", json);
            Assert.Contains("\"storage_type\":\"SATASSD\"", json);
            Assert.Contains("\"storage_type\":\"SATAHDD\"", json);
            Assert.DoesNotContain("SanDisk", json);                                    // external drives are not the laptop's storage
        }

        [Fact]
        public void TheDriveKindOnTheModel_FollowsItsInterface()
        {
            var drives = Laptop().StorageDevices;
            Assert.Equal(new[] { "NVMe SSD", "SATA SSD", "SATA HDD", "USB drive" }, drives.Select(d => d.Kind).ToArray());
            Assert.Equal(3, HardwareFacts.InternalDriveCount(drives));
            // a drive detected before 2.13 has no Interface: the bus Windows named is used
            Assert.Equal("SATA SSD", new StorageDevice { MediaType = "SSD", BusType = "SATA" }.Kind);
        }

        [Fact]
        public void UpdateRequest_NamesTheRequestItReplaces_AndIsLeftOutOtherwise()
        {
            const string earlier = "436175de-684f-4be4-ab5e-435adf28e0db";
            string update = Flat(ItmsPayload.BuildInspectionPayload(Laptop(), Id, updatesRequestId: earlier));
            Assert.Contains("\"updates_request_id\":\"" + earlier + "\"", update);
            Assert.Contains("\"request_id\":\"" + Id + "\"", update);
            Assert.DoesNotContain("updates_request_id", ItmsPayload.BuildInspectionPayload(Laptop(), Id));
            Assert.DoesNotContain("updates_request_id", ItmsPayload.BuildInspectionPayload(Laptop(), Id, updatesRequestId: "  "));
            Assert.DoesNotContain("updates_request_id", ItmsPayload.BuildInspectionPayload(Laptop(), Id, updatesRequestId: Id));   // a request cannot replace itself
        }

        private static MemoryModule Module(int gb, string type, int rated, int configured) =>
            new MemoryModule { CapacityBytes = (long)gb << 30, Type = type, RatedMts = rated, ConfiguredMts = configured, SpeedMhz = configured > 0 ? configured : rated };

        private static MemoryDetails Memory(params MemoryModule[] modules)
        {
            var m = new MemoryDetails { FromModules = true };
            m.Modules.AddRange(modules);
            m.TotalBytes = modules.Sum(x => x.CapacityBytes);
            return m;
        }
    }
}
