using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// DETECT → Send to ITMS. Three things, top to bottom: which laptop, where it goes (this USB's one ITMS website and
    /// its environment), and what happened. The laptop goes straight from this program to ITMS; the Inspection Hub only
    /// says whether this USB may send, and where. "Received" is shown only when ITMS itself confirmed it. A laptop that
    /// could not be sent waits on the USB as the same request, so trying again never adds it to ITMS twice.
    /// </summary>
    public sealed class ItmsSendWindow : Window
    {
        private readonly DetectionResult _detection;
        private readonly ItmsDevicePayload _payload;
        private ItmsOutboxEntry _entry;
        private bool _busy;
        private string _shown = "";

        // Header
        private readonly TextBlock _destinationName = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _environmentPill = Pill();
        // Destination card
        private readonly TextBlock _usb = Value();
        private readonly TextBlock _website = Value();
        private readonly Border _environmentPill2 = Pill();
        private readonly TextBlock _connectionIcon = Icon("\uE895", 14);
        private readonly TextBlock _connection = Value();
        private readonly TextBlock _connectionNote = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        // Result
        private readonly Border _resultBox = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 12, 0, 0) };
        private readonly TextBlock _resultIcon = Icon("\uE946", 26);
        private readonly TextBlock _resultTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _resultText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        private readonly StackPanel _resultFacts = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        private readonly StackPanel _steps = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        private readonly ProgressBar _progress = new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
        private readonly Expander _more = new Expander { Header = "Details", Margin = new Thickness(0, 10, 0, 0), FontSize = 12, Visibility = Visibility.Collapsed };
        private readonly TextBlock _moreText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        // Buttons
        private readonly Button _btnPrimary;
        private readonly Button _btnResend;
        private readonly Button _btnUpdate;
        private readonly StackPanel _again;
        private readonly TextBlock _againText;
        private readonly Button _btnClose;
        private readonly Button _btnRefresh;

        // For the screen check only: a state to draw without the Hub, ITMS or a USB.
        private readonly bool _preview;
        private ItmsAuthorization _previewAuth;
        private string _previewUsb = "";
        private int _previewStep = -1;

        private ItmsAuthorization Auth => _preview ? _previewAuth ?? ItmsAuthorization.Unknown() : ItmsService.Authorization;
        private bool Enrolled => _preview ? _previewUsb.Length > 0 : PlatformRecordService.IsEnrolled;

        /// <summary>
        /// For the screen check only: the window in a given state, made from sample values. Nothing is asked of the Hub
        /// and nothing can be sent. <paramref name="sendingStep"/> 0 to 2 draws the sending progress at that step.
        /// </summary>
        public static ItmsSendWindow ForPreview(DetectionResult detection, ItmsAuthorization auth, ItmsOutboxEntry entry, string usb, int sendingStep = -1) =>
            new ItmsSendWindow(detection, true) { _previewAuth = auth, _entry = entry, _previewUsb = usb ?? "", _previewStep = sendingStep };

        public ItmsSendWindow(DetectionResult detection) : this(detection, false) { }

        private ItmsSendWindow(DetectionResult detection, bool preview)
        {
            _preview = preview;
            _detection = detection ?? throw new ArgumentNullException(nameof(detection));
            _payload = ItmsDevicePayload.From(detection);

            Title = "Send to ITMS";
            var workArea = SystemParameters.WorkArea;
            Width = Math.Min(680, Math.Max(400, workArea.Width * 0.92));
            MinWidth = 400;
            MaxHeight = Math.Max(380, workArea.Height * 0.94);
            MinHeight = 320;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            Foreground = Res("TextPrimary");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---------------------------------------------------------------- header: what, and where to
            var header = new Border { Background = Res("HeaderBackground"), BorderBrush = Res("BorderSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(22, 16, 22, 16) };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = Res("BrandSoft"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            var tileIcon = Icon("\uE724", 18);
            tileIcon.Foreground = Res("AccentText");
            tileIcon.HorizontalAlignment = HorizontalAlignment.Center;
            tile.Child = tileIcon;
            headerGrid.Children.Add(tile);
            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headerText.Children.Add(new TextBlock { Text = "Send to ITMS", FontSize = 20, FontWeight = FontWeights.SemiBold });
            var to = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
            var toLabel = new TextBlock { Text = "To", Style = St("Muted"), FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            to.Children.Add(toLabel);
            _destinationName.FontWeight = FontWeights.SemiBold;
            to.Children.Add(_destinationName);
            _environmentPill.Margin = new Thickness(8, 0, 0, 0);
            to.Children.Add(_environmentPill);
            headerText.Children.Add(to);
            Grid.SetColumn(headerText, 1);
            headerGrid.Children.Add(headerText);
            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // ---------------------------------------------------------------- body
            var body = new StackPanel { Margin = new Thickness(22, 16, 22, 4) };

            // Laptop and destination side by side; on a narrow window one under the other.
            var cards = new Grid();
            var laptop = Section("LAPTOP");
            var laptopRows = (StackPanel)((Border)laptop.Children[1]).Child;
            var serial = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            serial.Children.Add(new TextBlock { Text = "Serial number", Style = St("Muted"), FontSize = 12 });
            serial.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(_payload.SerialNumber) ? "Not read" : _payload.SerialNumber, FontSize = 18, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap });
            laptopRows.Children.Add(serial);
            AddRow(laptopRows, "Brand", _payload.Brand);
            AddRow(laptopRows, "Model", Join(_payload.Model, _payload.ModelNumber));
            AddRow(laptopRows, "Processor", Join(_payload.Cpu, _payload.Generation));
            AddRow(laptopRows, "RAM", _payload.Ram);
            AddRow(laptopRows, "Storage", _payload.Storage);
            AddRow(laptopRows, "Battery health", _payload.BatteryHealth);

            var destination = Section("DESTINATION");
            var destinationRows = (StackPanel)((Border)destination.Children[1]).Child;
            AddRow(destinationRows, "USB", _usb);
            AddRow(destinationRows, "ITMS website", _website);
            AddRow(destinationRows, "Environment", _environmentPill2);
            var connection = new StackPanel { Orientation = Orientation.Horizontal };
            _connectionIcon.Margin = new Thickness(0, 0, 6, 0);
            connection.Children.Add(_connectionIcon);
            connection.Children.Add(_connection);
            AddRow(destinationRows, "Connection", connection);
            destinationRows.Children.Add(_connectionNote);
            AutomationProperties.SetLiveSetting(_connection, AutomationLiveSetting.Polite);

            cards.Children.Add(laptop);
            cards.Children.Add(destination);
            body.Children.Add(cards);
            SizeChanged += (s, e) => Arrange(cards, laptop, destination, ActualWidth);
            Arrange(cards, laptop, destination, Width);

            // Result: one place that always says how far this laptop is.
            var resultGrid = new Grid();
            resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _resultIcon.Margin = new Thickness(0, 2, 14, 0);
            _resultIcon.VerticalAlignment = VerticalAlignment.Top;
            _resultIcon.RenderTransformOrigin = new Point(0.5, 0.5);
            _resultIcon.RenderTransform = new ScaleTransform(1, 1);
            resultGrid.Children.Add(_resultIcon);
            var resultText = new StackPanel();
            resultText.Children.Add(_resultTitle);
            resultText.Children.Add(_resultText);
            resultText.Children.Add(_steps);
            resultText.Children.Add(_resultFacts);
            resultText.Children.Add(_progress);
            var moreBody = new StackPanel();
            moreBody.Children.Add(_moreText);
            _more.Content = moreBody;
            resultText.Children.Add(_more);
            // 2.14: after ITMS has the laptop there are two ways to send it again, side by side and said in words.
            _again = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
            _again.Children.Add(new Border { Height = 1, Background = Res("CardBorder"), Margin = new Thickness(0, 0, 0, 12) });
            _again.Children.Add(new TextBlock { Text = "Send this laptop again", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimary") });
            _againText = new TextBlock { FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
            _again.Children.Add(_againText);
            var againButtons = new WrapPanel();
            _btnUpdate = new Button { Content = AgainContent("\uE72C", "Update the request in ITMS"), Style = St("PrimaryButton"), Margin = new Thickness(0, 0, 8, 6), MinHeight = 32, Padding = new Thickness(12, 4, 14, 4),
                                      ToolTip = "Sends the laptop as it is now and tells ITMS that it replaces the request above. ITMS shows it as an update." };
            _btnUpdate.Click += async (s, e) => await SendAsync(true, update: true);
            _btnResend = new Button { Content = AgainContent("\uE710", "Send as a new request"), Style = St("BaseButton"), Margin = new Thickness(0, 0, 8, 6), MinHeight = 32, Padding = new Thickness(12, 4, 14, 4),
                                      ToolTip = "Adds the laptop to the ITMS Inspection Queue one more time. The earlier request stays as it is." };
            _btnResend.Click += async (s, e) => await SendAsync(true);
            againButtons.Children.Add(_btnUpdate);
            againButtons.Children.Add(_btnResend);
            _again.Children.Add(againButtons);
            resultText.Children.Add(_again);
            Grid.SetColumn(resultText, 1);
            resultGrid.Children.Add(resultText);
            _resultBox.Child = resultGrid;
            AutomationProperties.SetLiveSetting(_resultTitle, AutomationLiveSetting.Assertive);   // screen readers announce the result
            body.Children.Add(_resultBox);

            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            // ---------------------------------------------------------------- buttons
            var footer = new Grid { Margin = new Thickness(22, 10, 22, 16) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _btnRefresh = new Button { Content = "Check again with the Hub", Style = St("LinkButton"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                                       ToolTip = "Syncs with the Inspection Hub now and asks again where this USB may send. Nothing is sent to ITMS." };
            _btnRefresh.Click += async (s, e) => await RefreshAsync();
            footer.Children.Add(_btnRefresh);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            _btnClose = new Button { Content = "Close", Style = St("BaseButton"), MinWidth = 96, MinHeight = 36, IsCancel = true };
            _btnClose.Click += (s, e) => Close();
            _btnPrimary = new Button { Style = St("PrimaryButton"), MinWidth = 150, MinHeight = 36, Margin = new Thickness(10, 0, 0, 0), IsEnabled = false, IsDefault = true };
            SetPrimary("Send to ITMS");
            _btnPrimary.Click += async (s, e) => await SendAsync(false);
            right.Children.Add(_btnClose);
            right.Children.Add(_btnPrimary);
            Grid.SetColumn(right, 1);
            footer.Children.Add(right);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
            ShowDestination(Auth, checking: true);
            Show("Neutral", "\uE946", "Checking…", "Asking the Inspection Hub where this USB sends.");
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            Loaded += async (s, e) => { if (_preview) DrawPreview(); else await LoadAsync(); };
        }

        private void DrawPreview()
        {
            ShowDestination(Auth, checking: false);
            ShowEntry();
            if (_previewStep < 0) return;
            string where = Auth.ProfileName.Length > 0 ? Auth.ProfileName : "ITMS";
            _more.Visibility = Visibility.Collapsed;
            Show("Neutral", "\uE724", "Sending to " + where + "…", null);
            _progress.Visibility = Visibility.Visible;
            var rows = new[] { Step("Saving the laptop on this USB"), Step("Permission from the Inspection Hub"), Step("Sending to " + where) };
            for (int i = 0; i < rows.Length; i++) Mark(rows[i], i < _previewStep ? StepState.Done : i == _previewStep ? StepState.Running : StepState.Waiting);
            SetBusy(true);
            _busy = false;   // the preview window must close
        }

        private static string StatusText(ItmsAuthorization a)
        {
            switch (a.Check(DateTime.UtcNow))
            {
                case ItmsGate.Ready: return "Ready to send";
                case ItmsGate.NotPermitted: return a.StatusText;
                case ItmsGate.Expired: case ItmsGate.ClockChanged: return "Needs confirmation";
                case ItmsGate.NoCredential: return "Allowed, connecting";
                default: return "Not confirmed";
            }
        }

        // ------------------------------------------------------------------ loading and refreshing

        private async Task LoadAsync()
        {
            if (!_payload.IsValid)
            {
                ShowDestination(Auth, checking: false);
                Show("Fail", "\uE783", "This laptop cannot be sent", string.Join(" ", _payload.Problems) + " ITMS needs the serial number to identify the laptop.");
                _btnPrimary.IsEnabled = false;
                return;
            }
            try { _entry = ItmsService.Existing(_detection); }
            catch (Exception ex) { AppLog.Warn("The list of laptops waiting for ITMS could not be read: " + ex.Message); }
            ShowEntry();
            SetBusy(true);
            ItmsAuthorization auth;
            try { auth = await ItmsService.ConfirmAsync(); }
            catch (Exception ex) { AppLog.Warn("ITMS permission check failed: " + ex.Message); auth = Auth; }
            SetBusy(false);
            ShowDestination(auth, checking: false);
            ShowEntry();
        }

        private async Task RefreshAsync()
        {
            ShowDestination(Auth, checking: true);
            SetBusy(true);
            ItmsAuthorization auth;
            try { auth = await ItmsService.RefreshAsync(); }
            catch (Exception ex) { AppLog.Warn("ITMS permission refresh failed: " + ex.Message); auth = Auth; }
            SetBusy(false);
            ShowDestination(auth, checking: false);
            ShowEntry();
        }

        // ------------------------------------------------------------------ destination

        private void ShowDestination(ItmsAuthorization auth, bool checking)
        {
            bool enrolled = Enrolled;
            string id = _preview ? _previewUsb : PlatformRecordService.Registration?.RegistrationId.ToString() ?? "";
            string name = _preview ? "" : PlatformRecordService.Status.UsbLabel;
            _usb.Text = !enrolled ? "Not activated" : id + (string.IsNullOrEmpty(name) ? "" : "  ·  " + name);

            bool assigned = enrolled && auth.Known && auth.ProfileName.Length > 0;
            string website = assigned ? auth.ProfileName : !enrolled ? "None" : auth.Known ? "None" : "Not confirmed yet";
            _website.Text = website;
            _destinationName.Text = assigned ? auth.ProfileName : website;
            _destinationName.Foreground = assigned ? Res("TextPrimary") : Res("TextSecondary");
            SetEnvironment(_environmentPill, assigned ? auth.Environment : "");
            SetEnvironment(_environmentPill2, assigned ? auth.Environment : "");

            var gate = auth.Check(DateTime.UtcNow);
            string note = null;
            if (checking) Connection("\uE895", "TextMuted", "Checking with the Inspection Hub…");
            else if (!enrolled)
            {
                Connection("\uE783", "FailBrush", "USB not activated");
                note = "A Super Admin activates this USB in the Inspection Hub and chooses its ITMS website.";
            }
            else if (gate == ItmsGate.Ready) Connection("\uE73E", "PassBrush", "Ready to send");
            else
            {
                Connection(gate == ItmsGate.NotPermitted ? "\uE783" : "\uE7BA", gate == ItmsGate.NotPermitted ? "FailBrush" : "WarnBrush", StatusText(auth));
                note = auth.Describe(DateTime.UtcNow);
            }
            _connectionNote.Text = note ?? "";
            _connectionNote.Foreground = Res("TextSecondary");
            _connectionNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Connection(string glyph, string brush, string text)
        {
            _connectionIcon.Text = glyph;
            _connectionIcon.Foreground = Res(brush);
            _connection.Text = text;
        }

        /// <summary>The environment as a label that cannot be overlooked: production is never shown like a test system.</summary>
        private static void SetEnvironment(Border pill, string environment)
        {
            string env = (environment ?? "").Trim();
            if (env.Length == 0) { pill.Visibility = Visibility.Collapsed; return; }
            bool production = env.Equals("production", StringComparison.OrdinalIgnoreCase) || env.Equals("prod", StringComparison.OrdinalIgnoreCase) || env.Equals("live", StringComparison.OrdinalIgnoreCase);
            pill.Visibility = Visibility.Visible;
            pill.Background = Res(production ? "FailSoft" : "WarnSoft");
            pill.BorderBrush = Res(production ? "FailBrush" : "WarnBrush");
            ((TextBlock)pill.Child).Text = env.ToUpperInvariant();
            ((TextBlock)pill.Child).Foreground = Res("TextPrimary");
            pill.ToolTip = production ? "A live ITMS website with real stock." : "Not the live ITMS website.";
        }

        private bool MaySend => Enrolled && _payload.IsValid && Auth.Check(DateTime.UtcNow) == ItmsGate.Ready;

        // ------------------------------------------------------------------ what happened to this laptop

        private void ShowEntry()
        {
            var e = _entry;
            _again.Visibility = Visibility.Collapsed;
            _btnUpdate.Visibility = Visibility.Collapsed;
            _btnPrimary.Visibility = Visibility.Visible;
            _steps.Children.Clear();
            _resultFacts.Children.Clear();
            if (!_payload.IsValid) { _btnPrimary.IsEnabled = false; return; }
            if (e == null)
            {
                Show("Neutral", "\uE724", "Not sent yet", "Only this laptop's specifications are sent, directly to ITMS. ITMS adds it to its Registration Queue.");
                SetPrimary("Send to ITMS");
                Details(null);
            }
            else if (e.State == ItmsOutboxState.Received)
            {
                Show("Pass", "\uE73E", "Received by ITMS", "ITMS confirmed that it has this laptop.", celebrate: true);
                if (!string.IsNullOrEmpty(e.Receipt)) Fact("ITMS request", e.Receipt, strong: true);
                if (e.ReceivedUtc != null) Fact("Received", e.ReceivedUtc.Value.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture));
                Fact("Destination", Destination(e));
                _btnPrimary.Visibility = Visibility.Collapsed;
                _again.Visibility = Visibility.Visible;
                _btnUpdate.Visibility = Visibility.Visible;
                _againText.Text = "Changed or tested something since? Update replaces " + (string.IsNullOrEmpty(e.Receipt) ? "the request" : e.Receipt) + " in the ITMS Inspection Queue and marks it as updated. Send as a new request adds a second one.";
                Details(e);
            }
            else if (e.State == ItmsOutboxState.Rejected)
            {
                Show("Fail", "\uE783", "ITMS did not accept this laptop", Plain(e.LastMessage, "ITMS did not accept this laptop's details.") + " Detect the laptop again and send it as a new request, or tell your administrator.");
                Fact("Destination", Destination(e));
                _btnPrimary.Visibility = Visibility.Collapsed;
                _again.Visibility = Visibility.Visible;
                _againText.Text = "Detect the laptop again first, then send it as a new request.";
                Details(e, open: true);
            }
            else if (e.Attempts == 0 && string.IsNullOrEmpty(e.LastCategory))
            {
                Show("Neutral", "\uE724", "Ready to send", "This laptop is saved on the USB and has not been sent yet.");
                SetPrimary("Send to ITMS");
                Details(e);
            }
            else
            {
                Show("Warn", "\uE7BA", "Not sent yet: waiting on this USB", Plain(e.LastMessage, "The laptop has not reached ITMS yet.") + " Nothing is lost: it is saved on this USB and is sent again by itself. ITMS has not confirmed it.");
                if (e.HasDestination) Fact("Destination", Destination(e));
                if (e.NextAttemptUtc != null) Fact("Next automatic try", "after " + e.NextAttemptUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));
                SetPrimary("Try again now");
                Details(e);
            }
            _btnPrimary.IsEnabled = !_busy && MaySend;
            _btnResend.IsEnabled = !_busy && MaySend;
            _btnUpdate.IsEnabled = !_busy && MaySend;
            _btnClose.IsDefault = _btnPrimary.Visibility != Visibility.Visible;
        }

        private string Destination(ItmsOutboxEntry e)
        {
            if (e.ProfileName.Length > 0) return e.ProfileName + (e.Environment.Length > 0 ? " (" + e.Environment.ToUpperInvariant() + ")" : "");
            var now = Auth;
            return e.IsFor(now) && now.ProfileName.Length > 0 ? now.DestinationText : e.Environment.Length > 0 ? "ITMS " + e.Environment.ToUpperInvariant() : "ITMS";
        }

        private static string Plain(string message, string fallback) => string.IsNullOrWhiteSpace(message) ? fallback : message.Trim();

        /// <summary>The technical part, out of the way: the request id and the attempts, for an administrator.</summary>
        private void Details(ItmsOutboxEntry e, bool open = false)
        {
            if (e == null) { _more.Visibility = Visibility.Collapsed; return; }
            var parts = new List<string> { "Request id " + e.RequestId };
            if (e.Attempts > 0) parts.Add(e.Attempts.ToString(CultureInfo.InvariantCulture) + (e.Attempts == 1 ? " attempt" : " attempts"));
            if (e.LastAttemptUtc != null) parts.Add("last tried " + e.LastAttemptUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            _moreText.Text = string.Join("\n", parts);
            _moreText.Foreground = Res("TextSecondary");
            _more.Visibility = Visibility.Visible;
            _more.IsExpanded = open;
        }

        // ------------------------------------------------------------------ sending

        private static UIElement AgainContent(string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        private async Task SendAsync(bool asNew, bool update = false)
        {
            if (_busy || _preview) return;
            // The request this one replaces: the one ITMS confirmed for this laptop.
            string replaces = update && _entry != null && _entry.State == ItmsOutboxState.Received ? _entry.RequestId : null;
            string replacesLabel = _entry != null && !string.IsNullOrEmpty(_entry.Receipt) ? _entry.Receipt : "the earlier request";
            if (update && replaces == null) return;
            if (update)
            {
                if (Dialogs.Choice(this, "Send to ITMS", "Update " + replacesLabel + " in ITMS?",
                        "The laptop is sent as it is now. If " + replacesLabel + " is still waiting in the ITMS Inspection Queue it is replaced; if it was already registered, the reviewer sees the update next to the registered laptop.", "Cancel", "Update the request") != 1) return;
            }
            else if (asNew && Dialogs.Choice(this, "Send to ITMS", "Send this laptop again as a new request?",
                    "This laptop was already handled as one request. A new request can add it to the ITMS Registration Queue a second time.", "Cancel", "Send as a new request") != 1) return;
            SetBusy(true);
            _more.Visibility = Visibility.Collapsed;
            _resultFacts.Children.Clear();
            string where = Auth.ProfileName.Length > 0 ? Auth.ProfileName : "ITMS";
            Show("Neutral", "\uE724", "Sending to " + where + "…", null);
            _progress.Visibility = Visibility.Visible;
            var saving = Step("Saving the laptop on this USB");
            var asking = Step("Permission from the Inspection Hub");
            var sending = Step("Sending to " + where);
            Mark(saving, StepState.Running);
            ItmsOutboxEntry result;
            try
            {
                // Each line is ticked only when that step has really finished.
                var entry = await Task.Run(() => ItmsService.Prepare(_detection, asNew, replaces));
                _entry = entry;
                Mark(saving, StepState.Done);
                var progress = new Progress<ItmsService.SendStep>(step =>
                {
                    if (step == ItmsService.SendStep.AskingHub) Mark(asking, StepState.Running);
                    else { Mark(asking, StepState.Done); Mark(sending, StepState.Running); }
                });
                result = await ItmsService.SendAsync(entry, default(System.Threading.CancellationToken), progress);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Send to ITMS failed: " + ex.GetType().Name + ": " + ex.Message);
                _progress.Visibility = Visibility.Collapsed;
                _steps.Children.Clear();
                SetBusy(false);
                Show("Fail", "\uE783", "Not sent", "The laptop could not be saved for sending. Check that the USB is connected and not full, then try again.");
                SetPrimary("Try again");
                _btnPrimary.IsEnabled = MaySend;
                return;
            }
            _entry = result;
            _progress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            ShowDestination(Auth, checking: false);
            ShowEntry();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnPrimary.IsEnabled = !busy && MaySend;
            _btnResend.IsEnabled = !busy && MaySend;
            _btnUpdate.IsEnabled = !busy && MaySend;
            _btnClose.IsEnabled = !busy;
            _btnRefresh.IsEnabled = !busy;
        }

        private void SetPrimary(string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var icon = Icon("\uE724", 13);
            icon.Margin = new Thickness(0, 1, 8, 0);
            sp.Children.Add(icon);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            _btnPrimary.Content = sp;
            AutomationProperties.SetName(_btnPrimary, text);
        }

        // ------------------------------------------------------------------ result box

        private void Show(string tone, string glyph, string title, string text, bool celebrate = false)
        {
            bool changed = _shown != tone + "|" + title;
            _shown = tone + "|" + title;
            _resultIcon.Text = glyph;
            _resultIcon.Foreground = tone == "Pass" ? Res("PassBrush") : tone == "Fail" ? Res("FailBrush") : tone == "Warn" ? Res("WarnBrush") : Res("TextMuted");
            _resultTitle.Text = title;
            _resultText.Text = text ?? "";
            _resultText.Foreground = Res("TextSecondary");
            _resultText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            _resultBox.Background = Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : tone == "Warn" ? "WarnSoft" : "NeutralSoft");
            _resultBox.BorderThickness = new Thickness(1);
            _resultBox.BorderBrush = tone == "Pass" ? Res("PassBrush") : tone == "Fail" ? Res("FailBrush") : tone == "Warn" ? Res("WarnBrush") : Res("BorderSubtle");
            if (!changed || !IsLoaded || !SystemParameters.ClientAreaAnimation) return;
            // A short fade when the state changes; the confirmation also gets a small "pop" of its tick.
            _resultBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (celebrate && _resultIcon.RenderTransform is ScaleTransform scale)
            {
                var pop = new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }

        private void Fact(string label, string value, bool strong = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Center });
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = strong ? 17 : 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            _resultFacts.Children.Add(g);
        }

        private enum StepState { Waiting, Running, Done }

        private StackPanel Step(string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            var icon = Icon("\uEA3A", 13);
            icon.Width = 22;
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = text, FontSize = 13 });
            _steps.Children.Add(row);
            Mark(row, StepState.Waiting);
            return row;
        }

        private static void Mark(StackPanel row, StepState state)
        {
            var icon = (TextBlock)row.Children[0];
            var text = (TextBlock)row.Children[1];
            icon.Text = state == StepState.Done ? "\uE73E" : state == StepState.Running ? "\uE895" : "\uEA3A";
            icon.Foreground = Res(state == StepState.Done ? "PassBrush" : state == StepState.Running ? "AccentText" : "TextMuted");
            text.Foreground = Res(state == StepState.Waiting ? "TextMuted" : "TextPrimary");
            text.FontWeight = state == StepState.Running ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // ------------------------------------------------------------------ small parts

        private static void Arrange(Grid cards, StackPanel left, StackPanel right, double width)
        {
            bool wide = double.IsNaN(width) || width >= 560;
            if (wide == (cards.ColumnDefinitions.Count == 3)) return;
            cards.ColumnDefinitions.Clear();
            cards.RowDefinitions.Clear();
            if (wide)
            {
                cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                Grid.SetColumn(right, 2); Grid.SetRow(right, 0);
                right.Margin = new Thickness(0);
            }
            else
            {
                cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                Grid.SetColumn(right, 0); Grid.SetRow(right, 1);
                right.Margin = new Thickness(0, 12, 0, 0);
            }
        }

        /// <summary>A small caption with a card under it; the card's content is a StackPanel.</summary>
        private static StackPanel Section(string caption)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = caption, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("TextMuted"), Margin = new Thickness(2, 0, 0, 6) });
            sp.Children.Add(new Border { Style = St("Card"), Child = new StackPanel() });
            return sp;
        }

        private static void AddRow(StackPanel parent, string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var v = Value();
            v.Text = value;
            AddRow(parent, label, v);
        }

        private static void AddRow(StackPanel parent, string label, UIElement value)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Res("TextSecondary"), VerticalAlignment = VerticalAlignment.Top });
            if (value is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(value, 1);
            g.Children.Add(value);
            parent.Children.Add(g);
        }

        private static string Join(string a, string b)
        {
            a = (a ?? "").Trim(); b = (b ?? "").Trim();
            if (a.Length == 0) return b;
            if (b.Length == 0 || a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0) return a;
            return a + "  ·  " + b;
        }

        private static TextBlock Value() => new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

        private static TextBlock Icon(string glyph, double size) =>
            new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = size, VerticalAlignment = VerticalAlignment.Center };

        private static Border Pill() => new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold },
        };

        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static Style St(string k) => (Style)Application.Current.FindResource(k);
    }
}
