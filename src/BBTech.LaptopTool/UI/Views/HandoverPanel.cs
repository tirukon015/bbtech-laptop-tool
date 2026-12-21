using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// 2.11: which department holds the laptop now, and the two handover actions: forward to the next department,
    /// and (below it) back to any department that has to look at the laptop again. Also "Report issue".
    /// One record is added per action; earlier results are never changed.
    /// </summary>
    public sealed class HandoverPanel : Border
    {
        private readonly InspectionManager _mgr;
        private readonly string _department;
        private readonly Action _changed;
        private static FontFamily Icons => (FontFamily)Application.Current.FindResource("IconFont");

        public HandoverPanel(InspectionManager mgr, string department, Action changed)
        {
            _mgr = mgr; _department = department; _changed = changed;
            Margin = new Thickness(0, 10, 0, 0);
            Padding = new Thickness(0, 10, 0, 0);
            BorderBrush = Ui.Res("BorderSubtle");
            BorderThickness = new Thickness(0, 1, 0, 0);
        }

        private static UIElement IconText(string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            sp.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap });
            return sp;
        }

        private static string When(DateTime? t) => t.HasValue ? t.Value.ToString(t.Value.Date == DateTime.Today ? "HH:mm" : "dd MMM HH:mm") : "";

        /// <summary>Text for one department that was opened again: who returned it and why; the earlier save is named too.</summary>
        internal static string ReopenedText(DepartmentProgress d)
        {
            var r = d.Reopened;
            return "Returned by " + (r.InitiatedBy.Length > 0 ? r.InitiatedBy : "another department") + " (" + r.From + "), " + When(r.At) +
                   (r.Reason.Length > 0 ? ": " + r.Reason : "") + (r.Related.Length > 0 ? " [" + r.Related + "]" : "");
        }

        public void Refresh(InspectionSession session)
        {
            Child = null;
            if (!_mgr.CanSave || SettingsService.Store.InGeneralTesting) { Visibility = Visibility.Collapsed; return; }   // General Testing has no departments
            Visibility = Visibility.Visible;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // ---- who has the laptop now
            var with = session.Responsible;
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = "\uE77B", FontFamily = Icons, FontSize = 14, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            line.Children.Add(new TextBlock { Text = "Now with " + with.Department + (with.Person.Length > 0 ? "  ·  " + with.Person : ""), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary") });
            left.Children.Add(line);
            string sub = with.Transfer == null ? "No handover recorded in this inspection yet."
                : (with.Transfer.IsBackward ? "Returned" : "Handed over") + " by " + with.Transfer.InitiatedBy + " (" + with.Transfer.From + "), " + When(with.Transfer.At) +
                  (with.Transfer.Reason.Length > 0 ? ": " + with.Transfer.Reason : "");
            left.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 2, 12, 0) });
            var mine = session.Departments.FirstOrDefault(d => string.Equals(d.Department, _department, StringComparison.OrdinalIgnoreCase));
            if (mine?.Reopened != null)
                left.Children.Add(LifecyclePanel.Banner("Warn", "\uE7BA", _department + " is open again. " + ReopenedText(mine),
                    "The earlier work" + (string.IsNullOrEmpty(mine.CompletedBy) ? "" : " by " + mine.CompletedBy) + " is kept. Test again what is needed, then save: that is recorded as a new revision."));
            AutomationProperties.SetName(left, "Now with " + with.Department + ". " + sub);
            grid.Children.Add(left);

            // ---- the actions in one aligned row: forward (the main one), back or across, report
            var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            string next = DepartmentTransfers.Next(_department);
            if (next != null)
            {
                var forward = new Button { Style = Ui.St("PrimaryButton"), Content = IconText("\uE72A", "Hand over to " + next), MinHeight = 34, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 3, 0, 3),
                    ToolTip = "This department's work is done: the laptop goes to " + next + "." };
                forward.Click += (s, e) => Ask(next);
                actions.Children.Add(forward);
            }
            var back = new Button { Style = Ui.St("BaseButton"), Content = IconText("\uE72B", "Send back or transfer"), MinHeight = 34, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 3, 0, 3),
                ToolTip = "A problem was found: return the laptop to an earlier department, or pass it to any other department. Their finished work opens again." };
            back.Click += (s, e) => Ask(null);
            actions.Children.Add(back);
            var issue = new Button { Style = Ui.St("BaseButton"), Content = IconText("\uE7BA", "Report issue"), MinHeight = 34, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 3, 0, 3),
                ToolTip = "Report a problem with this laptop. It is recorded in the laptop's history and sent to the Inspection Hub." };
            issue.Click += (s, e) => { if (IssueDialog.Ask(Window.GetWindow(this), _mgr, _department, null)) _changed?.Invoke(); };
            actions.Children.Add(issue);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);
            // On a narrow window the row of actions goes under the text, left aligned, so nothing is squeezed or cut off.
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Arrange(double width)
            {
                bool narrow = width > 0 && width < 760;
                Grid.SetColumn(actions, narrow ? 0 : 1); Grid.SetRow(actions, narrow ? 1 : 0); Grid.SetColumnSpan(actions, narrow ? 2 : 1);
                actions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                actions.Margin = narrow ? new Thickness(-8, 6, 0, 0) : new Thickness(0);
            }
            grid.SizeChanged += (o, e) => Arrange(e.NewSize.Width);
            Arrange(ActualWidth);
            Child = grid;
        }

        private void Ask(string fixedDestination)
        {
            if (TransferDialog.Ask(Window.GetWindow(this), _mgr, _department, fixedDestination)) _changed?.Invoke();
        }
    }

    /// <summary>Small form helpers shared by the handover and issue dialogs.</summary>
    internal static class Form
    {
        public static Window Frame(Window owner, string title, double width) => new Window
        {
            Title = title, Width = Math.Min(width, SystemParameters.WorkArea.Width * 0.95), SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
            FontFamily = new FontFamily("Segoe UI"), Background = Ui.Res("AppBackground"), Foreground = Ui.Res("TextPrimary"), Owner = owner, ResizeMode = ResizeMode.NoResize,
        };

        public static TextBlock Label(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 12, 0, 4) };

        public static TextBox Multi(int maxLength) => new TextBox
        {
            FontSize = 14, Padding = new Thickness(8, 6, 8, 6), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 74, MaxHeight = 140, MaxLength = maxLength,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        public static StackPanel Buttons(Button ok, Button cancel)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            cancel.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(ok); row.Children.Add(cancel);
            return row;
        }

        /// <summary>The tests of a department, for "what is this about" (empty when the department has none recorded).</summary>
        public static List<string> Sections(InspectionManager mgr, string department) =>
            mgr.GetLatestDepartmentResults(department).Where(r => LifecycleEvents.IsPlainTest(r.TestId)).Select(r => r.TestName ?? QcGate.Label(r.TestId))
               .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderBy(n => n).ToList();
    }

    /// <summary>Hand over (forward) or send back / transfer (any department): where to, to whom, about what, why, and who does it.</summary>
    public static class TransferDialog
    {
        /// <summary>The departments a laptop can go to: the four of the lifecycle, plus any other active department of the Hub.</summary>
        internal static List<string> Destinations(StaffDirectory dir, string from)
        {
            var names = new List<string>(DepartmentTransfers.Order);
            foreach (var d in dir?.Departments ?? new List<DirectoryDepartment>())
            {
                string name = d.Workflow == DepartmentWorkflow.Checklist ? d.Name : DepartmentWorkflow.ViewName(d.Workflow);
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            }
            return names.Where(n => !string.Equals(n, from, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>Employees registered in the department with this lifecycle name.</summary>
        internal static List<DirectoryEmployee> PeopleOf(StaffDirectory dir, string department)
        {
            if (dir == null) return new List<DirectoryEmployee>();
            var codes = dir.Departments.Where(d => string.Equals(d.Workflow == DepartmentWorkflow.Checklist ? d.Name : DepartmentWorkflow.ViewName(d.Workflow), department, StringComparison.OrdinalIgnoreCase))
                           .Select(d => d.Code).ToList();
            return dir.Employees.Where(e => codes.Any(e.BelongsTo)).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <param name="fixedDestination">The next department for the forward action; null to choose any department.</param>
        public static bool Ask(Window owner, InspectionManager mgr, string from, string fixedDestination)
        {
            var dir = PlatformRecordService.Staff;
            bool forward = fixedDestination != null;
            var w = Form.Frame(owner, forward ? "Hand over" : "Send back or transfer", 520);
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Ui.Text(forward ? "Hand over to " + fixedDestination : "Send this laptop to another department", 20, true));
            sp.Children.Add(Ui.Text("From " + from + ". One record is added to the laptop's history; no earlier result is changed. " +
                (forward ? "" : "If that department had finished, its work opens again."), 13, false, "TextMuted"));

            var to = new ComboBox { FontSize = 14, MinHeight = 32 };
            foreach (string d in Destinations(dir, from)) to.Items.Add(d);
            if (forward) { to.SelectedItem = fixedDestination; to.IsEnabled = false; }
            sp.Children.Add(Form.Label("To department"));
            sp.Children.Add(to);
            var direction = Ui.Text("", 12, false, "TextMuted");
            direction.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(direction);

            var person = new ComboBox { FontSize = 14, MinHeight = 32 };
            sp.Children.Add(Form.Label("To person (optional)"));
            sp.Children.Add(person);

            var about = new ComboBox { FontSize = 14, MinHeight = 32, IsEditable = true };
            sp.Children.Add(Form.Label("About which test or part (optional)"));
            sp.Children.Add(about);

            var reasonLabel = Form.Label("Reason");
            var reason = Form.Multi(400);
            sp.Children.Add(reasonLabel);
            sp.Children.Add(reason);

            var ok = new Button { Content = forward ? "Hand over" : "Send", Style = Ui.St("PrimaryButton"), MinWidth = 120, MinHeight = 36, IsDefault = false };
            var cancel = new Button { Content = "Cancel", Style = Ui.St("BaseButton"), MinWidth = 100, MinHeight = 36, IsCancel = true };
            sp.Children.Add(Form.Buttons(ok, cancel));

            void Update()
            {
                string dest = to.SelectedItem as string;
                person.Items.Clear();
                person.Items.Add("(not assigned)");
                about.Items.Clear();
                if (dest != null)
                {
                    foreach (var e in PeopleOf(dir, dest)) person.Items.Add(new ComboBoxItem { Content = e.Name + "  ·  " + e.EmployeeId, Tag = e });
                    foreach (string s in Form.Sections(mgr, dest).Concat(Form.Sections(mgr, from)).Distinct()) about.Items.Add(s);
                }
                person.SelectedIndex = 0;
                string dirn = dest == null ? "" : DepartmentTransfers.DirectionOf(from, dest);
                direction.Text = dirn == DepartmentTransfers.Backward ? "Backward: " + dest + " looks at the laptop again." : dirn == DepartmentTransfers.Forward ? "Forward in the usual order." : "";
                reasonLabel.Text = dirn == DepartmentTransfers.Forward ? "Note (optional)" : "Reason (required): what did you find?";
                ok.IsEnabled = dest != null && DepartmentTransfers.Check(from, dest, reason.Text) == null;
            }
            to.SelectionChanged += (s, e) => Update();
            reason.TextChanged += (s, e) => ok.IsEnabled = to.SelectedItem is string d && DepartmentTransfers.Check(from, d, reason.Text) == null;
            Update();

            bool done = false;
            ok.Click += (s, e) =>
            {
                string dest = (string)to.SelectedItem;
                var by = FinishInspection.Ask(w, false, "Who hands this laptop over?", "Confirm");
                if (by == null) return;
                string toPerson = ((person.SelectedItem as ComboBoxItem)?.Tag as DirectoryEmployee)?.Name;
                if (!DashboardGuard.TrySave(w, () => mgr.Transfer(from, dest, reason.Text, by, toPerson, about.Text))) return;
                done = true;
                w.Close();
            };
            cancel.Click += (s, e) => w.Close();
            w.Content = sp;
            w.ShowDialog();
            return done;
        }
    }

    /// <summary>Report an issue found on this laptop: section, description, who reports it.</summary>
    public static class IssueDialog
    {
        public static bool Ask(Window owner, InspectionManager mgr, string department, TestResultRecord about)
        {
            var w = Form.Frame(owner, "Report issue", 520);
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Ui.Text("Report an issue with this laptop", 20, true));
            sp.Children.Add(Ui.Text((mgr.Device?.DisplayName ?? "This laptop") + (string.IsNullOrEmpty(mgr.Device?.SerialNumber) ? "" : "  ·  " + mgr.Device.SerialNumber) + "  ·  " + department +
                ". The report is kept in the laptop's history and sent to the Inspection Hub at the next sync.", 13, false, "TextMuted"));
            var section = new ComboBox { FontSize = 14, MinHeight = 32, IsEditable = true };
            foreach (string s in Form.Sections(mgr, department)) section.Items.Add(s);
            if (about != null) section.Text = about.TestName ?? QcGate.Label(about.TestId);
            sp.Children.Add(Form.Label("Test or part of the inspection"));
            sp.Children.Add(section);
            if (about != null)
                sp.Children.Add(Ui.Text("Its result now: " + ResultDisplay.For(about.Status).Text + (string.IsNullOrWhiteSpace(about.Comment) ? "" : "  ·  " + about.Comment), 12, false, "TextMuted"));
            var text = Form.Multi(480);
            sp.Children.Add(Form.Label("What is wrong? (required)"));
            sp.Children.Add(text);
            var ok = new Button { Content = "Report issue", Style = Ui.St("PrimaryButton"), MinWidth = 130, MinHeight = 36, IsEnabled = false };
            var cancel = new Button { Content = "Cancel", Style = Ui.St("BaseButton"), MinWidth = 100, MinHeight = 36, IsCancel = true };
            sp.Children.Add(Form.Buttons(ok, cancel));
            text.TextChanged += (s, e) => ok.IsEnabled = text.Text.Trim().Length > 0;
            bool done = false;
            ok.Click += (s, e) =>
            {
                var by = FinishInspection.Ask(w, false, "Who reports this issue?", "Confirm");
                if (by == null) return;
                string testId = about?.TestId ?? mgr.GetLatestDepartmentResults(department).FirstOrDefault(r => string.Equals(r.TestName, section.Text, StringComparison.OrdinalIgnoreCase))?.TestId;
                if (!DashboardGuard.TrySave(w, () => mgr.ReportIssue(department, section.Text, testId, text.Text, by))) return;
                done = true;
                w.Close();
                Dialogs.Info(owner, "Issue reported", "The issue is recorded for this laptop, reported by " + by.Employee.Name + ".\nIt reaches the Inspection Hub at the next sync.");
            };
            cancel.Click += (s, e) => w.Close();
            w.Content = sp;
            w.Loaded += (s, e) => text.Focus();
            w.ShowDialog();
            return done;
        }
    }

    /// <summary>"View more details" of one test result: who actually tested, where, when, the result and what was recorded with it.</summary>
    public sealed class TestDetailsWindow : Window
    {
        /// <summary>The rows shown, as label and value; rows without a value are left out (nothing is made up).</summary>
        /// <param name="inspection">The number of the inspection the record belongs to (1, 2, 3…); null leaves the row out.</param>
        internal static List<KeyValuePair<string, string>> Rows(TestResultRecord r, TesterInfo tester, DeviceRecord device, int? inspection = null)
        {
            var at = r.CompletedAt ?? r.StartedAt;
            string evidence = InspectionSessions.ReadableDetails(r.Details);
            var rows = new List<KeyValuePair<string, string>>
            {
                Kv("Test", r.TestName ?? QcGate.Label(r.TestId)),
                Kv("Result", ResultDisplay.For(r.Status).Text),
                Kv("Tested by", tester.Known ? tester.Name : "Not named yet (use Add Tester, or choose the name when the inspection is saved)"),
                Kv("Employee ID", tester.EmployeeRef),
                Kv("Department", tester.Known && tester.Department.Length > 0 ? tester.Department : r.Department),
                Kv("Tested at", at.HasValue ? DisplayFormat.DateTime(at.Value) : ""),
                Kv("Saved under this name at", tester.SavedAt.HasValue ? DisplayFormat.DateTime(tester.SavedAt.Value) : ""),
                Kv("Tester named by", !tester.Known ? "" : tester.OwnRecord ? "Add Tester, when the test was done" : "The employee who saved the inspection"),
                Kv("Remarks", r.Comment),
                Kv("Inspection", inspection.HasValue ? "Inspection " + inspection.Value : ""),
            };
            foreach (string line in evidence.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                int eq = line.IndexOf('=');
                rows.Add(eq > 0 && eq < 40 ? Kv(Pretty(line.Substring(0, eq)), line.Substring(eq + 1)) : Kv("Recorded", line));
            }
            rows.Add(Kv("Laptop", device?.DisplayName));
            rows.Add(Kv("Serial number", device?.SerialNumber));
            rows.Add(Kv("Session", r.OperatorName));
            rows.Add(Kv("Record ID", r.TestResultId));
            return rows.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToList();
        }

        private static string Pretty(string key) { string k = key.Replace('_', ' ').Trim(); return k.Length == 0 ? key : char.ToUpperInvariant(k[0]) + k.Substring(1); }
        private static KeyValuePair<string, string> Kv(string k, string v) => new KeyValuePair<string, string>(k, v ?? "");

        public TestDetailsWindow(Window owner, TestResultRecord r, TesterInfo tester, DeviceRecord device, int? inspection = null)
        {
            Title = (r.TestName ?? r.TestId) + " details";
            Owner = owner;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = Ui.Res("AppBackground");
            Foreground = Ui.Res("TextPrimary");
            MinWidth = 460; MinHeight = 280;
            MainWindow.FitToScreen(this, 640, 560);
            var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
            var head = new TextBlock { Text = r.TestName ?? QcGate.Label(r.TestId), Style = Ui.St("H1") };
            DockPanel.SetDock(head, Dock.Top);
            var close = new Button { Content = "Close", Style = Ui.St("BaseButton"), MinWidth = 100, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Bottom);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int i = 0;
            foreach (var kv in Rows(r, tester, device, inspection))
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = new TextBlock { Text = kv.Key, FontSize = 13, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 5, 12, 5) };
                var v = new TextBox { Text = kv.Value, FontSize = 13, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.Res("TextPrimary"),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(0) };
                AutomationProperties.SetName(v, kv.Key);
                Grid.SetRow(k, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                g.Children.Add(k); g.Children.Add(v);
                i++;
            }
            root.Children.Add(head);
            root.Children.Add(close);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Style = Ui.St("Card"), Child = g, Margin = new Thickness(0, 10, 0, 0) } });
            Content = root;
        }
    }
}
