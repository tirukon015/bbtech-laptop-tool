using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// DETECT → Send to ITMS. Shows the laptop, whether the Inspection Hub allows this USB to send, and what ITMS
    /// answered. The laptop goes straight from this program to ITMS; the Hub only gives the permission and the
    /// connection details. "Received" is shown only when ITMS itself confirmed it. A laptop that could not be sent
    /// waits on the USB as the same request, so trying again never adds it to ITMS twice.
    /// </summary>
    public sealed class ItmsSendWindow : Window
    {
        private readonly DetectionResult _detection;
        private readonly ItmsDevicePayload _payload;
        private ItmsOutboxEntry _entry;

        private readonly TextBlock _permission = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _status = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _message = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        private readonly TextBlock _details = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly Border _statusBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 12, 0, 0) };
        private readonly Border _permissionBox = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 12, 0, 0) };
        private readonly Button _btnPrimary;
        private readonly Button _btnResend;
        private readonly Button _btnClose;
        private readonly Button _btnRefresh;
        private bool _busy;

        public ItmsSendWindow(DetectionResult detection)
        {
            _detection = detection ?? throw new ArgumentNullException(nameof(detection));
            _payload = ItmsDevicePayload.From(detection);

            Title = "Send to ITMS";
            var workArea = SystemParameters.WorkArea;
            Width = Math.Min(600, Math.Max(380, workArea.Width * 0.90));
            MinWidth = 360;
            MaxHeight = Math.Max(380, workArea.Height * 0.92);
            MinHeight = 300;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            Foreground = Res("TextPrimary");

            var root = new Grid { Margin = new Thickness(20, 16, 20, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock { Text = "Send this laptop to ITMS", FontSize = 19, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock
            {
                Text = "Only this laptop's specifications are sent, directly to ITMS. ITMS adds it to its Registration Queue, where it is reviewed and registered.",
                Style = St("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var body = new StackPanel();
            var card = new Border { Style = St("Card") };
            var rows = new StackPanel();
            AddRow(rows, "Serial number", _payload.SerialNumber);
            AddRow(rows, "Brand", _payload.Brand);
            AddRow(rows, "Model", _payload.Model);
            AddRow(rows, "Model number", _payload.ModelNumber);
            AddRow(rows, "Processor", _payload.Cpu);
            AddRow(rows, "Generation", _payload.Generation);
            AddRow(rows, "RAM", _payload.Ram);
            AddRow(rows, "Storage", _payload.Storage);
            AddRow(rows, "Battery health", _payload.BatteryHealth);
            card.Child = rows;
            body.Children.Add(card);

            _permissionBox.Child = _permission;
            body.Children.Add(_permissionBox);

            var statusPanel = new StackPanel();
            statusPanel.Children.Add(_status);
            statusPanel.Children.Add(_message);
            statusPanel.Children.Add(_details);
            _statusBox.Child = statusPanel;
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);   // screen readers announce the result
            body.Children.Add(_statusBox);

            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(0, 0, 0, 12) };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            _btnPrimary = new Button { Content = "_Send to ITMS", Style = St("PrimaryButton"), MinWidth = 120, Margin = new Thickness(6, 4, 0, 4), IsEnabled = false, IsDefault = true };
            _btnPrimary.Click += async (s, e) => await SendAsync(false);
            _btnResend = new Button { Content = "Send again as a _new request", Style = St("BaseButton"), MinWidth = 130, Margin = new Thickness(6, 4, 0, 4), Visibility = Visibility.Collapsed };
            _btnResend.Click += async (s, e) => await SendAsync(true);
            // 2.10.0: after an administrator changes something in the Hub, there is no need to wait for the next sync.
            _btnRefresh = new Button { Content = "_Refresh permission", Style = St("BaseButton"), MinWidth = 120, Margin = new Thickness(6, 4, 0, 4),
                                       ToolTip = "Syncs with the Inspection Hub now and asks again whether this USB may send to ITMS. Nothing is sent to ITMS." };
            _btnRefresh.Click += async (s, e) => await RefreshAsync();
            _btnClose = new Button { Content = "_Close", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(6, 4, 0, 4), IsCancel = true };
            _btnClose.Click += (s, e) => Close();
            buttons.Children.Add(_btnRefresh);
            buttons.Children.Add(_btnPrimary);
            buttons.Children.Add(_btnResend);
            buttons.Children.Add(_btnClose);
            Grid.SetRow(buttons, 2);
            root.Children.Add(buttons);

            Content = root;
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            Loaded += async (s, e) => await LoadAsync();
        }

        private async Task RefreshAsync()
        {
            _permission.Text = "Syncing with the Inspection Hub and asking again…";
            Tone(_permissionBox, "Neutral");
            SetBusy(true);
            ItmsAuthorization auth;
            try { auth = await ItmsService.RefreshAsync(); }
            catch (Exception ex) { AppLog.Warn("ITMS permission refresh failed: " + ex.Message); auth = ItmsService.Authorization; }
            SetBusy(false);
            ShowPermission(auth);
            ShowEntry();
        }

        private async Task LoadAsync()
        {
            if (!_payload.IsValid)
            {
                Show("Cannot be sent", string.Join(" ", _payload.Problems) + " ITMS needs the serial number to identify the laptop.", "Fail");
                ShowPermission(ItmsService.Authorization);
                return;
            }
            try { _entry = ItmsService.Existing(_detection); }
            catch (Exception ex) { AppLog.Warn("The list of laptops waiting for ITMS could not be read: " + ex.Message); }
            ShowEntry();
            _permission.Text = "Checking with the Inspection Hub whether this USB may send to ITMS…";
            Tone(_permissionBox, "Neutral");
            SetBusy(true);
            ItmsAuthorization auth;
            try { auth = await ItmsService.ConfirmAsync(); }
            catch (Exception ex) { AppLog.Warn("ITMS permission check failed: " + ex.Message); auth = ItmsService.Authorization; }
            SetBusy(false);
            ShowPermission(auth);
            ShowEntry();
        }

        private void ShowPermission(ItmsAuthorization auth)
        {
            var gate = auth.Check(DateTime.UtcNow);
            if (!PlatformRecordService.IsEnrolled)
            {
                _permission.Text = "Not possible: this USB has not been activated. An administrator activates it in the Inspection Hub, and then allows it to send to ITMS.";
                Tone(_permissionBox, "Warn");
                return;
            }
            string usb = PlatformRecordService.Registration?.RegistrationId.ToString() ?? "";
            string name = PlatformRecordService.Status.UsbLabel;
            _permission.Text = "USB " + usb + (string.IsNullOrEmpty(name) ? "" : " (" + name + ")") + "\n" + ItmsService.Explain(auth, DateTime.UtcNow)
                + (gate == ItmsGate.Ready && !string.IsNullOrEmpty(auth.Environment) && auth.Environment != "production" ? " (ITMS " + auth.Environment + " system)" : "");
            Tone(_permissionBox, gate == ItmsGate.Ready ? "Pass" : gate == ItmsGate.NotPermitted ? "Fail" : "Warn");
        }

        private bool MaySend => PlatformRecordService.IsEnrolled && _payload.IsValid && ItmsService.Authorization.Check(DateTime.UtcNow) == ItmsGate.Ready;

        private void ShowEntry()
        {
            var e = _entry;
            _btnResend.Visibility = Visibility.Collapsed;
            if (!_payload.IsValid) { _btnPrimary.IsEnabled = false; return; }
            if (e == null)
            {
                Show("Not sent yet", "This laptop has not been sent to ITMS from this USB.", "Neutral");
                _btnPrimary.Content = "_Send to ITMS";
            }
            else if (e.State == ItmsOutboxState.Received)
            {
                Show("Received by ITMS", "ITMS confirmed that it has this laptop" + (string.IsNullOrEmpty(e.Receipt) ? "." : " (" + e.Receipt + ")."), "Pass", Details(e));
                _btnPrimary.Visibility = Visibility.Collapsed;
                _btnResend.Visibility = Visibility.Visible;
            }
            else if (e.State == ItmsOutboxState.Rejected)
            {
                Show("Rejected by ITMS", Plain(e.LastMessage, "ITMS did not accept this laptop's details.") + " Detect the laptop again and send it as a new request, or tell your administrator.", "Fail", Details(e));
                _btnPrimary.Visibility = Visibility.Collapsed;
                _btnResend.Visibility = Visibility.Visible;
            }
            else if (e.Attempts == 0 && string.IsNullOrEmpty(e.LastCategory))
            {
                Show("Ready to send", "This laptop is saved on the USB and has not been sent yet.", "Neutral", Details(e));
                _btnPrimary.Content = "_Send to ITMS";
            }
            else
            {
                Show("Waiting to be sent", Plain(e.LastMessage, "The laptop has not reached ITMS yet.") + " It is saved on the USB and is sent again automatically; ITMS has NOT confirmed it.", "Warn", Details(e));
                _btnPrimary.Content = "_Try again now";
            }
            _btnPrimary.IsEnabled = !_busy && MaySend;
            _btnResend.IsEnabled = !_busy && MaySend;
        }

        private static string Plain(string message, string fallback) => string.IsNullOrWhiteSpace(message) ? fallback : message.Trim();

        private static string Details(ItmsOutboxEntry e)
        {
            var parts = new List<string> { "Request " + e.RequestId };
            if (e.Attempts > 0) parts.Add(e.Attempts.ToString(CultureInfo.InvariantCulture) + (e.Attempts == 1 ? " attempt" : " attempts"));
            if (e.LastAttemptUtc != null) parts.Add("last tried " + e.LastAttemptUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            if (e.ReceivedUtc != null) parts.Add("confirmed " + e.ReceivedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            if (e.IsPending && e.NextAttemptUtc != null) parts.Add("next automatic try after " + e.NextAttemptUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));
            return string.Join("  ·  ", parts);
        }

        private async Task SendAsync(bool asNew)
        {
            if (_busy) return;
            if (asNew)
            {
                var answer = MessageBox.Show(this,
                    "This laptop was already handled as one request. Sending it again as a new request can add it to the ITMS Registration Queue a second time.\n\nSend it again as a new request?",
                    "Send to ITMS", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
            }
            SetBusy(true);
            Show("Sending…", "Asking the Inspection Hub for permission, then sending the laptop to ITMS.", "Neutral");
            try
            {
                var entry = await Task.Run(() => ItmsService.Prepare(_detection, asNew));
                _entry = await ItmsService.SendAsync(entry);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Send to ITMS failed: " + ex.GetType().Name + ": " + ex.Message);
                SetBusy(false);
                Show("Not sent", "The laptop could not be saved for sending. Check that the USB is connected and not full, then try again.", "Fail");
                _btnPrimary.IsEnabled = MaySend;
                return;
            }
            SetBusy(false);
            _btnPrimary.Visibility = Visibility.Visible;
            ShowPermission(ItmsService.Authorization);
            ShowEntry();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _btnPrimary.IsEnabled = !busy && MaySend;
            _btnResend.IsEnabled = !busy && MaySend;
            _btnClose.IsEnabled = !busy;
            _btnRefresh.IsEnabled = !busy;
            Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
        }

        private void Show(string status, string message, string tone, string details = null)
        {
            _status.Text = status;
            _message.Text = message ?? "";
            _details.Text = details ?? "";
            _details.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            Tone(_statusBox, tone);
        }

        private static void Tone(Border box, string tone)
        {
            box.Background = Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : tone == "Warn" ? "WarnSoft" : "NeutralSoft");
            box.BorderThickness = new Thickness(tone == "Neutral" ? 0 : 3, 0, 0, 0);   // not colour alone: the wording says the state, the bar repeats it
            box.BorderBrush = tone == "Pass" ? Res("PassBrush") : tone == "Fail" ? Res("FailBrush") : tone == "Warn" ? Res("WarnBrush") : null;
        }

        private static void AddRow(StackPanel parent, string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, Style = St("Muted") });
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            parent.Children.Add(g);
        }

        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static Style St(string k) => (Style)Application.Current.FindResource(k);
    }
}
