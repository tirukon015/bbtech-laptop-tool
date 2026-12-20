using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Testing;

namespace BBTech.LaptopTool.UI.Tests
{
    /// <summary>Base class for the test panels shown inside <see cref="TestHostWindow"/>.</summary>
    public abstract class TestPanelBase : UserControl
    {
        protected TestHostWindow Host { get; private set; }
        private readonly List<CheckBox> _checklist = new List<CheckBox>();

        public abstract string Instructions { get; }
        public virtual bool PreferMaximized => false;
        public virtual bool AllowComment => true;

        /// <summary>Evidence recorded with the result (e.g. "84/84 keys").</summary>
        public virtual string Notes => ChecklistNotes();

        /// <summary>
        /// 2.11: facts recorded with the result as "key=value" lines (the layout used, the device that was plugged in…),
        /// shown under "View more details". Only what was really read or done; null when the panel has none.
        /// </summary>
        public virtual string Evidence => null;

        /// <summary>Why PASS is not allowed (a measured result the technician cannot override), or null.</summary>
        public virtual string PassBlockedReason => null;

        /// <summary>Why <paramref name="state"/> may not be recorded (a measured test whose result is known), or null.</summary>
        public virtual string BlockedReason(TestState state) => state == TestState.Pass ? PassBlockedReason : null;

        /// <summary>What the technician should know before recording <paramref name="state"/> (they may still go on), or null.</summary>
        public virtual string ConfirmReason(TestState state) => null;

        /// <summary>True for keyboard tests: keys go to <see cref="OnKeyMessage"/> and to nothing else.</summary>
        public virtual bool CapturesKeys => false;
        /// <summary>One key message (WM_KEYDOWN, WM_KEYUP, WM_SYSKEYDOWN or WM_SYSKEYUP).</summary>
        public virtual void OnKeyMessage(int message, IntPtr wParam, IntPtr lParam) { }

        public virtual void Attach(TestHostWindow host) { Host = host; }
        public virtual void Detach() { }

        protected void Ui(Action a)
        {
            if (Dispatcher.CheckAccess()) a();
            else Dispatcher.BeginInvoke(a);
        }

        // ---- small UI builders (keeps panels compact and consistent) ----

        protected static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

        protected static TextBlock T(string text, double size = 14, bool bold = false, string brush = "TextPrimary")
            => new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Res(brush), TextWrapping = TextWrapping.Wrap };

        protected static Button B(string text, RoutedEventHandler click, string style = "BaseButton")
        {
            var b = new Button { Content = text, Style = (Style)Application.Current.FindResource(style), Margin = new Thickness(0, 0, 8, 8) };
            if (click != null) b.Click += click;
            return b;
        }

