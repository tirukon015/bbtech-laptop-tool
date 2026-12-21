using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;

namespace BBTech.Core.Parsing
{
    /// <summary>
    /// 2.13: the rules that turn what Windows reports about memory and drives into the words staff and ITMS read.
    /// Nothing here guesses: when the laptop does not report a value the answer is empty (shown as "Not reported").
    /// </summary>
    public static class HardwareFacts
    {
        public const string NotReported = "Not reported";

        /// <summary>The text for a value, or "Not reported" when it is empty or the placeholder "Unknown".</summary>
        public static string OrNotReported(string value) =>
            string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), DetectionResult.Unknown, StringComparison.OrdinalIgnoreCase) ? NotReported : value.Trim();

        // ------------------------------------------------------------------ memory

        /// <summary>
        /// The memory generation from the SMBIOS type number (Win32_PhysicalMemory.SMBIOSMemoryType). The older
        /// MemoryType number is used when SMBIOS says nothing useful (0, 1 "Other", 2 "Unknown"). Empty when neither
        /// names a generation: never a default.
        /// </summary>
        public static string MemoryGeneration(int smbiosType, int legacyType = 0)
        {
            string name = SmbiosName(smbiosType);
            if (name.Length > 0) return name;
            if (smbiosType > 2) return "";               // a real SMBIOS type that is not a DDR generation (e.g. FB-DIMM)
            switch (legacyType)                          // CIM MemoryType
            {
                case 20: return "DDR"; case 21: return "DDR2"; case 24: return "DDR3"; case 26: return "DDR4";
                default: return "";
            }
        }

        private static string SmbiosName(int t)
        {
            switch (t)
            {
                case 18: return "DDR"; case 19: return "DDR2"; case 20: return "DDR2";   // 20 = DDR2 FB-DIMM
                case 24: return "DDR3"; case 26: return "DDR4";
                case 27: return "LPDDR"; case 28: return "LPDDR2"; case 29: return "LPDDR3"; case 30: return "LPDDR4";
                case 34: return "DDR5"; case 35: return "LPDDR5";
                default: return "";
            }
        }

        /// <summary>
        /// How many memory slots the laptop has, from Win32_PhysicalMemoryArray (Use, MemoryDevices). Only arrays of
        /// system memory count (Use 3; 0 when the firmware leaves it out). Null when nothing was reported or when the
        /// number is smaller than the modules that are fitted: a number that cannot be right is not shown.
        /// </summary>
        public static int? TotalMemorySlots(IEnumerable<KeyValuePair<int, int>> arraysUseAndDevices, int populated)
        {
            var all = (arraysUseAndDevices ?? Enumerable.Empty<KeyValuePair<int, int>>()).Where(a => a.Value > 0).ToList();
            var system = all.Where(a => a.Key == 3).ToList();
            if (system.Count == 0) system = all.Where(a => a.Key == 0).ToList();
            int total = system.Sum(a => a.Value);
            return total > 0 && total >= populated ? total : (int?)null;
        }

        /// <summary>The generation all modules share ("DDR4"), "Mixed" when they differ, empty when none reports one.</summary>
        public static string MemoryGenerationOf(MemoryDetails m)
        {
            var types = (m?.Modules ?? new List<MemoryModule>()).Select(x => (x.Type ?? "").Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return types.Count == 0 ? "" : types.Count == 1 ? types[0] : "Mixed";
        }

        /// <summary>The speed the modules run at when they all report the same one (MHz as Windows names it); 0 otherwise.</summary>
        public static int OperatingSpeedOf(MemoryDetails m)
        {
            var speeds = (m?.Modules ?? new List<MemoryModule>()).Select(x => x.SpeedMhz).Where(s => s > 0).Distinct().ToList();
            return speeds.Count == 1 ? speeds[0] : 0;
        }

        /// <summary>"16 GB + 8 GB" from the fitted modules; empty when no module was listed.</summary>
        public static string ModulesLabel(MemoryDetails m) =>
            string.Join(" + ", (m?.Modules ?? new List<MemoryModule>()).Where(x => x.CapacityBytes > 0).Select(x => CapacityFormatter.FormatRamFromModules(x.CapacityBytes)));

        /// <summary>"2 of 2", "1 of 2", or "2 (total not reported)"; "Not reported" when no module was listed.</summary>
        public static string SlotsLabel(MemoryDetails m)
        {
            int used = m?.PopulatedSlots ?? 0;
            if (used <= 0) return NotReported;
            return m.TotalSlots.HasValue ? used + " of " + m.TotalSlots.Value : used + " (total not reported)";
        }

        /// <summary>
        /// One module's speed in words. The speed it runs at and the speed it is rated for are different facts: both
        /// are named when they differ, e.g. "2667 MHz (rated 3200 MHz)".
        /// </summary>
        public static string SpeedLabel(MemoryModule x)
        {
            if (x == null) return NotReported;
            int configured = x.ConfiguredMts, rated = x.RatedMts;
            if (configured > 0 && rated > 0 && configured != rated) return configured + " MHz (rated " + rated + " MHz)";
            int one = configured > 0 ? configured : rated > 0 ? rated : x.SpeedMhz;
            if (one <= 0) return NotReported;
            return one + " MHz" + (configured > 0 ? "" : rated > 0 ? " (rated; configured speed not reported)" : "");
        }

        // ------------------------------------------------------------------ storage

        /// <summary>
        /// The drive's interface. <paramref name="bus"/> is what the Windows storage service names (NVMe, SATA, RAID...),
        /// <paramref name="pnpDeviceId"/> and <paramref name="interfaceType"/> are from Win32_DiskDrive. A drive behind a
        /// RAID or SCSI controller is NVMe only when its device id or model says so. "IDE" from Win32_DiskDrive is how
        /// Windows names both SATA and old parallel ATA there, so it becomes "ATA", not "SATA". Empty when unknown.
        /// </summary>
        public static string StorageInterface(string bus, string pnpDeviceId = null, string interfaceType = null, string model = null)
        {
            string b = (bus ?? "").Trim(), pnp = pnpDeviceId ?? "", it = (interfaceType ?? "").Trim(), mdl = model ?? "";
            bool Has(string s, string what) => s.IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0;
            if (Same(b, "NVMe")) return "NVMe";
            if (Same(b, "USB") || Same(it, "USB") || pnp.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase)) return "USB";
            bool behindController = b.Length == 0 || Same(b, "RAID") || Same(b, "SCSI") || Same(b, "IDE");
            if (behindController && (Has(pnp, "NVME") || Has(mdl, "NVMe"))) return "NVMe";
            if (Same(b, "SATA")) return "SATA";
            if (Same(b, "IDE") || Same(b, "ATA") || Same(b, "ATAPI")) return "ATA";
            if (b.Length > 0) return b;
            if (Same(it, "IDE")) return "ATA";
            return it;
        }

        /// <summary>
        /// What kind of drive it is, from its type (SSD, HDD) and its interface: "NVMe SSD", "SATA SSD", "SATA HDD",
        /// "SSD", "HDD", "USB drive". An SSD is called NVMe only when its interface is NVMe. Empty when the type is unknown.
        /// </summary>
        public static string StorageKind(string mediaType, string storageInterface, bool external = false)
        {
            string m = (mediaType ?? "").Trim().ToUpperInvariant(), i = (storageInterface ?? "").Trim();
            if (external || Same(i, "USB")) return m.Length > 0 ? "USB " + m : "USB drive";
            if (m != "SSD" && m != "HDD") return Same(i, "NVMe") ? "NVMe SSD" : "";   // NVMe is solid state by definition
            if (Same(i, "NVMe")) return m == "SSD" ? "NVMe SSD" : m;
            if (Same(i, "SATA")) return "SATA " + m;
            return m;
        }

        private static readonly string[][] Makers =
        {
            new[] { "SAMSUNG", "Samsung" }, new[] { "MZ", "Samsung" }, new[] { "WDC", "Western Digital" }, new[] { "WD ", "Western Digital" }, new[] { "WD_", "Western Digital" },
            new[] { "WESTERN DIGITAL", "Western Digital" }, new[] { "KINGSTON", "Kingston" }, new[] { "MICRON", "Micron" }, new[] { "MTFD", "Micron" }, new[] { "CRUCIAL", "Crucial" }, new[] { "CT", "Crucial" },
            new[] { "SK HYNIX", "SK hynix" }, new[] { "SKHYNIX", "SK hynix" }, new[] { "HYNIX", "SK hynix" }, new[] { "HFS", "SK hynix" }, new[] { "HFM", "SK hynix" },
            new[] { "TOSHIBA", "Toshiba" }, new[] { "KIOXIA", "KIOXIA" }, new[] { "KBG", "KIOXIA" }, new[] { "KXG", "KIOXIA" }, new[] { "INTEL", "Intel" }, new[] { "SSDPE", "Intel" }, new[] { "SSDSC", "Intel" },
            new[] { "SEAGATE", "Seagate" }, new[] { "ST", "Seagate" }, new[] { "SANDISK", "SanDisk" }, new[] { "LITEON", "Lite-On" }, new[] { "LITE-ON", "Lite-On" }, new[] { "ADATA", "ADATA" },
            new[] { "LEXAR", "Lexar" }, new[] { "HGST", "HGST" }, new[] { "HITACHI", "Hitachi" }, new[] { "TRANSCEND", "Transcend" }, new[] { "PNY", "PNY" }, new[] { "CORSAIR", "Corsair" },
            new[] { "UMIS", "Union Memory" }, new[] { "BIWIN", "BIWIN" }, new[] { "NETAC", "Netac" }, new[] { "SOLIDIGM", "Solidigm" }, new[] { "LENOVO", "Lenovo" }, new[] { "APPLE", "Apple" },
        };

        /// <summary>
        /// The drive's maker: what Windows reports, when it is a real name; otherwise the maker a well-known model name
        /// starts with (e.g. "SAMSUNG MZVL2512" is Samsung, "ST1000LM035" is Seagate). Empty when neither is known.
        /// Short prefixes (ST, CT, MZ) count only when a digit or the usual letter follows.
        /// </summary>
        public static string StorageManufacturer(string reported, string model)
        {
            string r = (reported ?? "").Trim();
            if (r.Length > 0 && !r.StartsWith("(") && !Same(r, "Unknown") && !Same(r, "NVMe") && !Same(r, "ATA") && !Same(r, "Msft")) return r;
            string m = (model ?? "").Trim().ToUpperInvariant();
            foreach (var pair in Makers)
            {
                string p = pair[0];
                if (!m.StartsWith(p, StringComparison.Ordinal)) continue;
                if (p.Length <= 2 && !(m.Length > p.Length && char.IsDigit(m[p.Length]) || p == "MZ" && m.Length > 2 && char.IsLetter(m[2]))) continue;
                return pair[1];
            }
            return "";
        }

        /// <summary>How many drives are inside the laptop (external USB drives are not counted).</summary>
        public static int InternalDriveCount(IEnumerable<StorageDevice> drives) => (drives ?? Enumerable.Empty<StorageDevice>()).Count(d => d != null && !d.IsExternal);

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
