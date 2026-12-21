using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI.Tests;
using BBTech.LaptopTool.UI.Views;

namespace BBTech.LaptopTool.UI.Components
{
    /// <summary>What every work screen does with a test: run it, show its history, export the results.</summary>
    internal static class TestRunner
    {
        /// <summary>Opens the test and stores its result at once. Returns true when a result was recorded.</summary>
        public static bool Run(FrameworkElement view, MainWindow shell, InspectionManager mgr, string blocked, TestEntry test, string department)
        {
            if (!DashboardGuard.CanStartTest(view, shell, blocked, test.Id, department)) return false;
            try
            {
                // 2.14: a test created on the laptop has no measuring panel: the employee looks, decides and writes remarks.
                var host = test.IsCustom
                    ? new TestHostWindow(test.Title, new CustomTestPanel(test.Title), null) { Owner = Window.GetWindow(view) }
                    : new TestHostWindow(new TestItem(test.Kind, test.Description ?? ""), TestPanelFactory.Create(test.Kind)) { Owner = Window.GetWindow(view) };
                DateTime started = DateTime.Now;   // 2.15: the test begins when its window opens; recorded with the result, it decides nothing
                host.ShowDialog();
                var outcome = host.Outcome;
                if (outcome == null || outcome.State == TestState.NotTested) return false;
                return DashboardGuard.TrySave(view, () => mgr.RecordDepartmentTest(test.Id, test.Title, TestText.Label(outcome.State), department, outcome.Notes, outcome.Details, started));
            }
            catch (Exception ex)
            {
                AppLog.Error(department + " test failed to run: " + test.Title, ex);
                Dialogs.Info(Window.GetWindow(view), test.Title, "The test could not be run. Nothing was recorded.\n\n" + ex.Message);
                return false;
            }
        }

        public static void History(FrameworkElement view, InspectionManager mgr, string title, IEnumerable<TestEntry> tests, string department, Action changed)
        {
            List<TestResultRecord> Read() => tests.SelectMany(t => mgr.GetTestHistory(t.Id, department)).ToList();
            new HistoryWindow(Window.GetWindow(view), title, Read, (owner, r) => Delete(owner, view, mgr, r, changed), mgr.TesterLookup,
                (owner, r) => new TestDetailsWindow(owner, r, mgr.TesterOf(r), mgr.Device, mgr.InspectionNumberOf(r)).ShowDialog()).ShowDialog();
        }

        private static bool Delete(Window owner, FrameworkElement view, InspectionManager mgr, TestResultRecord rec, Action changed)
        {
            // Deleting a wrong record is a protected operation: a technician code from the Hub unlocks it (audited).
            string fixedRule = Core.Security.ResultAuthorization.CheckDelete(new Core.Settings.OperatorRecord
                { Active = true, Permissions = new List<string> { Core.Security.AppPermissions.All } }, rec.TestId);
            if (fixedRule != null) { Dialogs.Info(owner, "Delete record", fixedRule); return false; }
            if (!TechnicianGate.Unlock(owner)) return false;
            var actor = TechnicianGate.Principal;
            if (Dialogs.Choice(owner, "Delete record", "Delete this record?",
                    rec.TestName + ", " + ResultDisplay.For(rec.Status).Word.ToLowerInvariant() + ", " + HistoryWindow.Who(rec) + ".\nThis cannot be undone.", "Keep", "Delete record") != 1) return false;
            bool ok = false;
            if (!DashboardGuard.TrySave(view, () => ok = mgr.DeleteTestResult(rec, actor))) return false;
            if (ok) changed?.Invoke(); else Dialogs.Info(owner, "Delete record", "The record could not be deleted.");
            return ok;
        }

        /// <summary>Writes the latest result of every test of this department to a file on the USB.</summary>
        public static void Export(FrameworkElement view, InspectionManager mgr, string department)
        {
            var owner = Window.GetWindow(view);
            var results = mgr.CanSave ? mgr.GetLatestDepartmentResults(department).Where(r => Enum.TryParse(r.TestId, out HardwareTest _) && ResultDisplay.For(r.Status).Done).ToList() : new List<TestResultRecord>();
            if (results.Count == 0) { Dialogs.Info(owner, "Export", "There are no results to export yet. Run a test first."); return; }
            int pick = Dialogs.Choice(owner, "Export", "Export " + results.Count + (results.Count == 1 ? " result" : " results"),
                "The latest " + department + " results of this laptop are written to a file on the USB.", "CSV (Excel)", "JSON", "Cancel");
            if (pick != 0 && pick != 1) return;
            string path = ReportFiles.Save(ReportFiles.LatestResults(mgr.Device, results, AppPaths.Version), mgr.Device, pick == 0 ? "csv" : "json");
            if (path == null) return;   // the reason was shown
            if (Dialogs.Choice(owner, "Export", "Report saved", path, "Open folder", "Close") == 0) ProcessRunner.OpenShell(Path.GetDirectoryName(path));
        }
    }
}
