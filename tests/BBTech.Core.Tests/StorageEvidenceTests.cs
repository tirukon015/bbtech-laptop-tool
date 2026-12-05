using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// Drive facts must be evidence-based: drive type, system disk, health status texts, serial matching of
    /// third-party health data, and rescans that really re-read. Nothing here runs on real hardware: these are
    /// the pure decisions the detector and SSD health engine call.
    /// </summary>
    public class StorageEvidenceTests
    {
        // ------------------------------------------------------------------ status texts

        [Fact]
        public void HealthStatus_HasExactlyTheSixOwnerStatuses()
        {
            var labels = Enum.GetValues(typeof(SsdHealthStatus)).Cast<SsdHealthStatus>().Select(SsdHealthStatusText.Label).ToList();
            Assert.Equal(new[] { "Critical", "Healthy", "Not Supported", "Read Error", "Unknown", "Warning" }, labels.OrderBy(l => l, StringComparer.Ordinal));
            Assert.Equal(6, SsdHealthStatusText.All.Length);
        }

        [Theory]
        [InlineData("Healthy", SsdHealthStatus.Healthy)]
        [InlineData("OPTIMAL", SsdHealthStatus.Healthy)]      // stored by older versions
        [InlineData("GOOD", SsdHealthStatus.Healthy)]         // stored by older versions
        [InlineData("WARNING", SsdHealthStatus.Warning)]
        [InlineData("CRITICAL", SsdHealthStatus.Critical)]
        [InlineData("FAILED", SsdHealthStatus.Critical)]      // stored by older versions
        [InlineData("Unhealthy", SsdHealthStatus.Critical)]   // Windows wording
        [InlineData("Not Supported", SsdHealthStatus.NotSupported)]
        [InlineData("Read Error", SsdHealthStatus.ReadError)]
        [InlineData("Operational", SsdHealthStatus.Unknown)]  // old placeholder: never promoted to Healthy
        [InlineData("", SsdHealthStatus.Unknown)]
        [InlineData(null, SsdHealthStatus.Unknown)]
        public void HealthStatus_ParsesCurrentAndLegacyLabels(string text, SsdHealthStatus expected)
        {
            Assert.Equal(expected, SsdHealthStatusText.Parse(text));
        }

        [Fact]
        public void FromSmart_WithoutHealthPercent_IsUnknownUnlessAFlagSaysOtherwise()
        {
            Assert.Equal(SsdHealthStatus.Unknown, SsdHealthStatusText.FromSmart(null, 0, 0));
            Assert.Equal(SsdHealthStatus.Critical, SsdHealthStatusText.FromSmart(null, 1, 0));
            Assert.Equal(SsdHealthStatus.Warning, SsdHealthStatusText.FromSmart(null, 0, 3));
            Assert.Equal(SsdHealthStatus.Healthy, SsdHealthStatusText.FromSmart(96, 0, 0));
            Assert.Equal(SsdHealthStatus.Warning, SsdHealthStatusText.FromSmart(70, 0, 0));
            Assert.Equal(SsdHealthStatus.Critical, SsdHealthStatusText.FromSmart(10, 0, 0));
        }

        // ------------------------------------------------------------------ drive type

        [Theory]
        [InlineData(3, 11, 0, "Samsung SSD 860 EVO", "HDD")]          // Windows says HDD: trusted over the name
        [InlineData(4, 11, 0, "ST1000LM035", "SSD")]                  // Windows says SSD
        [InlineData(0, 17, 0, "", "SSD")]                             // NVMe bus
        [InlineData(0, 11, 5400, "SSD-labelled bridge ST1000", "HDD")] // a spindle speed beats a model name
        [InlineData(0, 11, 7200, "WDC WD10EZEX", "HDD")]
        [InlineData(0, 11, 0, "Samsung SSD 870 EVO 1TB", "SSD")]      // only the name, and it says SSD
        [InlineData(0, 11, 0, "Seagate FireCuda SSHD", "")]           // hybrid is not SSD
        [InlineData(0, 11, 0, "ST1000LM035-1RK172", "")]              // nothing known: unknown, never SSD
        [InlineData(0, 11, 4294967295L, "WDC WD5000LPCX", "")]        // spindle "unknown" is not evidence
        [InlineData(0, 0, 0, null, "")]
        public void DriveType_IsEvidenceBased_AndUnknownNeverDefaultsToSsd(int windowsMediaType, int bus, long spindle, string model, string expected)
        {
            Assert.Equal(expected, DriveMediaType.Classify(windowsMediaType, bus, spindle, model));
        }

        // ------------------------------------------------------------------ system disk

        [Fact]
        public void MarkSystemDisk_UsesWindowsDiskNumbers_AndLeavesUnknownWhenNoEvidence()
        {
            var a = new StorageDevice { DeviceId = "0" };
            var b = new StorageDevice { DeviceId = @"\\.\PHYSICALDRIVE1" };
            var c = new StorageDevice { DeviceId = "" };

            StorageOrdering.MarkSystemDisk(new[] { a, b, c }, new HashSet<int> { 1 });
            Assert.False(a.IsSystemDisk);
            Assert.True(b.IsSystemDisk);
            Assert.Null(c.IsSystemDisk);

            var d = new StorageDevice { DeviceId = "0" };
            StorageOrdering.MarkSystemDisk(new[] { d }, new HashSet<int>()); // Windows gave no answer
            Assert.Null(d.IsSystemDisk);
        }

        [Fact]
        public void SystemDiskFirst_IsByEvidence_NotPositionOrSize()
        {
            var big = new StorageDevice { Model = "Big data HDD", CapacityBytes = 2000000000000, IsSystemDisk = false };
            var other = new StorageDevice { Model = "Other SSD", CapacityBytes = 512000000000 };
            var sys = new StorageDevice { Model = "Windows SSD", CapacityBytes = 256000000000, IsSystemDisk = true };
            var usb = new StorageDevice { Model = "USB stick", CapacityBytes = 64000000000, IsExternal = true };

            var ordered = StorageOrdering.SystemDiskFirst(new[] { big, other, sys, usb });
            Assert.Equal(new[] { "Windows SSD", "Big data HDD", "Other SSD", "USB stick" }, ordered.Select(d => d.Model));

            var display = StorageOrdering.ForDisplay(new[] { usb, other, big, sys });
            Assert.Equal(new[] { "Windows SSD", "Big data HDD", "Other SSD", "USB stick" }, display.Select(d => d.Model));

            Assert.Same(sys, StorageOrdering.Primary(new[] { big, other, sys }));
        }

        [Fact]
        public void SystemDiskFirst_WithoutEvidence_KeepsTheGivenOrder()
        {
            var a = new StorageDevice { Model = "A" };
            var b = new StorageDevice { Model = "B" };
            Assert.Equal(new[] { "A", "B" }, StorageOrdering.SystemDiskFirst(new[] { a, b }).Select(d => d.Model));
            Assert.Same(a, StorageOrdering.Primary(new[] { new StorageDevice { Model = "usb", IsExternal = true }, a, b }));
        }

        [Fact]
        public void ItmsInspectionPayload_ListsTheSystemDiskFirst()
        {
            var detection = new DetectionResult();
            detection.System.SerialNumber = "PF123456";
            detection.StorageDevices.Add(new StorageDevice { Model = "Data HDD", SerialNumber = "DATA-HDD-0001", MediaType = "HDD", IsSystemDisk = false });
            detection.StorageDevices.Add(new StorageDevice { Model = "Windows NVMe", SerialNumber = "SYS-NVME-0001", MediaType = "SSD", IsSystemDisk = true });

            string json = ItmsPayload.BuildInspectionPayload(detection, Guid.NewGuid().ToString("D"), indent: false);

            int sys = json.IndexOf("SYS-NVME-0001", StringComparison.Ordinal);
            int data = json.IndexOf("DATA-HDD-0001", StringComparison.Ordinal);
            Assert.True(sys > 0 && data > 0);
            Assert.True(sys < data, "the Windows system disk must be the first storage device sent to ITMS");
            Assert.Contains("\"is_system_disk\":true", json);
        }

        [Fact]
        public void ItmsCompactPayload_DescribesTheSystemDisk_AndNeverInventsHealth()
        {
            var detection = new DetectionResult { SsdHealth = "" };
            detection.System.SerialNumber = "PF123456";
            detection.StorageDevices.Add(new StorageDevice { Model = "Data HDD", HealthPercent = 40, HealthAssessment = "Critical", IsSystemDisk = false });
            detection.StorageDevices.Add(new StorageDevice { Model = "Windows NVMe", HealthAssessment = "", IsSystemDisk = true });

            string json = ItmsPayload.BuildCompactInspectionPayload(detection, Guid.NewGuid().ToString("D"));

            Assert.Contains("\"ssd_health\":\"Unknown\"", json);
            Assert.Contains("\"model\":\"Windows NVMe\"", json);
            Assert.DoesNotContain("Data HDD", json);
            Assert.DoesNotContain("100%", json);
            Assert.DoesNotContain("OPTIMAL", json);
            Assert.DoesNotContain("Internal SSD", json);
        }

        [Theory]
        [InlineData("96% (OPTIMAL)", null, "96% (Healthy)")]
        [InlineData("Operational", null, "Unknown")]
        [InlineData("Read Error", null, "Read Error")]
        [InlineData("Unknown", "", "Unknown")]          // no assessment on the drive: Unknown, not "100% (...)"
        [InlineData("", "GOOD", "Healthy")]
        public void SsdHealthText_UsesOnlyTheSixStatuses(string detectionText, string driveAssessment, string expected)
        {
            var drive = driveAssessment == null ? null : new StorageDevice { HealthAssessment = driveAssessment };
            Assert.Equal(expected, ItmsPayload.SsdHealthTextFor(detectionText, drive));
        }

        [Fact]
        public void SsdHealthText_UsesMeasuredWear_ButNeverAssumesAPercentage()
        {
            Assert.Equal("93% (Healthy)", ItmsPayload.SsdHealthTextFor(null, new StorageDevice { WearPercentUsed = 7, HealthAssessment = "Healthy" }));
            Assert.Equal("Warning", ItmsPayload.SsdHealthTextFor(null, new StorageDevice { HealthAssessment = "WARNING" }));
            Assert.Equal("Unknown", ItmsPayload.SsdHealthTextFor(null, null));
        }

        // ------------------------------------------------------------------ serial matching

        [Theory]
        [InlineData("S5GXNF0R123456A", "s5gx-nf0r-123456a", true)]
        [InlineData("00A0_7501_3CC4_631F.", "22453CC4631F", true)]   // Windows EUI form vs HD Sentinel vendor form
        [InlineData("00A0_7501_9F2E_11AB.", "22453CC4631F", false)]
        [InlineData("1234", "1234", true)]                           // identical short serials
        [InlineData("A1234", "B1234", false)]                        // short serials must be identical
        [InlineData("", "22453CC4631F", false)]
        [InlineData("22453CC4631F", null, false)]
        public void DriveSerial_MatchesOnlyTheSameDrive(string a, string b, bool expected)
        {
            Assert.Equal(expected, DriveSerial.Matches(a, b));
        }

        [Fact]
        public void HdSentinelXmlReport_ParsesTheDriveSerial()
        {
            const string xml = "<Hard_Disk_Sentinel><Physical_Disk_Information_Disk_0><Hard_Disk_Summary>" +
                               "<Hard_Disk_Number>0</Hard_Disk_Number><Hard_Disk_Model_ID>Samsung SSD 980 PRO 1TB</Hard_Disk_Model_ID>" +
                               "<Hard_Disk_Serial_Number>S5GXNF0R123456A</Hard_Disk_Serial_Number><Health>99 %</Health>" +
                               "</Hard_Disk_Summary></Physical_Disk_Information_Disk_0></Hard_Disk_Sentinel>";
            var disks = HdSentinelReportParser.Parse(xml);
            Assert.Single(disks);
            Assert.Equal("S5GXNF0R123456A", disks[0].SerialNumber);
            Assert.Equal(99, disks[0].HealthPercent);
        }

        // ------------------------------------------------------------------ rescans

        [Fact]
        public void ScanPolicy_UserRequestedRescan_NeverReusesACachedResult()
        {
            var now = new DateTime(2026, 12, 5, 10, 0, 0);
            Assert.False(SsdScanPolicy.CanReuseCachedResult(true, true, true, now.AddSeconds(-1), now));
            Assert.True(SsdScanPolicy.CanReuseCachedResult(false, true, true, now.AddSeconds(-5), now));
            Assert.False(SsdScanPolicy.CanReuseCachedResult(false, true, true, now.AddSeconds(-31), now));
            Assert.False(SsdScanPolicy.CanReuseCachedResult(false, false, true, now, now));
            // A cached result of ANOTHER detection is never handed out (a new DETECT run must read its drives).
            Assert.False(SsdScanPolicy.CanReuseCachedResult(false, true, false, now.AddSeconds(-1), now));
        }

        [Fact]
        public void ScanPolicy_UserRequestedRescan_NeverUsesAnExistingHdSentinelReport()
        {
            var now = new DateTime(2026, 12, 5, 10, 0, 0);
            var maxAge = TimeSpan.FromMinutes(15);
            Assert.False(SsdScanPolicy.CanUseExistingReport(true, now.AddMinutes(-1), now, maxAge));
            Assert.True(SsdScanPolicy.CanUseExistingReport(false, now.AddMinutes(-1), now, maxAge));
            Assert.False(SsdScanPolicy.CanUseExistingReport(false, now.AddMinutes(-20), now, maxAge));
        }

        [Fact]
        public void ScanPolicy_ClearMeasuredHealth_ForgetsThePreviousScan_ButKeepsIdentity()
        {
            var d = new StorageDevice
            {
                Model = "Micron 2450", SerialNumber = "21402B6E1A2F", MediaType = "SSD", BusType = "NVMe", CapacityBytes = 512, WindowsHealth = "Healthy",
                HealthPercent = 96, WearPercentUsed = 4, PerformancePercent = 100, TemperatureC = 40, PowerOnHours = 100,
                Temperature = "40 °C", PowerOnTime = "100 hours", HealthAssessment = "Healthy", DiagnosticDetails = "x", HealthSource = "y",
            };
            d.RawHealth["percentage_used"] = "4";

            SsdScanPolicy.ClearMeasuredHealth(d);

            Assert.Null(d.HealthPercent);
            Assert.Null(d.WearPercentUsed);
            Assert.Null(d.PerformancePercent);
            Assert.Null(d.TemperatureC);
            Assert.Null(d.PowerOnHours);
            Assert.Equal("", d.HealthAssessment);
            Assert.Equal("", d.HealthSource);
            Assert.Empty(d.RawHealth);
            Assert.Equal("21402B6E1A2F", d.SerialNumber);
            Assert.Equal("SSD", d.MediaType);
            Assert.Equal("Healthy", d.WindowsHealth);
        }
    }
}
