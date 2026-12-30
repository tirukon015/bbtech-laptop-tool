using System;
using System.Collections.Generic;
using System.IO;
using BBTech.Core.Identity;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Testing;

/// <summary>
/// The Windows Laptop Tool's own code (ItmsPayload.BuildInspectionPayload) describing the computer of
/// diag/web/tests/fixtures/macbook-pro-m1.json. All values are made up.
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        var at = new DateTime(2026, 12, 30, 10, 15, 30, DateTimeKind.Unspecified);
        var d = new DetectionResult
        {
            Brand = "Apple", Model = "MacBook Pro", ModelNumber = "MacBookPro17,1", Cpu = "M1", Generation = "M1", Ram = "16 GB", Storage = "512 GB SSD",
            BatteryHealth = "87%", DetectedAt = at, ToolVersion = "diag-1.0.0",
            System = new SystemDetails
            {
                RawManufacturer = "Apple Inc.", RawModel = "MacBook Pro (13-inch, M1, 2020)", SystemFamily = "MacBook Pro", ProductCode = "MacBookPro17,1", SystemSku = "MYD92",
                SerialNumber = "C02TEST0Q05D", SystemUuid = "6A3F2C10-1B2D-51B2-A85C-D5A1A3B0C9E1", BiosVersion = "11881.61.3", ComputerName = "Test Mac", ChassisType = "Laptop",
                IsPortable = true, OperatingSystem = "macOS 15.2",
            },
            CpuDetails = new CpuDetails { FullName = "Apple M1", Vendor = "Apple", Cores = 8, LogicalProcessors = 8 },
            Memory = new MemoryDetails { TotalBytes = 17179869184 },
            StorageDevices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    Model = "APPLE SSD AP0512Q", CapacityBytes = 500277790720, CapacityLabel = "512 GB", MediaType = "SSD", BusType = "Apple Fabric", Interface = "NVMe", Manufacturer = "Apple",
                    FirmwareVersion = "1161.80.", SerialNumber = "0ba0000000000001", WindowsHealth = "SMART Verified", IsSystemDisk = true, DeviceId = "disk0", WearPercentUsed = 3, PowerOnHours = 812,
                    TemperatureC = 31, HealthPercent = 97, HealthAssessment = "Healthy", DiagnosticDetails = "97% life remaining.", HealthSource = "NVMe SMART log", PowerOnTime = "812 hours", Temperature = "31 °C",
                },
            },
            Battery = new BatteryDetails
            {
                Present = true, BatteryCount = 1, Name = "bq40z651", Manufacturer = "SMP", PowerState = "AC power", ChargePercent = 80, CycleCount = 143, HealthPercent = 87.9, AcAdapterConnected = true,
                ChargingStatus = "Charging", Source = "BBTECH DIAG agent (full 4433 mAh of design 5044 mAh)",
            },
            Gpus = new List<GpuDetails> { new GpuDetails { Name = "Apple M1", Manufacturer = "Apple" } },
            Display = new DisplayDetails { DisplayCount = 1, Resolution = "2560 x 1600", RefreshRateHz = 60, PhysicalSizeInches = 13.3, PanelModel = "Color LCD" },
            Peripherals = new PeripheralDetails
            {
                WebcamName = "FaceTime HD Camera", MicrophoneName = "MacBook Pro Microphone", SpeakerName = "MacBook Pro Speakers", WifiAdapter = "Wi-Fi (BCM4378)", BluetoothAdapter = "BCM4378",
                FingerprintReader = "Touch ID", SecureBootEnabled = true,
            },
            Condition = new PhysicalConditionDetails { Grade = "Grade B", ScreenCondition = "No damage", LidCover = "Light scratches", Hinges = "Firm", Notes = "Clean machine." },
            Accessories = new AccessoryDetails { ChargerIncluded = true, ChargerWattage = 61, ConnectorType = "USB-C" },
            FieldQualities = new List<FieldQualityInfo>
            {
                new FieldQualityInfo { FieldName = "board_serial", Status = "UNAVAILABLE", Source = "BBTECH DIAG agent", Reason = "Not readable without administrator rights." },
            },
            Warnings = new List<string> { "board_serial: Not readable without administrator rights." },
        };
        TestItem Item(HardwareTest t, TestState s, string notes, int minute)
        {
            var i = new TestItem(t, "", TestCatalog.IsRequired(t));
            if (s != TestState.NotTested) { i.Complete(s, notes); i.CompletedAt = at.AddMinutes(minute); i.Required = true; }
            return i;
        }
        var tests = new[]
        {
            Item(HardwareTest.Display, TestState.Pass, "Patterns viewed 5/5", 1), Item(HardwareTest.ScreenColour, TestState.Pass, "", 2), Item(HardwareTest.Keyboard, TestState.Fail, "78/79 keys Q does not respond", 3),
            Item(HardwareTest.Touchpad, TestState.Pass, "", 4), Item(HardwareTest.Speaker, TestState.Warning, "Left channel quiet", 5), Item(HardwareTest.Battery, TestState.Pass, "Health 87%, 143 cycles", 6),
            Item(HardwareTest.Storage, TestState.NotTested, "", 0), Item(HardwareTest.Bluetooth, TestState.CouldNotCheck, "", 7),
        };
        string json = ItmsPayload.BuildInspectionPayload(d, "3f0c6a52-7d0e-4b60-9f0e-1f2d3c4b5a69", "Inspector One", TestText.Label(OverallResultCalculator.Calculate(tests)), tests, salesChannel: "FC");
        File.WriteAllText(args[0], json + "\n");
        var id = IdentityFactory.From(d);
        File.WriteAllText(args[1], "{\n  \"serial\": \"" + id.SerialHash + "\",\n  \"uuid\": \"" + id.UuidHash + "\",\n  \"fingerprint\": \"" + id.Fingerprint + "\"\n}\n");
    }
}
