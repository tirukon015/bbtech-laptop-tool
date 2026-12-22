using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Records;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Components;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI
{
    /// <summary>
    /// Shell window: sidebar, header with one status line, the laptop's specification and one work screen
    /// (screens are created only when opened).
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>The screens behind the open one, newest last: Back opens the last of them again.</summary>
        private readonly List<Action> _back = new List<Action>();
        private Action _reopenCurrent;
        private bool _goingBack;
        private readonly OverviewPanel _specs;
        private DetectView _detect;
        private ChecklistView _checklist;
        private string _current = "";
        private string _reopen;

        /// <param name="previous">The window this one replaces after a theme change: its open screen and unsaved checklist answers are kept.</param>
        public MainWindow(MainWindow previous = null)
        {
            InitializeComponent();
            FitToScreen(this, 1240, 820);
            if (previous != null)
            {
                Left = previous.Left; Top = previous.Top; Width = previous.Width; Height = previous.Height;
                WindowStartupLocation = WindowStartupLocation.Manual;
                WindowState = previous.WindowState;
                _reopen = previous._current;
            }

            // Things that are not a step of the work live in one small menu.
            AddMore("\uE701", "Wi-Fi", ShowWifi);
            AddMore("\uE895", "USB & Sync", () => UsbSyncWindow.ShowFor(this));
            AddMore("\uE793", ThemeManager.IsDarkActive ? "Light theme" : "Dark theme", ToggleTheme);
            AddMore("\uE946", "About", () => new AboutWindow { Owner = this }.ShowDialog());
            PreviewKeyDown += (s, e) =>
            {
                bool altLeft = e.SystemKey == System.Windows.Input.Key.Left && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0;
                if ((altLeft || e.Key == System.Windows.Input.Key.BrowserBack) && BackButton.Visibility == Visibility.Visible) { e.Handled = true; GoBack(); }
            };

            _specs = new OverviewPanel(ReloadCurrentAsync);
            SpecsHost.Content = _specs;
            RunAdminButton.Visibility = ElevationHelper.IsAdministrator ? Visibility.Collapsed : Visibility.Visible;
            SizeChanged += (s, e) => { if (e.HeightChanged) _specs.MaxSpecsHeight = ActualHeight * 0.36; };

            // Employees are registered only in the bbtech Inspection Hub; a session is a department, never a person.
            // A person's session from an older version is not carried over.
            var store = SettingsService.Store;
            if (!store.InDepartmentSession) store.ResetSession();
            if (previous != null) _checklist = previous._checklist == null ? null : new ChecklistView(this, previous._checklist);

            UpdateUserDeptChip();
            PlatformRecordService.StatusChanged += OnStatus;
            PlatformRecordService.DirectoryChanged += OnDirectory;
            RemoteScanService.NoticeChanged += OnScanNotice;
            // Static events would keep a window closed by a theme change alive.
            Closed += (s, e) =>
            {
                PlatformRecordService.StatusChanged -= OnStatus;
                PlatformRecordService.DirectoryChanged -= OnDirectory;
                RemoteScanService.NoticeChanged -= OnScanNotice;
            };
            RenderStatus(PlatformRecordService.Status);
            ShowScanNotice();

            // Activation, this computer and this USB are checked first (in the background); then the department.
            Host.Content = new TextBlock { Text = "Checking activation…", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextMuted") };
            Loaded += async (s, e) => await StartAsync();
        }

        private void OnStatus(PlatformStatus st) => Dispatcher.BeginInvoke(new Action(() => RenderStatus(st)));
        private void OnScanNotice() => Dispatcher.BeginInvoke(new Action(ShowScanNotice));
        // New departments appear, and disabled ones disappear, on the start screen as soon as a sync brings them.
        private void OnDirectory() => Dispatcher.BeginInvoke(new Action(() => { if (Host.Content is StartView sv && IsLoaded) ShowStart(sv.Page); }));

        private void ShowScanNotice()
        {
            ScanNoticeText.Text = RemoteScanService.Notice;
            ScanNotice.Visibility = string.IsNullOrEmpty(RemoteScanService.Notice) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ScanNoticeClose_Click(object sender, RoutedEventArgs e)
        {
            // The text also goes away while a scan is waiting or running; its result is announced again.
            RemoteScanService.DismissNotice();
            ScanNotice.Visibility = Visibility.Collapsed;
        }

        /// <summary>After "Rescan": the open screen reads its records for the laptop again.</summary>
        private Task ReloadCurrentAsync() => Host.Content is IReloadable view ? view.ReloadAsync() : Task.CompletedTask;

        // ------------------------------------------------------------------ top bar

        private void AddMore(string glyph, string text, Action open)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14, Width = 26, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextMuted") });
            sp.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = sp, Style = (Style)FindResource("BaseButton"), BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 36, Padding = new Thickness(10, 6, 16, 6) };
            AutomationProperties.SetName(b, text);
            b.Click += (s, e) => { MorePopup.IsOpen = false; open(); };
            MoreItems.Children.Add(b);
        }

        private void More_Click(object sender, RoutedEventArgs e) => MorePopup.IsOpen = !MorePopup.IsOpen;
        private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

        /// <summary>Back: the screen that was open before this one. Test results are already saved; checklist answers are not, so that is asked.</summary>
        public void GoBack()
        {
            if (Host.Content is ActivationView) return;
            if (_current == "checklist" && _checklist?.HasAnswers == true &&
                Dialogs.Choice(this, "Leave the checklist", "Leave without finishing?", "The answers in this checklist are not saved yet and will be lost.", "Stay", "Leave without saving") != 1) return;
            if (_back.Count == 0) { ShowDepartmentSelect(); return; }
            var previous = _back[_back.Count - 1];
            _back.RemoveAt(_back.Count - 1);
            _goingBack = true;
            try { previous(); } finally { _goingBack = false; }
        }

        private bool InWork => !(Host.Content is StartView || Host.Content is ActivationView) && Host.Content is UserControl;

        private void ToggleTheme()
        {
            string choice = ThemeManager.IsDarkActive ? ThemeManager.Light : ThemeManager.Dark;
            SettingsService.Store.Settings.UiTheme = choice;
            try { SettingsService.Store.Save(); } catch (Exception ex) { Logging.AppLog.Warn("Theme choice not remembered: " + ex.Message); }
            ThemeManager.SwitchLive(choice);
        }

        /// <summary>Puts a screen into the window and updates everything around it.</summary>
        /// <param name="reopen">Opens this same screen again; Back uses it after a later screen was opened from here.</param>
        private void Open(string key, string title, UserControl view, Action reopen = null)
        {
            bool home = view is StartView sv && sv.Page == Views.StartPage.Home;
            if (home || view is ActivationView) _back.Clear();
            else if (!_goingBack && _reopenCurrent != null && key + "|" + title != _current + "|" + SectionTitle.Text) _back.Add(_reopenCurrent);
            _reopenCurrent = view is ActivationView ? null : reopen;
            // The names chosen in Final Testing are not carried to another screen.
            if (key != "final") FinalTestingService.EndSession();
            _current = key;
            Host.Content = view;
            SectionTitle.Text = home ? "BBTech Laptop Tool" : title;
            BackButton.Visibility = home || view is ActivationView ? Visibility.Collapsed : Visibility.Visible;
            UpdateUserDeptChip();
            UpdateSidebar();
        }

        /// <summary>For the screen check only: shows a screen in the window exactly as the program would, without the activation check.</summary>
        public void Preview(string key, string title, UserControl view) => Open(key, title, view, () => { });

        private async Task StartAsync()
        {
            ActivationDecision d;
            try { d = await Task.Run(() => PlatformRecordService.CheckActivationAsync()); }
            catch (Exception ex)
            {
                Logging.AppLog.Error("Activation check failed", ex);
                d = new ActivationDecision { State = ActivationState.NeedsConnection, Message = "The activation could not be checked: " + ex.Message };
            }
            if (!d.MayWork) { ShowActivation(d); return; }
            string reopen = _reopen;
            _reopen = null;
            if (!SettingsService.Store.InDepartmentSession) ShowDepartmentSelect();
            else if (reopen == "qc") ShowQcDashboard();
            else if (reopen == "software") ShowSoftwareDashboard();
            else if (reopen == "detect") ShowDetect();
            else if (reopen == "wifi") ShowWifi();
            else OpenSessionWork();
        }

        /// <summary>True when the app may be used now; otherwise shows why (activation, approval, revocation...).</summary>
        private bool EnsureActivated()
        {
            var a = PlatformRecordService.Activation;
            if (a == null || a.MayWork) return true;
            ShowActivation(a);
            return false;
        }

        public void ShowActivation(ActivationDecision d)
        {
            SettingsService.Store.ResetSession();
            TesterSession.Clear();
            _checklist = null;
            Open("activation", "Activation", new ActivationView(this, d));
        }

        /// <summary>Home: the two modules, DETECT and TEST. Also shown after every finished inspection.</summary>
        public void ShowDepartmentSelect() => ShowStart(Views.StartPage.Home);

        /// <summary>Home, or one of the choices under TEST. Any open session ends here; saved results stay saved.</summary>
        public void ShowStart(Views.StartPage page)
        {
            if (!EnsureActivated()) return;
            SettingsService.Store.ResetSession();
            TesterSession.Clear();   // the tester named with Add Tester belongs to the session that ends here
            _checklist = null;
            string title = page == Views.StartPage.Home ? "Home" : page == Views.StartPage.General ? "General Testing"
                : page == Views.StartPage.Departments ? "Departmental Testing" : "TEST";
            Open("start", title, new StartView(this, page), () => ShowStart(page));
        }

        /// <summary>After an inspection was saved: back to department selection for the next one.</summary>
        public void InspectionFinished() => ShowDepartmentSelect();

        /// <summary>Opens the work of the session just chosen: General Testing, a department's dashboard or its checklist.</summary>
        public void OpenSessionWork()
        {
            var store = SettingsService.Store;
            if (PlatformRecordService.SessionDepartmentWithdrawn)
            {
                Logging.AppLog.Warn("Session department " + store.SessionDepartmentCode + " is no longer active in the Hub; back to the start screen.");
                ShowDepartmentSelect();
                return;
            }
            if (store.InGeneralTesting) { ShowHardwareDashboard(); return; }
            if (store.SessionWorkflow == DepartmentWorkflow.Checklist) { ShowChecklist(); return; }
            ApplyDepartment(DepartmentWorkflow.ViewName(store.SessionWorkflow));
        }

        public void ShowChecklist()
        {
            if (!EnsureActivated()) return;
            // Kept while the session lasts, so looking at another screen does not lose answers.
            if (_checklist == null || _checklist.DepartmentCode != (SettingsService.Store.SessionDepartmentCode ?? "")) _checklist = new ChecklistView(this);
            Open("checklist", SettingsService.Store.SessionDepartmentName, _checklist, ShowChecklist);
        }

        private void RenderStatus(PlatformStatus st)
        {
            // Revoked computer, held or blocked USB: authorized operations stop at once (results already recorded stay).
            var act = PlatformRecordService.Activation;
            if (act != null && !act.MayWork && act.State != ActivationState.NotEnrolled && !(Host.Content is ActivationView) && Host.Content is UserControl)
                ShowActivation(act);
            var lines = new List<string>();
            if (act == null) { ShowStatus("\uE895", "TextMuted", "Checking…", "Activation is being checked."); return; }
            lines.Add(st.UsbProblem ? "USB authorization problem: " + st.Message
                : st.Confirming ? "This USB was activated before. The Inspection Hub is being asked to confirm it; it has not answered yet."
                : st.Activated ? (st.Offline ? "Activated, working offline" : "Activated") : "Not activated. " + act.Message);
            lines.Add(st.UsbRecognized ? "BBTECH USB " + st.RegistrationId + (string.IsNullOrEmpty(st.UsbLabel) ? "" : " (" + st.UsbLabel + ")") + " is registered" : "Not running from a registered BBTECH USB");
            // 2.10.0: which USB this is, always in sight: its permanent id, then its name from the Hub.
            UsbBadge.Text = st.UsbRecognized ? st.RegistrationId + (string.IsNullOrEmpty(st.UsbLabel) ? "" : "  ·  " + st.UsbLabel) : "";
            UsbBadge.Visibility = st.UsbRecognized ? Visibility.Visible : Visibility.Collapsed;
            UsbBadge.ToolTip = st.UsbRecognized ? "This USB's permanent id" + (string.IsNullOrEmpty(st.UsbLabel) ? "" : " and its name in the Inspection Hub") + ". The id never changes." : null;
            lines.Add(AppPaths.DataOnOtherDrive ? "Data on " + System.IO.Path.GetPathRoot(AppPaths.DataDir).TrimEnd('\\') : "Running from " + AppPaths.DriveLetter.TrimEnd('\\'));
            lines.Add((st.Internet ? "Network available" : "No network connection") + "; " + AutoSync.Describe(st.HubConnected, st.Internet, st.LastSyncUtc, 0, DateTime.UtcNow));
            if (st.HubConnected) lines.Add(st.ConfigUpToDate ? "Configuration from the Hub is up to date" : "Configuration from the Hub is being updated");
            lines.Add(ItmsService.Explain(ItmsService.Authorization, DateTime.UtcNow) + (ItmsService.PendingCount > 0 ? " " + ItmsService.PendingCount + " laptop(s) waiting for ITMS." : ""));
            lines.Add(st.Uploading ? "Uploading inspections to the Hub" : st.BackupPending > 0 ? st.BackupPending + " inspection(s) saved on the USB, not yet confirmed by the Hub"
                : st.BackedUp > 0 ? "Every inspection on this USB is confirmed by the Hub" : "No inspections waiting for backup");
            if (ElevationHelper.IsAdministrator) lines.Add("Running as administrator");
            if (st.UpdateAvailable) lines.Add("Update " + st.UpdateVersion + " can be installed in USB & Sync → Updates");
            string details = string.Join("\n", lines) + "\n\nClick to open USB & Sync.";

            // Only the most important point is written out.
            if (st.UsbProblem) ShowStatus("\uE783", "FailBrush", "USB problem", details);
            else if (!st.Activated) ShowStatus("\uE783", "FailBrush", "Not activated", details);
            else if (!st.UsbRecognized) ShowStatus("\uE7BA", "WarnBrush", "USB not recognized", details);
            else if (st.Confirming) ShowStatus("\uE895", "TextMuted", "Confirming…", details);   // never "Connected" before the Hub has answered
            else if (st.Uploading) ShowStatus("\uE895", "TextMuted", "Backing up…", details);
            else if (st.BackupPending > 0) ShowStatus("\uE7BA", "WarnBrush", st.BackupPending + " waiting for backup", details);
            else if (st.UpdateAvailable) ShowStatus("\uE896", "AccentText", "Update available", details);
            else if (!st.HubConnected) ShowStatus("\uE7BA", "WarnBrush", st.Internet ? "Hub not reached" : "Offline, saving on USB", details);
            else ShowStatus("\uE73E", "PassBrush", "Connected and backed up", details);
        }

        private void ShowStatus(string glyph, string brush, string text, string details)
        {
            StatusMark.Text = glyph;
            // 2.14: the mark sits on the blue top bar, so it uses the light tint of its state (the word beside it is white).
            StatusMark.Foreground = (Brush)new BrushConverter().ConvertFromString(
                brush == "PassBrush" ? "#86EFAC" : brush == "FailBrush" ? "#FCA5A5" : brush == "WarnBrush" ? "#FCD34D" : "#FFFFFF");
            StatusText.Text = text;
            StatusButton.ToolTip = details;
            AutomationProperties.SetName(StatusButton, "Status: " + text);
        }

        public void StartTestingWorkflow()
        {
            var store = SettingsService.Store;
            var activeOp = store.GetActiveSessionOperator();
            if (activeOp != null)
            {
                // Active session restored: route directly to assigned dashboard without prompting
                RouteSession(activeOp, store.CurrentDepartment);
            }
            else
            {
                ShowDepartmentSelect();
            }
        }

        private void RunAdmin_Click(object sender, RoutedEventArgs e)
        {
            ElevationHelper.RestartAsAdministrator();
        }

        /// <summary>
        /// Sizes a window to the preferred size, but never larger than ~94% of the usable screen
        /// area (in DPI-independent units, so 125% / 150% / 175% scaling is handled). Small or
        /// highly scaled screens (e.g. 1280×720 at 150%) start maximised.
        /// </summary>
        public static void FitToScreen(Window w, double preferredWidth, double preferredHeight)
        {
            var area = SystemParameters.WorkArea;
            w.Width = Math.Max(w.MinWidth, Math.Min(preferredWidth, area.Width * 0.94));
            w.Height = Math.Max(w.MinHeight, Math.Min(preferredHeight, area.Height * 0.94));
            if (area.Width < preferredWidth * 0.85 || area.Height < preferredHeight * 0.75) w.WindowState = WindowState.Maximized;
        }

        public void UpdateUserDeptChip()
        {
            // The title already names the screen; the department is added only where the title does not say it.
            var store = SettingsService.Store;
            string dept = store.InDepartmentSession && InWork && !store.InGeneralTesting ? store.SessionDepartmentName ?? "" : "";
            UserDeptText.Text = dept.Length == 0 || SectionTitle.Text.IndexOf(dept, StringComparison.OrdinalIgnoreCase) >= 0 ? "" : dept;
            UserDeptText.ToolTip = UserDeptText.Text.Length == 0 ? null : "Who performed the inspection is chosen when it is finished.";
        }

        /// <summary>True while an inspection or checklist screen is open (anything but the start and activation screens).</summary>
        public bool WorkInProgress => InWork;

        /// <summary>Updates and undo are refused while work is open, so an inspection is never interrupted by them.</summary>
        public static string UpdateBlockedReason() =>
            Application.Current?.MainWindow is MainWindow m && m.WorkInProgress
                ? "An inspection screen is open. Finish or leave it (Back, at the top left) first, then install the update."
                : null;

        public void UpdateSidebar()
        {
            // The laptop's specification strip belongs to the work screens; DETECT shows the same values in full itself.
            SpecsHost.Visibility = InWork && _current != "detect" && _current != "ecommerce" && _current != "wifi" && _current != "final" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void NavUsbSync_Click(object sender, RoutedEventArgs e) => UsbSyncWindow.ShowFor(this);

        public void RouteSession(BBTech.Core.Settings.OperatorRecord op, string preferredDept)
        {
            if (op == null)
            {
                ShowDepartmentSelect();
                return;
            }

            if (!string.IsNullOrEmpty(preferredDept) && op.HasDepartment(preferredDept))
            {
                ApplyDepartment(preferredDept);
                return;
            }

            var depts = op.Departments != null && op.Departments.Count > 0
                ? op.Departments.FindAll(d => !string.Equals(d, "General", StringComparison.OrdinalIgnoreCase))
                : new System.Collections.Generic.List<string> { "Hardware" };

            if (depts.Count == 1)
            {
                SettingsService.Store.SelectDepartment(depts[0]);
                ApplyDepartment(depts[0]);
            }
            else if (depts.Count > 1)
            {
                ShowUserProfileSetup(allowCancel: false);
            }
            else
            {
                ShowHardwareDashboard();
            }
        }

        public void ApplyDepartment(string dept)
        {
            if (!EnsureActivated()) return;
            UpdateUserDeptChip();
            if (string.Equals(dept, "QC", StringComparison.OrdinalIgnoreCase))
            {
                ShowQcDashboard();
            }
            else if (string.Equals(dept, "E-Commerce", StringComparison.OrdinalIgnoreCase))
            {
                ShowEcommerceDashboard();
            }
            else if (string.Equals(dept, "Software", StringComparison.OrdinalIgnoreCase))
            {
                ShowSoftwareDashboard();
            }
            else
            {
                ShowHardwareDashboard();
            }
        }

        public void ShowHardwareDashboard()
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !EnsureActivated()) { if (op == null) ShowDepartmentSelect(); return; }
            if (!op.CanAccessHardware)
            {
                MessageBox.Show("Access Denied: Your profile (" + op.Name + ") is not authorized for the Hardware department.",
                                "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
                RouteSession(op, null);
                return;
            }

            Open("hardware", SettingsService.Store.InGeneralTesting ? "General Testing: hardware checks" : "Hardware Testing", new HardwareDashboardView(this), ShowHardwareDashboard);
        }

        public void ShowQcDashboard()
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !EnsureActivated()) { if (op == null) ShowDepartmentSelect(); return; }
            if (!op.CanAccessQc)
            {
                MessageBox.Show("Access Denied: Your profile (" + op.Name + ") is not authorized for the QC department.",
                                "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
                RouteSession(op, null);
                return;
            }

            Open("qc", SettingsService.Store.InGeneralTesting ? "General Testing: software checks" : "QC", new QcDashboardView(this), ShowQcDashboard);
        }

        public void ShowEcommerceDashboard()
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !EnsureActivated()) { if (op == null) ShowDepartmentSelect(); return; }
            if (!op.CanAccessEcommerce)
            {
                MessageBox.Show("Access Denied: Your profile (" + op.Name + ") is not authorized for E-Commerce intake.",
                                "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
                RouteSession(op, null);
                return;
            }

            Open("ecommerce", "E-Commerce", new EcommerceDashboardView(this), ShowEcommerceDashboard);
        }

        public void ShowSoftwareDashboard()
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !EnsureActivated()) { if (op == null) ShowDepartmentSelect(); return; }
            if (!op.CanAccessSoftware)
            {
                MessageBox.Show("Access Denied: Your profile (" + op.Name + ") is not authorized for Software tools.",
                                "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
                RouteSession(op, null);
                return;
            }

            Open("software", "Software Testing", new SoftwareDashboardView(this), ShowSoftwareDashboard);
        }

        /// <summary>Older entry point: there is no operator selection any more; the start is the department.</summary>
        public void ShowUserProfileSetup(bool allowCancel = false) => ShowDepartmentSelect();

        public void ShowDepartmentSetup(bool allowCancel = false)
        {
            ShowUserProfileSetup(allowCancel);
        }

        public void RestorePreviousView()
        {
            var store = SettingsService.Store;
            if (store.CurrentOperator != null)
            {
                RouteSession(store.CurrentOperator, store.CurrentDepartment);
            }
            else
            {
                ShowDepartmentSelect();
            }
        }

        /// <summary>DETECT is independent of TEST; it only runs when chosen.</summary>
        public void ShowDetect()
        {
            if (!EnsureActivated()) return;
            bool first = _detect == null;
            if (first) _detect = new DetectView();
            Open("detect", "DETECT", _detect, ShowDetect);
            if (first) _detect.StartDetection();
        }

        /// <summary>
        /// 2.15 "Final Testing before delivery": a workflow of its own for a laptop that already exists in ITMS. It is
        /// not a department session and not an inspection. 2.16: tests run from it are recorded as General Testing
        /// results of the laptop, so they never count for, or change, a department's Hardware, Software or QC work.
        /// </summary>
        public void ShowFinalTesting()
        {
            if (!EnsureActivated()) return;
            Logging.AppLog.Info("Final Testing before delivery opened.");
            Open("final", "Final Testing before delivery", new FinalTestingView(this), ShowFinalTesting);
        }

        public void ShowTest()
        {
            StartTestingWorkflow();
        }

        public void ShowWifi()
        {
            if (!EnsureActivated()) return;
            Open("wifi", "Wi-Fi", new WifiView(), ShowWifi);
        }
    }
}
