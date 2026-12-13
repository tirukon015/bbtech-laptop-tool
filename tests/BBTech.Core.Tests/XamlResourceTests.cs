using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// Reads the desktop app's source. A wrong resource key or a style used as a brush compiles without a warning and
    /// only fails when the screen is opened, so it is checked here.
    /// </summary>
    public class XamlResourceTests
    {
        private static readonly string App = Find();
        private static readonly string ThemeText = File.ReadAllText(Path.Combine(App, "UI", "Theme.xaml"));

        private static string Find()
        {
            for (var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
            {
                string p = Path.Combine(d.FullName, "src", "BBTech.LaptopTool");
                if (File.Exists(Path.Combine(p, "UI", "Theme.xaml"))) return p;
            }
            throw new DirectoryNotFoundException("src/BBTech.LaptopTool was not found above the test folder.");
        }

        private static IEnumerable<string> Files(string pattern) => Directory.GetFiles(App, pattern, SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f.Substring(App.Length), @"[\\/](obj|bin)[\\/]"));

        /// <summary>Key → element name ("SolidColorBrush", "Style", ...).</summary>
        private static Dictionary<string, string> Keys(string xaml) => Regex.Matches(xaml, "<([\\w:.]+)\\s[^>]*?x:Key=\"([^\"{]+)\"").Cast<Match>()
            .GroupBy(m => m.Groups[2].Value).ToDictionary(g => g.Key, g => g.First().Groups[1].Value);

        private static Dictionary<string, string> AppKeys()
        {
            var keys = Keys(ThemeText);
            foreach (var k in Keys(File.ReadAllText(Path.Combine(App, "App.xaml")))) keys[k.Key] = k.Value;
            return keys;
        }

        private static bool IsBrush(string element) => element.EndsWith("Brush", StringComparison.Ordinal);

        [Fact]
        public void Every_resource_used_in_xaml_exists()
        {
            var app = AppKeys();
            Assert.True(app.Count > 40, "The theme keys were not read.");
            var missing = new List<string>();
            foreach (var f in Files("*.xaml"))
            {
                string text = File.ReadAllText(f);
                var local = Keys(text);
                foreach (Match m in Regex.Matches(text, @"\{(?:StaticResource|DynamicResource)\s+(\w+)\}"))
                    if (!app.ContainsKey(m.Groups[1].Value) && !local.ContainsKey(m.Groups[1].Value)) missing.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
            }
            Assert.True(missing.Count == 0, string.Join("\n", missing));
        }

        [Fact]
        public void The_theme_defines_a_static_resource_before_using_it()
        {
            var late = Regex.Matches(ThemeText, @"\{StaticResource\s+(\w+)\}").Cast<Match>()
                .Where(m => { int at = ThemeText.IndexOf("x:Key=\"" + m.Groups[1].Value + "\"", StringComparison.Ordinal); return at < 0 || at > m.Index; })
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.True(late.Count == 0, string.Join(", ", late));
        }

        [Fact]
        public void Resources_used_in_code_exist_and_have_the_right_type()
        {
            var app = AppKeys();
            var wrong = new List<string>();
            int seen = 0;
            foreach (var f in Files("*.cs"))
            {
                string text = File.ReadAllText(f), name = Path.GetFileName(f);
                string xaml = f.EndsWith(".xaml.cs", StringComparison.Ordinal) ? File.ReadAllText(f.Substring(0, f.Length - 3)) : "";
                var keys = new Dictionary<string, string>(app);
                foreach (var k in Keys(xaml)) keys[k.Key] = k.Value;

                void Need(string key, string type)
                {
                    seen++;
                    if (!keys.TryGetValue(key, out string element)) wrong.Add(name + ": \"" + key + "\" does not exist");
                    else if (type == "Brush" && !IsBrush(element)) wrong.Add(name + ": \"" + key + "\" is a " + element + ", not a brush");
                    else if (type == "Style" && element != "Style") wrong.Add(name + ": \"" + key + "\" is a " + element + ", not a style");
                }
                foreach (Match m in Regex.Matches(text, "(?:\\((Brush|Style)\\)\\s*)?(?:[\\w.]+\\.)?FindResource\\(\"(\\w+)\"\\)")) Need(m.Groups[2].Value, m.Groups[1].Value);
                foreach (Match m in Regex.Matches(text, "(?<![\\w])(?:Ui\\.)?Res\\(\"(\\w+)\"\\)")) Need(m.Groups[1].Value, "Brush");
                foreach (Match m in Regex.Matches(text, "(?<![\\w])(?:Ui\\.)?St\\(\"(\\w+)\"\\)")) Need(m.Groups[1].Value, "Style");
                // Brush names passed on as text, for example T("...", 13, false, "TextMuted").
                foreach (Match m in Regex.Matches(text, "\"((?:Pass|Fail|Warn|Neutral|Brand|Text|Card|Accent|Skip)(?:Brush|Soft|Fill|Text|Muted|Primary|Secondary|Background|Border))\"")) Need(m.Groups[1].Value, "Brush");
            }
            Assert.True(seen > 200, "Only " + seen + " uses were found: the patterns no longer match the code.");
            Assert.True(wrong.Count == 0, string.Join("\n", wrong.Distinct()));
        }

        [Fact]
        public void Event_handlers_named_in_xaml_exist_in_the_code()
        {
            var missing = new List<string>();
            foreach (var f in Files("*.xaml").Where(x => File.Exists(x + ".cs")))
            {
                string code = File.ReadAllText(f + ".cs");
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "\\s(?:Click|Loaded|Closed|Closing|KeyDown|PreviewKeyDown|SelectionChanged|TextChanged|Checked|Unchecked|MouseLeftButtonUp)=\"(\\w+)\""))
                    if (!Regex.IsMatch(code, "\\b" + m.Groups[1].Value + "\\s*\\(object ")) missing.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
            }
            Assert.True(missing.Count == 0, string.Join("\n", missing));
        }

        [Fact]
        public void No_text_is_smaller_than_12_px()
        {
            var small = new List<string>();
            foreach (var f in Files("*.xaml").Concat(Files("*.cs")))
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "FontSize\\s*=\\s*\"?(\\d+(?:\\.\\d+)?)|\"FontSize\" Value=\"(\\d+(?:\\.\\d+)?)\""))
                {
                    string v = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    if (double.Parse(v, CultureInfo.InvariantCulture) < 12) small.Add(Path.GetFileName(f) + ": " + v);
                }
            Assert.True(small.Count == 0, string.Join("\n", small));
        }

        // ---- colours ----

        private static Dictionary<string, string> Light() => Regex.Matches(ThemeText, "<SolidColorBrush x:Key=\"(\\w+)\" Color=\"(#[0-9A-Fa-f]{6})\"").Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        private static Dictionary<string, string> Dark() => Regex.Matches(File.ReadAllText(Path.Combine(App, "UI", "ThemeManager.cs")), "\\[\"(\\w+)\"\\] = \"(#[0-9A-Fa-f]{6})\"").Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

        [Fact]
        public void Every_light_colour_has_a_dark_one()
        {
            var dark = Dark();
            Assert.Empty(Light().Keys.Where(k => !dark.ContainsKey(k)));
        }

        private static double Luminance(string hex)
        {
            double Channel(int at) { double c = int.Parse(hex.Substring(at, 2), NumberStyles.HexNumber) / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
        }
        private static double Contrast(string a, string b) { double x = Luminance(a), y = Luminance(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Text_is_readable_on_every_surface_it_is_used_on(bool dark)
        {
            var c = dark ? Dark() : Light();
            var poor = new List<string>();
            void Pair(string text, string back) { double r = Contrast(c[text], c[back]); if (r < 4.5) poor.Add(text + " on " + back + " = " + r.ToString("0.00", CultureInfo.InvariantCulture)); }
            foreach (var back in new[] { "AppBackground", "CardBackground", "NeutralSoft", "SidebarBackground" })
                foreach (var text in new[] { "TextPrimary", "TextSecondary", "TextMuted", "AccentText", "PassBrush", "FailBrush", "WarnBrush" }) Pair(text, back);
            Pair("PassBrush", "PassSoft"); Pair("FailBrush", "FailSoft"); Pair("WarnBrush", "WarnSoft"); Pair("AccentText", "BrandSoft"); Pair("TextPrimary", "BrandSoft");
            c["White"] = "#FFFFFF";
            foreach (var fill in new[] { "PassFill", "PassFillHover", "FailFill", "FailFillHover", "BrandDark" }) Pair("White", fill);
            Assert.True(poor.Count == 0, string.Join("\n", poor));
        }
    }
}
