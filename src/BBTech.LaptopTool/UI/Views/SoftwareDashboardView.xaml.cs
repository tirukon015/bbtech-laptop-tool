using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Components;

namespace BBTech.LaptopTool.UI.Views
{
    public partial class SoftwareDashboardView : UserControl, IReloadable
    {
        private readonly MainWindow _shell;
        private readonly InspectionManager _mgr = new InspectionManager();
        private readonly SoftwareExecutionService _software = new SoftwareExecutionService();
        private readonly LifecyclePanel _life;
        private readonly WindowsInstallPanel _windows;
        private readonly TestsToolbar _bar;
        /// <summary>The device tests and the tests added on this laptop. Built again when a test is added or removed.</summary>
        private TestList _list;
        private bool _busy;

        /// <summary>Why results cannot be saved for this laptop (null when they can).</summary>
        private string _saveBlocked = "Laptop detection has not finished yet.";

        private static TestEntry T(HardwareTest kind, string title, string description) => new TestEntry { Kind = kind, Title = title, Description = description };

        private static readonly List<TestEntry> Tests = new List<TestEntry>
        {
            T(HardwareTest.SoftwareDrivers, "Drivers", "Every device has a working driver"),
            T(HardwareTest.SoftwareDisplay, "Display", "Resolution, driver and refresh rate"),
            T(HardwareTest.SoftwareKeyboard, "Keyboard", "Press every key once"),
            T(HardwareTest.SoftwareMouse, "Mouse", "Movement, left, right and middle button"),
            T(HardwareTest.SoftwareScroll, "Scroll", "Wheel up and down"),
            T(HardwareTest.SoftwareHotkeys, "Hotkeys", "Ctrl, Alt, Shift and Windows key"),
            T(HardwareTest.SoftwareTouchpad, "Touchpad", "Movement, clicks and scrolling"),
            T(HardwareTest.SoftwareAudio, "Audio", "Speaker or headphone sound"),
            T(HardwareTest.SoftwareMicrophone, "Microphone", "Input level and recording"),
            T(HardwareTest.SoftwareCamera, "Camera", "Camera found and working"),
        };

        public SoftwareDashboardView(MainWindow shell)
        {
            InitializeComponent();
            _shell = shell;
            LifecycleHost.Content = _life = new LifecyclePanel(_mgr, Departments.Software, RefreshResults);
            WindowsHost.Content = _windows = new WindowsInstallPanel(_mgr, this, shell, () => _saveBlocked, RefreshResults);
            // Every Software test is required, so there is no Required / All tests choice here: tests can be added, not hidden.
            ToolbarHost.Content = _bar = new TestsToolbar(this, shell, _mgr, Departments.Software, Tests, null, () => _saveBlocked, RefreshResults, () => AllHistory_Click(this, null));
            _bar.Refresh();
            BuildList();
            Loaded += async (s, e) => await ReloadAsync();
        }

