using System;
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

        private static string Wmi(string query, string property)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(query))
                using (var results = searcher.Get())
                    foreach (ManagementObject mo in results)
                        using (mo) { var v = mo[property]; if (v != null) return Convert.ToString(v).Trim(); }
            }
            catch (Exception ex) { AppLog.Warn("WMI read failed (" + property + "): " + ex.Message); }
            return null;
        }

        /// <summary>This computer's identity (computed once per run).</summary>
        public static ComputerIdentity Computer
        {
            get
            {
                if (_computer != null) return _computer;
                string uuid = Wmi("SELECT UUID FROM Win32_ComputerSystemProduct", "UUID");
                string board = Wmi("SELECT SerialNumber FROM Win32_BaseBoard", "SerialNumber");
                string guid = null;
                try
                {
                    using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                        guid = k?.GetValue("MachineGuid") as string;
                }
                catch (Exception ex) { AppLog.Warn("MachineGuid unreadable: " + ex.Message); }
                string maker = Wmi("SELECT Manufacturer FROM Win32_ComputerSystem", "Manufacturer");
                string model = Wmi("SELECT Model FROM Win32_ComputerSystem", "Model");
                _computer = ComputerIdentity.FromEvidence(uuid, board, guid, Environment.MachineName, ((maker ?? "") + " " + (model ?? "")).Trim());
                AppLog.Info("Computer reference " + _computer.Reference + " (from " + _computer.Sources + ")");
                return _computer;
            }
        }

        private static SnapshotLaptop _laptop;

        /// <summary>The firmware identifiers of this laptop (read once), so a scan request can be matched before any detection has run.</summary>
        public static SnapshotLaptop Laptop => _laptop ?? (_laptop = new SnapshotLaptop
        {
            Manufacturer = Wmi("SELECT Manufacturer FROM Win32_ComputerSystem", "Manufacturer"),
            Model = Wmi("SELECT Model FROM Win32_ComputerSystem", "Model"),
            SerialNumber = Wmi("SELECT SerialNumber FROM Win32_BIOS", "SerialNumber"),
            SystemUuid = Wmi("SELECT UUID FROM Win32_ComputerSystemProduct", "UUID"),
            BoardSerial = Wmi("SELECT SerialNumber FROM Win32_BaseBoard", "SerialNumber"),
            AssetTag = Wmi("SELECT SMBIOSAssetTag FROM Win32_SystemEnclosure", "SMBIOSAssetTag"),
        });

        /// <summary>The volume serial of the drive the app runs from (changes when the stick is formatted).</summary>
        public static string VolumeSerial => Usb.TryGetValue("volume_serial", out object v) ? v as string : null;

        /// <summary>Evidence about the stick the app runs from, for the Hub (empty when the app is not on a removable drive).</summary>
        public static Dictionary<string, object> Usb
        {
            get
            {
                if (_usb != null) return _usb;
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
                        foreach (ManagementObject part in disk.GetRelated("Win32_DiskPartition"))
                            using (part)
                                foreach (ManagementObject drive in part.GetRelated("Win32_DiskDrive"))
                                    using (drive)
                                    {
                                        Put(d, "product", drive["Model"]);
                                        Put(d, "manufacturer", drive["Manufacturer"]);
                                        Put(d, "hardware_serial", drive["SerialNumber"]);
                                        Put(d, "pnp_device_id", drive["PNPDeviceID"]);
                                    }
                    }
                }
                catch (Exception ex) { AppLog.Warn("USB identity unreadable: " + ex.Message); }
                if (!AppPaths.IsRunningFromRemovableDrive) d.Remove("hardware_serial");   // a fixed disk is not a BBTECH USB
                _usb = d;
                return _usb;
            }
        }

        private static void Put(Dictionary<string, object> d, string key, object value)
        {
            string s = Convert.ToString(value)?.Trim();
            if (!string.IsNullOrEmpty(s) && s.Length <= 200) d[key] = s;
        }
    }
}
