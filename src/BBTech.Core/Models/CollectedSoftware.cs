using System;
using System.Collections.Generic;
using System.Linq;

namespace BBTech.Core.Models
{
    /// <summary>One installed program: name, version and publisher only (no paths, users, dates or keys).</summary>
    public sealed class InstalledProgram
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        /// <summary>Windows marks it as part of the system, or as an update of another program.</summary>
        public bool Hidden { get; set; }
    }

    public static class CollectedSoftware
    {
        /// <summary>Protects the snapshot size; far above what a prepared laptop has installed.</summary>
        public const int MaxPrograms = 500;

        /// <summary>The visible programs once each, sorted by name.</summary>
        public static List<InstalledProgram> Normalize(IEnumerable<InstalledProgram> raw) =>
            (raw ?? Enumerable.Empty<InstalledProgram>())
                .Where(p => p != null && !p.Hidden && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => new InstalledProgram { Name = p.Name.Trim(), Version = (p.Version ?? "").Trim(), Publisher = (p.Publisher ?? "").Trim() })
                .GroupBy(p => p.Name.ToUpperInvariant() + "|" + p.Version)
                .Select(g => g.OrderByDescending(p => p.Publisher.Length).First())
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Version, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Decodes Windows Security Center's productState: bits 12-15 tell whether protection is on (1), off (0),
        /// snoozed (2) or expired (3); bit 4 tells that the definitions are out of date. Null when the code is unknown.
        /// </summary>
        public static string AntivirusState(long? productState)
        {
            if (productState == null || productState <= 0) return null;
            switch ((productState.Value >> 12) & 0xF)
            {
                case 0: return "off";
                case 1: return "on";
                case 2: return "snoozed";
                case 3: return "expired";
                default: return null;
            }
        }

        public static bool? AntivirusUpToDate(long? productState) =>
            productState == null || productState <= 0 ? (bool?)null : (productState.Value & 0x10) == 0;
    }
}
