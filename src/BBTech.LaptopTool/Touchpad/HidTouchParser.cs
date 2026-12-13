using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BBTech.Core.Touchpad;
using static BBTech.LaptopTool.Touchpad.RawInputNative;

namespace BBTech.LaptopTool.Touchpad
{
    /// <summary>
    /// Reads the fingers out of one precision touchpad's HID reports with Windows' own HID parser, using the report
    /// layout the device declares. Putting reports together into frames is done by <see cref="TouchFrameAssembler"/>.
    /// </summary>
    internal sealed class HidTouchParser : IDisposable
    {
        private const int Input = 0;
        private const ushort PageGeneric = 0x01, PageButton = 0x09, PageDigitizer = 0x0D;
        private const ushort UsageX = 0x30, UsageY = 0x31, UsageTip = 0x42, UsageConfidence = 0x47, UsageContactId = 0x51, UsageContactCount = 0x54;

        private sealed class FingerSlot { public ushort Link; public AxisRange X, Y; }

        private IntPtr _preparsed;
        private readonly List<FingerSlot> _slots = new List<FingerSlot>();
        private ushort _countLink;
        private readonly TouchFrameAssembler _assembler = new TouchFrameAssembler();

        /// <summary>Pad width divided by height, from the declared physical size; 0 when the device does not declare it.</summary>
        public double WidthToHeight { get; private set; }
        public bool CanReadFingers => _slots.Count > 0;

        public HidTouchParser(IntPtr device)
        {
            uint size = 0;
            GetRawInputDeviceInfo(device, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size == 0) return;
            _preparsed = Marshal.AllocHGlobal((int)size);
            uint read = GetRawInputDeviceInfo(device, RIDI_PREPARSEDDATA, _preparsed, ref size);
            if (read == 0 || read == uint.MaxValue || HidP_GetCaps(_preparsed, out var caps) != HIDP_STATUS_SUCCESS || caps.NumberInputValueCaps == 0) return;
            ushort count = caps.NumberInputValueCaps;
            var values = new HIDP_VALUE_CAPS[count];
            if (HidP_GetValueCaps(Input, values, ref count, _preparsed) != HIDP_STATUS_SUCCESS) return;

            var known = values.Take(count).ToList();
            foreach (var c in known.Where(v => v.UsagePage == PageDigitizer && v.Usage == UsageContactCount)) _countLink = c.LinkCollection;
            // Every finger has its own link collection with a contact id and a position.
            foreach (var id in known.Where(v => v.UsagePage == PageDigitizer && v.Usage == UsageContactId).OrderBy(v => v.LinkCollection))
            {
                var x = known.Where(v => v.UsagePage == PageGeneric && v.Usage == UsageX && v.LinkCollection == id.LinkCollection).ToList();
                var y = known.Where(v => v.UsagePage == PageGeneric && v.Usage == UsageY && v.LinkCollection == id.LinkCollection).ToList();
                if (x.Count == 0 || y.Count == 0) continue;
                var slot = new FingerSlot { Link = id.LinkCollection, X = new AxisRange(x[0].LogicalMin, x[0].LogicalMax), Y = new AxisRange(y[0].LogicalMin, y[0].LogicalMax) };
                if (!slot.X.IsValid || !slot.Y.IsValid) continue;
                _slots.Add(slot);
                double w = (double)x[0].PhysicalMax - x[0].PhysicalMin, h = (double)y[0].PhysicalMax - y[0].PhysicalMin;
                if (w > 0 && h > 0) WidthToHeight = w / h;
            }
        }

        /// <summary>Returns a frame when this report completes one, otherwise null.</summary>
        public TouchFrame Add(byte[] report, double ms)
        {
            if (!CanReadFingers) return null;
            uint length = (uint)report.Length;
            if (HidP_GetUsageValue(Input, PageDigitizer, _countLink, UsageContactCount, out uint fingers, _preparsed, report, length) != HIDP_STATUS_SUCCESS)
                return null;   // another report of the same device (for example its mouse or settings report)
            var r = new TouchReport { ContactCount = (int)Math.Min(fingers, 20), TimeMs = ms, Button = Pressed(PageButton, 0, report).Count > 0 };
            foreach (var s in _slots)
            {
                if (HidP_GetUsageValue(Input, PageDigitizer, s.Link, UsageContactId, out uint id, _preparsed, report, length) != HIDP_STATUS_SUCCESS ||
                    HidP_GetUsageValue(Input, PageGeneric, s.Link, UsageX, out uint x, _preparsed, report, length) != HIDP_STATUS_SUCCESS ||
                    HidP_GetUsageValue(Input, PageGeneric, s.Link, UsageY, out uint y, _preparsed, report, length) != HIDP_STATUS_SUCCESS) continue;
                double? sx = s.X.Scale(unchecked((int)x)), sy = s.Y.Scale(unchecked((int)y));
                if (sx == null || sy == null) continue;
                var flags = Pressed(PageDigitizer, s.Link, report);
                r.Contacts.Add(new TouchContact { Id = (int)id, Tip = flags.Contains(UsageTip), Confident = flags.Contains(UsageConfidence), X = sx.Value, Y = sy.Value });
            }
            return _assembler.Add(r);
        }

        private List<ushort> Pressed(ushort page, ushort link, byte[] report)
        {
            uint count = 32;
            var usages = new ushort[count];
            return HidP_GetUsages(Input, page, link, usages, ref count, _preparsed, report, (uint)report.Length) == HIDP_STATUS_SUCCESS
                ? usages.Take((int)count).ToList() : new List<ushort>();
        }

        public void Dispose()
        {
            if (_preparsed != IntPtr.Zero) Marshal.FreeHGlobal(_preparsed);
            _preparsed = IntPtr.Zero;
            _slots.Clear();
        }
    }
}
