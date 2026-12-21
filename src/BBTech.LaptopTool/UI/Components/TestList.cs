using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI.Components
{
    public sealed class TestEntry
    {
        public HardwareTest Kind { get; set; }
        public string Title { get; set; }
        public string Glyph { get; set; }
        public string Description { get; set; }
        public string Id => Kind.ToString();

        /// <summary>
        /// 2.13: the colour of a test's icon tile, the same in the light and the dark theme (the icon itself is white).
        /// These are the colours of release 2.2.0 (its Hardware screen), brought back after 2.3.0 made every icon grey.
        /// A test that exists on several screens has one colour everywhere; the Software and QC checks that 2.2.0 drew
        /// in grey take a colour of the same set.
        /// </summary>
        public static string ToneFor(HardwareTest kind)
        {
            switch (kind)
            {
                case HardwareTest.Keyboard: case HardwareTest.SoftwareKeyboard: case HardwareTest.SoftwareHotkeys: return "#2563EB";
                case HardwareTest.Touchpad: case HardwareTest.SoftwareTouchpad: return "#7C3AED";
                case HardwareTest.Display: case HardwareTest.SoftwareDisplay: return "#0891B2";
                case HardwareTest.ScreenColour: return "#DB2777";
                case HardwareTest.Battery: return "#16A34A";
                case HardwareTest.Storage: return "#D97706";
                case HardwareTest.Camera: case HardwareTest.SoftwareCamera: return "#0F766E";
                case HardwareTest.Microphone: case HardwareTest.SoftwareMicrophone: return "#9333EA";
                case HardwareTest.Speaker: case HardwareTest.SoftwareAudio: return "#EA580C";
                case HardwareTest.WiFi: return "#0284C7";
                case HardwareTest.Usb: return "#475569";
                case HardwareTest.Ram: return "#4F46E5";
                case HardwareTest.Headphone: return "#C2410C";
                case HardwareTest.Bluetooth: return "#1D4ED8";
                case HardwareTest.Mouse: case HardwareTest.SoftwareMouse: case HardwareTest.SoftwareScroll: return "#64748B";
                case HardwareTest.PhysicalInspection: return "#78716C";
                case HardwareTest.OtherInspection: return "#6B7280";
                case HardwareTest.SoftwareDrivers: return "#0F766E";
                case HardwareTest.QcWindows: return "#0284C7";
                case HardwareTest.QcSoftware: return "#4F46E5";
                case HardwareTest.QcActivation: return "#16A34A";
                case HardwareTest.QcAccessories: return "#D97706";
                case HardwareTest.QcOverall: return "#2563EB";
                default: return "#64748B";
            }
        }

        /// <summary>One icon per test, the same on every screen (Segoe MDL2 Assets).</summary>
        public static string GlyphFor(HardwareTest kind)
        {
            switch (kind)
            {
                case HardwareTest.Keyboard: case HardwareTest.SoftwareKeyboard: case HardwareTest.SoftwareHotkeys: return "";
                case HardwareTest.Touchpad: case HardwareTest.SoftwareTouchpad: return "";
                case HardwareTest.Display: case HardwareTest.SoftwareDisplay: return "";
                case HardwareTest.ScreenColour: return "";
                case HardwareTest.Battery: return "";
                case HardwareTest.Storage: return "";
                case HardwareTest.Camera: case HardwareTest.SoftwareCamera: return "";
                case HardwareTest.Microphone: case HardwareTest.SoftwareMicrophone: return "";
                case HardwareTest.Speaker: case HardwareTest.SoftwareAudio: return "";
                case HardwareTest.Headphone: return "";
                case HardwareTest.WiFi: return "";
                case HardwareTest.Bluetooth: return "";
                case HardwareTest.Usb: return "";
                case HardwareTest.Ram: return "";
                case HardwareTest.Mouse: case HardwareTest.SoftwareMouse: case HardwareTest.SoftwareScroll: return "";
                case HardwareTest.SoftwareDrivers: return "";
                case HardwareTest.PhysicalInspection: return "";
                case HardwareTest.QcWindows: return "";
                case HardwareTest.QcSoftware: return "";
                case HardwareTest.QcActivation: return "";
                case HardwareTest.QcAccessories: return "";
                case HardwareTest.QcOverall: return "";
                default: return "";
            }
        }
    }

    /// <summary>
    /// The tests of a screen as a grid of tiles: what it is, the latest result (mark and word), who and when. The whole
    /// tile starts the test. Used by Hardware, Software and QC, so a test looks and works the same everywhere.
    /// </summary>
    public sealed class TestList : UserControl
    {
        private sealed class Row { public TestEntry Entry; public TextBlock Status, Latest, Action, Mark; public Border Badge; public Button Run, History, Details; public TestResultRecord Record; }

        /// <summary>
        /// 2.11: the laptop's records. When set, each tile names the employee who actually performed the test and offers
        /// "Details" (tester, employee ID, department, time, result and what was recorded with it).
        /// </summary>
        public BBTech.LaptopTool.Services.InspectionManager Manager { get; set; }

        private const double TileWidth = 250;
        private readonly List<Row> _rows = new List<Row>();
        private readonly string _first, _again;
        private readonly System.Windows.Controls.Primitives.UniformGrid _grid = new System.Windows.Controls.Primitives.UniformGrid { Margin = new Thickness(-6, 0, -6, 0), VerticalAlignment = VerticalAlignment.Top };

        public TestList(IEnumerable<TestEntry> entries, Action<TestEntry> run, Action<TestEntry> history, string first = "Start", string again = "Test again")
        {
            _first = first; _again = again;
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            foreach (var entry in entries)
            {
                var e = entry;
                var row = new Row { Entry = e };
                var body = new DockPanel { LastChildFill = true };

                var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
                DockPanel.SetDock(foot, Dock.Bottom);
                row.Action = new TextBlock { Text = first, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("AccentText"), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(row.Action, Dock.Right);
                foot.Children.Add(row.Action);
                // The result as a soft coloured pill (2.2.0): green passed, red failed, amber warning, grey not tested.
                row.Status = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                row.Badge = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0), Background = Ui.Res("NeutralSoft") };
                // the state's small icon (icon font) and its word
                row.Mark = new TextBlock { FontFamily = icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0) };
                var state = new DockPanel();
                DockPanel.SetDock(row.Mark, Dock.Left);
                state.Children.Add(row.Mark); state.Children.Add(row.Status);
                row.Badge.Child = state;
                foot.Children.Add(row.Badge);
                body.Children.Add(foot);

                var top = new StackPanel();
                var head = new DockPanel();
                row.History = new Button { Style = Ui.St("LinkButton"), FontSize = 12, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(4, 0, 0, 0) };
                AutomationProperties.SetName(row.History, "History of " + e.Title);
                row.History.Click += (s, a) => { a.Handled = true; history?.Invoke(e); };
                DockPanel.SetDock(row.History, Dock.Right);
                head.Children.Add(row.History);
                row.Details = new Button { Style = Ui.St("LinkButton"), FontSize = 12, Content = "Details", Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(4, 0, 0, 0),
                    ToolTip = "View more details: who tested, employee ID, department, time and what was recorded" };
                AutomationProperties.SetName(row.Details, "View more details of " + e.Title);
                row.Details.Click += (s, a) =>
                {
                    a.Handled = true;
                    if (row.Record != null && Manager != null) new TestDetailsWindow(Window.GetWindow(this), row.Record, Manager.TesterOf(row.Record), Manager.Device).ShowDialog();
                };
                DockPanel.SetDock(row.Details, Dock.Right);
                head.Children.Add(row.Details);
                head.Children.Add(new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(TestEntry.ToneFor(e.Kind))),
                    Child = new TextBlock { Text = e.Glyph ?? TestEntry.GlyphFor(e.Kind), FontFamily = icons, FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
                top.Children.Add(head);
                top.Children.Add(new TextBlock { Text = e.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), Margin = new Thickness(0, 12, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrEmpty(e.Description))
                    top.Children.Add(new TextBlock { Text = e.Description, FontSize = 12, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                row.Latest = new TextBlock { FontSize = 12, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
                top.Children.Add(row.Latest);
                body.Children.Add(top);

                row.Run = new Button { Content = body, Style = Ui.St("TileButton"), Margin = new Thickness(6), Padding = new Thickness(16), MinHeight = 148 };
                row.Run.Click += (s, a) => run(e);
                _grid.Children.Add(row.Run);
                _rows.Add(row);
            }
            Content = _grid;
            SizeChanged += (s, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };
            Fit(1100);
        }

        /// <summary>As many equal columns as fit; one column on a very narrow window.</summary>
        private void Fit(double width)
        {
            int columns = Math.Max(1, Math.Min(Math.Max(1, _rows.Count), (int)((width + 12) / TileWidth)));
            if (_grid.Columns != columns) _grid.Columns = columns;
        }

        /// <summary>Shows the latest result per test and returns how many are done, passed and failed.</summary>
        public (int Done, int Passed, int Failed, int Other) Refresh(Func<string, TestResultRecord> latest, Func<string, int> historyCount)
        {
            int done = 0, passed = 0, failed = 0;
            var tester = Manager?.TesterLookup();
            foreach (var row in _rows)
            {
                var r = latest(row.Entry.Id);
                var d = ResultDisplay.For(r?.Status);
                row.Record = d.Done ? r : null;
                row.Details.Visibility = d.Done && Manager != null ? Visibility.Visible : Visibility.Collapsed;
                // "Pass (Riyad)": the employee who actually performed this test, not whoever is looking at it now.
                var by = d.Done && tester != null ? tester(r) : null;
                row.Status.Text = d.Word + (by == null ? "" : " (" + TesterAttribution.Short(by) + ")");
                row.Mark.Text = r == null || !d.Done ? Ui.StateGlyph("Neutral") : d.Tone == "Neutral" ? (string.Equals(r.Status, "SKIPPED", StringComparison.OrdinalIgnoreCase) ? "\uE738" : "\uE897") : Ui.StateGlyph(d.Tone);
                row.Mark.Foreground = Ui.Res(d.Tone + "Brush");
                row.Status.TextTrimming = TextTrimming.CharacterEllipsis;
                row.Status.ToolTip = by == null ? null : by.Known ? "Tested by " + by.Name + (by.EmployeeRef.Length > 0 ? " (" + by.EmployeeRef + ")" : "") + ", " + by.Department
                    : "The tester's name is chosen when the inspection is saved.";
                row.Status.Foreground = Ui.Res(d.Tone + "Brush");
                row.Badge.Background = Ui.Res(d.Tone + "Soft");
                row.Latest.Text = d.Done ? HistoryWindow.Who(r, by) + (string.IsNullOrWhiteSpace(r.Comment) ? "" : "  ·  " + r.Comment) : "";
                row.Latest.ToolTip = row.Latest.Text.Length == 0 ? null : row.Latest.Text;
                row.Latest.Visibility = row.Latest.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                row.Action.Text = d.Done ? _again : _first;
                AutomationProperties.SetName(row.Run, row.Action.Text + ": " + row.Entry.Title + ", " + d.Word);
                int n = historyCount?.Invoke(row.Entry.Id) ?? 0;
                row.History.Content = "History (" + n + ")";
                row.History.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;   // one result is already on the tile
                if (!d.Done) continue;
                done++;
                if (r.Status == "PASS") passed++; else if (r.Status == "FAIL") failed++;
            }
            return (done, passed, failed, done - passed - failed);
        }

        public static string Summary((int Done, int Passed, int Failed, int Other) c, int total) =>
            c.Done + " of " + total + " done" + (c.Done == 0 ? "" : "  ·  " + c.Passed + " passed, " + c.Failed + " failed" + (c.Other > 0 ? ", " + c.Other + " other" : ""));
    }

    /// <summary>Every stored run of one test, or of all tests of a department, newest first.</summary>
    public sealed class HistoryWindow : Window
    {
        /// <param name="tester">The employee who performed it, when looked up; otherwise the session the record was made in.</param>
        public static string Who(TestResultRecord r, TesterInfo tester = null)
        {
            var at = r.CompletedAt ?? r.StartedAt;
            string name = tester != null ? (tester.Known ? tester.Name : "") : string.IsNullOrEmpty(r.OperatorName) ? "Not recorded" : r.OperatorName;
            return name + (at.HasValue ? (name.Length > 0 ? ", " : "") + DisplayFormat.DateTime(at.Value) : "");
        }

        private readonly StackPanel _rows = new StackPanel();
        private readonly TextBlock _count = Ui.Text("", 13, false, "TextMuted");
        private readonly Func<List<TestResultRecord>> _read;
        private readonly Func<Window, TestResultRecord, bool> _delete;

        /// <param name="delete">Deletes a wrong record after the technician unlock; offered only to operators who may delete.</param>
        private readonly Func<Func<TestResultRecord, TesterInfo>> _testers;
        private readonly Action<Window, TestResultRecord> _details;
        /// <param name="testers">Looks up who performed a record (read again after a delete); null shows the session name as before.</param>
        public HistoryWindow(Window owner, string title, Func<List<TestResultRecord>> read, Func<Window, TestResultRecord, bool> delete = null,
            Func<Func<TestResultRecord, TesterInfo>> testers = null, Action<Window, TestResultRecord> details = null)
        {
            _read = read;
            _testers = testers; _details = details;
            _delete = delete != null && BBTech.LaptopTool.Services.SettingsService.Store.CurrentOperator?.CanDeleteRecords == true ? delete : null;
            Title = title;
            Owner = owner;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = Ui.Res("AppBackground");
            Foreground = Ui.Res("TextPrimary");
            MinWidth = 560; MinHeight = 320;
            MainWindow.FitToScreen(this, 900, 620);

            var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = title, Style = Ui.St("H1") });
            head.Children.Add(_count);
            DockPanel.SetDock(head, Dock.Top);
            var close = new Button { Content = "Close", Style = Ui.St("BaseButton"), MinWidth = 100, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(head);
            root.Children.Add(close);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows });
            Content = root;
            Fill();
        }

        private void Fill()
        {
            var list = (_read() ?? new List<TestResultRecord>()).Where(r => r != null).OrderByDescending(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).ToList();
            var rows = _rows;
            rows.Children.Clear();
            _count.Text = list.Count + (list.Count == 1 ? " record" : " records") + ", newest first.";
            if (list.Count == 0) rows.Children.Add(Ui.Text("Nothing has been recorded for this laptop yet.", 13, false, "TextMuted"));
            bool several = list.Select(r => r.TestId).Distinct().Count() > 1;
            var tester = _testers?.Invoke();
            foreach (var r in list)
            {
                var d = ResultDisplay.For(r.Status);
                var g = new Grid();
                foreach (var w in new[] { new GridLength(130), new GridLength(several ? 130 : 0), new GridLength(130), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                void Add(string text, int column, bool bold, string brush)
                {
                    var t = Ui.Text(text, 13, bold, brush);
                    t.Margin = new Thickness(0, 0, 10, 0);
                    Grid.SetColumn(t, column);
                    g.Children.Add(t);
                }
                var at = r.CompletedAt ?? r.StartedAt;
                Add(at.HasValue ? DisplayFormat.DateTime(at.Value) : "", 0, false, "TextMuted");
                if (several) Add(r.TestName ?? r.TestId, 1, true, "TextPrimary");
                Add(d.Text, 2, true, d.Tone == "Neutral" ? "TextMuted" : d.Tone + "Brush");
                var by = tester?.Invoke(r);
                string who = by == null ? (string.IsNullOrEmpty(r.OperatorName) ? "Not recorded" : r.OperatorName)
                           : by.Known ? by.Name + (by.EmployeeRef.Length > 0 ? " (" + by.EmployeeRef + ")" : "") : "Not saved under a name yet";
                Add(who + (string.IsNullOrWhiteSpace(r.Comment) ? "" : "\n" + r.Comment), 3, false, "TextPrimary");
                if (_details != null)
                {
                    var record = r;
                    var more = new Button { Content = "Details", Style = Ui.St("LinkButton"), FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
                    AutomationProperties.SetName(more, "View more details of this " + (r.TestName ?? r.TestId) + " record");
                    more.Click += (s, e) => _details(this, record);
                    Grid.SetColumn(more, 4);
                    g.Children.Add(more);
                }
                if (_delete != null)
                {
                    var record = r;
                    var del = new Button { Content = "Delete…", Style = Ui.St("LinkButton"), Foreground = Ui.Res("FailBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Top };
                    AutomationProperties.SetName(del, "Delete this " + (r.TestName ?? r.TestId) + " record");
                    del.Click += (s, e) => { if (_delete(this, record)) Fill(); };
                    Grid.SetColumn(del, 5);
                    g.Children.Add(del);
                }
                rows.Children.Add(new Border { Child = g, Padding = new Thickness(0, 8, 0, 8), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1) });
            }
        }
    }
}
