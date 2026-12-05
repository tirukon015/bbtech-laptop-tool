using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using BBTech.LaptopTool.Logging;
using Microsoft.Win32;

namespace BBTech.LaptopTool.UI
{
    /// <summary>
    /// Light and dark themes. The theme is chosen at start (System follows Windows' app mode) and applied before
    /// any window is created, so every view picks it up. The dark theme is the same dictionary with a dark palette.
    /// </summary>
    public static class ThemeManager
    {
        public const string System = "System", Light = "Light", Dark = "Dark";
        public static readonly string[] Choices = { System, Light, Dark };

        public static bool IsDarkActive { get; private set; }

        // Dark palette: same keys as UI/Theme.xaml, contrast checked against the dark card surface.
        private static readonly Dictionary<string, string> DarkPalette = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BrandColor"] = "#3B82F6", ["BrandDark"] = "#2563EB", ["BrandSoft"] = "#172554", ["TealSoft"] = "#042F2E",
            ["AppBackground"] = "#0F141A", ["HeaderGradient"] = "#151B23", ["HeaderBackground"] = "#151B23", ["SidebarBackground"] = "#151B23",
            ["CardBackground"] = "#1A212B", ["CardBorder"] = "#2B3440", ["BorderSubtle"] = "#222A35",
            ["TextPrimary"] = "#E5E9F0", ["TextSecondary"] = "#CBD5E1", ["TextMuted"] = "#94A3B8",
            ["PassBrush"] = "#22C55E", ["PassSoft"] = "#0B2E1A", ["FailBrush"] = "#F87171", ["FailSoft"] = "#3B1212",
            ["WarnBrush"] = "#F59E0B", ["WarnSoft"] = "#3A2A05", ["NeutralBrush"] = "#94A3B8", ["NeutralSoft"] = "#232B36", ["SkipBrush"] = "#94A3B8",
        };

        public static bool WindowsPrefersDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        public static bool ResolveDark(string choice) =>
            string.Equals(choice, Dark, StringComparison.OrdinalIgnoreCase) ||
            (!string.Equals(choice, Light, StringComparison.OrdinalIgnoreCase) && WindowsPrefersDark());

        /// <summary>Builds the dark dictionary from the light one's source text by swapping palette values.</summary>
        public static string DarkXaml(string lightXaml)
        {
            string x = lightXaml;
            foreach (var kv in DarkPalette)
            {
                x = Regex.Replace(x, "(<SolidColorBrush x:Key=\"" + Regex.Escape(kv.Key) + "\" Color=\")#[0-9A-Fa-f]{6}(\")", "${1}" + kv.Value + "${2}");
                x = Regex.Replace(x, "(<Color x:Key=\"" + Regex.Escape(kv.Key) + "\">)#[0-9A-Fa-f]{6}(</Color>)", "${1}" + kv.Value + "${2}");
            }
            return x;
        }

        /// <summary>Call once, before the main window is created.</summary>
        public static void Apply(Application app, string choice)
        {
            IsDarkActive = false;
            if (!ResolveDark(choice)) return;
            try
            {
                string source;
                using (var s = typeof(ThemeManager).Assembly.GetManifestResourceStream("theme.Theme.xaml"))
                {
                    if (s == null) { AppLog.Warn("Dark theme source not embedded; using light."); return; }
                    using (var r = new StreamReader(s)) source = r.ReadToEnd();
                }
                var dict = (ResourceDictionary)XamlReader.Parse(DarkXaml(source));
                var merged = app.Resources.MergedDictionaries;
                if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
                IsDarkActive = true;
            }
            catch (Exception ex) { AppLog.Warn("Dark theme could not be applied; using light.", ex); }
        }
    }
}
