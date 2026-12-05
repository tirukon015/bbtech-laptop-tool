using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BBTech.Core.Records
{
    /// <summary>The desktop workflow a department opens. The administrator assigns one per department.</summary>
    public static class DepartmentWorkflow
    {
        public const string Hardware = "HARDWARE";
        public const string Software = "SOFTWARE";
        public const string Qc = "QC";
        public const string Ecommerce = "ECOMMERCE";
        /// <summary>A department whose work is the checklist the administrator publishes for it in the Hub.</summary>
        public const string Checklist = "CHECKLIST";
        public static readonly string[] All = { Hardware, Software, Qc, Ecommerce, Checklist };

        /// <summary>The desktop view name used by the existing workflow screens.</summary>
        public static string ViewName(string workflow)
        {
            switch ((workflow ?? "").ToUpperInvariant())
            {
                case Software: return "Software";
                case Qc: return "QC";
                case Ecommerce: return "E-Commerce";
                case Checklist: return "Checklist";
                default: return "Hardware";
            }
        }

        public static bool IsValid(string workflow) => All.Contains((workflow ?? "").ToUpperInvariant());
    }

    /// <summary>
    /// The two kinds of work on the start screen. General Testing is open to every employee and has no department;
    /// Departmental Work runs a department's workflow. Neither restricts who may do it: the department is the work's
    /// context, recorded for accountability, never a permission.
    /// </summary>
    public static class WorkCategory
    {
        public const string General = "GENERAL";
        public const string Departmental = "DEPARTMENTAL";
        /// <summary>Session code and record department code used for General Testing.</summary>
        public const string GeneralCode = "GENERAL";
        public const string GeneralName = "General Testing";
        public static bool IsKnown(string c) => c == General || c == Departmental;
        public static DirectoryDepartment GeneralContext() => new DirectoryDepartment { Code = GeneralCode, Name = GeneralName, Workflow = "GENERAL" };
        public static bool IsGeneral(string departmentCode) => string.Equals(departmentCode, GeneralCode, StringComparison.OrdinalIgnoreCase);
    }

    public sealed class DirectoryDepartment
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string Workflow { get; set; } = DepartmentWorkflow.Hardware;
        public int SortOrder { get; set; }
    }

    public sealed class DirectoryEmployee
    {
        /// <summary>The employee ID people see and the administrator may edit.</summary>
        public string EmployeeId { get; set; }
        /// <summary>The Hub's permanent reference for this employee (unchanged when the employee ID is edited).</summary>
        public string Ref { get; set; }
        public string Name { get; set; }
        /// <summary>Department codes the employee is registered in (may be several).</summary>
        public List<string> Departments { get; set; } = new List<string>();

        public bool BelongsTo(string departmentCode) =>
            Departments.Any(d => string.Equals(d, departmentCode, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The departments and employees an administrator registered in the bbtech Inspection Hub, as delivered to the
    /// desktop app. Only active departments and active employees are included, so a disabled employee is no longer
    /// offered for new inspections once the app has this version. Identified by the SHA-256 of its canonical JSON.
    /// Inspections already made keep the names and departments they were sealed with.
    /// </summary>
    public sealed class StaffDirectory
    {
        public const string Format = "bbtech-staff-directory/1";

        public List<DirectoryDepartment> Departments { get; set; } = new List<DirectoryDepartment>();
        public List<DirectoryEmployee> Employees { get; set; } = new List<DirectoryEmployee>();
        public string PublishedAt { get; set; } = "";

        public string Sha256 => HashOf(ToJson());

        public DirectoryDepartment Department(string code) =>
            Departments.FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.OrdinalIgnoreCase));

        public DirectoryEmployee Employee(string id) =>
            Employees.FirstOrDefault(e => string.Equals(e.EmployeeId, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>Employees to offer at Finish Inspection: the inspection department's own first, then everyone else, each by name.</summary>
        public List<DirectoryEmployee> ForFinish(string departmentCode) =>
            Employees.OrderBy(e => e.BelongsTo(departmentCode) ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The employee's registered department names, for the record and the warning.</summary>
        public string RegisteredDepartmentsText(DirectoryEmployee e) =>
            e == null ? "" : string.Join(", ", e.Departments.Select(c => Department(c)?.Name ?? c));

        public string ToJson()
        {
            var map = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["format"] = Format,
                ["published_at"] = PublishedAt ?? "",
                ["departments"] = Departments.OrderBy(d => d.SortOrder).ThenBy(d => d.Code, StringComparer.Ordinal).Select(d => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["code"] = d.Code, ["name"] = d.Name, ["workflow"] = d.Workflow, ["sort_order"] = (long)d.SortOrder,
                }).ToList(),
                ["employees"] = Employees.OrderBy(e => e.EmployeeId, StringComparer.Ordinal).Select(e => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["employee_id"] = e.EmployeeId, ["employee_ref"] = e.Ref ?? e.EmployeeId, ["name"] = e.Name,
                    ["departments"] = e.Departments.OrderBy(x => x, StringComparer.Ordinal).Cast<object>().ToList(),
                }).ToList(),
            };
            return CanonicalJson.Write(map);
        }

        public static string HashOf(string json)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(new UTF8Encoding(false).GetBytes(json ?? "")).Select(b => b.ToString("x2")));
        }

        /// <summary>Parses a directory. With <paramref name="expectedSha256"/>, a copy whose hash differs is refused (FormatException).</summary>
        public static StaffDirectory FromJson(string json, string expectedSha256 = null)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("The staff directory is not a JSON object.");
            if (CanonicalJson.Str(m, "format") != Format) throw new FormatException("Unknown staff directory format.");
            var d = new StaffDirectory { PublishedAt = CanonicalJson.Str(m, "published_at") ?? "" };
            foreach (var o in (m.TryGetValue("departments", out object ds) ? ds as List<object> : null) ?? new List<object>())
            {
                if (!(o is Dictionary<string, object> x)) continue;
                string code = CanonicalJson.Str(x, "code");
                if (string.IsNullOrWhiteSpace(code)) throw new FormatException("A department has no code.");
                string wf = CanonicalJson.Str(x, "workflow");
                if (!DepartmentWorkflow.IsValid(wf)) throw new FormatException("Department " + code + " has an unknown workflow.");
                d.Departments.Add(new DirectoryDepartment
                {
                    Code = code, Name = CanonicalJson.Str(x, "name") ?? code, Workflow = wf.ToUpperInvariant(),
                    SortOrder = x.TryGetValue("sort_order", out object so) && so is long l ? (int)l : 0,
                });
            }
            foreach (var o in (m.TryGetValue("employees", out object es) ? es as List<object> : null) ?? new List<object>())
            {
                if (!(o is Dictionary<string, object> x)) continue;
                string id = CanonicalJson.Str(x, "employee_id"), name = CanonicalJson.Str(x, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) throw new FormatException("An employee has no id or name.");
                d.Employees.Add(new DirectoryEmployee
                {
                    EmployeeId = id, Name = name, Ref = CanonicalJson.Str(x, "employee_ref") ?? id,
                    Departments = ((x.TryGetValue("departments", out object dl) ? dl as List<object> : null) ?? new List<object>()).OfType<string>().ToList(),
                });
            }
            if (expectedSha256 != null && !string.Equals(d.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("The staff directory does not match its published hash.");
            return d;
        }

        /// <summary>The departments used before the Hub's directory has been received (the app's built-in workflows).</summary>
        public static StaffDirectory BuiltIn() => new StaffDirectory
        {
            Departments =
            {
                new DirectoryDepartment { Code = "Hardware", Name = "Hardware", Workflow = DepartmentWorkflow.Hardware, SortOrder = 1 },
                new DirectoryDepartment { Code = "Software", Name = "Software", Workflow = DepartmentWorkflow.Software, SortOrder = 2 },
                new DirectoryDepartment { Code = "QC", Name = "QC", Workflow = DepartmentWorkflow.Qc, SortOrder = 3 },
                new DirectoryDepartment { Code = "E-Commerce", Name = "E-Commerce", Workflow = DepartmentWorkflow.Ecommerce, SortOrder = 4 },
            },
        };
    }

    /// <summary>The result of choosing who performed an inspection at Finish Inspection.</summary>
    public sealed class FinishAttribution
    {
        public DirectoryEmployee Employee { get; set; }
        public DirectoryDepartment InspectionDepartment { get; set; }
        /// <summary>The employee's registered department name(s).</summary>
        public string RegisteredDepartments { get; set; } = "";
        public bool DepartmentMismatch { get; set; }
        /// <summary>True when the employee confirmed "Proceed Anyway" for a department mismatch.</summary>
        public bool OverrideAcknowledged { get; set; }
        public string AttributedAt { get; set; } = "";

        /// <summary>
        /// Builds the attribution. A mismatch must be acknowledged (Proceed Anyway); otherwise an
        /// <see cref="InvalidOperationException"/> is thrown so the caller goes back.
        /// </summary>
        public static FinishAttribution Create(StaffDirectory directory, DirectoryDepartment inspectionDepartment, DirectoryEmployee employee,
            bool proceedAnyway, DateTime utcNow)
        {
            if (inspectionDepartment == null) throw new InvalidOperationException("Choose the department first.");
            if (employee == null) throw new InvalidOperationException("Choose who performed this inspection.");
            // General Testing has no department, so there is nothing to mismatch.
            bool general = Records.WorkCategory.IsGeneral(inspectionDepartment.Code);
            bool mismatch = !general && !employee.BelongsTo(inspectionDepartment.Code);
            if (mismatch && !proceedAnyway) throw new InvalidOperationException("The employee belongs to a different department.");
            return new FinishAttribution
            {
                Employee = employee, InspectionDepartment = inspectionDepartment,
                RegisteredDepartments = directory?.RegisteredDepartmentsText(employee) ?? string.Join(", ", employee.Departments),
                DepartmentMismatch = mismatch, OverrideAcknowledged = mismatch && proceedAnyway,
                AttributedAt = RecordTime.Utc(utcNow), WorkCategory = general ? Records.WorkCategory.General : Records.WorkCategory.Departmental,
            };
        }

        public string WorkCategory { get; set; } = Records.WorkCategory.Departmental;

        /// <summary>The record's operator section: department = the inspection department; employee = the performer.</summary>
        public OperatorAttribution ToOperator() => new OperatorAttribution
        {
            EmployeeId = Employee.EmployeeId, EmployeeRef = Employee.Ref ?? Employee.EmployeeId, Name = Employee.Name, WorkCategory = WorkCategory,
            Department = InspectionDepartment.Name, DepartmentCode = InspectionDepartment.Code,
            ExpectedDepartment = RegisteredDepartments,
            ForceMismatch = DepartmentMismatch,
            MismatchReason = DepartmentMismatch ? "Cross-department work: the employee chose Proceed Anyway at Finish Inspection." : null,
            MismatchOverride = OverrideAcknowledged,
            AttributedAt = AttributedAt,
            IdentityAssurance = OperatorAttribution.SelectedAtFinish,
        };
    }
}
