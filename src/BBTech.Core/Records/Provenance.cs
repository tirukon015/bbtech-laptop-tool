using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BBTech.Core.Models;

namespace BBTech.Core.Records
{
    /// <summary>Whether a value was obtained. Persisted as text.</summary>
    public static class ValueStatus
    {
        /// <summary>A value is present.</summary>
        public const string Ok = "OK";
        /// <summary>The source exists but returned nothing (not reported, needs administrator rights, not connected).</summary>
        public const string Unavailable = "UNAVAILABLE";
        /// <summary>The hardware or interface does not expose this measurement.</summary>
        public const string NotSupported = "NOT_SUPPORTED";
        /// <summary>The read was attempted and failed.</summary>
        public const string ReadError = "READ_ERROR";
        /// <summary>The part is not fitted (no battery, empty slot).</summary>
        public const string NotPresent = "NOT_PRESENT";

        public static readonly string[] All = { Ok, Unavailable, NotSupported, ReadError, NotPresent };
    }

    /// <summary>How good the evidence behind a value is. Extends <see cref="DataConfidence"/> with TOOL_REPORTED.</summary>
    public static class Evidence
    {
        public const string Detected = DataConfidence.Detected;
        public const string Measured = DataConfidence.Measured;
        public const string Calculated = DataConfidence.Calculated;
        public const string Verified = DataConfidence.Verified;
        public const string Manual = DataConfidence.Manual;
        /// <summary>Supplied by a bundled diagnostic tool rather than read by the application itself.</summary>
        public const string ToolReported = "TOOL_REPORTED";
        public const string Unknown = DataConfidence.Unknown;

        public static readonly string[] All = { Detected, Measured, Calculated, Verified, Manual, ToolReported, Unknown };
    }

    /// <summary>
    /// One collected value with its provenance. A missing value has <see cref="Value"/> null and a
    /// <see cref="Status"/> other than OK with a <see cref="Reason"/>; it is never replaced by a guess,
    /// a zero or the word "Unknown".
    /// </summary>
    public sealed class RecordValue
    {
        public string Field { get; set; }
        public string Value { get; set; }
        public string Unit { get; set; }
        /// <summary>Where it came from (for example "SMBIOS type 17", "NVMe SMART log", "smartctl").</summary>
        public string Source { get; set; }
        /// <summary>How it was obtained (for example "WMI query", "IOCTL", "calculated", "operator entry"). Null when not recorded.</summary>
        public string Method { get; set; }
        /// <summary>UTC time the value was collected, <see cref="RecordTime"/> format.</summary>
        public string CollectedAt { get; set; }
        /// <summary>One of <see cref="Records.Evidence"/>.</summary>
        public string Evidence { get; set; }
        /// <summary>One of <see cref="ValueStatus"/>.</summary>
        public string Status { get; set; }
        /// <summary>Why the value is missing, or a note about its quality.</summary>
        public string Reason { get; set; }
        /// <summary>The formula, when the value was calculated.</summary>
        public string Calculation { get; set; }

        public bool HasValue => Status == ValueStatus.Ok && Value != null;

