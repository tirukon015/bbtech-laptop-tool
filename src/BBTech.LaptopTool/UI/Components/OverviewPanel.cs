using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BBTech.Core.Models;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI.Components
{
    /// <summary>
    /// This laptop's specification, above every work screen: one line, opened on request; the choice is remembered. The rows come
    /// from <see cref="HardwareOverview"/>, so a value the laptop does not report reads "Not available".
    /// </summary>
    public sealed class OverviewPanel : UserControl
    {
        private const double ColumnWidth = 290;

        private readonly TextBlock _title = Ui.Text("Reading this laptop's hardware…", 15, true);
        private readonly TextBlock _summary = Ui.Text("", 12, false, "TextMuted");
        private readonly UniformGrid _columns = new UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 0) };
        private readonly ScrollViewer _scroll;
        private readonly Button _toggle, _copySerial, _copyAll, _rescan;
        private readonly Func<Task> _rescanned;
        private HardwareOverview _overview;
        private bool _expanded = SettingsService.Store.Settings.SpecsCollapsed == false;   // one line unless the employee opened it

        public OverviewPanel(Func<Task> rescanned)
        {
            _rescanned = rescanned;
            _title.Margin = new Thickness(0);
            _summary.Margin = new Thickness(0, 2, 0, 0);
            _summary.TextTrimming = TextTrimming.CharacterEllipsis;
            _summary.TextWrapping = TextWrapping.NoWrap;

            _copySerial = Action("Copy serial", "Copy the serial number", () => Copy(_overview?.Serial, _copySerial));
            _copyAll = Action("Copy all", "Copy the whole specification as text", () => Copy(_overview?.ToText(), _copyAll));
            _rescan = Action("Rescan", "Read the hardware again", Rescan);
            _toggle = Action("", "Show or hide the specification", () => { _expanded = !_expanded; Remember(); ShowState(); });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            foreach (var b in new[] { _copySerial, _copyAll, _rescan, _toggle }) actions.Children.Add(b);
            DockPanel.SetDock(actions, Dock.Right);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(_title);
            names.Children.Add(_summary);
            var head = new DockPanel();
            head.Children.Add(actions);
            head.Children.Add(names);

            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _columns, MaxHeight = 300 };
            var body = new StackPanel();
            body.Children.Add(head);
            body.Children.Add(_scroll);
            Content = new Border { Background = Ui.Res("CardBackground"), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(24, 8, 24, 8), Child = body };

            SizeChanged += (s, e) => { if (e.WidthChanged) Layout(); };
            // Subscribed only while on screen, so a closed window is not kept alive by the static event.
            Loaded += (s, e) => { DetectionSession.Changed -= OnDetected; DetectionSession.Changed += OnDetected; Show(DetectionSession.Current); };
            Unloaded += (s, e) => DetectionSession.Changed -= OnDetected;
            ShowState();
        }

        /// <summary>At most this much of the window; the rest scrolls, so the tests below stay visible.</summary>
        public double MaxSpecsHeight { set => _scroll.MaxHeight = Math.Max(120, value); }

        private static Button Action(string text, string tip, Action click)
        {
            var b = new Button { Content = text, Style = Ui.St("LinkButton"), ToolTip = tip, FontSize = 12 };
            b.Click += (s, e) => click();
            return b;
        }

        private void OnDetected() => Dispatcher.BeginInvoke(new Action(() => Show(DetectionSession.Current)));

        private void Show(DetectionResult d)
        {
            if (d == null) { _copySerial.IsEnabled = _copyAll.IsEnabled = false; return; }
            _overview = HardwareOverview.Build(d);
            _title.Text = _overview.Title;
            _summary.Text = _overview.Summary;
            _summary.ToolTip = _overview.Summary;
            _copySerial.IsEnabled = _overview.Serial != null;
            _copyAll.IsEnabled = true;
            Layout();
        }

        private void ShowState()
        {
            _scroll.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
            _toggle.Content = _expanded ? "Hide details" : "Show details";
            AutomationProperties.SetName(_toggle, _expanded ? "Hide the specification" : "Show the specification");
        }

        private void Remember()
        {
            try { SettingsService.Store.Settings.SpecsCollapsed = !_expanded; SettingsService.Store.Save(); }
            catch (Exception ex) { AppLog.Warn("The specification panel's state was not remembered: " + ex.Message); }
        }

        /// <summary>Spreads the groups over as many columns as fit, always adding to the shortest one.</summary>
        private void Layout()
        {
            _columns.Children.Clear();
            if (_overview == null) return;
            int count = Math.Max(1, Math.Min(5, (int)((ActualWidth - 48) / ColumnWidth)));
            var columns = Enumerable.Range(0, count).Select(i => new StackPanel { Margin = new Thickness(0, 0, i == count - 1 ? 0 : 24, 0) }).ToList();
            var heights = new int[count];
            foreach (var g in _overview.Groups)
            {
                int c = Array.IndexOf(heights, heights.Min());
                columns[c].Children.Add(Group(g));
                heights[c] += g.Rows.Count + 2;
            }
            _columns.Columns = count;
            foreach (var c in columns) _columns.Children.Add(c);
        }

        private static UIElement Group(OverviewGroup g)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            void Add(UIElement e, int row, int column, int span = 1) { Grid.SetRow(e, row); Grid.SetColumn(e, column); Grid.SetColumnSpan(e, span); grid.Children.Add(e); }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var title = Ui.Text(g.Title, 12, true);
            title.Margin = new Thickness(0, 0, 0, 3);
            Add(title, 0, 0, 2);
            for (int i = 0; i < g.Rows.Count; i++)
            {
                var r = g.Rows[i];
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = Ui.Text(r.Label, 12, false, "TextMuted");
                label.Margin = new Thickness(0, 1, 8, 1);
                var value = Ui.Text(r.Value, 12, false, r.Available ? "TextPrimary" : "TextMuted");
                value.Margin = new Thickness(0, 1, 0, 1);
                Add(label, i + 1, 0);
                Add(value, i + 1, 1);
            }
            return grid;
        }

        private static async void Copy(string text, Button b)
        {
            if (string.IsNullOrEmpty(text)) return;
            object was = b.Content;
            try { Clipboard.SetDataObject(text, true); b.Content = "Copied"; }
            catch (Exception ex) { AppLog.Warn("Clipboard not available: " + ex.Message); b.Content = "Not copied"; }   // another program holds it
            b.IsEnabled = false;
            await Task.Delay(1500);
            b.Content = was;
            b.IsEnabled = true;
        }

        private async void Rescan()
        {
            _rescan.IsEnabled = false;
            _rescan.Content = "Reading…";
            try { await DetectionSession.RescanAsync(); await _rescanned(); }
            catch (Exception ex)
            {
                AppLog.Error("Rescan failed", ex);
                Dialogs.Info(Window.GetWindow(this), "Rescan", "The hardware could not be read again. The values shown are from the last scan.");
            }
            finally { _rescan.IsEnabled = true; _rescan.Content = "Rescan"; }
        }
    }

    /// <summary>A work screen that can read this laptop and its records again (after Rescan).</summary>
    public interface IReloadable { Task ReloadAsync(); }
}
