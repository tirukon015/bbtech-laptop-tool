using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Audit;
using BBTech.Core.Settings;
using BBTech.Core.Software;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// The local admin PIN. Stored only as a salted PBKDF2 hash in the USB's encrypted settings. Wrong PINs lock it
    /// for longer each time (1 min, 5 min, 30 min, then 2 h) and the lockout survives a restart. A first PIN can be
    /// created only during activation; a forgotten PIN is replaced with a one-time reset code an administrator
    /// creates in the bbtech Inspection Hub. PIN events are reported to the Hub. This protects the app's admin
    /// functions on this USB; it does not protect against someone with full control of Windows.
    /// </summary>
    public static class AdminGate
    {
        /// <summary>
        /// The identity used for admin actions authorised by the PIN (for example viewing the audit log
        /// inside Settings). Only available after a successful <see cref="Unlock"/>.
        /// </summary>
        public static OperatorRecord PinPrincipal { get; private set; }

        private static void Audit(string action, string details)
        {
            try { new AuditStore(AppPaths.AuditLogPath).Log(SettingsService.Store.CurrentOperator, action, "AdminPIN", null, null, details); }
            catch (Exception ex) { AppLog.Warn("Admin PIN audit failed: " + ex.Message); }
        }

        /// <summary>Tells the Hub (in the background; best effort when offline).</summary>
        private static void Report(string type, string detail)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                try { var c = PlatformRecordService.CreateClient(); if (c.IsConfigured) await c.ReportUsbEventAsync(type, detail); }
                catch (Exception ex) { AppLog.Warn("PIN event not reported to the Hub: " + ex.Message); }
            });
        }

        public static bool Unlock(Window owner)
        {
            PinPrincipal = null;
            bool ok = UnlockCore(owner);
            if (ok)
            {
                var cur = SettingsService.Store.CurrentOperator;
                PinPrincipal = new OperatorRecord
                {
                    OperatorId = "admin-pin",
                    Name = "Admin (PIN" + (cur != null ? ", " + cur.Name : "") + ")",
                    Role = "Admin",
                    Active = true,
                    Permissions = new System.Collections.Generic.List<string> { BBTech.Core.Security.AppPermissions.All },
                };
            }
            return ok;
        }

        /// <summary>Asks for a new PIN twice and sets it, when the settings allow a PIN to be set now.</summary>
        private static bool SetNewPin(Window owner, string title)
        {
            var store = SettingsService.Store;
            string p1 = Dialogs.Pin(owner, title, "Create the BBTech admin PIN for this USB (4–12 digits)");
            if (p1 == null) return false;
            if (!Core.Security.PinHasher.IsValidPin(p1)) { Dialogs.Info(owner, "Admin PIN", "The PIN must be 4 to 12 digits."); return false; }
            string p2 = Dialogs.Pin(owner, title, "Enter the same PIN again");
            if (p2 != p1) { Dialogs.Info(owner, "Admin PIN", "The PINs did not match."); return false; }
            try { store.SetPinWithAuthorization(p1, DateTime.UtcNow); }
            catch (InvalidOperationException ex) { Dialogs.Info(owner, "Admin PIN", ex.Message); return false; }
            AppLog.Info("Admin PIN set");
            Audit(AuditActions.ConfigChanged, "Admin PIN set");
            Report("ADMIN_PIN_SET", "");
            return true;
        }

        /// <summary>Right after activation: the administrator who activated the USB creates its admin PIN.</summary>
        public static void CreateInitialPin(Window owner)
        {
            if (SettingsService.Store.HasPin || !SettingsService.Store.PinSetAllowed(DateTime.UtcNow)) return;
            while (!SetNewPin(owner, "Create admin PIN"))
                if (Dialogs.Choice(owner, "Admin PIN", "Create the admin PIN now?",
                        "Settings, USB management, formatting and recovery need it. If you skip it, an administrator can allow it later with a PIN reset code from the bbtech Inspection Hub.",
                        "Create PIN", "Skip") != 0) return;
        }

        /// <summary>Forgotten PIN: a one-time reset code from the Hub (checked online, for this USB only), then a new PIN.</summary>
        public static bool ResetWithCode(Window owner)
        {
            var client = PlatformRecordService.CreateClient();
            if (!client.IsConfigured) { Dialogs.Info(owner, "Admin PIN", "This USB is not activated, so the bbtech Inspection Hub cannot confirm a reset."); return false; }
            string code = Dialogs.TextInput(owner, "Reset admin PIN", "PIN reset code from the bbtech Inspection Hub (USB devices → this USB → Create PIN reset code)");
            if (string.IsNullOrWhiteSpace(code)) return false;
            bool allowed;
            try { allowed = System.Threading.Tasks.Task.Run(() => client.RedeemPinResetAsync(code.Trim())).GetAwaiter().GetResult(); }
            catch (Exception ex) { Dialogs.Info(owner, "Admin PIN", "The bbtech Inspection Hub could not check the code: " + ex.Message); return false; }
            if (!allowed) { Dialogs.Info(owner, "Admin PIN", "This code is not valid for this USB, was already used or has expired."); Report("ADMIN_PIN_FAILED", "reset code refused"); return false; }
            SettingsService.Store.AllowPinSet(DateTime.UtcNow, TimeSpan.FromMinutes(10));
            if (!SetNewPin(owner, "New admin PIN")) return false;
            Audit(AuditActions.ConfigChanged, "Admin PIN reset with a Hub code");
            Report("ADMIN_PIN_RESET", "");
            return true;
        }

        private static bool UnlockCore(Window owner)
        {
            var store = SettingsService.Store;
            if (store.LoadFailed)
            {
                Dialogs.Info(owner, "Settings", "The BBTech settings file on this USB is damaged or was modified, so it cannot be used. Copy the \"BBTech Data\\config\" folder from another BBTech USB.");
                return false;
            }
            if (!store.HasPin)
            {
                if (store.PinSetAllowed(DateTime.UtcNow)) return SetNewPin(owner, "Create admin PIN");
                if (Dialogs.Choice(owner, "Admin PIN", "No admin PIN on this USB",
                        "A PIN can be created during activation, or with a PIN reset code an administrator creates in the bbtech Inspection Hub.",
                        "Use a reset code", "Close") == 0)
                    return ResetWithCode(owner);
                return false;
            }
            var until = store.PinLockedUntilUtc;
            if (until.HasValue && DateTime.UtcNow < until.Value)
            {
                if (Dialogs.Choice(owner, "Admin PIN", "Locked", "Too many wrong attempts. Try again after " + until.Value.ToLocalTime().ToString("HH:mm") +
                        ", or use a PIN reset code from the bbtech Inspection Hub.", "Close", "Use a reset code") == 1)
                    return ResetWithCode(owner);
                return false;
            }
            string error = null;
            while (true)
            {
                string pin = Dialogs.Pin(owner, "Admin PIN", "Enter the BBTech admin PIN", error);
                if (pin == null)
                {
                    if (error != null && Dialogs.Choice(owner, "Admin PIN", "Forgot the PIN?", "An administrator can create a PIN reset code for this USB in the bbtech Inspection Hub.",
                            "Close", "Use a reset code") == 1)
                        return ResetWithCode(owner);
                    return false;
                }
                if (store.VerifyPin(pin))
                {
                    store.RecordPinSuccess();
                    Audit(AuditActions.AdminUnlocked, null);
                    return true;
                }
                var lockFor = store.RecordPinFailure(DateTime.UtcNow);
                AppLog.Warn("Wrong admin PIN entered");
                Audit(AuditActions.AdminUnlockFailed, "Wrong PIN");
                Report("ADMIN_PIN_FAILED", "");
                if (lockFor > TimeSpan.Zero)
                {
                    Report("ADMIN_PIN_LOCKED", "locked for " + lockFor.TotalMinutes + " minute(s)");
                    Dialogs.Info(owner, "Admin PIN", "Too many wrong attempts. Admin functions are locked for " + (lockFor.TotalMinutes >= 60 ? lockFor.TotalHours + " hour(s)." : lockFor.TotalMinutes + " minute(s)."));
                    return false;
                }
                error = "Wrong PIN. Try again.";
            }
        }
    }

    /// <summary>Admin settings (PIN protected): QC operators, managed BBTech Wi-Fi networks, admin PIN, audit logs.</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly StackPanel _operators = new StackPanel();
        private readonly StackPanel _networks = new StackPanel();
        private readonly StackPanel _auditLogList = new StackPanel();
        private SettingsStore S => SettingsService.Store;

        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static Style St(string k) => (Style)Application.Current.FindResource(k);

        /// <summary>The only way to open Settings: the admin PIN is required every time.</summary>
        public static void ShowAuthorized(Window owner)
        {
            if (!AdminGate.Unlock(owner)) return;
            new SettingsWindow { Owner = owner }.ShowDialog();
        }

        private SettingsWindow()
        {
            Title = "Settings - BBTech Laptop Tool";
            FontFamily = new FontFamily("Segoe UI");
            Background = Res("AppBackground");
            Foreground = Res("TextPrimary");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            MinWidth = 600; MinHeight = 420;
            MainWindow.FitToScreen(this, 860, 660);

            var tabs = new TabControl { Margin = new Thickness(16), FontSize = 14 };

            var profileActions = new StackPanel { Orientation = Orientation.Horizontal };
            profileActions.Children.Add(Btn("Sync now", () => { PlatformRecordService.TriggerSyncInBackground(); Dialogs.Info(this, "Employees", "A sync was started. The list updates when it completes."); }, "BaseButton"));
            profileActions.Children.Add(Btn("Change department (end session)", ResetSession, "BaseButton"));

            tabs.Items.Add(new TabItem { Header = "Departments & employees", Content = Page(
                "Departments and employees are registered only by an administrator in the bbtech Inspection Hub (Departments and Employees pages) and reach this USB automatically. " +
                "Nothing can be added or changed here. Employees choose their name only at Finish Inspection.",
                profileActions, _operators) });
            tabs.Items.Add(new TabItem { Header = "Audit Logs", Content = AuditLogPage() });
            tabs.Items.Add(new TabItem { Header = "BBTech Wi-Fi", Content = Page(
                "Networks installed on laptops by \"Provision BBTech Wi-Fi\" (automatic connection). Passwords are kept only in the encrypted settings on this USB and are never displayed. Removing a network here does not remove it from laptops.",
                Btn("Add network", AddNetwork, "PrimaryButton"), _networks) });
            tabs.Items.Add(new TabItem { Header = "Security", Content = Page(
                "The admin PIN protects these settings. It is stored only as a salted, slow hash in the encrypted settings file.\n\n" +
                "Settings file: " + SettingsService.FilePath + "\nCopy the whole \"BBTech Data\\config\" folder to other BBTech USBs to share operators and networks.\n\n" +
                "QC history of this laptop: stored encrypted on this laptop (" + QcStoreService.Folder + ").",
                Btn("Change admin PIN", ChangePin, "BaseButton"), new Border()) });
            tabs.Items.Add(new TabItem { Header = "ITMS", Content = ItmsPage() });
            tabs.Items.Add(new TabItem { Header = "bbtech Inspection Hub", Content = ServerPage() });
            Content = tabs;
            Refresh();
        }

        private UIElement AuditLogPage()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                Text = "Centralized, append-only security audit trail. Sensitive actions (user creation, permission changes, test/QC submissions, synchronization) are logged with cryptographic verification.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("TextMuted"),
                Margin = new Thickness(0, 0, 0, 12)
            });

            var btn = Btn("Refresh Audit Trail", RefreshAuditLogs, "BaseButton");
            btn.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(btn);
            sp.Children.Add(_auditLogList);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        private void RefreshAuditLogs()
        {
            _auditLogList.Children.Clear();
            try
            {
                var audit = new AuditStore(AppPaths.AuditLogPath);
                var records = audit.GetRecords(AdminGate.PinPrincipal);
                if (records.Count == 0)
                {
                    _auditLogList.Children.Add(new TextBlock { Text = "No audit log entries recorded yet.", Foreground = Res("TextMuted") });
                    return;
                }

                foreach (var r in records.Take(50))
                {
                    string summary = string.Format("{0:yyyy-MM-dd HH:mm}  ·  {1}  ·  {2}  ·  Target: {3} {4}",
                        r.Timestamp.ToLocalTime(), r.Action, r.ActorName, r.Target,
                        !string.IsNullOrEmpty(r.NewValue) ? "-> " + r.NewValue : "");
                    var row = Row(summary, false);
                    _auditLogList.Children.Add(row.Item1);
                }
            }
            catch (Exception ex)
            {
                _auditLogList.Children.Add(new TextBlock { Text = "Could not load audit log: " + ex.Message, Foreground = Res("FailBrush") });
            }
        }

        private static UIElement Page(string help, UIElement action, UIElement list)
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextMuted"), Margin = new Thickness(0, 0, 0, 12) });
            sp.Children.Add(action);
            sp.Children.Add(new Border { Height = 10 });
            sp.Children.Add(list);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        private static Button Btn(string text, Action click, string style)
        {
            var b = new Button { Content = text, Style = St(style), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (s, e) => click();
            return b;
        }

        private void Refresh()
        {
            _operators.Children.Clear();
            var dir = PlatformRecordService.Staff;
            _operators.Children.Add(new TextBlock { Text = PlatformRecordService.HasHubDirectory ? "From the bbtech Inspection Hub" + (string.IsNullOrEmpty(dir.PublishedAt) ? "" : " (changed " + dir.PublishedAt + ")") : "Not received from the bbtech Inspection Hub yet.",
                Foreground = Res("TextMuted"), Margin = new Thickness(0, 0, 0, 8) });
            foreach (var d in dir.Departments)
                _operators.Children.Add(Row("Department: " + d.Name + "  ·  " + DepartmentWorkflowLabel(d.Workflow), false).Item1);
            foreach (var e in dir.Employees.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                _operators.Children.Add(Row(e.Name + "  ·  " + e.EmployeeId + "  (" + (e.Departments.Count == 0 ? "no department" : dir.RegisteredDepartmentsText(e)) + ")", false).Item1);

            _networks.Children.Clear();
            foreach (var n in S.WifiNetworks)
            {
                string sec = n.Security == WifiSecurity.Open ? "Open" : n.Security == WifiSecurity.Wpa3Personal ? "WPA3" : "WPA2";
                var row = Row(n.Ssid + "  ·  " + sec + (n.Hidden ? "  ·  hidden" : "") + "  ·  password ••••••••", false);
                var id = n.NetworkId;
                row.Item2.Children.Add(Btn("Edit", () => EditNetwork(id), "BaseButton"));
                row.Item2.Children.Add(Btn("Remove", () => RemoveNetwork(id), "BaseButton"));
                _networks.Children.Add(row.Item1);
            }
            if (!S.WifiNetworks.Any()) _networks.Children.Add(new TextBlock { Text = "No BBTech networks yet.", Foreground = Res("TextMuted") });
        }

        private static Tuple<Border, StackPanel> Row(string text, bool muted)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(buttons);
            dock.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 14, Foreground = Res(muted ? "TextMuted" : "TextPrimary"), TextTrimming = TextTrimming.CharacterEllipsis });
            var card = new Border { Style = St("Card"), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6), Child = dock };
            return Tuple.Create(card, buttons);
        }

        private void Try(Action a)
        {
            try { a(); Refresh(); }
            catch (ArgumentException ex) { Dialogs.Info(this, "Settings", ex.Message); }
            catch (Exception ex)
            {
                AppLog.Error("Settings change failed", ex);
                Dialogs.Info(this, "Settings", "The change could not be saved. Check that the USB drive is not write-protected or full.");
            }
        }

        private static string DepartmentWorkflowLabel(string workflow) => BBTech.Core.Records.DepartmentWorkflow.ViewName(workflow) + " workflow";

        private void ResetSession()
        {
            if (Dialogs.Choice(this, "Reset Active Session", "Reset active workstation session?",
                "This ends the department session on this computer. The app then asks to choose the department again.",
                "Reset Session", "Cancel") == 0)
            {
                Try(() =>
                {
                    S.ResetSession();
                    AppLog.Info("Workstation session reset");
                    Dialogs.Info(this, "Session Reset", "The active workstation session has been cleared.");
                });
            }
        }

        private void AddNetwork()
        {
            var r = Dialogs.Network(this, "Add BBTech network", null);
            if (r == null) return;
            WifiNetwork saved = null;
            Try(() => { saved = S.AddOrUpdateWifi(null, r.Ssid, r.Security, r.Password, r.Hidden); AppLog.Info("Managed Wi-Fi network added"); });
            if (saved != null) ProvisionHere(saved);
        }

        private void EditNetwork(string id)
        {
            var n = S.WifiNetworks.First(x => x.NetworkId == id);
            var r = Dialogs.Network(this, "Edit BBTech network", n);
            if (r == null) return;
            WifiNetwork saved = null;
            Try(() => { saved = S.AddOrUpdateWifi(id, r.Ssid, r.Security, r.Password, r.Hidden); AppLog.Info("Managed Wi-Fi network updated"); });
            if (saved != null) ProvisionHere(saved);
        }

        /// <summary>
        /// Installs the saved network on THIS laptop as a native Windows profile with "Connect automatically"
        /// and shows the result verified from Windows. Other laptops get it via Home → Wi-Fi → Provision.
        /// </summary>
        private async void ProvisionHere(WifiNetwork net)
        {
            Cursor = System.Windows.Input.Cursors.Wait;
            try
            {
                await WifiView.EnsureStoreAsync();
                var res = await System.Threading.Tasks.Task.Run(() => WifiView.NewProvisioner().ProvisionAll(new[] { net }).Single());
                AppLog.Info("Wi-Fi provisioning after save: " + res.Outcome + (res.AutoConnectVerified ? " (auto-connect verified)" : ""));
                Dialogs.Info(this, "BBTech Wi-Fi",
                    (res.Outcome == Core.Wifi.ProvisionOutcome.Failed ? "Saved, but not installed on this laptop:\n" : "Saved and installed on this laptop.\n") +
                    net.Ssid + ": " + res.Message +
                    "\n\nOther laptops: Home → Wi-Fi → Provision BBTech Wi-Fi (once per laptop; afterwards Windows reconnects automatically).");
            }
            catch (Exception ex)
            {
                AppLog.Error("Provisioning after save failed", ex);
                Dialogs.Info(this, "BBTech Wi-Fi", "The network was saved, but could not be installed on this laptop right now. Use Home → Wi-Fi → Provision.");
            }
            finally { Cursor = null; }
        }

        private void RemoveNetwork(string id)
        {
            var n = S.WifiNetworks.First(x => x.NetworkId == id);
            if (Dialogs.Choice(this, "Remove network", "Remove " + n.Ssid + "?",
                    "It will no longer be installed on new laptops. Laptops that already have it keep their Windows Wi-Fi profile.",
                    "Remove", "Cancel") == 0)
                Try(() => { S.RemoveWifi(id); AppLog.Info("Managed Wi-Fi network removed"); });
        }

        private void ChangePin()
        {
            string p1 = Dialogs.Pin(this, "Change admin PIN", "New admin PIN (4–12 digits)");
            if (p1 == null) return;
            string p2 = Dialogs.Pin(this, "Change admin PIN", "Enter the new PIN again");
            if (p1 != p2) { Dialogs.Info(this, "Admin PIN", "The PINs did not match."); return; }
            Try(() =>
            {
                S.SetPin(p1);   // allowed: Settings opens only after the current PIN was entered
                AppLog.Info("Admin PIN changed");
                System.Threading.Tasks.Task.Run(async () => { try { var c = PlatformRecordService.CreateClient(); if (c.IsConfigured) await c.ReportUsbEventAsync("ADMIN_PIN_CHANGED", ""); } catch { } });
                Dialogs.Info(this, "Admin PIN", "The admin PIN was changed.");
            });
        }

        /// <summary>ITMS is reached only through the BBTech server; nothing about ITMS is configured on a USB.</summary>
        private UIElement ItmsPage()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                Text = "Inspections are sent to ITMS by the bbtech Inspection Hub, never directly from this laptop. " +
                       "No ITMS address or key is stored on this USB. \"Send to ITMS\" asks the server to send a saved inspection; " +
                       "each inspection shows whether ITMS has confirmed it.\n\n" +
                       "The ITMS connection is configured by an administrator on the bbtech Inspection Hub.",
                TextWrapping = TextWrapping.Wrap, Foreground = Res("TextMuted"),
            });
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        /// <summary>Central BBTech server: address, workstation key, configuration source and USB queue status.</summary>
        private UIElement ServerPage()
        {
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock
            {
                Text = "The bbtech Inspection Hub stores results centrally, provides operators, approved software and test requirements, " +
                       "and confirms each uploaded record so the USB copy can be removed. The key is this workstation's own API key " +
                       "(issued on the server). Without a server the tool works offline and keeps everything on the USB.",
                TextWrapping = TextWrapping.Wrap, Foreground = Res("TextMuted"), Margin = new Thickness(0, 0, 0, 16),
            });
            string savedUrl = S.Settings.BbtechApiBaseUrl ?? "";
            var urlBox = new TextBox { Text = savedUrl.Length > 0 ? savedUrl : SettingsStore.InspectionHubSuggestedUrl, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(6, 4, 6, 4), FontSize = 13 };
            var keyBox = new PasswordBox { Password = S.Settings.BbtechApiKey ?? "", Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(6, 4, 6, 4), FontSize = 13 };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };

            void Refresh()
            {
                var queue = new BBTech.Core.Sync.UsbSyncQueue(AppPaths.SyncQueuePath);
                var all = queue.GetAllItems();
                int failed = all.Count(i => i.State == BBTech.Core.Sync.SyncState.Failed);
                string lastError = all.Where(i => !string.IsNullOrEmpty(i.LastError)).Select(i => i.LastError).LastOrDefault();
                status.Text = "Server: " + (string.IsNullOrEmpty(S.EffectiveBbtechApiUrl) ? "not configured" : S.EffectiveBbtechApiUrl) +
                              "\nConfiguration in use: " + MasterDataService.SourceDescription +
                              "\nRecords waiting on this USB: " + all.Count + (failed > 0 ? " (" + failed + " failed: " + lastError + ")" : "") +
                              (queue.GetTamperedItems().Count > 0 ? "\nWARNING: " + queue.GetTamperedItems().Count + " record(s) were modified on the USB and will not be uploaded." : "");
            }

            // ---- enroll this USB with a one-time code (the administrator creates it on the server)
            var reg = PlatformRecordService.Registration;
            var enrollInfo = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                Text = reg == null ? "This USB is not enrolled. Ask an administrator for a one-time code, enter the server address above, then the code here."
                                   : "This USB is " + reg.RegistrationId + ", credential generation " + reg.Generation + (string.IsNullOrEmpty(reg.Label) ? "" : " (" + reg.Label + ")") + ". " +
                                     "Enrolling again with a new code replaces its key.",
            };
            var codeBox = new TextBox { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6, 4, 6, 4), FontSize = 15, MaxLength = 20, CharacterCasing = CharacterCasing.Upper };
            var enrollBtn = Btn("Enroll this USB", async () =>
            {
                try
                {
                    string msg = await PlatformRecordService.EnrollAsync(urlBox.Text, codeBox.Text);
                    codeBox.Text = "";
                    keyBox.Password = S.Settings.BbtechApiKey ?? "";
                    Audit(AuditActions.ConfigChanged, "USB enrolled with a one-time code");
                    Refresh();
                    Dialogs.Info(this, "USB enrolled", msg);
                }
                catch (BBTech.Core.Records.SyncRefusedException ex) { Dialogs.Info(this, "USB not enrolled", ex.Message); }
                catch (ArgumentException ex) { Dialogs.Info(this, "USB not enrolled", ex.Message); }
                catch (System.Net.Http.HttpRequestException) { Dialogs.Info(this, "USB not enrolled", "The bbtech Inspection Hub could not be reached. Check the address and the network."); }
                catch (System.Threading.Tasks.TaskCanceledException) { Dialogs.Info(this, "USB not enrolled", "The bbtech Inspection Hub did not answer in time."); }
            }, "PrimaryButton");

            var buttons = new WrapPanel();
            buttons.Children.Add(Btn("Save", () =>
            {
                try { S.SetBbtechApiConfig(urlBox.Text, keyBox.Password); Audit(AuditActions.ConfigChanged, "bbtech Inspection Hub address changed"); Refresh(); }
                catch (ArgumentException ex) { Dialogs.Info(this, "bbtech Inspection Hub", ex.Message); }
            }, "PrimaryButton"));
            buttons.Children.Add(Btn("Test connection", async () =>
            {
                bool ok = await UsbSyncService.CreateClient().CheckConnectivityAsync();
                Dialogs.Info(this, "bbtech Inspection Hub", ok ? "Connected." : "Server unavailable. Check the address and the network.");
            }, "BaseButton"));
            buttons.Children.Add(Btn("Refresh configuration", async () =>
            {
                Dialogs.Info(this, "bbtech Inspection Hub", await MasterDataService.RefreshAsync(AdminGate.PinPrincipal));
                Refresh();
            }, "BaseButton"));
            buttons.Children.Add(Btn("Sync now", async () =>
            {
                var outcome = await UsbSyncService.RunNowAsync(AdminGate.PinPrincipal);
                Dialogs.Info(this, "Synchronization", outcome.Message);
                Refresh();
            }, "BaseButton"));

            sp.Children.Add(new TextBlock { Text = SettingsStore.InspectionHubName + " address (https://...)" + (savedUrl.Length > 0 ? "" : ": suggested, not saved yet"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(urlBox);
            sp.Children.Add(new TextBlock { Text = "Workstation API key", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(keyBox);
            sp.Children.Add(status);
            sp.Children.Add(buttons);
            sp.Children.Add(new TextBlock { Text = "Enroll this USB", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 24, 0, 4) });
            sp.Children.Add(enrollInfo);
            sp.Children.Add(new TextBlock { Text = "One-time code (for example 7KQ2-M9XD-4TRB)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(codeBox);
            sp.Children.Add(enrollBtn);
            Refresh();
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        private static void Audit(string action, string details)
        {
            try { new AuditStore(AppPaths.AuditLogPath).Log(AdminGate.PinPrincipal, action, "Settings", null, null, details); }
            catch (Exception ex) { AppLog.Warn("Settings audit failed: " + ex.Message); }
        }
    }
}
