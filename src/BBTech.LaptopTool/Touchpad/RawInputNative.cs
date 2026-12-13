using System;
using System.Runtime.InteropServices;

namespace BBTech.LaptopTool.Touchpad
{
    /// <summary>The Windows raw input (user32) and HID parser (hid.dll) calls used by the touchpad test. Read-only: nothing is sent to a device.</summary>
    internal static class RawInputNative
    {
        public const int WM_INPUT_DEVICE_CHANGE = 0x00FE, WM_INPUT = 0x00FF;
        public const uint RID_INPUT = 0x10000003, RIDI_PREPARSEDDATA = 0x20000005, RIDI_DEVICENAME = 0x20000007, RIDI_DEVICEINFO = 0x2000000b;
        public const uint RIM_TYPEMOUSE = 0, RIM_TYPEHID = 2;
        public const uint RIDEV_REMOVE = 0x1, RIDEV_DEVNOTIFY = 0x2000;
        public const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        /// <summary>RAWMOUSE: the button flags and data share one aligned 32-bit field with the raw buttons union.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort Flags;
            [FieldOffset(4)] public ushort ButtonFlags;
            [FieldOffset(6)] public short ButtonData;
            [FieldOffset(12)] public int LastX;
            [FieldOffset(16)] public int LastY;
        }

        /// <summary>RID_DEVICE_INFO with the HID part of its union (the mouse part is not needed).</summary>
        [StructLayout(LayoutKind.Explicit, Size = 32)]
        public struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(20)] public ushort UsagePage;
            [FieldOffset(22)] public ushort Usage;
        }

        /// <summary>HIDP_CAPS: 32 unsigned shorts, of which the named ones are used.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        public struct HIDP_CAPS
        {
            [FieldOffset(0)] public ushort Usage;
            [FieldOffset(2)] public ushort UsagePage;
            [FieldOffset(4)] public ushort InputReportByteLength;
            [FieldOffset(48)] public ushort NumberInputValueCaps;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        public struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(40)] public int LogicalMin;
            [FieldOffset(44)] public int LogicalMax;
            [FieldOffset(48)] public int PhysicalMin;
            [FieldOffset(52)] public int PhysicalMax;
            /// <summary>NotRange.Usage, or Range.UsageMin: the same position.</summary>
            [FieldOffset(56)] public ushort Usage;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW")]
        public static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRegisteredRawInputDevices([Out] RAWINPUTDEVICE[] devices, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")]
        public static extern uint GetDoubleClickTime();

        [DllImport("hid.dll")]
        public static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
        [DllImport("hid.dll")]
        public static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage, out uint value, IntPtr preparsed, byte[] report, uint length);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort link, [Out] ushort[] usages, ref uint count, IntPtr preparsed, byte[] report, uint length);
    }
}
