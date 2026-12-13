using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using BBTech.Core.Export;
using BBTech.Core.Storage;

namespace BBTech.Core.Models
{
    /// <summary>How a value was obtained (ITMS/admins can tell machine data from human judgement).</summary>
    public static class DataConfidence
    {
        public const string Detected = "DETECTED";   // read from the hardware/firmware/OS
        public const string Measured = "MEASURED";   // a live measurement (temperature, wear, capacity now)
        public const string Calculated = "CALCULATED"; // computed from other measured values (formula recorded)
        public const string Verified = "VERIFIED";   // checked against a second source
        public const string Manual = "MANUAL";       // a person looked and decided
        public const string Unknown = "UNKNOWN";
    }

    /// <summary>Why a value is missing (stored next to UNKNOWN so the gap is explained, not hidden).</summary>
    public static class UnknownReason
    {
        public const string AdminRequired = "ADMIN_REQUIRED";
        public const string NotExposed = "NOT_EXPOSED_BY_HARDWARE";
        public const string NotPresent = "NOT_PRESENT";
        public const string ReadFailed = "READ_FAILED";
        /// <summary>The source (Windows / WMI / firmware) returned no value for this field.</summary>
        public const string NotReported = "NOT_REPORTED (the source returned no value)";
        public const string NotConnected = "NOT_CONNECTED (adapter not connected when captured)";
        /// <summary>This Windows version or driver does not offer the source at all.</summary>
        public const string Unsupported = "UNSUPPORTED (Windows does not offer this source here)";
        public const string NoUniqueId = "NO_UNIQUE_ID (Windows reports no serial or unique id for this part)";
    }

    /// <summary>
    /// The state of one collected value or of a whole category, for the Hub. Derived from the existing reason, so
    /// snapshots stored before 2.3 get a state too. A value that is missing is never a hardware failure.
    /// </summary>
    public static class CollectionStatus
    {
        public const string Collected = "COLLECTED";
        /// <summary>There is nothing to read here (not fitted, not connected, panel off).</summary>
        public const string NotAvailable = "NOT_AVAILABLE";
        /// <summary>The part exists, but the hardware or firmware does not report this value.</summary>
        public const string NotExposed = "NOT_EXPOSED";
        /// <summary>This Windows version or driver has no source for the value.</summary>
        public const string Unsupported = "UNSUPPORTED";
        public const string PermissionDenied = "PERMISSION_DENIED";
        public const string CollectionError = "COLLECTION_ERROR";
        /// <summary>The value is real but was measured earlier than this snapshot.</summary>
        public const string Stale = "STALE";

        public static string From(string value, string reason)
        {
            if (!string.IsNullOrEmpty(value) && value != InventoryItem.UnknownValue) return Collected;
            if (string.IsNullOrEmpty(reason)) return NotAvailable;
            bool Is(string prefix) => reason.StartsWith(prefix, StringComparison.Ordinal);
            if (Is(UnknownReason.AdminRequired)) return PermissionDenied;
            if (Is(UnknownReason.ReadFailed)) return CollectionError;
            if (Is("UNSUPPORTED")) return Unsupported;
            if (Is(UnknownReason.NotExposed) || Is("NOT_REPORTED") || Is("NO_UNIQUE_ID") || Is("FIRMWARE_PLACEHOLDER") || Is("SUBSCRIPTION_LICENSING")) return NotExposed;
            return NotAvailable; // NOT_PRESENT, NOT_CONNECTED, INTERNAL_PANEL_NOT_ACTIVE, or a reason this version does not know
        }

        /// <summary>True when nothing can be concluded about the parts of a category in this state.</summary>
        public static bool PreventsComparison(string status) => status == CollectionError || status == PermissionDenied || status == Unsupported;
    }

    /// <summary>Whether one category could be read at all (so "no battery found" and "battery unreadable" stay different).</summary>
    [DataContract]
    public sealed class CategoryCollection
    {
        [DataMember] public string Category { get; set; }
        [DataMember] public string Status { get; set; }
        /// <summary>Short technical reason (no personal data).</summary>
        [DataMember] public string Detail { get; set; }
    }

