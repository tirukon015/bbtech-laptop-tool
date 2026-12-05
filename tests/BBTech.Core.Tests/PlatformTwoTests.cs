using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Platform 2.0: General Testing vs Departmental Work, Hub-published checklists, Hub-managed Wi-Fi, portability.</summary>
    public sealed class PlatformTwoTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-p2-" + Guid.NewGuid().ToString("N"));
        private string FilePath => Path.Combine(_dir, "config", "settings.dat");
        public void Dispose() { try { System.IO.Directory.Delete(_dir, true); } catch { } }

        private static StaffDirectory Staff()
        {
            var d = new StaffDirectory();
            d.Departments.Add(new DirectoryDepartment { Code = "Packing", Name = "Packing", Workflow = DepartmentWorkflow.Checklist, SortOrder = 1 });
            d.Departments.Add(new DirectoryDepartment { Code = "Laptop Service", Name = "Laptop Service", Workflow = DepartmentWorkflow.Hardware, SortOrder = 2 });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "T-100", Ref = "u-100", Name = "Test Packer", Departments = { "Packing" } });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "T-200", Ref = "u-200", Name = "Test Service", Departments = { "Laptop Service" } });
            return d;
        }

        private static TestDefinitionSet Defs()
        {
            var list = TestDefinitionSet.BuiltIn().Definitions.ToList();
            list.Add(new TestDefinition
            {
                Id = "dept.packing.box", Name = "Box sealed", Instructions = "Seal the box with tape.", ExpectedResult = "No gaps", EvidenceRequirement = EvidenceRequirement.CommentOnFail,
                Assignments = { new TestAssignment { Department = "Packing", Mandatory = true, Order = 1 } },
            });
            list.Add(new TestDefinition
            {
                Id = "dept.packing.label", Name = "Label printed", EvidenceRequirement = EvidenceRequirement.None,
                Assignments = { new TestAssignment { Department = "Packing", Mandatory = false, SkipAllowed = true, Order = 2 } },
            });
            return new TestDefinitionSet(2, "2026-12-06T00:00:00Z", "test-admin", list);
        }

        // ------------------------------------------------------------------ work category and attribution

        [Fact]
        public void GeneralTesting_NeverRaisesADepartmentMismatch_AndIsRecordedAsGeneral()
        {
            var d = Staff();
            var a = FinishAttribution.Create(d, WorkCategory.GeneralContext(), d.Employee("T-100"), false, DateTime.UtcNow);
            var op = a.ToOperator();
            Assert.False(op.DepartmentMismatch);
            Assert.Equal(WorkCategory.General, op.WorkCategory);
            Assert.Equal("u-100", op.EmployeeRef);      // the permanent Hub reference
            Assert.Equal("T-100", op.EmployeeId);       // the editable employee ID, as it was then
            var back = OperatorAttribution.FromMap(op.ToMap());
            Assert.Equal(WorkCategory.General, back.WorkCategory);
            Assert.Equal("u-100", back.EmployeeRef);
        }

        [Fact]
        public void DepartmentalWork_ByAnotherDepartment_IsAllowedOnlyWithTheAcknowledgement()
        {
            var d = Staff();
            Assert.Throws<InvalidOperationException>(() => FinishAttribution.Create(d, d.Department("Packing"), d.Employee("T-200"), false, DateTime.UtcNow));
            var op = FinishAttribution.Create(d, d.Department("Packing"), d.Employee("T-200"), true, DateTime.UtcNow).ToOperator();
            Assert.True(op.DepartmentMismatch);
            Assert.True(op.MismatchOverride);
            Assert.Equal(WorkCategory.Departmental, op.WorkCategory);
            Assert.Equal("Packing", op.DepartmentCode);
            Assert.Equal("Laptop Service", op.ExpectedDepartment);
        }

        [Fact]
        public void AGeneralSession_IsMarkedGeneral_AndEveryWorkIsAllowed()
        {
            var s = SettingsStore.Load(FilePath);
            var op = s.StartGeneralSession();
            Assert.True(s.InGeneralTesting);
            Assert.True(op.CanAccessHardware && op.CanAccessQc && op.CanAccessSoftware);
            Assert.False(op.IsAdmin);
            s.ResetSession();
            Assert.False(s.InGeneralTesting);
        }

        [Fact]
        public void TheDirectory_KeepsThePermanentReference_SeparateFromTheEditableId()
        {
            var json = Staff().ToJson();
            var back = StaffDirectory.FromJson(json);
            Assert.Equal("u-100", back.Employee("T-100").Ref);
        }

        // ------------------------------------------------------------------ departmental checklist

        [Fact]
        public void TheChecklist_ComesFromTheHub_InOrder_AndOnlyForThatDepartment()
        {
            var items = DepartmentChecklist.For(Defs(), "Packing");
            Assert.Equal(new[] { "dept.packing.box", "dept.packing.label" }, items.Select(i => i.Id));
            Assert.Empty(DepartmentChecklist.For(Defs(), "Nobody"));
        }

        [Fact]
        public void Finish_IsBlocked_UntilMandatoryTasksAndRequiredCommentsAreDone()
        {
            var items = DepartmentChecklist.For(Defs(), "Packing");
            Assert.Contains(DepartmentChecklist.Problems(items, new ChecklistAnswer[0]), p => p.Contains("Box sealed"));
            var failNoComment = new[] { new ChecklistAnswer { TestId = "dept.packing.box", Status = TestStatus.Fail } };
            Assert.Contains(DepartmentChecklist.Problems(items, failNoComment), p => p.Contains("explain"));
            var ok = new[] { new ChecklistAnswer { TestId = "dept.packing.box", Status = TestStatus.Fail, Comment = "tape torn" } };
            Assert.Empty(DepartmentChecklist.Problems(items, ok));
            Assert.NotEmpty(DepartmentChecklist.Problems(new List<ChecklistItem>(), ok));   // an empty checklist cannot be finished
        }

        [Fact]
        public void SkipRules_AreReadByDepartmentCode_EvenWhenTheDisplayNameDiffers()
        {
            // Hub department code "PACK", display name "Packing & Dispatch": settings are published under the code.
            var list = TestDefinitionSet.BuiltIn().Definitions.ToList();
            list.Add(new TestDefinition
            {
                Id = "dept.pack.label", Name = "Label printed", EvidenceRequirement = EvidenceRequirement.None,
                Assignments = { new TestAssignment { Department = "PACK", Mandatory = true, SkipAllowed = true, Order = 1 } },
            });
            var defs = new TestDefinitionSet(3, "2026-12-06T00:00:00Z", "test-admin", list);
            var items = DepartmentChecklist.For(defs, "PACK");
            var answers = new[] { new ChecklistAnswer { TestId = "dept.pack.label", Status = TestStatus.Skipped, Comment = "no printer today" } };
            Assert.Empty(DepartmentChecklist.Problems(items, answers));
            var now = new DateTime(2026, 12, 6, 3, 0, 0, DateTimeKind.Utc);
            var built = DepartmentChecklist.BuildRecords(items, answers, "PACK", "dev-1", now.AddMinutes(-5), now, "2.1.1");
            Assert.Equal("PACK", built.results.Single().Department);

            var d = new StaffDirectory();
            d.Departments.Add(new DirectoryDepartment { Code = "PACK", Name = "Packing & Dispatch", Workflow = DepartmentWorkflow.Checklist, SortOrder = 1 });
            d.Employees.Add(new DirectoryEmployee { EmployeeId = "T-300", Ref = "u-300", Name = "Test Packer", Departments = { "PACK" } });
            var who = FinishAttribution.Create(d, d.Department("PACK"), d.Employee("T-300"), false, now).ToOperator();
            var detection = new DetectionResult { Brand = "Lenovo", Model = "T14", System = new SystemDetails { SerialNumber = "PF3TEST9", SystemUuid = "4C4C4544-0042-3510-8054-B7C04F503039" } };
            var doc = InspectionSealer.Build(built.inspection, built.results, detection, null, who, null, defs, InspectionMode.Checklist, "2.1.1", 480);
            var t = doc.Tests.Single(x => x.TestId == "dept.pack.label");
            Assert.True(t.SkipAllowed);                                   // was false when looked up by the display name
        }

        [Fact]
        public void AChecklistInspection_SealsAsChecklistMode_WithItsOwnNewId_AndVerifies()
        {
            var defs = Defs();
            var items = DepartmentChecklist.For(defs, "Packing");
            var answers = new[] { new ChecklistAnswer { TestId = "dept.packing.box", Status = TestStatus.Pass } };
            var now = new DateTime(2026, 12, 6, 3, 0, 0, DateTimeKind.Utc);
            var one = DepartmentChecklist.BuildRecords(items, answers, "Packing", "dev-1", now.AddMinutes(-5), now, "2.0.0");
            var two = DepartmentChecklist.BuildRecords(items, answers, "Packing", "dev-1", now.AddMinutes(-5), now, "2.0.0");
            Assert.NotEqual(one.inspection.InspectionId, two.inspection.InspectionId);   // a new inspection, never a duplicate id
            Assert.Single(one.results);                                                   // the unanswered optional task is left out

            var d = Staff();
            var who = FinishAttribution.Create(d, d.Department("Packing"), d.Employee("T-100"), false, now).ToOperator();
            var detection = new DetectionResult { Brand = "Lenovo", Model = "T14", System = new SystemDetails { SerialNumber = "PF3TEST1", SystemUuid = "4C4C4544-0042-3510-8054-B7C04F503033" } };
            var doc = InspectionSealer.Build(one.inspection, one.results, detection, null, who, null, defs, InspectionMode.Checklist, "2.0.0", 480);
            var sealedDoc = SealedInspection.Seal(doc);
            Assert.Equal(InspectionMode.Checklist, sealedDoc.Document.Mode);
            Assert.Equal(WorkCategory.Departmental, sealedDoc.Document.Operator.WorkCategory);
            Assert.Equal(TestStatus.Pass, sealedDoc.Document.Tests.Single().Status);
            Assert.Empty(sealedDoc.Document.Validate());
        }

        // ------------------------------------------------------------------ Hub-managed Wi-Fi

        private static WorkplaceWifi Wifi(string password = "test-only-pass-1") => new WorkplaceWifi
        {
            Networks = { new WorkplaceWifiNetwork { Ssid = "BBTECH-TEST", Security = "WPA2", Password = password }, new WorkplaceWifiNetwork { Ssid = "BBTECH-GUEST", Security = "OPEN" } },
        };

        [Fact]
        public void TheWifiList_IsAcceptedOnlyWithTheHashTheHubPublished()
        {
            var w = Wifi();
            Assert.Equal(2, WorkplaceWifi.FromJson(w.ToJson(), w.Sha256).Networks.Count);
            Assert.ThrowsAny<Exception>(() => WorkplaceWifi.FromJson(w.ToJson(), Wifi("other-pass-22").Sha256));
        }

        [Fact]
        public void TheHubWifiList_ReplacesTheLocalOne_KeepsIdsBySsid_AndBumpsOnlyChangedNetworks()
        {
            var s = SettingsStore.Load(FilePath);
            Assert.Equal(2, s.ApplyHubWifi(Wifi()));
            var first = s.WifiNetworks.ToDictionary(n => n.Ssid);
            Assert.Equal(Wifi().Sha256, s.Settings.HubWifiSha256);

            s.ApplyHubWifi(Wifi("changed-pass-33"));
            var second = SettingsStore.Load(FilePath).WifiNetworks.ToDictionary(n => n.Ssid);
            Assert.Equal(first["BBTECH-TEST"].NetworkId, second["BBTECH-TEST"].NetworkId);
            Assert.Equal(first["BBTECH-TEST"].Version + 1, second["BBTECH-TEST"].Version);
            Assert.Equal(first["BBTECH-GUEST"].Version, second["BBTECH-GUEST"].Version);
            Assert.Equal("", second["BBTECH-GUEST"].Password);

            s.ApplyHubWifi(new WorkplaceWifi());
            Assert.Empty(SettingsStore.Load(FilePath).WifiNetworks);
        }

        // ------------------------------------------------------------------ portability

        [Fact]
        public void TheRecordedAuthorization_CarriesTheBindingPolicy()
        {
            var s = SettingsStore.Load(FilePath);
            var at = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
            s.RecordAuthorization("pc-a", "AAAA-1111", at, 7, null);
            Assert.False(SettingsStore.Load(FilePath).Authorization.BindComputer);
            Assert.Equal(ActivationState.OfflineAllowed, ActivationPolicy.Offline(SettingsStore.Load(FilePath).Authorization, "pc-b", "AAAA-1111", at.AddHours(1), "2.0.0").State);
            s.RecordAuthorization("pc-a", "AAAA-1111", at, 7, null, bindComputer: true);
            Assert.Equal(ActivationState.NeedsConnection, ActivationPolicy.Offline(SettingsStore.Load(FilePath).Authorization, "pc-b", "AAAA-1111", at.AddHours(1), "2.0.0").State);
        }
    }
}
