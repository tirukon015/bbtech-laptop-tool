using System;
using System.Collections.Generic;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    public class SsdHealthEngineTests
    {
        // Statuses are exactly Healthy / Warning / Critical / Unknown / Not Supported / Read Error.
        // (Earlier versions split the healthy range into OPTIMAL >= 90 % and GOOD 80-89 %.)
        [Theory]
        [InlineData(100, SsdHealthStatus.Healthy)]
        [InlineData(95, SsdHealthStatus.Healthy)]
        [InlineData(90, SsdHealthStatus.Healthy)]
        [InlineData(89, SsdHealthStatus.Healthy)]
        [InlineData(80, SsdHealthStatus.Healthy)]
        [InlineData(79, SsdHealthStatus.Warning)]
        [InlineData(50, SsdHealthStatus.Warning)]
        [InlineData(49, SsdHealthStatus.Critical)]
        [InlineData(0, SsdHealthStatus.Critical)]
        public void EvaluateStatus_CategorizesHealthPercentagesCorrectly(int health, SsdHealthStatus expected)
        {
            var status = PhysicalSsdHealthResult.EvaluateStatus(health);
            Assert.Equal(expected, status);
        }

        [Fact]
        public void EvaluateStatus_WindowsStatusOverridesWhenCritical()
        {
            // Even if health percent was not populated, Windows Unhealthy should be Critical
            var status1 = PhysicalSsdHealthResult.EvaluateStatus(null, "Unhealthy");
            Assert.Equal(SsdHealthStatus.Critical, status1);

            var status2 = PhysicalSsdHealthResult.EvaluateStatus(null, "Warning");
            Assert.Equal(SsdHealthStatus.Warning, status2);

            var status3 = PhysicalSsdHealthResult.EvaluateStatus(null, "Healthy");
            Assert.Equal(SsdHealthStatus.Healthy, status3);

            // Windows "Unknown" (or nothing) decides nothing.
            Assert.Equal(SsdHealthStatus.Unknown, PhysicalSsdHealthResult.EvaluateStatus(null, "Unknown"));
            Assert.Equal(SsdHealthStatus.Unknown, PhysicalSsdHealthResult.EvaluateStatus(null, null));
        }

        [Fact]
        public void SsdHealthMatcher_CorrelatesHdSentinelDisks_ToDiscoveredStorageDevices_BySerial()
        {
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "Samsung SSD 980 PRO 1TB",
                    SerialNumber = "S5GXNF0R123456A",
                    BusType = "NVMe",
                    WindowsHealth = "Healthy",
                    CapacityLabel = "1.0 TB",
                    CapacityBytes = 1000204886016,
                    IsExternal = false
                }
            };

            var hdsDisks = new List<HdSentinelDisk>
            {
                new HdSentinelDisk
                {
                    Model = "Samsung SSD 980 PRO 1TB",
                    SerialNumber = "S5GXNF0R123456A",
                    HealthPercent = 99,
                    PerformancePercent = 100,
                    Temperature = "38 °C",
                    PowerOnTime = "124 days, 6 hours",
                    Description = "The status of the solid state disk is PERFECT. No bad or weak sectors were found.",
                    Interface = "NVMe",
                    TotalSize = "1000 GB"
                }
            };

            var result = SsdHealthMatcher.Correlate(devices, hdsDisks, "HD Sentinel Pro (v6.30)");

            Assert.True(result.Success);
            Assert.Single(result.Disks);
            var d = result.Disks[0];

            Assert.Equal("Samsung SSD 980 PRO 1TB", d.Model);
            Assert.Equal(99, d.HealthPercent);
            Assert.Equal(100, d.PerformancePercent);
            Assert.Equal("38 °C", d.Temperature);
            Assert.Equal("124 days, 6 hours", d.PowerOnTime);
            Assert.Equal(SsdHealthStatus.Healthy, d.Status);
            Assert.Equal("Healthy", d.StatusLabel);
            Assert.Contains("serial", d.StatusReason);
            Assert.Equal("HD Sentinel Pro (v6.30)", d.DataSource);
            Assert.Contains("PERFECT", d.DiagnosticDetails);
            Assert.True(result.AllHealthy);
            Assert.False(result.AnyBadDrives);
            Assert.Equal(0, result.UnmatchedReportEntries);

            // Verify synchronization to underlying StorageDevice model
            Assert.Equal(99, devices[0].HealthPercent);
            Assert.Equal(100, devices[0].PerformancePercent);
            Assert.Equal("Healthy", devices[0].HealthAssessment);
        }

        [Fact]
        public void SsdHealthMatcher_RefusesHdSentinelEntry_MatchingOnlyByModelOrDiskNumber()
        {
            // Same SSD model, same disk number, but a different drive (e.g. a report left on the USB stick by
            // another laptop): its 12 % health must NOT be attached to this laptop's drive.
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = "0",
                    Model = "Micron 2450 NVMe 512GB",
                    SerialNumber = "21402B6E1A2F",
                    BusType = "NVMe",
                    WindowsHealth = "Healthy",
                }
            };
            var hdsDisks = new List<HdSentinelDisk>
            {
                new HdSentinelDisk { DiskNumber = 0, Model = "Micron 2450 NVMe 512GB", SerialNumber = "20290C4B9D11", HealthPercent = 12 },
                new HdSentinelDisk { DiskNumber = 0, Model = "Micron 2450 NVMe 512GB", SerialNumber = "", HealthPercent = 12 },
            };

            var result = SsdHealthMatcher.Correlate(devices, hdsDisks, "HD Sentinel Pro (v6.30)");

            Assert.Single(result.Disks); // unmatched report entries are not reported as drives of this laptop
            Assert.Null(result.Disks[0].HealthPercent);
            Assert.NotEqual(SsdHealthStatus.Critical, result.Disks[0].Status);
            Assert.Equal(2, result.UnmatchedReportEntries);
            Assert.Contains("did not match a detected drive by serial number", result.SummaryMessage);
            Assert.Null(devices[0].HealthPercent);
        }

        [Fact]
        public void SsdHealthMatcher_RefusesHdSentinelEntry_WhenDetectedDriveHasNoSerial()
        {
            var devices = new List<StorageDevice> { new StorageDevice { DeviceId = "0", Model = "Kingston A400 240GB", SerialNumber = "" } };
            var hdsDisks = new List<HdSentinelDisk> { new HdSentinelDisk { DiskNumber = 0, Model = "Kingston A400 240GB", SerialNumber = "50026B7784A1B2C3", HealthPercent = 97 } };

            var result = SsdHealthMatcher.Correlate(devices, hdsDisks);

            Assert.Null(result.Disks[0].HealthPercent);
            Assert.Equal(1, result.UnmatchedReportEntries);
        }

        [Fact]
        public void SsdHealthMatcher_FallsBackToNVMeWear_WhenNoHdSentinelAvailable()
        {
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "KIOXIA KBG40ZNV512G",
                    BusType = "NVMe",
                    WindowsHealth = "Healthy",
                    CapacityLabel = "512 GB",
                    WearPercentUsed = 4, // 4% worn = 96% health
                    PowerOnHours = 3120,
                    TemperatureC = 41,
                    IsExternal = false
                }
            };

            // No HD Sentinel report available
            var result = SsdHealthMatcher.Correlate(devices, null, "Windows Diagnostic Fallback");

            Assert.True(result.Success);
            Assert.Single(result.Disks);
            var d = result.Disks[0];

            Assert.Equal("KIOXIA KBG40ZNV512G", d.Model);
            // Native fallback calculates health percentage from NVMe wear (100 - 4% wear = 96%)
            Assert.Equal(96, d.HealthPercent);
            Assert.Equal(SsdHealthStatus.Healthy, d.Status);
            Assert.Equal("Healthy", d.StatusLabel);
            Assert.Equal("Windows Storage Reliability API (NVMe)", d.DataSource);
            Assert.Equal(4, d.WearPercentUsed);
            Assert.Equal(3120, d.PowerOnHours);
            Assert.Equal("41 °C", d.Temperature);
            Assert.Contains("NVMe health: 96%", d.DiagnosticDetails);
            Assert.Contains("wear consumed: 4%", d.DiagnosticDetails);
            Assert.True(result.AllHealthy);
        }

        [Fact]
        public void SsdHealthMatcher_FlagsCriticalDrive_AndUpdatesOverallStatus()
        {
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "Kingston A400 240GB",
                    SerialNumber = "50026B7784A1B2C3",
                    BusType = "SATA",
                    WindowsHealth = "Warning",
                    IsExternal = false
                }
            };

            var hdsDisks = new List<HdSentinelDisk>
            {
                new HdSentinelDisk
                {
                    Model = "Kingston A400 240GB",
                    SerialNumber = "50026B7784A1B2C3",
                    HealthPercent = 18,
                    PerformancePercent = 40,
                    Temperature = "52 °C",
                    PowerOnTime = "940 days",
                    Description = "The drive has critical errors and weak sectors. Immediate backup and replacement required."
                }
            };

            var result = SsdHealthMatcher.Correlate(devices, hdsDisks);

            Assert.True(result.Success);
            Assert.True(result.AnyBadDrives);
            Assert.False(result.AllHealthy);
            Assert.Equal(SsdHealthStatus.Critical, result.OverallStatus);
            Assert.Contains("replacement", result.SummaryMessage.ToLowerInvariant());

            var disk = result.Disks[0];
            Assert.Equal(SsdHealthStatus.Critical, disk.Status);
            Assert.Equal("Critical", disk.StatusLabel);
            Assert.Equal(18, disk.HealthPercent);
        }

        [Fact]
        public void SsdHealthMatcher_ExternalDrivesDoNotCompromiseInternalHealthStatus()
        {
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "Micron 2450 NVMe 512GB",
                    SerialNumber = "21402B6E1A2F",
                    BusType = "NVMe",
                    WindowsHealth = "Healthy",
                    IsExternal = false
                },
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE1",
                    Model = "SanDisk Ultra USB 3.0",
                    BusType = "USB",
                    WindowsHealth = "Unhealthy", // External USB failing or corrupt
                    IsExternal = true
                }
            };

            var hdsDisks = new List<HdSentinelDisk>
            {
                new HdSentinelDisk
                {
                    Model = "Micron 2450 NVMe 512GB",
                    SerialNumber = "21402B6E1A2F",
                    HealthPercent = 98,
                    PerformancePercent = 100
                }
            };

            var result = SsdHealthMatcher.Correlate(devices, hdsDisks);

            Assert.True(result.Success);
            Assert.Equal(2, result.Disks.Count);
            // Internal drive is healthy, external is ignored for internal failure flag
            Assert.False(result.AnyBadDrives);
            Assert.True(result.AllHealthy);
        }

        [Fact]
        public void SsdHealthMatcher_NullOrEmptyInputs_ProducesGracefulResult()
        {
            var res1 = SsdHealthMatcher.Correlate(null, null);
            Assert.NotNull(res1);
            Assert.True(res1.Success);
            Assert.Empty(res1.Disks);
            Assert.Equal(SsdHealthStatus.Unknown, res1.OverallStatus);

            var res2 = SsdHealthMatcher.Correlate(new List<StorageDevice>(), new List<HdSentinelDisk>());
            Assert.NotNull(res2);
            Assert.True(res2.Success);
            Assert.Empty(res2.Disks);
        }

        [Fact]
        public void SsdHealthMatcher_HonorsPreEnrichedHealthPercent_AndUpdatesDetectionResult()
        {
            var detection = new DetectionResult();
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "Micron MTFDKBA512TFK",
                    SerialNumber = "00A0_7501_3CC4_631F.",
                    BusType = "NVMe",
                    WindowsHealth = "Healthy",
                    HealthPercent = 96,
                    WearPercentUsed = 4,
                    HealthSource = "Windows Native NVMe Protocol IOCTL",
                    TemperatureC = 39,
                    PowerOnHours = 15560,
                    IsExternal = false
                }
            };

            var result = SsdHealthMatcher.Correlate(devices, null, null, detection);

            Assert.True(result.Success);
            Assert.Single(result.Disks);
            var d = result.Disks[0];

            Assert.Equal(96, d.HealthPercent);
            Assert.Equal(SsdHealthStatus.Healthy, d.Status);
            Assert.Equal("Healthy", d.StatusLabel);
            Assert.Equal("Windows Native NVMe Protocol IOCTL", d.DataSource);
            Assert.Equal("96% (Healthy)", detection.SsdHealth);
        }

        [Fact]
        public void SsdHealthMatcher_NeverFabricates100Percent_WhenOnlyBasicOperationalStatusKnown()
        {
            var detection = new DetectionResult();
            var devices = new List<StorageDevice>
            {
                new StorageDevice
                {
                    DeviceId = @"\\.\PHYSICALDRIVE0",
                    Model = "Generic SSD 512GB",
                    BusType = "SATA",
                    WindowsHealth = "Healthy",
                    HealthPercent = null,
                    WearPercentUsed = null,
                    IsExternal = false
                }
            };

            var result = SsdHealthMatcher.Correlate(devices, null, null, detection);

            Assert.True(result.Success);
            Assert.Single(result.Disks);
            var d = result.Disks[0];

            // Must NOT fabricate 100% when actual wear is unknown
            Assert.Null(d.HealthPercent);
            Assert.Equal("Windows Basic Storage API", d.DataSource);
            Assert.DoesNotContain("100%", detection.SsdHealth);
            Assert.Equal("Healthy", detection.SsdHealth);
            Assert.Contains("not read", d.StatusReason);
        }

        [Fact]
        public void SsdHealthMatcher_NoValuesAndNoWindowsStatus_IsUnknown_NeverOperationalOrHealthy()
        {
            var detection = new DetectionResult();
            var devices = new List<StorageDevice>
            {
                new StorageDevice { DeviceId = "0", Model = "WDC PC SN530", BusType = "NVMe", WindowsHealth = "" },
            };

            var result = SsdHealthMatcher.Correlate(devices, null, null, detection);
            var d = result.Disks[0];

            Assert.Equal(SsdHealthStatus.Unknown, d.Status);
            Assert.Equal("Unknown", d.StatusLabel);
            Assert.Equal("Unknown", detection.SsdHealth);
            Assert.False(string.IsNullOrWhiteSpace(d.StatusReason));
            Assert.DoesNotContain("Healthy", d.DiagnosticDetails);
            Assert.DoesNotContain("Operational", detection.SsdHealth);
            Assert.Equal(SsdHealthStatus.Unknown, result.OverallStatus);
            Assert.False(result.AllHealthy);
        }

        [Theory]
        [InlineData("NOT_SUPPORTED_BY_DRIVER (the storage driver does not pass the NVMe health log through; Win32 error 1)", SsdHealthStatus.NotSupported, "Not Supported")]
        [InlineData("ADMIN_REQUIRED (Windows denied access to the drive for this user)", SsdHealthStatus.ReadError, "Read Error")]
        [InlineData("NVME_HEALTH_LOG_NOT_RETURNED (Win32 error 87)", SsdHealthStatus.ReadError, "Read Error")]
        public void SsdHealthMatcher_ReportsWhyHealthWasNotRead(string reason, SsdHealthStatus expected, string label)
        {
            var detection = new DetectionResult();
            var dev = new StorageDevice { DeviceId = "0", Model = "SK hynix BC711", BusType = "NVMe", WindowsHealth = "Unknown" };
            dev.RawHealth["raw_health_status"] = "UNKNOWN";
            dev.RawHealth["raw_health_reason"] = reason;

            var result = SsdHealthMatcher.Correlate(new[] { dev }, null, null, detection);

            Assert.Equal(expected, result.Disks[0].Status);
            Assert.Equal(label, result.Disks[0].StatusLabel);
            Assert.Equal(reason, result.Disks[0].StatusReason);
            Assert.Equal(label, dev.HealthAssessment);
            Assert.Equal(label, detection.SsdHealth);
            Assert.Null(result.Disks[0].HealthPercent);
        }

        [Fact]
        public void SsdHealthMatcher_UnknownMediaType_IsNeverReportedAsSsd()
        {
            var devices = new List<StorageDevice> { new StorageDevice { DeviceId = "0", Model = "ST1000LM035-1RK172", BusType = "SATA", MediaType = "" } };

            var result = SsdHealthMatcher.Correlate(devices, null);

            Assert.Equal("", result.Disks[0].MediaType);
            Assert.Equal("", new PhysicalSsdHealthResult().MediaType);
        }

        [Fact]
        public void SsdHealthMatcher_SystemDiskIsFirst_AndDrivesTheDetectionSsdHealth()
        {
            var detection = new DetectionResult();
            var data = new StorageDevice { DeviceId = "0", Model = "Data HDD", SerialNumber = "WD-WX11A1234567", MediaType = "HDD", CapacityBytes = 2000000000000, WindowsHealth = "Warning", IsSystemDisk = false };
            var system = new StorageDevice { DeviceId = "1", Model = "System NVMe", SerialNumber = "S4EWNX0R765432", MediaType = "SSD", CapacityBytes = 256000000000, WindowsHealth = "Healthy", WearPercentUsed = 10, IsSystemDisk = true };

            var result = SsdHealthMatcher.Correlate(new[] { data, system }, null, null, detection);

            Assert.Equal("System NVMe", result.Disks[0].Model);
            Assert.True(result.Disks[0].IsSystemDisk);
            Assert.Equal("90% (Healthy)", detection.SsdHealth);
        }

        [Fact]
        public void HdSentinelDataService_EnrichesFromStaLines_WithRealMicronData()
        {
            var dev = new StorageDevice
            {
                Model = "Micron MTFDKBA512TFK",
                SerialNumber = "00A0_7501_3CC4_631F.",
                DeviceId = @"\\.\PHYSICALDRIVE0",
                BusType = "NVMe"
            };

            var lines = new[]
            {
                "[Sta_Micron MTFDKBA512TFK (488382 MB)_22453CC4631F]",
                "46270=51,39.99,101,96,25,18176247"
            };

            bool ok = HdSentinelDataService.EnrichFromStaLines(lines, dev);

            Assert.True(ok);
            Assert.Equal(96, dev.HealthPercent);
            Assert.Equal(40, dev.TemperatureC);
            Assert.Equal("Healthy", dev.HealthAssessment);
            Assert.Contains("96% health", dev.DiagnosticDetails);
        }

        [Fact]
        public void HdSentinelDataService_StaSection_OfSameModelButOtherSerial_IsNotAttached()
        {
            // Earlier versions matched the section by model name alone, so another laptop's history (same SSD
            // model, e.g. the HDSData folder on the USB stick) was shown as this drive's health.
            var dev = new StorageDevice { Model = "Micron MTFDKBA512TFK", SerialNumber = "00A0_7501_9F2E_11AB." };
            var lines = new[]
            {
                "[Sta_Micron MTFDKBA512TFK (488382 MB)_22453CC4631F]",
                "46270=51,39.99,101,41,25,18176247"
            };

            Assert.False(HdSentinelDataService.EnrichFromStaLines(lines, dev));
            Assert.Null(dev.HealthPercent);

            var noSerial = new StorageDevice { Model = "Micron MTFDKBA512TFK", SerialNumber = "" };
            Assert.False(HdSentinelDataService.EnrichFromStaLines(lines, noSerial));
        }

        [Fact]
        public void HdSentinelDataService_FindBestMatchFile_UsesSerialOnly()
        {
            var files = new[]
            {
                @"X:\HDSData\DISKDATA_Micron_MTFDKBA512TFK_22453CC4631F.hdd",
                @"X:\HDSData\DISKDATA_Samsung_SSD_870_EVO_S6PTNM0R111111.hdd",
            };

            var same = new StorageDevice { Model = "Micron MTFDKBA512TFK", SerialNumber = "00A0_7501_3CC4_631F." };
            Assert.Equal(files[0], HdSentinelDataService.FindBestMatchFile(files, same));

            var sameModelOtherDrive = new StorageDevice { Model = "Micron MTFDKBA512TFK", SerialNumber = "00A0_7501_9F2E_11AB." };
            Assert.Null(HdSentinelDataService.FindBestMatchFile(files, sameModelOtherDrive));

            var noSerial = new StorageDevice { Model = "Samsung SSD 870 EVO", SerialNumber = "" };
            Assert.Null(HdSentinelDataService.FindBestMatchFile(files, noSerial));
        }

        [Fact]
        public void HdSentinelDataService_EnrichesFromHddLines_WithRealNvmeSmartLog()
        {
            var dev = new StorageDevice
            {
                Model = "Micron MTFDKBA512TFK",
                SerialNumber = "00A0_7501_3CC4_631F.",
                DeviceId = @"\\.\PHYSICALDRIVE0",
                BusType = "NVMe"
            };

            var lines = new[]
            {
                "[46270]",
                "SMART=FF_1200=00_00,FF_1201=00_013E,FF_1203=00_64,FF_1204=00_05,FF_1205=00_04,FF_1220=00_00000000000000000000000002C52F8D,FF_1230=00_000000000000000000000000023801FB,FF_1280=00_00000000000000000000000000003CC8"
            };

            bool ok = HdSentinelDataService.ParseHddLines(lines, dev);

            Assert.True(ok);
            // 4% wear consumed = 96% health
            Assert.Equal(96, dev.HealthPercent);
            Assert.Equal(4, dev.WearPercentUsed);
            Assert.Equal(45, dev.TemperatureC);
            Assert.Equal(15560, dev.PowerOnHours);
            Assert.Equal("Healthy", dev.HealthAssessment);
            Assert.Contains("96% health (4% endurance used)", dev.DiagnosticDetails);
        }

        [Fact]
        public void HdSentinelDataService_HddLinesWithoutPercentageUsed_LeaveHealthUnknown_NotHundredPercent()
        {
            // Earlier versions set HealthPercent = 100 when the log had no "percentage used" (FF_1205).
            var dev = new StorageDevice { Model = "Micron MTFDKBA512TFK", SerialNumber = "00A0_7501_3CC4_631F." };
            var lines = new[] { "SMART=FF_1200=00_00,FF_1201=00_013E,FF_1280=00_00000000000000000000000000003CC8" };

            Assert.True(HdSentinelDataService.ParseHddLines(lines, dev));
            Assert.Null(dev.HealthPercent);
            Assert.Null(dev.WearPercentUsed);
            Assert.Equal("Unknown", dev.HealthAssessment);
            Assert.DoesNotContain("100%", dev.DiagnosticDetails);
            Assert.Equal(45, dev.TemperatureC);
        }
    }
}
