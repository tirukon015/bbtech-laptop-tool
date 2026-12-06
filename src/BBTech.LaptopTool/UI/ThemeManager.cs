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

        // Dark means black: black background, near-black cards, BBTECH navy/blue accents; contrast checked on #0D0F12.
        private static readonly Dictionary<string, string> DarkPalette = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BrandColor"] = "#5B8CFF", ["BrandDark"] = "#3B6FF0", ["BrandSoft"] = "#0E1A3A", ["Navy"] = "#0B1F44", ["TealSoft"] = "#04201F",
            ["AppBackground"] = "#000000", ["HeaderGradient"] = "#000000", ["HeaderBackground"] = "#000000", ["SidebarBackground"] = "#000000",
            ["CardBackground"] = "#0D0F12", ["CardBorder"] = "#262B33", ["BorderSubtle"] = "#16191E",
            ["TextPrimary"] = "#F3F4F6", ["TextSecondary"] = "#D1D5DB", ["TextMuted"] = "#9CA3AF",
            ["PassBrush"] = "#22C55E", ["PassSoft"] = "#052E16", ["FailBrush"] = "#F87171", ["FailSoft"] = "#3B0D0D",
            ["WarnBrush"] = "#F59E0B", ["WarnSoft"] = "#33220A", ["NeutralBrush"] = "#9CA3AF", ["NeutralSoft"] = "#16191E", ["SkipBrush"] = "#9CA3AF",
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

        /// <summary>
        /// Applies Light (white) or Dark (black). Called before the main window is created, and again by
        /// <see cref="SwitchLive"/>, which then rebuilds the open windows so every component takes the new theme.
        /// </summary>
        public static void Apply(Application app, string choice)
        {
            bool dark = ResolveDark(choice);
            if (!dark && !IsDarkActive) return;   // the compiled-in dictionary is the light theme
            try
            {
                string source;
                using (var s = typeof(ThemeManager).Assembly.GetManifestResourceStream("theme.Theme.xaml"))
                {
                    if (s == null) { AppLog.Warn("Theme source not embedded; keeping the current theme."); return; }
                    using (var r = new StreamReader(s)) source = r.ReadToEnd();
                }
                var dict = (ResourceDictionary)XamlReader.Parse(dark ? DarkXaml(source) : source);
                var merged = app.Resources.MergedDictionaries;
                if (merged.Count > 0) merged[0] = dict; else merged.Add(dict);
                IsDarkActive = dark;
            }
            catch (Exception ex) { AppLog.Warn("Theme could not be applied; keeping the current theme.", ex); }
        }

        /// <summary>Applies a theme now: the main window is rebuilt (its work screen is reopened from the session).</summary>
        public static void SwitchLive(string choice)
        {
            var app = Application.Current;
            Apply(app, choice);
            BBTech.LaptopTool.Logging.AppLog.Info("Theme switched to " + choice + (IsDarkActive ? " (dark)" : " (light)"));
            var old = app.MainWindow;
            var fresh = new MainWindow();
            app.MainWindow = fresh;
            fresh.Show();
            foreach (Window w in app.Windows) if (w != fresh && w.Owner == old) w.Close();
            old?.Close();
        }
    }
}
