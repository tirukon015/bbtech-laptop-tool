using System;
using System.Collections.Generic;
using System.IO;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    public sealed class QcApproversTests
    {
        private static StaffDirectory Dir() => new StaffDirectory
        {
            Departments = { new DirectoryDepartment { Code = "Hardware", Name = "Hardware", Workflow = DepartmentWorkflow.Hardware }, new DirectoryDepartment { Code = "QC", Name = "QC", Workflow = DepartmentWorkflow.Qc } },
            Employees =
            {
                new DirectoryEmployee { EmployeeId = "E1", Ref = "u1", Name = "Hardware Person", Departments = { "Hardware" } },
                new DirectoryEmployee { EmployeeId = "E2", Ref = "u2", Name = "Qc Person", Departments = { "QC" } },
            },
        };

        [Fact]
        public void Until_the_Hub_sends_a_list_the_QC_department_decides()
        {
            var dir = Dir(); var a = QcApprovers.Unknown();
            Assert.False(a.MayPass(dir, dir.Employee("E1")));
            Assert.True(a.MayPass(dir, dir.Employee("E2")));
            Assert.False(a.MayPass(dir, null));
            Assert.Equal(new List<string> { "Qc Person" }, a.Names(dir));
        }

        [Fact]
        public void The_Hubs_list_replaces_the_department_rule_and_survives_on_the_USB()
        {
            var dir = Dir();
            string root = Path.Combine(Path.GetTempPath(), "bbtech-qca-" + Guid.NewGuid().ToString("N"));
            try
            {
                QcApprovers.FromHubList(new[] { "u1" }).Save(root);
                var a = QcApprovers.Load(root);
                Assert.True(a.FromHub);
                Assert.True(a.MayPass(dir, dir.Employee("E1")));     // marked in the Hub
                Assert.False(a.MayPass(dir, dir.Employee("E2")));    // in the QC department but not marked
                // An empty list from the Hub means nobody may pass, not "everyone".
                QcApprovers.FromHubList(new string[0]).Save(root);
                Assert.False(QcApprovers.Load(root).MayPass(dir, dir.Employee("E2")));
                File.WriteAllText(Path.Combine(root, QcApprovers.FileName), "not json");
                Assert.False(QcApprovers.Load(root).FromHub);        // unreadable: back to the department rule
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        }
    }
}
