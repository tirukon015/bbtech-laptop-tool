using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;

namespace BBTech.Core.Models
{
    public sealed class OverviewRow
    {
        public string Label { get; internal set; }
        public string Value { get; internal set; }
        /// <summary>False when the laptop did not report this value; <see cref="Value"/> then says "Not available".</summary>
        public bool Available { get; internal set; }
    }

    public sealed class OverviewGroup
    {
        public string Title { get; internal set; }
        public List<OverviewRow> Rows { get; } = new List<OverviewRow>();

        internal OverviewGroup Row(string label, string value)
        {
            bool known = HardwareOverview.Known(value);
            Rows.Add(new OverviewRow { Label = label, Value = known ? value.Trim() : HardwareOverview.NotAvailable, Available = known });
            return this;
        }

        internal OverviewGroup RowIfKnown(string label, string value) => HardwareOverview.Known(value) ? Row(label, value) : this;
    }

    /// <summary>
    /// The specification shown on every work screen, built only from what detection read. A value the laptop did not
    /// report is "Not available": nothing is estimated, assumed or shown twice.
    /// </summary>
    public sealed class HardwareOverview
    {
        public const string NotAvailable = "Not available";

        public List<OverviewGroup> Groups { get; } = new List<OverviewGroup>();
        /// <summary>Product name, e.g. "Lenovo ThinkPad T14 Gen 2".</summary>
        public string Title { get; private set; }
        public string Serial { get; private set; }
        /// <summary>One line for the collapsed panel: serial, processor, memory, storage (known values only).</summary>
        public string Summary { get; private set; }

        private static readonly string[] NoValue = { "", "-", "—", DetectionResult.Unknown, "UNKNOWN", "Unavailable", "Not detected", "None", NotAvailable };

        internal static bool Known(string v) => v != null && !NoValue.Contains(v.Trim(), StringComparer.OrdinalIgnoreCase) && !BrandCatalog.IsPlaceholder(v);

