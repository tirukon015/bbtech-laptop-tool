using System;
using System.IO;
using BBTech.Core.Security;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// The signature check that guards updates and releases. The fixtures are one tiny program, unsigned and signed with two
    /// throwaway certificates ("BBTech Test Publisher (not a real certificate)" and "Someone Else Ltd") that no computer trusts.
    /// </summary>
    public class AuthenticodeTests
    {
        internal const string TestPublisher = "BBTech Test Publisher (not a real certificate)";

        internal static string Fixture(string name)
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
            Assert.NotNull(d);
            return Path.Combine(d.FullName, "tests", "fixtures", "signing", name);
        }

        [Fact]
        public void AnUnsignedProgram_IsReportedAsUnsigned()
        {
            var r = Authenticode.Inspect(File.ReadAllBytes(Fixture("unsigned.exe")));
            Assert.False(r.Signed); Assert.False(r.Valid); Assert.False(r.IsBy(TestPublisher));
            Assert.Equal("The file has no digital signature.", r.Problem);
        }

        [Fact]
        public void ASignedProgram_IsIntact_Timestamped_AndNamesItsPublisher()
        {
            var r = Authenticode.Inspect(File.ReadAllBytes(Fixture("signed-by-test-publisher.exe")));
            Assert.True(r.Signed); Assert.True(r.Intact, r.Problem); Assert.True(r.Timestamped, r.Problem); Assert.True(r.CertificateInTime);
            Assert.Equal("SHA-256", r.DigestAlgorithm);
            Assert.Equal(TestPublisher, r.Publisher);
            Assert.True(r.IsBy(TestPublisher)); Assert.True(r.IsBy("  bbtech test publisher (NOT a real certificate) "));
            Assert.False(r.IsBy("BBTech")); Assert.False(r.IsBy("")); Assert.False(r.IsBy(null));
            Assert.NotNull(r.TimestampUtc); Assert.InRange(r.TimestampUtc.Value.Year, 2024, 2100);
            Assert.Null(r.TrustedByWindows); Assert.True(r.Valid); Assert.Equal("", r.Problem);
        }

        [Fact]
        public void AnotherPublishersSignature_HoldsButIsNotOurs()
        {
            var r = Authenticode.Inspect(File.ReadAllBytes(Fixture("signed-by-someone-else.exe")));
            Assert.True(r.Intact, r.Problem); Assert.Equal("Someone Else Ltd", r.Publisher); Assert.False(r.IsBy(TestPublisher));
        }

        [Fact]
        public void AFileChangedAfterSigning_IsRefused()
        {
            byte[] b = File.ReadAllBytes(Fixture("signed-by-test-publisher.exe"));
            b[0x400] ^= 0x01;                                    // one bit inside the program's code
            var r = Authenticode.Inspect(b);
            Assert.True(r.Signed); Assert.False(r.Intact); Assert.False(r.Valid);
            Assert.Equal("The file was changed after it was signed.", r.Problem);
        }

        [Fact]
        public void DataAddedAfterTheSignature_OrADamagedSignature_IsRefused()
        {
            byte[] b = File.ReadAllBytes(Fixture("signed-by-test-publisher.exe"));
            var longer = new byte[b.Length + 64]; Buffer.BlockCopy(b, 0, longer, 0, b.Length);
            Assert.False(Authenticode.Inspect(longer).Valid);
            var cut = new byte[b.Length - 900]; Buffer.BlockCopy(b, 0, cut, 0, cut.Length);
            Assert.False(Authenticode.Inspect(cut).Valid);
            byte[] sig = (byte[])b.Clone(); sig[sig.Length - 300] ^= 0xFF;   // inside the signature block
            Assert.False(Authenticode.Inspect(sig).Valid);
            Assert.False(Authenticode.Inspect(new byte[] { 1, 2, 3 }).Signed);
            Assert.False(Authenticode.Inspect(new byte[4096]).Signed);
        }

        // The structural check only, so the throwaway certificate counts as valid on every system.
        private static AuthenticodeResult Structure(string path) => Authenticode.Inspect(File.ReadAllBytes(path));

        private static BBTech.Core.Records.ReleaseInfo Release(string version, byte[] file)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return new BBTech.Core.Records.ReleaseInfo { Version = version, Channel = "stable", SizeBytes = file.Length, Sha256 = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant() };
        }

        [Fact]
        public void ASignedProgram_TakesOnlyAnUpdateSignedByTheSamePublisher()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bbt-sig-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "BBTech.LaptopTool.exe");
                File.Copy(Fixture("signed-by-test-publisher.exe"), exe);
                var u = new BBTech.Core.Records.AppUpdater(exe, dir, null, Structure);
                byte[] unsigned = File.ReadAllBytes(Fixture("unsigned.exe")), other = File.ReadAllBytes(Fixture("signed-by-someone-else.exe")), same = File.ReadAllBytes(Fixture("signed-by-test-publisher.exe"));
                byte[] changed = (byte[])same.Clone(); changed[0x400] ^= 1;

                var e = Assert.Throws<BBTech.Core.Records.UpdateVerificationException>(() => u.Stage(new MemoryStream(unsigned), Release("9.0.0", unsigned)));
                Assert.Contains("it is not digitally signed", e.Message);
                e = Assert.Throws<BBTech.Core.Records.UpdateVerificationException>(() => u.Stage(new MemoryStream(other), Release("9.0.1", other)));
                Assert.Contains("Someone Else Ltd", e.Message);
                // The right hash is not enough: a file changed after signing is refused even when the Hub published its hash.
                Assert.Throws<BBTech.Core.Records.UpdateVerificationException>(() => u.Stage(new MemoryStream(changed), Release("9.0.2", changed)));
                Assert.Empty(Directory.GetFiles(dir, "*.download", SearchOption.AllDirectories));

                string staged = u.Stage(new MemoryStream(same), Release("9.1.0", same));
                Assert.True(File.Exists(staged));
                Assert.Contains(u.History(), l => l.Contains("REJECTED") && l.Contains("signature"));
                Assert.Contains(u.History(), l => l.Contains("STAGED") && l.Contains("signed by " + TestPublisher));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void AnUnsignedProgram_UpdatesAsBefore()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bbt-sig-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "BBTech.LaptopTool.exe");
                File.Copy(Fixture("unsigned.exe"), exe);
                byte[] same = File.ReadAllBytes(Fixture("signed-by-test-publisher.exe"));
                Assert.True(File.Exists(new BBTech.Core.Records.AppUpdater(exe, dir, null, Structure).Stage(new MemoryStream(same), Release("9.1.0", same))));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void OnWindows_TheSystemIsAsked_AndDoesNotTrustAThrowawayCertificate()
        {
            if (Path.DirectorySeparatorChar != '\\') return;      // Windows only
            var r = Authenticode.Inspect(Fixture("signed-by-test-publisher.exe"));
            Assert.True(r.Intact, r.Problem);
            Assert.False(r.TrustedByWindows); Assert.False(r.Valid);
            Assert.StartsWith("Windows does not trust this signature", r.Problem);
        }
    }
}
