using System;

namespace BBTech.Core.Records
{
    /// <summary>
    /// When the desktop synchronises by itself, and how the result is described. Synchronisation runs at start-up, after
    /// every saved inspection, when the network returns and every <see cref="DefaultInterval"/> (the Hub may set 5–60
    /// minutes). Nobody needs to open a Sync page for ordinary synchronisation.
    /// </summary>
    public static class AutoSync
    {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(15);

        /// <summary>The periodic interval: the Hub's setting, kept between 5 and 60 minutes; 15 when not set or unreadable.</summary>
        public static TimeSpan Interval(long? hubMinutes) =>
            hubMinutes.HasValue && hubMinutes.Value > 0 ? TimeSpan.FromMinutes(Math.Max(5, Math.Min(60, hubMinutes.Value))) : DefaultInterval;

        /// <summary>One line for the status bar, from the last real result only.</summary>
        public static string Describe(bool hubConnected, bool internet, DateTime? lastSyncUtc, int pendingBackup, DateTime nowUtc)
        {
            string last = lastSyncUtc.HasValue ? lastSyncUtc.Value.ToLocalTime().ToString("HH:mm") : null;
            string pending = pendingBackup > 0 ? "; " + pendingBackup + " inspection(s) waiting for backup" : "";
            if (hubConnected) return "Synced " + last + pending;
            string why = internet ? "Hub not reachable" : "Offline";
            return why + ": using the saved configuration" + (last != null ? " (last sync " + last + ")" : "") + pending;
        }
    }
}
