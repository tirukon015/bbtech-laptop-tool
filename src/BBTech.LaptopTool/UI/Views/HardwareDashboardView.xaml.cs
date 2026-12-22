using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Components;

namespace BBTech.LaptopTool.UI.Views
{
    public partial class HardwareDashboardView : UserControl, IReloadable
    {
        private readonly MainWindow _shell;
        private readonly InspectionManager _mgr = new InspectionManager();
        private readonly LifecyclePanel _life;
        private readonly TestsToolbar _bar;
        private readonly bool _advancedVisible;
        /// <summary>The main list (required tests and the selection) and the tests left under Advanced testing. Built again when the selection changes.</summary>
        private TestList _tests, _advanced;
        private bool _busy;

        /// <summary>Why results cannot be saved for this laptop (null when they can).</summary>
        private string _saveBlocked = "Laptop detection has not finished yet.";

        private static TestEntry T(HardwareTest kind, string title, string description) => new TestEntry { Kind = kind, Title = title, Description = description };

        // The six default tests first (TestCatalog.RequiredTests), then Advanced testing: Camera, Microphone, Speaker,
        // Network and Ports first, then the other diagnostics.
        private static readonly List<TestEntry> Tests = new List<TestEntry>
        {
            T(HardwareTest.Keyboard, "Keyboard", "Press every key once"),
            T(HardwareTest.Touchpad, "Touchpad", "Movement, clicks and scrolling"),
            T(HardwareTest.Display, "Display", "Dead pixels, lines and backlight"),
            T(HardwareTest.ScreenColour, "Screen Colour", "Colour, evenness and banding"),
            T(HardwareTest.Battery, "Battery Health", "Measured health, wear and cycles"),
            T(HardwareTest.Storage, "SSD Health", "Health and wear of the system drive"),
            T(HardwareTest.Camera, "Camera", "Webcam picture"),
            T(HardwareTest.Microphone, "Microphone", "Voice input and recording"),
            T(HardwareTest.Speaker, "Speaker", "Left and right sound"),
            T(HardwareTest.WiFi, "Network", "Wi-Fi adapter and nearby networks"),
            T(HardwareTest.Usb, "Ports", "USB ports"),
            T(HardwareTest.Ram, "RAM", "Capacity, speed and slots"),
            T(HardwareTest.Headphone, "Headphone", "Headphone jack, left and right"),
            T(HardwareTest.Bluetooth, "Bluetooth", "Radio and nearby devices"),
            T(HardwareTest.Mouse, "Mouse", "External mouse and buttons"),
            T(HardwareTest.PhysicalInspection, "Physical Inspection", "Body, hinges, ports and screws"),
            T(HardwareTest.OtherInspection, "Other Inspection", "Anything else worth recording"),
        };
        /// <summary>2.16: the same tests, for the Final Testing screen (same titles, icons and test windows).</summary>
        internal static IReadOnlyList<TestEntry> AllTests => Tests;
        private static readonly List<TestEntry> Defaults = Tests.Where(t => TestCatalog.IsRequired(t.Kind)).ToList();
        private static readonly List<TestEntry> Advanced = Tests.Where(t => !TestCatalog.IsRequired(t.Kind)).ToList();

        /// <summary>The configuration this USB received from the bbtech Inspection Hub (null = defaults).</summary>
        private static Dictionary<string, object> RemoteConfig()
        {
            try { return PlatformRecordService.Store.ReadConfig()?.Settings; }
            catch (Exception ex) { AppLog.Warn("Remote configuration unreadable; defaults apply", ex); return null; }
        }

