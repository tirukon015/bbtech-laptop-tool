using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Layout next to the executable (USB root):
    ///   BBTech Laptop Tool.exe        the only file that has to be copied
    ///   BBTech Data\                  created on first use: exports\, reports\, logs\
    /// Embedded tools are extracted to %TEMP% on demand (see ToolBundle) and removed on exit.
    /// If the USB drive is write-protected, writable folders fall back to
    /// %LOCALAPPDATA%\BBTech Laptop Tool so the app keeps working.
    /// </summary>
    public static class AppPaths
    {
        public static string BaseDir { get; private set; }

        public static string DataDir { get; private set; }
        public static string LogsDir { get; private set; }
        public static string ExportsDir => Path.Combine(DataDir, "exports");
        public static string ReportsDir => Path.Combine(DataDir, "reports");
        public static string SyncQueuePath => Path.Combine(DataDir, "sync", "sync_queue.dat");
        public static string AuditLogPath => Path.Combine(DataDir, "audit", "audit_log.dat");
        /// <summary>Encrypted per-laptop history copies that survive a Windows reinstall of the laptop.</summary>
        public static string CarryDir => Path.Combine(DataDir, "carry");
        public static string TempDir => Path.Combine(Path.GetTempPath(), "BBTechLaptopTool", "work");
        public static bool UsingFallbackStorage { get; private set; }

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public static void Init()
        {
            BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

            string data = Path.Combine(BaseDir, "BBTech Data");
            // Run from a copy on the computer (not from the stick): use an enrolled BBTECH USB that is plugged in, so
            // the same USB identity and records follow the stick to any computer.
            if (!IsRunningFromRemovableDrive && !File.Exists(Path.Combine(data, "platform", "usb.json")))
            {
                string usb = FindEnrolledUsbData();
                if (usb != null) { data = usb; DataOnOtherDrive = true; }
            }
            string logs = Path.Combine(data, "logs");
            if (!IsWritable(data) || !IsWritable(logs))
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BBTech Laptop Tool");
                data = Path.Combine(root, "data");
                logs = Path.Combine(root, "logs");
                UsingFallbackStorage = true;
            }
            DataDir = data;
            LogsDir = logs;
        }

        /// <summary>True when the records are on a BBTECH USB found on another drive than the program's.</summary>
        public static bool DataOnOtherDrive { get; private set; }

        /// <summary>The "BBTech Data" folder of an enrolled BBTECH USB that is plugged in, or null (see <see cref="BBTech.Core.Records.UsbDriveChoice"/>).</summary>
        public static string FindEnrolledUsbData()
        {
            var found = new List<BBTech.Core.Records.UsbDriveChoice.Candidate>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) continue;
                        bool ready = d.IsReady;
                        found.Add(new BBTech.Core.Records.UsbDriveChoice.Candidate
                        {
                            Root = d.RootDirectory.FullName, Type = d.DriveType, Ready = ready,
                            Enrolled = ready && File.Exists(Path.Combine(d.RootDirectory.FullName, "BBTech Data", "platform", "usb.json")),
                        });
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            string root = BBTech.Core.Records.UsbDriveChoice.Pick(found, Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            return root == null ? null : Path.Combine(root, "BBTech Data");
        }

        public static bool IsRunningFromRemovableDrive
        {
            get
            {
                try { return new DriveInfo(Path.GetPathRoot(BaseDir)).DriveType == DriveType.Removable; }
                catch { return false; }
            }
        }

        public static string DriveLetter
        {
            get { try { return Path.GetPathRoot(BaseDir); } catch { return ""; } }
        }

        public static string Ensure(string dir)
        {
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>A unique temp file inside data\temp (deleted by the caller).</summary>
        public static string NewTempFile(string extension)
        {
            Ensure(TempDir);
            return Path.Combine(TempDir, Guid.NewGuid().ToString("N") + extension);
        }

        public static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        private static bool IsWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }
    }
}

