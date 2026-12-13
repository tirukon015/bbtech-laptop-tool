using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using BBTech.Core.Touchpad;
using static BBTech.LaptopTool.Touchpad.RawInputNative;

namespace BBTech.LaptopTool.Touchpad
{
    /// <summary>
    /// Delivers the raw mouse and touchpad input of one window while it is open. Input is only received while the window
    /// is in front (no background listening), and Windows' registration is put back as it was when this is closed.
    /// </summary>
    internal sealed class RawPointerSource : IDisposable
    {
        private static readonly uint DeviceSize = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE));
        private static readonly int HeaderSize = Marshal.SizeOf(typeof(RAWINPUTHEADER));

        private readonly HwndSource _window;
        private readonly RAWINPUTDEVICE[] _before;
        private readonly Dictionary<IntPtr, HidTouchParser> _parsers = new Dictionary<IntPtr, HidTouchParser>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _open;

        public event Action<RawPointerInput> Mouse;
        /// <summary>A complete frame; the second value is the pad's width divided by its height (0 = not declared).</summary>
        public event Action<TouchFrame, double> Touch;
        /// <summary>A pointing device was connected or removed.</summary>
        public event Action DevicesChanged;

        /// <summary>The time base of every event, in milliseconds.</summary>
        public double Now => _clock.Elapsed.TotalMilliseconds;

        public RawPointerSource(HwndSource window)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _before = Registered().Where(Ours).ToArray();
            var wanted = new[]
            {
                new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_DEVNOTIFY, Target = window.Handle },
                new RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x05, Flags = RIDEV_DEVNOTIFY, Target = window.Handle },
            };
            if (!RegisterRawInputDevices(wanted, (uint)wanted.Length, DeviceSize)) throw new Win32Exception(Marshal.GetLastWin32Error());
            _open = true;
            window.AddHook(Hook);
        }

        private static bool Ours(RAWINPUTDEVICE d) => (d.UsagePage == 0x01 && d.Usage == 0x02) || (d.UsagePage == 0x0D && d.Usage == 0x05);

        private static RAWINPUTDEVICE[] Registered()
        {
            uint count = 0;
            GetRegisteredRawInputDevices(null, ref count, DeviceSize);
            if (count == 0) return new RAWINPUTDEVICE[0];
            var list = new RAWINPUTDEVICE[count];
            uint got = GetRegisteredRawInputDevices(list, ref count, DeviceSize);
            return got == uint.MaxValue ? new RAWINPUTDEVICE[0] : list.Take((int)got).ToArray();
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // The message is never marked as handled: Windows frees the input in its default handling.
            if (msg == WM_INPUT)
            {
                try { Read(lParam); } catch (Exception ex) { Logging.AppLog.Warn("Raw input could not be read", ex); }
            }
            else if (msg == WM_INPUT_DEVICE_CHANGE)
            {
                if (_parsers.TryGetValue(lParam, out var old)) { old.Dispose(); _parsers.Remove(lParam); }
                DevicesChanged?.Invoke();
            }
            return IntPtr.Zero;
        }

        private void Read(IntPtr input)
        {
            double ms = Now;
            uint size = 0;
            GetRawInputData(input, RID_INPUT, IntPtr.Zero, ref size, (uint)HeaderSize);
            if (size < HeaderSize || size > 65536) return;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(input, RID_INPUT, buffer, ref size, (uint)HeaderSize) == uint.MaxValue) return;
                var header = (RAWINPUTHEADER)Marshal.PtrToStructure(buffer, typeof(RAWINPUTHEADER));
                IntPtr data = IntPtr.Add(buffer, HeaderSize);
                if (header.dwType == RIM_TYPEMOUSE) ReadMouse(header.hDevice, data, ms);
                else if (header.dwType == RIM_TYPEHID) ReadTouch(header.hDevice, data, (int)size - HeaderSize, ms);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private void ReadMouse(IntPtr device, IntPtr data, double ms)
        {
            var m = (RAWMOUSE)Marshal.PtrToStructure(data, typeof(RAWMOUSE));
            Mouse?.Invoke(new RawPointerInput
            {
                Handle = device.ToInt64(),
                TimeMs = ms,
                Moved = m.LastX != 0 || m.LastY != 0,
                LeftDown = (m.ButtonFlags & 0x0001) != 0,
                RightDown = (m.ButtonFlags & 0x0004) != 0,
                Wheel = (m.ButtonFlags & 0x0400) != 0 ? m.ButtonData : 0,
            });
        }

        private void ReadTouch(IntPtr device, IntPtr data, int available, double ms)
        {
            if (!_parsers.TryGetValue(device, out var parser)) _parsers[device] = parser = new HidTouchParser(device);
            int length = Marshal.ReadInt32(data), count = Marshal.ReadInt32(data, 4);
            if (length <= 0 || count <= 0 || 8L + (long)length * count > available) return;
            for (int i = 0; i < count; i++)
            {
                var report = new byte[length];
                Marshal.Copy(IntPtr.Add(data, 8 + i * length), report, 0, length);
                var frame = parser.Add(report, ms);
                if (frame != null) Touch?.Invoke(frame, parser.WidthToHeight);
            }
        }

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            _window.RemoveHook(Hook);
            var remove = new[]
            {
                new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_REMOVE },
                new RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x05, Flags = RIDEV_REMOVE },
            };
            RegisterRawInputDevices(remove, (uint)remove.Length, DeviceSize);
            if (_before.Length > 0) RegisterRawInputDevices(_before, (uint)_before.Length, DeviceSize);
            foreach (var p in _parsers.Values) p.Dispose();
            _parsers.Clear();
        }
    }
}
