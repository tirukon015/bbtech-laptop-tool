using System;
using System.Windows;
using System.Windows.Controls;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI
{
    /// <summary>Shell window: header + one of Home / Detect / Test (views are created only when opened).</summary>
    public partial class MainWindow : Window
    {
        private DetectView _detect;

        public MainWindow()
        {
            InitializeComponent();
            FitToScreen(this, 1180, 800);
            UsbText.Text = AppPaths.IsRunningFromRemovableDrive
                ? "Running from USB " + AppPaths.DriveLetter.TrimEnd('\\')
                : "Running from " + AppPaths.DriveLetter.TrimEnd('\\');

            if (ElevationHelper.IsAdministrator)
            {
                AdminBadge.Visibility = Visibility.Visible;
                RunAdminButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                AdminBadge.Visibility = Visibility.Collapsed;
                RunAdminButton.Visibility = Visibility.Visible;
            }

            SizeChanged += (s, e) => UsbChip.Visibility = ActualWidth < 960 ? Visibility.Collapsed : Visibility.Visible;

            // Employees are registered only in the bbtech Inspection Hub; a session is a department, never a person.
            // A person's session from an older version is not carried over.
            var store = SettingsService.Store;
            if (!store.InDepartmentSession) store.ResetSession();

            UpdateUserDeptChip();
            PlatformRecordService.StatusChanged += st => Dispatcher.BeginInvoke(new Action(() => RenderStatus(st)));
            RenderStatus(PlatformRecordService.Status);

            // Activation, this computer and this USB are checked first (in the background); then the department.
            Host.Content = new TextBlock { Text = "Checking activation…", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (System.Windows.Media.Brush)FindResource("TextMuted") };
            UpdateSidebar();
            Loaded += async (s, e) => await StartAsync();
        }

        private async System.Threading.Tasks.Task StartAsync()
        {
            BBTech.Core.Records.ActivationDecision d;
            try { d = await System.Threading.Tasks.Task.Run(() => PlatformRecordService.CheckActivationAsync()); }
            catch (Exception ex)
            {
                Logging.AppLog.Error("Activation check failed", ex);
                d = new BBTech.Core.Records.ActivationDecision { State = BBTech.Core.Records.ActivationState.NeedsConnection, Message = "The activation could not be checked: " + ex.Message };
            }
            if (!d.MayWork) { ShowActivation(d); return; }
            var store = SettingsService.Store;
            if (store.InDepartmentSession) ApplyDepartment(store.CurrentDepartment);
            else ShowDepartmentSelect();
        }

        /// <summary>True when the app may be used now; otherwise shows why (activation, approval, revocation...).</summary>
        private bool EnsureActivated()
        {
            var a = PlatformRecordService.Activation;
            if (a == null || a.MayWork) return true;
            ShowActivation(a);
            return false;
        }

        public void ShowActivation(BBTech.Core.Records.ActivationDecision d)
        {
            SettingsService.Store.ResetSession();
            Host.Content = new ActivationView(this, d);
            BackButton.Visibility = Visibility.Collapsed;
            SectionTitle.Text = "·  Activation";
            UpdateUserDeptChip();
            UpdateSidebar();
        }

        /// <summary>The start screen: "Choose your department". Also shown after every finished inspection.</summary>
        public void ShowDepartmentSelect()
        {
            if (!EnsureActivated()) return;
            SettingsService.Store.ResetSession();
            Host.Content = new DepartmentSelectView(this);
            BackButton.Visibility = Visibility.Collapsed;
            SectionTitle.Text = "·  Choose your department";
            UpdateUserDeptChip();
            UpdateSidebar();
        }

        /// <summary>After an inspection was saved: back to department selection for the next one.</summary>
        public void InspectionFinished() => ShowDepartmentSelect();

        private void RenderStatus(PlatformStatus st)
        {
            // Revoked computer, held or blocked USB: authorized operations stop at once (results already recorded stay).
            var act = PlatformRecordService.Activation;
            if (act != null && !act.MayWork && act.State != BBTech.Core.Records.ActivationState.NotEnrolled && !(Host.Content is ActivationView) && Host.Content is UserControl)
                ShowActivation(act);
            StatusStrip.Children.Clear();
            void Chip(string text, string brush, string tip)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = (System.Windows.Media.Brush)FindResource(brush), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(5, 0, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
                StatusStrip.Children.Add(new Border { Child = sp, Margin = new Thickness(0, 0, 10, 0), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center });
            }
            var a = PlatformRecordService.Activation;
            if (a == null) { Chip("Checking…", "TextMuted", "Activation is being checked."); return; }
            if (st.UsbProblem) Chip("USB authorization problem", "FailBrush", st.Message);
            else Chip(st.Offline ? "Activated (offline)" : st.Activated ? "Activated" : "Not activated", st.Activated ? (st.Offline ? "WarnBrush" : "PassBrush") : "FailBrush", a.Message);
            Chip(st.UsbRecognized ? "USB " + st.RegistrationId : "USB not recognized", st.UsbRecognized ? "PassBrush" : "WarnBrush",
                st.UsbRecognized ? "This BBTECH USB is registered." : "The app is not running from a registered BBTECH USB.");
            Chip(st.Internet ? "Internet" : "No internet", st.Internet ? "PassBrush" : "WarnBrush", st.Internet ? "A network is available." : "No network connection.");
            Chip(st.HubConnected ? "Hub connected" : "Hub not connected", st.HubConnected ? "PassBrush" : "WarnBrush",
                st.LastSyncUtc.HasValue ? "Last confirmed " + st.LastSyncUtc.Value.ToLocalTime().ToString("HH:mm") : "Not reached yet in this session.");
            if (st.HubConnected) Chip(st.ConfigUpToDate ? "Config up to date" : "Config updating", st.ConfigUpToDate ? "PassBrush" : "WarnBrush", "Configuration and employee list from the Hub.");
            if (st.Uploading) Chip("Backing up…", "WarnBrush", "Uploading inspections to the bbtech Inspection Hub.");
            else if (st.BackupPending > 0) Chip("Backup pending: " + st.BackupPending, "WarnBrush", st.BackupPending + " inspection(s) are saved on the USB and not yet confirmed by the Hub.");
            else if (st.BackedUp > 0) Chip("Backup completed", "PassBrush", "Every inspection on this USB has a verified receipt from the Hub.");
            if (st.UpdateAvailable) Chip("Update available", "WarnBrush", "Open USB & Sync → Updates.");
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
            string op = store.CurrentOperator?.Name;
            string dept = store.CurrentDepartment;

            if (store.InDepartmentSession)
            {
                UserDeptText.Text = store.SessionDepartmentName;
                UserDeptChip.ToolTip = "Department: " + store.SessionDepartmentName + ". Who performed each inspection is chosen at Finish Inspection.";
                UserDeptChip.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(op) && !string.IsNullOrEmpty(dept))
            {
                UserDeptText.Text = op + " • " + dept;
                UserDeptChip.ToolTip = "Active Operator Session: " + op + " (" + dept + ")";
                UserDeptChip.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(op))
            {
                UserDeptText.Text = op;
                UserDeptChip.ToolTip = "Active Operator: " + op;
                UserDeptChip.Visibility = Visibility.Visible;
            }
            else
            {
                UserDeptChip.Visibility = Visibility.Collapsed;
            }
        }

        public void UpdateSidebar()
        {
            if (Host.Content is HomeView || Host.Content is DepartmentSelectView || Host.Content is ActivationView || !(Host.Content is UserControl))
            {
                SidebarBorder.Visibility = Visibility.Collapsed;
                SidebarCol.Width = new GridLength(0);
                return;
            }

            SidebarBorder.Visibility = Visibility.Visible;
            SidebarCol.Width = new GridLength(200);

            var op = SettingsService.Store.CurrentOperator;
            NavHardwareBtn.Visibility = (op != null && op.CanAccessHardware) ? Visibility.Visible : Visibility.Collapsed;
            NavQcBtn.Visibility = (op != null && op.CanAccessQc) ? Visibility.Visible : Visibility.Collapsed;
            NavSoftwareBtn.Visibility = (op != null && op.CanAccessSoftware) ? Visibility.Visible : Visibility.Collapsed;
            NavEcommerceBtn.Visibility = (op != null && op.CanAccessEcommerce) ? Visibility.Visible : Visibility.Collapsed;

            // Highlight active navigation tab
            HighlightNavButton(NavHardwareBtn, Host.Content is HardwareDashboardView);
            HighlightNavButton(NavQcBtn, Host.Content is QcDashboardView);
            HighlightNavButton(NavSoftwareBtn, Host.Content is SoftwareDashboardView);
            HighlightNavButton(NavEcommerceBtn, Host.Content is EcommerceDashboardView);
        }

        private void HighlightNavButton(Button btn, bool isActive)
        {
            if (isActive)
            {
                btn.Background = (System.Windows.Media.Brush)FindResource("NeutralSoft");
                btn.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary");
                btn.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                btn.Background = System.Windows.Media.Brushes.Transparent;
                btn.Foreground = (System.Windows.Media.Brush)FindResource("TextMuted");
                btn.FontWeight = FontWeights.Normal;
            }
        }

        private void NavHardware_Click(object sender, RoutedEventArgs e) => ShowHardwareDashboard();
        private void NavQc_Click(object sender, RoutedEventArgs e) => ShowQcDashboard();
        private void NavSoftware_Click(object sender, RoutedEventArgs e) => ShowSoftwareDashboard();
        private void NavEcommerce_Click(object sender, RoutedEventArgs e) => ShowEcommerceDashboard();
        private void NavHome_Click(object sender, RoutedEventArgs e) => ShowHome();

        private void NavUsbSync_Click(object sender, RoutedEventArgs e) => UsbSyncWindow.ShowFor(this);

        private void NavSettings_Click(object sender, RoutedEventArgs e)
        {
            SettingsWindow.ShowAuthorized(this);
            UpdateUserDeptChip();
            UpdateSidebar();
        }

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

            Host.Content = new HardwareDashboardView(this);
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  Hardware";
            UpdateUserDeptChip();
            UpdateSidebar();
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

            Host.Content = new QcDashboardView(this);
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  QC";
            UpdateUserDeptChip();
            UpdateSidebar();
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

            Host.Content = new EcommerceDashboardView(this);
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  E-Commerce";
            UpdateUserDeptChip();
            UpdateSidebar();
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

            Host.Content = new SoftwareDashboardView(this);
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  Software";
            UpdateUserDeptChip();
            UpdateSidebar();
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

        public void ShowHome()
        {
            Host.Content = new HomeView(this);
            BackButton.Visibility = Visibility.Collapsed;
            SectionTitle.Text = "";
            UpdateUserDeptChip();
            UpdateSidebar();
        }

        /// <summary>DETECT is independent of TEST; it only runs when chosen.</summary>
        public void ShowDetect()
        {
            bool first = _detect == null;
            if (first) _detect = new DetectView();
            Host.Content = _detect;
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  Detect Specs";
            if (first) _detect.StartDetection();
            UpdateSidebar();
        }

        public void ShowTest()
        {
            StartTestingWorkflow();
        }

        public void ShowWifi()
        {
            Host.Content = new WifiView();
            BackButton.Visibility = Visibility.Visible;
            SectionTitle.Text = "·  Wi-Fi";
            UpdateSidebar();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (Host.Content is DepartmentSelectView || Host.Content is ActivationView)
            {
                ShowHome();
                return;
            }

            var store = SettingsService.Store;
            var op = store.CurrentOperator;
            if (op == null)
            {
                ShowHome();
                return;
            }

            string dept = store.CurrentDepartment;
            if (string.Equals(dept, "QC", StringComparison.OrdinalIgnoreCase) && !(Host.Content is QcDashboardView))
            {
                ShowQcDashboard();
            }
            else if (string.Equals(dept, "E-Commerce", StringComparison.OrdinalIgnoreCase) && !(Host.Content is EcommerceDashboardView))
            {
                ShowEcommerceDashboard();
            }
            else if (string.Equals(dept, "Software", StringComparison.OrdinalIgnoreCase) && !(Host.Content is SoftwareDashboardView))
            {
                ShowSoftwareDashboard();
            }
            else if (string.Equals(dept, "Hardware", StringComparison.OrdinalIgnoreCase) && !(Host.Content is HardwareDashboardView))
            {
                ShowHardwareDashboard();
            }
            else
            {
                ShowHome();
            }
        }
    }
}
