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
        private const double FullWidth = 248, IconWidth = 64, NarrowWindow = 1100;

        private sealed class NavItem
        {
            public string Key;
            public string Text;
            public Button Button;
            public TextBlock Label;
        }

        private readonly List<NavItem> _nav = new List<NavItem>();
        private readonly TextBlock _workHeading, _toolsHeading;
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

            // Work: only the screens of the session chosen at the start. Tools and the bottom entries are always the same.
            _workHeading = NavHeading("Work");
            AddNav(WorkNav, "start", "\uE80F", "Home", "DETECT and TEST", NavHome);
            AddNav(WorkNav, "hardware", "\uE7F8", "Hardware inspection", null, ShowHardwareDashboard);
            AddNav(WorkNav, "qc", "\uE9D5", "Software / QC inspection", null, ShowQcDashboard);
            AddNav(WorkNav, "software", "\uE896", "Software installs", null, ShowSoftwareDashboard);
            AddNav(WorkNav, "ecommerce", "\uE7BF", "E-Commerce", null, ShowEcommerceDashboard);
            AddNav(WorkNav, "checklist", "\uE9D5", "Checklist", null, ShowChecklist);
            _toolsHeading = NavHeading("Tools");
            AddNav(WorkNav, "detect", "\uE721", "Detect specs", "Full hardware report of this laptop", ShowDetect);
            AddNav(WorkNav, "wifi", "\uE701", "Wi-Fi", "Add the company networks to this laptop", ShowWifi);
            AddNav(BottomNav, "usb", "\uE895", "USB & Sync", "Backup status, sync, formatting, recovery and updates", () => UsbSyncWindow.ShowFor(this));
            AddNav(BottomNav, "theme", "\uE793", ThemeManager.IsDarkActive ? "Light theme" : "Dark theme", null, ToggleTheme);
            AddNav(BottomNav, "about", "\uE946", "About", null, () => new AboutWindow { Owner = this }.ShowDialog());
            AddNav(BottomNav, "collapse", "\uE700", "Show icons only", null, ToggleSidebar);

            _specs = new OverviewPanel(ReloadCurrentAsync);
            SpecsHost.Content = _specs;
            RunAdminButton.Visibility = ElevationHelper.IsAdministrator ? Visibility.Collapsed : Visibility.Visible;
            SizeChanged += (s, e) => { if (e.WidthChanged) ShowSidebarWidth(); if (e.HeightChanged) _specs.MaxSpecsHeight = ActualHeight * 0.36; };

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
            UpdateSidebar();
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

        // ------------------------------------------------------------------ sidebar

        private TextBlock NavHeading(string text)
        {
            var t = new TextBlock { Text = text.ToUpperInvariant(), Style = (Style)FindResource("NavGroupLabel") };
            WorkNav.Children.Add(t);
            return t;
        }

        private void AddNav(Panel parent, string key, string glyph, string text, string tip, Action open)
        {
            var label = new TextBlock { Text = text, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, Width = 20, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(label);
            var b = new Button { Content = sp, Style = (Style)FindResource("SidebarNavButton"), ToolTip = tip };
            AutomationProperties.SetName(b, text);
            b.Click += (s, e) => open();
            parent.Children.Add(b);
            _nav.Add(new NavItem { Key = key, Text = text, Button = b, Label = label });
        }

        private NavItem Nav(string key) => _nav.First(n => n.Key == key);

        private void ToggleSidebar()
        {
            var settings = SettingsService.Store.Settings;
            settings.SidebarCollapsed = settings.SidebarCollapsed != true;
            try { SettingsService.Store.Save(); } catch (Exception ex) { Logging.AppLog.Warn("Sidebar choice not remembered: " + ex.Message); }
            ShowSidebarWidth();
        }

        private void ShowSidebarWidth()
        {
            bool narrow = ActualWidth > 0 && ActualWidth < NarrowWindow;
            bool icons = narrow || SettingsService.Store.Settings.SidebarCollapsed == true;
            SidebarCol.Width = new GridLength(icons ? IconWidth : FullWidth);
            AppName.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
            SessionBox.Visibility = icons || string.IsNullOrEmpty(UserDeptText.Text) ? Visibility.Collapsed : Visibility.Visible;
            var collapse = Nav("collapse");
            collapse.Button.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;   // a narrow window always shows icons
            collapse.Text = icons ? "Show names" : "Show icons only";
            collapse.Label.Text = collapse.Text;
            AutomationProperties.SetName(collapse.Button, collapse.Text);
            foreach (var n in _nav)
            {
                n.Label.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
                if (icons) n.Button.ToolTip = n.Text;
                else if (Equals(n.Button.ToolTip, n.Text)) n.Button.ToolTip = null;
            }
            bool session = InWork;
            _workHeading.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
            _toolsHeading.Visibility = icons || !session ? Visibility.Collapsed : Visibility.Visible;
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
        private void Open(string key, string title, UserControl view)
        {
            _current = key;
            Host.Content = view;
            SectionTitle.Text = title;
            UpdateUserDeptChip();
            UpdateSidebar();
        }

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
            _checklist = null;
            string title = page == Views.StartPage.Home ? "Home" : page == Views.StartPage.General ? "General Testing"
                : page == Views.StartPage.Departments ? "Departmental Testing" : "TEST";
            Open("start", title, new StartView(this, page));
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
            Open("checklist", SettingsService.Store.SessionDepartmentName, _checklist);
        }

        private void RenderStatus(PlatformStatus st)
        {
            // Revoked computer, held or blocked USB: authorized operations stop at once (results already recorded stay).
            var act = PlatformRecordService.Activation;
            if (act != null && !act.MayWork && act.State != ActivationState.NotEnrolled && !(Host.Content is ActivationView) && Host.Content is UserControl)
                ShowActivation(act);
            var lines = new List<string>();
            if (act == null) { ShowStatus("\uE895", "TextMuted", "Checking…", "Activation is being checked."); return; }
            lines.Add(st.UsbProblem ? "USB authorization problem: " + st.Message : st.Activated ? (st.Offline ? "Activated, working offline" : "Activated") : "Not activated. " + act.Message);
            lines.Add(st.UsbRecognized ? "BBTECH USB " + st.RegistrationId + " is registered" : "Not running from a registered BBTECH USB");
            lines.Add(AppPaths.DataOnOtherDrive ? "Data on " + System.IO.Path.GetPathRoot(AppPaths.DataDir).TrimEnd('\\') : "Running from " + AppPaths.DriveLetter.TrimEnd('\\'));
            lines.Add((st.Internet ? "Network available" : "No network connection") + "; " + AutoSync.Describe(st.HubConnected, st.Internet, st.LastSyncUtc, 0, DateTime.UtcNow));
            if (st.HubConnected) lines.Add(st.ConfigUpToDate ? "Configuration from the Hub is up to date" : "Configuration from the Hub is being updated");
            lines.Add("Sending to ITMS: " + ItmsService.Authorization.Describe(DateTime.UtcNow) + (ItmsService.PendingCount > 0 ? " " + ItmsService.PendingCount + " laptop(s) waiting for ITMS." : ""));
            lines.Add(st.Uploading ? "Uploading inspections to the Hub" : st.BackupPending > 0 ? st.BackupPending + " inspection(s) saved on the USB, not yet confirmed by the Hub"
                : st.BackedUp > 0 ? "Every inspection on this USB is confirmed by the Hub" : "No inspections waiting for backup");
            if (ElevationHelper.IsAdministrator) lines.Add("Running as administrator");
            if (st.UpdateAvailable) lines.Add("Update " + st.UpdateVersion + " can be installed in USB & Sync → Updates");
            string details = string.Join("\n", lines) + "\n\nClick to open USB & Sync.";

            // Only the most important point is written out.
            if (st.UsbProblem) ShowStatus("\uE783", "FailBrush", "USB problem", details);
            else if (!st.Activated) ShowStatus("\uE783", "FailBrush", "Not activated", details);
            else if (!st.UsbRecognized) ShowStatus("\uE7BA", "WarnBrush", "USB not recognized", details);
            else if (st.Uploading) ShowStatus("\uE895", "TextMuted", "Backing up…", details);
            else if (st.BackupPending > 0) ShowStatus("\uE7BA", "WarnBrush", st.BackupPending + " waiting for backup", details);
            else if (st.UpdateAvailable) ShowStatus("\uE896", "AccentText", "Update available", details);
            else if (!st.HubConnected) ShowStatus("\uE7BA", "WarnBrush", st.Internet ? "Hub not reached" : "Offline, saving on USB", details);
            else ShowStatus("\uE73E", "PassBrush", "Connected and backed up", details);
        }

        private void ShowStatus(string glyph, string brush, string text, string details)
        {
            StatusMark.Text = glyph;
            StatusMark.Foreground = (Brush)FindResource(brush);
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
            var store = SettingsService.Store;
            string op = store.CurrentOperator?.Name, dept = store.CurrentDepartment;
            UserDeptText.Text = store.InDepartmentSession ? store.SessionDepartmentName ?? ""
                : string.IsNullOrEmpty(op) ? "" : string.IsNullOrEmpty(dept) ? op : op + ", " + dept;
            SessionBox.ToolTip = store.InDepartmentSession ? "Who performed the inspection is chosen when it is finished." : null;
            ShowSidebarWidth();
        }

        /// <summary>True while an inspection or checklist screen is open (anything but the start and activation screens).</summary>
        public bool WorkInProgress => InWork;

        /// <summary>Updates and undo are refused while work is open, so an inspection is never interrupted by them.</summary>
        public static string UpdateBlockedReason() =>
            Application.Current?.MainWindow is MainWindow m && m.WorkInProgress
                ? "An inspection screen is open. Finish or leave it (Home, in the sidebar) first, then install the update."
                : null;

        public void UpdateSidebar()
        {
            // Everyone may do any work; the sidebar offers the screens of the work chosen at the start screen.
            var store = SettingsService.Store;
            bool work = InWork, general = store.InGeneralTesting;
            string wf = store.SessionWorkflow;
            void Offer(string key, bool visible) => Nav(key).Button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Offer("start", !(Host.Content is ActivationView) && Host.Content is UserControl);
            Offer("hardware", work && (general || wf == DepartmentWorkflow.Hardware));
            Offer("qc", work && (general || wf == DepartmentWorkflow.Qc));
            Offer("software", work && (general || wf == DepartmentWorkflow.Software));
            Offer("ecommerce", work && wf == DepartmentWorkflow.Ecommerce);
            Offer("checklist", work && !general && wf == DepartmentWorkflow.Checklist);
            Offer("detect", work);
            Offer("wifi", work);
            foreach (var n in _nav) n.Button.Tag = n.Key == _current ? "Active" : null;
            // Detect shows the same values in more detail itself.
            SpecsHost.Visibility = work && _current != "detect" && _current != "wifi" ? Visibility.Visible : Visibility.Collapsed;
            ShowSidebarWidth();
        }

        /// <summary>"Start" leaves the current work. Test results are already saved; checklist answers are not, so that is asked.</summary>
        private void NavHome()
        {
            if (Host.Content is ActivationView) return;
            if (_checklist?.HasAnswers == true &&
                Dialogs.Choice(this, "Leave the checklist", "Leave without finishing?", "The answers in this checklist are not saved yet and will be lost.", "Stay", "Leave without saving") != 1) return;
            ShowDepartmentSelect();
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

            Open("hardware", "Hardware inspection", new HardwareDashboardView(this));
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

            Open("qc", "Software / QC inspection", new QcDashboardView(this));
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

            Open("ecommerce", "E-Commerce", new EcommerceDashboardView(this));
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

            Open("software", "Software installs", new SoftwareDashboardView(this));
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
            Open("detect", "Detect specs", _detect);
            if (first) _detect.StartDetection();
        }

        public void ShowTest()
        {
            StartTestingWorkflow();
        }

        public void ShowWifi()
        {
            if (!EnsureActivated()) return;
            Open("wifi", "Wi-Fi", new WifiView());
        }
    }
}
