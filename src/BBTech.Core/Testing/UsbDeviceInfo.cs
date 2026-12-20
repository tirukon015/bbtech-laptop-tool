using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BBTech.Core.Testing
{
    /// <summary>
    /// What Windows reported about a device plugged into a USB port during the USB test. Every value is as read;
    /// a value Windows did not report stays empty and is never filled in.
    /// </summary>
    public sealed class UsbDeviceInfo
    {
        /// <summary>The port of the test it was counted for (1, 2…); 0 when not counted.</summary>
        public int Port { get; set; }
        public string Name { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        /// <summary>The drive's model, for a storage device.</summary>
        public string Model { get; set; } = "";
        /// <summary>The drive's capacity in bytes, for a storage device; 0 when unknown.</summary>
        public long CapacityBytes { get; set; }
        public string VendorId { get; set; } = "";
        public string ProductId { get; set; } = "";
        /// <summary>The device's own serial number, when it has one (not the id Windows makes up for devices without one).</summary>
        public string Serial { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public DateTime? SeenAt { get; set; }

        private static readonly Regex Ids = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Reads vendor id, product id and serial from a Windows device id such as <c>USB\VID_0781&amp;PID_5581\4C530001230515116284</c>.</summary>
        public static UsbDeviceInfo FromDeviceId(string deviceId, string name = null, string manufacturer = null)
        {
            var info = new UsbDeviceInfo { DeviceId = deviceId ?? "", Name = (name ?? "").Trim(), Manufacturer = Clean(manufacturer) };
            var m = Ids.Match(info.DeviceId);
            if (m.Success) { info.VendorId = m.Groups[1].Value.ToUpperInvariant(); info.ProductId = m.Groups[2].Value.ToUpperInvariant(); }
            string[] parts = info.DeviceId.Split('\\');
            // The third part is the device's serial number, unless Windows generated it ("6&2a1b3c4d&0&2" has '&').
            if (parts.Length == 3 && parts[2].Length >= 4 && parts[2].IndexOf('&') < 0) info.Serial = parts[2];
            return info;
        }

        /// <summary>Windows' placeholder manufacturers say nothing about the device.</summary>
        private static string Clean(string manufacturer)
        {
            string m = (manufacturer ?? "").Trim();
            return m.StartsWith("(", StringComparison.Ordinal) || m.IndexOf("standard", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("compatible usb", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : m;
        }

        /// <summary>True when a disk drive's device id (USBSTOR\…\SERIAL&amp;0) belongs to this USB device.</summary>
        public bool OwnsDisk(string diskPnpDeviceId) =>
            Serial.Length > 0 && (diskPnpDeviceId ?? "").IndexOf("\\" + Serial, StringComparison.OrdinalIgnoreCase) >= 0;

        public string CapacityText => CapacityBytes <= 0 ? "" : (CapacityBytes / 1e9).ToString(CapacityBytes >= 1e10 ? "0" : "0.#", CultureInfo.InvariantCulture) + " GB";

        /// <summary>One line for the result's notes and the details view; only what is known.</summary>
        public string Describe()
        {
            var parts = new List<string>();
            if (Name.Length > 0) parts.Add(Name);
            if (Manufacturer.Length > 0 && Name.IndexOf(Manufacturer, StringComparison.OrdinalIgnoreCase) < 0) parts.Add("by " + Manufacturer);
            if (Model.Length > 0 && !string.Equals(Model, Name, StringComparison.OrdinalIgnoreCase)) parts.Add("model " + Model);
            if (CapacityBytes > 0) parts.Add(CapacityText);
            if (VendorId.Length > 0) parts.Add("VID " + VendorId + " PID " + ProductId);
            if (Serial.Length > 0) parts.Add("serial " + Serial);
            return parts.Count == 0 ? "USB device" : string.Join(", ", parts);
        }

        /// <summary>"usb_port_1=…" lines for the record's Details, one per counted device.</summary>
        public static string Evidence(IEnumerable<UsbDeviceInfo> devices, int portsOnLaptop, int portsWorking) => DetailLines.Build(
            new[] { DetailLines.L("usb_ports_on_laptop=", portsOnLaptop.ToString(CultureInfo.InvariantCulture)), DetailLines.L("usb_ports_confirmed=", portsWorking.ToString(CultureInfo.InvariantCulture)) }
            .Concat((devices ?? Enumerable.Empty<UsbDeviceInfo>()).Where(d => d != null && d.Port > 0).OrderBy(d => d.Port)
                .Select(d => DetailLines.L("usb_port_" + d.Port.ToString(CultureInfo.InvariantCulture) + "=", d.Describe()))).ToArray());
    }
}
