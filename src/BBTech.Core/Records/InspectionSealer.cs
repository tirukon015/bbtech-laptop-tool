using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Storage;
using BBTech.Core.Testing;

namespace BBTech.Core.Records
{
    /// <summary>Everything about the operator the sealer needs. Taken from the operator the person selected.</summary>
    public sealed class SealerOperator
    {
        public string EmployeeId { get; set; } = "";
        public string Name { get; set; }
        /// <summary>The departments the operator is listed for; empty when the list is not known.</summary>
        public IList<string> ListedDepartments { get; set; } = new List<string>();
        public bool IsAdmin { get; set; }
    }

    /// <summary>
    /// Builds the sealed inspection record from a completed inspection in the existing journal.
    /// The journal's inspection id becomes the record's inspection id, so the QR code, the JSON export,
    /// the BBTech server and ITMS all name the same inspection.
    /// </summary>
    public static class InspectionSealer
    {
        public static LaptopInfo LaptopFrom(DetectionResult d)
        {
            if (d == null) return new LaptopInfo().DeriveIdentity();
            var s = d.System ?? new SystemDetails();
            string maker = !string.IsNullOrWhiteSpace(s.RawManufacturer) ? s.RawManufacturer.Trim() : Clean(d.Brand);
            return new LaptopInfo
            {
                Manufacturer = maker ?? "",
                Model = Clean(d.Model) ?? Clean(s.RawModel) ?? "",
                ModelNumber = Clean(d.ModelNumber) ?? Clean(s.ProductCode) ?? "",
                ProductName = Clean(s.RawModel),
                SerialNumber = Clean(s.SerialNumber),
                SystemUuid = Clean(s.SystemUuid),
                BoardSerial = Clean(s.BoardSerial),
                AssetTag = Clean(s.FirmwareAssetTag),
                Hostname = Clean(s.ComputerName),
            }.DeriveIdentity();
        }

        private static string Clean(string v) =>
            string.IsNullOrWhiteSpace(v) || string.Equals(v.Trim(), DetectionResult.Unknown, StringComparison.OrdinalIgnoreCase) ? null : v.Trim();

