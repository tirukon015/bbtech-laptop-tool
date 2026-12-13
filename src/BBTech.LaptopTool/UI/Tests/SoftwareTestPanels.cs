using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.UI.Tests
{
    /// <summary>
    /// In-app replacement for checking Device Manager: lists every device with a driver problem
    /// and flags a missing graphics driver. Suggests PASS only when Windows reports no problems.
    /// </summary>
    public sealed class SoftwareDriversTestPanel : TestPanelBase
    {
        public override string Instructions => "Checks every device driver on this laptop. No need to open Device Manager.";
        private string _measuredNotes = "";
        public override string Notes => string.IsNullOrEmpty(_measuredNotes) ? base.Notes : _measuredNotes + (string.IsNullOrEmpty(base.Notes) ? "" : "; " + base.Notes);

        public override void Attach(TestHostWindow host)
        {
            base.Attach(host);
            var devices = new List<PnpDeviceInfo>();
            string error = null;
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, PNPClass, ConfigManagerErrorCode, PNPDeviceID FROM Win32_PnPEntity"))
                    foreach (ManagementObject o in searcher.Get())
                        devices.Add(new PnpDeviceInfo
                        {
                            Name = o["Name"]?.ToString(),
                            PnpClass = o["PNPClass"]?.ToString(),
                            ErrorCode = o["ConfigManagerErrorCode"] == null ? 0 : Convert.ToInt32(o["ConfigManagerErrorCode"]),
                            PnpDeviceId = o["PNPDeviceID"]?.ToString(),
                        });
            }
            catch (Exception ex)
            {
                error = ex.Message;
                AppLog.Warn("Driver check (Win32_PnPEntity) failed", ex);
            }

            var report = DriverHealth.Evaluate(devices);
            var root = new StackPanel();
            root.Children.Add(Card("Graphics", KeyValue(new List<KeyValuePair<string, string>>
            {
                KV("Display adapter", report.DisplayAdapters.Count == 0 ? "Not found" : string.Join(", ", report.DisplayAdapters)),
                KV("Devices checked", devices.Count.ToString()),
            })));

            var problems = new StackPanel();
            if (error != null) problems.Children.Add(new TextBlock { Text = "Windows did not return the device list: " + error, TextWrapping = TextWrapping.Wrap });
            else if (report.Ok) problems.Children.Add(new TextBlock { Text = "No driver problems.", FontWeight = FontWeights.SemiBold });
            else foreach (var p in report.Problems) problems.Children.Add(new TextBlock { Text = p, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
            root.Children.Add(Card(report.Ok ? "Drivers" : report.Problems.Count + " driver problem(s)", problems));
            Content = root;

            _measuredNotes = error != null ? "Driver check failed: " + error
                           : report.Ok ? "No driver problems (" + devices.Count + " devices)"
                           : "Driver problems: " + string.Join("; ", report.Problems);
            if (error != null) host.SetSuggestion("Could not read the device list. Run the check again.", SuggestionKind.Bad);
            else if (report.Ok) host.SetSuggestion("All drivers are working. Recommend PASS.", SuggestionKind.Good);
            else host.SetSuggestion("Install the missing drivers, then run this check again. Recommend FAIL for now.", SuggestionKind.Bad);
        }
    }

    public sealed class SoftwareDisplayTestPanel : TestPanelBase
    {
        public override string Instructions => "Compare what Windows reports with what you see on the screen.";
        private string _measuredNotes = "";
        public override string Notes => string.IsNullOrEmpty(_measuredNotes) ? base.Notes : _measuredNotes + (string.IsNullOrEmpty(base.Notes) ? "" : "; " + base.Notes);

        public override void Attach(TestHostWindow host)
        {
            base.Attach(host);
            var root = new StackPanel();

            string resolution = string.Format("{0} × {1}", (int)SystemParameters.PrimaryScreenWidth, (int)SystemParameters.PrimaryScreenHeight);
            string gpu = "", driverStatus = "", refreshRate = "";

            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, CurrentRefreshRate, Status FROM Win32_VideoController"))
                {
                    // The adapter that drives the screen is the one with a refresh rate.
                    var all = searcher.Get().Cast<ManagementObject>().ToList();
                    var obj = all.FirstOrDefault(o => Convert.ToInt64(o["CurrentRefreshRate"] ?? 0) > 1) ?? all.FirstOrDefault();
                    if (obj != null)
                    {
                        gpu = obj["Name"]?.ToString() ?? "";
                        long rate = Convert.ToInt64(obj["CurrentRefreshRate"] ?? 0);
                        if (rate > 1) refreshRate = rate + " Hz";
                        driverStatus = obj["Status"]?.ToString() ?? "";
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("WMI display driver query error", ex);
            }

            bool measured = gpu.Length > 0;
            string Known(string v) => string.IsNullOrEmpty(v) ? "Not available" : v;
            gpu = Known(gpu); driverStatus = Known(driverStatus); refreshRate = Known(refreshRate);
            _measuredNotes = string.Format("Display: {0}, GPU: {1}, Driver: {2}, Refresh: {3}", resolution, gpu, driverStatus, refreshRate);

            var rows = new List<KeyValuePair<string, string>>
            {
                KV("Resolution (scaled)", resolution),
                KV("Display adapter", gpu),
                KV("Driver status", driverStatus),
                KV("Refresh rate", refreshRate),
            };

            root.Children.Add(Card("What Windows reports", KeyValue(rows)));
            root.Children.Add(Card("Check by looking",
                Check("Display resolution and aspect ratio are correct"),
                Check("No flicker, stripes or wrong areas"),
                Check("Colours look right and the brightness can be changed")));

            Content = root;
host.SetSuggestion(!measured ? "Windows did not report the display adapter. Judge the screen by looking, or record COULD NOT CHECK."
                : driverStatus == "OK" || driverStatus == "Not available" ? "Tick what you checked, then choose PASS or FAIL." : "Windows reports the display driver as: " + driverStatus + ".",
                !measured || driverStatus == "OK" || driverStatus == "Not available" ? SuggestionKind.Info : SuggestionKind.Bad);
        }
    }

    /// <summary>Mouse: movement and the three buttons. Which device is used does not matter here; the touchpad has its own test.</summary>
    public sealed class SoftwareMouseTestPanel : TestPanelBase
    {
        private readonly Step _move = new Step("Movement"), _left = new Step("Left click"), _right = new Step("Right click"), _middle = new Step("Middle click (if the mouse has one)");
        public override string Instructions => "Move the pointer over the area, then press each mouse button in it.";
        public override string Notes => string.Join(", ", new[] { _move, _left, _right, _middle }.Select(s => s.ToString()));

        public SoftwareMouseTestPanel()
        {
            var area = Area("Move and click here");
            area.MouseMove += (s, e) => Mark(_move);
            area.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left) Mark(_left);
                else if (e.ChangedButton == MouseButton.Right) Mark(_right);
                else if (e.ChangedButton == MouseButton.Middle) Mark(_middle);
            };
            Content = Card("Mouse", Row(_move, _left, _right, _middle), area);
        }

        private void Mark(Step s)
        {
            if (s.Done) return;
            s.Set(true);
            if (_move.Done && _left.Done && _right.Done) Host?.SetSuggestion("Movement, left and right click work. Choose PASS if the mouse also felt normal.", SuggestionKind.Good);
        }
    }

    public sealed class SoftwareScrollTestPanel : TestPanelBase
    {
        private readonly Step _up = new Step("Scroll up"), _down = new Step("Scroll down");
        public override string Instructions => "Point at the area and turn the mouse wheel up and down.";
        public override string Notes => _up + ", " + _down;

        public SoftwareScrollTestPanel()
        {
            var area = Area("Scroll here");
            area.MouseWheel += (s, e) =>
            {
                (e.Delta > 0 ? _up : _down).Set(true);
                if (_up.Done && _down.Done) Host?.SetSuggestion("Scrolling works in both directions.", SuggestionKind.Good);
            };
            Content = Card("Mouse wheel", Row(_up, _down), area);
        }
    }

    /// <summary>Modifier keys together with another key. Every modifier must be seen before PASS is suggested.</summary>
    public sealed class SoftwareHotkeyTestPanel : TestPanelBase
    {
        private readonly Step _ctrl = new Step("Ctrl + a key"), _shift = new Step("Shift + a key"), _alt = new Step("Alt + a key"), _win = new Step("Windows key");
        private readonly HashSet<string> _held = new HashSet<string>();
        private readonly TextBlock _last = T("Nothing pressed yet.", 14, false, "TextMuted");

        public override string Instructions => "Hold Ctrl, Shift and Alt in turn and press a letter each time. Press the Windows key last; press it again to close the Start menu.";
        public override bool CapturesKeys => true;
        public override string Notes => string.Join(", ", new[] { _ctrl, _shift, _alt, _win }.Select(s => s.ToString()));

        public SoftwareHotkeyTestPanel() { Content = Card("Key combinations", Row(_ctrl, _shift, _alt, _win), _last); }

        public override void Attach(TestHostWindow host) { base.Attach(host); host.Deactivated += Released; }
        public override void Detach() { if (Host != null) Host.Deactivated -= Released; }
        private void Released(object sender, System.EventArgs e) => _held.Clear();

        private static string Modifier(int vk) => vk == 0x11 ? "Ctrl" : vk == 0x10 ? "Shift" : vk == 0x12 ? "Alt" : vk == 0x5B || vk == 0x5C ? "Win" : null;

        public override void OnKeyMessage(int message, IntPtr wParam, IntPtr lParam)
        {
            int vk = wParam.ToInt32();
            string modifier = Modifier(vk);
            bool down = message == 0x100 || message == 0x104;
            if (modifier != null)
            {
                if (down) _held.Add(modifier); else _held.Remove(modifier);
                if (modifier == "Win") _win.Set(true);
            }
            if (!down) return;
            if (modifier == null && _held.Contains("Ctrl")) _ctrl.Set(true);
            if (modifier == null && _held.Contains("Shift")) _shift.Set(true);
            if (modifier == null && _held.Contains("Alt")) _alt.Set(true);
            _last.Text = "Last: " + string.Join(" + ", _held.OrderBy(k => k).Concat(modifier == null ? new[] { KeyInterop.KeyFromVirtualKey(vk).ToString() } : new string[0]));
            if (_ctrl.Done && _shift.Done && _alt.Done && _win.Done) Host?.SetSuggestion("All modifier keys work.", SuggestionKind.Good);
        }
    }
}
