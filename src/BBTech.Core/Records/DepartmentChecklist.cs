using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Storage;

namespace BBTech.Core.Records
{
    /// <summary>One answer in a departmental checklist (PASS, FAIL, SKIPPED or NOT_TESTED) with the employee's comment.</summary>
    public sealed class ChecklistAnswer
    {
        public string TestId { get; set; }
        public string Status { get; set; } = TestStatus.NotTested;
        public string Comment { get; set; } = "";
        public DateTime? AnsweredAtUtc { get; set; }
    }

    /// <summary>One task of a department's checklist as the administrator published it in the Hub.</summary>
    public sealed class ChecklistItem
    {
        public TestDefinition Definition { get; set; }
        public TestAssignment Assignment { get; set; }
        public string Id => Definition.Id;
        public bool Mandatory => Assignment.Mandatory;
        public bool SkipAllowed => Assignment.SkipAllowed;
    }

    /// <summary>
    /// Departmental Work: the checklist an administrator publishes for a department in the bbtech Inspection Hub
    /// (test definitions assigned to that department: name, instructions, expected result, mandatory or optional,
    /// order, evidence). The desktop only runs it; nothing about it is configured on the desktop or the USB.
    /// </summary>
    public static class DepartmentChecklist
    {
        /// <summary>The department's active tasks in the published order (Advanced ones included: they are optional).</summary>
        public static List<ChecklistItem> For(TestDefinitionSet set, string departmentCode)
        {
            if (set == null || string.IsNullOrWhiteSpace(departmentCode)) return new List<ChecklistItem>();
            return set.ForDepartment(departmentCode, includeAdvanced: true)
                      .Select(d => new ChecklistItem { Definition = d, Assignment = d.AssignmentFor(departmentCode) })
                      .ToList();
        }

        /// <summary>What still blocks Finish: mandatory tasks without an answer, skips that are not allowed, missing comments.</summary>
        public static List<string> Problems(IEnumerable<ChecklistItem> items, IEnumerable<ChecklistAnswer> answers)
        {
            var byId = (answers ?? Enumerable.Empty<ChecklistAnswer>()).Where(a => a?.TestId != null)
                       .GroupBy(a => a.TestId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            var problems = new List<string>();
            var list = (items ?? Enumerable.Empty<ChecklistItem>()).ToList();
            if (list.Count == 0) problems.Add("This department has no checklist yet. An administrator publishes it in the bbtech Inspection Hub.");
            foreach (var i in list)
            {
                byId.TryGetValue(i.Id, out var a);
                string status = a?.Status ?? TestStatus.NotTested;
                string comment = (a?.Comment ?? "").Trim();
                if (status == TestStatus.NotTested)
                {
                    if (i.Mandatory) problems.Add(i.Definition.Name + ": required.");
                    continue;
                }
                if (status == TestStatus.Skipped && !i.SkipAllowed) problems.Add(i.Definition.Name + ": cannot be skipped.");
                if (i.Definition.EvidenceRequirement == EvidenceRequirement.CommentAlways && comment.Length == 0)
                    problems.Add(i.Definition.Name + ": a comment is required.");
                if (i.Definition.EvidenceRequirement == EvidenceRequirement.CommentOnFail && status == TestStatus.Fail && comment.Length == 0)
                    problems.Add(i.Definition.Name + ": explain the failure in a comment.");
            }
            return problems;
        }

        /// <summary>
        /// The answers as the inspection and result rows the sealer turns into a record. Only answered tasks and
        /// unanswered mandatory ones are included; the result row ids are new for every finish (a new inspection).
        /// </summary>
        public static (InspectionRecord inspection, List<TestResultRecord> results) BuildRecords(
            IEnumerable<ChecklistItem> items, IEnumerable<ChecklistAnswer> answers, string departmentCode, string deviceId,
            DateTime startedUtc, DateTime completedUtc, string appVersion)
        {
            var byId = (answers ?? Enumerable.Empty<ChecklistAnswer>()).Where(a => a?.TestId != null)
                       .GroupBy(a => a.TestId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            var results = new List<TestResultRecord>();
            var inspectionId = InspectionId.New().ToString();
            foreach (var i in items ?? Enumerable.Empty<ChecklistItem>())
            {
                byId.TryGetValue(i.Id, out var a);
                string status = a?.Status ?? TestStatus.NotTested;
                if (status == TestStatus.NotTested && !i.Mandatory) continue;
                DateTime? at = status == TestStatus.NotTested ? (DateTime?)null : (a?.AnsweredAtUtc ?? completedUtc);
                results.Add(new TestResultRecord
                {
                    TestResultId = Guid.NewGuid().ToString("N"), InspectionId = inspectionId, TestId = i.Id, TestName = i.Definition.Name,
                    Status = Legacy(status), Required = i.Mandatory, Comment = (a?.Comment ?? "").Trim(), Details = "",
                    StartedAt = at, CompletedAt = at, Department = departmentCode, DeviceId = deviceId,
                });
            }
            var inspection = new InspectionRecord
            {
                InspectionId = inspectionId, DeviceId = deviceId, AppVersion = appVersion, StartedAt = startedUtc, CompletedAt = completedUtc,
                TestMode = InspectionMode.Checklist, SelectedTests = results.Select(r => r.TestId).ToList(),
                CreatedAt = completedUtc, UpdatedAt = completedUtc,
            };
            return (inspection, results);
        }

        private static string Legacy(string status)
        {
            switch (status)
            {
                case TestStatus.Pass: return "PASS";
                case TestStatus.Fail: return "FAIL";
                case TestStatus.Skipped: return "SKIPPED";
                default: return "NOT TESTED";
            }
        }
    }
}