    [DataContract]
    public sealed class InventoryValue
    {
        [DataMember] public string Key { get; set; }
        [DataMember] public string Value { get; set; }
        /// <summary>percent, hours, mWh, MHz, MT/s, bytes, °C... (null for text values).</summary>
        [DataMember] public string Unit { get; set; }
        /// <summary>Source of THIS value when it differs from the item's source (e.g. a calculated value).</summary>
        [DataMember] public string Source { get; set; }
        /// <summary>Confidence of THIS value when it differs from the item's (e.g. CALCULATED).</summary>
        [DataMember] public string Confidence { get; set; }
        /// <summary>For CALCULATED values: the formula, e.g. "100 - percentage_used".</summary>
        [DataMember] public string Calculation { get; set; }
        /// <summary>For UNKNOWN values: why (ADMIN_REQUIRED, NOT_EXPOSED_BY_HARDWARE, NOT_PRESENT, READ_FAILED).</summary>
        [DataMember] public string Reason { get; set; }

        private string _status;
        /// <summary>One of <see cref="CollectionStatus"/> (since 2.3; derived from the value and reason unless set, e.g. STALE).</summary>
        [DataMember] public string Status { get => _status ?? CollectionStatus.From(Value, Reason); set => _status = value; }
    }

    /// <summary>Units of known technical keys (one place, so every snapshot and ITMS use the same units).</summary>
    public static class InventoryUnits
    {
        public static string For(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            string k = key.ToLowerInvariant();
            if (k.StartsWith("raw.")) k = k.Substring(4);                 // raw drive values use the same units
            if (k.StartsWith("data_units_")) return "NVMe data unit (1 = 512,000 bytes)";
            if (k.StartsWith("total_lbas_")) return "LBA (512 bytes)";
            if (k.EndsWith("_bytes") || k.EndsWith("_bytes_reported")) return "bytes";
            if (k.EndsWith("_mwh")) return "mWh";
            if (k.EndsWith("_mhz")) return "MHz";
            if (k.EndsWith("_mts")) return "MT/s";
            if (k.EndsWith("_mv")) return "mV";
            if (k.EndsWith("_kb")) return "KB";
            if (k.EndsWith("_gb")) return "GB";
            if (k.EndsWith("_temperature_k") || k.EndsWith("temperature_k")) return "K";
            if (k.EndsWith("_c") || k == "temperature") return "°C";
            if (k.EndsWith("_hz")) return "Hz";
            if (k.EndsWith("_bps")) return "bit/s";
            if (k.EndsWith("_inches")) return "inch";
            if (k.EndsWith("_minutes")) return "minutes";
            if (k.EndsWith("_hours") || k == "power_on_hours") return "hours";
            if (k.Contains("percent") || k == "percentage_used") return "percent";
            if (k.EndsWith("_count") || k.EndsWith("_cycles") || k == "power_cycles" || k == "unsafe_shutdowns" || k.EndsWith("_errors") ||
                k.EndsWith("_entries") || k.EndsWith("_commands") || k == "physical_cores" || k == "logical_processors" || k.EndsWith("_slots")) return "count";
            return null;
        }
    }

    /// <summary>One component or fact group (a RAM module, a drive, the BIOS, Windows...), with where it came from.</summary>
    [DataContract]
    public sealed class InventoryItem
    {
        /// <summary>identity, bios, chassis, baseboard, cpu, memory, ram_module, storage, battery, gpu, display, network, audio, camera, bluetooth, tpm, firmware, windows, office, driver,
        /// and for the hardware snapshot only: partition, volume, keyboard, pointing_device, antivirus, software</summary>
        [DataMember] public string Category { get; set; }
        [DataMember] public string Name { get; set; }
        /// <summary>
        /// The value that identifies THIS physical part (a serial number, a MAC...). Used to notice that a
        /// part was replaced. Empty when the hardware exposes nothing unique.
        /// </summary>
        [DataMember] public string IdentityKey { get; set; }
        /// <summary>WMI, SMBIOS, NVMe Health Log, SMART, Windows API, Registry, Battery report, Manual Inspection...</summary>
        [DataMember] public string Source { get; set; }
        [DataMember] public string Confidence { get; set; }
        [DataMember] public List<InventoryValue> Values { get; set; } = new List<InventoryValue>();