        internal Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["field"] = Field, ["value"] = Value, ["status"] = Status, ["evidence"] = Evidence,
            };
            if (Unit != null) m["unit"] = Unit;
            if (Source != null) m["source"] = Source;
            if (Method != null) m["method"] = Method;
            if (CollectedAt != null) m["collected_at"] = CollectedAt;
            if (Reason != null) m["reason"] = Reason;
            if (Calculation != null) m["calculation"] = Calculation;
            return m;
        }

        internal static RecordValue FromMap(Dictionary<string, object> m) => new RecordValue
        {
            Field = CanonicalJson.Str(m, "field"), Value = CanonicalJson.Str(m, "value"), Status = CanonicalJson.Str(m, "status"),
            Evidence = CanonicalJson.Str(m, "evidence"), Unit = CanonicalJson.Str(m, "unit"), Source = CanonicalJson.Str(m, "source"),
            Method = CanonicalJson.Str(m, "method"), CollectedAt = CanonicalJson.Str(m, "collected_at"),
            Reason = CanonicalJson.Str(m, "reason"), Calculation = CanonicalJson.Str(m, "calculation"),
        };
    }

    /// <summary>One hardware component (a memory module, a drive, the battery ...) and its values.</summary>
    public sealed class RecordComponent
    {
        /// <summary>Component category, the same strings <see cref="TechnicalInventory"/> uses ("ram_module", "storage", "battery" ...).</summary>
        public string Category { get; set; }
        public string Name { get; set; }
        /// <summary>Stable key of the part when it has one (serial, slot); empty otherwise.</summary>
        public string IdentityKey { get; set; }
        public List<RecordValue> Values { get; set; } = new List<RecordValue>();

        public RecordValue Find(string field) => Values.FirstOrDefault(v => v.Field == field);
        /// <summary>The value when it was actually obtained; null otherwise.</summary>
        public string Get(string field) { var v = Find(field); return v != null && v.HasValue ? v.Value : null; }

        internal Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["category"] = Category, ["name"] = Name, ["identity_key"] = IdentityKey ?? "",
            ["values"] = Values.Select(v => (object)v.ToMap()).ToList(),
        };

        internal static RecordComponent FromMap(Dictionary<string, object> m) => new RecordComponent
        {
            Category = CanonicalJson.Str(m, "category"), Name = CanonicalJson.Str(m, "name"), IdentityKey = CanonicalJson.Str(m, "identity_key") ?? "",
            Values = (CanonicalJson.Arr(m, "values") ?? new List<object>())
                .Select(o => RecordValue.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Record: a component value must be an object."))).ToList(),
        };
    }

    /// <summary>Timestamps in records: UTC, whole seconds, <c>2026-12-05T08:10:00Z</c>.</summary>
    public static class RecordTime
    {
        public const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        /// <summary>A DateTime with unspecified kind is taken as local time, which is how the existing code stores "now".</summary>
        public static string Utc(DateTime time) =>
            (time.Kind == DateTimeKind.Utc ? time : time.ToUniversalTime()).ToString(Format, CultureInfo.InvariantCulture);

        public static bool TryParse(string text, out DateTime utc) =>
            DateTime.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);

        public static bool IsValid(string text) => text != null && TryParse(text, out _);
    }

    /// <summary>
    /// Converts the existing <see cref="TechnicalInventory"/> into record components without losing or
    /// inventing anything. The existing model marks a missing value with the word "UNKNOWN" and a reason;
    /// here that becomes a null value with an explicit status.
    /// </summary>
    public static class InventoryMapper
    {
        public static List<RecordComponent> FromTechnicalInventory(TechnicalInventory inventory)
        {
            var result = new List<RecordComponent>();
            if (inventory == null || inventory.Items == null) return result;
            string collectedAt = inventory.CapturedAt == default(DateTime) ? null : RecordTime.Utc(inventory.CapturedAt);

            foreach (var item in inventory.Items)
            {
                if (item == null) continue;
                var component = new RecordComponent { Category = item.Category ?? "", Name = item.Name ?? "", IdentityKey = item.IdentityKey ?? "" };
                foreach (var v in item.Values ?? new List<InventoryValue>())
                {
                    if (v == null || string.IsNullOrEmpty(v.Key)) continue;
                    bool missing = v.Value == null || v.Value == InventoryItem.UnknownValue;
                    string evidence = v.Confidence ?? item.Confidence ?? Evidence.Unknown;
                    component.Values.Add(new RecordValue
                    {
                        Field = v.Key,
                        Value = missing ? null : v.Value,
                        Unit = missing ? null : v.Unit,
                        Source = v.Source ?? item.Source,
                        Method = !missing && v.Calculation != null ? "calculated" : null,
                        CollectedAt = collectedAt,
                        Evidence = missing ? Evidence.Unknown : (Evidence.All.Contains(evidence) ? evidence : Evidence.Unknown),
                        Status = missing ? StatusFor(v.Reason) : ValueStatus.Ok,
                        Reason = v.Reason,
                        Calculation = missing ? null : v.Calculation,
                    });
                }
                result.Add(component);
            }
            return result;
        }

        /// <summary>Maps the existing reason strings (<see cref="UnknownReason"/>) to a status.</summary>
        public static string StatusFor(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return ValueStatus.Unavailable;
            if (reason.StartsWith(UnknownReason.ReadFailed, StringComparison.Ordinal)) return ValueStatus.ReadError;
            if (reason.StartsWith(UnknownReason.NotExposed, StringComparison.Ordinal)) return ValueStatus.NotSupported;
            if (reason.StartsWith(UnknownReason.NotPresent, StringComparison.Ordinal)) return ValueStatus.NotPresent;
            return ValueStatus.Unavailable;
        }
    }
}
