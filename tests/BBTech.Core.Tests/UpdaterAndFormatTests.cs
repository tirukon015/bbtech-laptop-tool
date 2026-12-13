using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    public sealed class UpdaterAndFormatTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-upd-" + Guid.NewGuid().ToString("N"));
        public UpdaterAndFormatTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static ReleaseInfo Release(string version, byte[] content) => new ReleaseInfo
        {
            Version = version, SizeBytes = content.Length,
            Sha256 = BitConverter.ToString(SHA256.Create().ComputeHash(content)).Replace("-", "").ToLowerInvariant(),
        };

        [Fact]
        public void Install_KeepsThePrevious_AndRollBackRestoresIt()
        {
            string exe = Path.Combine(_dir, "BBTech.LaptopTool.exe");
            File.WriteAllText(exe, "v1");
            var u = new AppUpdater(exe, _dir);
            byte[] v2 = Encoding.UTF8.GetBytes("v2 build");
            var r = Release("2.0.0", v2);
            u.Stage(new MemoryStream(v2), r);
            u.Install(r);
            Assert.Equal("v2 build", File.ReadAllText(exe));
            Assert.True(u.CanRollBack);
            u.RollBack("2.0.0");
            Assert.Equal("v1", File.ReadAllText(exe));
            Assert.False(u.CanRollBack);
            Assert.Equal(new[] { "STAGED", "INSTALLED", "ROLLED_BACK" }, u.History().Select(l => l.Split(new[] { "\"action\":\"" }, StringSplitOptions.None)[1].Split('"')[0]).ToArray());
        }

        [Fact]
        public void AWrongSize_OrAFileChangedAfterStaging_IsRefused()
        {
            string exe = Path.Combine(_dir, "BBTech.LaptopTool.exe");
            File.WriteAllText(exe, "v1");
            var u = new AppUpdater(exe, _dir);
            byte[] v2 = Encoding.UTF8.GetBytes("v2 build");
            var r = Release("2.0.0", v2);
            Assert.Throws<UpdateVerificationException>(() => u.Stage(new MemoryStream(Encoding.UTF8.GetBytes("v2 build + extra")), r));
            string staged = u.Stage(new MemoryStream(v2), r);
            File.AppendAllText(staged, "tampered");
            Assert.Throws<UpdateVerificationException>(() => u.Install(r));
            Assert.Equal("v1", File.ReadAllText(exe));
            Assert.Throws<UpdateVerificationException>(() => u.Stage(new MemoryStream(v2), new ReleaseInfo { Version = "2.0.1", SizeBytes = v2.Length }));
        }

        /// <summary>A stream that never ends, like a server that keeps sending.</summary>
        private sealed class Endless : MemoryStream
        {
            public long Given;
            public override int Read(byte[] b, int o, int c) { Given += c; if (Given > 50_000_000) throw new InvalidOperationException("read far too much"); return c; }
        }

        [Fact]
        public void ADownloadThatNeverEnds_IsCutOff_AndLeavesNoFile()
        {
            var u = new AppUpdater(Path.Combine(_dir, "BBTech.LaptopTool.exe"), _dir);
            var endless = new Endless();
            Assert.Throws<UpdateVerificationException>(() => u.Stage(endless, Release("2.0.0", Encoding.UTF8.GetBytes("v2 build"))));
            Assert.True(endless.Given < 1_000_000);
            Assert.Empty(Directory.GetFiles(_dir, "*.download", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData("1.10.0", "1.9.9", true)]
        [InlineData("1.7.0", "1.7.0", false)]
        [InlineData("v2.0.0", "1.99.0", true)]
        [InlineData("1.6.0", "1.7.0", false)]
        [InlineData("1.7.0", "", true)]
        [InlineData("not-a-version", "1.0.0", false)]
        public void Versions_CompareNumerically(string candidate, string current, bool newer) =>
            Assert.Equal(newer, AppUpdater.IsNewer(candidate, current));

        [Fact]
        public void BeforeFormatting_LocalOnlyRecordsAreListed()
        {
            var store = new UsbRecordStore(Path.Combine(_dir, "usb"));
            store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = UsbRegistrationId.Parse("BBT-USB-0007"), Generation = 1 });
            var empty = store.FormatReadiness();
            Assert.True(empty.SafeToFormat);
            Assert.True(empty.RecoveryAvailable);
            Assert.Null(empty.LastBackupAt);

            var doc = new InspectionDocument
            {
                InspectionId = InspectionId.New(), Mode = InspectionMode.Hardware, StartedAt = "2026-12-01T01:00:00Z", CompletedAt = "2026-12-01T01:10:00Z",
                ToolVersion = "1.7.0", TestDefinitionsVersion = 1, TestDefinitionsSha256 = TestDefinitionSet.BuiltIn().Sha256,
                Operator = new OperatorAttribution { Name = "A", Department = Departments.Hardware, ExpectedDepartment = Departments.Hardware },
                Laptop = new LaptopInfo { Manufacturer = "LENOVO", Model = "T14", SerialNumber = "FMT00001" }.DeriveIdentity(),
            };
            store.Save(SealedInspection.Seal(doc), "A");
            var r = store.FormatReadiness();
            Assert.Equal(1, r.TotalRecords);
            Assert.Equal(1, r.NotBackedUp);
            Assert.False(r.SafeToFormat);
            Assert.Single(r.LocalOnly);
            Assert.Contains(doc.InspectionId.ToString(), r.LocalOnly[0]);
        }
    }
}