        public const string UnknownValue = "UNKNOWN";

        /// <summary>Adds a measured/technical value. Missing or empty is stored as UNKNOWN (never invented); "0" stays "0".</summary>
        public InventoryItem Set(string key, object value)
        {
            string v = value == null ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
            bool unknown = string.IsNullOrEmpty(v);
            Values.Add(new InventoryValue { Key = key, Value = unknown ? UnknownValue : v, Unit = unknown ? null : InventoryUnits.For(key), Reason = unknown ? UnknownReason.NotReported : null });
            return this;
        }

        /// <summary>A value calculated from other values; the formula is stored with it.</summary>
        public InventoryItem SetCalculated(string key, object value, string calculation, string unit = null)
        {
            Set(key, value);
            var last = Values[Values.Count - 1];
            if (last.Value != UnknownValue) { last.Confidence = DataConfidence.Calculated; last.Source = "calculated"; last.Calculation = calculation; last.Unit = unit ?? last.Unit; }
            return this;
        }

        /// <summary>A value with its own source/confidence (e.g. measured by a different engine than the item's identity).</summary>
        public InventoryItem SetFrom(string key, object value, string source, string confidence)
        {
            Set(key, value);
            var last = Values[Values.Count - 1];
            if (last.Value != UnknownValue) { last.Source = source; last.Confidence = confidence; }
            return this;
        }

        /// <summary>An explicitly unknown value with the reason (never a guessed value).</summary>
        public InventoryItem SetUnknown(string key, string reason)
        {
            Values.Add(new InventoryValue { Key = key, Value = UnknownValue, Reason = reason });
            return this;
        }

        /// <summary>Adds an identifying text (serial, asset tag, part number). Firmware placeholders ("To be filled by O.E.M.", "Default string") become UNKNOWN.</summary>
        public InventoryItem SetId(string key, string value)
        {
            string v = value?.Trim();
            bool unknown = string.IsNullOrEmpty(v) || Parsing.BrandCatalog.IsPlaceholder(v);
            Values.Add(new InventoryValue { Key = key, Value = unknown ? UnknownValue : v, Reason = unknown ? (string.IsNullOrEmpty(v) ? UnknownReason.NotReported : "FIRMWARE_PLACEHOLDER (\"" + v + "\" is not a real value)") : null });
            return this;
        }

        /// <summary>Marks known values of these keys as measured earlier than the snapshot (they stay real, just not fresh).</summary>
        public InventoryItem MarkStale(params string[] keys)
        {
            foreach (var v in Values.Where(x => x.Value != UnknownValue && keys.Contains(x.Key))) v.Status = CollectionStatus.Stale;
            return this;
        }

        public string Get(string key) => Values.FirstOrDefault(x => x.Key == key)?.Value;

        /// <summary>Gives UNKNOWN values of these keys a more specific reason (no effect on known values or a null reason).</summary>
        public InventoryItem Reason(string reason, params string[] keys)
        {
            if (reason == null) return this;
            foreach (var v in Values.Where(x => x.Value == UnknownValue && keys.Contains(x.Key))) v.Reason = reason;
            return this;
        }
    }

    /// <summary>One changed part between two snapshots (stored as the details of a DEVICE_HARDWARE_CHANGED event).</summary>
    [DataContract]
    public sealed class HardwareChange
    {
        [DataMember] public string Component { get; set; }
        /// <summary>replaced, added, removed</summary>
        [DataMember] public string Change { get; set; }
        [DataMember] public string Old { get; set; }
        [DataMember] public string New { get; set; }
        /// <summary>Why (the repair note recorded between the two snapshots), or "detected automatically".</summary>
        [DataMember] public string Reason { get; set; }

        public string Describe() =>
            Change == "replaced" ? Component + " replaced: " + Old + " → " + New
          : Change == "removed" ? Component + " removed: " + Old : Component + " added: " + New;
    }

