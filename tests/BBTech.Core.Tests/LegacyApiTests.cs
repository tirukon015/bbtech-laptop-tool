using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BBTech.Core.Sync;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.10.0: a USB registered with the Inspection Hub never uses the older /v1 API. In production every such call was
    /// refused (no computer id) and nothing was ever stored by it, while each saved test was queued and the whole queue
    /// sent again after every later test.
    /// </summary>
    public class LegacyApiTests
    {
        [Fact]
        public void ARegisteredUsb_DoesNotUseTheOlderApi_AnUnregisteredSetupStillDoes()
        {
            Assert.False(LegacyApi.InUse(registeredWithHub: true));
            Assert.True(LegacyApi.InUse(registeredWithHub: false));
            Assert.Contains("USB & Sync", LegacyApi.NotUsedMessage);
            Assert.DoesNotContain("\u2014", LegacyApi.NotUsedMessage);
        }

        [Fact]
        public void EveryOlderApiCall_InTheDesktop_IsGuarded()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "src", "BBTech.LaptopTool"))) root = Path.GetDirectoryName(root);
            Assert.NotNull(root);
            var files = Directory.GetFiles(Path.Combine(root, "src", "BBTech.LaptopTool"), "*.cs", SearchOption.AllDirectories)
                                 .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).ToList();
            Assert.NotEmpty(files);

            string sync = File.ReadAllText(files.Single(f => Path.GetFileName(f) == "UsbSyncService.cs"));
            // Both ways into a sync pass stop first for a registered USB.
            Assert.Matches(new Regex(@"RunNowAsync\(OperatorRecord actor\)\s*\{\s*if \(!LegacyInUse\) return"), sync);
            Assert.Matches(new Regex(@"TriggerInBackground\(OperatorRecord actor\)\s*\{\s*if \(!LegacyInUse\) return;"), sync);

            foreach (string f in files.Where(f => Path.GetFileName(f) != "UsbSyncService.cs"))
            {
                string[] lines = File.ReadAllLines(f);
                for (int i = 0; i < lines.Length; i++)
                {
                    bool queue = lines[i].Contains("new UsbSyncQueue(");
                    bool client = lines[i].Contains("UsbSyncService.CreateClient()");
                    if (!queue && !client) continue;
                    // The guard is on the same line (queue) or within the next lines before the client is used.
                    string window = string.Join("\n", lines.Skip(Math.Max(0, i - 2)).Take(5));
                    Assert.True(window.Contains("LegacyInUse"), Path.GetFileName(f) + ":" + (i + 1) + " calls the older API without checking UsbSyncService.LegacyInUse");
                }
            }
        }
    }
}
