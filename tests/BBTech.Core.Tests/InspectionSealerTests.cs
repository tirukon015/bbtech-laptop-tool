using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    public class InspectionSealerTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc);

        private static DetectionResult Detection(string serial = "PF3ABCDE") => new DetectionResult
        {
            Brand = "Lenovo", Model = "ThinkPad T14 Gen 3", ModelNumber = "21AH",
            System = new SystemDetails { RawManufacturer = "LENOVO", SerialNumber = serial, SystemUuid = "4C4C4544-0042-3510-8054-B7C04F503033", ComputerName = "DESKTOP-1" },
        };

        private static InspectionRecord Inspection() => new InspectionRecord
        {
            InspectionId = Guid.NewGuid().ToString("N"), StartedAt = Start, CompletedAt = Start.AddMinutes(10), AppVersion = "1.6.0",
            SelectedTests = new List<string> { "Keyboard", "Touchpad", "Battery" }, Status = "COMPLETED",
        };

        private static TestResultRecord Result(string id, string status, bool required = true) => new TestResultRecord
        {
            TestResultId = Guid.NewGuid().ToString("N"), TestId = id, TestName = id, Status = status, Required = required, CompletedAt = Start.AddMinutes(5),
        };

        private static OperatorAttribution Op() => InspectionSealer.Attribution(new SealerOperator { EmployeeId = "kamal", Name = "Kamal", ListedDepartments = new[] { "Hardware" } }, Departments.Hardware);

        [Fact]
        public void TheJournalInspectionId_IsTheRecordInspectionId()
        {
            var insp = Inspection();
            var doc = InspectionSealer.Build(insp, new[] { Result("Keyboard", "PASS") }, Detection(), null, Op(), null, null, InspectionMode.Hardware, "1.7.0", 480);
            Assert.Equal(InspectionId.Parse(insp.InspectionId), doc.InspectionId);
            Assert.Equal(doc.InspectionId.ToString(), SealedInspection.Seal(doc).Document.ItmsRequestId);
        }

        [Fact]
        public void LegacyResults_MapToRecordStatuses_AndTheOutcomeFollows()
        {
            var results = new[] { Result("Keyboard", "PASS"), Result("Touchpad", "TESTING"), Result("Battery", "FAIL") };
            var sealedDoc = SealedInspection.Seal(InspectionSealer.Build(Inspection(), results, Detection(), null, Op(), null, null, InspectionMode.Hardware, "1.7.0", 480)).Document;
            Assert.Equal(TestStatus.Pass, sealedDoc.Tests.Single(t => t.TestId == "Keyboard").Status);
            Assert.Equal(TestStatus.NotTested, sealedDoc.Tests.Single(t => t.TestId == "Touchpad").Status);
            Assert.Null(sealedDoc.Tests.Single(t => t.TestId == "Touchpad").CompletedAt);
            Assert.Equal(InspectionOutcome.Failed, sealedDoc.Outcome);
        }

        [Fact]
        public void TheLatestResultPerTestCounts_AndDeletedOnesDoNot()
        {
            var first = Result("Keyboard", "FAIL");
            var retest = Result("Keyboard", "PASS");
            var deleted = Result("Battery", "FAIL"); deleted.Deleted = true;
            var doc = InspectionSealer.Build(Inspection(), new[] { first, retest, deleted }, Detection(), null, Op(), null, null, InspectionMode.Hardware, "1.7.0", 480);
            Assert.Single(doc.Tests);
            Assert.Equal(TestStatus.Pass, doc.Tests[0].Status);
        }

        [Fact]
        public void LaptopIdentity_UsesTheFirmwareManufacturer_AndNeverTheHostname()
        {
            var laptop = InspectionSealer.LaptopFrom(Detection());
            Assert.Equal("serial:LENOVO:PF3ABCDE", laptop.Identity.Key);
            Assert.Equal("DESKTOP-1", laptop.Hostname);
            var noSerial = InspectionSealer.LaptopFrom(new DetectionResult { System = new SystemDetails { RawManufacturer = "Acer", ComputerName = "DESKTOP-1" } });
            Assert.False(noSerial.Identity.IsVerified);
        }

        [Fact]
        public void UnknownPlaceholders_AreNotCopiedIntoTheRecord()
        {
            var laptop = InspectionSealer.LaptopFrom(new DetectionResult { System = new SystemDetails { RawManufacturer = "HP", SerialNumber = "5CD1234XYZ" } });
            Assert.Equal("", laptop.Model);
            Assert.Equal("", laptop.ModelNumber);
        }

        [Fact]
        public void DepartmentMismatch_IsRecordedWithAnHonestReason_NotBlocked()
        {
            var a = InspectionSealer.Attribution(new SealerOperator { Name = "Jimmy", ListedDepartments = new[] { "QC" } }, Departments.Hardware);
            Assert.True(a.DepartmentMismatch);
            Assert.Equal("QC", a.ExpectedDepartment);
            Assert.StartsWith("No reason entered", a.MismatchReason);
            var given = InspectionSealer.Attribution(new SealerOperator { Name = "Jimmy", ListedDepartments = new[] { "QC" } }, Departments.Hardware, "Hardware bench short-staffed");
            Assert.Equal("Hardware bench short-staffed", given.MismatchReason);
            Assert.False(InspectionSealer.Attribution(new SealerOperator { Name = "Boss", ListedDepartments = new[] { "QC" }, IsAdmin = true }, Departments.Hardware).DepartmentMismatch);
            Assert.False(InspectionSealer.Attribution(new SealerOperator { Name = "New" }, Departments.Hardware).DepartmentMismatch);
            Assert.Throws<InvalidOperationException>(() => InspectionSealer.Attribution(null, Departments.Hardware));
        }

        [Fact]
        public void InventoryAndUsb_AreCarriedIntoTheSealedRecord()
        {
            var inv = new TechnicalInventory { CapturedAt = Start };
            inv.Add("battery", "Battery", "WMI").Set("design_capacity_mwh", 57000);
            var usb = new UsbSource(UsbRegistrationId.FromNumber(12), 2);
            var doc = SealedInspection.Seal(InspectionSealer.Build(Inspection(), new[] { Result("Keyboard", "PASS") }, Detection(), inv, Op(), usb, null, InspectionMode.Hardware, "1.7.0", 480)).Document;
            Assert.Equal("BBT-USB-0012", doc.Usb.RegistrationId.ToString());
            Assert.Equal(2, doc.Usb.Generation);
            Assert.Equal("57000", doc.Components.Single().Get("design_capacity_mwh"));
        }
    
        [Fact]
        public void SystemDiskEvidence_IsCopiedBySerial_AndNeverGuessed()
        {
            RecordComponent Drive(string serial) => new RecordComponent
            {
                Category = "storage", Name = serial ?? "no serial",
                Values = serial == null ? new List<RecordValue>() : new List<RecordValue> { new RecordValue { Field = "serial_number", Value = serial, Status = ValueStatus.Ok, Evidence = Evidence.Detected } },
            };
            var comps = new List<RecordComponent> { Drive("DATA-0001-XYZ"), Drive("0000_0000_SYS1_2345."), Drive("UNANSWERED1"), Drive(null) };
            var det = new DetectionResult
            {
                StorageDevices = new List<StorageDevice>
                {
                    new StorageDevice { SerialNumber = "DATA0001XYZ", IsSystemDisk = false },
                    new StorageDevice { SerialNumber = "00000000SYS12345", IsSystemDisk = true },
                    new StorageDevice { SerialNumber = "UNANSWERED1", IsSystemDisk = null },
                },
            };
            InspectionSealer.MarkSystemDisk(comps, det);
            Assert.Equal("false", comps[0].Get("system_disk"));
            Assert.Equal("true", comps[1].Get("system_disk"));
            Assert.Null(comps[2].Find("system_disk"));
            Assert.Null(comps[3].Find("system_disk"));

            var doc = InspectionDocumentTests.NewHardwareDocument();
            doc.Components = comps;
            var drives = (List<object>)ItmsPayloadBuilder.Build(SealedInspection.Seal(doc))["storage_devices"];
            Assert.Equal(true, ((Dictionary<string, object>)drives[0])["is_system_drive"]);
        }

        private static TestResultRecord Rec(string dept, string id, string status, int minute) => new TestResultRecord
        {
            TestResultId = Guid.NewGuid().ToString("N"), TestId = id, TestName = id, Status = status, Department = dept, DeviceId = "dev",
            CompletedAt = Start.AddMinutes(minute), Required = true,
        };

        [Fact]
        public void SoftwareQcSession_CoversTheWorkSinceThePreviousDecision_AndNoHardware()
        {
            var firstDecision = Rec(Departments.Qc, QcGate.QcDecisionTestId, "FAIL", 10);
            var decision = Rec(Departments.Qc, QcGate.QcDecisionTestId, "PASS", 30);
            var history = new List<TestResultRecord>
            {
                Rec(Departments.Software, "SoftwareDrivers", "FAIL", 1), firstDecision,
                Rec(Departments.Hardware, "Battery", "PASS", 15), Rec(Departments.Software, LifecycleEvents.SoftwareHandover, "PASS", 16),
                Rec(Departments.Software, "SoftwareDrivers", "PASS", 20), Rec(Departments.Qc, "QcCosmetic", "PASS", 25), decision,
                Rec(Departments.Software, "SoftwareOffice", "PASS", 40),
            };
            var session = InspectionSealer.SoftwareQcSession(history, decision, "2.0.0").Value;
            Assert.Equal(decision.TestResultId, session.Inspection.InspectionId);
            Assert.Equal(Start.AddMinutes(20), session.Inspection.StartedAt);
            Assert.Equal(new[] { "SoftwareDrivers", "QcCosmetic", QcGate.QcDecisionTestId }, session.Results.Select(r => r.TestId).ToArray());
            Assert.Equal("PASS", session.Results.Single(r => r.TestId == "SoftwareDrivers").Status);

            var doc = InspectionSealer.Build(session.Inspection, session.Results, Detection(), null,
                InspectionSealer.Attribution(new SealerOperator { EmployeeId = "nadia", Name = "Nadia", ListedDepartments = new[] { "QC" } }, Departments.Qc),
                null, null, InspectionMode.SoftwareQc, "2.0.0", 480);
            Assert.Equal(InspectionMode.SoftwareQc, doc.Mode);
            Assert.Equal(InspectionOutcome.Passed, SealedInspection.Seal(doc).Document.Outcome);
            // The same decision always gives the same inspection id.
            Assert.Equal(session.Inspection.InspectionId, InspectionSealer.SoftwareQcSession(history, decision, "2.0.0").Value.Inspection.InspectionId);
        }

        [Fact]
        public void SoftwareQcSession_AQcFail_MakesTheInspectionFailed_AndOtherRecordsAreRefused()
        {
            var decision = Rec(Departments.Qc, QcGate.QcDecisionTestId, "FAIL", 5);
            var session = InspectionSealer.SoftwareQcSession(new[] { Rec(Departments.Qc, "QcCosmetic", "PASS", 1), decision }, decision, "2.0.0").Value;
            var doc = InspectionSealer.Build(session.Inspection, session.Results, Detection(), null, Op(), null, null, InspectionMode.SoftwareQc, "2.0.0", 480);
            Assert.Equal(InspectionOutcome.Failed, SealedInspection.Seal(doc).Document.Outcome);
            Assert.Null(InspectionSealer.SoftwareQcSession(new[] { decision }, Rec(Departments.Qc, "QcCosmetic", "PASS", 1), "2.0.0"));
        }

        [Fact]
        public void DefaultHardwareChecklist_IsTheSameEverywhere()
        {
            Assert.Equal(TestDefinitionSet.DefaultHardwareIds, TestCatalog.RequiredTests.Select(t => t.ToString()).ToArray());
            Assert.Equal("Screen Colour", TestText.Name(HardwareTest.ScreenColour));
            Assert.Contains(nameof(HardwareTest.ScreenColour), QcRequirements.Default().Required(Departments.Hardware));
            Assert.False(TestCatalog.IsRequired(HardwareTest.Speaker));                       // Advanced Testing now
            Assert.True(LifecycleEvents.IsEvidence(LifecycleEvents.HardwareInspectionSaved)); // never a test result
        }

        [Fact]
        public void HardwareSession_TakesTheLatestResultSinceTheLastSave_AndMarksMissingDefaultsNotTested()
        {
            var previousSave = Rec(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", 10);
            var saved = Rec(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", 30);
            var history = new List<TestResultRecord>
            {
                Rec(Departments.Hardware, "Keyboard", "FAIL", 5), previousSave,
                Rec(Departments.Hardware, "Keyboard", "FAIL", 12), Rec(Departments.Hardware, "Keyboard", "PASS", 14),
                Rec(Departments.Hardware, "Camera", "PASS", 15), Rec(Departments.Software, "SoftwareDrivers", "PASS", 16),
                Rec(Departments.Hardware, LifecycleEvents.DeviceSnapshot, "PASS", 17), saved,
                Rec(Departments.Hardware, "Battery", "PASS", 40),
            };
            var mandatory = TestCatalog.RequiredTests.Select(t => t.ToString()).ToList();
            var session = InspectionSealer.HardwareSession(history, saved, "2.0.0", mandatory).Value;
            Assert.Equal(saved.TestResultId, session.Inspection.InspectionId);
            Assert.Equal("PASS", session.Results.Single(r => r.TestId == "Keyboard").Status);
            Assert.False(session.Results.Single(r => r.TestId == "Camera").Required);           // advanced test, recorded, optional
            Assert.DoesNotContain(session.Results, r => r.TestId == "SoftwareDrivers" || r.TestId == LifecycleEvents.DeviceSnapshot);
            Assert.Equal("NOT TESTED", session.Results.Single(r => r.TestId == "Battery").Status); // the Battery PASS came after the save
            Assert.Equal(mandatory.Count + 1, session.Results.Count);

            // 2.4.2: a save after reworking one test describes the whole laptop: tests not run again keep their latest result.
            var first = Rec(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", 50);
            var second = Rec(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", 70);
            var rework = new List<TestResultRecord>();
            int minute = 41;
            foreach (string id in mandatory) rework.Add(Rec(Departments.Hardware, id, id == "Keyboard" ? "FAIL" : "PASS", minute++ > 49 ? 49 : minute));
            rework.Add(first); rework.Add(Rec(Departments.Hardware, "Keyboard", "PASS", 60)); rework.Add(second);
            var alone = InspectionSealer.HardwareSession(rework, second, "2.4.2", mandatory).Value;
            Assert.Equal("NOT TESTED", alone.Results.First(r => r.TestId != "Keyboard").Status);
            var carried = InspectionSealer.HardwareSession(rework, second, "2.4.2", mandatory, carryForward: true).Value;
            Assert.Equal(mandatory.Count, carried.Results.Count);
            Assert.All(carried.Results, r => Assert.Equal("PASS", r.Status));
            Assert.Null(InspectionSealer.HardwareSession(rework.Where(r => r.TestId != "Keyboard" || r.Status != "PASS").ToList(), second, "2.4.2", mandatory, carryForward: true));   // nothing new since the last save

            var doc = InspectionSealer.Build(session.Inspection, session.Results, Detection(), null, Op(), null, null, InspectionMode.Hardware, "2.0.0", 480);
            Assert.Equal(InspectionOutcome.Incomplete, SealedInspection.Seal(doc).Document.Outcome);
        }

        [Fact]
        public void HardwareSession_NeedsASaveEventAndAtLeastOneHardwareResult()
        {
            var saved = Rec(Departments.Hardware, LifecycleEvents.HardwareInspectionSaved, "PASS", 30);
            Assert.Null(InspectionSealer.HardwareSession(new[] { saved }, saved, "2.0.0", new[] { "Keyboard" }));
            var keyboard = Rec(Departments.Hardware, "Keyboard", "PASS", 1);
            Assert.Null(InspectionSealer.HardwareSession(new[] { keyboard, saved }, keyboard, "2.0.0", new[] { "Keyboard" }));
            var all = TestCatalog.RequiredTests.Select((t, i) => Rec(Departments.Hardware, t.ToString(), "PASS", i + 1)).Concat(new[] { saved }).ToList();
            var session = InspectionSealer.HardwareSession(all, saved, "2.0.0", TestCatalog.RequiredTests.Select(t => t.ToString())).Value;
            var doc = InspectionSealer.Build(session.Inspection, session.Results, Detection(), null, Op(), null, null, InspectionMode.Hardware, "2.0.0", 480);
            Assert.Equal(InspectionOutcome.Passed, SealedInspection.Seal(doc).Document.Outcome);
        }
}
}
