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
using BBTech.Core.Integration;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// Sign-in for Final Testing: the employee's ITMS login and personal Laptop Tool code, checked by ITMS ("person").
    /// The code is held in memory for this session only. It is never written to the USB, a setting, a log or an export,
    /// and the box is emptied as soon as ITMS has answered.
    /// </summary>
    public sealed class FinalSignInWindow : Window
    {
        private readonly bool _forShipment;
        private readonly bool _preview;
        private readonly TextBox _login = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), MaxLength = 120 };
        private readonly PasswordBox _code = new PasswordBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), MaxLength = 12 };
        private readonly TextBlock _status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        private readonly Button _ok;
        private readonly Button _cancel;
        private bool _busy;

        /// <summary>The person ITMS accepted; null when the window was closed without a sign-in.</summary>
        public PersonCredential Result { get; private set; }

        /// <summary>Asks for the sign-in. Null when the employee went back or ITMS did not accept them.</summary>
        public static PersonCredential Ask(Window owner, bool forShipment, string nameHint = null)
        {
            var w = new FinalSignInWindow(forShipment, nameHint, false) { Owner = owner };
            w.ShowDialog();
            return w.Result;
        }

        /// <summary>For the screen check only: the window with sample text. Nothing is asked of ITMS.</summary>
        public static FinalSignInWindow ForPreview(bool forShipment, string error = null)
        {
            var w = new FinalSignInWindow(forShipment, "Sample Employee A", true);
            w._login.Text = "sample.employee";
            if (error != null) { w._status.Text = error; w._status.Foreground = Ui.Res("FailBrush"); }
            return w;
        }

        private FinalSignInWindow(bool forShipment, string nameHint, bool preview)
        {
            _forShipment = forShipment; _preview = preview;
            Title = forShipment ? "Shipment sign-in" : "Tester sign-in";
            Width = Math.Min(460, SystemParameters.WorkArea.Width * 0.95);
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = Ui.Res("AppBackground");
            Foreground = Ui.Res("TextPrimary");

            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Ui.Text(forShipment ? "Who ships this laptop?" : "Who does the Final Testing?", 20, true));
            sp.Children.Add(Ui.Text("Sign in with your ITMS login and your personal Laptop Tool code. ITMS records the work under your name.", 13, false, "TextMuted"));
            if (!string.IsNullOrWhiteSpace(nameHint))
                sp.Children.Add(Ui.Text("Tester chosen in this tool: " + nameHint.Trim() + ". The person ITMS recognises is the one recorded.", 12, false, "TextMuted"));
            sp.Children.Add(Label("ITMS login (user name or email)"));
            sp.Children.Add(_login);
            sp.Children.Add(Label("Personal Laptop Tool code (6 to 12 digits)"));
            sp.Children.Add(_code);
            AutomationProperties.SetName(_login, "ITMS login");
            AutomationProperties.SetName(_code, "Personal Laptop Tool code");
            sp.Children.Add(Ui.Text("The code is kept in memory for this session only. It is never saved on the USB.", 12, false, "TextMuted"));
            ((TextBlock)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(0, 6, 0, 0);
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Assertive);
            sp.Children.Add(_status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            _cancel = new Button { Content = "Go back", Style = Ui.St("BaseButton"), MinWidth = 96, MinHeight = 36, IsCancel = true };
            _ok = new Button { Content = "Sign in", Style = Ui.St("PrimaryButton"), MinWidth = 130, MinHeight = 36, Margin = new Thickness(10, 0, 0, 0), IsDefault = true };
            _cancel.Click += (s, e) => Close();
            _ok.Click += async (s, e) => await SignInAsync();
            buttons.Children.Add(_cancel); buttons.Children.Add(_ok);
            sp.Children.Add(buttons);
            Content = sp;
            Loaded += (s, e) => _login.Focus();
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            Closed += (s, e) => _code.Clear();
        }

        private static TextBlock Label(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 10, 0, 4) };

        private void Say(string text, string brush) { _status.Text = text ?? ""; _status.Foreground = Ui.Res(brush); }

        private async Task SignInAsync()
        {
            if (_busy || _preview) return;
            string login = _login.Text.Trim(), code = _code.Password;
            if (login.Length == 0) { Say("Enter your ITMS login.", "FailBrush"); _login.Focus(); return; }
            if (code.Length < 6 || code.Length > 12 || !code.All(c => c >= '0' && c <= '9')) { Say("The personal code is 6 to 12 digits.", "FailBrush"); _code.Focus(); return; }
            _busy = true; _ok.IsEnabled = false; _cancel.IsEnabled = false;
            Say("Asking ITMS...", "TextMuted");
            try
            {
                var connection = await FinalTestingService.ConnectAsync();
                if (!connection.Ready) { Say(connection.Problem, "FailBrush"); return; }
                var reply = await connection.Client.PersonAsync(login, code);
                FinalTestingService.Note(reply);
                if (!reply.Ok) { Say(reply.Message, "FailBrush"); _code.Clear(); _code.Focus(); return; }
                var person = reply.Value;
                if (_forShipment && !person.CanShip) { Say(person.Name + " is not allowed to record shipments in ITMS. Someone with that permission must sign in.", "FailBrush"); _code.Clear(); return; }
                if (!_forShipment && !person.CanTest) { Say(person.Name + " is not allowed to do Final Testing in ITMS. Someone with that permission must sign in.", "FailBrush"); _code.Clear(); return; }
                Result = new PersonCredential(login, code, person);
                _busy = false;
                Close();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Final Testing sign-in failed: " + ex.GetType().Name + ": " + ex.Message);
                Say("The sign-in could not be checked. Try again.", "FailBrush");
            }
            finally { _busy = false; _ok.IsEnabled = true; _cancel.IsEnabled = true; }
        }
    }

    /// <summary>
    /// The send screen of Final Testing: "Update Existing Laptop". It shows which existing ITMS laptop is updated and
    /// what is sent, and sends the test ("submit") and a marked shipment ("ship") to ITMS. "Send as New Request" is
    /// shown as what it is here: not the action for an existing laptop. Nothing in this window can make a new request,
    /// and a failed update never turns into one.
    /// </summary>
    public sealed class FinalUpdateWindow : Window
    {
        private readonly FinalTestingRecord _record;
        private readonly bool _preview;
        private readonly bool _autoStart;
        private ItmsAuthorization _previewAuth;
        private string _previewTone, _previewTitle, _previewText;
        private bool _busy;

        private readonly TextBlock _destination = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _sendRows = new StackPanel();
        private readonly Border _resultBox = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(1) };
        private readonly TextBlock _resultIcon = new TextBlock { FontSize = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
        private readonly TextBlock _resultTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _resultText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        private readonly StackPanel _steps = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        private readonly ProgressBar _progress = new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
        private readonly Button _update;
        private readonly Button _close;

        /// <summary>True when the employee asked for the Send to ITMS window of a new laptop instead.</summary>
        public bool OpenNewRequestWindow { get; private set; }

        private ItmsAuthorization Auth => _preview ? _previewAuth ?? ItmsAuthorization.Unknown() : ItmsService.Authorization;

        /// <param name="autoStart">Starts the update as soon as the window is open (after "Mark as Shipped" was confirmed).</param>
        public FinalUpdateWindow(FinalTestingRecord record, bool autoStart = false) : this(record, autoStart, false) { }

        /// <summary>For the screen check only: the window in a given state. Nothing is asked of the Hub or ITMS.</summary>
        public static FinalUpdateWindow ForPreview(FinalTestingRecord record, ItmsAuthorization auth, string tone = null, string title = null, string text = null) =>
            new FinalUpdateWindow(record, false, true) { _previewAuth = auth, _previewTone = tone, _previewTitle = title, _previewText = text };

        private FinalUpdateWindow(FinalTestingRecord record, bool autoStart, bool preview)
        {
            _record = record ?? throw new ArgumentNullException(nameof(record));
            _autoStart = autoStart; _preview = preview;
            Title = "Update Existing Laptop";
            var area = SystemParameters.WorkArea;
            Width = Math.Min(700, Math.Max(420, area.Width * 0.92));
            MinWidth = 420; MinHeight = 340;
            MaxHeight = Math.Max(400, area.Height * 0.94);
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI");
            Background = Ui.Res("AppBackground");
            Foreground = Ui.Res("TextPrimary");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header: what, and where to.
            var header = new Border { Background = Ui.Res("HeaderBackground"), BorderBrush = Ui.Res("BorderSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(22, 16, 22, 16) };
            var headerText = new StackPanel();
            headerText.Children.Add(new TextBlock { Text = "Update Existing Laptop", FontSize = 20, FontWeight = FontWeights.SemiBold });
            var to = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            to.Children.Add(new TextBlock { Text = "Final Testing before delivery. To", Style = Ui.St("Muted"), FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            to.Children.Add(_destination);
            headerText.Children.Add(to);
            header.Child = headerText;
            root.Children.Add(header);

            var body = new StackPanel { Margin = new Thickness(22, 16, 22, 4) };
            body.Children.Add(Caption("EXISTING LAPTOP IN ITMS"));
            var laptop = new StackPanel();
            Row(laptop, "ITMS laptop ID", _record.DeviceId, mono: true);
            Row(laptop, "Stock ID", _record.StockId, mono: true, strong: true);
            Row(laptop, "Hardware serial", _record.HwSerial.Length > 0 ? _record.HwSerial : "Not read from this computer", mono: _record.HwSerial.Length > 0);
            Row(laptop, "Laptop", _record.DeviceName);
            body.Children.Add(new Border { Style = Ui.St("Card"), Child = laptop });

            body.Children.Add(Caption("WHAT WILL BE SENT"));
            body.Children.Add(new Border { Style = Ui.St("Card"), Child = _sendRows });

            var resultGrid = new Grid();
            resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _resultIcon.FontFamily = (FontFamily)Application.Current.FindResource("IconFont");
            resultGrid.Children.Add(_resultIcon);
            var resultText = new StackPanel();
            resultText.Children.Add(_resultTitle); resultText.Children.Add(_resultText); resultText.Children.Add(_steps); resultText.Children.Add(_progress);
            Grid.SetColumn(resultText, 1);
            resultGrid.Children.Add(resultText);
            _resultBox.Child = resultGrid;
            AutomationProperties.SetLiveSetting(_resultTitle, AutomationLiveSetting.Assertive);
            body.Children.Add(_resultBox);

            // The two choices, clearly different.
            body.Children.Add(Caption("CHOOSE"));
            var choices = new Grid();
            choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel();
            _update = new Button { Content = WithIcon("\uE72C", "Update Existing Laptop"), Style = Ui.St("PrimaryButton"), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch, IsDefault = true };
            AutomationProperties.SetName(_update, "Update Existing Laptop");
            _update.Click += async (s, e) => await UpdateAsync();
            left.Children.Add(_update);
            left.Children.Add(Small("Adds this Final Testing, and a marked shipment, to the laptop ITMS already has. No new laptop and no new request is made."));
            choices.Children.Add(new Border { Style = Ui.St("Card"), BorderBrush = Ui.Res("Brand"), Child = left });
            var right = new StackPanel();
            var asNew = new Button { Content = WithIcon("\uE710", "Send as New Request"), Style = Ui.St("BaseButton"), MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false,
                                     ToolTip = "Not the action for an existing laptop." };
            AutomationProperties.SetName(asNew, "Send as New Request (not for an existing laptop)");
            right.Children.Add(asNew);
            right.Children.Add(Small("Not the action for an existing laptop. A new request is only for a new inspection, or for a laptop that is not in ITMS yet."));
            var link = new Button { Content = "I have a new laptop: open Send to ITMS", Style = Ui.St("LinkButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            link.Click += (s, e) =>
            {
                if (_busy || _preview) return;
                if (Dialogs.Choice(this, "Send to ITMS", "Leave Final Testing for a new laptop?",
                        "Send to ITMS makes a new inspection request for the laptop that DETECT has read. It does not update " + (_record.StockId.Length > 0 ? _record.StockId : "this laptop") +
                        ". This Final Testing stays saved on the USB and is not sent by it.", "Stay here", "Open Send to ITMS") != 1) return;
                OpenNewRequestWindow = true;
                Close();
            };
            right.Children.Add(link);
            var rightCard = new Border { Style = Ui.St("Card"), Background = Ui.Res("NeutralSoft"), Child = right };
            Grid.SetColumn(rightCard, 2);
            choices.Children.Add(rightCard);
            body.Children.Add(choices);

            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var footer = new DockPanel { Margin = new Thickness(22, 10, 22, 16), LastChildFill = false };
            _close = new Button { Content = "Close", Style = Ui.St("BaseButton"), MinWidth = 96, MinHeight = 36, IsCancel = true };
            _close.Click += (s, e) => Close();
            DockPanel.SetDock(_close, Dock.Right);
            footer.Children.Add(_close);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            Loaded += async (s, e) =>
            {
                Render();
                if (_preview) { if (_previewTitle != null) Show(_previewTone, _previewTitle, _previewText); return; }
                if (_autoStart) await UpdateAsync();
            };
            Render();
        }

        // ------------------------------------------------------------------ what is shown

        private void Render()
        {
            var auth = Auth;
            _destination.Text = auth.Known && auth.ProfileName.Length > 0 ? auth.DestinationText : _record.ProfileName.Length > 0 ? _record.ProfileName : "this USB's ITMS website";
            _sendRows.Children.Clear();
            var ops = FinalTestingWorkflow.PendingOperations(_record);
            if (_record.MadeHere)
            {
                string state = _record.SubmitConfirmed ? "Confirmed by ITMS" + (_record.RoundNo > 0 ? " as round " + _record.RoundNo.ToString(CultureInfo.InvariantCulture) : "")
                    : _record.SubmitState == FinalSendState.Unconfirmed ? "Sent before, not confirmed by ITMS yet. It is sent again as it was."
                    : "Will be sent now";
                Row(_sendRows, "Final Testing", FinalResult.Label(_record.Result) + "  (" + FinalChecklist.Summary(_record.Checklist, _record.Answers) + ")", strong: true);
                Row(_sendRows, "Tester", (FinalTestingService.Tester?.Person.Name ?? (_record.TesterName.Length > 0 ? _record.TesterName : "Not signed in yet")));
                if (_record.Result == FinalResult.Fail && !_record.Sold && _record.ReturnStage.Length > 0) Row(_sendRows, "Sent back to", _record.ReturnStage);
                Row(_sendRows, "State", state);
            }
            else Row(_sendRows, "Final Testing", "Tested elsewhere" + (_record.TesterName.Length > 0 ? " by " + _record.TesterName : "") + ". Nothing to send from here.");
            if (_record.Shipment.Marked)
            {
                Row(_sendRows, "Shipment", "Marked as shipped by " + _record.Shipment.OperatorName + " on " + FinalTime.Local(_record.Shipment.ShippedAt), strong: true);
                Row(_sendRows, "State", _record.Shipment.Confirmed ? "Confirmed by ITMS" : _record.Shipment.State == FinalSendState.Unconfirmed ? "Not confirmed by ITMS yet. Retry is safe." : "Will be sent now");
            }
            Row(_sendRows, "Record id", _record.RecordId, mono: true);

            var problems = FinalTestingWorkflow.SubmitProblems(_record);
            bool nothing = ops.Count == 0;
            if (nothing) Show(_record.Shipment.Confirmed ? "Pass" : "Neutral", _record.Shipment.Confirmed ? "Shipped. ITMS confirmed it." : "Nothing is waiting for ITMS", _record.SubmitConfirmed ? "ITMS has this Final Testing." : null);
            else if (ops.Contains("submit") && problems.Count > 0) Show("Fail", "This Final Testing cannot be sent yet", string.Join(" ", problems));
            else if (ops.Contains("submit") && _record.SubmitState == FinalSendState.Unconfirmed) Show("Warn", "Not confirmed by ITMS yet. Retry is safe.", _record.SubmitLastMessage + " The same record is sent again, so ITMS cannot record it twice.");
            else if (!ops.Contains("submit") && _record.Shipment.State == FinalSendState.Unconfirmed) Show("Warn", "Not confirmed by ITMS yet. Retry is safe.", _record.Shipment.LastMessage + " The same shipment is sent again, so ITMS cannot record it twice.");
            else Show("Neutral", "Ready to update the existing laptop", "Saved on this USB. Nothing has been sent yet.");
            _update.IsEnabled = !_busy && !_preview && !nothing && !(ops.Contains("submit") && problems.Count > 0);
            if (_preview) _update.IsEnabled = !nothing;
        }

        private void Show(string tone, string title, string text)
        {
            _resultIcon.Text = Ui.StateGlyph(tone ?? "Neutral", true);
            var brush = tone == "Pass" ? Ui.Res("PassBrush") : tone == "Fail" ? Ui.Res("FailBrush") : tone == "Warn" ? Ui.Res("WarnBrush") : Ui.Res("TextMuted");
            _resultIcon.Foreground = brush;
            _resultTitle.Text = title ?? "";
            _resultText.Text = text ?? "";
            _resultText.Foreground = Ui.Res("TextSecondary");
            _resultText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            _resultBox.Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : tone == "Warn" ? "WarnSoft" : "NeutralSoft");
            _resultBox.BorderBrush = tone == "Pass" || tone == "Fail" || tone == "Warn" ? brush : Ui.Res("BorderSubtle");
        }

        // ------------------------------------------------------------------ sending

        private TextBlock Step(string text)
        {
            var t = new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(0, 2, 0, 2), Foreground = Ui.Res("TextMuted") };
            _steps.Children.Add(t);
            return t;
        }

        private static void Mark(TextBlock step, bool done)
        {
            step.Foreground = Ui.Res(done ? "TextPrimary" : "AccentText");
            step.FontWeight = done ? FontWeights.Normal : FontWeights.SemiBold;
            if (done && !step.Text.EndsWith(": done", StringComparison.Ordinal)) step.Text += ": done";
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _update.IsEnabled = !busy;
            _close.IsEnabled = !busy;
            _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task UpdateAsync()
        {
            if (_busy || _preview) return;
            var ops = FinalTestingWorkflow.PendingOperations(_record);
            if (ops.Count == 0) { Render(); return; }

            // Who signs: the tester for the test, the shipment operator for the shipment. Asked before anything is sent.
            if (ops.Contains("submit") && FinalTestingService.Tester == null)
            {
                var who = FinalSignInWindow.Ask(this, false, TesterSession.Current?.Name);
                if (who == null) return;
                FinalTestingService.SignInTester(who);
            }
            if (ops.Contains("ship") && FinalTestingService.Shipper == null)
            {
                var who = FinalSignInWindow.Ask(this, true);
                if (who == null) return;
                FinalTestingService.SignInShipper(who);
            }

            SetBusy(true);
            _steps.Children.Clear();
            Show("Neutral", "Updating the existing laptop in ITMS...", null);
            var saved = Step("Saved on this USB"); Mark(saved, true);
            var asking = Step("Permission from the Inspection Hub"); Mark(asking, false);
            try
            {
                var connection = await FinalTestingService.ConnectAsync(_record);
                if (!connection.Ready) { Finish("Fail", "Nothing was sent", connection.Problem); return; }
                Mark(asking, true);
                var workflow = FinalTestingService.Workflow;

                if (ops.Contains("submit"))
                {
                    if (!_record.AnswersLocked)
                    {
                        // The checklist that is sent is the one ITMS has now.
                        var checking = Step("Checking the laptop in ITMS"); Mark(checking, false);
                        var fresh = await connection.Client.LookupAsync(_record.DeviceId, null, null);
                        FinalTestingService.Note(fresh);
                        if (!fresh.Ok) { Finish(fresh.Unconfirmed ? "Warn" : "Fail", "Nothing was sent", fresh.Message + " The Final Testing stays saved on this USB."); return; }
                        string stop = workflow.RefreshBeforeSubmit(_record, fresh.Value);
                        if (stop != null) { Finish("Fail", "Nothing was sent", stop); return; }
                        var problems = FinalTestingWorkflow.SubmitProblems(_record);
                        if (problems.Count > 0) { Finish("Fail", "Nothing was sent", "ITMS has changed the checklist. " + string.Join(" ", problems)); return; }
                        Mark(checking, true);
                    }
                    var sending = Step("Sending the Final Testing"); Mark(sending, false);
                    var reply = await workflow.SubmitAsync(connection.Client, _record, FinalTestingService.Tester);
                    FinalTestingService.Note(reply);
                    if (!reply.Ok)
                    {
                        if (reply.Code == FinalCode.PersonNotRecognised || reply.Code == FinalCode.PersonLocked) FinalTestingService.SignInTester(null);
                        Finish(reply.Unconfirmed ? "Warn" : "Fail", reply.Unconfirmed ? "Not confirmed by ITMS yet. Retry is safe." : "ITMS did not accept the Final Testing",
                            reply.Message + (reply.Unconfirmed ? " The Final Testing is saved on this USB and is sent again with the same record id." : " Nothing was recorded in ITMS. No new request was made."));
                        return;
                    }
                    Mark(sending, true);
                }

                if (_record.Shipment.Marked && !_record.Shipment.Confirmed)
                {
                    var shipping = Step("Sending the shipment"); Mark(shipping, false);
                    var reply = await workflow.ShipAsync(connection.Client, _record, FinalTestingService.Shipper);
                    FinalTestingService.Note(reply);
                    if (!reply.Ok)
                    {
                        if (reply.Code == FinalCode.PersonNotRecognised || reply.Code == FinalCode.PersonLocked) FinalTestingService.SignInShipper(null);
                        Finish(reply.Unconfirmed ? "Warn" : "Fail", reply.Unconfirmed ? "Not confirmed by ITMS yet. Retry is safe." : "ITMS did not record the shipment",
                            reply.Message + (reply.Unconfirmed ? " The shipment stays marked on this USB and is sent again with the same ids." : " The laptop is not shown as shipped."));
                        return;
                    }
                    Mark(shipping, true);
                    Finish("Pass", "Shipped. ITMS confirmed the shipment.", (reply.Value.AlreadyRecorded ? "ITMS already had this shipment. " : "") +
                        (_record.Shipment.SaleUpdated ? "The sale's delivery status is now shipped." : "ITMS recorded the shipment."));
                    return;
                }

                string next = _record.Next == "final_qc" ? "Waiting for Final QC approval in ITMS (by a different person)."
                    : _record.Next == "ready_for_shipment" ? "The laptop is ready for shipment."
                    : "ITMS recorded the result. The laptop goes back for work.";
                Finish("Pass", "ITMS updated the existing laptop", (_record.AlreadyRecorded ? "ITMS already had this Final Testing. " : "") + "Round " + _record.RoundNo.ToString(CultureInfo.InvariantCulture) + ". " + next);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Update Existing Laptop failed: " + ex.GetType().Name + ": " + ex.Message);
                Finish("Warn", "Not confirmed by ITMS yet. Retry is safe.", "The update stopped because of an unexpected problem. Everything is saved on this USB; try again.");
            }
        }

        private void Finish(string tone, string title, string text)
        {
            SetBusy(false);
            Render();          // the rows and the button follow the record as it now is
            Show(tone, title, text);
        }

        // ------------------------------------------------------------------ small parts

        private static TextBlock Caption(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(2, 12, 0, 6) };
        private static TextBlock Small(string text) => new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextSecondary"), Margin = new Thickness(0, 8, 0, 0) };

        private static UIElement WithIcon(string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        internal static void Row(StackPanel parent, string label, string value, bool mono = false, bool strong = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Ui.Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Top });
            var v = new TextBlock { Text = value, FontSize = strong ? 15 : 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            if (mono) v.FontFamily = new FontFamily("Consolas");
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            parent.Children.Add(g);
        }
    }
}
