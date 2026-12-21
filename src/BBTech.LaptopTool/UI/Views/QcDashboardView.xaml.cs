using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Components;

namespace BBTech.LaptopTool.UI.Views
{
    public partial class QcDashboardView : UserControl, IReloadable
    {
        private readonly MainWindow _shell;
        private readonly InspectionManager _mgr = new InspectionManager();
        private readonly LifecyclePanel _life;
        private readonly DeliveryPanel _delivery;
        private readonly List<TestEntry> _items = BuildItems();
        private readonly TestsToolbar _bar;
        /// <summary>The QC checklist and the tests added on this laptop. Built again when a test is added or removed.</summary>
        private TestList _list;
        private bool _busy;

        /// <summary>Why results cannot be saved for this laptop (null when they can).</summary>
        private string _saveBlocked = "Laptop detection has not finished yet.";

        /// <summary>The QC checklist is configuration (master data), not a fixed list in code.</summary>
        private static List<TestEntry> BuildItems()
        {
            var list = new List<TestEntry>();
            foreach (var id in MasterDataService.Requirements.All(Departments.Qc))
                if (Enum.TryParse(id, out HardwareTest kind))
                    list.Add(new TestEntry { Kind = kind, Title = TestText.Name(kind) == "Sound" ? "Speaker" : TestText.Name(kind) });
            return list;
        }

        public QcDashboardView(MainWindow shell)
        {
            InitializeComponent();
            _shell = shell;
            LifecycleHost.Content = _life = new LifecyclePanel(_mgr, Departments.Qc, RefreshAll);
            DeliveryHost.Content = _delivery = new DeliveryPanel(_mgr, this, shell, () => _saveBlocked, RefreshAll);
            // The QC checklist is configuration and always shown in full: tests can be added to it, not hidden.
            ToolbarHost.Content = _bar = new TestsToolbar(this, shell, _mgr, Departments.Qc, _items, null, () => _saveBlocked, RefreshAll, () => AllHistory_Click(this, null));
            _bar.Refresh();
            BuildList();
            Loaded += async (s, e) => await ReloadAsync();
            if (General)
            {
                // General Testing makes no QC decision: the buttons only save the result of this check.
                FinalPassBtn.Content = "Save: no problem found"; System.Windows.Automation.AutomationProperties.SetName(FinalPassBtn, "Save: no problem found");
                FinalFailBtn.Content = "Save: problem found"; System.Windows.Automation.AutomationProperties.SetName(FinalFailBtn, "Save: problem found");
            }
        }

        /// <summary>True in General Testing: results are saved with their own history and never count as a department's work.</summary>
        private static bool General => SettingsService.Store.InGeneralTesting;

