using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Security;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Who may record a Departmental QC PASS, as the Inspection Hub last said (the heartbeat's "qc_approvers").
    /// Kept on the USB so the rule also holds offline. Until a Hub of version 2.4.0 has answered, the approvers are
    /// the employees registered in a department whose work is QC. The Hub judges every QC decision again when it
    /// arrives, so this list on the USB is a guard for staff, not the final authority.
    /// </summary>
    public sealed class QcApprovers
    {
        public const string FileName = "qc-approvers.json";
        /// <summary>True when the list came from the Hub; false = the department rule is used.</summary>
        public bool FromHub { get; private set; }
        public List<string> Refs { get; private set; } = new List<string>();

        public static QcApprovers Unknown() => new QcApprovers();
        public static QcApprovers FromHubList(IEnumerable<string> refs) =>
            new QcApprovers { FromHub = true, Refs = (refs ?? Enumerable.Empty<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.Ordinal).ToList() };

        /// <summary>Null when this employee may record a Departmental QC PASS; otherwise what to tell them. There is no override.</summary>
        public string PassRefusal(StaffDirectory directory, DirectoryEmployee employee)
        {
            if (MayPass(directory, employee)) return null;
            var names = Names(directory);
            return (employee?.Name ?? "This employee") + " is not authorised to record QC PASS, so nothing was saved.\n\n" +
                (names.Count == 0 ? "No QC approver is set up. An administrator marks QC approvers in the Inspection Hub (QC approvals)."
                                  : "QC PASS may be recorded by: " + string.Join(", ", names) + ".") +
                "\n\nQC FAIL may be recorded by anyone.";
        }

        public bool MayPass(StaffDirectory directory, DirectoryEmployee employee)
        {
            if (employee == null) return false;
            if (FromHub) return Refs.Contains(employee.Ref ?? employee.EmployeeId, StringComparer.OrdinalIgnoreCase);
            return directory != null && directory.Departments.Any(d => d.Workflow == DepartmentWorkflow.Qc && employee.BelongsTo(d.Code));
        }

        /// <summary>The names to show when someone else is chosen.</summary>
        public List<string> Names(StaffDirectory directory) =>
            directory == null ? new List<string>() : directory.Employees.Where(e => MayPass(directory, e)).Select(e => e.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

        public void Save(string root)
        {
            Directory.CreateDirectory(root);
            SafeFile.WriteAllBytesAtomic(Path.Combine(root, FileName), CanonicalJson.WriteBytes(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["format"] = "bbtech-qc-approvers/1", ["refs"] = Refs.Cast<object>().ToList(),
            }));
        }

        public static QcApprovers Load(string root)
        {
            try
            {
                string path = Path.Combine(root ?? "", FileName);
                if (!File.Exists(path)) return Unknown();
                var m = LenientJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                if (m == null || CanonicalJson.Str(m, "format") != "bbtech-qc-approvers/1") return Unknown();
                return FromHubList((CanonicalJson.Arr(m, "refs") ?? new List<object>()).OfType<string>());
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { return Unknown(); }
        }
    }

    /// <summary>
    /// The Finish flow without its windows: who is chosen, whether a QC PASS is refused, whether a department mismatch
    /// was acknowledged. The dialogs are passed in, so the program and the automated checks run the same flow.
    /// </summary>
    public static class FinishFlow
    {
        /// <param name="pick">Shows the employee list; null = went back.</param>
        /// <param name="say">Shows a message (title, text).</param>
        /// <param name="confirm">Asks Go back / Proceed anyway; true = proceed.</param>
        /// <param name="log">(warning, text) for the log; may be null.</param>
        public static FinishAttribution Decide(StaffDirectory dir, DirectoryDepartment dept, QcApprovers approvers, bool qcPass,
            Func<DirectoryEmployee> pick, Action<string, string> say, Func<string, string, bool> confirm, Action<bool, string> log = null)
        {
            while (true)
            {
                var chosen = pick();
                if (chosen == null) return null;
                if (qcPass && !WorkCategory.IsGeneral(dept.Code))
                {
                    string refusal = approvers.PassRefusal(dir, chosen);
                    if (refusal != null)
                    {
                        log?.Invoke(true, "QC PASS refused: " + chosen.EmployeeId + " is not a QC approver.");
                        say("QC PASS", refusal);
                        continue;   // back to the list: an approver can be chosen, or Go back
                    }
                }
                bool mismatch = !WorkCategory.IsGeneral(dept.Code) && !chosen.BelongsTo(dept.Code);
                if (!mismatch) return FinishAttribution.Create(dir, dept, chosen, false, DateTime.UtcNow);
                string registered = dir.RegisteredDepartmentsText(chosen);
                if (confirm("Department mismatch",
                    "The selected employee belongs to a different department from the department selected for this inspection. Do you want to continue?\n\n" +
                    chosen.Name + ": " + (registered.Length == 0 ? "no department" : registered) + "\nThis inspection: " + dept.Name + "\n\n" +
                    "Proceeding records both departments and your acknowledgement on the inspection and in the bbtech Inspection Hub."))
                {
                    log?.Invoke(false, "Finish inspection: department mismatch acknowledged (" + chosen.EmployeeId + " registered in " + registered + ", inspection department " + dept.Code + ")");
                    return FinishAttribution.Create(dir, dept, chosen, true, DateTime.UtcNow);
                }
            }
        }
    }
}
