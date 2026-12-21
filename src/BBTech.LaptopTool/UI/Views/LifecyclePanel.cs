using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// The same strip on every department screen: where this laptop is in the BBTech lifecycle
    /// (Hardware → Software → QC → Ready), who did each stage and when, why it was returned, and the one
    /// action this department can take next (hand over). Icon first, few words.
    /// </summary>
    public sealed class LifecyclePanel : Border
    {
        private readonly InspectionManager _mgr;
        private readonly string _department;
        private readonly Action _changed;
        private readonly StackPanel _root = new StackPanel();

        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static FontFamily Icons => (FontFamily)Application.Current.FindResource("IconFont");

        public LifecyclePanel(InspectionManager mgr, string department, Action changed)
        {
            _mgr = mgr; _department = department; _changed = changed;
            Style = (Style)Application.Current.FindResource("Card");
            Padding = new Thickness(16, 10, 16, 10);
            Child = _root;
            // A Final QC entered in the Hub arrives with a sync: show it without leaving the screen.
            Action hubChanged = () => Dispatcher.BeginInvoke(new Action(() => { try { Refresh(); } catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Status not refreshed: " + ex.Message); } }));
            Loaded += (s, e) => PlatformRecordService.HubLaptopStatusChanged += hubChanged;
            Unloaded += (s, e) => PlatformRecordService.HubLaptopStatusChanged -= hubChanged;
        }

        public LifecycleState State { get; private set; }
        private bool _snapshotStarted;

        /// <summary>
        /// 2.14: the overview is minimal unless the employee opened it: one line (inspection, status, stage) and the
        /// sales channel. Open, it also shows the departments, who has the laptop, the handover actions and the links.
        /// The choice is remembered on the USB and is the same on every department screen. It changes what is shown,
        /// never any data.
        /// </summary>
        public static bool Expanded
        {
            get { try { return SettingsService.Store.Settings.InspectionCollapsed == false; } catch { return false; } }
            set
            {
                try { SettingsService.Store.Settings.InspectionCollapsed = !value; SettingsService.Store.Save(); }
                catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Overview choice not remembered: " + ex.Message); }
            }
        }

        /// <summary>Background capture of the technical record (identity, inventory, measured health); never blocks the technician.</summary>
        private async void CaptureSnapshot()
        {
            try { await _mgr.CaptureSnapshotAsync(_department == Departments.Qc, _department == Departments.Qc ? "QC_START" : "PERIODIC"); Refresh(); }
            catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Snapshot capture failed: " + ex.Message); }
        }

        public void Refresh()
        {
            _root.Children.Clear();
            if (!_mgr.CanSave) { Visibility = Visibility.Collapsed; return; }
            Visibility = Visibility.Visible;
            var s = State = _mgr.Lifecycle();
            // Started after this pass has finished building: a capture that completes at once calls Refresh() again, and
            // running that inside this pass appended every row twice.
            if (!_snapshotStarted) { _snapshotStarted = true; Dispatcher.BeginInvoke(new Action(CaptureSnapshot), System.Windows.Threading.DispatcherPriority.Background); }

            // ---- row 1: status + actions
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // The inspection being worked on, and what the departments have saved in it. Derived from the records every time.
            var session = _mgr.LatestInspection();
            string tone = session.Overall == DepartmentState.Failed ? "Fail" : session.Overall == DepartmentState.Completed ? "Pass" : session.Overall == DepartmentState.InProgress ? "Warn" : "Neutral";
            var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            status.Children.Add(new TextBlock { Text = "Inspection " + session.Number, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary") });
            status.Children.Add(new Border
            {
                Background = Res("BrandSoft"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Latest", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("AccentText") },
                ToolTip = session.Number == 1 ? "This laptop has one inspection." : "Started " + When(session.StartedAt) + " by " + session.CreatedBy + ". The " + (session.Number - 1) + " earlier inspection(s) are in History.",
            });
            // 2.13: the coloured status badge of 2.2.0 (2.3.0 had reduced it to grey text).
            status.Children.Add(new Border
            {
                Background = Res(tone + "Soft"), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Ui.State(Ui.StateGlyph(tone, true), session.OverallLabel, Res(tone + "Brush")),
            });
            bool expanded = Expanded;
            // The stage in words, always in the first line: where the laptop is now.
            if (!expanded && !SettingsService.Store.InGeneralTesting && !string.IsNullOrEmpty(session.Responsible?.Department))
                status.Children.Add(new TextBlock { Text = "Now with " + session.Responsible.Department, Foreground = Res("TextSecondary"), FontSize = 13, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            if (_mgr.RestoredRecords > 0 && expanded)
                status.Children.Add(new TextBlock { Text = "History restored", Foreground = Res("TextMuted"), FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = _mgr.RestoredRecords + " earlier record(s) for this laptop were restored from the USB or the server." });
            top.Children.Add(status);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var historyBtn = new Button { Style = (Style)Application.Current.FindResource("LinkButton"), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Everything that happened to this laptop" };
            historyBtn.Content = IconText("", "History");
            historyBtn.Click += (o, e) => { if (new TimelineWindow(_mgr) { Owner = Window.GetWindow(this) }.ShowDialog() == true) { Refresh(); _changed?.Invoke(); } };
            if (expanded) actions.Children.Add(historyBtn);
            var evidenceBtn = new Button { Style = (Style)Application.Current.FindResource("LinkButton"), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Real hardware data and measured health of this laptop" };
            evidenceBtn.Content = IconText("\uE9D9", "Technical record");
            evidenceBtn.Click += (o, e) => new EvidenceWindow(_mgr) { Owner = Window.GetWindow(this) }.ShowDialog();
            if (expanded) actions.Children.Add(evidenceBtn);
            var newBtn = new Button { Style = (Style)Application.Current.FindResource("LinkButton"), Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Start a new inspection of this laptop. Earlier inspections and their results are kept unchanged." };
            newBtn.Content = IconText("\uE710", "Save as new inspection");
            newBtn.Click += (o, e) => { if (NewInspection.Ask(Window.GetWindow(this), _mgr, _department)) { Refresh(); _changed?.Invoke(); } };
            if (expanded) actions.Children.Add(newBtn);

            // Handovers exist only when BBTech switches the old Hardware → Software → QC order back on;
            // by default the two modes are independent and nothing is "sent" between them.
            if (!s.IndependentModes && (_department == Departments.Hardware || _department == Departments.Software))
            {
                bool hw = _department == Departments.Hardware;
                string handoverId = hw ? LifecycleEvents.HardwareHandover : LifecycleEvents.SoftwareHandover;
                bool alreadyDone = hw ? s.HardwareReady : s.SoftwareReady;
                string why = alreadyDone ? "Already handed over." : LaptopLifecycle.CheckEvent(s, _department, handoverId, "PASS", MasterDataService.Requirements);
                var handBtn = new Button
                {
                    Style = (Style)Application.Current.FindResource(alreadyDone ? "BaseButton" : "PassButton"),
                    IsEnabled = why == null, ToolTip = why ?? "All required work is done.",
                    Content = IconText(alreadyDone ? "" : "", alreadyDone ? (hw ? "Sent to Software" : "Sent to QC") : (hw ? "Send to Software" : "Send to QC")),
                };
                ToolTipService.SetShowOnDisabled(handBtn, true);
                handBtn.Click += (o, e) => { if (DashboardGuard.TrySave(this, () => _mgr.HandOver(_department))) { Refresh(); _changed?.Invoke(); } };
                actions.Children.Add(handBtn);
            }
            // The control that opens and closes the overview: a chevron and a word, last in the row.
            var toggle = new Button { Style = (Style)Application.Current.FindResource("BaseButton"), MinHeight = 30, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 0),
                ToolTip = expanded ? "Show only the inspection, its status and the sales channel" : "Show the departments, who has the laptop, handover and history" };
            var toggleContent = new StackPanel { Orientation = Orientation.Horizontal };
            toggleContent.Children.Add(new TextBlock { Text = expanded ? "Less" : "Details", VerticalAlignment = VerticalAlignment.Center });
            toggleContent.Children.Add(new TextBlock { Text = expanded ? "\uE70E" : "\uE70D", FontFamily = Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 1, 0, 0) });
            toggle.Content = toggleContent;
            System.Windows.Automation.AutomationProperties.SetName(toggle, expanded ? "Collapse the inspection overview" : "Expand the inspection overview");
            toggle.Click += (o, e) => { Expanded = !expanded; Refresh(); };
            actions.Children.Add(toggle);
            Grid.SetColumn(actions, 1);
            top.Children.Add(actions);
            _root.Children.Add(top);

            // ---- 2.13: the sales channel QC chose, always in view at the top; QC chooses it here and nowhere else
            _root.Children.Add(ChannelRow(s));

            if (expanded)
            {
                // ---- row 2: each department on its own, in any order
                var steps = new UniformGrid2 { Margin = new Thickness(0, 12, 0, 0) };
                steps.Add(Step("\uE950", session.Hardware));
                steps.Add(Step("\uE943", session.Software));
                steps.Add(Step("\uE9D5", session.Qc));
                steps.Add(Step("\uE7BF", session.Ecommerce));
                _root.Children.Add(steps);

                // ---- 2.11: who has the laptop now, hand over forward, send back to any department, report an issue
                var handover = new HandoverPanel(_mgr, _department, () => { Refresh(); _changed?.Invoke(); });
                handover.Refresh(session);
                _root.Children.Add(handover);

                // ---- 2.14: everyone who contributed results to this inspection (Add Tester), from the records
                try
                {
                    var testers = _mgr.Testers(out int unnamed);
                    if (testers.Count > 0 || unnamed > 0)
                    {
                        string line = "Testers in this inspection: " + (testers.Count == 0 ? "nobody is named yet" : string.Join("  ·  ", testers.Select(t => t.Label))) +
                                      (unnamed > 0 ? "  ·  " + unnamed + (unnamed == 1 ? " result" : " results") + " not named yet" : "");
                        var people = new TextBlock { Text = line, FontSize = 12, Foreground = Res("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
                            ToolTip = "A result belongs to the tester set with Add Tester when it was recorded, otherwise to the employee who saved the inspection." };
                        System.Windows.Automation.AutomationProperties.SetName(people, line);
                        _root.Children.Add(people);
                    }
                }
                catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Testers not shown: " + ex.Message); }
            }
            // Problems are never folded away: the two banners below show in both views.
            // ---- a part was swapped after QC PASS
            if (s.HardwareChangedAfterQc != null)
                _root.Children.Add(Banner("Fail", "\uE7BA", "Hardware changed after QC PASS: " + s.HardwareChangedAfterQc.Comment + ". QC must check again.",
                    When(s.HardwareChangedAfterQc.CompletedAt)));

            // ---- returned by QC
            if (s.PendingReturn != null)
                _root.Children.Add(Banner("Fail", "", "Returned" + (s.PendingReturn.TestId == LifecycleEvents.QcReturn ? " by QC" : "") + " to " + s.PendingReturnTarget + ": " + s.PendingReturn.Comment,
                    (DepartmentTransfers.Parse(s.PendingReturn)?.InitiatedBy ?? s.PendingReturn.OperatorName) + ", " + When(s.PendingReturn.CompletedAt)));

            // ---- earlier problems (QC must see that a laptop was repaired, not "always perfect")
            if (expanded && _department == Departments.Qc && s.PreviousIssues.Count > 0)
            {
                var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
                list.Children.Add(new TextBlock { Text = "Fixed earlier (" + s.PreviousIssues.Count + ")", FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Res("TextMuted"), Margin = new Thickness(0, 0, 0, 4) });
                foreach (var i in s.PreviousIssues)
                    list.Children.Add(new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 1, 0, 1),
                        Text = string.Format("{0} · {1}: failed {2} ({3}){4} → {5}passed {6} ({7})", i.Department, i.TestName, When(i.FailedAt), i.FailedBy,
                            string.IsNullOrWhiteSpace(i.FailureNote) ? "" : " \"" + i.FailureNote + "\"",
                            string.IsNullOrWhiteSpace(i.RepairNote) ? "" : "fixed: " + i.RepairNote + " → ", When(i.PassedAt), i.PassedBy),
                    });
                _root.Children.Add(list);
            }
        }

        private static string StageTone(bool done, bool rework, bool current) => rework ? "Fail" : done ? "Pass" : current ? "Warn" : "Neutral";

        // ------------------------------------------------------------------ sales channel (2.13)

        /// <summary>The colour of a channel's badge: the same in both themes, with white text on it.</summary>
        internal static Brush ChannelBrush(string code) =>
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(SalesChannels.Normalize(code) == SalesChannels.Shp ? "#C2410C" : "#1D4ED8"));

        /// <summary>
        /// The channel as a badge: "FC: Facebook & Carousel" or "SHP: Shopee" on its own colour, or an amber
        /// "Sales channel: not selected" while QC has not chosen. The same badge on every screen that shows it.
        /// </summary>
        internal static Border ChannelBadge(string code, double fontSize = 13)
        {
            string channel = SalesChannels.Normalize(code);
            var badge = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center,
                Background = channel == null ? Res("WarnSoft") : ChannelBrush(channel),
                BorderBrush = channel == null ? Res("WarnBrush") : Brushes.Transparent, BorderThickness = new Thickness(channel == null ? 1 : 0),
                Child = new TextBlock { Text = SalesChannels.Label(channel), FontSize = fontSize, FontWeight = FontWeights.SemiBold, Foreground = channel == null ? Res("WarnBrush") : Brushes.White },
            };
            System.Windows.Automation.AutomationProperties.SetName(badge, SalesChannels.Label(channel));
            return badge;
        }

        /// <summary>
        /// "Sales channel" with the badge. In the QC department the two channels are the two buttons: the chosen one is
        /// filled with its colour, so the choice and the label are one thing. Other departments only see the badge.
        /// </summary>
        private FrameworkElement ChannelRow(LifecycleState s)
        {
            string channel = _mgr.SalesChannel();
            var record = _mgr.SalesChannelRecord();
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = "SALES CHANNEL", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });

            bool qcChooses = _department == Departments.Qc && !SettingsService.Store.InGeneralTesting;
            if (!qcChooses)
            {
                row.Children.Add(ChannelBadge(channel));
                row.Children.Add(new TextBlock
                {
                    Text = channel == null ? "QC chooses it on the QC screen." : "Chosen by QC" + (record == null ? "" : ": " + record.OperatorName + ", " + When(record.CompletedAt ?? record.StartedAt)),
                    FontSize = 12, Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
                });
                return row;
            }

            foreach (string code in SalesChannels.Codes)
            {
                string c = code;
                bool chosen = channel == c;
                var b = new Button
                {
                    Style = (Style)Application.Current.FindResource("BaseButton"), Padding = new Thickness(12, 4, 12, 4), MinHeight = 30, Margin = new Thickness(0, 0, 8, 0),
                    FontWeight = FontWeights.SemiBold,
                    Content = chosen ? (object)Ui.State("\uE73E", SalesChannels.Label(c), Brushes.White, 13) : SalesChannels.Label(c),
                    ToolTip = chosen ? "The chosen sales channel." : "Choose " + SalesChannels.Meaning(c) + " as the sales channel of this laptop.",
                };
                if (chosen) { b.Background = ChannelBrush(c); b.BorderBrush = ChannelBrush(c); b.Foreground = Brushes.White; }
                System.Windows.Automation.AutomationProperties.SetName(b, SalesChannels.Label(c) + (chosen ? " (chosen)" : ""));
                b.Click += (o, e) => ChooseChannel(c, s);
                row.Children.Add(b);
            }
            if (channel == null) row.Children.Add(ChannelBadge(null, 12));
            else if (record != null)
                row.Children.Add(new TextBlock { Text = "Chosen by " + record.OperatorName + ", " + When(record.CompletedAt ?? record.StartedAt), FontSize = 12, Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
            return row;
        }

        /// <summary>QC presses a channel. A change is confirmed first; after a QC PASS the choice is fixed.</summary>
        private void ChooseChannel(string code, LifecycleState s)
        {
            var owner = Window.GetWindow(this);
            string current = _mgr.SalesChannel();
            if (current == code) return;
            if (s?.QcDecision != null && s.QcDecision.Status == "PASS")
            {
                Dialogs.Info(owner, "Sales channel", "This laptop has a QC PASS with the sales channel " + SalesChannels.Label(current) + ". It cannot be changed here any more. " +
                    "A correction is made in ITMS by an authorised user, or with \"Save as new inspection\".");
                return;
            }
            if (current != null && Dialogs.Choice(owner, "Sales channel", "Change the sales channel?", "From " + SalesChannels.Label(current) + " to " + SalesChannels.Label(code) + ". The earlier choice stays in the history.", "Go back", "Change") != 1) return;
            if (DashboardGuard.TrySave(this, () => _mgr.SetSalesChannel(code))) { Refresh(); _changed?.Invoke(); }
        }

        private static string When(DateTime? t) => t.HasValue ? t.Value.ToString(t.Value.Date == DateTime.Today ? "HH:mm" : "dd MMM HH:mm") : "";

        private static UIElement IconText(string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            sp.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        /// <summary>One department: name, state in words with a mark, and who saved it and when.</summary>
        internal static FrameworkElement Step(string glyph, DepartmentProgress d)
        {
            string tone = d.State == DepartmentState.Completed ? "Pass" : d.State == DepartmentState.Failed ? "Fail" : d.State == DepartmentState.InProgress ? "Warn" : "Neutral";
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            var line = new WrapPanel();   // on a narrow window the state goes under the name instead of being cut off
            if (!string.IsNullOrEmpty(glyph))
                line.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 15, Foreground = Res(tone + "Brush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            line.Children.Add(new TextBlock { Text = d.Department, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Res("TextPrimary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            line.Children.Add(Ui.State(Ui.StateGlyph(tone), d.Label, Res(tone + "Brush")));
            text.Children.Add(line);
            string who;
            if (d.Reopened != null) who = HandoverPanel.ReopenedText(d) + (string.IsNullOrEmpty(d.CompletedBy) ? "" : ". Earlier: " + d.CompletedBy + ", " + When(d.CompletedAt));
            else if (d.Responsibility == InspectionSessions.ConfirmedByQc) who = "Confirmed by the QC PASS, " + When(d.CompletedAt);
            else if (d.CompletedAt != null && (d.Closing != null || !string.IsNullOrEmpty(d.CompletedBy)))
                who = (string.IsNullOrEmpty(d.CompletedBy) ? "" : d.CompletedBy + ", ") + When(d.CompletedAt) + (d.Closing == null ? " (Final QC in the Hub)" : "");
            else who = d.Result == "RETEST" ? "Tested again, not saved yet" : d.Result == "RECHECK" ? "Hardware changed: check again"
                     : d.State == DepartmentState.InProgress ? "Not saved yet" : "Not started";
            if (d.Closing != null && d.Result == "INCOMPLETE") who += ", saved incomplete";
            text.Children.Add(new TextBlock { Text = who, FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            // The whole step is tinted by its state: green done, red failed, amber in progress, grey not started (2.2.0),
            // with a line in the state's colour on its left. One small icon; no boxed icon tile.
            var tile = new Border { Background = Res(tone + "Soft"), BorderBrush = Res(tone + "Brush"), BorderThickness = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 0, 8, 4), Child = text };
            System.Windows.Automation.AutomationProperties.SetName(tile, d.Department + ": " + d.Label + ". " + who);
            return tile;
        }

        internal static Border Banner(string tone, string glyph, string title, string sub)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 18, Foreground = Res(tone + "Brush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextPrimary") });
            if (!string.IsNullOrEmpty(sub)) t.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Res("TextMuted") });
            sp.Children.Add(t);
            return new Border { Background = Res(tone + "Soft"), BorderBrush = Res(tone + "Brush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 12, 0, 0), Child = sp };
        }

        /// <summary>Equal-width cells that wrap to two rows on narrow / highly scaled screens.</summary>
        /// <summary>The department steps in one row of four; two rows of two when the window is narrow.</summary>
        private sealed class UniformGrid2 : System.Windows.Controls.Primitives.UniformGrid
        {
            public UniformGrid2() { Columns = 4; SizeChanged += (o, e) => { int c = e.NewSize.Width < 700 ? 2 : 4; if (Columns != c) Columns = c; }; }
            public void Add(UIElement e) => Children.Add(e);
        }
    }

    /// <summary>"Save as new inspection": asks who and why, then starts a new inspection of the same laptop.</summary>
    public static class NewInspection
    {
        public static bool Ask(Window owner, InspectionManager mgr, string department)
        {
            try
            {
                var latest = mgr.LatestInspection();
                if (Dialogs.Choice(owner, "Save as new inspection", "Start inspection " + (latest.Number + 1) + " of this laptop?",
                        "A new inspection with its own ID is created for the same laptop and serial number. Inspection " + latest.Number +
                        " and all its results stay unchanged and stay in History.\n\nNo result is copied: Hardware, Software and QC start as Pending and are tested again.",
                        "Cancel", "Start new inspection") != 1) return false;
                var by = FinishInspection.Ask(owner);
                if (by == null) return false;
                string reason = Dialogs.TextInput(owner, "Save as new inspection", "Why is this laptop inspected again? (for example: returned by customer, part replaced)") ?? "";
                var created = mgr.StartNewInspection(by, reason, department);
                Dialogs.Info(owner, "New inspection started", "Inspection " + created.Number + " is now the latest inspection of this laptop.\nID " + created.Id + "\nStarted by " + by.Employee.Name + ".");
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is UnauthorizedAccessException)
            {
                Dialogs.Info(owner, "Save as new inspection", ex.Message);
                return false;
            }
        }
    }

    /// <summary>"Laptop → Timeline": the complete history of this physical laptop, oldest first.</summary>
    public sealed class TimelineWindow : Window
    {
        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

        private static string Sentence(string result) => string.IsNullOrEmpty(result) ? "" : char.ToUpperInvariant(result[0]) + result.Substring(1).ToLowerInvariant();

        public TimelineWindow(InspectionManager mgr) : this(mgr, mgr.Device?.DisplayName, mgr.Device?.SerialNumber, mgr.Inspections(), mgr.Timeline()) { }

        /// <summary>For the screen check: the same window from a given history, without a store.</summary>
        public TimelineWindow(string laptop, string serial, List<InspectionSession> inspections, List<TimelineEntry> entries) : this(null, laptop, serial, inspections, entries) { }

        private TimelineWindow(InspectionManager mgr, string laptop, string serial, List<InspectionSession> inspections, List<TimelineEntry> entries)
        {
            Title = "Laptop history - BBTech Laptop Tool";
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            MinWidth = 520; MinHeight = 380;
            PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            MainWindow.FitToScreen(this, 880, 680);

            var latest = inspections[inspections.Count - 1];
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            root.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(laptop) ? "Laptop" : laptop, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary") });
            root.Children.Add(new TextBlock
            {
                Text = "Serial " + (string.IsNullOrEmpty(serial) ? "not available" : serial) + "   ·   " + inspections.Count + (inspections.Count == 1 ? " inspection" : " inspections") + "   ·   " + entries.Count + " events",
                Foreground = Res("TextMuted"), FontSize = 12, Margin = new Thickness(0, 2, 0, 14),
            });

            // Every inspection of this laptop, newest first: old ones stay readable, the latest is marked.
            var newBtn = new Button { Content = "Save as new inspection…", Style = (Style)Application.Current.FindResource("BaseButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12),
                ToolTip = "Start a new inspection of this laptop. Earlier inspections and their results are kept unchanged." };
            newBtn.Click += (o, a) => { if (mgr != null && NewInspection.Ask(this, mgr, Departments.Qc)) { DialogResult = true; } };
            root.Children.Add(newBtn);
            root.Children.Add(new TextBlock { Text = "Inspections", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Res("TextPrimary"), Margin = new Thickness(0, 0, 0, 6) });
            foreach (var i in Enumerable.Reverse(inspections))
            {
                var box = new StackPanel();
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = "Inspection " + i.Number, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Res("TextPrimary") });
                if (i.IsLatest) head.Children.Add(new Border { Background = Res("BrandSoft"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock { Text = "Latest", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("AccentText") } });
                head.Children.Add(new TextBlock { Text = i.OverallLabel, FontSize = 12, Foreground = Res(i.Overall == DepartmentState.Failed ? "FailBrush" : i.Overall == DepartmentState.Completed ? "PassBrush" : "TextMuted"), Margin = new Thickness(12, 1, 0, 0) });
                box.Children.Add(head);
                box.Children.Add(new TextBlock
                {
                    FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6),
                    Text = (i.StartedAt.HasValue ? "Started " + DisplayFormat.DateTime(i.StartedAt.Value) : "Not started") + (string.IsNullOrEmpty(i.CreatedBy) ? "" : " by " + i.CreatedBy) +
                           (string.IsNullOrEmpty(i.Reason) ? "" : "  ·  " + i.Reason) + (string.IsNullOrEmpty(i.PreviousId) ? "" : "  ·  follows inspection " + (i.Number - 1)) + "\nID " + i.Id,
                });
                var depts = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
                foreach (var dp in i.Departments) depts.Children.Add(LifecyclePanel.Step("", dp));
                box.Children.Add(depts);
                root.Children.Add(new Border { Child = box, Padding = new Thickness(12, 10, 12, 8), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    BorderBrush = Res("CardBorder"), Background = Res("CardBackground") });
            }
            root.Children.Add(new TextBlock { Text = "Everything that happened", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Res("TextPrimary"), Margin = new Thickness(0, 10, 0, 0) });

            string lastDay = null;
            foreach (var e in entries)
            {
                string day = e.At.HasValue ? DisplayFormat.Date(e.At.Value) : "";
                if (day != lastDay) { root.Children.Add(new TextBlock { Text = day, FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Res("TextMuted"), Margin = new Thickness(0, 8, 0, 4) }); lastDay = day; }

                string tone = e.Result == "PASS" || e.Result == "READY" || e.Result == "READY FOR DELIVERY" || e.Result == "FIXED" || e.Result == "SAVED" ? "Pass"
                            : e.Result == "FAIL" || e.Result == "RETURNED" || e.Result == "HOLD" ? "Fail" : e.Result == "SKIPPED" ? "Warn" : "Neutral";
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.Children.Add(new TextBlock { Text = e.At?.ToString("HH:mm") ?? "", FontSize = 12, Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Top });
                var dept = new TextBlock { Text = e.Department, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("TextMuted") };
                Grid.SetColumn(dept, 1); row.Children.Add(dept);

                var mid = new StackPanel();
                bool stage = e.Kind != "TEST";
                mid.Children.Add(new TextBlock { Text = e.Title, FontSize = stage ? 13 : 12, FontWeight = stage ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Res("TextPrimary"), TextWrapping = TextWrapping.Wrap });
                string sub = string.Join("   ·   ", new[] { e.Operator, e.Notes, e.Evidence }.Where(x => !string.IsNullOrWhiteSpace(x)));
                if (sub.Length > 0) mid.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(mid, 2); row.Children.Add(mid);

                var badge = new TextBlock { Text = (tone == "Pass" ? "\u2713 " : tone == "Fail" ? "\u2715 " : tone == "Warn" ? "! " : "") + Sentence(e.Result), FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Foreground = Res(tone == "Neutral" ? "TextMuted" : tone + "Brush"), HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(badge, 3); row.Children.Add(badge);
                root.Children.Add(row);
            }
            if (entries.Count == 0) root.Children.Add(new TextBlock { Text = "Nothing recorded for this laptop yet.", Foreground = Res("TextMuted") });
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        }
    }

    /// <summary>
    /// "Laptop → Details": the technical evidence behind the results. Real identifiers and raw measured values
    /// with their source, so QC never has to take "SSD is good" on trust. Missing values say "Not available" and why.
    /// </summary>
    public sealed class EvidenceWindow : Window
    {
        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

        private static readonly string[] Order = { "identity", "bios", "chassis", "baseboard", "firmware", "tpm", "cpu", "memory", "ram_module", "storage", "battery",
                                                   "gpu", "display", "network", "bluetooth", "audio", "audio_endpoint", "camera", "windows", "office", "driver_health", "driver" };
        private static readonly Dictionary<string, string> Titles = new Dictionary<string, string>
        {
            ["identity"] = "Identity", ["bios"] = "BIOS", ["chassis"] = "Chassis", ["baseboard"] = "Motherboard", ["firmware"] = "Boot / Secure Boot", ["tpm"] = "TPM",
            ["cpu"] = "Processor", ["memory"] = "Memory", ["ram_module"] = "RAM modules", ["storage"] = "Storage and health", ["battery"] = "Battery", ["gpu"] = "Graphics",
            ["display"] = "Display", ["network"] = "Network adapters", ["bluetooth"] = "Bluetooth", ["audio"] = "Audio", ["audio_endpoint"] = "Audio endpoints", ["camera"] = "Camera",
            ["windows"] = "Windows", ["office"] = "Office", ["driver_health"] = "Driver problems", ["driver"] = "Key drivers",
        };

        public EvidenceWindow(InspectionManager mgr)
        {
            Title = "Laptop details - BBTech Laptop Tool";
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            MinWidth = 520; MinHeight = 380;
            PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            MainWindow.FitToScreen(this, 900, 700);

            var inv = mgr.LatestInventory();
            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = mgr.Device?.DisplayName ?? "Laptop", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary") });
            if (inv == null)
            {
                root.Children.Add(new TextBlock { Text = "The technical details are still being read. Close this window and open it again in a moment.", Foreground = Res("TextMuted"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
                Content = root;
                return;
            }
            root.Children.Add(new TextBlock { Text = "Read " + DisplayFormat.DateTime(inv.CapturedAt.ToLocalTime()) + "   ·   values the laptop does not report are shown as \"Not available\"", Foreground = Res("TextMuted"), FontSize = 12, Margin = new Thickness(0, 2, 0, 12) });

            foreach (var cat in Order.Concat(inv.Items.Select(i => i.Category).Distinct().Where(c => !Order.Contains(c))))
            {
                var items = inv.Of(cat).ToList();
                if (items.Count == 0) continue;
                var card = new StackPanel();
                card.Children.Add(new TextBlock { Text = Titles.TryGetValue(cat, out var t) ? t : cat, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary"), Margin = new Thickness(0, 0, 0, 6) });
                foreach (var item in items)
                {
                    if (items.Count > 1 || cat == "storage" || cat == "ram_module")
                        card.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap });
                    var grid = new Grid();
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    int row = 0;
                    foreach (var v in item.Values)
                    {
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        var k = new TextBlock { Text = v.Key.Replace('_', ' '), Foreground = Res("TextMuted"), FontSize = 12, Margin = new Thickness(0, 1, 8, 1) };
                        bool unknown = v.Value == BBTech.Core.Models.InventoryItem.UnknownValue;
                        var val = new TextBlock { Text = unknown ? "Not available" + (string.IsNullOrEmpty(v.Reason) ? "" : " (" + v.Reason.Replace('_', ' ').ToLowerInvariant() + ")") : v.Value, FontSize = 12, Foreground = Res(unknown ? "TextMuted" : "TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
                        Grid.SetRow(k, row); Grid.SetRow(val, row); Grid.SetColumn(val, 1);
                        grid.Children.Add(k); grid.Children.Add(val);
                        row++;
                    }
                    card.Children.Add(grid);
                    card.Children.Add(new TextBlock { Text = "Source: " + item.Source + "   ·   " + item.Confidence, FontSize = 12, Foreground = Res("TextMuted"), Margin = new Thickness(0, 2, 0, 0) });
                }
                root.Children.Add(new Border { Style = (Style)Application.Current.FindResource("Card"), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10), Child = card });
            }
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        }
    }
}
