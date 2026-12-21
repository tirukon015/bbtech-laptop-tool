using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// The third-party utilities (BatteryInfoView, HD Sentinel, Free PC Audit) are embedded in
    /// "BBTech Laptop Tool.exe" as compressed resources, so the USB only needs the single EXE.
    ///
    /// A tool is extracted only when it is first used (lazy), into
    /// a folder made new for this run (see <see cref="Core.Security.PrivateFolder"/>; files found from an earlier
    /// run are never started), and the whole folder is deleted when the app closes, so nothing is left behind on the customer's laptop and every run starts with fresh
    /// tool data (no previous laptop's HD Sentinel data).
    ///
    /// Override: if a folder "tools\&lt;tool&gt;" exists next to the EXE it is used instead (for example a
    /// licensed HD Sentinel Portable folder that must keep its licence file on the USB).
    /// </summary>
    public static class ToolBundle
    {
        public const string BatteryInfoView = "BatteryInfoView";
        public const string HdSentinel = "HDSentinel";
        public const string FreePcAudit = "FreePCAudit";
        public const string SpeakerVideo = "SpeakerTest.mp4";

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, string> Resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string _root;
        private static string ExtractRoot
        {
            get { lock (Sync) return _root ?? (_root = Core.Security.PrivateFolder.Create(ElevationHelper.IsAdministrator)); }
        }

        private static string ResourceName(string tool) => "bundle." + tool + (tool.EndsWith(".mp4") ? "" : ".zip");

        private static string ExternalDir(string tool) => Path.Combine(AppPaths.BaseDir, "tools", tool);

        /// <summary>Cheap check (no extraction): is the tool embedded or provided next to the EXE?</summary>
        public static bool IsAvailable(string tool)
        {
            if (Directory.Exists(ExternalDir(tool))) return true;
            return Assembly.GetExecutingAssembly().GetManifestResourceInfo(ResourceName(tool)) != null;
        }

        /// <summary>
        /// Returns the folder containing the tool, extracting it on first use. Null if unavailable.
        /// Can take a few seconds for HD Sentinel: call from a background thread.
        /// </summary>
        public static string GetToolDir(string tool)
        {
            lock (Sync)
            {
                if (Resolved.TryGetValue(tool, out var cached) && Directory.Exists(cached)) return cached;

                string external = ExternalDir(tool);
                if (Directory.Exists(external)) return Resolved[tool] = external;

                string target = Path.Combine(ExtractRoot, tool);

                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName(tool)))
                {
                    if (res == null)
                    {
                        AppLog.Warn("Embedded tool not found: " + tool);
                        return null;
                    }
                    try
                    {
                        if (Directory.Exists(target))
                        {
                            // An extraction that failed halfway may still be locked: use another folder instead of failing.
                            try { Directory.Delete(target, true); }
                            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { target = target + "-" + Guid.NewGuid().ToString("N").Substring(0, 8); }
                        }
                        Directory.CreateDirectory(target);
                        using (var zip = new ZipArchive(res, ZipArchiveMode.Read))
                        {
                            string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
                            foreach (var entry in zip.Entries)
                            {
                                string dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
                                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
                                if (entry.FullName.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
                                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                                entry.ExtractToFile(dest, true);
                            }
                        }
                        AppLog.Info("Extracted embedded tool: " + tool);
                        return Resolved[tool] = target;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Could not extract " + tool, ex);
                        return null;
                    }
                }
            }
        }

        /// <summary>Embedded media file (optional), extracted on demand. Null if not embedded.</summary>
        public static string GetMediaFile(string name)
        {
            lock (Sync)
            {
                string external = Path.Combine(AppPaths.BaseDir, "tests", name);
                if (File.Exists(external)) return external;
                if (Resolved.TryGetValue(name, out var made) && File.Exists(made)) return made;
                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName(name)))
                {
                    if (res == null) return null;
                    try
                    {
                        string target = Path.Combine(ExtractRoot, "media", name);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (var f = File.Create(target)) res.CopyTo(f);
                        return Resolved[name] = target;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Could not extract media " + name, ex);
                        return null;
                    }
                }
            }
        }

        /// <summary>
        /// 2.14: the speaker test sequence the program makes itself, written once into the private work folder.
        /// Null (with the reason in the log) only when the file cannot be written there.
        /// </summary>
        public static string GetGeneratedSpeakerSequence()
        {
            lock (Sync)
            {
                try
                {
                    string target = Path.Combine(ExtractRoot, "media", Core.Testing.SpeakerTestSequence.FileName);
                    if (Core.Testing.SpeakerTestSequence.IsValidFile(target)) return target;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.WriteAllBytes(target, Core.Testing.SpeakerTestSequence.Wav());
                    return target;
                }
                catch (Exception ex) { Logging.AppLog.Warn("Speaker test sequence could not be written: " + ex.Message); return null; }
            }
        }

        public static bool HasMedia(string name) =>
            File.Exists(Path.Combine(AppPaths.BaseDir, "tests", name)) ||
            Assembly.GetExecutingAssembly().GetManifestResourceInfo(ResourceName(name)) != null;

        /// <summary>Called on exit: remove everything that was extracted (best effort).</summary>
        public static void Cleanup()
        {
            string mine; lock (Sync) mine = _root;
            if (mine != null) try { Directory.Delete(mine, true); } catch (IOException) { } catch (UnauthorizedAccessException) { /* a tool may still be open */ }
            Core.Security.PrivateFolder.RemoveOld(ElevationHelper.IsAdministrator, DateTime.UtcNow.AddDays(-1));
            // The work folder, and tools that versions before 2.3.1 left here.
            try
            {
                string all = Path.Combine(Path.GetTempPath(), "BBTechLaptopTool");
                if (!Directory.Exists(all)) return;
                foreach (var d in Directory.GetDirectories(all).Concat(new[] { all }))
                {
                    try { Directory.Delete(d, true); } catch { /* a tool (e.g. HD Sentinel) may still be open */ }
                }
            }
            catch { }
        }
    }
}
