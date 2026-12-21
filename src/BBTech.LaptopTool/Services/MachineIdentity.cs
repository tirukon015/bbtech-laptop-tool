using System;
using System.Threading.Tasks;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using BBTech.Core.Records;
using BBTech.LaptopTool.Logging;
using Microsoft.Win32;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Reads the identifiers used for activation through supported Windows interfaces (WMI and the registry).
    /// The computer identifiers are hashed before they leave this class; the USB evidence (manufacturer, product,
    /// serials, size, file system) is hardware information, not personal data. Every read is best effort.
    /// </summary>
    public static class MachineIdentity
    {
        private static ComputerIdentity _computer;
        private static Dictionary<string, object> _usb;

        /// <summary>One query, the asked properties of its first row (null when it failed or has no row).</summary>
        private static Dictionary<string, string> First(string query, params string[] properties)
        {
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using (var searcher = new ManagementObjectSearcher(query))
                using (var results = searcher.Get())
                    foreach (ManagementObject mo in results)
                        using (mo)
                        {
                            foreach (string p in properties) { var v = mo[p]; row[p] = v == null ? null : Convert.ToString(v).Trim(); }
                            return row;
                        }
            }
            catch (Exception ex) { AppLog.Warn("WMI read failed (" + string.Join(", ", properties) + "): " + ex.Message); }
            return null;
        }

        private static string Value(Dictionary<string, string> row, string property) => row != null && row.TryGetValue(property, out string v) ? v : null;

        // The firmware facts both identities need. Each is read once per run, and the independent ones at the same time
        // (they used to be read one after the other, and the computer system twice for each identity).
        private static readonly Lazy<Task<Dictionary<string, string>>> ComputerSystem = Once("SELECT Manufacturer, Model FROM Win32_ComputerSystem", "Manufacturer", "Model");
        private static readonly Lazy<Task<Dictionary<string, string>>> Product = Once("SELECT UUID FROM Win32_ComputerSystemProduct", "UUID");
        private static readonly Lazy<Task<Dictionary<string, string>>> Board = Once("SELECT SerialNumber FROM Win32_BaseBoard", "SerialNumber");
        private static readonly Lazy<Task<Dictionary<string, string>>> Bios = Once("SELECT SerialNumber FROM Win32_BIOS", "SerialNumber");
        private static readonly Lazy<Task<Dictionary<string, string>>> Enclosure = Once("SELECT SMBIOSAssetTag FROM Win32_SystemEnclosure", "SMBIOSAssetTag");

        private static Lazy<Task<Dictionary<string, string>>> Once(string query, params string[] properties) =>
            new Lazy<Task<Dictionary<string, string>>>(() => Task.Run(() => First(query, properties)), LazyThreadSafetyMode.ExecutionAndPublication);

        private static readonly object ComputerGate = new object();

        /// <summary>This computer's identity (computed once per run).</summary>
        public static ComputerIdentity Computer
        {
            get
            {
                if (_computer != null) return _computer;
                lock (ComputerGate)
                {
                    if (_computer != null) return _computer;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var cs = ComputerSystem.Value; var product = Product.Value; var board = Board.Value;   // started together
                    string guid = null;
                    try
                    {
                        using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                            guid = k?.GetValue("MachineGuid") as string;
                    }
                    catch (Exception ex) { AppLog.Warn("MachineGuid unreadable: " + ex.Message); }
                    string maker = Value(cs.Result, "Manufacturer"), model = Value(cs.Result, "Model");
                    _computer = ComputerIdentity.FromEvidence(Value(product.Result, "UUID"), Value(board.Result, "SerialNumber"), guid, Environment.MachineName, ((maker ?? "") + " " + (model ?? "")).Trim());
                    AppLog.Info("Computer reference " + _computer.Reference + " (from " + _computer.Sources + "; read in " + sw.ElapsedMilliseconds + " ms)");
                    return _computer;
                }
            }
        }

        private static SnapshotLaptop _laptop;

        /// <summary>The firmware identifiers of this laptop (read once), so a scan request can be matched before any detection has run.</summary>
        public static SnapshotLaptop Laptop
        {
            get
            {
                if (_laptop != null) return _laptop;
                var cs = ComputerSystem.Value; var bios = Bios.Value; var product = Product.Value; var board = Board.Value; var enclosure = Enclosure.Value;   // started together
                return _laptop = new SnapshotLaptop
                {
                    Manufacturer = Value(cs.Result, "Manufacturer"),
                    Model = Value(cs.Result, "Model"),
                    SerialNumber = Value(bios.Result, "SerialNumber"),
                    SystemUuid = Value(product.Result, "UUID"),
                    BoardSerial = Value(board.Result, "SerialNumber"),
                    AssetTag = Value(enclosure.Result, "SMBIOSAssetTag"),
                };
            }
        }

        private static readonly object UsbGate = new object();
        private static Dictionary<string, object> _volume;

        /// <summary>
        /// The volume the app runs from: serial, file system and size, as Windows (WMI) reports them. One direct query;
        /// this is all the start of the program needs to recognise the stick it was activated on.
        /// </summary>
        private static Dictionary<string, object> Volume
        {
            get
            {
                if (_volume != null) return _volume;
                lock (UsbGate)
                {
                    if (_volume != null) return _volume;
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    try
                    {
                        string letter = AppPaths.DriveLetter.TrimEnd(Path.DirectorySeparatorChar);   // e.g. "E:"
                        using (var disk = new ManagementObject("Win32_LogicalDisk.DeviceID='" + letter + "'"))
                        {
                            disk.Get();
                            Put(d, "volume_serial", disk["VolumeSerialNumber"]);
                            Put(d, "file_system", disk["FileSystem"]);
                            if (disk["Size"] is ulong size) d["size_bytes"] = (long)size;
                        }
                    }
                    catch (Exception ex) { AppLog.Warn("USB volume unreadable: " + ex.Message); }
                    return _volume = d;
                }
            }
        }

        /// <summary>The volume serial of the drive the app runs from (changes when the stick is formatted).</summary>
        public static string VolumeSerial => Volume.TryGetValue("volume_serial", out object v) ? v as string : null;

        /// <summary>Evidence about the stick the app runs from, for the Hub (empty when the app is not on a removable drive).</summary>
        public static Dictionary<string, object> Usb
        {
            get
            {
                if (_usb != null) return _usb;
                lock (UsbGate)
                {
                    if (_usb != null) return _usb;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var d = new Dictionary<string, object>(Volume, StringComparer.Ordinal);
                    string letter = AppPaths.DriveLetter.TrimEnd(Path.DirectorySeparatorChar);
                    string how = "disk number";
                    // The physical drive behind the volume. Windows is asked for the disk number of the volume and then
                    // for that one drive: the same properties from the same WMI class as before, without walking the
                    // partition associations (which takes seconds on many laptops). The walk stays as the fallback.
                    if (!DriveByNumber(letter, d)) { how = "associations"; DriveByAssociation(letter, d); }
                    if (!AppPaths.IsRunningFromRemovableDrive) d.Remove("hardware_serial");   // a fixed disk is not a BBTECH USB
                    AppLog.Info("USB identity read in " + sw.ElapsedMilliseconds + " ms (" + how + ").");
                    return _usb = d;
                }
            }
        }

        private static void PutDrive(Dictionary<string, object> d, ManagementBaseObject drive)
        {
            Put(d, "product", drive["Model"]);
            Put(d, "manufacturer", drive["Manufacturer"]);
            Put(d, "hardware_serial", drive["SerialNumber"]);
            Put(d, "pnp_device_id", drive["PNPDeviceID"]);
        }

        private static bool DriveByNumber(string letter, Dictionary<string, object> d)
        {
            try
            {
                int? number = DiskNumberOf(letter);
                if (number == null) return false;
                using (var searcher = new ManagementObjectSearcher("SELECT Model, Manufacturer, SerialNumber, PNPDeviceID FROM Win32_DiskDrive WHERE Index = " + number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                using (var results = searcher.Get())
                    foreach (ManagementObject drive in results)
                        using (drive) { PutDrive(d, drive); return true; }
            }
            catch (Exception ex) { AppLog.Warn("USB drive not read by its number: " + ex.Message); }
            return false;
        }

        private static void DriveByAssociation(string letter, Dictionary<string, object> d)
        {
            try
            {
                using (var disk = new ManagementObject("Win32_LogicalDisk.DeviceID='" + letter + "'"))
                    foreach (ManagementObject part in disk.GetRelated("Win32_DiskPartition"))
                        using (part)
                            foreach (ManagementObject drive in part.GetRelated("Win32_DiskDrive"))
                                using (drive) PutDrive(d, drive);
            }
            catch (Exception ex) { AppLog.Warn("USB identity unreadable: " + ex.Message); }
        }

        /// <summary>For the Windows check only: the evidence read the way versions up to 2.12.0 read it, to compare with <see cref="Usb"/>.</summary>
        public static Dictionary<string, object> UsbByAssociation()
        {
            var d = new Dictionary<string, object>(Volume, StringComparer.Ordinal);
            DriveByAssociation(AppPaths.DriveLetter.TrimEnd(Path.DirectorySeparatorChar), d);
            if (!AppPaths.IsRunningFromRemovableDrive) d.Remove("hardware_serial");
            return d;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StorageDeviceNumber { public int DeviceType; public int DeviceNumber; public int PartitionNumber; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, IntPtr input, uint inputSize, out StorageDeviceNumber output, uint outputSize, out uint returned, IntPtr overlapped);

        /// <summary>The number of the physical disk that holds a volume ("E:"), or null. Opens the volume without read or write access.</summary>
        private static int? DiskNumberOf(string letter)
        {
            const uint ShareReadWrite = 0x1 | 0x2, OpenExisting = 3, IoctlStorageGetDeviceNumber = 0x002D1080;
            using (var h = CreateFile(@"\\.\" + letter, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                if (!DeviceIoControl(h, IoctlStorageGetDeviceNumber, IntPtr.Zero, 0, out StorageDeviceNumber n, (uint)Marshal.SizeOf(typeof(StorageDeviceNumber)), out _, IntPtr.Zero)) return null;
                return n.DeviceNumber >= 0 ? n.DeviceNumber : (int?)null;
            }
        }

        private static void Put(Dictionary<string, object> d, string key, object value)
        {
            string s = Convert.ToString(value)?.Trim();
            if (!string.IsNullOrEmpty(s) && s.Length <= 200) d[key] = s;
        }
    }
}
