using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BBTech.Core.Records;

namespace BBTech.Core.Localization
{
    /// <summary>
    /// The translation layer. English is the default and the key: <c>L.T("Send to ITMS")</c> returns the same text
    /// until a language file supplies another. A language is one UTF-8 JSON file, <c>lang\&lt;code&gt;.json</c>, an
    /// object of "English text": "translated text"; a missing entry falls back to English, so a partly translated
    /// file is safe. Dates, times and numbers are written by the helpers below in one fixed, unambiguous form
    /// (ISO date, 24-hour time, a point as the decimal mark) whatever the Windows region is.
    /// </summary>
    public static class L
    {
        private static Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>The language now shown ("en" until a file is loaded).</summary>
        public static string Language { get; private set; } = "en";

        /// <summary>The text in the current language. Placeholders {0}, {1} ... are filled after translation, so a translator may reorder them.</summary>
        public static string T(string english, params object[] args)
        {
            if (english == null) return "";
            string text = _map.TryGetValue(english, out string t) && !string.IsNullOrEmpty(t) ? t : english;
            if (args == null || args.Length == 0) return text;
            try { return string.Format(CultureInfo.InvariantCulture, text, args); }
            catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, english, args); }   // a broken translation never breaks the screen
        }

        /// <summary>Loads <c>&lt;folder&gt;\&lt;code&gt;.json</c>. Returns false (and stays in English) when the file is missing or unreadable.</summary>
        public static bool Load(string folder, string code)
        {
            Reset();
            if (string.IsNullOrWhiteSpace(code) || code.Equals("en", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (char c in code) if (!(char.IsLetterOrDigit(c) || c == '-')) return false;
            try
            {
                string path = Path.Combine(folder ?? "", code + ".json");
                if (!File.Exists(path)) return false;
                var obj = LenientJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                if (obj == null) return false;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in obj) if (kv.Value is string s) map[kv.Key] = s;
                _map = map; Language = code;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { return false; }
        }

        public static void Reset() { _map = new Dictionary<string, string>(StringComparer.Ordinal); Language = "en"; }

        /// <summary>2026-12-15 (local date).</summary>
        public static string Date(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        /// <summary>2026-12-15 14:05 (local, 24-hour).</summary>
        public static string DateTimeText(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        /// <summary>14:05 (local, 24-hour).</summary>
        public static string Time(DateTime utc) => utc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        /// <summary>A number with a point as decimal mark and no grouping: 46.5.</summary>
        public static string Number(double value, int decimals = 0) => value.ToString("F" + Math.Max(0, Math.Min(6, decimals)).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        /// <summary>A value with its unit, separated by a no-break space: "46 °C", "512 GB".</summary>
        public static string Unit(double value, string unit, int decimals = 0) => Number(value, decimals) + " " + unit;
    }
}
