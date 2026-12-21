using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// "USB &amp; Sync": what is on this USB, what is backed up on the bbtech Inspection Hub, a Sync now button,
    /// preparing for formatting, recovery after formatting, application updates and appearance. Every figure is
    /// read from the USB's own records or confirmed by the Hub; nothing is estimated.
    /// </summary>
    public sealed class UsbSyncWindow : Window
    {
        private readonly StackPanel _status = new StackPanel();
        private readonly TextBlock _syncResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly StackPanel _format = new StackPanel();
        private readonly TextBlock _recoveryResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock _updateResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private ReleaseInfo _offer;

        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static Style St(string k) => (Style)Application.Current.FindResource(k);

        private string _pendingTheme;

        public static void ShowFor(Window owner)
        {
            var w = new UsbSyncWindow { Owner = owner };
            w.ShowDialog();
            if (w._pendingTheme != null) ThemeManager.SwitchLive(w._pendingTheme);   // after the dialog: every window is rebuilt
        }

        private UsbSyncWindow()
        {
            Title = "USB & Sync - BBTech Laptop Tool";
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            Foreground = Res("TextPrimary");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            MinWidth = 600; MinHeight = 420;
            PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            MainWindow.FitToScreen(this, 900, 720);

            var tabs = new TabControl { Margin = new Thickness(12) };
            tabs.Items.Add(new TabItem { Header = "Status & sync", Content = Scroll(StatusPage()) });
            tabs.Items.Add(new TabItem { Header = "Before formatting", Content = Scroll(FormatPage()) });
            tabs.Items.Add(new TabItem { Header = "Recovery", Content = Scroll(RecoveryPage()) });
            tabs.Items.Add(new TabItem { Header = "Updates", Content = Scroll(UpdatesPage()) });
            tabs.Items.Add(new TabItem { Header = "Audit log", Content = Scroll(AuditPage()) });
            tabs.Items.Add(new TabItem { Header = "Appearance", Content = Scroll(AppearancePage()) });
            Content = tabs;
            Loaded += (s, e) => { RefreshStatus(); RefreshFormat(); };
        }

        private static ScrollViewer Scroll(UIElement e) => new ScrollViewer { Content = e, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(16) };

        private static TextBlock H(string t) => new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), Foreground = Res("TextPrimary") };
        private static TextBlock P(string t, string brush = "TextMuted") => new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), Foreground = Res(brush) };
        private static Button B(string t, RoutedEventHandler click, string style = "BaseButton")
        {
            var b = new Button { Content = t, Style = St(style), Margin = new Thickness(0, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += click;
            return b;
        }

        private static Grid Rows(params (string Key, string Value, string Brush)[] rows)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int i = 0;
            foreach (var r in rows)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = new TextBlock { Text = r.Key, Foreground = Res("TextMuted"), Margin = new Thickness(0, 3, 8, 3) };
                var v = new TextBlock { Text = r.Value ?? "", Foreground = Res(r.Brush ?? "TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(k, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                g.Children.Add(k); g.Children.Add(v);
                i++;
            }
            return g;
        }

        private static Border Card(params UIElement[] children)
        {
            var sp = new StackPanel();
            foreach (var c in children) sp.Children.Add(c);
            return new Border { Style = St("Card"), Child = sp, Margin = new Thickness(0, 0, 0, 12) };
        }

        private static string Mb(long b) => (b / 1048576.0).ToString("N0") + " MB";

        // ------------------------------------------------------------------ status and sync

        private UIElement StatusPage()
        {
            var sp = new StackPanel();
            sp.Children.Add(Card(H("This USB"), _status));
            sp.Children.Add(Card(H("Backup to the bbtech Inspection Hub"),
                P("Inspections are saved on this USB first and work offline. They are backed up automatically: at start, every few minutes, when the internet returns and after each inspection. A record counts as backed up only when the Hub confirms it with a receipt; sending the same record again never creates a duplicate. \"Sync now\" only starts it sooner."),
                B("Sync now", async (s, e) => await SyncNow((Button)s), "PrimaryButton"), _syncResult));
            return sp;
        }

        private void RefreshStatus()
        {
            _status.Children.Clear();
            try
            {
                var store = PlatformRecordService.Store;
                var reg = store.ReadRegistration();
                var ready = store.FormatReadiness();
                var cfg = store.ReadConfig();
                var space = store.DriveSpace();
                var client = PlatformRecordService.CreateClient();
                long minFree = RemoteSettings.Int(cfg?.Settings, RemoteSettings.StorageMinFreeMb) * 1048576L;
                bool low = space.HasValue && space.Value.Free < minFree;
                _status.Children.Add(Rows(
                    ("USB id", reg == null ? "Not registered — enroll it with a code from an administrator (Recovery tab)" : reg.RegistrationId + " · credential generation " + reg.Generation + (string.IsNullOrEmpty(UsbName(reg)) ? "" : " · " + UsbName(reg)), reg == null ? "WarnBrush" : null),
                    ("ITMS website", ItmsService.Authorization.DestinationText + " (chosen in the Inspection Hub)", ItmsService.Authorization.Permission == BBTech.Core.Integration.ItmsStatus.Authorised ? "PassBrush" : null),
                    ("Sending to ITMS", ItmsService.StatusText() + " (Sync now also refreshes it)", ItmsService.StatusText() == "Ready to send" ? "PassBrush" : "WarnBrush"),
                    ("Records stored on", PlatformRecordService.OnUsb ? "this USB" : "this laptop's fallback folder (the USB is not writable)", PlatformRecordService.OnUsb ? null : "WarnBrush"),
                    ("bbtech Inspection Hub", client.IsConfigured ? SettingsService.Store.EffectiveBbtechApiUrl : "not set up on this USB", client.IsConfigured ? null : "WarnBrush"),
                    ("Inspection records", ready.TotalRecords + " (" + ready.OnUsb + " kept on the USB)", null),
                    ("Backed up (receipt verified)", ready.BackedUp.ToString(), "PassBrush"),
                    ("Waiting for backup", ready.NotBackedUp.ToString(), ready.NotBackedUp > 0 ? "WarnBrush" : null),
                    ("Backup states", string.Join(" · ", store.All(out _).GroupBy(x => x.Status.UploadState(PlatformRecordService.Status.Uploading && x.Status.Backup != BackupState.Verified))
                        .OrderBy(g => Array.IndexOf(UploadState.All, g.Key)).Select(g => g.Key + ": " + g.Count()).DefaultIfEmpty("no records")), null),
                    ("Hardware snapshots", SnapshotText(), SnapshotsRefused() > 0 ? "WarnBrush" : null),
                    ("Damaged files (quarantined)", ready.Damaged.ToString(), ready.Damaged > 0 ? "FailBrush" : null),
                    ("Last backup confirmed", LocalTime(ready.LastBackupAt) ?? "never", null),
                    ("Free space", space.HasValue ? Mb(space.Value.Free) + " of " + Mb(space.Value.Total) + (low ? " — below the " + Mb(minFree) + " minimum" : "") : "unknown", low ? "WarnBrush" : null),
                    ("Remote settings", cfg == null || cfg.Version == 0 ? "Hub defaults (no settings published)" : "version " + cfg.Version, null),
                    ("Test configuration", "version " + BBTech.LaptopTool.Services.MasterDataService.TestDefinitions.Version, null),
                    ("App version", AppPaths.Version, null)));
            }
            catch (Exception ex)
            {
                AppLog.Warn("USB status could not be read", ex);
                _status.Children.Add(P("The USB status could not be read: " + ex.Message, "FailBrush"));
            }
        }

        private static int SnapshotsRefused() => PlatformRecordService.Snapshots.All().Count(s => s.State == SnapshotState.Refused);

        /// <summary>What was read from laptops and is waiting for the Hub (sent automatically after the inspections).</summary>
        private static string SnapshotText()
        {
            var all = PlatformRecordService.Snapshots.All();
            int sent = all.Count(s => s.State == SnapshotState.Sent), refused = all.Count(s => s.State == SnapshotState.Refused), waiting = all.Count - sent - refused;
            if (all.Count == 0) return "none yet";
            return sent + " sent, " + waiting + " waiting" + (refused > 0 ? ", " + refused + " refused by the Hub (kept on the USB)" : "");
        }

        /// <summary>The name the Hub gives this USB (it can be renamed there), else the one from its enrollment.</summary>
        private static string UsbName(BBTech.Core.Records.UsbRegistrationInfo reg)
        {
            string fromHub = PlatformRecordService.Status.UsbLabel;
            return string.IsNullOrEmpty(fromHub) ? reg?.Label ?? "" : fromHub;
        }

        private async Task SyncNow(Button b)
        {
            var client = PlatformRecordService.CreateClient();
            if (!client.IsConfigured) { _syncResult.Text = "The bbtech Inspection Hub is not set up on this USB. Records stay on the USB."; _syncResult.Foreground = Res("WarnBrush"); return; }
            b.IsEnabled = false;
            _syncResult.Text = "Syncing…";
            _syncResult.Foreground = Res("TextMuted");
            try
            {
                var r = await PlatformRecordService.SyncNowAsync();
                if (!r.Reachable) { _syncResult.Text = "The Hub could not be reached. Nothing was lost: records stay on the USB and are sent at the next sync.\n" + string.Join("\n", r.Errors); _syncResult.Foreground = Res("WarnBrush"); }
                else if (r.UsbBlocked) { _syncResult.Text = "The Hub refused this USB: " + string.Join("; ", r.Errors) + "\nRecords stay on the USB. Ask an administrator."; _syncResult.Foreground = Res("FailBrush"); }
                else
                {
                    _syncResult.Text = "Backed up now: " + r.Uploaded + (r.Failed > 0 ? " · failed: " + r.Failed : "") + (r.Deferred > 0 ? " · waiting to retry: " + r.Deferred : "") + " · events reported: " + r.EventsReported +
                                       " · ITMS updates: " + r.ItmsUpdates + (r.Cleanup != null && r.Cleanup.Removed.Count > 0 ? " · local copies cleaned (backed up, past retention): " + r.Cleanup.Removed.Count : "") +
                                       (r.SnapshotsUploaded > 0 || r.SnapshotsPending > 0 ? " · hardware snapshots sent: " + r.SnapshotsUploaded + (r.SnapshotsPending > 0 ? ", waiting: " + r.SnapshotsPending : "") : "") +
                                       (string.IsNullOrEmpty(r.SnapshotMessage) ? "" : "\n" + r.SnapshotMessage) +
                                       (r.TestEventsSent > 0 || (r.TestEventsPending > 0 && !r.TestEventsUnsupported) ? " · test records sent: " + r.TestEventsSent + (r.TestEventsPending > 0 ? ", waiting: " + r.TestEventsPending : "") : "") +
                                       (string.IsNullOrEmpty(r.TestEventMessage) ? "" : "\n" + r.TestEventMessage) +
                                       (r.ConfigApplied != null ? " · new configuration version " + r.ConfigApplied.Version : "") +
                                       (r.Errors.Count > 0 ? "\n" + string.Join("\n", r.Errors) : "");
                    _syncResult.Foreground = Res(r.Success ? "PassBrush" : "WarnBrush");
                }
            }
            catch (Exception ex) { _syncResult.Text = "Sync failed: " + ex.Message + ". Records stay on the USB."; _syncResult.Foreground = Res("FailBrush"); }
            finally { b.IsEnabled = true; RefreshStatus(); RefreshFormat(); }
        }

        // ------------------------------------------------------------------ before formatting

        private UIElement FormatPage()
        {
            var sp = new StackPanel();
            sp.Children.Add(Card(H("Before you format this USB"),
                P("This tool never formats a USB. Use this page first: it shows what would be lost. Only records with a verified backup receipt can be restored afterwards; anything else exists only on this USB."),
                _format,
                B("Sync now, then check again", async (s, e) => { await SyncNow((Button)s); RefreshFormat(); }),
                B("Record that this USB is being formatted", async (s, e) => await ReportFormat())));
            return sp;
        }

        private void RefreshFormat()
        {
            _format.Children.Clear();
            try
            {
                var r = PlatformRecordService.Store.FormatReadiness();
                _format.Children.Add(Rows(
                    ("USB id", r.Registration?.RegistrationId.ToString() ?? "not registered", r.Registration == null ? "WarnBrush" : null),
                    ("Total inspection records", r.TotalRecords.ToString(), null),
                    ("Backed up (can be restored)", r.BackedUp.ToString(), "PassBrush"),
                    ("Not backed up (would be lost)", r.NotBackedUp.ToString(), r.NotBackedUp > 0 ? "FailBrush" : "PassBrush"),
                    ("Hardware snapshots not sent", r.SnapshotsNotSent.ToString(), r.SnapshotsNotSent > 0 ? "WarnBrush" : null),
                    ("Damaged files", r.Damaged.ToString(), r.Damaged > 0 ? "FailBrush" : null),
                    ("Last backup", LocalTime(r.LastBackupAt) ?? "never", null),
                    ("Recovery after formatting", r.RecoveryAvailable ? "available: enroll again with a code and restore from the Hub" : "not available: this USB was never registered", r.RecoveryAvailable ? null : "WarnBrush")));
                if (r.NotBackedUp > 0)
                {
                    _format.Children.Add(P("Do not format yet. These records exist only on this USB:", "FailBrush"));
                    foreach (var line in r.LocalOnly.Take(50)) _format.Children.Add(P("  • " + line, "TextPrimary"));
                    if (r.LocalOnly.Count > 50) _format.Children.Add(P("  … and " + (r.LocalOnly.Count - 50) + " more"));
                }
                else _format.Children.Add(P("Every inspection is backed up. Formatting will not lose inspection history." +
                    (r.SnapshotsNotSent > 0 ? " " + r.SnapshotsNotSent + " hardware snapshot(s) are not sent yet and would be lost; press Sync now first." : ""), r.SnapshotsNotSent > 0 ? "WarnBrush" : "PassBrush"));
            }
            catch (Exception ex) { _format.Children.Add(P("Could not read the records: " + ex.Message, "FailBrush")); }
        }

        private async Task ReportFormat()
        {
            if (!TechnicianGate.Unlock(this)) return;   // formatting is an administrator action
            var r = PlatformRecordService.Store.FormatReadiness();
            if (r.NotBackedUp > 0 &&
                Dialogs.Choice(this, "Records would be lost", "Not everything is backed up",
                    r.NotBackedUp + " record(s) exist only on this USB and cannot be recovered after formatting.", "Cancel", "Record it anyway") != 1) return;
            var client = PlatformRecordService.CreateClient();
            string detail = r.TotalRecords + " records, " + r.BackedUp + " backed up, " + r.NotBackedUp + " not backed up; last backup " + (r.LastBackupAt ?? "never");
            AppLog.Info("Format preparation: " + detail);
            bool sent = false;
            try { sent = client.IsConfigured && await client.ReportUsbEventAsync("FORMAT_PREPARED", detail); } catch (Exception ex) { AppLog.Warn("Format preparation not reported", ex); }
            Dialogs.Info(this, "Recorded", sent ? "The bbtech Inspection Hub has recorded that this USB is being formatted." : "Recorded in the USB log. The Hub could not be told (not reachable or not set up).");
        }

        // ------------------------------------------------------------------ recovery

        private UIElement RecoveryPage()
        {
            var url = new TextBox { Text = string.IsNullOrEmpty(SettingsService.Store.EffectiveBbtechApiUrl) ? SettingsStore.InspectionHubSuggestedUrl : SettingsService.Store.EffectiveBbtechApiUrl, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 4, 0, 8) };
            var code = new TextBox { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8), FontFamily = new FontFamily("Consolas"), FontSize = 16, CharacterCasing = CharacterCasing.Upper, MaxLength = 20 };
            var sp = new StackPanel();
            sp.Children.Add(Card(H("Recover a formatted or new USB"),
                P("1. Copy the BBTech Laptop Tool EXE onto the USB and start it.\n2. Ask an administrator to open this USB's page in the bbtech Inspection Hub and create an enrollment code.\n3. Enter the code here. The USB gets its identity back with a new credential (the old one stops working), then its configuration, test definitions and backed-up inspection history are restored from the Hub.\n\nRecords that were only on the erased USB were not backed up and cannot be restored."),
                new TextBlock { Text = "Enrollment code", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) }, code,
                B("Enroll and restore", async (s, e) => await Recover((Button)s, url.Text.Trim(), code.Text.Trim()), "PrimaryButton"),
                new Expander { Header = "Advanced: Hub address (only for a test Hub)", Content = url, Margin = new Thickness(0, 6, 0, 0) },
                _recoveryResult));
            return sp;
        }

        private async Task Recover(Button b, string url, string code)
        {
            if (code.Length < 12) { _recoveryResult.Text = "Enter the 12-character code from the administrator."; _recoveryResult.Foreground = Res("WarnBrush"); return; }
            if (!TechnicianGate.AllowHubAddress(this, url)) return;
            b.IsEnabled = false;
            _recoveryResult.Foreground = Res("TextMuted");
            try
            {
                _recoveryResult.Text = "Enrolling…";
                string enrolled = await PlatformRecordService.EnrollAsync(url, code);
                _recoveryResult.Text = enrolled + "\nRestoring history…";
                var client = PlatformRecordService.CreateClient();
                var report = await UsbRecovery.RestoreHistoryAsync(client, PlatformRecordService.Store);
                await client.ReportUsbEventAsync("RECOVERED", "enrolled with a code; app " + AppPaths.Version);
                await client.ReportUsbEventAsync("RECORDS_RESTORED", report.Summary);
                var sync = await PlatformRecordService.SyncNowAsync();   // configuration and test definitions
                _recoveryResult.Text = enrolled + "\n" + report.Summary + (report.Problems.Count > 0 ? "\n" + string.Join("\n", report.Problems.Take(10)) : "") +
                                       (sync.ConfigApplied != null ? "\nConfiguration version " + sync.ConfigApplied.Version + " restored." : "\nConfiguration is up to date.");
                _recoveryResult.Foreground = Res(report.Problems.Count == 0 ? "PassBrush" : "WarnBrush");
                AppLog.Info("USB recovery: " + report.Summary);
            }
            catch (SyncRefusedException ex) { _recoveryResult.Text = "The Hub refused: " + ex.Message; _recoveryResult.Foreground = Res("FailBrush"); }
            catch (ArgumentException ex) { _recoveryResult.Text = ex.Message; _recoveryResult.Foreground = Res("FailBrush"); }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException)
            { _recoveryResult.Text = "The Hub could not be reached: " + ex.Message; _recoveryResult.Foreground = Res("FailBrush"); }
            finally { b.IsEnabled = true; RefreshStatus(); RefreshFormat(); }
        }

        // ------------------------------------------------------------------ updates

        private AppUpdater Updater() => new AppUpdater(System.Reflection.Assembly.GetExecutingAssembly().Location, AppPaths.DataDir);

        private UIElement UpdatesPage()
        {
            var install = B("Download, verify and install", async (s, e) => await Install((Button)s), "PrimaryButton");
            var sp = new StackPanel();
            sp.Children.Add(Card(H("Application updates"),
                P("Updates come only from the bbtech Inspection Hub. A download is checked against the size and SHA-256 the Hub published and is refused if it differs. The current version is kept so the update can be undone. Installing needs an administrator."),
                B("Check for an update", async (s, e) => await Check((Button)s)), install,
                B("Undo the last update", (s, e) => RollBack()),
                _updateResult));
            return sp;
        }

        private async Task Check(Button b)
        {
            var client = PlatformRecordService.CreateClient();
            if (!client.IsConfigured) { _updateResult.Text = "The bbtech Inspection Hub is not set up on this USB."; return; }
            b.IsEnabled = false;
            try
            {
                _offer = await client.CheckForUpdateAsync(AppPaths.Version);
                _updateResult.Text = _offer == null ? "This USB runs " + AppPaths.Version + "; no other version is offered."
                    : (_offer.CurrentWithdrawn ? "Version " + AppPaths.Version + " was withdrawn by an administrator. Offered: " : "Offered: ") +
                      _offer.Version + " (" + (_offer.SizeBytes / 1048576.0).ToString("N1") + " MB)" + (string.IsNullOrEmpty(_offer.Notes) ? "" : "\n" + _offer.Notes);
                _updateResult.Foreground = Res(_offer == null ? "TextMuted" : "AccentText");
            }
            catch (Exception ex) { _updateResult.Text = "Could not check: " + ex.Message; _updateResult.Foreground = Res("FailBrush"); }
            finally { b.IsEnabled = true; }
        }

        private async Task Install(Button b)
        {
            if (_offer == null) { _updateResult.Text = "Check for an update first."; return; }
            if (MainWindow.UpdateBlockedReason() is string busy) { _updateResult.Text = busy; _updateResult.Foreground = Res("WarnBrush"); return; }
            if (!TechnicianGate.Unlock(this)) return;
            b.IsEnabled = false;
            var client = PlatformRecordService.CreateClient();
            var updater = Updater();
            try
            {
                _updateResult.Text = "Downloading and verifying " + _offer.Version + "…";
                await client.DownloadUpdateAsync(_offer, updater);
                updater.Install(_offer);
                await client.ReportUsbEventAsync("UPDATE_INSTALLED", AppPaths.Version + " -> " + _offer.Version);
                _updateResult.Text = "Version " + _offer.Version + " is installed and verified. Close and start the app again to use it. The previous version is kept for undo.";
                _updateResult.Foreground = Res("PassBrush");
            }
            catch (UpdateVerificationException ex)
            {
                try { await client.ReportUsbEventAsync("UPDATE_REJECTED", _offer.Version + ": " + ex.Message); } catch { }
                _updateResult.Text = ex.Message; _updateResult.Foreground = Res("FailBrush");
            }
            catch (Exception ex) { _updateResult.Text = "The update was not installed: " + ex.Message; _updateResult.Foreground = Res("FailBrush"); }
            finally { b.IsEnabled = true; }
        }

        private async void RollBack()
        {
            var updater = Updater();
            if (!updater.CanRollBack) { _updateResult.Text = "There is no previous version on this USB."; return; }
            if (MainWindow.UpdateBlockedReason() is string busy) { _updateResult.Text = busy; _updateResult.Foreground = Res("WarnBrush"); return; }
            if (!TechnicianGate.Unlock(this)) return;
            try
            {
                updater.RollBack(AppPaths.Version);
                try { await PlatformRecordService.CreateClient().ReportUsbEventAsync("UPDATE_ROLLED_BACK", "from " + AppPaths.Version); } catch { }
                _updateResult.Text = "The previous version is restored. Close and start the app again.";
                _updateResult.Foreground = Res("PassBrush");
            }
            catch (Exception ex) { _updateResult.Text = "Could not undo: " + ex.Message; _updateResult.Foreground = Res("FailBrush"); }
        }

        // ------------------------------------------------------------------ appearance

        private UIElement AppearancePage()
        {
            var sp = new StackPanel();
            var current = SettingsService.Store.Settings.UiTheme ?? ThemeManager.System;
            var list = new StackPanel();
            foreach (var choice in ThemeManager.Choices)
            {
                var rb = new RadioButton { Content = choice == ThemeManager.System ? "Follow Windows" : choice, IsChecked = choice == current, Margin = new Thickness(0, 4, 0, 4), GroupName = "theme", Foreground = Res("TextPrimary") };
                string c = choice;
                rb.Checked += (s, e) =>
                {
                    try
                    {
                        SettingsService.Store.Settings.UiTheme = c;
                        SettingsService.Store.Save();
                        _pendingTheme = c;
                        _themeNote.Text = "Saved. The theme is applied when you close this window.";
                    }
                    catch (Exception ex) { _themeNote.Text = "Not saved: " + ex.Message; }
                };
                list.Children.Add(rb);
            }
            sp.Children.Add(Card(H("Theme"), list, _themeNote));
            return sp;
        }

        private readonly TextBlock _themeNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

        // ------------------------------------------------------------------ local audit log (protected)

        private readonly StackPanel _audit = new StackPanel();

        private UIElement AuditPage()
        {
            var sp = new StackPanel();
            sp.Children.Add(Card(H("Local audit log"),
                P("What was done on this USB (activation, technician operations, deletions, recovery), with a tamper-evident chain. Administration itself happens in the bbtech Inspection Hub, whose audit log is the complete one. Viewing this log needs a technician code."),
                B("Show the log", (s, e) => ShowAudit()), _audit));
            return sp;
        }

        private void ShowAudit()
        {
            if (!TechnicianGate.Unlock(this)) return;
            _audit.Children.Clear();
            try
            {
                var store = new BBTech.Core.Audit.AuditStore(AppPaths.AuditLogPath);
                var chain = store.VerifyChain();
                _audit.Children.Add(P(chain.Total + " entries · " + (chain.Intact ? "chain intact" : "CHAIN DAMAGED: " + (chain.TamperedIds.Count + chain.BrokenLinkIds.Count) + " entries do not verify"),
                                      chain.Intact ? "PassBrush" : "FailBrush"));
                foreach (var a in store.GetRecords(TechnicianGate.Principal).Take(300))
                    _audit.Children.Add(P(a.Timestamp.ToLocalTime().ToString("dd MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "  " + a.Action + "  " + (a.ActorName ?? "") + "  " + (a.Target ?? "") +
                                          (string.IsNullOrEmpty(a.Details) ? "" : " — " + a.Details), "TextPrimary"));
            }
            catch (Exception ex) { _audit.Children.Add(P("The audit log could not be read: " + ex.Message, "FailBrush")); }
        }
    
        /// <summary>A stored UTC time shown in this computer's local time; null stays null.</summary>
        private static string LocalTime(string utc) =>
            utc != null && DateTime.TryParse(utc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
                ? DisplayFormat.DateTime(t.ToLocalTime()) : utc;
    }
}
