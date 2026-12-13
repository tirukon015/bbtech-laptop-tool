using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using BBTech.Core.Export;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.Test;
using BBTech.LaptopTool.UI.Tests;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>Writes exported reports to BBTech Data\reports on the USB (only when staff ask for an export).</summary>
    public static class ReportFiles
    {
        /// <summary>The latest results as they stand now, for a report before (or without) a finished inspection.</summary>
        public static InspectionView LatestResults(DeviceRecord device, System.Collections.Generic.List<TestResultRecord> results, string appVersion) => new InspectionView
        {
            Results = results,
            Inspection = new InspectionRecord
            {
                InspectionId = "", DeviceId = device.DeviceId, Status = InspectionStatus.InProgress, AppVersion = appVersion, Specs = device.Specs,
                OperatorNameSnapshot = string.Join(", ", results.Select(r => r.OperatorName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct()),
                StartedAt = results.Select(r => r.CompletedAt ?? r.StartedAt ?? DateTime.Now).Min(),
            },
        };

        public static string Save(InspectionView view, DeviceRecord device, string ext)
        {
            var insp = view.Inspection;
            var items = HistoryReport.Items(view); // exactly the tests selected for that inspection
            var det = HistoryReport.Device(device, insp);
            var meta = HistoryReport.Meta(insp);
            var when = insp.CompletedAt ?? insp.StartedAt;
            string content = ext == "json" ? TestReportExporter.ToJson(items, det, AppPaths.Version, when, meta) : TestReportExporter.ToCsv(items, det, when, meta);
            var overall = insp.OverallStatus == "PASS" ? OverallResult.Pass : insp.OverallStatus == "FAIL" ? OverallResult.Fail
                        : insp.IsOpen ? OverallResultCalculator.Calculate(items) : OverallResult.Incomplete;
            return Write(ReportNaming.BuildFileName(det, overall, when, ext), content,
                n => ReportNaming.BuildFileName(det.Brand, det.Model, det.ModelNumber, det.System.SerialNumber, overall, when, ext, n));
        }

        public static string Write(string name, string content, Func<int, string> duplicateName)
        {
            try
            {
                string dir = AppPaths.Ensure(AppPaths.ReportsDir);
                for (int n = 2; File.Exists(Path.Combine(dir, name)); n++) name = duplicateName(n);
                string path = Path.Combine(dir, name);
                File.WriteAllText(path, content, new UTF8Encoding(false));
                AppLog.Info("Report exported (" + Path.GetExtension(name) + ")");
                return path;
            }
            catch (Exception ex)
            {
                AppLog.Error("Report export failed", ex);
                MessageBox.Show("The report could not be saved. Check that the USB drive is not full or write-protected.", "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }
    }
}
