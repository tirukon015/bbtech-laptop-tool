using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BBTech.Core.Models;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI;
using BBTech.LaptopTool.UI.Components;
using BBTech.LaptopTool.UI.Tests;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.RenderCheck
{
    /// <summary>
    /// Smoke test for Windows: every main screen and test window is opened outside the visible area, drawn once and saved
    /// as a PNG, in light and dark. It finds XAML that only fails when a screen is opened. It records no result, presses no
    /// button and does not prove that any hardware works.
    ///
    /// Usage: BBTech.LaptopTool.RenderCheck.exe [output folder]. Exit code 1 when a screen failed or stayed empty.
    /// </summary>
    internal static class Program
    {
        private static readonly List<string> Failures = new List<string>();
        private static string _current = "start";

        [STAThread]
        private static int Main(string[] args)
        {
            // .NET Framework fixes Application.ResourceAssembly to the program that was started (this one). A domain that
            // was not started from a program leaves it open, so the app's own images and theme can be found.
            var domain = AppDomain.CreateDomain("screens", null, AppDomain.CurrentDomain.SetupInformation);
            domain.SetData("output", Path.GetFullPath(args.Length > 0 ? args[0] : "render-check"));
            domain.SetData("hub", args.Length > 1 ? args[1].TrimEnd('/') : "");
            domain.SetData("exit", 1);
            if (args.Length > 0 && args[0] == "measure") { domain.DoCallBack(MeasureInDomain); return 0; }
            domain.DoCallBack(InDomain);
            return (int)domain.GetData("exit");
        }

        private static void InDomain() => AppDomain.CurrentDomain.SetData("exit", Run((string)AppDomain.CurrentDomain.GetData("output")));

        /// <summary>
        /// Timings on this Windows machine, printed only (never a pass or fail): reading the computer and USB identity,
        /// a full hardware detection (first and second run), and one request to the Inspection Hub on a new connection
        /// against the same request on a connection that is already open. "measure [hub address]".
        /// </summary>
        private static void MeasureInDomain()
        {
            AppPaths.Init();
            AppLog.Init(AppPaths.LogsDir);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // What the start of the program reads before it can open from a saved activation: the volume serial only.
            string volume = MachineIdentity.VolumeSerial;
            long tVolume = sw.ElapsedMilliseconds;
            var saved = BBTech.Core.Records.ActivationPolicy.FromSaved(new BBTech.Core.Records.LocalAuthorization { ConfirmedAtUtc = DateTime.UtcNow.AddHours(-3), UsbVolumeSerial = volume, OfflineDays = 7 }, null, volume, DateTime.UtcNow, "2.12.1");
            Console.WriteLine("MEASURE start from a saved activation: volume serial " + tVolume + " ms, decision " + (sw.ElapsedMilliseconds - tVolume) + " ms -> " + saved.State + (saved.Unconfirmed ? " (not yet confirmed by the Hub)" : ""));
            sw.Restart();
            var computer = MachineIdentity.Computer;
            long tComputer = sw.ElapsedMilliseconds;
            var usb = MachineIdentity.Usb;
            Console.WriteLine("MEASURE identity: computer " + tComputer + " ms, usb " + (sw.ElapsedMilliseconds - tComputer) + " ms, total " + sw.ElapsedMilliseconds + " ms (usb fields: " + string.Join(",", usb.Keys.OrderBy(k => k)) + "; volume serial " + (string.IsNullOrEmpty(volume) ? "none" : "read") + ")");
            // The USB evidence must be exactly what versions up to 2.12.0 sent: the Hub compares it.
            var old = MachineIdentity.UsbByAssociation();
            bool same = old.Count == usb.Count && old.All(kv => usb.TryGetValue(kv.Key, out object v) && Equals(v, kv.Value));
            Console.WriteLine("MEASURE usb evidence, new way against the 2.12.0 way: " + (same ? "IDENTICAL" : "DIFFERENT: " + string.Join(",", old.Keys.Union(usb.Keys).Where(k => !old.ContainsKey(k) || !usb.ContainsKey(k) || !Equals(old[k], usb[k])))) + " (" + usb.Count + " fields)");
            if (!same) Environment.ExitCode = 3;
            for (int run = 1; run <= 3; run++)
            {
                BBTech.LaptopTool.Detect.HardwareCache.Clear();
                sw.Restart();
                long first = -1;
                var progress = new SyncProgress(t => { if (first < 0) first = sw.ElapsedMilliseconds; });
                var r = BBTech.LaptopTool.Detect.HardwareDetector.DetectAsync(progress).GetAwaiter().GetResult();
                Console.WriteLine("MEASURE detection run " + run + ": " + sw.ElapsedMilliseconds + " ms (brand " + (string.IsNullOrEmpty(r.Brand) ? "-" : "read") + ", cpu " + (string.IsNullOrEmpty(r.Cpu) ? "-" : "read") + ", ram " + r.Ram + ", drives " + r.StorageDevices.Count + ", warnings " + r.Warnings.Count + ")");
                if (run == 1)
                {
                    // 2.13: what this Windows machine really reports (a build machine is virtual, so "not reported" is expected for some).
                    Console.WriteLine("MEASURE hardware memory: " + r.Ram + ", modules [" + BBTech.Core.Parsing.HardwareFacts.ModulesLabel(r.Memory) + "], generation [" + BBTech.Core.Parsing.HardwareFacts.MemoryGenerationOf(r.Memory) + "], slots " + BBTech.Core.Parsing.HardwareFacts.SlotsLabel(r.Memory) + ", empty " + (r.Memory.EmptySlots.HasValue ? r.Memory.EmptySlots.Value.ToString() : "not reported"));
                    foreach (var m in r.Memory.Modules) Console.WriteLine("MEASURE hardware module: " + (m.CapacityBytes >> 20) + " MB, type [" + m.Type + "], speed " + BBTech.Core.Parsing.HardwareFacts.SpeedLabel(m) + ", maker " + (m.Manufacturer.Length > 0 ? "read" : "-") + ", slot " + (m.Slot.Length > 0 ? "read" : "-"));
                    foreach (var d in r.StorageDevices) Console.WriteLine("MEASURE hardware drive: " + d.CapacityLabel + ", media [" + d.MediaType + "], bus [" + d.BusType + "], interface [" + d.Interface + "], kind [" + d.Kind + "], maker " + (d.Manufacturer.Length > 0 ? "[" + d.Manufacturer + "]" : "-") + ", external " + d.IsExternal);
                    Console.WriteLine("MEASURE hardware drives inside: " + BBTech.Core.Parsing.HardwareFacts.InternalDriveCount(r.StorageDevices) + ", summary [" + r.Storage + "]");
                }
            }
            try
            {
                foreach (var line in File.ReadAllLines(AppLog.LogFilePath).Where(l => l.Contains("[Timing]") || l.Contains("Detection finished") || l.Contains("[Start]")))
                    Console.WriteLine("MEASURE log: " + line.Substring(Math.Min(line.Length, 24)));
            }
            catch (Exception ex) { Console.WriteLine("MEASURE log not read: " + ex.Message); }

            string hub = (string)AppDomain.CurrentDomain.GetData("hub");
            if (string.IsNullOrEmpty(hub)) return;
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            Func<System.Net.Http.HttpClient, long> one = c => { var t = System.Diagnostics.Stopwatch.StartNew(); using (var resp = c.GetAsync(hub + "/health").GetAwaiter().GetResult()) resp.Content.ReadAsStringAsync().GetAwaiter().GetResult(); return t.ElapsedMilliseconds; };
            var fresh = new List<long>(); var reused = new List<long>();
            for (int i = 0; i < 6; i++) using (var c = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler(), true)) { c.DefaultRequestHeaders.ConnectionClose = true; fresh.Add(one(c)); }
            using (var c = new System.Net.Http.HttpClient()) { one(c); for (int i = 0; i < 6; i++) reused.Add(one(c)); }
            Console.WriteLine("MEASURE hub request, new connection each time (ms): " + string.Join(", ", fresh) + "  median " + fresh.OrderBy(x => x).ElementAt(fresh.Count / 2));
            Console.WriteLine("MEASURE hub request, connection kept open (ms): " + string.Join(", ", reused) + "  median " + reused.OrderBy(x => x).ElementAt(reused.Count / 2));
        }

        private sealed class SyncProgress : IProgress<string>
        {
            private readonly Action<string> _a;
            public SyncProgress(Action<string> a) { _a = a; }
            public void Report(string value) => _a(value);
        }

        private static int Run(string output)
        {
            Directory.CreateDirectory(output);
            Watch(Thread.CurrentThread);

            Application.ResourceAssembly = typeof(App).Assembly;   // the screens' images and theme are in the app, not in this program
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;   // after InitializeComponent, which sets its own
            app.DispatcherUnhandledException += (s, e) => { Fail(e.Exception); e.Handled = true; };
            AppPaths.Init();
            AppLog.Init(AppPaths.LogsDir);

            foreach (var theme in new[] { ThemeManager.Light, ThemeManager.Dark })
            {
                ThemeManager.Apply(app, theme);
                if (ThemeManager.IsDarkActive != (theme == ThemeManager.Dark)) Failures.Add("theme " + theme + " was not applied");
                string folder = Path.Combine(output, theme.ToLowerInvariant());
                Directory.CreateDirectory(folder);
                Screens(folder);
            }

            try { QcPassRefusal(); } catch (Exception ex) { _current = "QC PASS refusal"; Fail(ex); }
            try { TouchpadAdvancedIsOptional(); } catch (Exception ex) { _current = "touchpad test"; Fail(ex); }
            try { AddingAndRemovingTestsKeepsResults(); } catch (Exception ex) { _current = "test selection"; Fail(ex); }

            Console.WriteLine(Failures.Count == 0 ? "All screens were drawn: " + output : Failures.Count + " problem(s):\n" + string.Join("\n", Failures));
            return Failures.Count == 0 ? 0 : 1;
        }

        /// <summary>
        /// The program's own QC PASS refusal, run for real on Windows: the Finish flow with the approvers and the employee
        /// list as the program reads them from its data folder, then the save itself. An employee who is not a QC approver
        /// is told why, cannot go on, and the save is refused even when the dialog is bypassed.
        /// </summary>
        private static void QcPassRefusal()
        {
            string root = PlatformRecordService.Root;
            string directoryFile = Path.Combine(root, BBTech.Core.Records.UsbRecordStore.DirectoryFile), approversFile = Path.Combine(root, BBTech.Core.Records.QcApprovers.FileName);
            if (File.Exists(directoryFile) || File.Exists(approversFile)) { Failures.Add("QC PASS refusal: not checked, this data folder already holds an employee list"); return; }
            try
            {
                var qc = new BBTech.Core.Records.DirectoryDepartment { Code = "QC", Name = "QC", Workflow = BBTech.Core.Records.DepartmentWorkflow.Qc };
                var dir = new BBTech.Core.Records.StaffDirectory
                {
                    Departments = { new BBTech.Core.Records.DirectoryDepartment { Code = "Hardware", Name = "Hardware", Workflow = BBTech.Core.Records.DepartmentWorkflow.Hardware }, qc },
                    Employees =
                    {
                        new BBTech.Core.Records.DirectoryEmployee { EmployeeId = "S1", Ref = "sample-1", Name = "Sample Employee A", Departments = { "Hardware" } },
                        new BBTech.Core.Records.DirectoryEmployee { EmployeeId = "S2", Ref = "sample-2", Name = "Sample Employee B", Departments = { "QC" } },
                    },
                };
                PlatformRecordService.Store.WriteDirectory(dir);
                BBTech.Core.Records.QcApprovers.FromHubList(new[] { "sample-2" }).Save(root);

                var staff = PlatformRecordService.Staff; var approvers = PlatformRecordService.QcApprovers;
                var notApprover = staff.Employee("S1"); var approver = staff.Employee("S2");
                void Check(bool ok, string what) { if (!ok) Failures.Add("QC PASS refusal: " + what); }
                Check(notApprover != null && approver != null, "the employee list was not read back");

                var said = new List<string>();
                var picks = new Queue<BBTech.Core.Records.DirectoryEmployee>(new[] { notApprover, null });
                var refused = BBTech.Core.Records.FinishFlow.Decide(staff, staff.Department("QC"), approvers, true, () => picks.Dequeue(), (t, m) => said.Add(m), (t, m) => true);
                Check(refused == null, "an employee who is not a QC approver was accepted in the Finish flow");
                Check(said.Count == 1 && said[0].Contains("not authorised") && said[0].Contains("Sample Employee B"), "the refusal message is missing or does not name who may record QC PASS");

                picks = new Queue<BBTech.Core.Records.DirectoryEmployee>(new[] { approver });
                Check(BBTech.Core.Records.FinishFlow.Decide(staff, staff.Department("QC"), approvers, true, () => picks.Dequeue(), (t, m) => said.Add(m), (t, m) => true)?.Employee?.EmployeeId == "S2",
                    "the QC approver was not accepted");

                // The save itself refuses too, whatever the dialog did.
                var mgr = new InspectionManager();
                var forged = BBTech.Core.Records.FinishAttribution.Create(staff, staff.Department("QC"), notApprover, true, DateTime.UtcNow);   // as if the dialog had let them through
                bool thrown = false;
                try { mgr.RecordQcDecision("PASS", "", forged); }
                catch (UnauthorizedAccessException ex) { thrown = ex.Message.Contains("not authorised"); }
                catch (Exception ex) { Failures.Add("QC PASS refusal: the save failed in another way: " + ex.GetType().Name + ": " + ex.Message); thrown = true; }
                Check(thrown, "the save accepted a QC PASS from an employee who is not a QC approver");
                Console.WriteLine("QC PASS refusal: checked (Finish flow and save).");
            }
            finally
            {
                foreach (string f in new[] { directoryFile, approversFile }) { try { File.Delete(f); } catch (IOException) { } }
            }
        }

        /// <summary>
        /// 2.13, on the real controls: the touchpad test every department opens is the simple one, it never refuses a
        /// result because Advanced Mouse Testing was left out, and an advanced window that was only opened notes nothing.
        /// </summary>
        private static void TouchpadAdvancedIsOptional()
        {
            void Check(bool ok, string what) { if (!ok) Failures.Add("Touchpad test: " + what); }
            foreach (var kind in new[] { HardwareTest.Touchpad, HardwareTest.SoftwareTouchpad })
            {
                var panel = TestPanelFactory.Create(kind);
                Check(panel is BBTech.LaptopTool.UI.Tests.TouchpadTestPanel, kind + " does not open the simple touchpad test");
                foreach (TestState state in Enum.GetValues(typeof(TestState)))
                    Check(panel.BlockedReason(state) == null, kind + ": the result " + state + " is refused although nothing is required: " + panel.BlockedReason(state));
                Check((panel.Notes ?? "").IndexOf("advanced", StringComparison.OrdinalIgnoreCase) < 0, kind + ": the note mentions advanced testing although it was never opened");
                Check((panel.Notes ?? "").IndexOf("fail", StringComparison.OrdinalIgnoreCase) < 0, kind + ": the note of an untouched test says something failed");
            }
            var advanced = new BBTech.LaptopTool.UI.Tests.AdvancedTouchpadPanel();
            Check(!advanced.AnythingDone, "an advanced window that was only opened claims something was done");
            var window = new TestHostWindow("Advanced Mouse Testing", advanced, "Back to the touchpad test");
            Check(window.Outcome == null, "the advanced window has a result before anything happened");
            window.Close();
            Check(window.Outcome == null, "closing the advanced window recorded a result");
            Console.WriteLine("Touchpad test: checked (simple test by default, advanced testing optional).");
        }

        /// <summary>
        /// 2.14, on the real Hardware screen: a test added with "Add More Tests" and a test created with "Add New Test"
        /// become tiles, "All tests" shows every test, taking a test out of the selection only hides its tile, a required
        /// test is never hidden, and no record is changed or lost on the way. The selection is read from made-up records
        /// (nothing is saved to this computer's store).
        /// </summary>
        private static void AddingAndRemovingTestsKeepsResults()
        {
            void Check(bool ok, string what) { if (!ok) Failures.Add("Test selection: " + what); }
            var records = SampleReview("FC", false);
            string Stored() => string.Join("\n", records.Select(r => Encoding.UTF8.GetString(BBTech.Core.Storage.Json.ToBytes(r))));
            int n = 0;
            void Add(string id, string name, string status, string comment, string details) => records.Add(new BBTech.Core.Storage.TestResultRecord
            {
                TestResultId = "sel" + n++, DeviceId = "sample", Department = Departments.Hardware, TestId = id, TestName = name, Status = status, Comment = comment, Details = details,
                CompletedAt = new DateTime(2026, 12, 19, 9, 0, 0).AddMinutes(n), OperatorName = "Hardware",
            });
            void Select(TestSelection s) => Add(LifecycleEvents.TestSelection, TestSelections.RecordName, "PASS", s.Summary(), s.ToDetails());
            var shell = new MainWindow();
            try
            {
                InspectionManager.PreviewHistory = () => records;
                var view = new HardwareDashboardView(shell);
                var required = HardwareDashboardView.RequiredTestIds.ToList();
                var optional = HardwareDashboardView.OptionalTestIds.ToList();
                Check(view.ShownTestIds.SequenceEqual(required), "without a selection the main list is not the required tests: " + string.Join(", ", view.ShownTestIds));
                if (optional.Count == 0) { Check(false, "the catalog has no optional test to add"); return; }
                string extra = optional[0], custom = CustomTests.IdFor("Hinge cover");

                // Add More Tests + Add New Test, then a result for each.
                var selection = TestSelections.Current(records, Departments.Hardware).With(new[] { extra, custom });
                Select(selection); view.RefreshSelection();
                Check(view.ShownTestIds.SequenceEqual(required.Concat(new[] { extra, custom })), "the added tests are not tiles after the required ones: " + string.Join(", ", view.ShownTestIds));
                Add(extra, QcGate.Label(extra), "FAIL", "Recorded before the test was removed", InspectionSessions.StampTester(null, extra, "Sample Employee A", "BBE-0001", Departments.Hardware));
                Add(custom, CustomTests.Title(custom), "PASS", "Both covers present", InspectionSessions.StampTester(null, custom, "Sample Employee B", "BBE-0002", Departments.Hardware));
                string before = Stored(); int count = records.Count;

                // Remove from selection: the tiles go, every record stays as it was, and the required tests stay.
                selection = selection.Without(extra, required, optional).Without(custom, required, optional);
                Check(ReferenceEquals(selection, selection.Without(required[0], required, optional)), "a required test could be removed");
                Select(selection); view.RefreshSelection();
                Check(view.ShownTestIds.SequenceEqual(required), "removed tests are still tiles: " + string.Join(", ", view.ShownTestIds));
                Check(Stored().StartsWith(before, StringComparison.Ordinal), "a record changed when tests were removed from the selection");
                Check(records.Count == count + 1, "removing tests did not add exactly one selection record");
                Check(records.Any(r => r.TestId == extra && r.Status == "FAIL" && r.Comment == "Recorded before the test was removed"), "the result of the removed test is gone");
                Check(TesterAttribution.For(records.Last(r => r.TestId == custom), records).Name == "Sample Employee B", "the tester of the removed custom test is no longer named");
                Check(TestSelections.KnownCustomTests(records, Departments.Hardware).Contains(custom), "the custom test cannot be added again");

                // All tests, and back.
                Select(selection.WithMode(TestMode.AllTests)); view.RefreshSelection();
                Check(view.ShownTestIds.SequenceEqual(required.Concat(optional)), "All tests does not show every test: " + string.Join(", ", view.ShownTestIds));
                Select(TestSelections.Current(records, Departments.Hardware).WithMode(TestMode.Required)); view.RefreshSelection();
                Check(view.ShownTestIds.SequenceEqual(required), "Required does not go back to the required tests");
                Check(Stored().StartsWith(before, StringComparison.Ordinal), "a record changed when the mode was switched");
                Console.WriteLine("Test selection: checked (add, add new, remove and All tests on the Hardware screen; results kept).");
            }
            finally { InspectionManager.PreviewHistory = null; shell.Close(); }
        }

        private static int _drawn;

        /// <summary>A screen that never becomes idle would hang the check: says where it is stuck, then gives up.</summary>
        private static void Watch(Thread ui)
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    int before = _drawn;
                    Thread.Sleep(30000);
                    if (_drawn != before) continue;
                    for (int i = 0; i < 3; i++)
                    {
                        string stack;
#pragma warning disable 618 // the only way to see another thread's stack on .NET Framework; the process ends right after
                        try { ui.Suspend(); try { stack = new System.Diagnostics.StackTrace(ui, true).ToString(); } finally { ui.Resume(); } }
                        catch (Exception ex) { stack = ex.Message; }
#pragma warning restore 618
                        Console.WriteLine("STUCK at " + _current + ":\n" + stack);
                        Thread.Sleep(1000);
                    }
                    Console.Out.Flush();
                    Environment.Exit(3);
                }
            }) { IsBackground = true };
            t.Start();
        }

        private static void Screens(string folder)
        {
            var shell = new MainWindow();
            Draw(folder, "main", () => shell, 1240, 820);
            var views = new Dictionary<string, Func<UIElement>>
            {
                ["start"] = () => new StartView(shell),
                ["start-test"] = () => new StartView(shell, StartPage.Test),
                ["start-general"] = () => new StartView(shell, StartPage.General),
                ["start-departments"] = () => new StartView(shell, StartPage.Departments),
                ["hardware"] = () => new HardwareDashboardView(shell),
                ["qc"] = () => new QcDashboardView(shell),
                ["software"] = () => new SoftwareDashboardView(shell),
                ["checklist"] = () => new ChecklistView(shell),
                ["detect"] = () => new DetectView(),
                ["ecommerce"] = () => new EcommerceDashboardView(shell),
                ["wifi"] = () => new WifiView(),
                ["overview"] = () => new OverviewPanel(() => System.Threading.Tasks.Task.CompletedTask),
            };
            foreach (var v in views) Draw(folder, v.Key, () => Host(v.Value()), 1240, 820);
            // The same screens inside the real window (top bar, Back, specification strip), as the employee sees them.
            // DETECT is shown with a made-up sample laptop, so the layout can be judged with realistic values.
            DetectionSession.Set(Sample());
            var shown = new List<(string Name, string Key, string Title, Func<UserControl> View)>
            {
                ("1-home", "start", "Home", () => new StartView(shell)),
                ("2-detect", "detect", "DETECT", () => { var v = new DetectView(); v.ShowSample(Sample(), false); return v; }),
                ("3-test", "start", "TEST", () => new StartView(shell, StartPage.Test)),
                ("3b-general-testing", "start", "General Testing", () => new StartView(shell, StartPage.General)),
                ("3c-departmental-testing", "start", "Departmental Testing", () => new StartView(shell, StartPage.Departments)),
                ("4-hardware-testing", "hardware", "Hardware Testing", () => new HardwareDashboardView(shell)),
                ("5-software-testing", "software", "Software Testing", () => new SoftwareDashboardView(shell)),
                ("6-qc", "qc", "QC", () => new QcDashboardView(shell)),
                ("7-detect-details", "detect", "DETECT", () => { var v = new DetectView(); v.ShowSample(Sample(), true); return v; }),
                ("7b-detect-no-itms-permission", "detect", "DETECT", () => { var v = new DetectView(); v.ShowSample(Sample(), false, itmsNotEnabled: true); return v; }),
                ("9-ecommerce", "ecommerce", "E-Commerce", () => new EcommerceDashboardView(shell)),
                ("10-general-hardware-checks", "checklist", "General Testing: hardware checks", () => new ChecklistView(shell)),
            };
            foreach (var v in shown)
            {
                try { shell.Preview(v.Key, v.Title, v.View()); } catch (Exception ex) { _current = Path.GetFileName(folder) + "/screen-" + v.Name; Fail(ex); continue; }
                Draw(folder, "screen-" + v.Name, () => shell, 1366, v.Name.StartsWith("7") ? 1500 : 860);
            }
            Draw(folder, "screen-8-inspection-history", () => SampleHistory(), 0, 0);
            shell.Preview("start", "Home", new StartView(shell));
            Draw(folder, "screen-1-home-1366x768-at-125", () => shell, 1092, 580);
            shell.Preview("hardware", "Hardware Testing", new HardwareDashboardView(shell));
            Draw(folder, "screen-4-hardware-testing-1366x768-at-125", () => shell, 1092, 580);

            Draw(folder, "hardware-1366x768-at-125", () => Host(new HardwareDashboardView(shell)), 1092, 580);
            Draw(folder, "about", () => new AboutWindow(), 0, 0);
            Draw(folder, "qr", () => new QrCodeWindow(new DetectionResult()), 0, 0);
            Draw(folder, "qr-2-sample", () => new QrCodeWindow(Sample(), null, "No saved inspection for this laptop yet. This code carries detection data only, under a temporary id."), 0, 0);
            Draw(folder, "itms-send", () => new ItmsSendWindow(new DetectionResult()), 0, 0);
            // The Send to ITMS window in each state, from sample values (no Hub, no ITMS, nothing sent).
            var test = SampleItms("House Test", "test", true);
            var received = new BBTech.Core.Integration.ItmsOutboxEntry { RequestId = "e847bc4e-d81e-482f-9be5-0320adb84e74", State = BBTech.Core.Integration.ItmsOutboxState.Received, Attempts = 1, Receipt = "Request #1045",
                LastAttemptUtc = new DateTime(2026, 12, 21, 7, 3, 0, DateTimeKind.Utc), ReceivedUtc = new DateTime(2026, 12, 21, 7, 3, 0, DateTimeKind.Utc), Profile = "house-test", Environment = "test", ProfileName = "House Test" };
            var waiting = new BBTech.Core.Integration.ItmsOutboxEntry { RequestId = "e847bc4e-d81e-482f-9be5-0320adb84e74", Attempts = 2, LastCategory = "NETWORK_ERROR", LastMessage = "ITMS could not be reached. Check the internet connection and try again.",
                LastAttemptUtc = new DateTime(2026, 12, 21, 7, 3, 0, DateTimeKind.Utc), NextAttemptUtc = new DateTime(2026, 12, 21, 7, 8, 0, DateTimeKind.Utc), Profile = "house-test", Environment = "test", ProfileName = "House Test" };
            var rejected = new BBTech.Core.Integration.ItmsOutboxEntry { RequestId = "e847bc4e-d81e-482f-9be5-0320adb84e74", State = BBTech.Core.Integration.ItmsOutboxState.Rejected, Attempts = 1, LastCategory = "VALIDATION", LastMessage = "ITMS did not accept the serial number.",
                LastAttemptUtc = new DateTime(2026, 12, 21, 7, 3, 0, DateTimeKind.Utc), Profile = "house-test", Environment = "test", ProfileName = "House Test" };
            Draw(folder, "itms-send-1-ready", () => ItmsSendWindow.ForPreview(Sample(), test, null, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-2-sending", () => ItmsSendWindow.ForPreview(Sample(), test, null, "BBT-USB-0012", 2), 0, 0);
            Draw(folder, "itms-send-3-received", () => ItmsSendWindow.ForPreview(Sample(), test, received, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-4-waiting", () => ItmsSendWindow.ForPreview(Sample(), test, waiting, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-5-rejected", () => ItmsSendWindow.ForPreview(Sample(), test, rejected, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-6-production", () => ItmsSendWindow.ForPreview(Sample(), SampleItms("Own Server Production", "production", true), null, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-7-not-assigned", () => ItmsSendWindow.ForPreview(Sample(), SampleItms("", "", false), null, "BBT-USB-0012"), 0, 0);
            Draw(folder, "itms-send-8-narrow", () => ItmsSendWindow.ForPreview(Sample(), test, received, "BBT-USB-0012"), 440, 700);
            try { FinalTestingScreens(folder, shell, test); } catch (Exception ex) { _current = Path.GetFileName(folder) + "/final-testing"; Fail(ex); }
            // The two activation results are recorded with buttons on the Software screen; they have no test window.
            foreach (HardwareTest kind in Enum.GetValues(typeof(HardwareTest)).Cast<HardwareTest>().Where(k => k != HardwareTest.SoftwareOfficeActivation && k != HardwareTest.SoftwareWindowsActivation))
                Draw(folder, "test-" + kind.ToString().ToLowerInvariant(), () => new TestHostWindow(new TestItem(kind, TestText.Name(kind)), TestPanelFactory.Create(kind)), 1120, 720);
            // 2.13: the optional Advanced Mouse Testing window (no result buttons, one button back to the touchpad test).
            Draw(folder, "test-touchpad-advanced", () => new TestHostWindow("Advanced Mouse Testing", new BBTech.LaptopTool.UI.Tests.AdvancedTouchpadPanel(), "Back to the touchpad test"), 1120, 720);

            // 2.13: the department screens with a made-up laptop in the middle of its QC review, so every state colour and
            // the sales channel can be looked at: not chosen, FC, SHP, after QC PASS, and on a small laptop screen.
            try
            {
                foreach (var state in new[] { ("pending", (string)null, false), ("fc", "FC", false), ("shp", "SHP", false), ("passed-fc", "FC", true) })
                {
                    var records = SampleReview(state.Item2, state.Item3);
                    InspectionManager.PreviewHistory = () => records;
                    shell.Preview("qc", "QC", new QcDashboardView(shell));
                    Draw(folder, "review-qc-" + state.Item1, () => shell, 1366, 860);
                    if (state.Item1 != "fc") continue;
                    // 2.14: the overview is minimal by default; the same screen with it opened (the choice is a setting).
                    SettingsService.Store.Settings.InspectionCollapsed = false;
                    shell.Preview("qc", "QC", new QcDashboardView(shell));
                    Draw(folder, "review-qc-fc-expanded", () => shell, 1366, 860);
                    Draw(folder, "review-qc-fc-expanded-narrow", () => shell, 860, 700);
                    SettingsService.Store.Settings.InspectionCollapsed = null;
                    shell.Preview("qc", "QC", new QcDashboardView(shell));
                    Draw(folder, "review-qc-fc-tall", () => shell, 1366, 2100);
                    Draw(folder, "review-qc-fc-1366x768-at-125", () => shell, 1092, 580);
                    Draw(folder, "review-qc-fc-narrow", () => shell, 860, 700);
                    shell.Preview("hardware", "Hardware Testing", new HardwareDashboardView(shell));
                    Draw(folder, "review-hardware", () => shell, 1366, 1500);
                    Draw(folder, "review-hardware-narrow", () => shell, 860, 1500);   // 2.14: the tests toolbar wraps
                    // 2.14: the same laptop with "All tests", a test added on the laptop and two testers named on their results.
                    var withSelection = SampleSelection(records);
                    InspectionManager.PreviewHistory = () => withSelection;
                    shell.Preview("hardware", "Hardware Testing", new HardwareDashboardView(shell));
                    Draw(folder, "review-hardware-all-tests", () => shell, 1366, 1900);
                    Draw(folder, "selected-tests-window", () => SampleSelectedTests(withSelection), 0, 0);
                    Draw(folder, "selected-tests-window-narrow", () => SampleSelectedTests(withSelection), 580, 640);
                    InspectionManager.PreviewHistory = () => records;
                    shell.Preview("software", "Software Testing", new SoftwareDashboardView(shell));
                    Draw(folder, "review-software", () => shell, 1366, 1500);
                    shell.Preview("ecommerce", "E-Commerce", new EcommerceDashboardView(shell));
                    Draw(folder, "review-ecommerce", () => shell, 1366, 860);
                }
            }
            finally { InspectionManager.PreviewHistory = null; }
            shell.Close();
        }

        /// <summary>
        /// 2.15 "Final Testing before delivery" in each state, from made-up ITMS answers (no Hub, no ITMS, nothing saved):
        /// finding the laptop, a serial that does not match, several matches, the checklist, waiting for approval,
        /// ready for shipment, a shipment ITMS has not confirmed, shipped, and the Update Existing Laptop window. 2.16: an ITMS
        /// that was not updated, the Mark as Sold request (offered, waiting, open), a tester outside the E-Commerce team and
        /// the window where that employee types their name.
        /// </summary>
        private static void FinalTestingScreens(string folder, MainWindow shell, BBTech.Core.Integration.ItmsAuthorization itms)
        {
            const string device = "0b5c2c8e-5a0e-4f0b-9a55-2d9a4f6f1001", check = "7a1d3f52-11aa-4c6b-8e21-000000000001";
            string Round(string status, string label) => "{\"check_id\":\"" + check + "\",\"round_no\":1,\"status\":\"" + status + "\",\"status_label\":\"" + label + "\",\"source\":\"itms\",\"record_id\":null,\"inspection_result\":\"fail\",\"inspected_by_name\":\"Sample Employee B\",\"inspected_at\":\"2026-12-20T03:00:00Z\",\"notes\":null,\"issues\":\"Key F5 did not register\",\"checklist\":{},\"checklist_remarks\":{},\"qc_decision\":null,\"qc_by_name\":null,\"qc_at\":null,\"qc_notes\":null,\"return_stage\":\"Hardware Check\",\"closed_reason\":null}";
            string Laptop(string id, string stock, string serial, bool sold) => "{\"device_id\":\"" + id + "\",\"stock_id\":\"" + stock + "\",\"hw_serial\":" + (serial == null ? "null" : "\"" + serial + "\"") +
                ",\"device_name\":\"Lenovo ThinkPad T14 Gen 3\",\"brand\":\"Lenovo\",\"model\":\"ThinkPad T14 Gen 3\",\"stage\":\"Posted\",\"channel\":\"FC\",\"sale\":{\"sold\":" + (sold ? "true" : "false") + ",\"delivery_status\":" + (sold ? "\"pending\"" : "null") + ",\"sold_at\":null}," +
                "\"final\":{\"workflow_status\":\"pending_final_testing\",\"workflow_label\":\"Pending Final Testing\",\"approved\":false,\"round\":" + Round("inspection_failed", "Failed, sent back") + "},\"shipment\":null,\"rounds\":[" + Round("inspection_failed", "Failed, sent back") + "]," +
                "\"inspections\":[{\"request_no\":1075,\"overall_result\":\"PASS\",\"tested_by\":\"Sample Employee A\",\"created_at\":\"2026-12-01T03:00:00Z\",\"decision\":\"create_new\",\"decision_label\":\"Registered as new\",\"decided_by_name\":\"Sample Employee C\",\"decided_at\":\"2026-12-01T05:00:00Z\"}]," +
                "\"timeline\":[{\"at\":\"2026-12-20T03:10:00Z\",\"title\":\"Sent back to Hardware Check\",\"detail\":\"Key F5 did not register\",\"actor\":\"Sample Employee B\"},{\"at\":\"2026-12-01T05:00:00Z\",\"title\":\"Registered\",\"detail\":null,\"actor\":\"Sample Employee C\"}]," +
                "\"can_test\":true,\"cannot_test_reason\":null,\"can_ship\":false,\"cannot_ship_reason\":\"Final QC has not approved this laptop yet.\"}";
            string items = string.Join(",", new[]
            {
                ("identity", "Correct laptop and serial number", "Identity and record", false), ("brand_model", "Correct brand and model", "Identity and record", false),
                ("screen", "Screen and display", "Display", false), ("touchscreen", "Touchscreen responds (touch models)", "Display", true),
                ("keyboard_keys", "Every key registers (typing test)", "Keyboard and touchpad", false), ("touchpad", "Touchpad: pointer, click and scroll", "Keyboard and touchpad", false),
                ("speakers", "Speakers", "Sound and camera", false), ("camera", "Camera", "Sound and camera", true), ("wifi", "Wi-Fi connects", "Connections", false),
                ("battery", "Battery condition", "Battery and charging", false), ("ssd_health", "SSD health (where supported)", "Software and storage", true), ("packaging", "Cleanliness and packaging", "Condition and packing", false),
            }.Select(i => "{\"key\":\"" + i.Item1 + "\",\"label\":\"" + i.Item2 + "\",\"group\":\"" + i.Item3 + "\",\"allow_na\":" + (i.Item4 ? "true" : "false") + "}"));
            BBTech.Core.FinalTesting.FinalLookup Lookup(params string[] laptops) => BBTech.Core.FinalTesting.FinalLookup.FromJson(
                "{\"success\":true,\"features\":[\"named_tester\",\"sold_request\"],\"server_time\":\"2026-12-22T08:00:00Z\",\"final_qc_required\":true,\"checklist_version\":\"2\",\"checklist\":[" + items + "],\"return_stages\":[\"Hardware Check\",\"Software Check\",\"QC Check\"],\"matches\":[" + string.Join(",", laptops) + "]}");

            var one = Lookup(Laptop(device, "LNV014", "SAMPLE0001", false));
            // 2.16: an ITMS that does not name its features (not updated), and a laptop that is not Sold yet.
            var notUpdated = BBTech.Core.FinalTesting.FinalLookup.FromJson("{\"success\":true,\"server_time\":\"2026-12-22T08:00:00Z\",\"final_qc_required\":true,\"checklist_version\":\"2\",\"checklist\":[" + items + "],\"return_stages\":[],\"matches\":[" + Laptop(device, "LNV014", "SAMPLE0001", false) + "]}");
            string NotSold(string soldRequest) => Laptop(device, "LNV014", "SAMPLE0001", false).Replace("\"can_test\":true,\"cannot_test_reason\":null",
                (soldRequest == null ? "\"can_test\":false,\"cannot_test_reason\":\"Final Testing starts when the laptop is marked as Sold in ITMS.\",\"can_request_sold\":true,\"sold_request\":null"
                                     : "\"can_test\":true,\"cannot_test_reason\":null,\"can_request_sold\":false,\"sold_request\":" + soldRequest));
            const string openRequest = "{\"id\":\"5d5d5d5d-33cc-4c6b-8e21-000000000003\",\"status\":\"open\",\"requested_by_name\":\"Sample Tester\",\"requested_at\":\"2026-12-22T07:50:00Z\"}";
            BBTech.Core.FinalTesting.FinalTestingRecord Record(Action<BBTech.Core.FinalTesting.FinalTestingRecord> change = null)
            {
                var r = new BBTech.Core.FinalTesting.FinalTestingRecord
                {
                    RecordId = "e847bc4e-d81e-482f-9be5-0320adb84e74", DeviceId = device, StockId = "LNV014", HwSerial = "SAMPLE0001", ItmsHwSerial = "SAMPLE0001", DeviceName = "Lenovo ThinkPad T14 Gen 3", Stage = "Posted",
                    ChecklistVersion = "2", Checklist = one.Checklist.ToList(), ReturnStages = one.ReturnStages.ToList(), CreatedAt = "2026-12-22T08:05:00.000Z", ProfileName = "House Test", Environment = "test", Profile = "sample",
                };
                change?.Invoke(r);
                return r;
            }
            void Confirmed(BBTech.Core.FinalTesting.FinalTestingRecord r, string next)
            {
                foreach (var i in r.Checklist) r.Answers[i.Key] = i.AllowNa ? "na" : "pass";
                r.Result = "pass"; r.TesterName = "Sample Tester"; r.TesterPersonId = "sample"; r.TestedAt = "2026-12-22T08:30:00.000Z"; r.SubmitState = BBTech.Core.FinalTesting.FinalSendState.Confirmed;
                r.CheckId = check; r.RoundNo = 2; r.RoundStatus = next == "final_qc" ? "pending_final_qc" : "approved"; r.RoundStatusLabel = next == "final_qc" ? "Pending Final QC" : "Approved"; r.Next = next;
                r.WorkflowStatus = next == "final_qc" ? "pending_final_qc" : "approved"; r.WorkflowLabel = next == "final_qc" ? "Pending Final QC" : "Approved for Sale/Delivery"; r.ItmsCheckedAt = "2026-12-22T08:40:00.000Z";
                r.CanShip = next != "final_qc"; r.Approved = next != "final_qc"; r.CannotShipReason = next == "final_qc" ? "Final QC has not approved this laptop yet." : "";
                if (next != "final_qc") { r.QcDecision = "approved"; r.QcByName = "Sample Approver"; }
            }
            var history = SampleReview("FC", true);

            var screens = new List<(string Name, Func<UserControl> View)>
            {
                ("1-find", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, null)),
                ("2-found-confirm", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", one, null, bench: true)),
                ("3-serial-mismatch", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(Laptop(device, "LNV014", "OTHERSERIAL9", false)), null)),
                ("4-no-serial-on-record", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(Laptop(device, "LNV014", null, false)), null)),
                ("5-several-matches", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(Laptop(device, "LNV014", "SAMPLE0001", false), Laptop("0b5c2c8e-5a0e-4f0b-9a55-2d9a4f6f1002", "LNV019", null, false)), null, chosenDeviceId: device)),
                ("6-no-match", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(), null)),
                ("7-checklist-empty", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(), history: history)),
                ("8-checklist-in-progress", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r =>
                {
                    r.Answers["identity"] = "pass"; r.Answers["brand_model"] = "pass"; r.Answers["screen"] = "pass"; r.Answers["keyboard_keys"] = "fail"; r.Answers["camera"] = "na"; r.Answers["wifi"] = "not_tested";
                    r.Remarks["keyboard_keys"] = "F5 does not register"; r.Issues = "Key F5 does not register."; r.Result = "fail"; r.ReturnStage = "Hardware Check";
                }), testerChosen: true, history: history)),
                ("13-itms-not-updated", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", notUpdated, null, bench: true)),
                ("14-sold-request-offered", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(NotSold(null)), null, bench: true)),
                ("15-sold-request-open-in-itms", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", Lookup(NotSold(openRequest)), null, bench: true)),
                ("16-sold-request-not-confirmed", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r =>
                {
                    r.SoldRequest = new BBTech.Core.FinalTesting.FinalSoldRequestEvent { EventId = "22222222-3333-4444-8555-666666666666", RequestedAt = "2026-12-22T08:06:00.000Z", State = BBTech.Core.FinalTesting.FinalSendState.Unconfirmed, Attempts = 1,
                        RequestedBy = new BBTech.Core.FinalTesting.FinalPerson { EmployeeId = "BBE-0001", Name = "Sample Tester", Departments = new List<string> { "E-Commerce" } },
                        LastMessage = "ITMS could not be reached. Check the internet connection and try again: sending the same again is safe." };
                }))),
                ("17-test-outside-team-sold-requested", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r =>
                {
                    r.Answers["screen"] = "pass"; r.AnswerSources["screen"] = "test"; r.Answers["identity"] = "pass";
                    r.SoldRequest = new BBTech.Core.FinalTesting.FinalSoldRequestEvent { EventId = "22222222-3333-4444-8555-666666666666", RequestedAt = "2026-12-22T08:06:00.000Z", State = BBTech.Core.FinalTesting.FinalSendState.Confirmed,
                        ItmsRequestId = "5d5d5d5d-33cc-4c6b-8e21-000000000003", ItmsStatus = "open", ItmsRequestedByName = "Sample Employee B", ItmsRequestedAt = "2026-12-22T08:06:01Z" };
                }), testerChosen: true, outsideTeam: true, history: history)),
                ("18-test-no-tester", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record())),
                ("9-waiting-for-approval", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r => Confirmed(r, "final_qc")), testerChosen: true)),
                ("10-ready-for-shipment", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r => Confirmed(r, "ready_for_shipment")), testerChosen: true)),
                ("11-shipment-not-confirmed", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r =>
                {
                    Confirmed(r, "ready_for_shipment");
                    r.Shipment = new BBTech.Core.FinalTesting.FinalShipmentEvent { EventId = "11111111-2222-4333-8444-555555555555", OperatorName = "Sample Tester", OperatorPersonId = "sample", ShippedAt = "2026-12-22T09:00:00.000Z",
                        State = BBTech.Core.FinalTesting.FinalSendState.Unconfirmed, Attempts = 1, LastMessage = "ITMS could not be reached. Check the internet connection and try again: sending the same again is safe." };
                }), testerChosen: true)),
                ("12-shipped", () => FinalTestingView.ForPreview(shell, "SAMPLE0001", null, Record(r =>
                {
                    Confirmed(r, "ready_for_shipment");
                    r.Shipment = new BBTech.Core.FinalTesting.FinalShipmentEvent { EventId = "11111111-2222-4333-8444-555555555555", OperatorName = "Sample Tester", ShippedAt = "2026-12-22T09:00:00.000Z", State = BBTech.Core.FinalTesting.FinalSendState.Confirmed,
                        ItmsShipmentId = "9c9c9c9c-22bb-4c6b-8e21-000000000002", ItmsShippedAt = "2026-12-22T09:00:02Z", ItmsShippedByName = "Sample Tester", SaleUpdated = true, DeliveryStatus = "shipped", ConfirmedAt = "2026-12-22T09:00:03.000Z" };
                }), testerChosen: true)),
            };
            foreach (var v in screens)
            {
                try { shell.Preview("final", "Final Testing before delivery", v.View()); } catch (Exception ex) { _current = Path.GetFileName(folder) + "/final-" + v.Name; Fail(ex); continue; }
                Draw(folder, "final-" + v.Name, () => shell, 1366, v.Name.StartsWith("7") || v.Name.StartsWith("8") || v.Name.StartsWith("17") || v.Name.StartsWith("18") ? 1900 : 860);
                if (v.Name.StartsWith("8") || v.Name.StartsWith("2")) Draw(folder, "final-" + v.Name + "-1366x768-at-125", () => shell, 1092, 580);
            }
            Draw(folder, "final-confirm-name-empty", () => FinalNameConfirmWindow.ForPreview(""), 0, 0);
            Draw(folder, "final-confirm-name-wrong", () => FinalNameConfirmWindow.ForPreview("Someone Else"), 0, 0);
            Draw(folder, "final-confirm-name-right", () => FinalNameConfirmWindow.ForPreview("sample employee b"), 0, 0);
            Draw(folder, "final-update-1-ready", () => FinalUpdateWindow.ForPreview(Record(r => { Confirmed(r, "final_qc"); r.SubmitState = ""; r.CheckId = ""; r.RoundNo = 0; }), itms), 0, 0);
            Draw(folder, "final-update-2-not-confirmed", () => FinalUpdateWindow.ForPreview(Record(r => { Confirmed(r, "final_qc"); r.SubmitState = BBTech.Core.FinalTesting.FinalSendState.Unconfirmed; r.CheckId = ""; r.SubmitLastMessage = "ITMS did not answer in time. Try again: sending the same again is safe."; }), itms), 0, 0);
            Draw(folder, "final-update-3-older-itms", () => FinalUpdateWindow.ForPreview(Record(r => { Confirmed(r, "final_qc"); r.SubmitState = ""; r.CheckId = ""; }), itms, "Fail", "ITMS did not accept the Final Testing", BBTech.Core.FinalTesting.FinalCode.NotSupportedSentence), 0, 0);
            Draw(folder, "final-update-4-narrow", () => FinalUpdateWindow.ForPreview(Record(r => Confirmed(r, "final_qc")), itms), 460, 700);
            shell.Preview("start", "Home", new StartView(shell));
        }

        /// <summary>
        /// A made-up laptop in QC: Hardware finished, Software finished with one warning, the QC checklist partly done with
        /// one failed item, and the sales channel as given (null = QC has not chosen). With <paramref name="passed"/> the
        /// checklist is complete and QC PASS is recorded.
        /// </summary>
        private static List<BBTech.Core.Storage.TestResultRecord> SampleReview(string channel, bool passed)
        {
            var t = new DateTime(2026, 12, 18, 9, 0, 0); int n = 0;
            var h = new List<BBTech.Core.Storage.TestResultRecord>();
            void Add(string dept, string id, string status, string by, string details = null, string comment = null) => h.Add(new BBTech.Core.Storage.TestResultRecord
            {
                TestResultId = "r" + n, DeviceId = "sample", Department = dept, TestId = id, TestName = QcGate.Label(id), Status = status, Comment = comment, CompletedAt = t.AddMinutes(4 * n++), OperatorName = by ?? "Sample Employee A",
                Details = by == null ? details : InspectionSessions.WithEmployee(details, by, "BBE-0001", dept),
            });
            var req = BBTech.LaptopTool.Services.MasterDataService.Requirements;
            var hw = req.All(Departments.Hardware).ToList();
            for (int i = 0; i < hw.Count; i++) Add(Departments.Hardware, hw[i], i == 3 && !passed ? "WARNING" : "PASS", null, null, i == 3 && !passed ? "Light wear" : null);
            Add(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", "Sample Employee A", "All default tests recorded");
            foreach (var id in req.All(Departments.Software)) Add(Departments.Software, id, "PASS", null);
            Add(Departments.Software, InspectionSessions.SoftwareInspectionSaved, "PASS", "Sample Employee B", "All required checks passed");
            var qc = req.All(Departments.Qc).ToList();
            for (int i = 0; i < qc.Count; i++)
            {
                if (passed) { Add(Departments.Qc, qc[i], "PASS", null); continue; }
                if (i >= 7) break;
                Add(Departments.Qc, qc[i], i == 2 ? "FAIL" : i == 4 ? "WARNING" : i == 5 ? "SKIPPED" : "PASS", null, null, i == 2 ? "Right click does not register" : null);
            }
            if (channel != null) Add(Departments.Qc, LifecycleEvents.SalesChannel, "PASS", "Sample Employee C", null, channel);
            if (passed)
            {
                Add(Departments.Qc, LifecycleEvents.QcDecision, "PASS", "Sample Employee C");
                Add(Departments.Qc, LifecycleEvents.DeviceSnapshot, "PASS", null);   // the hardware recheck before delivery is already there, so the screen starts none
            }
            return h;
        }

        /// <summary>The made-up laptop with a selection: All tests, one test created on the laptop, and results named by Add Tester.</summary>
        private static List<BBTech.Core.Storage.TestResultRecord> SampleSelection(List<BBTech.Core.Storage.TestResultRecord> basis)
        {
            var h = new List<BBTech.Core.Storage.TestResultRecord>(basis);
            var t = new DateTime(2026, 12, 19, 10, 0, 0); int n = 0;
            void Add(string id, string name, string status, string comment, string details) => h.Add(new BBTech.Core.Storage.TestResultRecord
            {
                TestResultId = "x" + n, DeviceId = "sample", Department = Departments.Hardware, TestId = id, TestName = name, Status = status, Comment = comment, Details = details,
                CompletedAt = t.AddMinutes(5 * n++), OperatorName = "Hardware",
            });
            string custom = CustomTests.IdFor("Hinge cover");
            var selection = new TestSelection(Departments.Hardware).With(new[] { custom }).WithMode(TestMode.AllTests);
            Add(LifecycleEvents.TestSelection, TestSelections.RecordName, "PASS", selection.Summary(), selection.ToDetails());
            Add("Camera", QcGate.Label("Camera"), "PASS", null, InspectionSessions.StampTester(null, "Camera", "Sample Employee D", "BBE-0004", Departments.Hardware));
            Add("Usb", QcGate.Label("Usb"), "FAIL", "Left port is loose", InspectionSessions.StampTester(null, "Usb", "Sample Employee D", "BBE-0004", Departments.Hardware));
            Add(custom, CustomTests.Title(custom), "WARNING", "Small crack on the left cover", InspectionSessions.StampTester(null, custom, "Sample Employee E", "BBE-0005", Departments.Hardware));
            return h;
        }

        /// <summary>"View Selected Tests" for the made-up laptop, built from the same records the screen reads.</summary>
        private static Window SampleSelectedTests(List<BBTech.Core.Storage.TestResultRecord> records)
        {
            var required = HardwareDashboardView.RequiredTestIds.ToList();
            var optional = HardwareDashboardView.OptionalTestIds.ToList();
            var selection = TestSelections.Current(records, Departments.Hardware);
            var tests = SelectedTests.Build(selection.Shown(required, optional), required, Departments.Hardware, records, records, id => QcGate.Label(id));
            var testers = InspectionTesters.Of(records, records, out int unnamed);
            return new SelectedTestsWindow(null, Departments.Hardware, 1, "All tests", tests, testers, unnamed);
        }

        /// <summary>A made-up history: inspection 1 completed by three employees, inspection 2 started later with Hardware done.</summary>
        private static Window SampleHistory()
        {
            var t = new DateTime(2026, 12, 10, 9, 0, 0); int n = 0;
            var h = new List<BBTech.Core.Storage.TestResultRecord>();
            void Add(string dept, string id, string status, string by, string details = null, string comment = null) => h.Add(new BBTech.Core.Storage.TestResultRecord
            {
                TestResultId = "s" + n, DeviceId = "sample", Department = dept, TestId = id, TestName = QcGate.Label(id), Status = status, Comment = comment, CompletedAt = t.AddMinutes(7 * n++), OperatorName = by,
                Details = by == null ? details : InspectionSessions.WithEmployee(details, by, "BBE-0001", dept),
            });
            var req = QcRequirements.Default();
            foreach (var id in req.Required(Departments.Hardware)) Add(Departments.Hardware, id, "PASS", null);
            Add(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", "Sample Employee A", "All default tests recorded");
            foreach (var id in req.Required(Departments.Software)) Add(Departments.Software, id, "PASS", null);
            Add(Departments.Software, InspectionSessions.SoftwareInspectionSaved, "PASS", "Sample Employee B", "All required checks passed");
            Add(Departments.Qc, LifecycleEvents.QcDecision, "PASS", "Sample Employee C");
            t = t.AddDays(4);
            Add(Departments.Qc, InspectionSessions.NewInspection, "PASS", "Sample Employee D", InspectionSessions.MarkerDetails("7d0c2f4e-3b1a-4c8e-9f21-5a6b7c8d9e10", "first-s0"), "Returned by customer");
            foreach (var id in req.Required(Departments.Hardware)) Add(Departments.Hardware, id, "PASS", null);
            Add(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", "Sample Employee A", "All default tests recorded");
            Add(Departments.Software, req.Required(Departments.Software)[0], "PASS", null);
            var w = new TimelineWindow("Lenovo ThinkPad T14 Gen 3 (sample)", "SAMPLE0001", InspectionSessions.Split(h, req), LaptopLifecycle.Timeline(h));
            w.Width = 900; w.Height = 860;
            return w;
        }

        /// <summary>A made-up answer of the Hub about ITMS, for the screen check. The address and key are placeholders and are never used.</summary>
        private static BBTech.Core.Integration.ItmsAuthorization SampleItms(string name, string environment, bool allowed)
        {
            var body = new Dictionary<string, object>(StringComparer.Ordinal) { ["allowed"] = allowed, ["valid_hours"] = 24L };
            if (!allowed) { body["reason"] = "NOT_PERMITTED"; body["message"] = "ITMS submission is not enabled for this USB. A Super Admin can enable it on the USB's page in the Inspection Hub."; }
            else { body["profile"] = "sample"; body["profile_name"] = name; body["environment"] = environment; }
            var a = BBTech.Core.Integration.ItmsAuthorization.FromHub(body, DateTime.UtcNow);
            return !allowed ? a : a.WithCredential(new Dictionary<string, object>(StringComparer.Ordinal)
                { ["base_url"] = "https://itms.invalid", ["api_key"] = "screen-check-placeholder", ["environment"] = environment, ["profile"] = "sample", ["profile_name"] = name });
        }

        /// <summary>A made-up laptop for the screen check. No value here was read from a machine.</summary>
        private static DetectionResult Sample()
        {
            var r = new DetectionResult
            {
                Brand = "Lenovo", Model = "ThinkPad", ModelNumber = "T14 Gen 3", Cpu = "i5", Generation = "12th Gen", Ram = "16 GB", Storage = "512 GB SSD",
                BatteryHealth = "81%", SsdHealth = "100% (Healthy)", DetectedAt = new DateTime(2026, 12, 15, 16, 58, 0),
            };
            r.System.RawManufacturer = "LENOVO"; r.System.RawModel = "21AHSAMPLE"; r.System.SystemFamily = "ThinkPad T14 Gen 3"; r.System.ProductVersion = "ThinkPad T14 Gen 3";
            r.System.SerialNumber = "SAMPLE0001"; r.System.BiosVersion = "N3MET10W (1.09)"; r.System.ChassisType = "Notebook";
            r.System.OperatingSystem = "Microsoft Windows 11 Pro"; r.System.WindowsVersion = "23H2"; r.System.WindowsBuild = "22631";
            r.CpuDetails.FullName = "12th Gen Intel Core i5-1245U"; r.CpuDetails.ModelCode = "1245U"; r.CpuDetails.Cores = 10; r.CpuDetails.LogicalProcessors = 12; r.CpuDetails.MaxClockMhz = 1600;
            r.Memory.TotalBytes = 16L << 30;
            r.Memory.TotalBytes = 24L << 30; r.Ram = "24 GB"; r.Memory.FromModules = true; r.Memory.TotalSlots = 2;
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 16L << 30, SpeedMhz = 3200, RatedMts = 3200, ConfiguredMts = 3200, Type = "DDR4", Slot = "ChannelA-DIMM0", Manufacturer = "Sample", PartNumber = "SAMPLE-16G-3200" });
            r.Memory.Modules.Add(new MemoryModule { CapacityBytes = 8L << 30, SpeedMhz = 3200, RatedMts = 3200, ConfiguredMts = 3200, Type = "DDR4", Slot = "ChannelB-DIMM0", Manufacturer = "Sample", PartNumber = "SAMPLE-8G-3200" });
            r.StorageDevices.Add(new StorageDevice
            {
                Model = "SAMPLE NVMe SSD 512GB", CapacityBytes = 512110190592, CapacityLabel = "512 GB", MediaType = "SSD", BusType = "NVMe", SerialNumber = "SAMPLE-DRIVE-01",
                IsSystemDisk = true, HealthPercent = 100, WearPercentUsed = 2, PowerOnTime = "109 days, 13 hours", Temperature = "46 \u00B0C", HealthAssessment = "Healthy",
                WindowsHealth = "Healthy", HealthSource = "Hard Disk Sentinel", FirmwareVersion = "1.0", Interface = "NVMe", Manufacturer = "Sample",
            });
            r.StorageDevices.Add(new StorageDevice
            {
                Model = "SAMPLE SATA SSD 1TB", CapacityBytes = 1000204886016, CapacityLabel = "1 TB", MediaType = "SSD", BusType = "SATA", Interface = "SATA", SerialNumber = "SAMPLE-DRIVE-02",
                IsSystemDisk = false, HealthPercent = 97, WearPercentUsed = 3, HealthAssessment = "Healthy", WindowsHealth = "Healthy", HealthSource = "Windows",
            });
            r.Storage = "512 GB SSD + 1 TB SSD";
            r.Battery.Present = true; r.Battery.BatteryCount = 1; r.Battery.HealthPercent = 81.1; r.Battery.DesignCapacityMWh = 39300; r.Battery.FullChargeCapacityMWh = 31890;
            r.Battery.CurrentCapacityMWh = 31710; r.Battery.ChargePercent = 99; r.Battery.CycleCount = 350; r.Battery.Chemistry = "LiP"; r.Battery.PowerState = "AC Power"; r.Battery.Source = "BatteryInfoView";
            r.Gpus.Add(new GpuDetails { Name = "Intel Iris Xe Graphics", DriverVersion = "31.0.101.4502" });
            r.Display.Resolution = "1920 x 1200"; r.Display.RefreshRateHz = 60; r.Display.PhysicalSizeInches = 14;
            r.Peripherals.WifiAdapter = "Intel Wi-Fi 6E AX211"; r.Peripherals.BluetoothAdapter = "Intel Wireless Bluetooth"; r.Peripherals.EthernetAdapter = "Intel Ethernet I219-V";
            r.Firmware.BiosVendor = "LENOVO"; r.Firmware.BiosVersion = "N3MET10W (1.09)"; r.Firmware.SecureBoot = true; r.Firmware.TpmReady = true; r.Firmware.TpmVersion = "2.0";
            return r;
        }

        private static Window Host(UIElement view) => new Window { Content = view, Background = (Brush)Application.Current.FindResource("AppBackground"), Foreground = (Brush)Application.Current.FindResource("TextPrimary"), FontFamily = new FontFamily("Segoe UI") };

        private static void Draw(string folder, string name, Func<Window> create, double width, double height)
        {
            _current = Path.GetFileName(folder) + "/" + name;
            Console.WriteLine(_current);
            Window w = null;
            try
            {
                w = create();
                w.WindowState = WindowState.Normal;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.ShowInTaskbar = false; w.ShowActivated = false;
                w.Left = -20000; w.Top = -20000;
                if (width > 0) { w.Width = width; w.Height = height; }
                w.Show();
                Wait(_current.EndsWith("/main") || _current.Contains("/hardware") || _current.Contains("-testing") || _current.Contains("-qc") || _current.EndsWith("/detect") || _current.EndsWith("/overview") ? 9000 : 700);   // these read the hardware first
                var root = (FrameworkElement)w.Content;
                var size = new Size(Math.Max(1, root.ActualWidth), Math.Max(1, root.ActualHeight));
                var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(w.Background, null, new Rect(size));
                    dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(size));
                }
                image.Render(visual);
                if (IsEmpty(image)) Failures.Add(_current + ": nothing was drawn");
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                _drawn++;
                try { if (w != null && !(w is MainWindow)) w.Close(); else w?.Hide(); } catch (Exception ex) { Fail(ex); }
            }
        }

        private static bool IsEmpty(BitmapSource image)
        {
            int stride = image.PixelWidth * 4;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            int first = BitConverter.ToInt32(pixels, 0);
            return Enumerable.Range(0, pixels.Length / 4).All(i => BitConverter.ToInt32(pixels, i * 4) == first);
        }

        /// <summary>Lets the window lay itself out and its first background reads come back.</summary>
        private static void Wait(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private static void Fail(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            Failures.Add(_current + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}
