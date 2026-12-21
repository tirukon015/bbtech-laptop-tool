using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI.Components
{
    /// <summary>
    /// 2.14: the tests toolbar above a department's test list. It brings back the flexible selection of the first
    /// version (REQUIRED / ALL TESTS / Add Tests / Remove) and adds a test created on the laptop, continuing in another
    /// department, the list of selected tests, and the tester who is working now.
    ///
    /// The selection is not a setting: it is read from the laptop's records every time (see
    /// <see cref="TestSelections"/>) and every change is a record of its own. Nothing here changes or removes a result.
    /// </summary>
    public sealed class TestsToolbar : WrapPanel
    {
        private readonly FrameworkElement _view;
        private readonly MainWindow _shell;
        private readonly InspectionManager _mgr;
        private readonly string _department;
        private readonly List<TestEntry> _required, _optional;
        private readonly Func<string> _saveBlocked;
        private readonly Action _changed, _history;
        private readonly Button _requiredBtn, _allBtn, _addMore;
        private readonly TextBlock _tester = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 };
        private readonly Border _chip;

        /// <summary>The selection the screen shows now (read again by <see cref="Refresh"/>).</summary>
        public TestSelection Selection { get; private set; }

        private static FontFamily Icons => (FontFamily)Application.Current.FindResource("IconFont");

        /// <param name="required">The tests that are always shown and cannot be removed.</param>
        /// <param name="optional">The other tests the department offers; empty when it has none (then there is no Required / All tests choice).</param>
        /// <param name="saveBlocked">Why nothing can be saved for this laptop now, or null.</param>
        /// <param name="changed">Called after the selection changed, so the screen shows the new list.</param>
        /// <param name="history">Opens the department's "all results" window.</param>
        public TestsToolbar(FrameworkElement view, MainWindow shell, InspectionManager mgr, string department, IEnumerable<TestEntry> required, IEnumerable<TestEntry> optional,
            Func<string> saveBlocked, Action changed, Action history)
        {
            _view = view; _shell = shell; _mgr = mgr; _department = department; _saveBlocked = saveBlocked; _changed = changed; _history = history;
            _required = required.ToList();
            _optional = (optional ?? Enumerable.Empty<TestEntry>()).ToList();
            Selection = new TestSelection(department);
            Margin = new Thickness(0, 0, 0, 4);
            AutomationProperties.SetName(this, "Tests toolbar");

            if (_optional.Count > 0)
            {
                _requiredBtn = Tool(null, "Required", "Show the required tests and the tests you added", () => Apply(Selection.WithMode(TestMode.Required)));
                _allBtn = Tool(null, "All tests", "Show every test this department offers", () => Apply(Selection.WithMode(TestMode.AllTests)));
                _requiredBtn.Margin = new Thickness(0, 0, 0, 6);
                _allBtn.Margin = new Thickness(0, 0, 10, 6);
                Children.Add(_requiredBtn); Children.Add(_allBtn);
            }
            Children.Add(_addMore = Tool("\uE710", "Add More Tests", "Add tests to this inspection without starting again. Results already recorded are kept.", AddMore));
            Children.Add(Tool("\uE70F", "Add New Test", "Create a test of your own for this laptop: you name it, then record pass or fail with remarks.", AddNew));
            Children.Add(Tool("\uE8AB", "Add Departmental Test",
                "Continue with another department's tests on the same laptop and the same inspection. Results stay under their own department.", AddDepartmental));
            Children.Add(Tool("\uE9D5", "View Selected Tests", "Every selected test: done, pending, who did it and when", ViewSelected));
            Children.Add(Tool("\uE81C", "View Test History", "Every recorded result of this department for this laptop", () => _history?.Invoke()));

            // The tester who is working now, and the way to hand over to the next one.
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(new TextBlock { Text = "\uE77B", FontFamily = Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0), Foreground = Ui.Res("AccentText") });
            _tester.Foreground = Ui.Res("AccentText");
            chipContent.Children.Add(_tester);
            _chip = new Border { Background = Ui.Res("BrandSoft"), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 3, 10, 3), MinHeight = 30, Margin = new Thickness(4, 0, 6, 6), Child = chipContent };
            Children.Add(_chip);
            Children.Add(Tool("\uE8FA", "Add Tester",
                "Another employee continues this inspection. New results are recorded under that name; earlier results keep their tester.", AddTester));

            Action testerChanged = () => Dispatcher.BeginInvoke(new Action(ShowTester));
            Loaded += (s, e) => { TesterSession.Changed += testerChanged; ShowTester(); };
            Unloaded += (s, e) => TesterSession.Changed -= testerChanged;
            ShowState();
        }

        private static Button Tool(string glyph, string label, string tip, Action click)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null) content.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) });
            content.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap });
            var b = new Button { Style = Ui.St("BaseButton"), Content = content, MinHeight = 30, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
            AutomationProperties.SetName(b, label);
            b.Click += (s, e) => click();
            return b;
        }

        // ------------------------------------------------------------------ what the screen shows

        private IEnumerable<string> RequiredIds => _required.Select(t => t.Id);
        private IEnumerable<string> OptionalIds => _optional.Select(t => t.Id);

        private TestEntry EntryFor(string id) =>
            _required.Concat(_optional).FirstOrDefault(t => t.Id == id) ?? (CustomTests.IsCustom(id) ? TestEntry.Custom(id) : null);

        /// <summary>The tests of the main list, in order: required, the selected optional tests, the custom tests.</summary>
        public List<TestEntry> Shown() => Selection.Shown(RequiredIds, OptionalIds).Select(EntryFor).Where(t => t != null).ToList();

        /// <summary>The optional built-in tests that are not in the main list.</summary>
        public List<TestEntry> NotShown()
        {
            var shown = new HashSet<string>(Selection.Shown(RequiredIds, OptionalIds), StringComparer.Ordinal);
            return _optional.Where(t => !shown.Contains(t.Id)).ToList();
        }

        public bool CanRemove(TestEntry test) => test != null && Selection.CanRemove(test.Id, RequiredIds);

        public string NameOf(string id) => EntryFor(id)?.Title ?? QcGate.Label(id);

        /// <summary>Reads the selection again from the laptop's records and shows it on the toolbar.</summary>
        public void Refresh()
        {
            Selection = _mgr.Selection(_department);
            ShowState();
            ShowTester();
        }

        private void ShowState()
        {
            bool all = Selection.Mode == TestMode.AllTests;
            if (_requiredBtn != null)
            {
                _requiredBtn.Style = Ui.St(all ? "BaseButton" : "PrimaryButton");
                _allBtn.Style = Ui.St(all ? "PrimaryButton" : "BaseButton");
                AutomationProperties.SetName(_requiredBtn, all ? "Required" : "Required, selected");
                AutomationProperties.SetName(_allBtn, all ? "All tests, selected" : "All tests");
            }
        }

        private void ShowTester()
        {
            var t = TesterSession.Current;
            _tester.Text = t == null ? "Tester: not set" : "Tester: " + t.Name;
            _chip.ToolTip = t == null
                ? "Nobody is named as the tester yet. Results are attributed to the employee chosen when the inspection is saved."
                : "New results are recorded under " + t.Name + " (" + t.EmployeeId + ").";
            AutomationProperties.SetName(_chip, _tester.Text);
        }

        // ------------------------------------------------------------------ actions

        private Window Owner => Window.GetWindow(_view);

        /// <summary>Saves a changed selection as a record and shows it. A refusal is explained and nothing changes.</summary>
        private bool Apply(TestSelection next)
        {
            var before = Selection;
            if (next.Mode == before.Mode && next.Added.SequenceEqual(before.Added)) return true;
            if (!DashboardGuard.CanStartTest(_view, _shell, _saveBlocked?.Invoke())) return false;
            if (!DashboardGuard.TrySave(_view, () => _mgr.SaveSelection(next))) return false;
            AppLog.Info(_department + " test selection: " + next.Summary());
            Refresh();
            _changed?.Invoke();
            return true;
        }

        private void AddMore()
        {
            var shown = new HashSet<string>(Selection.Shown(RequiredIds, OptionalIds), StringComparer.Ordinal);
            var choices = NotShown().Select(t => Tuple.Create(t.Id, t.Title, t.Description ?? "", false))
                .Concat(_mgr.KnownCustomTests(_department).Where(id => !shown.Contains(id)).Select(id => Tuple.Create(id, CustomTests.Title(id), "Added on this laptop before", false))).ToList();
            if (choices.Count == 0)
            {
                Dialogs.Info(Owner, "Add More Tests", "Every test of this department is already shown. Use Add New Test to create one of your own.");
                return;
            }
            var chosen = Dialogs.SelectTestIds(Owner, choices);
            if (chosen == null || chosen.Count == 0) return;
            Apply(Selection.With(choices.Select(c => c.Item1).Where(chosen.Contains)));
        }

        private void AddNew()
        {
            var names = _required.Concat(_optional).Select(t => t.Title).Concat(Selection.Shown(RequiredIds, OptionalIds).Where(CustomTests.IsCustom).Select(CustomTests.Title)).ToList();
            string title = Dialogs.Line(Owner, "Add New Test", "Add New Test",
                "Name the test, for example \"Hinge cover\" or \"Charger cable\". It is added to this inspection; you then record pass or fail with remarks, like any other test.",
                "Add test", CustomTests.MaxTitle, t => CustomTests.Check(t, names));
            string id = CustomTests.IdFor(title);
            if (id == null) return;
            // The same title typed again (in any letter case) is the same test: its earlier results stay its history.
            id = _mgr.KnownCustomTests(_department).FirstOrDefault(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase)) ?? id;
            Apply(Selection.With(new[] { id }));
        }

        /// <summary>
        /// Takes an optional test out of the selection. Asked first when it already has a result in this inspection,
        /// because that result stays in the history and in the saved inspection.
        /// </summary>
        public void Remove(TestEntry test)
        {
            if (!CanRemove(test)) return;
            var latest = _mgr.GetLatestTestResult(test.Id, _department);
            if (latest != null && ResultDisplay.For(latest.Status).Done &&
                Dialogs.Choice(Owner, "Remove from selection", "Remove " + test.Title + " from the selection?",
                    test.Title + " already has a result in this inspection (" + ResultDisplay.For(latest.Status).Word.ToLowerInvariant() + "). " +
                    "The result is not deleted: it stays in the history and in the saved inspection. Only the tile is no longer shown.",
                    "Keep", "Remove from selection") != 1) return;
            Apply(Selection.Without(test.Id, RequiredIds, OptionalIds));
        }

        private void AddDepartmental()
        {
            var store = SettingsService.Store;
            if (store.InGeneralTesting)
            {
                Dialogs.Info(Owner, "Add Departmental Test", "General Testing has no departments. Go to Home, choose TEST and Departmental Testing to work for a department.");
                return;
            }
            var departments = PlatformRecordService.Staff.Departments.Where(d => !string.Equals(d.Code, store.SessionDepartmentCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (departments.Count == 0) { Dialogs.Info(Owner, "Add Departmental Test", "No other department is set up in the Inspection Hub."); return; }
            int pick = Dialogs.Pick(Owner, "Add Departmental Test", "Continue in another department",
                "The same laptop and the same inspection continue on that department's screen. Nothing recorded here is lost, and every result stays under its own department.",
                departments.Select(d => Tuple.Create(d.Name, "")).ToList());
            if (pick < 0) return;
            var dept = departments[pick];
            store.StartDepartmentSession(dept.Code, dept.Name, dept.Workflow);
            AppLog.Info("Add Departmental Test: continuing in " + dept.Name + " (" + dept.Workflow + ")");
            _shell.OpenSessionWork();
        }

        private void ViewSelected()
        {
            try
            {
                var ids = Selection.Shown(RequiredIds, OptionalIds);
                var tests = _mgr.ReviewSelection(ids, RequiredIds, _department, NameOf);
                int unnamed = 0;
                var testers = _mgr.CanSave ? _mgr.Testers(out unnamed) : new List<InspectionTester>();
                int number = _mgr.CanSave ? _mgr.LatestInspection().Number : 1;
                new SelectedTestsWindow(Owner, _department, number, Selection.Mode == TestMode.AllTests ? "All tests" : "Required and added tests", tests, testers, unnamed).ShowDialog();
            }
            catch (Exception ex)
            {
                AppLog.Error("Selected tests could not be shown", ex);
                Dialogs.Info(Owner, "View Selected Tests", "The selected tests could not be read. " + ex.Message);
            }
        }

        private void AddTester()
        {
            var chosen = FinishInspection.AskTester(Owner);
            if (chosen == null) return;
            TesterSession.Set(chosen);
            AppLog.Info("Tester for new results: " + chosen.EmployeeId);
            ShowTester();
        }
    }

    /// <summary>
    /// "View Selected Tests": every test selected for this department in the inspection being worked on, with its
    /// state (passed, failed, warning, pending), who did it and when, the counts, and everyone who worked on the
    /// inspection. It only shows; nothing can be changed here.
    /// </summary>
    public sealed class SelectedTestsWindow : Window
    {
        public SelectedTestsWindow(Window owner, string department, int inspectionNumber, string mode, SelectedTests tests, IList<InspectionTester> testers, int unnamed)
        {
            Title = "Selected tests - BBTech Laptop Tool";
            Owner = owner;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = Ui.Res("AppBackground");
            Foreground = Ui.Res("TextPrimary");
            MinWidth = 560; MinHeight = 320;
            MainWindow.FitToScreen(this, 860, 640);
            PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };

            var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = department + ": selected tests", Style = Ui.St("H1") });
            head.Children.Add(Ui.Text("Inspection " + inspectionNumber + "  ·  " + mode + "  ·  " + tests.CountsText +
                (tests.Done == 0 ? "" : "  ·  " + tests.Passed + " passed, " + tests.Failed + " failed"), 13, false, "TextMuted"));
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var close = new Button { Content = "Close", Style = Ui.St("BaseButton"), MinWidth = 100, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(close);

            var body = new StackPanel();
            var widths = new[] { new GridLength(1.2, GridUnitType.Star), new GridLength(150), new GridLength(1, GridUnitType.Star), new GridLength(150) };
            Grid Line()
            {
                var g = new Grid();
                foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                return g;
            }
            void Put(Grid g, UIElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }
            TextBlock Cell(string text, string brush = "TextPrimary", bool bold = false)
            {
                var t = Ui.Text(text, 13, bold, brush);
                t.Margin = new Thickness(0, 0, 10, 0);
                return t;
            }

            var header = Line();
            Put(header, Cell("Test", "TextMuted", true), 0); Put(header, Cell("State", "TextMuted", true), 1);
            Put(header, Cell("Tester", "TextMuted", true), 2); Put(header, Cell("When", "TextMuted", true), 3);
            body.Children.Add(new Border { Child = header, Padding = new Thickness(0, 0, 0, 6), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1) });

            if (tests.Rows.Count == 0) body.Children.Add(Ui.Text("No test is selected.", 13, false, "TextMuted"));
            foreach (var row in tests.Rows)
            {
                var g = Line();
                var name = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                name.Children.Add(new TextBlock { Text = row.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), TextWrapping = TextWrapping.Wrap });
                name.Children.Add(new TextBlock { Text = row.Required ? "Required" : CustomTests.IsCustom(row.TestId) ? "Added on this laptop" : "Added", FontSize = 12, Foreground = Ui.Res("TextMuted") });
                if (row.Done && !string.IsNullOrWhiteSpace(row.Latest.Comment))
                    name.Children.Add(new TextBlock { Text = row.Latest.Comment, FontSize = 12, Foreground = Ui.Res("TextSecondary"), TextWrapping = TextWrapping.Wrap });
                Put(g, name, 0);
                string glyph = row.Done && row.Tone == "Neutral" ? "\uE738" : Ui.StateGlyph(row.Tone);
                Put(g, Ui.State(glyph, row.StateWord, Ui.Res(row.Tone == "Neutral" ? "TextMuted" : row.Tone + "Brush"), 13), 1);
                string who = !row.Done ? "" : row.Tester != null && row.Tester.Known ? row.Tester.Name + (row.Tester.EmployeeRef.Length > 0 ? " (" + row.Tester.EmployeeRef + ")" : "") : "Not named yet";
                Put(g, Cell(who, row.Done && (row.Tester == null || !row.Tester.Known) ? "TextMuted" : "TextPrimary"), 2);
                Put(g, Cell(row.At.HasValue ? DisplayFormat.DateTime(row.At.Value) : "", "TextMuted"), 3);
                AutomationProperties.SetName(g, row.Name + ", " + row.StateWord + (who.Length > 0 ? ", " + who : ""));
                body.Children.Add(new Border { Child = g, Padding = new Thickness(0, 8, 0, 8), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1) });
            }

            // Everyone who worked on this inspection, in every department: adding a tester never changes an earlier result.
            var people = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            people.Children.Add(new TextBlock { Text = "Testers in this inspection", Style = Ui.St("H2") });
            if (testers == null || testers.Count == 0) people.Children.Add(Ui.Text("Nobody is named yet.", 13, false, "TextMuted"));
            else foreach (var t in testers)
                people.Children.Add(Ui.Text(t.Label + (t.EmployeeRef.Length > 0 ? "  ·  " + t.EmployeeRef : "") + (t.Last.HasValue ? "  ·  last result " + DisplayFormat.DateTime(t.Last.Value) : ""), 13));
            if (unnamed > 0)
                people.Children.Add(Ui.Text(unnamed + (unnamed == 1 ? " result has" : " results have") + " no tester yet. The name is taken from Add Tester, or from the employee chosen when the inspection is saved.", 12, false, "TextMuted"));
            body.Children.Add(people);

            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Margin = new Thickness(0, 10, 0, 0) });
            Content = root;
        }
    }
}
