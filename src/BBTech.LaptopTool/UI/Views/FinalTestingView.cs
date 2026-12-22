using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.FinalTesting;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Components;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// "Final Testing before delivery": a workflow of its own, separate from Hardware Testing and the first inspection.
    /// It works on a laptop that already exists in ITMS: find it (ITMS laptop ID, Stock ID or this computer's hardware
    /// serial, never the model name), confirm it is the laptop on the bench, run the tests and answer ITMS's
    /// checklist, update the existing laptop, wait for Final QC approval, and mark it as shipped. The four steps are
    /// always shown at the top, the laptop's identity under them, and the actions stay at the bottom while the middle
    /// scrolls. 2.16: nobody signs in. The tester, the person who ships and the person who asks for Mark as Sold are
    /// chosen from the employee list of the Inspection Hub; someone outside the E-Commerce team types their full name
    /// to confirm. The tool's normal tests are run from this screen and fill in the matching checklist items.
    /// </summary>
    public sealed class FinalTestingView : UserControl
    {
        private readonly MainWindow _shell;
        private readonly bool _preview;
        private bool _busy;

        // What is known.
        private string _detectedSerial = "";
        private bool _serialRead;
        private FinalLookup _lookup;
        private string _chosenDeviceId;
        private FinalIdentityDecision _identity;
        private bool _bench;
        private FinalTestingRecord _record;
        private List<TestResultRecord> _history = new List<TestResultRecord>();
        private string _notice = "", _noticeTone = "Neutral";
        private string _savedAt = "";

        // Layout.
        private readonly WrapPanel _stages = new WrapPanel { Margin = new Thickness(24, 12, 24, 0) };
        private readonly Border _identityBar = new Border { Margin = new Thickness(24, 10, 24, 0) };
        private readonly Border _noticeBar = new Border { Margin = new Thickness(24, 10, 24, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        private readonly StackPanel _body = new StackPanel { Margin = new Thickness(24, 12, 24, 16) };
        private readonly ScrollViewer _scroll;
        private readonly TextBlock _footerText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly StackPanel _footerButtons = new StackPanel { Orientation = Orientation.Horizontal };

        // Inputs that must survive a redraw.
        private readonly TextBox _search = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), MinWidth = 320, MaxLength = 80 };
        private readonly TextBox _stockConfirm = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), Width = 220, MaxLength = 40, CharacterCasing = CharacterCasing.Upper };
        private readonly TextBox _shipRemarks = new TextBox { FontSize = 13, Padding = new Thickness(8, 6, 8, 6), MaxLength = 500 };

        public FinalTestingView(MainWindow shell) : this(shell, false) { }

        /// <summary>
        /// For the screen check only: the screen in a given state, from sample values. Nothing is asked of the Hub or
        /// ITMS and nothing is saved.
        /// </summary>
        /// <param name="testerChosen">A sample employee is named as tester and as the person who ships.</param>
        /// <param name="outsideTeam">That sample employee is not in the E-Commerce team (name confirmed by typing).</param>
        public static FinalTestingView ForPreview(MainWindow shell, string detectedSerial, FinalLookup lookup, FinalTestingRecord record, string typedStockId = null, bool bench = false, bool testerChosen = false, string chosenDeviceId = null, List<TestResultRecord> history = null, bool outsideTeam = false)
        {
            var v = new FinalTestingView(shell, true) { _detectedSerial = detectedSerial ?? "", _serialRead = true, _lookup = lookup, _record = record, _bench = bench, _chosenDeviceId = chosenDeviceId };
            if (testerChosen)
            {
                v._previewPerson = outsideTeam
                    ? new FinalPerson { EmployeeId = "BBE-0002", Name = "Sample Employee B", Departments = new List<string> { "Hardware" }, ConfirmedName = "Sample Employee B" }
                    : new FinalPerson { EmployeeId = "BBE-0001", Name = "Sample Tester", Departments = new List<string> { "Hardware", "E-Commerce" } };
                if (record != null && record.MadeHere && record.Tester == null) { record.Tester = v._previewPerson; if (record.TesterName.Length == 0) record.TesterName = v._previewPerson.Name; }
            }
            v._history = history ?? new List<TestResultRecord>();
            v._stockConfirm.Text = typedStockId ?? "";
            if (lookup != null) v._identity = FinalIdentity.Evaluate(lookup.Matches, v._detectedSerial, chosenDeviceId, typedStockId);
            v.Render();
            return v;
        }

        private FinalPerson _previewPerson;
        /// <summary>The person who ships, chosen on this screen (the sample person in the screen check).</summary>
        private FinalPerson Shipper => _preview ? _previewPerson : FinalTestingService.Shipper;

        // 2.16: the tool's normal tests, run from this screen.
        private static readonly List<TestEntry> TestEntries = FinalChecklistMap.RunnableTests
            .Select(id => HardwareDashboardView.AllTests.FirstOrDefault(t => t.Id == id)).Where(t => t != null).ToList();
        private TestList _tests;
        private InspectionManager _mgr;
        private bool _mgrLoading, _mgrTried;
        /// <summary>Why a test cannot be run and saved for this laptop from here (null when it can, or when this is not known yet).</summary>
        private string _testsBlocked;
        /// <summary>The moment this Final Testing began: tests recorded from then on belong to it.</summary>
        private DateTime? Since => _record == null ? null : FinalTime.Parse(_record.CreatedAt);

        private FinalTestingView(MainWindow shell, bool preview)
        {
            _shell = shell; _preview = preview;
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AutomationProperties.SetName(_stages, "Workflow: Final Testing, Approval, Ready for Shipment, Shipped");
            root.Children.Add(_stages);
            Grid.SetRow(_identityBar, 1); root.Children.Add(_identityBar);
            Grid.SetRow(_noticeBar, 2); root.Children.Add(_noticeBar);
            _scroll = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            Grid.SetRow(_scroll, 3); root.Children.Add(_scroll);

            // The actions never scroll away.
            var footer = new Border { Background = Ui.Res("CardBackground"), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 10, 24, 12) };
            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _footerText.Foreground = Ui.Res("TextSecondary");
            footerGrid.Children.Add(_footerText);
            Grid.SetColumn(_footerButtons, 1); footerGrid.Children.Add(_footerButtons);
            footer.Child = footerGrid;
            Grid.SetRow(footer, 4); root.Children.Add(footer);
            Content = root;

            AutomationProperties.SetName(_search, "ITMS laptop ID or Stock ID");
            AutomationProperties.SetName(_stockConfirm, "Stock ID on the label");
            _search.KeyDown += async (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await FindAsync(false); } };
            _stockConfirm.TextChanged += (s, e) => { if (_lookup == null || _rendering) return; Evaluate(); RenderKeepingFocus(_stockConfirm); };

            if (!preview)
            {
                Loaded += async (s, e) => { if (!_serialRead) await ReadSerialAsync(); };
                Render();
            }
        }

        private bool _rendering;

        private async Task ReadSerialAsync()
        {
            try
            {
                var d = await DetectionSession.GetOrDetectAsync();
                _detectedSerial = FinalIdentity.UsableSerial(d?.System?.SerialNumber);
                _history = await Task.Run(() => FinalTestingService.ToolHistory(d));
            }
            catch (Exception ex) { AppLog.Warn("Final Testing: this computer's serial could not be read: " + ex.Message); }
            _serialRead = true;
            if (_lookup != null) Evaluate();
            Render();
        }

        // ================================================================== drawing

        private void Render()
        {
            _rendering = true;
            try
            {
                RenderStages();
                RenderIdentity();
                _noticeBar.Visibility = _notice.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (_notice.Length > 0)
                {
                    _noticeBar.Background = Ui.Res(_noticeTone == "Pass" ? "PassSoft" : _noticeTone == "Fail" ? "FailSoft" : _noticeTone == "Warn" ? "WarnSoft" : "NeutralSoft");
                    _noticeBar.BorderBrush = Ui.Res(_noticeTone == "Pass" ? "PassBrush" : _noticeTone == "Fail" ? "FailBrush" : _noticeTone == "Warn" ? "WarnBrush" : "BorderSubtle");
                    var t = new TextBlock { Text = _notice, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextPrimary") };
                    AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Assertive);
                    _noticeBar.Child = t;
                }
                _body.Children.Clear();
                _footerButtons.Children.Clear();
                _footerText.Text = "";
                if (_record == null) RenderFind();
                else if (_record.MadeHere && !_record.AnswersLocked && _record.SoldRequest.Waiting) RenderSoldRequest();
                else if (_record.MadeHere && !_record.AnswersLocked) RenderTest();
                else RenderStatus();
            }
            finally { _rendering = false; }
        }

        private void RenderKeepingFocus(TextBox box)
        {
            int caret = box.CaretIndex;
            Render();
            box.Focus(); box.CaretIndex = Math.Min(caret, box.Text.Length);
        }

        private void Say(string text, string tone = "Neutral") { _notice = text ?? ""; _noticeTone = tone; }

        private void RenderStages()
        {
            _stages.Children.Clear();
            var current = _record?.CurrentStage ?? FinalStage.FinalTesting;
            var names = new[] { "Final Testing", "Approval", "Ready for Shipment", "Shipped" };
            for (int i = 0; i < names.Length; i++)
            {
                bool done = i < (int)current || (current == FinalStage.Shipped && i == 3);
                bool now = i == (int)current && !done;
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 14, 5), Margin = new Thickness(0, 0, 0, 4), BorderThickness = new Thickness(1),
                    Background = Ui.Res(done ? "PassSoft" : now ? "Brand" : "NeutralSoft"), BorderBrush = Ui.Res(done ? "PassBrush" : now ? "Brand" : "BorderSubtle"),
                };
                var brush = done ? Ui.Res("PassBrush") : now ? Brushes.White : Ui.Res("TextMuted");
                chip.Child = Ui.State(done ? "\uE73E" : now ? "\uE915" : "\uEA3A", (i + 1).ToString(CultureInfo.InvariantCulture) + "  " + names[i], brush, 13, now || done);
                AutomationProperties.SetName(chip, names[i] + (done ? ": done" : now ? ": current step" : ": not reached"));
                _stages.Children.Add(chip);
                if (i < names.Length - 1) _stages.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 12, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 4) });
            }
            if (_record != null && _record.Rework)
                _stages.Children.Add(new TextBlock { Text = "Sent back for work", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("FailBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 4) });
        }

        private void RenderIdentity()
        {
            var laptop = _identity?.Laptop;
            // Until the Stock ID was confirmed from the label, it is not shown here to be copied.
            bool hideStock = _record == null && _identity != null && _identity.StockIdRequired && !_identity.Accepted;
            string id = _record?.DeviceId ?? laptop?.DeviceId ?? "", stock = _record?.StockId ?? (hideStock ? "" : laptop?.StockId) ?? "", name = _record?.DeviceName ?? laptop?.DisplayName ?? "";
            string serial = _record != null ? _record.HwSerial : _detectedSerial;
            var grid = new WrapPanel();
            grid.Children.Add(Fact("ITMS LAPTOP ID", id.Length > 0 ? id : "Not chosen yet", id.Length > 0, true));
            grid.Children.Add(Fact("STOCK ID", stock.Length > 0 ? stock : "Not chosen yet", stock.Length > 0, true, 18));
            grid.Children.Add(Fact("HARDWARE SERIAL (THIS COMPUTER)", serial.Length > 0 ? serial : _serialRead ? "Could not be read" : "Reading...", serial.Length > 0, true));
            grid.Children.Add(Fact("MODEL", name.Length > 0 ? name : "Not chosen yet", name.Length > 0, false));
            _identityBar.Child = new Border { Style = Ui.St("Card"), Padding = new Thickness(16, 10, 16, 10), Child = grid };
        }

        private static UIElement Fact(string caption, string value, bool known, bool mono, double size = 14)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 32, 4) };
            sp.Children.Add(new TextBlock { Text = caption, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextMuted") });
            var v = new TextBlock { Text = value, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res(known ? "TextPrimary" : "TextMuted"), TextWrapping = TextWrapping.Wrap };
            if (mono && known) v.FontFamily = new FontFamily("Consolas");
            sp.Children.Add(v);
            return sp;
        }

        // ================================================================== step 1: find the existing laptop

        private void RenderFind()
        {
            var find = new StackPanel();
            find.Children.Add(Heading("Find the existing laptop in ITMS"));
            find.Children.Add(Muted("Final Testing updates a laptop that ITMS already has. Type or scan its ITMS laptop ID or the Stock ID on its label, or use the hardware serial of this computer. A laptop is never searched by its model name."));
            var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            _search.Margin = new Thickness(0, 0, 8, 8);
            Detach(_search); row.Children.Add(_search);
            row.Children.Add(Btn("Find in ITMS", "PrimaryButton", async () => await FindAsync(false), !_busy));
            bool hasSerial = _detectedSerial.Length > 0;
            row.Children.Add(Btn(hasSerial ? "Find by this computer's serial: " + _detectedSerial : _serialRead ? "This computer's serial could not be read" : "Reading this computer's serial...", "BaseButton",
                async () => await FindAsync(true), !_busy && hasSerial));
            find.Children.Add(row);
            _body.Children.Add(Card(find));

            if (_lookup != null) RenderMatches();

            // Work of this tool that ITMS has not confirmed yet.
            if (!_preview)
            {
                List<FinalTestingRecord> waiting;
                try { waiting = FinalTestingService.Store.All().Where(r => r.HasPending || (!r.Shipment.Confirmed && r.SubmitConfirmed && !r.Rework)).Take(12).ToList(); }
                catch (Exception ex) { AppLog.Warn("Final Testing records could not be listed: " + ex.Message); waiting = new List<FinalTestingRecord>(); }
                if (waiting.Count > 0)
                {
                    var list = new StackPanel();
                    list.Children.Add(Heading("Saved on this USB, not finished"));
                    foreach (var r in waiting) list.Children.Add(RecordRow(r));
                    _body.Children.Add(Card(list));
                }
            }

            var laptop = _identity?.Laptop;
            bool accepted = _identity != null && _identity.Accepted && _bench;
            // An ITMS that was not updated cannot record the employee by name: nothing is started and no other way is offered.
            bool updated = _lookup == null || _lookup.NamedTester;
            var draft = accepted && !_preview ? LocalRecords(laptop.DeviceId).FirstOrDefault(r => r.MadeHere && !r.SubmitConfirmed) : null;
            bool waitingDraft = draft != null && draft.SoldRequest.Waiting;
            bool canAsk = accepted && updated && !laptop.CanTest && !waitingDraft && CanAskSold(laptop);
            _footerText.Text = _lookup == null ? "Nothing is sent to ITMS until you choose Update Existing Laptop."
                : !updated ? FinalCode.NamedTesterMissingSentence
                : _identity != null && _identity.Stops ? "This laptop cannot be updated. " + _identity.Message
                : !accepted ? "Confirm the laptop before you start."
                : canAsk ? "ITMS does not let this laptop be tested at its stage. You can ask ITMS to mark it as Sold; Final Testing starts as soon as the request is sent."
                : waitingDraft ? "A Mark as Sold request for this laptop is saved on this USB and not confirmed by ITMS yet."
                : !laptop.CanTest && !laptop.CanShip ? (laptop.CannotTestReason.Length > 0 ? laptop.CannotTestReason : "ITMS does not allow Final Testing for this laptop now.")
                : "The laptop is confirmed.";
            if (accepted && updated && laptop.CanShip && laptop.Round != null)
                _footerButtons.Children.Add(Btn("Go to shipment", "BaseButton", () => OpenShipment(laptop), !_busy));
            if (canAsk)
                _footerButtons.Children.Add(Btn("Request Mark as Sold in ITMS", "PrimaryButton", async () => await RequestSoldAsync(laptop, draft), !_busy));
            else
                _footerButtons.Children.Add(Btn(draft != null ? "Continue Final Testing" : "Start Final Testing", "PrimaryButton", () => StartTesting(laptop, draft), !_busy && accepted && updated && (laptop.CanTest || draft != null)));
        }

        /// <summary>ITMS takes a Mark as Sold request for this laptop from the Laptop Tool.</summary>
        private bool CanAskSold(ItmsLaptopRecord laptop) => _lookup != null && _lookup.SoldRequests && laptop != null && laptop.CanRequestSold;

        /// <summary>"Mark as Sold was requested by NAME on DATE." from what ITMS says; empty when ITMS names no request.</summary>
        private static string SoldLine(FinalSoldRequest q)
        {
            if (q == null) return "";
            var e = new FinalSoldRequestEvent();
            e.Take(q);
            return e.Line;
        }

        private void RenderMatches()
        {
            var matches = _lookup.Matches;
            var d = _identity ?? FinalIdentity.Evaluate(matches, _detectedSerial);
            if (matches.Count > 1)
            {
                var pick = new StackPanel();
                pick.Children.Add(Heading("ITMS has " + matches.Count.ToString(CultureInfo.InvariantCulture) + " laptops that match"));
                pick.Children.Add(Muted("Choose the laptop on the bench. It is accepted only after its Stock ID is typed or scanned."));
                foreach (var m in matches)
                {
                    var match = m;
                    var rb = new RadioButton { GroupName = "final-match", IsChecked = string.Equals(_chosenDeviceId, m.DeviceId, StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 6, 0, 0), FontSize = 14,
                        Content = (m.DisplayName.Length > 0 ? m.DisplayName : "Laptop") + "   ·   stage " + (m.Stage.Length > 0 ? m.Stage : "unknown") + "   ·   hardware serial " + (m.HwSerial.Length > 0 ? m.HwSerial : "not on record") };
                    rb.Checked += (s, e) => { if (_rendering) return; _chosenDeviceId = match.DeviceId; _bench = false; _stockConfirm.Text = ""; Evaluate(); Render(); };
                    pick.Children.Add(rb);
                }
                _body.Children.Add(Card(pick));
            }

            var laptop = d.Laptop;
            if (laptop != null)
            {
                var card = new StackPanel();
                card.Children.Add(Heading("The laptop in ITMS"));
                var rows = new StackPanel();
                FinalUpdateWindow.Row(rows, "ITMS laptop ID", laptop.DeviceId.Length > 0 ? laptop.DeviceId : "None", mono: true);
                FinalUpdateWindow.Row(rows, "Stock ID", d.StockIdRequired && !d.Accepted ? "Shown after you confirm it from the label" : laptop.StockId, mono: true, strong: true);
                FinalUpdateWindow.Row(rows, "Hardware serial on record", laptop.HwSerial.Length > 0 ? laptop.HwSerial : "Not on record in ITMS", mono: laptop.HwSerial.Length > 0);
                FinalUpdateWindow.Row(rows, "Name and model", laptop.DisplayName);
                FinalUpdateWindow.Row(rows, "Stage", laptop.Stage);
                FinalUpdateWindow.Row(rows, "Sale and delivery", laptop.SaleText + (laptop.Channel.Length > 0 ? "   ·   channel " + laptop.Channel : ""));
                FinalUpdateWindow.Row(rows, "Final Testing status", laptop.WorkflowText);
                if (laptop.Round != null) FinalUpdateWindow.Row(rows, "Latest round", RoundLine(laptop.Round));
                if (laptop.Shipment != null) FinalUpdateWindow.Row(rows, "Shipment", "Shipped on " + FinalTime.Local(laptop.Shipment.ShippedAt) + " by " + laptop.Shipment.ShippedByName);
                if (!laptop.CanTest) FinalUpdateWindow.Row(rows, "Final Testing now", laptop.CannotTestReason.Length > 0 ? laptop.CannotTestReason : "Not allowed by ITMS");
                FinalUpdateWindow.Row(rows, "Mark as Sold request", SoldLine(laptop.SoldRequest));
                card.Children.Add(rows);

                card.Children.Add(Section("Previous Final Testing rounds", laptop.Rounds.Select(RoundLine).ToList(), "No earlier round in ITMS."));
                card.Children.Add(Section("Previous inspections and QC decisions", laptop.Inspections.Select(i =>
                    "Request #" + i.RequestNo.ToString(CultureInfo.InvariantCulture) + "   ·   " + i.OverallResult + (i.TestedBy.Length > 0 ? "   ·   tested by " + i.TestedBy : "") + "   ·   " + FinalTime.Local(i.CreatedAt) +
                    (i.DecisionLabel.Length + i.Decision.Length > 0 ? "\nQC decision: " + (i.DecisionLabel.Length > 0 ? i.DecisionLabel : i.Decision) + (i.DecidedByName.Length > 0 ? " by " + i.DecidedByName : "") + (i.DecidedAt.Length > 0 ? " on " + FinalTime.Local(i.DecidedAt) : "") : "\nQC decision: none yet")).ToList(),
                    "No inspection request in ITMS."));
                card.Children.Add(Section("Timeline", laptop.Timeline.Select(t => FinalTime.Local(t.At) + "   ·   " + t.Title + (t.Detail.Length > 0 ? ": " + t.Detail : "") + (t.Actor.Length > 0 ? "   (" + t.Actor + ")" : "")).ToList(), "No events."));
                if (!_preview)
                {
                    var local = LocalRecords(laptop.DeviceId);
                    card.Children.Add(Section("Final Testing done with this tool", local.Select(LocalLine).ToList(), "None on this USB."));
                }
                _body.Children.Add(Card(card));
            }

            // The decision, in words, and what the employee must still do.
            var confirm = new StackPanel();
            string tone = d.Accepted ? "Pass" : d.Stops ? "Fail" : "Warn";
            confirm.Children.Add(Ui.State(Ui.StateGlyph(tone), d.Accepted ? "Identity check passed" : d.Stops ? "Stop" : "Confirmation needed", Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush"), 15));
            var msg = Muted(d.Message); msg.Foreground = Ui.Res("TextPrimary"); msg.Margin = new Thickness(0, 6, 0, 0);
            confirm.Children.Add(msg);
            if (laptop != null && d.HwSerialNotOnRecord)
                confirm.Children.Add(Ui.State(Ui.StateGlyph("Warn"), "The hardware serial is not on record in ITMS. Only the Stock ID ties this laptop to the record.", Ui.Res("WarnBrush"), 13));
            if (laptop != null && d.StockIdRequired && !d.Stops)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                row.Children.Add(new TextBlock { Text = "Stock ID on the label", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                Detach(_stockConfirm); row.Children.Add(_stockConfirm);
                confirm.Children.Add(row);
            }
            if (d.Accepted)
            {
                var bench = new CheckBox { Content = "This is the laptop on the bench", IsChecked = _bench, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
                bench.Checked += (s, e) => { if (_rendering) return; _bench = true; Render(); };
                bench.Unchecked += (s, e) => { if (_rendering) return; _bench = false; Render(); };
                confirm.Children.Add(bench);
            }
            var box = Card(confirm);
            box.Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : "WarnSoft");
            box.BorderBrush = Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush");
            _body.Children.Add(box);

            if (!_lookup.NamedTester)
            {
                var old = new StackPanel();
                old.Children.Add(Ui.State(Ui.StateGlyph("Fail"), "This ITMS website must be updated first", Ui.Res("FailBrush"), 15));
                var why = Muted(FinalCode.NamedTesterMissingSentence + " Nothing can be tested or shipped from here until then, and nothing was changed."); why.Foreground = Ui.Res("TextPrimary"); why.Margin = new Thickness(0, 6, 0, 0);
                old.Children.Add(why);
                var oldCard = Card(old); oldCard.Background = Ui.Res("FailSoft"); oldCard.BorderBrush = Ui.Res("FailBrush");
                _body.Children.Add(oldCard);
            }
            else if (laptop != null && d.Accepted && !laptop.CanTest && CanAskSold(laptop))
            {
                // The laptop is not Sold in ITMS yet: the employee can ask for it from here, and test at once.
                var ask = new StackPanel();
                ask.Children.Add(Ui.State(Ui.StateGlyph("Warn"), "This laptop cannot be tested at its stage in ITMS", Ui.Res("WarnBrush"), 15));
                var why = Muted((laptop.CannotTestReason.Length > 0 ? laptop.CannotTestReason + " " : "") +
                    "You can ask for it from here: Request Mark as Sold in ITMS sends the request with your name, and Final Testing of this laptop starts at once. " +
                    "ITMS staff see the request and press Mark as Sold there. This program never marks a laptop as Sold by itself.");
                why.Foreground = Ui.Res("TextPrimary"); why.Margin = new Thickness(0, 6, 0, 0);
                ask.Children.Add(why);
                var askCard = Card(ask); askCard.Background = Ui.Res("WarnSoft"); askCard.BorderBrush = Ui.Res("WarnBrush");
                _body.Children.Add(askCard);
            }
        }

        private static string RoundLine(FinalRound r) =>
            "Round " + r.RoundNo.ToString(CultureInfo.InvariantCulture) + "   ·   " + r.StatusText + (r.InspectionResult.Length > 0 ? "   ·   result " + FinalResult.Label(r.InspectionResult) : "") +
            (r.InspectedByName.Length > 0 ? "   ·   tested by " + r.InspectedByName : "") + (r.InspectedAt.Length > 0 ? " on " + FinalTime.Local(r.InspectedAt) : "") +
            (r.Source == "laptop_tool" ? "   ·   from the Laptop Tool" : "") +
            (r.QcDecision.Length > 0 ? "\nFinal QC: " + r.QcDecision + (r.QcByName.Length > 0 ? " by " + r.QcByName : "") + (r.QcAt.Length > 0 ? " on " + FinalTime.Local(r.QcAt) : "") + (r.QcNotes.Length > 0 ? ". " + r.QcNotes : "") : "") +
            (r.Issues.Length > 0 ? "\nIssues: " + r.Issues : "") + (r.ReturnStage.Length > 0 ? "\nSent back to " + r.ReturnStage : "");

        private static string LocalLine(FinalTestingRecord r) =>
            FinalTime.Local(r.CreatedAt) + "   ·   " + (r.MadeHere ? FinalResult.Label(r.Result) + (r.TesterName.Length > 0 ? " by " + r.TesterName : "") : "Shipment of a round tested elsewhere") + "   ·   " + StateWords(r);

        private static string StateWords(FinalTestingRecord r) =>
            r.Shipment.Confirmed ? "Shipped, confirmed by ITMS"
            : r.Shipment.Marked ? "Marked as shipped, not confirmed by ITMS yet"
            : r.MadeHere && r.SoldRequest.Waiting ? (r.SoldRequest.State == FinalSendState.Refused ? "Mark as Sold request not taken by ITMS" : "Mark as Sold request not confirmed by ITMS yet")
            : r.MadeHere && r.SubmitState == FinalSendState.Unconfirmed ? "Sent, not confirmed by ITMS yet"
            : r.MadeHere && !r.SubmitConfirmed ? (r.SubmitState == FinalSendState.Refused ? "Not accepted by ITMS" : "Not sent yet")
            : r.Rework ? "Sent back for work"
            : r.CurrentStage == FinalStage.ReadyForShipment ? "Ready for shipment" : "Waiting for Final QC approval";

        private UIElement RecordRow(FinalTestingRecord r)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = true };
            var open = Btn("Open", "BaseButton", () => OpenRecord(r), !_busy);
            DockPanel.SetDock(open, Dock.Right);
            row.Children.Add(open);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = (r.StockId.Length > 0 ? r.StockId : "No Stock ID") + "   ·   " + r.DeviceName, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = LocalLine(r), FontSize = 12, Foreground = Ui.Res("TextSecondary"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(text);
            return row;
        }

        private List<FinalTestingRecord> LocalRecords(string deviceId)
        {
            try { return FinalTestingService.Store.ForLaptop(deviceId); }
            catch (Exception ex) { AppLog.Warn("Final Testing records could not be read: " + ex.Message); return new List<FinalTestingRecord>(); }
        }

        private void Evaluate()
        {
            _identity = _lookup == null ? null : FinalIdentity.Evaluate(_lookup.Matches, _detectedSerial, _chosenDeviceId, _stockConfirm.Text);
            if (_identity == null || !_identity.Accepted) _bench = false;
        }

        private async Task FindAsync(bool bySerial)
        {
            if (_busy || _preview) return;
            FinalIdentity.ReadSearch(_search.Text, out string deviceId, out string stockId);
            if (bySerial) { deviceId = ""; stockId = ""; }
            else if (deviceId.Length == 0 && stockId.Length == 0) { Say("Type or scan the ITMS laptop ID or the Stock ID first.", "Warn"); Render(); return; }
            _busy = true; _lookup = null; _identity = null; _chosenDeviceId = null; _bench = false; _stockConfirm.Text = "";
            Say("Asking ITMS...");
            Render();
            try
            {
                var connection = await FinalTestingService.ConnectAsync();
                if (!connection.Ready) { Say(connection.Problem, "Fail"); return; }
                // Exactly one way of finding per request: the ID or Stock ID that was typed, or this computer's serial.
                var reply = await connection.Client.LookupAsync(deviceId, stockId, bySerial ? _detectedSerial : null);
                FinalTestingService.Note(reply);
                if (!reply.Ok) { Say(reply.Message, reply.Unconfirmed ? "Warn" : "Fail"); return; }
                _lookup = reply.Value;
                Evaluate();
                Say(_lookup.Matches.Count == 0 ? _identity.Message : !_lookup.NamedTester ? FinalCode.NamedTesterMissingSentence : "", "Fail");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Final Testing lookup failed: " + ex.GetType().Name + ": " + ex.Message);
                Say("The laptop could not be looked up. Try again.", "Fail");
            }
            finally { _busy = false; Render(); }
        }

        private void StartTesting(ItmsLaptopRecord laptop, FinalTestingRecord draft)
        {
            if (_busy || _preview || _identity == null || !_identity.Accepted || !_bench) return;
            try
            {
                var workflow = FinalTestingService.Workflow;
                if (draft != null && draft.SoldRequest.Waiting)
                    _record = draft;   // the request is sent again from its own screen, with the same id
                else if (draft != null)
                {
                    // The same record goes on, with the checklist ITMS has now.
                    string stop = workflow.RefreshBeforeSubmit(draft, _lookup);
                    if (stop != null) { Say(stop, "Fail"); Render(); return; }
                    _record = draft;
                }
                else
                    _record = workflow.Start(_lookup, _identity, _detectedSerial, ItmsService.Authorization, AppPaths.Version, FinalTestingService.ComputerReference, FinalTestingService.UsbId, _history);
                AppLog.Info("Final Testing started for ITMS laptop " + _record.DeviceId + " (record " + _record.RecordId + ").");
                _savedAt = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                Say("");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Final Testing could not be started: " + ex.Message);
                Say(ex is InvalidOperationException ? ex.Message : "The Final Testing record could not be saved. Check that the USB is connected and not full.", "Fail");
            }
            Render();
            _scroll.ScrollToTop();
            // Like a normal inspection: the first thing is who is testing. Going back leaves the name open; it is asked for again before a test is run or anything is sent.
            if (_record != null && _record.MadeHere && !_record.AnswersLocked && !_record.SoldRequest.Waiting && FinalPerson.Problem(_record.Tester, FinalTestingWorkflow.TesterWords) != null)
                ChooseTester();
        }

        // ================================================================== "Request Mark as Sold in ITMS"

        /// <summary>
        /// The laptop is not Sold in ITMS yet, so ITMS does not let it be tested. The employee asks for Mark as Sold
        /// from here: who asks is chosen like the tester, the request is saved on the USB with an id of its own, sent,
        /// and after ITMS confirmed it the Final Testing of this laptop starts at once. ITMS staff press Mark as Sold
        /// there; this program never does.
        /// </summary>
        private async Task RequestSoldAsync(ItmsLaptopRecord laptop, FinalTestingRecord draft)
        {
            if (_busy || _preview || _identity == null || !_identity.Accepted || !_bench || !CanAskSold(laptop)) return;
            var who = FinalPersonDialog.Ask(Window.GetWindow(this), "Who asks for Mark as Sold?", "Send the request", FinalTestingService.Tester);
            if (who == null) return;
            try
            {
                var workflow = FinalTestingService.Workflow;
                var r = draft ?? workflow.Start(_lookup, _identity, _detectedSerial, ItmsService.Authorization, AppPaths.Version, FinalTestingService.ComputerReference, FinalTestingService.UsbId, _history, forSoldRequest: true);
                var made = workflow.MarkSoldRequest(r, who);
                if (made == null) { Say(FinalTestingWorkflow.SoldRequestBlocker(r, who) ?? "The request could not be made.", "Warn"); Render(); return; }
                AppLog.Info("Final Testing: Mark as Sold request made for ITMS laptop " + r.DeviceId + " (event " + made.EventId + ").");
                FinalTestingService.SetTester(who);
                _record = r;
            }
            catch (Exception ex)
            {
                AppLog.Warn("The Mark as Sold request could not be saved: " + ex.Message);
                Say(ex is InvalidOperationException ? ex.Message : "The request could not be saved on the USB, so nothing was sent. Check that the USB is connected and not full.", "Fail");
                Render();
                return;
            }
            await SendSoldRequestAsync();
        }

        /// <summary>Sends the request of the open record (again, with the same id). On success the Final Testing goes on in the same record.</summary>
        private async Task SendSoldRequestAsync()
        {
            if (_busy || _preview || _record == null || !_record.SoldRequest.Waiting) return;
            var r = _record;
            _busy = true; Say("Sending the Mark as Sold request to ITMS..."); Render();
            try
            {
                var workflow = FinalTestingService.Workflow;
                var connection = await FinalTestingService.ConnectAsync(r);
                if (!connection.Ready) { Say(connection.Problem + " The request stays saved on this USB.", "Fail"); return; }
                var reply = await workflow.RequestSoldAsync(connection.Client, r);
                FinalTestingService.Note(reply);
                if (!reply.Ok)
                {
                    Say(reply.Message + (reply.Unconfirmed ? " The request is saved on this USB and is sent again with the same id, so ITMS cannot open it twice." : " ITMS opened no request."), reply.Unconfirmed ? "Warn" : "Fail");
                    return;
                }
                // The test starts at once: with the checklist ITMS has now.
                string stop = null;
                var fresh = await connection.Client.LookupAsync(r.DeviceId, null, null);
                FinalTestingService.Note(fresh);
                if (fresh.Ok) stop = workflow.RefreshBeforeSubmit(r, fresh.Value);
                else if (r.Checklist.Count == 0) stop = "The checklist could not be fetched yet. " + fresh.Message;
                if (FinalPerson.Problem(r.Tester, FinalTestingWorkflow.TesterWords) != null) workflow.ChooseTester(r, r.SoldRequest.RequestedBy);
                _savedAt = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                Say("ITMS has the request" + (reply.Value.AlreadyRequested ? " (it was already open)" : "") + ". " + r.SoldRequest.Line + " ITMS staff mark the laptop as Sold there." +
                    (stop == null ? " Final Testing can start now." : " " + stop), stop == null ? "Pass" : "Warn");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Mark as Sold request failed: " + ex.GetType().Name + ": " + ex.Message);
                Say("The request stopped because of an unexpected problem. It is saved on this USB; send it again.", "Warn");
            }
            finally { _busy = false; Render(); _scroll.ScrollToTop(); }
        }

        /// <summary>A Mark as Sold request that ITMS has not confirmed: the test waits for it. Sending again is safe.</summary>
        private void RenderSoldRequest()
        {
            var r = _record;
            var q = r.SoldRequest;
            bool refused = q.State == FinalSendState.Refused;
            string tone = refused ? "Fail" : "Warn";
            var box = new StackPanel();
            box.Children.Add(Ui.State(Ui.StateGlyph(tone, true), refused ? "ITMS did not take the Mark as Sold request" : q.Attempts == 0 ? "The Mark as Sold request has not been sent yet" : "Mark as Sold request: not confirmed by ITMS yet. Retry is safe.",
                Ui.Res(refused ? "FailBrush" : "WarnBrush"), 17));
            var text = Muted((q.LastMessage.Length > 0 && q.Attempts > 0 ? q.LastMessage + " " : "") + "Asked by " + (q.RequestedBy?.Display ?? "an employee") + " on " + FinalTime.Local(q.RequestedAt) +
                ". Final Testing of this laptop starts when ITMS has the request. Sending it again uses the same request id, so ITMS cannot open it twice.");
            text.Foreground = Ui.Res("TextPrimary"); text.Margin = new Thickness(0, 6, 0, 0);
            box.Children.Add(text);
            var card = Card(box);
            card.Background = Ui.Res(refused ? "FailSoft" : "WarnSoft"); card.BorderBrush = Ui.Res(refused ? "FailBrush" : "WarnBrush");
            _body.Children.Add(card);
            _footerText.Text = "Saved on this USB. Nothing is lost.";
            _footerButtons.Children.Add(Btn("Find another laptop", "LinkButton", LeaveRecord, !_busy));
            if (refused)
                _footerButtons.Children.Add(Btn("Choose another name", "BaseButton", () =>
                {
                    if (_busy || _preview) return;
                    var who = FinalPersonDialog.Ask(Window.GetWindow(this), "Who asks for Mark as Sold?", "Use this name", q.RequestedBy);
                    if (who == null) return;
                    try { FinalTestingService.Workflow.MarkSoldRequest(r, who); } catch (Exception ex) { AppLog.Warn("The Mark as Sold request could not be saved: " + ex.Message); }
                    Render();
                }, !_busy));
            _footerButtons.Children.Add(Btn("Send the request again", "PrimaryButton", async () => await SendSoldRequestAsync(), !_busy));
        }

        private void OpenShipment(ItmsLaptopRecord laptop)
        {
            if (_busy || _preview || _identity == null || !_identity.Accepted || !_bench) return;
            try
            {
                var existing = LocalRecords(laptop.DeviceId).FirstOrDefault(r => r.CheckId.Length > 0 && r.CheckId == laptop.Round.CheckId && !r.Shipment.Confirmed);
                if (existing != null) { FinalTestingWorkflow.ApplyLaptop(existing, laptop); FinalTestingService.Store.Save(existing); _record = existing; }
                else _record = FinalTestingService.Workflow.StartShipmentOnly(_lookup, _identity, _detectedSerial, ItmsService.Authorization, AppPaths.Version, FinalTestingService.ComputerReference, FinalTestingService.UsbId);
                _record.ItmsCheckedAt = FinalTime.Iso(DateTime.UtcNow);
                Say("");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Shipment could not be opened: " + ex.Message);
                Say(ex is InvalidOperationException ? ex.Message : "The record could not be saved. Check that the USB is connected and not full.", "Fail");
            }
            Render();
        }

        private void OpenRecord(FinalTestingRecord r)
        {
            if (_busy || _preview) return;
            // A test that can still be changed belongs to the laptop it was started on.
            if (r.MadeHere && !r.AnswersLocked && FinalIdentity.Compact(r.HwSerial) != FinalIdentity.Compact(_detectedSerial))
            {
                Say("This Final Testing was started on another laptop (hardware serial " + (r.HwSerial.Length > 0 ? r.HwSerial : "not read") + "). It can only be continued on that laptop. Find the laptop of this computer in ITMS instead.", "Fail");
                Render();
                return;
            }
            _record = r; _lookup = null; _identity = null;
            Say(FinalIdentity.Compact(r.HwSerial) != FinalIdentity.Compact(_detectedSerial) ? "This computer is not the laptop of this record. Only sending, the approval check and the shipment are possible here." : "", "Warn");
            Render();
        }

        // ================================================================== step 2: the test

        private void RenderTest()
        {
            var r = _record;
            if (!_preview && !_mgrTried) { var opening = EnsureTestsAsync(); }

            // Who tests, when, and the laptop: like the top of a normal inspection.
            var tester = r.Tester;
            bool named = FinalPerson.Problem(tester, FinalTestingWorkflow.TesterWords) == null;
            var who = new WrapPanel();
            who.Children.Add(Fact("TESTER", tester != null ? tester.Display : r.TesterName.Length > 0 ? r.TesterName : "Not chosen yet", tester != null || r.TesterName.Length > 0, false));
            who.Children.Add(Fact("DATE AND TIME", DateTime.Now.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture), true, false));
            who.Children.Add(Fact("LAPTOP IN ITMS", (r.Stage.Length > 0 ? "Stage " + r.Stage : "") + (r.Sold ? (r.Stage.Length > 0 ? ", " : "") + "Sold" : ""), true, false));
            var choose = Btn(named ? "Change tester" : "Choose tester", named ? "BaseButton" : "PrimaryButton", ChooseTester, !_busy);
            choose.VerticalAlignment = VerticalAlignment.Center;
            who.Children.Add(choose);
            var whoCard = new StackPanel();
            whoCard.Children.Add(who);
            if (tester != null && !tester.Ecommerce)
                whoCard.Children.Add(Ui.State(Ui.StateGlyph(named ? "Warn" : "Fail"), named ? "Not in the E-Commerce team. Confirmed by typing the full name; ITMS records that."
                    : "Not in the E-Commerce team, and the full name was not typed. Choose the tester again and confirm the name.", Ui.Res(named ? "WarnBrush" : "FailBrush"), 13, false));
            else if (tester == null)
                whoCard.Children.Add(Muted("Choose your name from the employee list. No sign-in and no code. The name is recorded in ITMS with this Final Testing."));
            if (r.SoldRequest.Line.Length > 0)
                whoCard.Children.Add(Ui.State("\uE946", r.SoldRequest.Line + (r.SoldRequest.OpenInItms ? " ITMS staff mark the laptop as Sold there; testing does not wait for it." : ""), Ui.Res("AccentText"), 13, false));
            _body.Children.Add(Card(whoCard));

            if (r.SubmitState == FinalSendState.Refused && r.SubmitLastMessage.Length > 0)
            {
                var refused = Card(new TextBlock { Text = "ITMS did not accept the last sending. " + r.SubmitLastMessage + " Nothing was recorded in ITMS. Correct it and use Update Existing Laptop again.", TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                refused.Background = Ui.Res("FailSoft"); refused.BorderBrush = Ui.Res("FailBrush");
                _body.Children.Add(refused);
            }

            var earlier = _preview ? new List<FinalTestingRecord>() : LocalRecords(r.DeviceId).Where(x => x.RecordId != r.RecordId).ToList();
            var itmsRounds = _identity?.Laptop?.Rounds ?? new List<FinalRound>();
            if (earlier.Count + itmsRounds.Count > 0)
                _body.Children.Add(Card(Section("Previous rounds (" + (earlier.Count + itmsRounds.Count).ToString(CultureInfo.InvariantCulture) + ")", itmsRounds.Select(RoundLine).Concat(earlier.Select(x => "This tool: " + LocalLine(x))).ToList(), "")));

            // The tests, as in a normal inspection: the same tiles and the same test windows.
            var inside = InsideResults();
            if (_tests == null) _tests = new TestList(TestEntries, RunTest, TestHistory);
            _tests.Manager = _mgr != null && _mgr.CanSave ? _mgr : null;
            var counts = _tests.Refresh(id => inside.Where(x => x.TestId == id).OrderBy(x => x.CompletedAt ?? x.StartedAt ?? DateTime.MinValue).LastOrDefault(), id => inside.Count(x => x.TestId == id));
            var tests = new StackPanel();
            var testsHead = new DockPanel { LastChildFill = true };
            var summary = new TextBlock { Text = TestList.Summary(counts, _tests.Ids.Count), FontSize = 13, Foreground = Ui.Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(summary, Dock.Right);
            testsHead.Children.Add(summary);
            testsHead.Children.Add(Heading("Tests"));
            tests.Children.Add(testsHead);
            tests.Children.Add(Muted("Run the tests as in a normal inspection. Each result is saved in this laptop's history, goes into this Final Testing, and fills in the checklist item it belongs to. You can still change every answer."));
            if (_testsBlocked != null)
                tests.Children.Add(Ui.State(Ui.StateGlyph("Warn"), "Tests cannot be run from here: " + _testsBlocked + " Answer the checklist by hand.", Ui.Res("WarnBrush"), 13, false));
            else if (_mgrLoading)
                tests.Children.Add(Muted("Reading this laptop's records..."));
            Detach(_tests);
            _tests.Margin = new Thickness(0, 6, 0, 0);
            tests.Children.Add(_tests);
            _body.Children.Add(Card(tests));

            // The checklist, exactly as ITMS gave it.
            if (r.Checklist.Count == 0)
            {
                var none = new StackPanel();
                none.Children.Add(Ui.State(Ui.StateGlyph("Warn"), "The checklist from ITMS is not here yet", Ui.Res("WarnBrush"), 15));
                none.Children.Add(Muted("The checklist always comes from ITMS. Ask ITMS for it again; the tests above can be run in the meantime."));
                var get = Btn("Get the checklist from ITMS", "BaseButton", async () => await RefreshChecklistAsync(), !_busy);
                get.HorizontalAlignment = HorizontalAlignment.Left; get.Margin = new Thickness(0, 6, 0, 0);
                none.Children.Add(get);
                _body.Children.Add(Card(none));
            }
            foreach (var group in FinalChecklist.Groups(r.Checklist))
            {
                var g = new StackPanel();
                g.Children.Add(Heading(group.Key));
                foreach (var item in group.Value) g.Children.Add(ItemRow(item, inside));
                _body.Children.Add(Card(g));
            }

            var notes = new StackPanel();
            notes.Children.Add(Heading("Overall remarks"));
            notes.Children.Add(Area(r.Notes, 2000, t => r.Notes = t, "Overall remarks"));
            notes.Children.Add(Heading("Issues found"));
            notes.Children.Add(Area(r.Issues, 2000, t => r.Issues = t, "Issues found"));
            _body.Children.Add(Card(notes));

            // The result.
            var blockers = FinalChecklist.PassBlockers(r.Checklist, r.Answers);
            if (blockers.Any && r.Result == FinalResult.Pass) r.Result = "";
            var result = new StackPanel();
            result.Children.Add(Heading("Result"));
            var choices = new WrapPanel();
            choices.Children.Add(ResultChoice(FinalResult.Pass, "Passed", "Pass", !blockers.Any));
            choices.Children.Add(ResultChoice(FinalResult.Fail, "Failed", "Fail", true));
            choices.Children.Add(ResultChoice(FinalResult.NeedsCorrection, "Needs correction", "Warn", true));
            result.Children.Add(choices);
            if (blockers.Any)
            {
                var why = Muted("Passed is not possible yet (" + blockers.Count.ToString(CultureInfo.InvariantCulture) + " items):\n" + string.Join("\n", blockers.Lines()));
                why.Foreground = Ui.Res("TextSecondary");
                result.Children.Add(why);
            }
            if (r.Result == FinalResult.Fail && !r.Sold)
            {
                var back = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                back.Children.Add(new TextBlock { Text = "Send the laptop back to", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                var combo = new ComboBox { MinWidth = 200, FontSize = 13 };
                foreach (string stage in r.ReturnStages) combo.Items.Add(stage);
                combo.SelectedItem = r.ReturnStages.Contains(r.ReturnStage) ? r.ReturnStage : null;
                combo.SelectionChanged += (s, e) => { if (_rendering) return; r.ReturnStage = combo.SelectedItem as string ?? ""; Save(); RenderFooterForTest(); };
                AutomationProperties.SetName(combo, "Send the laptop back to");
                back.Children.Add(combo);
                result.Children.Add(back);
            }
            else if (r.Result == FinalResult.Fail) result.Children.Add(Muted("This laptop is Sold in ITMS, so it is not sent back to a stage."));
            if (r.Result != FinalResult.Fail || r.Sold) r.ReturnStage = "";
            _body.Children.Add(Card(result));
            RenderFooterForTest();
        }

        private void RenderFooterForTest()
        {
            var r = _record;
            _footerButtons.Children.Clear();
            var problems = FinalTestingWorkflow.SubmitProblems(r);
            // Without the tester's name (and the typed name of someone outside the E-Commerce team) nothing can be sent.
            string who = FinalPerson.Problem(r.Tester, FinalTestingWorkflow.TesterWords);
            if (who != null) problems.Insert(0, who);
            _footerText.Text = FinalChecklist.Summary(r.Checklist, r.Answers) + (_savedAt.Length > 0 ? "   ·   saved on this USB at " + _savedAt : "") +
                               (problems.Count > 0 ? "\n" + problems[0] : "\nResult: " + FinalResult.Label(r.Result) + ". Ready for Update Existing Laptop.");
            _footerButtons.Children.Add(Btn("Find another laptop", "LinkButton", LeaveRecord, !_busy));
            _footerButtons.Children.Add(Btn("Save", "BaseButton", () => { Save(); RenderFooterForTest(); }, !_busy));
            _footerButtons.Children.Add(Btn("Update Existing Laptop", "PrimaryButton", OpenUpdate, !_busy && problems.Count == 0));
        }

        private UIElement ItemRow(FinalChecklistItem item, List<TestResultRecord> inside)
        {
            var r = _record;
            var row = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
            var top = new DockPanel { LastChildFill = true };
            var answers = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(answers, Dock.Right);
            string current = FinalChecklist.Answer(r.Answers, item.Key);
            foreach (string a in FinalChecklist.AllowedAnswers(item))
            {
                string answer = a;
                bool on = current == a;
                string tone = a == FinalAnswer.Pass ? "Pass" : a == FinalAnswer.Fail ? "Fail" : a == FinalAnswer.NotTested ? "Warn" : "Neutral";
                var b = new Button
                {
                    Content = FinalAnswer.Label(a), Style = Ui.St("BaseButton"), MinWidth = 76, MinHeight = 30, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3), FontSize = 13, IsEnabled = !_busy,
                    FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                };
                if (on)
                {
                    b.Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : tone == "Warn" ? "WarnSoft" : "NeutralSoft");
                    b.BorderBrush = Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : tone == "Warn" ? "WarnBrush" : "LineStrong");
                    b.BorderThickness = new Thickness(2);
                }
                AutomationProperties.SetName(b, item.Label + ": " + FinalAnswer.Label(a) + (on ? " (chosen)" : ""));
                // A second press on the chosen answer takes it back: an item may stay unanswered. An answer pressed here is the tester's own.
                b.Click += (s, e) =>
                {
                    if (FinalChecklist.Answer(r.Answers, item.Key) == answer) r.Answers.Remove(item.Key); else r.Answers[item.Key] = answer;
                    FinalChecklistMap.AnsweredByHand(r, item.Key);
                    Save(); RenderKeepingScroll();
                };
                answers.Children.Add(b);
            }
            top.Children.Add(answers);
            top.Children.Add(new TextBlock { Text = item.Label, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(top);

            // The tests of this item: run from here, and what they found. A result of this Final Testing fills the answer in;
            // an earlier result of this tool is only shown and offered.
            var testIds = FinalChecklistMap.TestsFor(item.Key);
            var now = FinalChecklistMap.Suggest(item.Key, inside);
            var before = now.HasEvidence ? new FinalSuggestion() : FinalChecklistMap.Suggest(item.Key, _history);
            if (testIds.Count > 0 || now.HasEvidence || before.HasEvidence)
            {
                var hint = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
                if (now.HasEvidence)
                    hint.Children.Add(new TextBlock { Text = "Tested now: " + string.Join("; ", now.Evidence.Select(e => e.Label + " " + e.Status)) +
                        (r.AnswerSources.ContainsKey(item.Key) ? ". The answer was filled in from the test; you can change it." : now.Answer.Length == 0 ? ". No answer is filled in for this result: you decide." : "."),
                        FontSize = 12, Foreground = Ui.Res("TextSecondary"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                else if (before.HasEvidence)
                {
                    hint.Children.Add(new TextBlock { Text = "Recorded earlier by this tool: " + before.Text, FontSize = 12, Foreground = Ui.Res("TextSecondary"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                    if (before.Answer.Length > 0 && current != before.Answer)
                    {
                        string offered = before.Answer;
                        var use = Btn("Use this: " + FinalAnswer.Label(offered), "LinkButton", () => { r.Answers[item.Key] = offered; FinalChecklistMap.AnsweredByHand(r, item.Key); Save(); RenderKeepingScroll(); }, !_busy);
                        use.Margin = new Thickness(10, 0, 0, 0);
                        hint.Children.Add(use);
                    }
                }
                foreach (string id in testIds)
                {
                    var entry = TestEntries.FirstOrDefault(t => t.Id == id);
                    if (entry == null) continue;
                    bool ran = inside.Any(x => x.TestId == id);
                    var run = Btn((ran ? "Test again: " : "Run test: ") + entry.Title, "LinkButton", () => RunTest(entry), !_busy && _testsBlocked == null);
                    run.Margin = new Thickness(hint.Children.Count == 0 ? 0 : 12, 0, 0, 0);
                    hint.Children.Add(run);
                }
                row.Children.Add(hint);
            }

            var remark = new TextBox { Text = r.Remarks.TryGetValue(item.Key, out string text) ? text : "", FontSize = 12, Padding = new Thickness(6, 3, 6, 3), MaxLength = FinalChecklist.MaxRemark, Margin = new Thickness(0, 4, 0, 0), IsEnabled = !_busy, ToolTip = "Remark for this item (optional)" };
            AutomationProperties.SetName(remark, "Remark for " + item.Label);
            remark.TextChanged += (s, e) => { if (remark.Text.Trim().Length == 0) r.Remarks.Remove(item.Key); else r.Remarks[item.Key] = remark.Text; };
            remark.LostFocus += (s, e) => Save();
            row.Children.Add(remark);
            row.Children.Add(new Border { Height = 1, Background = Ui.Res("BorderSubtle"), Margin = new Thickness(0, 8, 0, 0) });
            return row;
        }

        // ------------------------------------------------------------------ the tool's normal tests, inside Final Testing

        /// <summary>The results recorded since this Final Testing began: ordinary tests only, deleted ones left out.</summary>
        private List<TestResultRecord> InsideResults() =>
            FinalChecklistMap.Since(_history, Since).Where(x => !x.Deleted && !string.IsNullOrEmpty(x.TestId) && LifecycleEvents.IsPlainTest(x.TestId) && ResultDisplay.For(x.Status).Done).ToList();

        /// <summary>Opens this laptop's records so that a test run from here is saved like any other test. Nothing is sent by it.</summary>
        private async Task EnsureTestsAsync()
        {
            if (_preview || _mgrTried) return;
            _mgrTried = true; _mgrLoading = true;
            try
            {
                var m = new InspectionManager();
                var readiness = await m.InitializeAsync();
                _testsBlocked = m.SaveBlockedReason(readiness);
                _mgr = m;
                if (_testsBlocked == null) _history = await Task.Run(() => m.History());
            }
            catch (Exception ex)
            {
                AppLog.Warn("Final Testing: this laptop's records could not be opened for tests: " + ex.Message);
                _testsBlocked = "this laptop's records could not be opened.";
            }
            finally { _mgrLoading = false; }
            if (_record != null && _record.MadeHere && !_record.AnswersLocked && !_record.SoldRequest.Waiting) { TakeOverResults(null); RenderKeepingScroll(); }
        }

        /// <summary>
        /// After a test: its result goes into the record ("results" for ITMS) and fills in the checklist items the
        /// test belongs to. Returns the labels of the items whose answer changed.
        /// </summary>
        private List<string> TakeOverResults(string testId)
        {
            var r = _record;
            var changed = new List<string>();
            if (r == null || !r.MadeHere || r.AnswersLocked) return changed;
            if (testId != null) changed = FinalChecklistMap.Prefill(r, _history, Since, testId).Select(k => r.Checklist.FirstOrDefault(i => i.Key == k)?.Label ?? k).ToList();
            r.ToolResults = FinalChecklistMap.Results(r.Checklist, _history, Since);
            Save();
            return changed;
        }

        private void RunTest(TestEntry t)
        {
            if (_busy || _preview || _record == null || !_record.MadeHere || _record.AnswersLocked) return;
            var r = _record;
            // Every result names its tester: the tester of this Final Testing is asked for first.
            if (FinalPerson.Problem(r.Tester, FinalTestingWorkflow.TesterWords) != null) { ChooseTester(); if (FinalPerson.Problem(r.Tester, FinalTestingWorkflow.TesterWords) != null) return; }
            if (_mgr == null) { Dialogs.Info(Window.GetWindow(this), t.Title, "This laptop's records are still being read. Try again in a moment."); return; }
            bool recorded;
            _busy = true;   // one test window at a time
            try { recorded = FinalTestingService.AsFinalTester(r.Tester, () => TestRunner.Run(this, _shell, _mgr, _testsBlocked, t, Departments.Hardware)); }
            catch (Exception ex) { AppLog.Warn("Final Testing: the test could not be run: " + ex.Message); recorded = false; }
            finally { _busy = false; }
            if (!recorded) { Render(); return; }
            try { _history = _mgr.History(); } catch (Exception ex) { AppLog.Warn("Final Testing: the laptop's history could not be read after the test: " + ex.Message); }
            var latest = InsideResults().Where(x => x.TestId == t.Id).OrderBy(x => x.CompletedAt ?? x.StartedAt ?? DateTime.MinValue).LastOrDefault();
            var changed = TakeOverResults(t.Id);
            string word = latest == null ? "recorded" : ResultDisplay.For(latest.Status).Word;
            Say(t.Title + ": " + word + ". Saved in this laptop's history and in this Final Testing." +
                (changed.Count > 0 ? " Filled in on the checklist: " + string.Join(", ", changed) + ". You can still change it." : ""),
                latest != null && latest.Status == "PASS" ? "Pass" : latest != null && latest.Status == "FAIL" ? "Fail" : "Neutral");
            RenderKeepingScroll();
        }

        private void TestHistory(TestEntry t)
        {
            if (_preview || _mgr == null || !_mgr.CanSave) return;
            TestRunner.History(this, _mgr, t.Title + " results", new[] { t }, Departments.Hardware, () =>
            {
                try { _history = _mgr.History(); } catch (Exception ex) { AppLog.Warn("Final Testing: the laptop's history could not be read: " + ex.Message); }
                TakeOverResults(null);
                RenderKeepingScroll();
            });
        }

        /// <summary>Asks ITMS for the laptop again and takes over the checklist it has now (for a record that has none yet).</summary>
        private async Task RefreshChecklistAsync()
        {
            if (_busy || _preview || _record == null) return;
            _busy = true; Say("Asking ITMS..."); Render();
            try
            {
                var connection = await FinalTestingService.ConnectAsync(_record);
                if (!connection.Ready) { Say(connection.Problem, "Fail"); return; }
                var fresh = await connection.Client.LookupAsync(_record.DeviceId, null, null);
                FinalTestingService.Note(fresh);
                if (!fresh.Ok) { Say(fresh.Message, fresh.Unconfirmed ? "Warn" : "Fail"); return; }
                string stop = FinalTestingService.Workflow.RefreshBeforeSubmit(_record, fresh.Value);
                Say(stop ?? "", "Warn");
            }
            catch (Exception ex)
            {
                AppLog.Warn("The checklist could not be fetched: " + ex.GetType().Name + ": " + ex.Message);
                Say("ITMS could not be asked. Try again.", "Warn");
            }
            finally { _busy = false; Render(); }
        }

        /// <summary>Who does this Final Testing: from the employee list, like at Finish Inspection. Saved in the record at once.</summary>
        private void ChooseTester()
        {
            if (_busy || _preview || _record == null) return;
            var who = FinalPersonDialog.Ask(Window.GetWindow(this), "Who does the Final Testing?", "Set as tester", _record.Tester ?? FinalTestingService.Tester);
            if (who == null) return;
            try
            {
                string refused = FinalTestingService.Workflow.ChooseTester(_record, who);
                if (refused != null) { Say(refused, "Warn"); Render(); return; }
                FinalTestingService.SetTester(who);
                _savedAt = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The tester could not be saved: " + ex.Message);
                Say("The tester could not be saved on the USB. Check that it is connected and not full.", "Fail");
            }
            RenderKeepingScroll();
        }

        private UIElement ResultChoice(string result, string label, string tone, bool allowed)
        {
            var r = _record;
            bool on = r.Result == result;
            var b = new Button { Content = Ui.State(Ui.StateGlyph(tone), label, Ui.Res(!allowed ? "TextMuted" : tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush"), 14), Style = Ui.St("BaseButton"),
                                 MinWidth = 170, MinHeight = 40, Margin = new Thickness(0, 0, 10, 6), IsEnabled = allowed && !_busy };
            if (on)
            {
                b.Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : "WarnSoft");
                b.BorderBrush = Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush");
                b.BorderThickness = new Thickness(2);
            }
            if (!allowed) b.ToolTip = "Every item must be answered Pass (or N/A where it is offered) first.";
            AutomationProperties.SetName(b, "Result: " + label + (on ? " (chosen)" : "") + (allowed ? "" : " (not possible yet)"));
            b.Click += (s, e) => { r.Result = r.Result == result ? "" : result; Save(); RenderKeepingScroll(); };
            return b;
        }

        private UIElement Area(string text, int max, Action<string> set, string name)
        {
            var box = new TextBox { Text = text ?? "", FontSize = 13, Padding = new Thickness(8, 6, 8, 6), MaxLength = max, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 58, MaxHeight = 140,
                                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsEnabled = !_busy, Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(box, name);
            box.TextChanged += (s, e) => { set(box.Text); };
            box.LostFocus += (s, e) => { Save(); if (_record != null && _record.MadeHere && !_record.AnswersLocked) RenderFooterForTest(); };
            return box;
        }

        private void RenderKeepingScroll()
        {
            double offset = _scroll.VerticalOffset;
            Render();
            _scroll.ScrollToVerticalOffset(offset);
        }

        /// <summary>Every answer is written to the USB as it is given.</summary>
        private void Save()
        {
            if (_preview || _record == null || !_record.MadeHere || _record.AnswersLocked) return;
            try { FinalTestingService.Workflow.SaveDraft(_record); _savedAt = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture); }
            catch (Exception ex)
            {
                AppLog.Warn("Final Testing could not be saved: " + ex.Message);
                _savedAt = "";
                _footerText.Text = "Not saved: the USB could not be written. Check that it is connected and not full.";
            }
        }

        private void LeaveRecord()
        {
            if (_busy) return;
            Save();
            _record = null; _lookup = null; _identity = null; _bench = false; _chosenDeviceId = null; _stockConfirm.Text = "";
            Say("");
            Render();
            _scroll.ScrollToTop();
        }

        private void OpenUpdate() => OpenUpdate(false);

        private void OpenUpdate(bool autoStart)
        {
            if (_busy || _preview || _record == null) return;
            Save();
            var w = new FinalUpdateWindow(_record, autoStart) { Owner = Window.GetWindow(this) };
            w.ShowDialog();
            if (w.OpenNewRequestWindow) { OpenNewRequest(); return; }
            Say("");
            Render();
            _scroll.ScrollToTop();
        }

        /// <summary>Only on the employee's explicit choice: the ordinary Send to ITMS window, for a new laptop. Nothing of this Final Testing goes with it.</summary>
        private void OpenNewRequest()
        {
            var detection = DetectionSession.Current;
            if (detection == null) { Dialogs.Info(Window.GetWindow(this), "Send to ITMS", "Open DETECT first so the new laptop is read, then use Send to ITMS there."); return; }
            if (ItmsService.Authorization.SubmissionNotEnabled) { Dialogs.Info(Window.GetWindow(this), "Send to ITMS", BBTech.Core.Integration.ItmsStatus.NotEnabledSentence); return; }
            try { new ItmsSendWindow(detection) { Owner = Window.GetWindow(this) }.ShowDialog(); }
            catch (Exception ex) { AppLog.Warn("Send to ITMS window could not be opened: " + ex.Message); }
        }

        // ================================================================== steps 3 and 4: approval, shipment

        private void RenderStatus()
        {
            var r = _record;
            var stage = r.CurrentStage;
            var box = new StackPanel();
            string tone, title, text;
            if (r.Shipment.Confirmed)
            {
                tone = "Pass"; title = "Shipped";
                text = "ITMS confirmed the shipment on " + FinalTime.Local(r.Shipment.ItmsShippedAt.Length > 0 ? r.Shipment.ItmsShippedAt : r.Shipment.ConfirmedAt) +
                       (r.Shipment.ItmsShippedByName.Length > 0 ? ", recorded for " + r.Shipment.ItmsShippedByName : "") + "." + (r.Shipment.SaleUpdated ? " The sale's delivery status is shipped." : "");
            }
            else if (r.Shipment.Marked)
            {
                bool refused = r.Shipment.State == FinalSendState.Refused;
                tone = refused ? "Fail" : "Warn"; title = refused ? "Not shipped: ITMS did not record the shipment" : "Not confirmed by ITMS yet. Retry is safe.";
                text = (r.Shipment.LastMessage.Length > 0 ? r.Shipment.LastMessage + " " : "") + "Marked as shipped by " + r.Shipment.OperatorName + " on " + FinalTime.Local(r.Shipment.ShippedAt) +
                       ". The laptop is shown as Shipped only after ITMS confirms it. Trying again sends the same shipment, so ITMS cannot record it twice.";
            }
            else if (r.MadeHere && r.SubmitState == FinalSendState.Unconfirmed)
            {
                tone = "Warn"; title = "Not confirmed by ITMS yet. Retry is safe.";
                text = r.SubmitLastMessage + " The Final Testing is saved on this USB and can no longer be changed. Update Existing Laptop sends the same record again.";
            }
            else if (r.Rework)
            {
                tone = "Fail"; title = "Sent back for work";
                text = "ITMS has this Final Testing as " + (r.RoundStatusLabel.Length > 0 ? r.RoundStatusLabel : FinalResult.Label(r.Result)) + ". After the work is done, find the laptop again and do a new Final Testing.";
            }
            else if (stage == FinalStage.ReadyForShipment)
            {
                tone = "Pass"; title = "Ready for Shipment";
                text = r.CanShip ? "ITMS allows this laptop to be shipped." : (r.CannotShipReason.Length > 0 ? r.CannotShipReason : "ITMS does not allow the shipment yet. Use Check approval.");
            }
            else
            {
                tone = "Warn"; title = "Waiting for Final QC approval in ITMS (by a different person)";
                text = "The test is in ITMS. Someone else approves it there. Use Check approval to ask ITMS again.";
            }
            box.Children.Add(Ui.State(Ui.StateGlyph(tone, true), title, Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush"), 17));
            var body = Muted(text); body.Foreground = Ui.Res("TextPrimary"); body.Margin = new Thickness(0, 6, 0, 8);
            box.Children.Add(body);
            var facts = new StackPanel();
            FinalUpdateWindow.Row(facts, "ITMS answer", (r.WorkflowLabel.Length > 0 ? r.WorkflowLabel : r.WorkflowStatus.Replace('_', ' ')) + (r.RoundStatusLabel.Length > 0 ? "   ·   round " + r.RoundNo.ToString(CultureInfo.InvariantCulture) + ": " + r.RoundStatusLabel : ""));
            if (r.QcDecision.Length > 0) FinalUpdateWindow.Row(facts, "Final QC", r.QcDecision + (r.QcByName.Length > 0 ? " by " + r.QcByName : "") + (r.QcNotes.Length > 0 ? ". " + r.QcNotes : ""));
            FinalUpdateWindow.Row(facts, "Checked with ITMS", r.ItmsCheckedAt.Length > 0 ? FinalTime.Local(r.ItmsCheckedAt) : "Not yet");
            if (!r.CanShip && !r.Shipment.Confirmed && r.CannotShipReason.Length > 0) FinalUpdateWindow.Row(facts, "Shipping", r.CannotShipReason);
            box.Children.Add(facts);
            var statusCard = Card(box);
            statusCard.Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : "WarnSoft");
            statusCard.BorderBrush = Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush");
            _body.Children.Add(statusCard);

            // Shipment: who ships, and remarks. Only while it can still be marked.
            bool canMark = !r.Shipment.Marked && stage == FinalStage.ReadyForShipment && !r.Rework;
            if (canMark)
            {
                var ship = new StackPanel();
                ship.Children.Add(Heading("Shipment"));
                var shipper = Shipper;
                bool shipperOk = FinalPerson.Problem(shipper, FinalTestingWorkflow.ShipperWords) == null;
                var who = new WrapPanel();
                who.Children.Add(Fact("SHIPPED BY", shipper != null ? shipper.Display : "Not chosen yet", shipper != null, false));
                var pick = Btn(shipperOk ? "Change" : "Choose who ships", shipperOk ? "BaseButton" : "PrimaryButton", ChooseShipper, !_busy);
                pick.VerticalAlignment = VerticalAlignment.Center;
                who.Children.Add(pick);
                var testedBy = r.MadeHere ? r.Tester : null;
                if (!_preview && shipper == null && FinalPerson.Problem(testedBy, FinalTestingWorkflow.ShipperWords) == null)
                {
                    var same = Btn("Same person as the tester (" + testedBy.Name.Trim() + ")", "LinkButton", () => { FinalTestingService.SetShipper(testedBy); Render(); }, !_busy);
                    same.VerticalAlignment = VerticalAlignment.Center; same.Margin = new Thickness(10, 0, 0, 0);
                    who.Children.Add(same);
                }
                ship.Children.Add(Muted("Choose your name from the employee list. No sign-in and no code. Someone who is not in the E-Commerce team types their full name to confirm."));
                ship.Children.Add(who);
                ship.Children.Add(Muted("Shipment remarks (optional)"));
                Detach(_shipRemarks); ship.Children.Add(_shipRemarks);
                AutomationProperties.SetName(_shipRemarks, "Shipment remarks");
                _body.Children.Add(Card(ship));
            }

            // What was tested.
            var summary = new StackPanel();
            summary.Children.Add(Heading("Final Testing"));
            var rows = new StackPanel();
            FinalUpdateWindow.Row(rows, "Result", r.Result.Length > 0 ? FinalResult.Label(r.Result) + (r.Checklist.Count > 0 ? "  (" + FinalChecklist.Summary(r.Checklist, r.Answers) + ")" : "") : "");
            FinalUpdateWindow.Row(rows, "Tester", (r.Tester != null ? r.Tester.Display + (r.Tester.Ecommerce ? "" : "   ·   outside the E-Commerce team, name confirmed") : r.TesterName) + (r.MadeHere ? "" : " (tested elsewhere)"));
            FinalUpdateWindow.Row(rows, "Mark as Sold request", r.SoldRequest.Line);
            if (r.ToolResults.Count > 0) FinalUpdateWindow.Row(rows, "Tests of this tool", string.Join(", ", r.ToolResults.Select(e => e.Label + " " + e.Status)));
            FinalUpdateWindow.Row(rows, "Tested", FinalTime.Local(r.TestedAt));
            FinalUpdateWindow.Row(rows, "Round in ITMS", r.RoundNo > 0 ? r.RoundNo.ToString(CultureInfo.InvariantCulture) + (r.AlreadyRecorded ? " (ITMS already had this record)" : "") : "");
            FinalUpdateWindow.Row(rows, "Overall remarks", r.Notes);
            FinalUpdateWindow.Row(rows, "Issues found", r.Issues);
            FinalUpdateWindow.Row(rows, "Sent back to", r.ReturnStage);
            FinalUpdateWindow.Row(rows, "Record id", r.RecordId, mono: true);
            summary.Children.Add(rows);
            if (r.Checklist.Count > 0)
                summary.Children.Add(Section("Answers", r.Checklist.Select(i => i.Label + ": " + FinalAnswer.Label(FinalChecklist.Answer(r.Answers, i.Key)) + (r.Remarks.TryGetValue(i.Key, out string rem) && rem.Trim().Length > 0 ? "   ·   " + rem.Trim() : "")).ToList(), ""));
            _body.Children.Add(Card(summary));

            // Footer: the action of this step.
            string blocker = r.Shipment.Marked ? null : FinalTestingWorkflow.ShipBlocker(r, Shipper);
            _footerText.Text = r.Shipment.Confirmed ? "Done. ITMS has the shipment."
                : r.Shipment.Marked || (r.MadeHere && !r.SubmitConfirmed) ? "Waiting on this USB with the same ids. Nothing is lost."
                : canMark ? (blocker ?? "Mark as Shipped records the shipment in ITMS.")
                : r.Rework ? "This round is closed." : "Mark as Shipped is possible after Final QC approval. " + (r.CannotShipReason.Length > 0 ? r.CannotShipReason : "");
            _footerButtons.Children.Add(Btn("Find another laptop", "LinkButton", LeaveRecord, !_busy));
            if (!r.Shipment.Confirmed && r.SubmitConfirmed || !r.MadeHere && !r.Shipment.Confirmed)
                _footerButtons.Children.Add(Btn("Check approval", "BaseButton", async () => await CheckApprovalAsync(), !_busy));
            if (FinalTestingWorkflow.PendingOperations(r).Count > 0)
                _footerButtons.Children.Add(Btn("Update Existing Laptop", "PrimaryButton", OpenUpdate, !_busy));
            else if (!r.Shipment.Confirmed && !r.Rework)
            {
                var mark = Btn("Mark as Shipped", "PrimaryButton", MarkShipped, !_busy && canMark && blocker == null);
                if (blocker != null) mark.ToolTip = blocker;
                _footerButtons.Children.Add(mark);
            }
        }

        /// <summary>Who ships: from the employee list, with the same E-Commerce rule as for the tester.</summary>
        private void ChooseShipper()
        {
            if (_busy || _preview) return;
            var who = FinalPersonDialog.Ask(Window.GetWindow(this), "Who ships this laptop?", "Set as shipper", FinalTestingService.Shipper ?? FinalTestingService.Tester);
            if (who == null) return;
            FinalTestingService.SetShipper(who);
            Render();
        }

        private async Task CheckApprovalAsync()
        {
            if (_busy || _preview || _record == null) return;
            _busy = true; Say("Asking ITMS..."); Render();
            try
            {
                var connection = await FinalTestingService.ConnectAsync(_record);
                if (!connection.Ready) { Say(connection.Problem, "Fail"); return; }
                var reply = await FinalTestingService.Workflow.CheckApprovalAsync(connection.Client, _record);
                FinalTestingService.Note(reply);
                Say(reply.Ok ? "ITMS answered at " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + "." : reply.Message + " The last answer of ITMS is still shown.", reply.Ok ? "Neutral" : "Warn");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Check approval failed: " + ex.GetType().Name + ": " + ex.Message);
                Say("ITMS could not be asked. Try again.", "Warn");
            }
            finally { _busy = false; Render(); }
        }

        private void MarkShipped()
        {
            if (_busy || _preview || _record == null) return;
            var r = _record;
            var op = FinalTestingService.Shipper;
            string blocker = FinalTestingWorkflow.ShipBlocker(r, op);
            if (blocker != null) { Say(blocker, "Warn"); Render(); return; }
            _busy = true;   // a second click while the question is open does nothing
            try
            {
                string identity = "ITMS laptop ID: " + r.DeviceId + "\nStock ID: " + r.StockId + "\nHardware serial: " + (r.HwSerial.Length > 0 ? r.HwSerial : "not read") + "\nLaptop: " + r.DeviceName +
                                  "\n\nCurrent status in ITMS: " + (r.WorkflowLabel.Length > 0 ? r.WorkflowLabel : "Ready for shipment") + (r.Stage.Length > 0 ? ", stage " + r.Stage : "") + (r.Sold ? ", Sold" : ", not sold") +
                                  "\nShipped by: " + op.Display + (op.Ecommerce ? "" : " (outside the E-Commerce team, name confirmed)") +
                                  "\n\nITMS records the shipment. It does not create a sale. If the laptop has a sale, its delivery status becomes shipped.";
                if (Dialogs.Choice(Window.GetWindow(this), "Mark as Shipped", "Mark this laptop as shipped?", identity, "Cancel", "Mark as Shipped") != 1) return;
                var e = FinalTestingService.Workflow.MarkShipped(r, op, _shipRemarks.Text);
                if (e == null) { Say(FinalTestingWorkflow.ShipBlocker(r, op) ?? "The shipment could not be marked.", "Warn"); return; }
                AppLog.Info("Final Testing: shipment marked for ITMS laptop " + r.DeviceId + " (event " + e.EventId + ").");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Mark as Shipped could not be saved: " + ex.Message);
                Say("The shipment could not be saved on the USB, so nothing was sent. Check that the USB is connected and not full.", "Fail");
                return;
            }
            finally { _busy = false; Render(); }
            OpenUpdate(true);   // sends it now; the window shows Shipped only when ITMS confirms
        }

        // ================================================================== small parts

        private static TextBlock Heading(string text) => new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
        private static TextBlock Muted(string text) => new TextBlock { Text = text, FontSize = 13, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        private static Border Card(UIElement content) => new Border { Style = Ui.St("Card"), Child = content, Margin = new Thickness(0, 0, 0, 12) };

        /// <summary>A control that is shown again after a redraw must leave the panel it was in first.</summary>
        private static void Detach(FrameworkElement element)
        {
            if (element.Parent is Panel p) p.Children.Remove(element);
        }

        private static Button Btn(string text, string style, Action click, bool enabled)
        {
            var b = new Button { Content = text, Style = Ui.St(style), MinHeight = 36, Margin = new Thickness(8, 0, 0, 0), IsEnabled = enabled };
            if (style != "LinkButton") { b.MinWidth = 120; b.Padding = new Thickness(14, 4, 14, 4); }
            else b.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(b, text);
            b.Click += (s, e) => click();
            return b;
        }

        private static Button Btn(string text, string style, Func<Task> click, bool enabled) => Btn(text, style, () => { var _ = click(); }, enabled);

        /// <summary>A list that opens on request: earlier rounds, inspections, the timeline.</summary>
        private static UIElement Section(string title, List<string> lines, string empty)
        {
            var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (string line in lines) list.Children.Add(new TextBlock { Text = line, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextSecondary"), Margin = new Thickness(0, 0, 0, 6) });
            if (lines.Count == 0 && empty.Length > 0) list.Children.Add(new TextBlock { Text = empty, FontSize = 12, Foreground = Ui.Res("TextMuted") });
            return new Expander { Header = title + (title.EndsWith(")", StringComparison.Ordinal) ? "" : " (" + lines.Count.ToString(CultureInfo.InvariantCulture) + ")"), Content = list, FontSize = 13, Margin = new Thickness(0, 8, 0, 0), IsExpanded = false };
        }
    }
}
