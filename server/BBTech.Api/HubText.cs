using System.Net;
using System.Text.RegularExpressions;

namespace BBTech.Api;

/// <summary>How stored values are written for people: times in the reporting time zone, codes as words.</summary>
public static partial class HubText
{
    private static readonly AsyncLocal<string> ZoneLocal = new();
    /// <summary>The reporting time zone of the page being built.</summary>
    public static string Zone { get => ZoneLocal.Value ?? "Asia/Kuala_Lumpur"; set => ZoneLocal.Value = value; }

    [GeneratedRegex(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z")] private static partial Regex Utc();
    [GeneratedRegex("^[A-Z][A-Z0-9]*(_[A-Z0-9]+)*$")] private static partial Regex Code();

    /// <summary>Replaces stored UTC times with local ones. Only for text shown to people, never for sealed records or form values.</summary>
    public static string Times(string v) => string.IsNullOrEmpty(v) || v.Length > 2000 || !v.Contains('Z') ? v : Utc().Replace(v, m => HubTime.Show(m.Value, Zone));

    public static string Raw(object v) => WebUtility.HtmlEncode(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "");

    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["OK"] = "OK", ["SOFTWARE_QC"] = "Software/QC", ["CHECKLIST"] = "Checklist", ["GENERAL"] = "General Testing", ["DEPARTMENTAL"] = "Departmental Work", ["UNKNOWN"] = "Unknown",
        ["SYSTEM_ACCEPTED"] = "Accepted by ITMS", ["REVIEWER_APPROVED"] = "Approved by reviewer", ["REVIEWER_REJECTED"] = "Rejected by reviewer", ["SERIAL"] = "Serial number", ["SYSTEM_UUID"] = "System UUID", ["BOARD"] = "Mainboard serial",
        ["UNAVAILABLE"] = "Not readable this time", ["INCONSISTENT"] = "Cannot be confirmed", ["FIRMWARE"] = "BIOS changed", ["DETERIORATED"] = "More worn", ["PENDING"] = "Waiting", ["ALL"] = "Everyone", ["WPA2"] = "WPA2", ["WPA3"] = "WPA3", ["OPEN"] = "Open", ["QC"] = "QC", ["ASSIGNED"] = "Picked up", ["NOT_TESTED"] = "Not tested", ["SKIPPED"] = "Skipped",
    };
    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal) { "USB", "ITMS", "PIN", "QC", "ID", "QR", "JSON", "WIFI", "BIOS" };

    /// <summary>A stored code in plain words: "REMOTE_CONFIG_PUBLISHED" becomes "Remote config published".</summary>
    public static string Plain(string code)
    {
        if (string.IsNullOrEmpty(code) || !Code().IsMatch(code)) return code ?? "";
        if (Words.TryGetValue(code, out var w)) return w;
        var parts = code.Split('_').Select(p => Acronyms.Contains(p) ? p : p.ToLowerInvariant()).ToArray();
        string s = string.Join(" ", parts);
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }

    /// <summary>Plain words on screen, the exact code in the tooltip.</summary>
    public static string PlainHtml(object v)
    {
        string code = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "", plain = Plain(code);
        return plain == code ? Raw(code) : "<span title=\"" + Raw(code) + "\">" + Raw(plain) + "</span>";
    }
}
