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
}