        public async Task ReloadAsync()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                _saveBlocked = _mgr.SaveBlockedReason(await _mgr.InitializeAsync());
                RefreshAll();
                if (_saveBlocked != null) Dialogs.Info(Window.GetWindow(this), "Results cannot be saved", _saveBlocked);
            }
            catch (Exception ex)
            {
                _saveBlocked = "Laptop detection did not finish. Press Rescan.";
                AppLog.Error("QC dashboard initialisation failed", ex);
                SetGate("WarnBrush", "", "Laptop detection did not finish", "Press Rescan above. (" + ex.Message + ")");
            }
            finally { _busy = false; }
        }

        /// <summary>2.14: the checklist, then the tests added on this laptop. The list is only built again when its tests changed.</summary>
        private void BuildList()
        {
            var shown = _bar.Shown();
            if (_list != null && _list.Ids.SequenceEqual(shown.Select(t => t.Id))) return;
            TestsHost.Content = _list = new TestList(shown, Run, t => TestRunner.History(this, _mgr, t.Title + " results", new[] { t }, Departments.Qc, RefreshAll), "Inspect", "Inspect again",
                removable: _bar.CanRemove, remove: _bar.Remove) { Manager = _mgr };
        }

        private void RefreshAll()
        {
            LoadPreparationStatus();
            _bar.Refresh();
            BuildList();
            ProgressText.Text = TestList.Summary(_list.Refresh(id => _mgr.GetLatestTestResult(id, Departments.Qc), id => _mgr.GetTestHistory(id, Departments.Qc).Count), _list.Ids.Count);
            RefreshFinalStatus();
            RefreshChannel();
        }

        /// <summary>2.13: the sales channel badge beside the decision, so it is in view at every scroll position. General Testing has none.</summary>
        private void RefreshChannel()
        {
            try { ChannelHost.Content = General || !_mgr.CanSave ? null : LifecyclePanel.ChannelBadge(_mgr.SalesChannel(), 12); }
            catch (Exception ex) { AppLog.Warn("Sales channel not shown: " + ex.Message); ChannelHost.Content = null; }
        }

        private void Run(TestEntry t) { if (TestRunner.Run(this, _shell, _mgr, _saveBlocked, t, Departments.Qc)) RefreshAll(); }
        private void Export_Click(object sender, RoutedEventArgs e) => TestRunner.Export(this, _mgr, Departments.Qc);
        private void AllHistory_Click(object sender, RoutedEventArgs e) =>
            TestRunner.History(this, _mgr, "All QC results", _items.Concat(_mgr.KnownCustomTests(Departments.Qc).Select(TestEntry.Custom)), Departments.Qc, RefreshAll);

        /// <summary>
        /// Shows QC what Hardware and Software did on THIS laptop (latest result per test, who, when),
        /// what is missing or failed, and whether a QC PASS is possible. History stays in the journal.
        /// </summary>
        private void LoadPreparationStatus()
        {
            HwResultsList.Children.Clear();
            QcGateReport report;
            try { report = _mgr.CanSave ? _mgr.EvaluateQcGate() : null; }
            catch (Exception ex) { AppLog.Error("QC gate evaluation failed", ex); report = null; }

            ToggleHwResultsBtn.Visibility = report == null ? Visibility.Collapsed : Visibility.Visible;
            if (report == null)
            {
                SetGate("TextMuted", "", "Preparation results are not available", _saveBlocked ?? "This laptop's records could not be read.");
                FinalPassBtn.IsEnabled = false;
                return;
            }

            _life.Refresh();
            var state = _life.State ?? _mgr.Lifecycle();
            _delivery.Refresh(state);
            int issues = report.Hardware.Failed.Count + report.Software.Failed.Count + report.QcChecklist.Failed.Count;
            bool ready = state.ReadyForItms || report.CanPass, anyFail = issues > 0 || state.PendingReturn != null;
            string Mark(string name, DepartmentStatus d, bool ok) =>
                name + (ok && d.Missing.Count == 0 && !d.Failed.Any(f => d.Required.Contains(f.TestId)) ? " ready" : " not ready");
            string summary = Mark("Hardware", report.Hardware, state.HardwareReady) + ", " + Mark("Software", report.Software, state.SoftwareReady) +
                             ", QC checklist " + report.QcChecklist.Passed.Count(r => report.QcChecklist.Required.Contains(r.TestId)) + " of " + report.QcChecklist.Required.Count +
                             ", " + issues + (issues == 1 ? " problem" : " problems");
            SetGate(ready ? "PassBrush" : anyFail ? "FailBrush" : "WarnBrush", ready ? "" : "",
                state.ReadyForItms ? "Ready" : report.CanPass ? "Ready for QC PASS" : "Not ready for QC PASS",
                summary);
            FinalPassBtn.IsEnabled = report.CanPass;
            FinalPassBtn.ToolTip = report.CanPass ? null : "Not possible yet:\n" + string.Join("\n", report.BlockingReasons);

            AddDepartmentRows(report.Hardware, report.Hardware.Required);
            AddDepartmentRows(report.Software, report.Software.Required);
            // What still stands in the way is part of the details, not of the one-line summary.
            if (!ready && report.BlockingReasons.Count > 0)
            {
                var why = Ui.Text(string.Join("\n", report.BlockingReasons), 12, false, "TextMuted");
                why.Margin = new Thickness(0, 10, 0, 0);
                HwResultsList.Children.Insert(0, why);
            }
        }

        private void SetGate(string brush, string glyph, string heading, string detail)
        {
            // The card takes the soft colour of its state and a border in the state's colour (2.2.0).
            string tone = brush == "PassBrush" ? "Pass" : brush == "FailBrush" ? "Fail" : brush == "WarnBrush" ? "Warn" : "Neutral";
            HwHandoffBox.Background = (Brush)FindResource(tone + "Soft");
            HwHandoffBox.BorderBrush = (Brush)FindResource(tone == "Neutral" ? "CardBorder" : tone + "Brush");
            HwHandoffIcon.Foreground = (Brush)FindResource(brush);
            HwHandoffIcon.Text = glyph;
            HwStatusHeading.Text = heading;
            HwStatusDetail.Text = detail;
        }

        private void AddDepartmentRows(DepartmentStatus dept, IReadOnlyList<string> required)
        {
            var heading = Ui.Text(dept.Department, 13, true);
            heading.Margin = new Thickness(0, 12, 0, 4);
            HwResultsList.Children.Add(heading);

            var byTest = dept.Latest.ToDictionary(r => r.TestId, r => r);
            foreach (var id in required.Concat(byTest.Keys.Where(k => !required.Contains(k))).ToList())
            {
                byTest.TryGetValue(id, out var r);
                var d = ResultDisplay.For(r?.Status);
                bool badSkip = dept.SkippedNotAllowed.Contains(id);
                string text = badSkip ? "Must not be skipped" : d.Done ? d.Word : required.Contains(id) ? "Not done" : "Optional";

                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                foreach (var w in new[] { new GridLength(170), new GridLength(150), new GridLength(1, GridUnitType.Star) }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                void Add(string t, int column, bool bold, string brush)
                {
                    var b = Ui.Text(t, 12, bold, brush);
                    b.Margin = new Thickness(0, 0, 8, 0);
                    Grid.SetColumn(b, column);
                    row.Children.Add(b);
                }
                Add(r?.TestName ?? QcGate.Label(id), 0, false, "TextPrimary");
                Add(text, 1, true, badSkip ? "FailBrush" : d.Tone == "Neutral" ? "TextMuted" : d.Tone + "Brush");
                if (r != null && d.Done) Add(HistoryWindow.Who(r) + (string.IsNullOrEmpty(r.Comment) ? "" : "  ·  " + r.Comment), 2, false, "TextMuted");
                HwResultsList.Children.Add(row);
            }
        }

        private void ToggleHwResults_Click(object sender, RoutedEventArgs e)
        {
            bool visible = HwResultsList.Visibility == Visibility.Visible;
            HwResultsList.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            ToggleHwResultsBtn.Content = visible ? "Show results" : "Hide results";
        }

        private void RefreshFinalStatus()
        {
            var final = _mgr.CanSave ? _mgr.Lifecycle()?.QcDecision : null;   // only a decision that still counts (not one superseded by rework)
            if (final == null)
            {
                FinalSummaryText.Text = General ? "General Testing: no result saved yet" : "No QC decision yet";
                FinalSummaryText.Foreground = (Brush)FindResource("TextPrimary");
                FinalLastResultText.Text = General ? "This is General Testing. Saving the result is not a QC decision and does not count as any department's work."
                    : "Finish the checklist, then record QC PASS, or QC FAIL to send the laptop back.";
                return;
            }
            bool pass = final.Status == "PASS";
            FinalSummaryText.Text = (pass ? "QC passed" : "QC failed") + " by " + HistoryWindow.Who(final);
            FinalSummaryText.Foreground = (Brush)FindResource(pass ? "PassBrush" : "FailBrush");
            string sold = _mgr.SalesChannel();
            FinalLastResultText.Text = pass ? "Ready for the next step (ITMS)." + (sold == null ? "" : " Sales channel " + SalesChannels.Label(sold) + ".") : !string.IsNullOrEmpty(final.Comment) ? "Reasons: " + final.Comment : "Not ready.";
        }

        private void FinalPass_Click(object sender, RoutedEventArgs e)
        {
            RecordFinalQc("PASS");
        }

        private void FinalFail_Click(object sender, RoutedEventArgs e)
        {
            RecordFinalQc("FAIL");
        }

        private void RecordFinalQc(string outcome)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var owner = Window.GetWindow(this);
            var op = SettingsService.Store.CurrentOperator;
            string denied = BBTech.Core.Security.ResultAuthorization.CheckRecord(op, Departments.Qc, QcGate.QcDecisionTestId);
            if (denied != null) { Dialogs.Info(owner, "QC", denied); return; }

            var state = _mgr.Lifecycle();
            var report = state.Gate;
            if (outcome == "PASS")
            {
                if (!report.CanPass) { Dialogs.Info(owner, "QC PASS not possible yet", string.Join("\n", report.BlockingReasons)); return; }
                // 2.13: a QC PASS states where the laptop is sold. QC chooses; the program never does.
                if (!General && _mgr.SalesChannel() == null)
                {
                    int ch = Dialogs.Choice(owner, "Sales channel", "Choose the sales channel first", "QC PASS records where this laptop is sold. Choose the channel; it is shown at the top of the screen and sent to ITMS.",
                        "Cancel", SalesChannels.Label(SalesChannels.Fc), SalesChannels.Label(SalesChannels.Shp));
                    if (ch != 1 && ch != 2) return;
                    if (!DashboardGuard.TrySave(this, () => _mgr.SetSalesChannel(ch == 1 ? SalesChannels.Fc : SalesChannels.Shp))) return;
                    RefreshAll();
                }
                if (General
                        ? Dialogs.Choice(owner, "General Testing", "Save this General Testing result?", "It is saved as General Testing with its own history. It is not a QC decision and does not count as any department's work.", "Go back", "Save result") != 1
                        : Dialogs.Choice(owner, "QC", "Record QC PASS?", "This laptop becomes ready for the E-commerce Final QC. It cannot be edited or deleted. Only a QC approver may record QC PASS.", "Go back", "Record QC PASS") != 1) return;
                var passedBy = FinishInspection.Ask(owner, qcPass: !General);   // who performed this inspection (Hub employee list); QC PASS needs a QC approver
                if (passedBy == null) return;
                if (DashboardGuard.TrySave(this, () => _mgr.RecordQcDecision("PASS", "", passedBy))) { RefreshAll(); _shell.InspectionFinished(); }
                return;
            }

            // FAIL: the problem is what QC marked as failed (evidence first), then choose where the laptop goes.
            if (!state.AtQcStage) { Dialogs.Info(owner, "QC", "This laptop is not at QC yet. " + string.Join(" ", report.BlockingReasons.Take(1))); return; }
            var problems = report.QcChecklist.Failed.Concat(report.Hardware.Failed).Concat(report.Software.Failed)
                                 .Select(f => (f.TestName ?? f.TestId) + (string.IsNullOrWhiteSpace(f.Comment) ? "" : " (" + f.Comment + ")")).Distinct().ToList();
            if (problems.Count == 0) { Dialogs.Info(owner, "QC FAIL", "First mark the item that failed in the checklist."); return; }
            string reason = string.Join("; ", problems);
            int pick = Dialogs.Choice(owner, "QC FAIL", "Return the laptop to...", "Problem: " + reason, "Hardware", "Software", "Cancel");
            if (pick != 0 && pick != 1) return;
            var failedBy = FinishInspection.Ask(owner);
            if (failedBy == null) return;
            if (DashboardGuard.TrySave(this, () => _mgr.ReturnFromQc(pick == 0 ? Departments.Hardware : Departments.Software, reason, failedBy))) { RefreshAll(); _shell.InspectionFinished(); }
        }
    }
}
