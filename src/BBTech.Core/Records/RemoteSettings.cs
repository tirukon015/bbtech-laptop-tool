using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Settings an administrator can change from the bbtech Inspection Hub without touching a USB. Only the keys
    /// listed here are accepted; each has a type and a range. Published sets are versioned and merged in scope
    /// order ALL, then DEPARTMENT, then USB (later wins). A USB keeps the last set it received, so it works offline.
    /// Inspections already saved are never changed by a new configuration.
    /// </summary>
    public static class RemoteSettings
    {
        public const string Schema = "bbtech-remote-config/1";

        public const string RetentionKeepDays = "retention.keep_days";
        public const string RetentionRequireItms = "retention.require_itms_accepted";
        public const string StorageMinFreeMb = "storage.min_free_mb";
        public const string SsdWarningBelowPercent = "storage.ssd_warning_below_percent";
        public const string SsdCriticalBelowPercent = "storage.ssd_critical_below_percent";
        public const string SyncIntervalMinutes = "sync.interval_minutes";
        public const string AdvancedTestsVisible = "inspection.advanced_tests_visible";
        public const string AllowIncompleteSave = "inspection.allow_incomplete_save";

        private enum Kind { Int, Bool }

        private sealed class Spec
        {
            public Kind Kind; public long Min; public long Max; public string Help;
        }

        private static readonly Dictionary<string, Spec> Specs = new Dictionary<string, Spec>(StringComparer.Ordinal)
        {
            [RetentionKeepDays] = new Spec { Kind = Kind.Int, Min = 1, Max = 365, Help = "Days a backed-up record stays on the USB before cleanup may remove it." },
            [RetentionRequireItms] = new Spec { Kind = Kind.Bool, Help = "Cleanup also waits for ITMS acceptance." },
            [StorageMinFreeMb] = new Spec { Kind = Kind.Int, Min = 16, Max = 1048576, Help = "Warn when the USB has less free space than this (MB)." },
            [SsdWarningBelowPercent] = new Spec { Kind = Kind.Int, Min = 1, Max = 99, Help = "Measured drive health below this is Warning." },
            [SsdCriticalBelowPercent] = new Spec { Kind = Kind.Int, Min = 1, Max = 99, Help = "Measured drive health below this is Critical." },
            [SyncIntervalMinutes] = new Spec { Kind = Kind.Int, Min = 5, Max = 1440, Help = "How often the app tries to sync while running." },
            [AdvancedTestsVisible] = new Spec { Kind = Kind.Bool, Help = "Show the Advanced Testing section." },
            [AllowIncompleteSave] = new Spec { Kind = Kind.Bool, Help = "Allow saving a Hardware inspection with default tests not done (recorded as INCOMPLETE)." },
        };

        public static IReadOnlyList<string> Keys => Specs.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        public static string Help(string key) => Specs.TryGetValue(key, out var s) ? s.Help : "";
        public static string Range(string key) => !Specs.TryGetValue(key, out var s) ? "" : s.Kind == Kind.Bool ? "true or false" : s.Min + " to " + s.Max;

        /// <summary>The values used when nothing has been published.</summary>
        public static Dictionary<string, object> Defaults() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [RetentionKeepDays] = 30L, [RetentionRequireItms] = false, [StorageMinFreeMb] = 256L,
            [SsdWarningBelowPercent] = 70L, [SsdCriticalBelowPercent] = 40L, [SyncIntervalMinutes] = 15L,
            [AdvancedTestsVisible] = true, [AllowIncompleteSave] = true,
        };

        /// <summary>
        /// Parses and checks a settings object (only some keys need be present). Returns the cleaned values, or
        /// null with the problems listed. Text values "true"/"30" are accepted from forms.
        /// </summary>
        public static Dictionary<string, object> Validate(IDictionary<string, object> raw, List<string> errors)
        {
            var clean = new Dictionary<string, object>(StringComparer.Ordinal);
            if (raw == null) { errors.Add("No settings given."); return null; }
            foreach (var kv in raw)
            {
                if (!Specs.TryGetValue(kv.Key, out var spec)) { errors.Add("Unknown setting: " + kv.Key + "."); continue; }
                if (spec.Kind == Kind.Bool)
                {
                    if (kv.Value is bool b) clean[kv.Key] = b;
                    else if (kv.Value is string s && bool.TryParse(s.Trim(), out bool sb)) clean[kv.Key] = sb;
                    else errors.Add(kv.Key + " must be true or false.");
                }
                else
                {
                    long? n = kv.Value is long l ? l : kv.Value is int i ? i
                        : kv.Value is string s && long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long sl) ? sl : (long?)null;
                    if (n == null) errors.Add(kv.Key + " must be a whole number.");
                    else if (n < spec.Min || n > spec.Max) errors.Add(kv.Key + " must be " + spec.Min + " to " + spec.Max + ".");
                    else clean[kv.Key] = n.Value;
                }
            }
            if (clean.Count == 0 && errors.Count == 0) errors.Add("No settings given.");
            return errors.Count == 0 ? clean : null;
        }

        /// <summary>Merges layers in order over the defaults and checks values that depend on each other.</summary>
        public static Dictionary<string, object> Merge(IEnumerable<IDictionary<string, object>> layers, List<string> errors = null)
        {
            var merged = Defaults();
            foreach (var layer in layers)
                if (layer != null) foreach (var kv in layer) if (Specs.ContainsKey(kv.Key)) merged[kv.Key] = kv.Value;
            if ((long)merged[SsdCriticalBelowPercent] >= (long)merged[SsdWarningBelowPercent])
                errors?.Add(SsdCriticalBelowPercent + " must be below " + SsdWarningBelowPercent + ".");
            return merged;
        }

        public static long Int(IDictionary<string, object> s, string key) =>
            s != null && s.TryGetValue(key, out object v) && v is long l ? l : (long)Defaults()[key];

        public static bool Bool(IDictionary<string, object> s, string key) =>
            s != null && s.TryGetValue(key, out object v) && v is bool b ? b : (bool)Defaults()[key];
    }

    /// <summary>The configuration a USB received: the merged settings, the versions that made them, and their hash.</summary>
    public sealed class EffectiveConfig
    {
        public long Version { get; set; }
        public string Sha256 { get; set; }
        public Dictionary<string, object> Settings { get; set; } = RemoteSettings.Defaults();
        public List<long> Layers { get; set; } = new List<long>();
        /// <summary>Keys some published layer set explicitly (not stored; the rest are defaults).</summary>
        public HashSet<string> ExplicitKeys { get; set; } = new HashSet<string>(StringComparer.Ordinal);

        public string ToJson() => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schema"] = RemoteSettings.Schema, ["version"] = Version, ["sha256"] = Sha256 ?? "",
            ["settings"] = Settings, ["layers"] = Layers.Cast<object>().ToList(),
        });

        public static string HashOf(IDictionary<string, object> settings) => CanonicalJson.Sha256Hex(new Dictionary<string, object>(settings, StringComparer.Ordinal));

        /// <summary>Reads a stored configuration; null if it is damaged or its hash does not match its settings.</summary>
        public static EffectiveConfig FromJson(string json)
        {
            if (!(LenientJson.ParseObject(json ?? "") is Dictionary<string, object> m) || CanonicalJson.Str(m, "schema") != RemoteSettings.Schema) return null;
            var settings = CanonicalJson.Obj(m, "settings");
            var errors = new List<string>();
            var clean = settings == null ? null : RemoteSettings.Validate(settings, errors);
            if (clean == null) return null;
            var cfg = new EffectiveConfig
            {
                Version = CanonicalJson.Int(m, "version") ?? 0, Sha256 = CanonicalJson.Str(m, "sha256"),
                Settings = RemoteSettings.Merge(new[] { clean }),
                Layers = (CanonicalJson.Arr(m, "layers") ?? new List<object>()).OfType<long>().ToList(),
            };
            return string.Equals(cfg.Sha256, HashOf(cfg.Settings), StringComparison.Ordinal) ? cfg : null;
        }
    }
}