        private static string Join(string separator, params string[] parts) => string.Join(separator, parts.Where(Known));
        private static string Num(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        private static string Positive(long v, string unit) => v > 0 ? v.ToString("N0", CultureInfo.InvariantCulture) + unit : null;
        private static string YesNo(bool? v, string yes, string no) => v == null ? null : v.Value ? yes : no;

        /// <summary>A firmware date ("20230517000000.000000+000" or "2023-05-17") as "17 May 2023"; null when it is not a date.</summary>
        public static string FirmwareDate(string raw)
        {
            string t = (raw ?? "").Trim();
            if (t.Length >= 8 && t.Take(8).All(char.IsDigit) &&
                DateTime.TryParseExact(t.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ||
                DateTime.TryParseExact(t.Length >= 10 ? t.Substring(0, 10) : t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
            return null;
        }

        public static HardwareOverview Build(DetectionResult r)
        {
            r = r ?? new DetectionResult();
            var o = new HardwareOverview();
            var s = r.System ?? new SystemDetails();
            var cpu = r.CpuDetails ?? new CpuDetails();
            var firmware = r.Firmware ?? new FirmwareDetails();
            var parts = r.Peripherals ?? new PeripheralDetails();
            OverviewGroup Group(string title) { var g = new OverviewGroup { Title = title }; o.Groups.Add(g); return g; }

            string maker = Known(r.Brand) ? r.Brand : s.RawManufacturer;
            string product = Join(" ", r.Model, r.ModelNumber);
            if (Known(r.Model) && Known(r.ModelNumber) && r.Model.IndexOf(r.ModelNumber, StringComparison.OrdinalIgnoreCase) >= 0) product = r.Model;
            if (!Known(product)) product = s.RawModel;
            o.Serial = Known(s.SerialNumber) ? s.SerialNumber.Trim() : null;
            o.Title = Known(product) && Known(maker) && !product.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? maker + " " + product : Known(product) ? product : Known(maker) ? maker : "Laptop not identified";

            var system = Group("System").Row("Manufacturer", maker).Row("Product", product);
            // The firmware's own model code is shown only when it adds something to the product name.
            if (!Known(s.RawModel) || (product ?? "").IndexOf(s.RawModel.Trim(), StringComparison.OrdinalIgnoreCase) < 0) system.Row("System model", s.RawModel);
            system.Row("Serial number", s.SerialNumber).RowIfKnown("Asset tag", s.FirmwareAssetTag);

            Group("Processor").Row("Processor", Known(cpu.FullName) ? cpu.FullName : r.Cpu).Row("Generation", r.Generation)
                .Row("Cores / threads", cpu.Cores > 0 ? cpu.Cores + (cpu.LogicalProcessors > 0 ? " / " + cpu.LogicalProcessors : "") : null)
                .Row("Maximum clock", cpu.MaxClockMhz > 0 ? Num(cpu.MaxClockMhz / 1000.0, "0.0#") + " GHz" : null);

            var modules = (r.Memory?.Modules ?? new List<MemoryModule>()).Where(m => m != null && m.CapacityBytes > 0).ToList();
            string Speed(MemoryModule m) => m.ConfiguredMts > 0 && m.RatedMts > 0 && m.ConfiguredMts != m.RatedMts ? m.ConfiguredMts + " MT/s (rated " + m.RatedMts + ")"
                : m.ConfiguredMts > 0 ? m.ConfiguredMts + " MT/s" : m.SpeedMhz > 0 ? m.SpeedMhz + " MT/s" : m.RatedMts > 0 ? m.RatedMts + " MT/s" : null;
            var memory = Group("Memory").Row("Installed", r.Ram).Row("Type", string.Join(", ", modules.Select(m => m.Type).Where(Known).Distinct()))
                .Row("Speed", string.Join(", ", modules.Select(Speed).Where(Known).Distinct()));
            if (modules.Count > 0) memory.Row("Slots used", BBTech.Core.Parsing.HardwareFacts.SlotsLabel(r.Memory));
            if (modules.Count == 0) memory.Row("Modules", null);
            for (int i = 0; i < modules.Count; i++)
                memory.Row(modules.Count == 1 ? "Module" : "Module " + (i + 1), Join(" · ", CapacityFormatter.FormatRamFromModules(modules[i].CapacityBytes), modules[i].Manufacturer, modules[i].PartNumber, modules[i].Slot));

            var storage = Group("Storage");
            var drives = StorageOrdering.ForDisplay(r.StorageDevices ?? new List<StorageDevice>());
            if (drives.Count == 0) storage.Row("Drive", r.Storage).Row("Health", null);
            int number = 0;
            foreach (var d in drives)
            {
                string name = d.IsExternal ? "External drive" : drives.Count(x => !x.IsExternal) == 1 ? "Drive" : "Drive " + ++number;
                storage.Row(name, Join(" · ", d.DisplayValue, d.InterfaceOrBus, d.Model));
                if (d.IsExternal) continue;
                var status = SsdHealthStatusText.Parse(d.HealthAssessment);
                string health = status == SsdHealthStatus.Unknown ? null : SsdHealthStatusText.Normalize(d.HealthAssessment);
                storage.Row(name + " health", Join(" · ", d.HealthPercent.HasValue ? d.HealthPercent + "%" : null, health, d.PowerOnHours > 0 ? Positive(d.PowerOnHours.Value, " h in use") : null));
            }

            var b = r.Battery ?? new BatteryDetails();
            Group("Battery").Row("Health", b.HealthPercent.HasValue ? Num(b.HealthPercent.Value, "0.#") + "%" : null)
                .Row("Capacity", b.FullChargeCapacityMWh > 0 && b.DesignCapacityMWh > 0
                    ? Positive(b.FullChargeCapacityMWh.Value, "") + " of " + Positive(b.DesignCapacityMWh.Value, " mWh") : Positive(b.FullChargeCapacityMWh ?? 0, " mWh"))
                .Row("Charge cycles", b.CycleCount?.ToString(CultureInfo.InvariantCulture)).Row("Charge now", b.ChargePercent.HasValue ? Num(b.ChargePercent.Value, "0") + "%" : null);

            var graphics = Group("Graphics and display");
            var gpus = (r.Gpus ?? new List<GpuDetails>()).Where(g => g != null && Known(g.Name)).ToList();
            if (gpus.Count == 0) graphics.Row("Graphics", null);
            for (int i = 0; i < gpus.Count; i++) graphics.Row(gpus.Count == 1 ? "Graphics" : "Graphics " + (i + 1), Join(" · ", gpus[i].Name, gpus[i].DedicatedVramLabel));
            graphics.Row("Resolution", r.Display?.Resolution).Row("Refresh rate", r.Display?.RefreshRateHz > 0 ? r.Display.RefreshRateHz + " Hz" : null);

            Group("Windows and firmware").Row("Operating system", s.OperatingSystem)
                .Row("Windows version", Known(s.WindowsVersion) && Known(s.WindowsBuild) ? s.WindowsVersion + " (build " + s.WindowsBuild + ")" : Known(s.WindowsVersion) ? s.WindowsVersion : Known(s.WindowsBuild) ? "Build " + s.WindowsBuild : null)
                .Row("BIOS version", Known(s.BiosVersion) ? s.BiosVersion : firmware.BiosVersion).Row("BIOS date", FirmwareDate(Known(s.BiosReleaseDate) ? s.BiosReleaseDate : firmware.BiosReleaseDate))
                .Row("Secure Boot", YesNo(parts.SecureBootEnabled ?? firmware.SecureBoot, "On", "Off"))
                .Row("TPM", parts.TpmPresent == false ? "Not present" : Known(parts.TpmVersion) ? "Version " + parts.TpmVersion.Split(',')[0].Trim() : Known(firmware.TpmVersion) ? "Version " + firmware.TpmVersion.Split(',')[0].Trim() : YesNo(parts.TpmPresent, "Present", "Not present"));

            Group("Network").Row("Wi-Fi", parts.WifiAdapter).Row("Bluetooth", parts.BluetoothAdapter).Row("Ethernet", parts.EthernetAdapter);

            o.Summary = Join("  ·  ", o.Serial == null ? null : "S/N " + o.Serial, r.Cpu, r.Ram, r.Storage);
            return o;
        }

        /// <summary>The whole specification as plain text, for the clipboard.</summary>
        public string ToText()
        {
            var sb = new StringBuilder(Title).Append("\r\n");
            foreach (var g in Groups)
            {
                sb.Append("\r\n").Append(g.Title).Append("\r\n");
                foreach (var row in g.Rows) sb.Append("  ").Append(row.Label).Append(": ").Append(row.Value).Append("\r\n");
            }
            return sb.ToString();
        }
    }
}
