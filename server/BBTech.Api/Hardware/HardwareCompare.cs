using System.Globalization;
using BBTech.Core.Models;

namespace BBTech.Api;

public sealed record HardwareDifference(string Component, string Kind, string Old, string New, string Confidence, string Note);

/// <summary>
/// Compares two hardware snapshots. The rule that matters most: a value that could not be read is never reported as a removed
/// or replaced part. Differences are facts for staff to look at, not conclusions about who did what.
/// </summary>
public static class HardwareCompare
{
    public const int WearStep = 10;   // percentage points of battery health or drive life between two snapshots

    private static readonly (string Category, string Label)[] Parts =
    {
        ("baseboard", "Mainboard"), ("cpu", "Processor"), ("ram_module", "Memory module"), ("storage", "Drive"), ("battery", "Battery"), ("gpu", "Graphics"), ("network", "Network adapter"), ("display", "Built-in display"),
    };

    public static List<HardwareDifference> Compare(TechnicalInventory before, TechnicalInventory after)
    {
        var result = new List<HardwareDifference>();
        if (before == null || after == null) return result;
        string oldBios = Known(before.Of("bios").FirstOrDefault()?.Get("version")), newBios = Known(after.Of("bios").FirstOrDefault()?.Get("version"));
        bool firmware = oldBios != null && newBios != null && oldBios != newBios;
        if (firmware) result.Add(new("BIOS", "FIRMWARE", oldBios, newBios, "HIGH", "A BIOS update can change how other parts are reported."));

        foreach (var (category, label) in Parts)
        {
            var old = before.Of(category).Where(Present).ToList();
            var now = after.Of(category).Where(Present).ToList();
            if (old.Count == 0 && now.Count == 0) continue;
            // A category whose reading failed may list some parts and miss others, so nothing can be concluded from it.
            if (CollectionStatus.PreventsComparison(before.CollectionOf(category))) continue;
            if (CollectionStatus.PreventsComparison(after.CollectionOf(category)))
            {
                if (old.Count > 0) result.Add(new(label, "UNAVAILABLE", string.Join("; ", old.Select(Show)), "", "LOW", "Could not be read completely in the newer scan. This does not mean that a part is missing or was replaced."));
                continue;
            }
            if (now.Count == 0 && !SaysAbsent(after, category))
            {
                // A closed lid or a dock hides the panel; a failed read hides anything. Neither is a missing part.
                result.Add(new(label, "UNAVAILABLE", string.Join("; ", old.Select(Show)), "", "LOW", "Not reported in the newer scan. This does not mean that the part is missing."));
                continue;
            }
            if (old.Count == 0 && !SaysAbsent(before, category)) continue;   // first time it could be read

            // 1) the same identity  2) the same name where one side exposes no identity  3) the same memory slot, else one for one
            void Pair(Func<InventoryItem, InventoryItem, bool> same, Action<InventoryItem, InventoryItem> found)
            {
                foreach (var o in old.ToList())
                {
                    var n = now.FirstOrDefault(x => same(o, x));
                    if (n == null) continue;
                    old.Remove(o); now.Remove(n); found(o, n);
                }
            }
            Pair((o, n) => Identity(o) != null && Identity(o) == Identity(n), (o, n) => Worn(result, label, category, o, n));
            Pair((o, n) => (Identity(o) == null || Identity(n) == null) && SameName(o, n), (o, n) =>
            {
                Worn(result, label, category, o, n);
                if (Identity(o) != null || Identity(n) != null)
                    result.Add(new(label, "INCONSISTENT", Show(o), Show(n), "LOW", "Only one of the two scans could read the serial number, so it cannot be confirmed to be the same part."));
            });
            void Replaced(InventoryItem o, InventoryItem n) => result.Add(new(label, "REPLACED", Show(o), Show(n),
                Identity(o) != null && Identity(n) != null ? (firmware || category == "network" ? "MEDIUM" : "HIGH") : "LOW",
                firmware ? "The BIOS version changed as well, so check the part itself." : ""));
            if (category == "ram_module") Pair((o, n) => Known(o.Get("slot")) != null && o.Get("slot") == n.Get("slot"), Replaced);
            if (old.Count == 1 && now.Count == 1) Pair((_, _) => true, Replaced);
            result.AddRange(old.Select(o => new HardwareDifference(label, "REMOVED", Show(o), "", category == "network" ? "MEDIUM" : "HIGH", category == "network" ? "An adapter that is switched off in the BIOS or Windows is not reported either." : "")));
            result.AddRange(now.Select(n => new HardwareDifference(label, "ADDED", "", Show(n), "HIGH", "")));
        }
        return result;
    }

    private static void Worn(List<HardwareDifference> result, string label, string category, InventoryItem o, InventoryItem n)
    {
        string key = category == "battery" ? "health_percent" : category == "storage" ? "derived_remaining_life_percent" : null;
        if (key == null) return;
        if (Number(o.Get(key)) is double a && Number(n.Get(key)) is double b && a - b >= WearStep)
            result.Add(new(label, "DETERIORATED", (category == "battery" ? "Health " : "Life left ") + a.ToString("0.#", CultureInfo.InvariantCulture) + "%", b.ToString("0.#", CultureInfo.InvariantCulture) + "%", "HIGH", ""));
        else if (category == "storage" && o.Get("health_status") == "GOOD" && n.Get("health_status") is { } h && Known(h) != null && h != "GOOD")
            result.Add(new(label, "DETERIORATED", "Health GOOD", "Health " + h, "HIGH", ""));
    }

    private static bool Present(InventoryItem i) => i.Confidence != DataConfidence.Unknown && i.Get("present") != "false" && (Known(i.Name) != null || !string.IsNullOrEmpty(i.IdentityKey));
    private static bool SaysAbsent(TechnicalInventory inv, string category) => inv.Of(category).Any(i => i.Get("present") == "false" && i.Confidence != DataConfidence.Unknown);
    internal static string Known(string v) => string.IsNullOrWhiteSpace(v) || v == InventoryItem.UnknownValue ? null : v.Trim();
    private static double? Number(string v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
    private static bool SameName(InventoryItem a, InventoryItem b) => string.Equals(a.Name?.Trim(), b.Name?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>What identifies the physical part, or null. Serial numbers where exposed; chip ids where that is all there is.</summary>
    private static string Identity(InventoryItem i)
    {
        string k = Known(i.IdentityKey);
        if (k == null) return null;
        if (i.Category == "ram_module" && Known(i.Get("serial_number")) == null) return null;   // a slot and part number, not a serial
        if (i.Category == "gpu") { int cut = k.LastIndexOf('\\'); if (cut > 0) k = k.Substring(0, cut); }   // the last part changes when Windows is reinstalled
        return k.ToUpperInvariant();
    }

    /// <summary>A serial worth tracing: not a model-wide id such as a processor or graphics chip id.</summary>
    internal static string Serial(InventoryItem i) => i.Category is "ram_module" or "storage" or "battery" or "baseboard" or "identity" ? Known(i.Get("serial_number")) ?? "" : "";

    private static string Show(InventoryItem i) => (Known(i.Name) ?? "Unnamed part") + (Serial(i).Length > 0 ? " (S/N " + Serial(i) + ")" : "") + (i.Category == "ram_module" && Known(i.Get("slot")) is string s ? ", slot " + s : "");
}