    /// <summary>
    /// The technical identity + hardware inventory + measured health of one laptop at one moment.
    /// Stored as a history record (never overwritten), sent to the BBTech server and to ITMS.
    /// Only technical, traceability-relevant data: no user files, passwords, keys or browsing data.
    /// </summary>
    [DataContract]
    public sealed class TechnicalInventory
    {
        [DataMember] public DateTime CapturedAt { get; set; }
        [DataMember] public string ToolVersion { get; set; }
        [DataMember] public string DeviceId { get; set; }
        /// <summary>Lifecycle moment of the snapshot: HARDWARE_HANDOVER, SOFTWARE_HANDOVER, QC_START, QC_DECISION, FINAL_CHECK, PERIODIC, CHANGE.</summary>
        [DataMember] public string Stage { get; set; }
        [DataMember] public List<InventoryItem> Items { get; set; } = new List<InventoryItem>();
        /// <summary>How each category was collected (since 2.3; null in older snapshots).</summary>
        [DataMember(EmitDefaultValue = false)] public List<CategoryCollection> Collection { get; set; }

        /// <summary>Records how a category was collected. A failure is never overwritten by a later success.</summary>
        public void SetCollection(string category, string status, string detail = null)
        {
            if (Collection == null) Collection = new List<CategoryCollection>();
            var c = Collection.FirstOrDefault(x => x.Category == category);
            if (c == null) Collection.Add(new CategoryCollection { Category = category, Status = status, Detail = detail });
            else if (c.Status == CollectionStatus.Collected) { c.Status = status; c.Detail = detail; }
        }

        public string CollectionOf(string category) => Collection?.FirstOrDefault(x => x.Category == category)?.Status;

        /// <summary>
        /// Categories added in 2.3 for the hardware snapshot only. They are left out of the local journal, sealed
        /// inspections and ITMS, whose formats and sizes stay as they were.
        /// </summary>
        public static readonly string[] SnapshotOnlyCategories = { "partition", "volume", "keyboard", "pointing_device", "antivirus", "software" };

        /// <summary>A copy without the snapshot-only categories (the same item objects, not changed).</summary>
        public TechnicalInventory Compact() => new TechnicalInventory
        {
            CapturedAt = CapturedAt, ToolVersion = ToolVersion, DeviceId = DeviceId, Stage = Stage,
            Items = Items.Where(i => !SnapshotOnlyCategories.Contains(i.Category)).ToList(),
            Collection = Collection?.Where(c => !SnapshotOnlyCategories.Contains(c.Category)).ToList(),
        };

        public InventoryItem Add(string category, string name, string source, string confidence = DataConfidence.Detected, string identityKey = null)
        {
            var item = new InventoryItem
            {
                Category = category, Name = string.IsNullOrWhiteSpace(name) ? InventoryItem.UnknownValue : name.Trim(), Source = source, Confidence = confidence,
                IdentityKey = string.IsNullOrWhiteSpace(identityKey) || Parsing.BrandCatalog.IsPlaceholder(identityKey) ? "" : identityKey.Trim(),
            };
            Items.Add(item);
            return item;
        }

        public IEnumerable<InventoryItem> Of(string category) => Items.Where(i => i.Category == category);

        /// <summary>Categories whose parts can be swapped; their identity keys make up the hardware signature.</summary>
        public static readonly string[] ReplaceableCategories = { "baseboard", "cpu", "ram_module", "storage", "battery", "gpu", "network", "display" };

        /// <summary>
        /// Stable signature of the installed parts (serials / identities only, no volatile measurements such as
        /// temperature or charge). Two snapshots with the same signature have the same hardware.
        /// </summary>
        public string HardwareSignature()
        {
            // The display is left out: whether the built-in panel is visible depends on the lid/dock, not on the
            // hardware. Panel replacements are still detected by StructuredChanges (known panel → different panel).
            var parts = Items.Where(i => ReplaceableCategories.Contains(i.Category) && i.Category != "display")
                             .Select(i => i.Category + "=" + (string.IsNullOrEmpty(i.IdentityKey) ? i.Name : i.IdentityKey))
                             .OrderBy(x => x, StringComparer.Ordinal);
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", parts))).Select(b => b.ToString("x2")));
        }