        public async Task ReloadAsync()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                LoadMessage.Visibility = Visibility.Visible;
                LoadMessage.Text = "Reading this laptop and its records…";
                _saveBlocked = _mgr.SaveBlockedReason(await _mgr.InitializeAsync());
                RefreshResults();
                await RefreshSoftwareStatusAsync();
                LoadMessage.Text = _saveBlocked == null ? "" : "Results cannot be saved: " + _saveBlocked;
                LoadMessage.Visibility = _saveBlocked == null ? Visibility.Collapsed : Visibility.Visible;
                if (_saveBlocked != null) Dialogs.Info(Window.GetWindow(this), "Results cannot be saved", _saveBlocked);
            }
            catch (Exception ex)
            {
                _saveBlocked = "Laptop detection did not finish. Press Rescan.";
                AppLog.Error("Software dashboard initialisation failed", ex);
                LoadMessage.Visibility = Visibility.Visible;
                LoadMessage.Text = "The laptop or its software status could not be read. Press Rescan above. (" + ex.Message + ")";
            }
            finally { _busy = false; }
        }

        /// <summary>2.14: the device tests, then the tests added on this laptop. The list is only built again when its tests changed.</summary>
        private void BuildList()
        {
            var shown = _bar.Shown();
            if (_list != null && _list.Ids.SequenceEqual(shown.Select(t => t.Id))) return;
            TestsHost.Content = _list = new TestList(shown, Run, t => TestRunner.History(this, _mgr, t.Title + " results", new[] { t }, Departments.Software, RefreshResults),
                removable: _bar.CanRemove, remove: _bar.Remove) { Manager = _mgr };
        }

        private void RefreshResults()
        {
            _life.Refresh();
            _windows.Refresh();
            _bar.Refresh();
            BuildList();
            SummaryText.Text = TestList.Summary(_list.Refresh(id => _mgr.GetLatestTestResult(id, Departments.Software), id => _mgr.GetTestHistory(id, Departments.Software).Count), _list.Ids.Count);
            try
            {
                int unsaved = _mgr.CanSave ? _mgr.UnsavedSoftwareTests().Count : 0;
                SaveInspectionButton.IsEnabled = unsaved > 0;
                SaveInspectionButton.ToolTip = unsaved > 0 ? unsaved + " check(s) not yet in a saved Software inspection." : "Run at least one check first. Saved inspections are in the laptop's history.";
            }
            catch (Exception ex) { AppLog.Warn("Save state not refreshed: " + ex.Message); SaveInspectionButton.IsEnabled = false; }
        }

        private void Run(TestEntry t)
        {
            if (SettingsService.Store.CurrentOperator?.CanAccessSoftware == false)
            {
                Dialogs.Info(Window.GetWindow(this), "Software tests", "This session may not run software tests (software.test required).");
                return;
            }
            if (TestRunner.Run(this, _shell, _mgr, _saveBlocked, t, Departments.Software)) RefreshResults();
        }

        private void Export_Click(object sender, RoutedEventArgs e) => TestRunner.Export(this, _mgr, Departments.Software);
        private void AllHistory_Click(object sender, RoutedEventArgs e) =>
            TestRunner.History(this, _mgr, "All Software results", Tests.Concat(_mgr.KnownCustomTests(Departments.Software).Select(TestEntry.Custom)), Departments.Software, RefreshResults);

        private async Task RefreshSoftwareStatusAsync()
        {
            await Task.Run(() =>
            {
                var officeInstall = _software.CheckOfficeInstallation();
                var officeAct = _software.CheckOfficeActivation();
                var winAct = _software.CheckWindowsActivation();

                Dispatcher.Invoke(() =>
                {
                    Badge(OfficeInstallBadgeText, officeInstall.IsInstalled ? "Pass" : "Neutral", officeInstall.IsInstalled ? "✓ Installed" : "○ Not installed");
                    OfficeDetailsText.Text = officeInstall.IsInstalled ? string.Format("{0} ({1})", officeInstall.DisplayName, officeInstall.Version) : "No Microsoft Office installation found.";

                    ShowActivation(OfficeActivationBadgeText, OfficeActivationDetailsText, officeAct.IsActivated, officeAct.Determinable,
                        officeAct.IsActivated ? officeAct.Details ?? officeAct.LicenseStatus : officeAct.LicenseStatus);
                    WindowsEditionText.Text = string.IsNullOrWhiteSpace(winAct.ProductName) ? "Windows" : winAct.ProductName;
                    ShowActivation(WindowsActivationBadgeText, WindowsDetailsText, winAct.IsActivated, winAct.Determinable,
                        winAct.IsActivated ? winAct.Details ?? winAct.LicenseStatus : winAct.LicenseStatus);
                });
            });
        }

        private void Badge(TextBlock t, string tone, string text)
        {
            t.Text = text;
            t.Foreground = (Brush)FindResource(tone == "Neutral" ? "TextMuted" : tone + "Brush");
        }

        /// <summary>"Could not be checked" is its own state: it is neither activated nor a failure.</summary>
        private void ShowActivation(TextBlock badge, TextBlock details, bool activated, bool determinable, string text)
        {
            Badge(badge, activated ? "Pass" : determinable ? "Warn" : "Neutral", activated ? "✓ Activated" : determinable ? "! Not activated" : "? Could not check");
            details.Text = string.IsNullOrWhiteSpace(text) ? (activated ? "Activated." : "Windows gives no further information.") : text;
        }

        private async void InstallOffice_Click(object sender, RoutedEventArgs e)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var op = SettingsService.Store.CurrentOperator;
            if (!op.CanInstallSoftware)
            {
                Dialogs.Info(Window.GetWindow(this), "Software Installation", "You do not have permission to install software (software.install required).");
                return;
            }

            var pkg = MasterDataService.OfficePackage; // approved package from master configuration (or the built-in default)
            InstallOfficeBtn.IsEnabled = false;
            InstallOfficeBtn.Content = "Installing…";

            try
            {
                var progress = new Progress<string>(msg => OfficeDetailsText.Text = msg);
                var outcome = await _software.InstallPackageAsync(pkg, op, progress);
                DashboardGuard.TrySave(this, () => _mgr.RecordDepartmentTest(pkg.ResultTestId, pkg.Name + " Installation",
                    outcome.Success ? "PASS" : "FAIL", "Software", outcome.Message));
                Dialogs.Info(Window.GetWindow(this), "Office installation", outcome.Message);
            }
            catch (Exception ex)
            {
                AppLog.Error("Office install failed", ex);
                Dialogs.Info(Window.GetWindow(this), "Office installation", ex.Message);
            }
            finally
            {
                InstallOfficeBtn.IsEnabled = true;
                InstallOfficeBtn.Content = "Install";
                await RefreshSoftwareStatusAsync();
            }
        }

        private async void CheckOfficeInstall_Click(object sender, RoutedEventArgs e)
        {
            var status = _software.CheckOfficeInstallation();
            await RefreshSoftwareStatusAsync();
            Dialogs.Info(Window.GetWindow(this), "Office Check", status.IsInstalled ? "Microsoft Office is installed: " + status.DisplayName : "Microsoft Office is not installed.");
        }

        private async void CheckOfficeActivation_Click(object sender, RoutedEventArgs e)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var op = SettingsService.Store.CurrentOperator;
            if (!op.CanCheckActivation && !op.IsAdmin)
            {
                Dialogs.Info(Window.GetWindow(this), "Office Activation", "You do not have permission to check software activation (software.activation.check required).");
                return;
            }

            var act = _software.CheckOfficeActivation(op);
            await RefreshSoftwareStatusAsync();
            if (!act.Determinable)
            {
                // Unknown is not a result: nothing is recorded as PASS or FAIL.
                Dialogs.Info(Window.GetWindow(this), "Office activation", act.LicenseStatus + ".\n" + act.Details);
                return;
            }
            string passFail = act.IsActivated ? "PASS" : "FAIL";

            // Persist as BBTech Software Record (OperatorId, DeviceId, timestamp, action)
            DashboardGuard.TrySave(this, () => _mgr.RecordDepartmentTest("SoftwareOfficeActivation", "Microsoft Office Activation", passFail, "Software", act.Details ?? act.LicenseStatus));

            Dialogs.Info(Window.GetWindow(this), "Office Activation Check", act.IsActivated ? "Microsoft Office is activated." : "Microsoft Office is not activated (" + act.LicenseStatus + ").");
        }

        private async void ActivateOffice_Click(object sender, RoutedEventArgs e)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var op = SettingsService.Store.CurrentOperator;
            if (!op.CanExecuteActivation && !op.IsAdmin)
            {
                Dialogs.Info(Window.GetWindow(this), "Office Activation", "Only authorized administrators can trigger license activation (software.activation.execute required).");
                return;
            }

            ActivateOfficeBtn.IsEnabled = false;
            ActivateOfficeBtn.Content = "Activating…";
            try
            {
                var result = await _software.ActivateOfficeAsync(op, visible: true);
                string passFail = result.Success ? "PASS" : "FAIL";

                // Persist as BBTech Software Record (OperatorId, DeviceId, timestamp, action)
                DashboardGuard.TrySave(this, () => _mgr.RecordDepartmentTest("SoftwareOfficeActivation", "Microsoft Office Activation", passFail, "Software",
                    string.Format("Exit code: {0} • {1}", result.ExitCode, result.Details)));


                Dialogs.Info(Window.GetWindow(this), "Office Activation", string.Format("Office Activation Result: {0}\nExit Code: {1}\n{2}", passFail, result.ExitCode, result.Details));
            }
            catch (Exception ex)
            {
                AppLog.Error("Office activation error", ex);
                Dialogs.Info(Window.GetWindow(this), "Office Activation", "Activation error: " + ex.Message);
            }
            finally
            {
                ActivateOfficeBtn.IsEnabled = true;
                ActivateOfficeBtn.Content = "Activate";
                await RefreshSoftwareStatusAsync();
            }
        }

        private async void CheckWindowsActivation_Click(object sender, RoutedEventArgs e)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var op = SettingsService.Store.CurrentOperator;
            if (!op.CanCheckActivation && !op.IsAdmin)
            {
                Dialogs.Info(Window.GetWindow(this), "Windows Activation", "You do not have permission to check Windows activation (software.activation.check required).");
                return;
            }

            var act = _software.CheckWindowsActivation(op);
            if (!act.Determinable)
            {
                await RefreshSoftwareStatusAsync();
                Dialogs.Info(Window.GetWindow(this), "Windows activation", act.LicenseStatus + ".\n" + act.Details);
                return;
            }
            string passFail = act.IsActivated ? "PASS" : "FAIL";

            // Persist as BBTech Software Record (OperatorId, DeviceId, timestamp, action)
            DashboardGuard.TrySave(this, () => _mgr.RecordDepartmentTest("SoftwareWindowsActivation", "Windows Activation", passFail, "Software", act.Details ?? act.LicenseStatus));

            await RefreshSoftwareStatusAsync();
            Dialogs.Info(Window.GetWindow(this), "Windows Activation Check", act.IsActivated ? act.ProductName + " is activated." : act.ProductName + " is not activated (" + act.LicenseStatus + ").");
        }

        private async void ActivateWindows_Click(object sender, RoutedEventArgs e)
        {
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var op = SettingsService.Store.CurrentOperator;
            if (!op.CanExecuteActivation && !op.IsAdmin)
            {
                Dialogs.Info(Window.GetWindow(this), "Windows Activation", "Only authorized administrators can trigger license activation (software.activation.execute required).");
                return;
            }

            ActivateWindowsBtn.IsEnabled = false;
            ActivateWindowsBtn.Content = "Activating…";
            try
            {
                var result = await _software.ActivateWindowsAsync(op, visible: true);
                string passFail = result.Success ? "PASS" : "FAIL";

                // Persist as BBTech Software Record (OperatorId, DeviceId, timestamp, action)
                DashboardGuard.TrySave(this, () => _mgr.RecordDepartmentTest("SoftwareWindowsActivation", "Windows Activation", passFail, "Software",
                    string.Format("Exit code: {0} • {1}", result.ExitCode, result.Details)));


                Dialogs.Info(Window.GetWindow(this), "Windows Activation", string.Format("Windows Activation Result: {0}\nExit Code: {1}\n{2}", passFail, result.ExitCode, result.Details));
            }
            catch (Exception ex)
            {
                AppLog.Error("Windows activation error", ex);
                Dialogs.Info(Window.GetWindow(this), "Windows Activation", "Activation error: " + ex.Message);
            }
            finally
            {
                ActivateWindowsBtn.IsEnabled = true;
                ActivateWindowsBtn.Content = "Activate";
                await RefreshSoftwareStatusAsync();
            }
        }

        /// <summary>Ends this Software inspection: who did it is chosen, and Software shows its own state from then on.</summary>
        private void SaveInspection_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this);
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            var performedBy = FinishInspection.Ask(owner);
            if (performedBy == null) return;   // went back: nothing is saved
            if (!DashboardGuard.TrySave(this, () => _mgr.SaveSoftwareInspection(performedBy))) return;
            RefreshResults();
            var software = _mgr.LatestInspection().Software;
            Dialogs.Info(owner, "Software inspection saved", "Software: " + software.Label + (software.Result == "INCOMPLETE" ? " (required checks are still missing)" : "") + ".\nPerformed by " + performedBy.Employee.Name +
                ".\nHardware and QC keep their own state.");
            _shell.InspectionFinished();
        }
    }
}