        public HardwareDashboardView(MainWindow shell)
        {
            InitializeComponent();
            _shell = shell;
            LifecycleHost.Content = _life = new LifecyclePanel(_mgr, Departments.Hardware, RefreshResults);
            // The Hub decides whether the optional tests are offered at all; when it hides them, only the required tests
            // and tests created on the laptop can be selected.
            _advancedVisible = BBTech.Core.Records.RemoteSettings.Bool(RemoteConfig(), BBTech.Core.Records.RemoteSettings.AdvancedTestsVisible);
            ToolbarHost.Content = _bar = new TestsToolbar(this, shell, _mgr, Departments.Hardware, Defaults, _advancedVisible ? Advanced : null,
                () => _saveBlocked, RefreshResults, () => AllHistory_Click(this, null));
            RefreshSelection();
            Loaded += async (s, e) => await ReloadAsync();
        }

        /// <summary>The required tests and the optional tests this screen offers, in the order it shows them.</summary>
        public static IReadOnlyList<string> RequiredTestIds => Defaults.Select(t => t.Id).ToList();
        public static IReadOnlyList<string> OptionalTestIds => Advanced.Select(t => t.Id).ToList();

        /// <summary>The ids of the tests in the main list, in order (the required tests, then the selection).</summary>
        public IReadOnlyList<string> ShownTestIds => _tests.Ids;

        /// <summary>Reads the selection again from the laptop's records and shows it. It changes what is shown, never a record.</summary>
        public void RefreshSelection() { _bar.Refresh(); BuildLists(); }

        /// <summary>
        /// 2.14: the main list shows the required tests, the tests added to this inspection and, with "All tests", every
        /// test. What is not in it stays under Advanced testing. A list is only built again when its tests changed.
        /// </summary>
        private void BuildLists()
        {
            var shown = _bar.Shown();
            var rest = _bar.NotShown();
            if (_tests == null || !_tests.Ids.SequenceEqual(shown.Select(t => t.Id)))
                TestsHost.Content = _tests = new TestList(shown, Run, History, removable: _bar.CanRemove, remove: _bar.Remove) { Manager = _mgr };
            if (_advanced == null || !_advanced.Ids.SequenceEqual(rest.Select(t => t.Id)))
                AdvancedHost.Content = _advanced = new TestList(rest, Run, History) { Manager = _mgr };
            AdvancedExpander.Visibility = _advancedVisible && rest.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
                LoadMessage.Text = _saveBlocked == null ? "" : "Results cannot be saved: " + _saveBlocked;
                LoadMessage.Visibility = _saveBlocked == null ? Visibility.Collapsed : Visibility.Visible;
                if (_saveBlocked != null) Dialogs.Info(Window.GetWindow(this), "Results cannot be saved", _saveBlocked);
            }
            catch (Exception ex)
            {
                _saveBlocked = "Laptop detection did not finish. Press Rescan.";
                AppLog.Error("Hardware dashboard initialisation failed", ex);
                LoadMessage.Visibility = Visibility.Visible;
                LoadMessage.Text = "Laptop detection did not finish. Press Rescan above. (" + ex.Message + ")";
            }
            finally { _busy = false; }
        }

        private void RefreshResults()
        {
            _life.Refresh();
            RefreshSelection();
            SummaryText.Text = TestList.Summary(Refresh(_tests), _tests.Ids.Count);
            AdvancedSummary.Text = "Optional, " + Refresh(_advanced).Done + " of " + _advanced.Ids.Count + " done";
            RefreshSaveState();
        }

        private (int Done, int Passed, int Failed, int Other) Refresh(TestList list) =>
            list.Refresh(id => _mgr.GetLatestTestResult(id, Departments.Hardware), id => _mgr.GetTestHistory(id, Departments.Hardware).Count);

        private void Run(TestEntry t) { if (TestRunner.Run(this, _shell, _mgr, _saveBlocked, t, Departments.Hardware)) RefreshResults(); }
        private void History(TestEntry t) => TestRunner.History(this, _mgr, t.Title + " results", new[] { t }, Departments.Hardware, RefreshResults);
        private void AllHistory_Click(object sender, RoutedEventArgs e) =>
            TestRunner.History(this, _mgr, "All Hardware results", Tests.Concat(_mgr.KnownCustomTests(Departments.Hardware).Select(TestEntry.Custom)), Departments.Hardware, RefreshResults);
        private void Export_Click(object sender, RoutedEventArgs e) => TestRunner.Export(this, _mgr, Departments.Hardware);