        /// <summary>
        /// The operator's attribution for an inspection in <paramref name="department"/>. When the operator is
        /// listed for other departments only, the mismatch is recorded with the reason given (or an explicit
        /// "no reason entered"), never hidden and never blocked.
        /// </summary>
        public static OperatorAttribution Attribution(SealerOperator op, string department, string mismatchReason = null)
        {
            if (op == null || string.IsNullOrWhiteSpace(op.Name)) throw new InvalidOperationException("Select who is testing first.");
            var listed = (op.ListedDepartments ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            string expected = op.IsAdmin || listed.Count == 0 || listed.Any(x => string.Equals(x, department, StringComparison.OrdinalIgnoreCase))
                ? department : listed[0];
            var a = new OperatorAttribution { EmployeeId = op.EmployeeId ?? "", Name = op.Name.Trim(), Department = department, ExpectedDepartment = expected };
            if (a.DepartmentMismatch)
                a.MismatchReason = string.IsNullOrWhiteSpace(mismatchReason) ? "No reason entered; the operator chose " + department + " in the tool." : mismatchReason.Trim();
            return a;
        }

        /// <summary>Builds (does not seal) the document for a completed inspection.</summary>
        /// <summary>
        /// Copies Windows' system-disk evidence from detection onto storage components, matched by drive serial
        /// (exact after removing separators). Drives with no serial match, or where Windows gave no answer, get no
        /// marker, so nothing is guessed. Existing values are kept.
        /// </summary>
        public static void MarkSystemDisk(List<RecordComponent> components, DetectionResult detection)
        {
            if (components == null || detection?.StorageDevices == null) return;
            string at = RecordTime.Utc(detection.DetectedAt == default ? DateTime.UtcNow : detection.DetectedAt.ToUniversalTime());
            foreach (var c in components.Where(x => x.Category == "storage" && x.Find("system_disk") == null))
            {
                string serial = Storage.DriveSerial.Clean(c.Get("serial_number"));
                if (serial.Length == 0) continue;
                var drives = detection.StorageDevices.Where(d => Storage.DriveSerial.Clean(d.SerialNumber) == serial).ToList();
                if (drives.Count != 1 || !drives[0].IsSystemDisk.HasValue) continue;
                c.Values.Add(new RecordValue
                {
                    Field = "system_disk", Value = drives[0].IsSystemDisk.Value ? "true" : "false",
                    Source = "Windows storage (MSFT_Disk.IsBoot / Windows drive letter)", Method = "WMI query",
                    CollectedAt = at, Evidence = Evidence.Detected, Status = ValueStatus.Ok,
                });
            }
        }

        /// <summary>
        /// The Software/QC inspection ended by a QC decision: the Software and QC test results recorded after the
        /// previous decision, up to and including this one. Its inspection id is the decision record's id, so the same
        /// decision always produces the same inspection (sealing twice is a duplicate, not a second inspection).
        /// Returns null when <paramref name="decision"/> is not a QC decision with a usable id.
        /// </summary>
        public static (InspectionRecord Inspection, List<TestResultRecord> Results)? SoftwareQcSession(
            IEnumerable<TestResultRecord> history, TestResultRecord decision, string appVersion)
        {
            if (decision == null || decision.TestId != QcGate.QcDecisionTestId || !InspectionId.TryParse(decision.TestResultId, out _)) return null;
            DateTime At(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;
            var all = (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted).OrderBy(At).ToList();
            DateTime end = At(decision);
            DateTime after = all.Where(r => r.TestId == QcGate.QcDecisionTestId && r.TestResultId != decision.TestResultId && At(r) < end)
                                .Select(At).DefaultIfEmpty(DateTime.MinValue).Max();
            bool SoftwareOrQc(TestResultRecord r) =>
                string.Equals(r.Department, Departments.Software, StringComparison.OrdinalIgnoreCase) || string.Equals(r.Department, Departments.Qc, StringComparison.OrdinalIgnoreCase);
            var results = all.Where(r => SoftwareOrQc(r) && LifecycleEvents.IsPlainTest(r.TestId) && r.TestId != QcGate.QcDecisionTestId && At(r) > after && At(r) <= end).ToList();
            results.Add(decision); // the decision itself is a result of this inspection: QC FAIL makes it FAILED
            DateTime started = results.Select(At).Where(t => t != DateTime.MinValue).DefaultIfEmpty(end).Min();
            var inspection = new InspectionRecord
            {
                InspectionId = decision.TestResultId, DeviceId = decision.DeviceId, AppVersion = appVersion,
                StartedAt = started, CompletedAt = end, TestMode = InspectionMode.SoftwareQc,
                OverallStatus = decision.Status,
            };
            return (inspection, results);
        }

        /// <summary>
        /// The Hardware inspection ended by a "saved" event: the latest Hardware result per test recorded after the
        /// previous save. Tests in <paramref name="mandatoryIds"/> are mandatory; one not run is included as NOT
        /// TESTED so the record is Incomplete rather than looking finished. Id = the saved event's id.
        /// Returns null for anything but a saved event with a usable id, or when no Hardware test was recorded.
        /// </summary>
        public static (InspectionRecord Inspection, List<TestResultRecord> Results)? HardwareSession(
            IEnumerable<TestResultRecord> history, TestResultRecord saved, string appVersion, IEnumerable<string> mandatoryIds, bool carryForward = false)
        {
            if (saved == null || saved.TestId != LifecycleEvents.HardwareInspectionSaved || !InspectionId.TryParse(saved.TestResultId, out _)) return null;
            DateTime At(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;
            var all = (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted).OrderBy(At).ToList();
            DateTime end = At(saved);
            DateTime after = all.Where(r => r.TestId == LifecycleEvents.HardwareInspectionSaved && r.TestResultId != saved.TestResultId && At(r) < end)
                                .Select(At).DefaultIfEmpty(DateTime.MinValue).Max();
            var mandatory = new HashSet<string>(mandatoryIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            bool Hw(TestResultRecord r) => string.Equals(r.Department, Departments.Hardware, StringComparison.OrdinalIgnoreCase) && LifecycleEvents.IsPlainTest(r.TestId) && At(r) <= end;
            if (!all.Any(r => Hw(r) && At(r) > after)) return null;
            // carryForward: a test that was not run again since the previous save keeps its latest result from the same
            // inspection (the history given), so a save after rework of one test describes the whole laptop, as the tool shows it.
            var results = all.Where(r => Hw(r) && (carryForward || At(r) > after))
                             .GroupBy(r => r.TestId).Select(g => g.Last()).ToList();
            foreach (var r in results) r.Required = mandatory.Contains(r.TestId);
            foreach (string id in mandatory.Where(id => results.All(r => r.TestId != id)))
                results.Add(new TestResultRecord
                {
                    TestResultId = Guid.NewGuid().ToString("N"), TestId = id, Status = "NOT TESTED", Required = true, Department = Departments.Hardware,
                    TestName = Enum.TryParse(id, out HardwareTest kind) ? TestText.Name(kind) : id, DeviceId = saved.DeviceId,
                });
            DateTime started = results.Select(At).Where(t => t != DateTime.MinValue).DefaultIfEmpty(end).Min();
            var inspection = new InspectionRecord
            {
                InspectionId = saved.TestResultId, DeviceId = saved.DeviceId, AppVersion = appVersion,
                StartedAt = started, CompletedAt = end, TestMode = InspectionMode.Hardware,
            };
            return (inspection, results);
        }

        public static InspectionDocument Build(
            InspectionRecord inspection, IEnumerable<TestResultRecord> results, DetectionResult detection, TechnicalInventory inventory,
            OperatorAttribution op, UsbSource usb, TestDefinitionSet definitions, string mode, string toolVersion, int utcOffsetMinutes)
        {
            if (inspection == null) throw new ArgumentNullException(nameof(inspection));
            if (!InspectionId.TryParse(inspection.InspectionId, out var id)) throw new InvalidOperationException("The inspection has no usable id.");
            definitions = definitions ?? TestDefinitionSet.BuiltIn();
            DateTime started = inspection.StartedAt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(inspection.StartedAt, DateTimeKind.Local).ToUniversalTime() : inspection.StartedAt.ToUniversalTime();
            DateTime completed = (inspection.CompletedAt ?? DateTime.UtcNow);
            completed = completed.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(completed, DateTimeKind.Local).ToUniversalTime() : completed.ToUniversalTime();
            if (completed < started) completed = started;

            var doc = new InspectionDocument
            {
                InspectionId = id,
                Mode = mode,
                StartedAt = RecordTime.Utc(started),
                CompletedAt = RecordTime.Utc(completed),
                UtcOffsetMinutes = utcOffsetMinutes,
                ToolVersion = string.IsNullOrWhiteSpace(toolVersion) ? (inspection.AppVersion ?? "") : toolVersion,
                Usb = usb,
                TestDefinitionsVersion = definitions.Version,
                TestDefinitionsSha256 = definitions.Sha256,
                Operator = op,
                Laptop = LaptopFrom(detection),
                Components = inventory == null ? new List<RecordComponent>() : InventoryMapper.FromTechnicalInventory(inventory),
            };
            MarkSystemDisk(doc.Components, detection);

            var selected = new HashSet<string>(inspection.SelectedTests ?? new List<string>(), StringComparer.Ordinal);
            string department = op?.Department ?? Departments.Hardware;
            foreach (var r in (results ?? Enumerable.Empty<TestResultRecord>()).Where(x => !x.Deleted).GroupBy(x => x.TestId).Select(g => g.Last()))
            {
                // A test removed from the selection is not part of this inspection.
                if (selected.Count > 0 && !selected.Contains(r.TestName ?? "") && !selected.Contains(r.TestId) && TestStatus.FromLegacy(r.Status) == TestStatus.NotTested) continue;
                var def = definitions.Find(r.TestId);
                // Test settings (mandatory, skip allowed) are published per department CODE. The result row's own
                // department wins; then the operator's department code; the display name only as a last resort.
                string assignedIn = def == null ? department
                    : new[] { r.Department, op?.DepartmentCode, department }.FirstOrDefault(c => !string.IsNullOrEmpty(c) && def.AssignmentFor(c) != null) ?? department;
                var t = def != null ? RecordTestResult.For(def, assignedIn) : new RecordTestResult { TestId = r.TestId, Name = r.TestName ?? r.TestId };
                t.Name = string.IsNullOrWhiteSpace(r.TestName) ? t.Name : r.TestName;
                t.Mandatory = r.Required;
                t.Status = TestStatus.FromLegacy(r.Status);
                t.Comment = r.Comment ?? "";
                t.Details = r.Details ?? "";
                var at = r.CompletedAt ?? r.StartedAt;
                t.CompletedAt = t.Status == TestStatus.NotTested || at == null ? null
                    : RecordTime.Utc(at.Value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(at.Value, DateTimeKind.Local).ToUniversalTime() : at.Value.ToUniversalTime());
                doc.Tests.Add(t);
            }
            return doc;
        }
    }
}