        /// <summary>What changed between two snapshots, in plain words ("Storage replaced: A (S/N 1) → B (S/N 2)").</summary>
        public static List<string> DescribeChanges(TechnicalInventory before, TechnicalInventory after) =>
            StructuredChanges(before, after).Select(c => c.Describe()).ToList();

        /// <summary>
        /// Each part that is known to have changed: component, old part (or none), new part (or none). Only evidence
        /// counts: a category that could not be read, or a part whose identity is missing in one of the snapshots, is
        /// not reported as removed or replaced (see <see cref="ComparisonGaps"/>).
        /// </summary>
        public static List<HardwareChange> StructuredChanges(TechnicalInventory before, TechnicalInventory after) => Compare(before, after).Changes;

        /// <summary>Parts that could not be compared, in plain words ("Battery: information unavailable in the newer snapshot").</summary>
        public static List<string> ComparisonGaps(TechnicalInventory before, TechnicalInventory after) => Compare(before, after).Gaps;

        private enum Match { Same, Different, Unknown }

        private sealed class Comparison
        {
            public readonly List<HardwareChange> Changes = new List<HardwareChange>();
            public readonly List<string> Gaps = new List<string>();
        }

        private static Comparison Compare(TechnicalInventory before, TechnicalInventory after)
        {
            var result = new Comparison();
            if (before == null || after == null) return result;
            string Show(InventoryItem i) => i.Name + (string.IsNullOrEmpty(i.IdentityKey) ? "" : " (" + i.IdentityKey + ")");
            foreach (var cat in ReplaceableCategories)
            {
                string label = cat == "ram_module" ? "RAM module" : cat == "gpu" ? "GPU" : cat == "cpu" ? "CPU" : char.ToUpperInvariant(cat[0]) + cat.Substring(1);
                var old = Parts(before, cat);
                var now = Parts(after, cat);
                // A built-in panel that is merely not visible (lid closed, docked) is not "removed" or "added":
                // only a known panel replaced by a different known panel is a change.
                if (cat == "display" && (old.Count == 0 || now.Count == 0)) continue;

                bool oldUnread = Unread(before, cat, old), nowUnread = Unread(after, cat, now);
                if (oldUnread || nowUnread)
                {
                    if (old.Count + now.Count > 0)
                        result.Gaps.Add(label + ": information unavailable in the " + (oldUnread && nowUnread ? "older and newer snapshots" : nowUnread ? "newer snapshot" : "older snapshot"));
                    continue;
                }

                // Certain matches first, then parts whose identity is missing on one side (the same name first).
                foreach (var o in old.ToList())
                {
                    var same = now.FirstOrDefault(n => Compare(cat, o, n) == Match.Same);
                    if (same != null) { old.Remove(o); now.Remove(same); }
                }
                foreach (var o in old.ToList())
                {
                    var unsure = now.Where(n => Compare(cat, o, n) == Match.Unknown).OrderBy(n => SameText(n.Name, o.Name) ? 0 : 1).FirstOrDefault();
                    if (unsure == null) continue;
                    old.Remove(o); now.Remove(unsure);
                    result.Gaps.Add(label + ": the identity of " + Show(o) + " could not be compared (missing in one snapshot)");
                }

                if (old.Count == 1 && now.Count == 1) result.Changes.Add(new HardwareChange { Component = label, Change = "replaced", Old = Show(old[0]), New = Show(now[0]) });
                else
                {
                    result.Changes.AddRange(old.Select(r => new HardwareChange { Component = label, Change = "removed", Old = Show(r), New = "NOT_PRESENT" }));
                    result.Changes.AddRange(now.Select(a => new HardwareChange { Component = label, Change = "added", Old = "NOT_PRESENT", New = Show(a) }));
                }
            }
            return result;
        }

        /// <summary>The parts of a category that are really there: entries that only say "not present" or "unreadable" are not parts.</summary>
        private static List<InventoryItem> Parts(TechnicalInventory inv, string cat) =>
            inv.Of(cat).Where(i => i.Get("present") != "false" && !IsUnreadMarker(i) && (cat != "display" || !string.IsNullOrEmpty(i.IdentityKey))).ToList();