        private void RefreshSaveState()
        {
            try
            {
                int unsaved = _mgr.CanSave ? _mgr.UnsavedHardwareTests().Count : 0;
                SaveInspectionButton.IsEnabled = unsaved > 0 || _mgr.HasPendingSeal;
                SaveInspectionButton.ToolTip = _mgr.HasPendingSeal && unsaved == 0
                    ? "The last inspection is not yet on the USB. Save again to write it (same inspection)."
                    : unsaved > 0
                    ? unsaved + " test result(s) not yet in a saved inspection. Saving seals them onto the USB."
                    : "Run at least one test first. Saved inspections are on the USB.";
            }
            catch (Exception ex) { AppLog.Warn("Save state not refreshed: " + ex.Message); SaveInspectionButton.IsEnabled = false; }
        }

        /// <summary>Ends this Hardware inspection and seals it onto the USB.</summary>
        private void SaveInspection_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this);
            if (!DashboardGuard.CanStartTest(this, _shell, _saveBlocked)) return;
            if (_mgr.HasPendingSeal && _mgr.UnsavedHardwareTests().Count == 0)
            {
                bool done = _mgr.RetryPendingSeal();
                RefreshSaveState();
                Dialogs.Info(owner, done ? "Inspection saved" : "Inspection not on the USB",
                    done ? "The inspection is now saved on the USB and will be backed up to the bbtech Inspection Hub."
                         : "It still could not be written. Check that the USB is inserted and not full, then press Save again.");
                if (done) _shell.InspectionFinished();
                return;
            }
            var missing = _mgr.MissingDefaultHardwareTests();
            if (missing.Count > 0)
            {
                string names = string.Join(", ", missing.Select(id => Enum.TryParse(id, out HardwareTest k) ? TestText.Name(k) : id));
                if (!BBTech.Core.Records.RemoteSettings.Bool(RemoteConfig(), BBTech.Core.Records.RemoteSettings.AllowIncompleteSave))
                {
                    Dialogs.Info(owner, "Save inspection", "Not run yet: " + names + ".\nThis USB's configuration requires every default test before saving.");
                    return;
                }
                if (Dialogs.Choice(owner, "Save inspection", "Some default tests were not run",
                        "Not run: " + names + ".\nThe inspection will be saved as INCOMPLETE.", "Go back", "Save as incomplete") != 1) return;
            }
            // Finish Inspection: who performed it (from the Hub's employee list), with the department check.
            var performedBy = FinishInspection.Ask(owner);
            if (performedBy == null) return;   // went back: nothing is saved
            BBTech.Core.Records.StoredInspection sealedRecord = null;
            if (!DashboardGuard.TrySave(this, () => sealedRecord = _mgr.SaveHardwareInspection(performedBy))) return;
            RefreshResults();
            if (sealedRecord == null)
            {
                Dialogs.Info(owner, "Inspection not on the USB",
                    "The results are kept in this laptop's history, but the sealed inspection could not be written to the USB. Check that the USB is inserted and not full, then press Save again (the same inspection is written; nothing is lost).");
                RefreshSaveState();
                return;
            }
            var doc = sealedRecord.Record.Document;
            Dialogs.Info(owner, "Inspection saved",
                "Saved on the USB as " + doc.Outcome + ".\nInspection " + sealedRecord.Record.InspectionId + ".\n" +
                "Performed by " + performedBy.Employee.Name + (performedBy.DepartmentMismatch ? " (cross-department, acknowledged)" : "") + ".\n" +
                "It is backed up to the bbtech Inspection Hub at the next sync; the delivery status shows when that has been confirmed.");
            _shell.InspectionFinished();
        }
    }
}