        protected static Border Card(string title, params UIElement[] children)
        {
            var sp = new StackPanel();
            if (!string.IsNullOrEmpty(title)) sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Foreground = Res("TextPrimary") });
            foreach (var c in children) if (c != null) sp.Children.Add(c);
            return new Border { Style = (Style)Application.Current.FindResource("Card"), Child = sp, Margin = new Thickness(0, 0, 0, 12) };
        }

        protected static WrapPanel Row(params UIElement[] children)
        {
            var w = new WrapPanel();
            foreach (var c in children) w.Children.Add(c);
            return w;
        }

        protected static Grid KeyValue(IEnumerable<KeyValuePair<string, string>> rows)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int i = 0;
            foreach (var kv in rows.Where(r => !string.IsNullOrEmpty(r.Value)))
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = T(kv.Key, 13, false, "TextMuted"); k.Margin = new Thickness(0, 3, 0, 3);
                var v = T(kv.Value, 13); v.Margin = new Thickness(0, 3, 0, 3);
                Grid.SetRow(k, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                g.Children.Add(k); g.Children.Add(v);
                i++;
            }
            return g;
        }

        /// <summary>One thing to try: a mark and a word, so the state never depends on the colour alone.</summary>
        protected sealed class Step : Border
        {
            private readonly TextBlock _mark = new TextBlock { FontSize = 14, Width = 22, FontWeight = FontWeights.SemiBold };
            private readonly string _label;
            public bool Done { get; private set; }
            public Step(string label)
            {
                _label = label;
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(_mark);
                sp.Children.Add(T(label, 13));
                Child = sp;
                Margin = new Thickness(0, 0, 24, 8);
                Set(false);
            }
            public void Set(bool done)
            {
                Done = done;
                _mark.Text = done ? "✓" : "○";
                _mark.Foreground = Res(done ? "PassBrush" : "TextMuted");
                System.Windows.Automation.AutomationProperties.SetName(this, _label + (done ? ", done" : ", not done"));
            }
            public override string ToString() => _label + ": " + (Done ? "OK" : "not done");
        }

        /// <summary>The area in which mouse actions are tried.</summary>
        protected static Border Area(string text) => new Border
        {
            Height = 220, Background = Res("NeutralSoft"), BorderBrush = Res("CardBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Child = new TextBlock { Text = text, FontSize = 13, Foreground = Res("TextMuted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        protected static KeyValuePair<string, string> KV(string k, string v) => new KeyValuePair<string, string>(k, v);

        /// <summary>Operator checklist item; ticked items are included in the notes.</summary>
        protected CheckBox Check(string text)
        {
            var c = new CheckBox { Content = text, FontSize = 14, Margin = new Thickness(0, 5, 0, 5) };
            _checklist.Add(c);
            return c;
        }

        protected string ChecklistNotes()
        {
            if (_checklist.Count == 0) return "";
            var ok = _checklist.Where(c => c.IsChecked == true).Select(c => c.Content.ToString()).ToList();
            var missing = _checklist.Where(c => c.IsChecked != true).Select(c => c.Content.ToString()).ToList();
            string s = "Confirmed: " + (ok.Count > 0 ? string.Join(", ", ok) : "none");
            if (missing.Count > 0) s += "; not confirmed: " + string.Join(", ", missing);
            return s;
        }

        protected static string Join(params string[] parts) => string.Join("; ", parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    public static class TestPanelFactory
    {
        public static TestPanelBase Create(HardwareTest kind)
        {
            switch (kind)
            {
                case HardwareTest.Display: return new DisplayTestPanel();
                case HardwareTest.ScreenColour: return new ScreenColourTestPanel();
                case HardwareTest.Keyboard: return new KeyboardTestPanel();
                case HardwareTest.Touchpad: return new TouchpadTestPanel();
                case HardwareTest.Speaker: return new AudioOutputTestPanel(headphones: false);
                case HardwareTest.Headphone: return new AudioOutputTestPanel(headphones: true);
                case HardwareTest.Microphone: return new MicrophoneTestPanel();
                case HardwareTest.Camera: return new CameraTestPanel();
                case HardwareTest.Usb: return new UsbTestPanel();
                case HardwareTest.WiFi: return new WifiTestPanel();
                case HardwareTest.Bluetooth: return new BluetoothTestPanel();
                case HardwareTest.Battery: return new BatteryTestPanel();
                case HardwareTest.Storage: return new StorageTestPanel();
                case HardwareTest.Ram: return new RamTestPanel();
                case HardwareTest.PhysicalInspection: return new PhysicalInspectionTestPanel();
                case HardwareTest.OtherInspection: return new OtherInspectionTestPanel();
                case HardwareTest.SoftwareDisplay: return new SoftwareDisplayTestPanel();
                case HardwareTest.SoftwareKeyboard: return new KeyboardTestPanel();
                case HardwareTest.SoftwareMouse: return new SoftwareMouseTestPanel();
                case HardwareTest.SoftwareScroll: return new SoftwareScrollTestPanel();
                case HardwareTest.SoftwareHotkeys: return new SoftwareHotkeyTestPanel();
                case HardwareTest.SoftwareTouchpad: return new TouchpadTestPanel();
                // Same physical checks, reused (no duplicate implementations):
                case HardwareTest.Mouse: return new SoftwareMouseTestPanel();
                case HardwareTest.SoftwareAudio: return new AudioOutputTestPanel(headphones: false);
                case HardwareTest.SoftwareMicrophone: return new MicrophoneTestPanel();
                case HardwareTest.SoftwareCamera: return new CameraTestPanel();
                case HardwareTest.SoftwareDrivers: return new SoftwareDriversTestPanel();
                default:
                    if (kind >= HardwareTest.QcWindows) return new ChecklistTestPanel(kind); // QC confirmations + delivery checklist
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
    }
}