        /// <summary>An entry that only records that the part could not be read (older snapshots have no category status).</summary>
        private static bool IsUnreadMarker(InventoryItem i) => i.Get("present") == InventoryItem.UnknownValue && string.IsNullOrEmpty(i.IdentityKey);

        private static bool Unread(TechnicalInventory inv, string cat, List<InventoryItem> parts)
        {
            string status = inv.CollectionOf(cat);
            if (status != null) return CollectionStatus.PreventsComparison(status);
            // Before 2.3 a failed query left no trace, so an empty category proves nothing unless it says "not present".
            return parts.Count == 0 && !inv.Of(cat).Any(i => i.Get("present") == "false");
        }

        private static readonly string[] GenericNames = { "", InventoryItem.UnknownValue, "Battery", "Memory module", "Display", "Built-in display" };
        private static bool Generic(string name) => GenericNames.Contains((name ?? "").Trim(), StringComparer.OrdinalIgnoreCase);
        private static bool SameText(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        private static Match Compare(string cat, InventoryItem a, InventoryItem b)
        {
            string ka = a.IdentityKey ?? "", kb = b.IdentityKey ?? "";
            if (ka.Length > 0 && ka == kb) return Match.Same;

            if (cat == "cpu" || cat == "display")
            {
                // "model|serial": a different model is a different part even when a serial is missing.
                string ma = ka.Split('|')[0].Trim(), mb = kb.Split('|')[0].Trim();
                if (ma.Length > 0 && mb.Length > 0 && !SameText(ma, mb)) return Match.Different;
                bool sa = ka.IndexOf('|') >= 0 && ka.Substring(ka.IndexOf('|') + 1).Trim('0', ' ').Length > 0;
                bool sb = kb.IndexOf('|') >= 0 && kb.Substring(kb.IndexOf('|') + 1).Trim('0', ' ').Length > 0;
                return sa && sb ? Match.Different : ka.Length == 0 && kb.Length == 0 && SameText(a.Name, b.Name) ? Match.Same : Match.Unknown;
            }

            bool ra = ka.Length > 0 && !SlotIdentity(cat, a), rb = kb.Length > 0 && !SlotIdentity(cat, b);
            if (ra && rb) return Match.Different;
            if (ra != rb) return Match.Unknown;                                    // a serial on one side only
            if (ka.Length > 0 && kb.Length > 0) return Match.Different;            // both described by slot, part number and size
            if (SameText(a.Name, b.Name)) return Match.Same;
            return Generic(a.Name) || Generic(b.Name) ? Match.Unknown : Match.Different;
        }

        /// <summary>A RAM module without a serial is identified by "slot|part number|size", which is weaker than a serial.</summary>
        private static bool SlotIdentity(string cat, InventoryItem i) => cat == "ram_module" && i.IdentityKey.Split('|').Length == 3;

        public string ToJson() => Encoding.UTF8.GetString(Json.ToBytes(this));

        public static TechnicalInventory FromJson(string json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? null : Json.FromBytes<TechnicalInventory>(Encoding.UTF8.GetBytes(json)); }
            catch { return null; }
        }

        /// <summary>Machine-readable form for ITMS: category → list of { name, identity, source, confidence, values{...} }.</summary>
        public JsonObject ToItmsObject()
        {
            var root = new JsonObject();
            root.Add("captured_at", CapturedAt.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            root.Add("tool_version", ToolVersion ?? "");
            root.Add("hardware_signature", HardwareSignature());
            foreach (var group in Items.Where(i => !SnapshotOnlyCategories.Contains(i.Category)).GroupBy(i => i.Category))
            {
                root.Add(group.Key, group.Select(i =>
                {
                    var o = new JsonObject();
                    o.Add("name", i.Name);
                    o.Add("identity", string.IsNullOrEmpty(i.IdentityKey) ? InventoryItem.UnknownValue : i.IdentityKey);
                    o.Add("source", i.Source ?? "");
                    o.Add("confidence", i.Confidence ?? DataConfidence.Unknown);
                    var values = new JsonObject();
                    foreach (var v in i.Values) values.Add(v.Key, v.Value);
                    o.Add("values", values);
                    return (object)o;
                }).ToList());
            }
            return root;
        }
    }
}
