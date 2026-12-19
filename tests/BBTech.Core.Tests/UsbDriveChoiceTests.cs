using System.IO;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>2.10.0: an enrolled USB SSD that Windows reports as a fixed disk is found; a removable stick still comes first; never the Windows drive.</summary>
    public sealed class UsbDriveChoiceTests
    {
        private static UsbDriveChoice.Candidate D(string root, DriveType type, bool enrolled = true, bool ready = true) =>
            new UsbDriveChoice.Candidate { Root = root, Type = type, Enrolled = enrolled, Ready = ready };

        [Fact]
        public void AUsbSsdReportedAsFixed_IsFound()
            => Assert.Equal("E:\\", UsbDriveChoice.Pick(new[] { D("C:\\", DriveType.Fixed, false), D("E:\\", DriveType.Fixed) }, "C:\\"));

        [Fact]
        public void ARemovableStick_ComesFirst()
            => Assert.Equal("F:\\", UsbDriveChoice.Pick(new[] { D("E:\\", DriveType.Fixed), D("F:\\", DriveType.Removable) }, "C:\\"));

        [Fact]
        public void TheWindowsDrive_NetworkDrives_AndDrivesWithoutAnEnrollment_AreNever()
        {
            Assert.Null(UsbDriveChoice.Pick(new[] { D("C:\\", DriveType.Fixed), D("Z:\\", DriveType.Network), D("E:\\", DriveType.Removable, false), D("G:\\", DriveType.Removable, true, false) }, "C:\\"));
            Assert.Null(UsbDriveChoice.Pick(null, "C:\\"));
        }
    }
}
