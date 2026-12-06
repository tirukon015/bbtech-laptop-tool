using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BBTech.Core.Records
{
    public sealed class WorkplaceWifiNetwork
    {
        public string Ssid { get; set; }
        /// <summary>OPEN, WPA2 or WPA3.</summary>
        public string Security { get; set; } = "WPA2";
        public string Password { get; set; } = "";
        public bool Hidden { get; set; }
    }

    /// <summary>
    /// The BBTECH Wi-Fi networks an administrator manages in the bbtech Inspection Hub, delivered to the desktop so
    /// employees can provision laptops. Verified against the hash the heartbeat announced; the desktop keeps the
    /// passwords only in the USB's encrypted settings and never displays them.
    /// </summary>
    public sealed class WorkplaceWifi
    {
        public const string Format = "bbtech-wifi/1";
        public List<WorkplaceWifiNetwork> Networks { get; set; } = new List<WorkplaceWifiNetwork>();
        public static WorkplaceWifi Empty => new WorkplaceWifi();

        public string ToJson() => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["format"] = Format,
            ["networks"] = Networks.OrderBy(n => n.Ssid, StringComparer.Ordinal).Select(n => (object)new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["ssid"] = n.Ssid, ["security"] = n.Security, ["password"] = n.Password ?? "", ["hidden"] = n.Hidden,
            }).ToList(),
        });

        public string Sha256
        {
            get { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(new UTF8Encoding(false).GetBytes(ToJson())).Select(b => b.ToString("x2"))); }
        }

        public static WorkplaceWifi FromJson(string json, string expectedSha256 = null)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("The Wi-Fi list is not a JSON object.");
            if (CanonicalJson.Str(m, "format") != Format) throw new FormatException("Unknown Wi-Fi list format.");
            var w = new WorkplaceWifi();
            foreach (var o in (m.TryGetValue("networks", out object ns) ? ns as List<object> : null) ?? new List<object>())
            {
                if (!(o is Dictionary<string, object> x)) continue;
                string ssid = CanonicalJson.Str(x, "ssid");
                if (string.IsNullOrWhiteSpace(ssid)) throw new FormatException("A Wi-Fi network has no name.");
                w.Networks.Add(new WorkplaceWifiNetwork
                {
                    Ssid = ssid, Security = CanonicalJson.Str(x, "security") ?? "WPA2", Password = CanonicalJson.Str(x, "password") ?? "",
                    Hidden = x.TryGetValue("hidden", out object h) && h is bool hb && hb,
                });
            }
            if (expectedSha256 != null && !string.Equals(w.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("The Wi-Fi list does not match its published hash.");
            return w;
        }
    }
}
