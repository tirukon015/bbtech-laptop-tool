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
    /// The tests of a screen as rows of one panel: what it is, the latest result (mark and word), who and when, and one
    /// button. Used by Hardware, Software and QC, so a test looks and works the same everywhere.
    /// </summary>
    public sealed class TestList : UserControl
    {
        private sealed class Row { public TestEntry Entry; public TextBlock Status, Latest; public Button Run, History; }

        private readonly List<Row> _rows = new List<Row>();
        private readonly string _first, _again;

        public TestList(IEnumerable<TestEntry> entries, Action<TestEntry> run, Action<TestEntry> history, string first = "Start", string again = "Test again")
        {
            _first = first; _again = again;
            var sp = new StackPanel();
            foreach (var entry in entries)
            {
                var e = entry;
                var row = new Row { Entry = e };
                var g = new Grid();
                foreach (var w in new[] { new GridLength(32), new GridLength(1.2, GridUnitType.Star), new GridLength(130), new GridLength(1.4, GridUnitType.Star), GridLength.Auto, new GridLength(104) })
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                void Add(FrameworkElement x, int column) { x.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(x, column); g.Children.Add(x); }

                Add(new TextBlock { Text = e.Glyph ?? TestEntry.GlyphFor(e.Kind), FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 16, Foreground = Ui.Res("TextMuted") }, 0);
                var name = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                name.Children.Add(new TextBlock { Text = e.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary") });
                if (!string.IsNullOrEmpty(e.Description)) name.Children.Add(new TextBlock { Text = e.Description, FontSize = 12, Foreground = Ui.Res("TextMuted") });
                Add(name, 1);
                row.Status = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold };
                Add(row.Status, 2);
                row.Latest = new TextBlock { FontSize = 12, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
                Add(row.Latest, 3);
                row.History = new Button { Style = Ui.St("LinkButton"), FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0) };
                AutomationProperties.SetName(row.History, "History of " + e.Title);
                row.History.Click += (s, a) => history?.Invoke(e);
                Add(row.History, 4);
                row.Run = new Button { Content = first, Style = Ui.St("BaseButton") };
                row.Run.Click += (s, a) => run(e);
                Add(row.Run, 5);

                var line = new Border
                {
                    Child = g, Background = Brushes.Transparent, BorderBrush = Ui.Res("CardBorder"), Padding = new Thickness(14, 9, 12, 9),
                    BorderThickness = new Thickness(0, _rows.Count == 0 ? 0 : 1, 0, 0), Cursor = Cursors.Hand,
                };
                line.MouseEnter += (s, a) => line.Background = Ui.Res("NeutralSoft");
                line.MouseLeave += (s, a) => line.Background = Brushes.Transparent;
                // The whole row starts the test; its buttons handle their own clicks.
                line.MouseLeftButtonUp += (s, a) => { if (!a.Handled) run(e); };
                sp.Children.Add(line);
                _rows.Add(row);
            }
            Content = new Border { Style = Ui.St("Card"), Padding = new Thickness(0), Child = sp };
        }

        /// <summary>Shows the latest result per test and returns how many are done, passed and failed.</summary>
        public (int Done, int Passed, int Failed, int Other) Refresh(Func<string, TestResultRecord> latest, Func<string, int> historyCount)
        {
            int done = 0, passed = 0, failed = 0;
            foreach (var row in _rows)
            {
                var r = latest(row.Entry.Id);
                var d = ResultDisplay.For(r?.Status);
                row.Status.Text = d.Text;
                row.Status.Foreground = Ui.Res(d.Tone == "Neutral" ? "TextMuted" : d.Tone + "Brush");
                row.Latest.Text = d.Done ? HistoryWindow.Who(r) + (string.IsNullOrWhiteSpace(r.Comment) ? "" : "  ·  " + r.Comment) : "";
                row.Latest.ToolTip = row.Latest.Text.Length == 0 ? null : row.Latest.Text;
                row.Run.Content = d.Done ? _again : _first;
                AutomationProperties.SetName(row.Run, row.Run.Content + ": " + row.Entry.Title + ", " + d.Word);
                int n = historyCount?.Invoke(row.Entry.Id) ?? 0;
                row.History.Content = "History (" + n + ")";
                row.History.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;   // one result is already in the row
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
        public static string Who(TestResultRecord r)
        {
            var at = r.CompletedAt ?? r.StartedAt;
            return (string.IsNullOrEmpty(r.OperatorName) ? "Not recorded" : r.OperatorName) + (at.HasValue ? ", " + DisplayFormat.DateTime(at.Value) : "");
        }

        private readonly StackPanel _rows = new StackPanel();
        private readonly TextBlock _count = Ui.Text("", 13, false, "TextMuted");
        private readonly Func<List<TestResultRecord>> _read;
        private readonly Func<Window, TestResultRecord, bool> _delete;

        /// <param name="delete">Deletes a wrong record after the technician unlock; offered only to operators who may delete.</param>
        public HistoryWindow(Window owner, string title, Func<List<TestResultRecord>> read, Func<Window, TestResultRecord, bool> delete = null)
        {
            _read = read;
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
            foreach (var r in list)
            {
                var d = ResultDisplay.For(r.Status);
                var g = new Grid();
                foreach (var w in new[] { new GridLength(130), new GridLength(several ? 130 : 0), new GridLength(130), new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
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
                Add((string.IsNullOrEmpty(r.OperatorName) ? "Not recorded" : r.OperatorName) + (string.IsNullOrWhiteSpace(r.Comment) ? "" : "\n" + r.Comment), 3, false, "TextPrimary");
                if (_delete != null)
                {
                    var record = r;
                    var del = new Button { Content = "Delete…", Style = Ui.St("LinkButton"), Foreground = Ui.Res("FailBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Top };
                    AutomationProperties.SetName(del, "Delete this " + (r.TestName ?? r.TestId) + " record");
                    del.Click += (s, e) => { if (_delete(this, record)) Fill(); };
                    Grid.SetColumn(del, 4);
                    g.Children.Add(del);
                }
                rows.Children.Add(new Border { Child = g, Padding = new Thickness(0, 8, 0, 8), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1) });
            }
        }
    }
}
