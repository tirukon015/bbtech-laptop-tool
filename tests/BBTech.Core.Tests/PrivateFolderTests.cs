using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using BBTech.Core.Security;
using Xunit;

namespace BBTech.Core.Tests
{
    public class PrivateFolderTests
    {
        [Fact]
        public void EachFolderIsNew_AndOldOnesAreRemoved()
        {
            string a = PrivateFolder.Create(false), b = PrivateFolder.Create(false);
            try
            {
                Assert.NotEqual(a, b); Assert.True(Directory.Exists(a)); Assert.Empty(Directory.GetFileSystemEntries(a));
                Directory.SetCreationTimeUtc(a, DateTime.UtcNow.AddDays(-3));
                PrivateFolder.RemoveOld(false, DateTime.UtcNow.AddDays(-1));
                Assert.False(Directory.Exists(a)); Assert.True(Directory.Exists(b));
            }
            finally { foreach (var d in new[] { a, b }) if (Directory.Exists(d)) Directory.Delete(d, true); }
        }

        /// <summary>Runs where the tests run as administrator (the Windows CI machine does).</summary>
        [Fact]
        public void AsAdministrator_OnlyAdministratorsAndWindowsMayOpenIt()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
            string d = PrivateFolder.Create(true);
            try
            {
                Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), d, StringComparison.OrdinalIgnoreCase);
                File.WriteAllText(Path.Combine(d, "tool.exe"), "x");
                foreach (var acl in new FileSystemSecurity[] { Directory.GetAccessControl(d), File.GetAccessControl(Path.Combine(d, "tool.exe")) })
                {
                    var who = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => ((SecurityIdentifier)r.IdentityReference).Value).Distinct().OrderBy(x => x).ToArray();
                    Assert.Equal(new[] { "S-1-5-18", "S-1-5-32-544" }, who);
                }
            }
            finally { Directory.Delete(d, true); }
        }
    }
}
