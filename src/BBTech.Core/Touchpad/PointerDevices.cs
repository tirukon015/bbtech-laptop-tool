using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BBTech.Core.Touchpad
{
    public enum PointerKind
    {
        /// <summary>Reports every finger through the standard HID touchpad collection.</summary>
        PrecisionTouchpad,
        /// <summary>A Synaptics, ELAN or ALPS touchpad working through its own (legacy) driver or as a mouse.</summary>
        VendorTouchpad,
        /// <summary>Built-in PS/2 pointing device that identifies itself only as a mouse: usually the touchpad, not provable.</summary>
        Ps2Compatible,
        ExternalTouchpad,
        ExternalMouse,
        /// <summary>Remote desktop, virtual machine or injected pointer.</summary>
        Virtual,
        Unknown,
    }

    /// <summary>One pointing device as Windows describes it. Only facts: the conclusion is drawn by the classifier.</summary>
    public sealed class PointerDeviceInfo
    {
        /// <summary>Raw input device handle (0 = not a raw input device).</summary>
        public long Handle { get; set; }
        /// <summary>Raw input name, e.g. <c>\\?\HID#ELAN0501&amp;Col01#5&amp;2b8e0b0&amp;0&amp;0000#{378de44c-...}</c>.</summary>
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        public string Service { get; set; } = "";
        public List<string> HardwareIds { get; set; } = new List<string>();
        /// <summary>HID usage of a non-mouse device (0x0D/0x05 = touchpad).</summary>
        public int UsagePage { get; set; }
        public int Usage { get; set; }
        /// <summary>Windows' problem code for the device; 0 = working.</summary>
        public int ProblemCode { get; set; }

        public bool HasTouchpadCollection =>
            (UsagePage == 0x0D && Usage == 0x05) || HardwareIds.Any(i => i.IndexOf("UP:000D_U:0005", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    public sealed class PointerVerdict
    {
        public PointerDeviceInfo Device { get; set; }
        public PointerKind Kind { get; set; }
        /// <summary>"Synaptics", "ELAN", "ALPS"... or "" when the ids do not say.</summary>
        public string Vendor { get; set; } = "";
        /// <summary>"I2C", "PS/2", "USB", "Bluetooth" or "".</summary>
        public string Connection { get; set; } = "";
        /// <summary>Why it was classified this way, in plain words.</summary>
        public string Evidence { get; set; } = "";
        public bool IsTouchpad => Kind == PointerKind.PrecisionTouchpad || Kind == PointerKind.VendorTouchpad || Kind == PointerKind.Ps2Compatible || Kind == PointerKind.ExternalTouchpad;

        public string Describe()
        {
            string what = Kind == PointerKind.PrecisionTouchpad ? "Precision Touchpad" : Kind == PointerKind.VendorTouchpad ? "Touchpad with its own driver"
                : Kind == PointerKind.Ps2Compatible ? "Built-in PS/2 pointing device" : Kind == PointerKind.ExternalTouchpad ? "External touchpad"
                : Kind == PointerKind.ExternalMouse ? "External mouse" : Kind == PointerKind.Virtual ? "Virtual pointer" : "Pointing device";
            string detail = string.Join(", ", new[] { Vendor, Connection }.Where(x => !string.IsNullOrEmpty(x)));
            return what + (detail.Length == 0 ? "" : " (" + detail + ")");
        }
    }

    /// <summary>Classifies pointing devices from their hardware ids, bus and HID usage only. Nothing is guessed from a device's position or count.</summary>
    public static class PointerClassifier
    {
        private static bool Has(string text, params string[] parts) => parts.Any(p => text.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>The device part of the path without collection number: equal for the mouse and touchpad halves of one physical pad.</summary>
        public static string PhysicalKey(string path)
        {
            var parts = (path ?? "").Split('#');
            if (parts.Length < 3) return (path ?? "").ToUpperInvariant();
            string id = Regex.Replace(parts[1], "&Col[0-9A-F]{2}", "", RegexOptions.IgnoreCase);
            // Instance "5&2b8e0b0&0&0000": the last number counts the collections of one device.
            string instance = Regex.Replace(parts[2], "&[0-9A-F]{4}$", "", RegexOptions.IgnoreCase);
            return (id + "#" + instance).ToUpperInvariant();
        }

        public static string VendorOf(PointerDeviceInfo d)
        {
            string ids = d.Path + " " + string.Join(" ", d.HardwareIds), text = d.Name + " " + d.Manufacturer + " " + d.Service;
            if (Has(ids, "VID_06CB", "VID&000006CB", "VEN_06CB", "SYNA", "#SYN", "\\SYN", "*SYN") || Has(text, "Synaptics", "SynTP")) return "Synaptics";
            if (Has(ids, "VID_04F3", "VEN_04F3", "ELAN", "#ETD", "\\ETD", "*ETD") || Has(text, "ELAN", "ETD")) return "ELAN";
            if (Has(ids, "VID_044E", "VEN_044E", "#ALP", "\\ALP", "*ALP") || Has(text, "ALPS", "Apfiltr")) return "ALPS";
            if (Has(ids, "VID_2808", "VEN_2808", "FTCS", "FTE")) return "FocalTech";
            if (Has(ids, "VID_27C6", "VEN_27C6", "GXTP", "GDIX")) return "Goodix";
            if (Has(ids, "VID_05AC", "VID&0001004C")) return "Apple";
            if (Has(ids, "VID_046D", "VID&02046D", "VID&0002046D")) return "Logitech";
            return "";
        }

        public static string ConnectionOf(PointerDeviceInfo d)
        {
            string ids = d.Path + " " + string.Join(" ", d.HardwareIds);
            if (Has(ids, "00001124-0000-1000-8000-00805F9B34FB", "00001812-0000-1000-8000-00805F9B34FB", "BTHENUM", "BTHLEDEVICE")) return "Bluetooth";
            if (Has(ids, "VID_")) return "USB";
            if (Regex.IsMatch(d.Path ?? "", @"^(\\\\\?\\)?ACPI[#\\]", RegexOptions.IgnoreCase) || Has(d.Service, "i8042prt")) return "PS/2";
            // HID devices whose id is an ACPI id (four letters and four digits) sit on the laptop's I2C or SMBus.
            if (Regex.IsMatch(d.Path ?? "", @"HID[#\\](VEN_)?[A-Z]{3,4}[0-9A-F]{4}", RegexOptions.IgnoreCase) || Has(ids, "PNP0C50")) return "I2C";
            return "";
        }

        public static PointerVerdict Classify(PointerDeviceInfo d, bool? isLaptop)
        {
            var v = new PointerVerdict { Device = d, Vendor = VendorOf(d), Connection = ConnectionOf(d) };
            string all = d.Path + " " + d.Name + " " + string.Join(" ", d.HardwareIds);
            void Is(PointerKind kind, string evidence) { v.Kind = kind; v.Evidence = evidence; }

            if (Has(all, "ROOT#RDP", "ROOT\\RDP", "RDP_MOU", "TERMINPUT", "VMBUS", "VMWARE", "VID_0E0F", "VBOX", "VID_80EE", "VID_0627", "ROOT#"))
                Is(PointerKind.Virtual, "remote or virtual machine pointer");
            else if (d.HasTouchpadCollection)
                Is(v.Connection == "Bluetooth" ? PointerKind.ExternalTouchpad : PointerKind.PrecisionTouchpad,
                   "reports the standard HID touchpad collection" + (v.Connection == "USB" ? "; connected by USB, so it may be a detachable or external touchpad" : ""));
            else if (d.Service.Equals("SynTP", StringComparison.OrdinalIgnoreCase) || Has(d.Service, "ETD", "Apfiltr") || Has(d.Name, "touchpad", "touch pad", "trackpad", "clickpad"))
                Is(v.Connection == "Bluetooth" ? PointerKind.ExternalTouchpad : PointerKind.VendorTouchpad, "Windows names it a touchpad, or its touchpad driver is installed");
            else if (v.Connection == "PS/2" && (v.Vendor == "Synaptics" || v.Vendor == "ELAN" || v.Vendor == "ALPS"))
                Is(PointerKind.VendorTouchpad, "built-in device with a " + v.Vendor + " id, working as a mouse");
            else if (v.Connection == "I2C")
                Is(v.Vendor == "Synaptics" || v.Vendor == "ELAN" || v.Vendor == "ALPS" || v.Vendor == "FocalTech" ? PointerKind.VendorTouchpad : PointerKind.Unknown,
                   v.Vendor == "" ? "built-in HID device without a known touchpad id" : "built-in HID device with a " + v.Vendor + " id, working as a mouse");
            else if (v.Connection == "PS/2")
                Is(isLaptop == true ? PointerKind.Ps2Compatible : isLaptop == false ? PointerKind.ExternalMouse : PointerKind.Unknown,
                   isLaptop == true ? "built into the laptop; it identifies itself only as a PS/2 mouse (it may be a pointing stick)" : "PS/2 mouse");
            else if (v.Connection == "USB" || v.Connection == "Bluetooth")
                Is(PointerKind.ExternalMouse, v.Connection + " mouse");
            else Is(PointerKind.Unknown, "Windows gives no id that says what it is");
            return v;
        }

        /// <summary>
        /// Classifies every device; the mouse half of a pad gets the verdict of its touchpad half, so both belong to the
        /// same physical touchpad.
        /// </summary>
        public static List<PointerVerdict> ClassifyAll(IEnumerable<PointerDeviceInfo> devices, bool? isLaptop)
        {
            var list = (devices ?? Enumerable.Empty<PointerDeviceInfo>()).Where(d => d != null).Select(d => Classify(d, isLaptop)).ToList();
            foreach (var pad in list.Where(v => v.Device.HasTouchpadCollection).ToList())
                foreach (var half in list.Where(v => !v.Device.HasTouchpadCollection && v.Kind != PointerKind.Virtual && PhysicalKey(v.Device.Path) == PhysicalKey(pad.Device.Path)))
                { half.Kind = pad.Kind; half.Evidence = "mouse half of the same touchpad"; }
            return list;
        }

        /// <summary>The touchpad to test: a built-in one before an external one, the best described first. Null when there is none.</summary>
        public static PointerVerdict Primary(IEnumerable<PointerVerdict> verdicts) =>
            (verdicts ?? Enumerable.Empty<PointerVerdict>()).Where(v => v.IsTouchpad)
                .OrderBy(v => v.Kind == PointerKind.PrecisionTouchpad ? (v.Connection == "USB" ? 1 : 0) : v.Kind == PointerKind.VendorTouchpad ? 2 : v.Kind == PointerKind.Ps2Compatible ? 3 : 4)
                .ThenBy(v => v.Device.HasTouchpadCollection ? 0 : 1).FirstOrDefault();
    }
}
