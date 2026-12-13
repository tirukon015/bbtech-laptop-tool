using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using BBTech.Core.Touchpad;
using BBTech.LaptopTool.Services;
using static BBTech.LaptopTool.Touchpad.RawInputNative;

namespace BBTech.LaptopTool.Touchpad
{
    /// <summary>Lists the mice and touchpads Windows knows, with their hardware ids. Conclusions are drawn by <see cref="PointerClassifier"/>.</summary>
    internal static class PointerDeviceReader
    {
        /// <summary>Takes up to a few seconds (WMI): call it on a background thread.</summary>
        public static List<PointerVerdict> Read(bool? isLaptop)
        {
            var devices = RawDevices();
            // Device descriptions: the raw input path holds the device instance id that WMI uses as its key.
            var pnp = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Wmi.Query("SELECT DeviceID, Name, Manufacturer, Service, HardwareID, ConfigManagerErrorCode, PNPClass FROM Win32_PnPEntity WHERE PNPClass = 'Mouse' OR PNPClass = 'HIDClass'"))
                pnp[Wmi.Str(o, "DeviceID")] = o;
            foreach (var d in devices)
                if (pnp.TryGetValue(InstanceId(d.Path), out var o)) { Describe(d, o); pnp.Remove(InstanceId(d.Path)); }

            // A pointing device with a driver problem sends no input and is missing above; it must still be seen.
            foreach (var o in pnp.Values.Where(o => Wmi.Str(o, "PNPClass") == "Mouse" && Wmi.Int(o, "ConfigManagerErrorCode") != 0))
            {
                var d = new PointerDeviceInfo { Path = Wmi.Str(o, "DeviceID").Replace('\\', '#') };
                Describe(d, o);
                devices.Add(d);
            }
            return PointerClassifier.ClassifyAll(devices, isLaptop ?? ReadIsLaptop());
        }

        private static bool? ReadIsLaptop()
        {
            var o = Wmi.Query("SELECT ChassisTypes FROM Win32_SystemEnclosure", timeoutSeconds: 3).FirstOrDefault();
            return o != null && Wmi.Raw(o, "ChassisTypes") is ushort[] t && t.Length > 0 ? Detect.SystemInfoProvider.IsPortableChassis(t[0]) : (bool?)null;
        }

        private static void Describe(PointerDeviceInfo d, ManagementBaseObject o)
        {
            d.Name = Wmi.Str(o, "Name");
            d.Manufacturer = Wmi.Str(o, "Manufacturer");
            d.Service = Wmi.Str(o, "Service");
            d.ProblemCode = Wmi.Int(o, "ConfigManagerErrorCode");
            if (Wmi.Raw(o, "HardwareID") is string[] ids) d.HardwareIds = ids.ToList();
        }

        /// <summary>"\\?\HID#ELAN0501&amp;Col01#5&amp;2b8e0b0#{guid}" → "HID\ELAN0501&amp;Col01\5&amp;2b8e0b0".</summary>
        private static string InstanceId(string path)
        {
            var parts = (path ?? "").Replace(@"\\?\", "").Replace(@"\??\", "").Split('#');
            return parts.Length < 3 ? "" : string.Join("\\", parts.Take(3));
        }

        private static List<PointerDeviceInfo> RawDevices()
        {
            var result = new List<PointerDeviceInfo>();
            uint size = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST)), count = 0;
            if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue || count == 0) return result;
            count += 8;   // a device may be plugged in between the two calls
            var list = new RAWINPUTDEVICELIST[count];
            uint got = GetRawInputDeviceList(list, ref count, size);
            if (got == uint.MaxValue) return result;
            foreach (var item in list.Take((int)got).Where(i => i.dwType == RIM_TYPEMOUSE || i.dwType == RIM_TYPEHID))
            {
                var d = new PointerDeviceInfo { Handle = item.hDevice.ToInt64(), Path = NameOf(item.hDevice) };
                if (item.dwType == RIM_TYPEHID)
                {
                    var info = InfoOf(item.hDevice);
                    if (info.UsagePage != 0x0D || info.Usage != 0x05) continue;
                    d.UsagePage = info.UsagePage; d.Usage = info.Usage;
                }
                result.Add(d);
            }
            return result;
        }

        private static string NameOf(IntPtr device)
        {
            uint chars = 0;
            GetRawInputDeviceInfo(device, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
            if (chars == 0 || chars > 4096) return "";
            IntPtr p = Marshal.AllocHGlobal((int)(chars + 1) * 2);
            try
            {
                uint n = GetRawInputDeviceInfo(device, RIDI_DEVICENAME, p, ref chars);
                return n == 0 || n == uint.MaxValue ? "" : (Marshal.PtrToStringUni(p, (int)n) ?? "").TrimEnd('\0');
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        private static RID_DEVICE_INFO InfoOf(IntPtr device)
        {
            uint size = (uint)Marshal.SizeOf(typeof(RID_DEVICE_INFO));
            IntPtr p = Marshal.AllocHGlobal((int)size);
            try
            {
                Marshal.StructureToPtr(new RID_DEVICE_INFO { cbSize = size }, p, false);
                uint n = GetRawInputDeviceInfo(device, RIDI_DEVICEINFO, p, ref size);
                return n == 0 || n == uint.MaxValue ? new RID_DEVICE_INFO() : (RID_DEVICE_INFO)Marshal.PtrToStructure(p, typeof(RID_DEVICE_INFO));
            }
            finally { Marshal.FreeHGlobal(p); }
        }
    }
}
