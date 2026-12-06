using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Identity;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    public class CanonicalJsonTests
    {
        [Fact]
        public void Write_SortsKeysAndOmitsWhitespace()
        {
            var doc = new Dictionary<string, object> { ["b"] = 2L, ["a"] = new List<object> { true, null, "x" }, ["A"] = false };
            Assert.Equal("{\"A\":false,\"a\":[true,null,\"x\"],\"b\":2}", CanonicalJson.Write(doc));
        }

        [Fact]
        public void SameContentInAnyKeyOrder_HasTheSameHash()
        {
            object a = CanonicalJson.Parse("{\"x\":1,\"y\":{\"p\":\"q\",\"r\":[1,2]}}");
            object b = CanonicalJson.Parse(" { \"y\" : { \"r\" : [ 1 , 2 ], \"p\" : \"q\" } ,\n \"x\" : 1 } ");
            Assert.Equal(CanonicalJson.Sha256Hex(a), CanonicalJson.Sha256Hex(b));
        }

        [Fact]
        public void RoundTrip_PreservesStringsWithEscapesAndUnicode()
        {
            string text = "line1\nline2\t\"quoted\" \\ back / slash \u0001 °C é 日本";
            var doc = new Dictionary<string, object> { ["s"] = text };
            var back = (Dictionary<string, object>)CanonicalJson.Parse(CanonicalJson.Write(doc));
            Assert.Equal(text, back["s"]);
        }

        [Theory]
        [InlineData("{\"a\":1.5}")]
        [InlineData("{\"a\":1e3}")]
        [InlineData("{\"a\":1,\"a\":2}")]
        [InlineData("{\"a\":01}")]
        [InlineData("{\"a\":-0}")]
        [InlineData("{\"a\":99999999999999999999}")]
        [InlineData("{\"a\":1} trailing")]
        [InlineData("{\"a\":\"unterminated}")]
        [InlineData("{'a':1}")]
        [InlineData("")]
        public void Parse_RejectsWhatTheCanonicalFormCannotRepresent(string json)
        {
            Assert.Throws<FormatException>(() => CanonicalJson.Parse(json));
        }

        [Fact]
        public void Write_RejectsFloatingPointValues()
        {
            Assert.Throws<FormatException>(() => CanonicalJson.Write(new Dictionary<string, object> { ["wear"] = 12.5 }));
        }

        [Fact]
        public void ParseLenient_ReadsForeignJsonWithFractions()
        {
            var m = LenientJson.ParseObject("{\"success\":true,\"ratio\":0.5,\"n\":3,\"n\":4}");
            Assert.Equal(true, m["success"]);
            Assert.Equal(0.5m, m["ratio"]);
            Assert.Equal(4L, m["n"]);
            Assert.Null(LenientJson.ParseObject("[1,2]"));
            Assert.Throws<FormatException>(() => LenientJson.ParseObject("<html>Bad gateway</html>"));
        }

        [Fact]
        public void Parse_RejectsExcessiveNesting()
        {
            string deep = new string('[', 200) + new string(']', 200);
            Assert.Throws<FormatException>(() => CanonicalJson.Parse(deep));
        }
    }

    public class IdentifierTests
    {
        [Fact]
        public void InspectionId_IsDashedLowerCase_WhichIsWhatItmsValidates()
        {
            string text = InspectionId.New().ToString();
            Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", text);
        }

        [Fact]
        public void InspectionId_AcceptsTheOld32DigitForm_AndNormalisesIt()
        {
            var g = Guid.NewGuid();
            Assert.True(InspectionId.TryParse(g.ToString("N").ToUpperInvariant(), out InspectionId id));
            Assert.Equal(g.ToString("D"), id.ToString());
            Assert.Equal(InspectionId.Parse(g.ToString("D")), id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not-a-guid")]
        [InlineData("00000000-0000-0000-0000-000000000000")]
        public void InspectionId_RejectsEmptyAndMalformed(string text)
        {
            Assert.False(InspectionId.TryParse(text, out _));
        }

        [Fact]
        public void TwoNewInspectionIds_AreDifferent()
        {
            Assert.NotEqual(InspectionId.New(), InspectionId.New());
        }

        [Theory]
        [InlineData("BBT-USB-0007", "BBT-USB-0007", 7)]
        [InlineData(" bbt-usb-0007 ", "BBT-USB-0007", 7)]
        [InlineData("BBT-USB-00007", "BBT-USB-0007", 7)]
        [InlineData("BBT-USB-12345", "BBT-USB-12345", 12345)]
        public void UsbRegistrationId_ParsesToOneCanonicalSpelling(string input, string expected, int number)
        {
            Assert.True(UsbRegistrationId.TryParse(input, out UsbRegistrationId id));
            Assert.Equal(expected, id.ToString());
            Assert.Equal(number, id.Number);
            Assert.Equal(UsbRegistrationId.FromNumber(number), id);
        }

        [Theory]
        [InlineData("BBT-USB-7")]
        [InlineData("BBT-USB-0000")]
        [InlineData("USB-0007")]
        [InlineData("BBT-USB-000A")]
        [InlineData("E:")]
        [InlineData("")]
        public void UsbRegistrationId_RejectsEverythingElse(string input)
        {
            Assert.False(UsbRegistrationId.TryParse(input, out _));
        }

        [Fact]
        public void UsbSource_NeedsAnIdAndAGeneration()
        {
            Assert.Throws<ArgumentException>(() => new UsbSource(default(UsbRegistrationId), 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new UsbSource(UsbRegistrationId.FromNumber(1), 0));
        }
    }

    public class LaptopIdentityKeyTests
    {
        private const string Uuid = "4C4C4544-0042-3510-8054-B7C04F503033";

        [Fact]
        public void ManufacturerAndSerial_IsTheFirstChoice()
        {
            var k = LaptopIdentityKey.From("LENOVO", "PF3ABCDE", Uuid, "L1HF2A1005X");
            Assert.Equal(LaptopIdentityMethod.Serial, k.Method);
            Assert.Equal("serial:LENOVO:PF3ABCDE", k.Key);
            Assert.True(k.IsVerified);
        }

        [Fact]
        public void SameLaptop_ReportedWithDifferentSpelling_HasTheSameKey()
        {
            var a = LaptopIdentityKey.From("Dell Inc.", " 5xk-9d42 ", null, null);
            var b = LaptopIdentityKey.From("DELL", "5XK9D42", Uuid, null);
            Assert.Equal(a.Key, b.Key);
            Assert.Equal(a, b);
        }

        [Fact]
        public void SameSerial_DifferentManufacturer_AreDifferentLaptops()
        {
            Assert.NotEqual(LaptopIdentityKey.From("Dell", "ABC12345", null, null).Key, LaptopIdentityKey.From("HP", "ABC12345", null, null).Key);
        }

        [Theory]
        [InlineData("To be filled by O.E.M.")]
        [InlineData("Default string")]
        [InlineData("System Serial Number")]
        [InlineData("00000000")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("AB12")] // too short to be reliable
        public void PlaceholderOrWeakSerial_FallsBackToSystemUuid(string serial)
        {
            var k = LaptopIdentityKey.From("ASUS", serial, Uuid.ToLowerInvariant(), null);
            Assert.Equal(LaptopIdentityMethod.SystemUuid, k.Method);
            Assert.Equal("uuid:" + Uuid, k.Key);
        }

        [Theory]
        [InlineData("00000000-0000-0000-0000-000000000000")]
        [InlineData("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF")]
        [InlineData("03000200-0400-0500-0006-000700080009")]
        [InlineData("garbage")]
        [InlineData(null)]
        public void NoSerialAndPlaceholderUuid_IsUnverified(string uuid)
        {
            var k = LaptopIdentityKey.From("Acer", "Default string", uuid, null);
            Assert.Equal(LaptopIdentityMethod.Unverified, k.Method);
            Assert.False(k.IsVerified);
            Assert.Null(k.Key);
            Assert.False(string.IsNullOrWhiteSpace(k.Reason));
        }

        [Fact]
        public void BoardSerial_IsUsedOnlyWhenPolicyApprovesIt()
        {
            Assert.Equal(LaptopIdentityMethod.Unverified, LaptopIdentityKey.From("Acer", null, null, "NBQ5911001234").Method);
            var k = LaptopIdentityKey.From("Acer", null, null, "NBQ5911001234", allowBoardSerial: true);
            Assert.Equal(LaptopIdentityMethod.Board, k.Method);
            Assert.Equal("board:ACER:NBQ5911001234", k.Key);
        }

        [Fact]
        public void SerialWithoutManufacturer_IsNotEnough_ButUuidStillWorks()
        {
            Assert.Equal(LaptopIdentityMethod.Unverified, LaptopIdentityKey.From("System manufacturer", "PF3ABCDE", null, null).Method);
            Assert.Equal(LaptopIdentityMethod.SystemUuid, LaptopIdentityKey.From("", "PF3ABCDE", Uuid, null).Method);
        }

        [Fact]
        public void TwoUnverifiedIdentities_AreNeverEqual_SoTheyAreNeverMerged()
        {
            var a = LaptopIdentityKey.Unverified("x");
            var b = LaptopIdentityKey.Unverified("x");
            Assert.False(a.Equals(b));
            Assert.NotEqual(a, b);
            Assert.Equal(2, new HashSet<LaptopIdentityKey> { a, b }.Count);
        }

        [Fact]
        public void From_DeviceIdentity_UsesTheSameCleaningRules()
        {
            var device = new DeviceIdentity("LENOVO", "ThinkPad T14 Gen 3", "21AH", "PF3ABCDE", Uuid, "L1HF2A1005X");
            Assert.Equal("serial:LENOVO:PF3ABCDE", LaptopIdentityKey.From(device).Key);
            Assert.Equal(LaptopIdentityMethod.Unverified, LaptopIdentityKey.From((DeviceIdentity)null).Method);
        }

        [Fact]
        public void TryRestore_AcceptsOnlyConsistentMethodAndKey()
        {
            Assert.True(LaptopIdentityKey.TryRestore(LaptopIdentityMethod.Serial, "serial:LENOVO:PF3ABCDE", null, out LaptopIdentityKey k));
            Assert.Equal("serial:LENOVO:PF3ABCDE", k.Key);
            Assert.False(LaptopIdentityKey.TryRestore(LaptopIdentityMethod.Serial, "uuid:" + Uuid, null, out _));
            Assert.False(LaptopIdentityKey.TryRestore(LaptopIdentityMethod.Unverified, "serial:X:Y", null, out _));
            Assert.False(LaptopIdentityKey.TryRestore("HOSTNAME", "host:PC1", null, out _));
        }
    }

    public class ProvenanceTests
    {
        [Fact]
        public void InventoryMapper_KeepsValuesUnitsSourcesAndCalculations()
        {
            var inv = new TechnicalInventory { CapturedAt = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc) };
            var module = inv.Add("ram_module", "DIMM 1", "SMBIOS type 17", DataConfidence.Detected, "SN123");
            module.Set("configured_speed_mts", 3200).Set("rated_speed_mts", 4800);
            module.SetCalculated("capacity_gb", 16, "capacity_bytes / 2^30");

            var c = InventoryMapper.FromTechnicalInventory(inv).Single();
            Assert.Equal("ram_module", c.Category);
            Assert.Equal("SN123", c.IdentityKey);
            Assert.Equal("3200", c.Get("configured_speed_mts"));
            Assert.Equal("4800", c.Get("rated_speed_mts"));
            var speed = c.Find("configured_speed_mts");
            Assert.Equal("MT/s", speed.Unit);
            Assert.Equal("SMBIOS type 17", speed.Source);
            Assert.Equal(Evidence.Detected, speed.Evidence);
            Assert.Equal(ValueStatus.Ok, speed.Status);
            Assert.Equal("2026-12-05T02:00:00Z", speed.CollectedAt);
            var cap = c.Find("capacity_gb");
            Assert.Equal(Evidence.Calculated, cap.Evidence);
            Assert.Equal("capacity_bytes / 2^30", cap.Calculation);
            Assert.Equal("calculated", cap.Method);
        }

        [Fact]
        public void InventoryMapper_TurnsUnknownIntoAMissingValueWithStatus_NeverAGuess()
        {
            var inv = new TechnicalInventory { CapturedAt = DateTime.UtcNow };
            var drive = inv.Add("storage", "Disk 0", "NVMe SMART log");
            drive.SetUnknown("percentage_used", UnknownReason.ReadFailed);
            drive.SetUnknown("temperature", UnknownReason.NotExposed);
            drive.SetUnknown("firmware", UnknownReason.AdminRequired);
            drive.Set("power_on_hours", null);

            var c = InventoryMapper.FromTechnicalInventory(inv).Single();
            Assert.All(c.Values, v => { Assert.Null(v.Value); Assert.False(v.HasValue); Assert.Equal(Evidence.Unknown, v.Evidence); Assert.False(string.IsNullOrEmpty(v.Reason)); });
            Assert.Equal(ValueStatus.ReadError, c.Find("percentage_used").Status);
            Assert.Equal(ValueStatus.NotSupported, c.Find("temperature").Status);
            Assert.Equal(ValueStatus.Unavailable, c.Find("firmware").Status);
            Assert.Equal(ValueStatus.Unavailable, c.Find("power_on_hours").Status);
            Assert.Null(c.Get("percentage_used"));
        }

        [Fact]
        public void RecordTime_IsUtcWholeSeconds_AndRoundTrips()
        {
            string t = RecordTime.Utc(new DateTime(2026, 12, 5, 8, 10, 0, 999, DateTimeKind.Utc));
            Assert.Equal("2026-12-05T08:10:00Z", t);
            Assert.True(RecordTime.TryParse(t, out DateTime back));
            Assert.Equal(DateTimeKind.Utc, back.Kind);
            Assert.Equal(new DateTime(2026, 12, 5, 8, 10, 0, DateTimeKind.Utc), back);
            Assert.False(RecordTime.IsValid("2026-12-05 08:10"));
            Assert.False(RecordTime.IsValid(null));
        }
    }

    public class TestDefinitionTests
    {
        [Fact]
        public void BuiltIn_HardwareDefaultChecklist_IsTheSixStandardTestsInOrder()
        {
            var set = TestDefinitionSet.BuiltIn();
            var ids = set.ForDepartment(Departments.Hardware).Select(d => d.Id).ToArray();
            Assert.Equal(new[] { "Keyboard", "Touchpad", "Display", "ScreenColour", "Battery", "Storage" }, ids);
            Assert.Equal(new[] { "Keyboard", "Touchpad", "Display", "Screen Colour", "Battery Health", "SSD Health" },
                         set.ForDepartment(Departments.Hardware).Select(d => d.Name).ToArray());
            Assert.Equal(ids.OrderBy(x => x), set.MandatoryIds(Departments.Hardware).OrderBy(x => x));
        }

        [Fact]
        public void BuiltIn_KeepsEveryExistingHardwareTestUnderAdvanced()
        {
            var set = TestDefinitionSet.BuiltIn();
            var all = set.ForDepartment(Departments.Hardware, includeAdvanced: true).Select(d => d.Id).ToList();
            foreach (string legacy in QcRequirements.Default().All(Departments.Hardware)) Assert.Contains(legacy, all);
            Assert.Contains("Camera", all);
            Assert.DoesNotContain("Camera", set.ForDepartment(Departments.Hardware).Select(d => d.Id));
        }

        [Theory]
        [InlineData(Departments.Software)]
        [InlineData(Departments.Qc)]
        [InlineData("Delivery")]
        public void BuiltIn_LeavesSoftwareQcAndDeliveryListsAsTheyAre(string department)
        {
            var set = TestDefinitionSet.BuiltIn();
            var legacy = QcRequirements.Default();
            Assert.Equal(legacy.All(department).OrderBy(x => x), set.ForDepartment(department, true).Select(d => d.Id).OrderBy(x => x));
            Assert.Equal(legacy.Required(department).OrderBy(x => x), set.MandatoryIds(department).OrderBy(x => x));
        }

        [Fact]
        public void BuiltIn_IdsAreTheStoredTestIds_SoOldResultsStayReadable()
        {
            var set = TestDefinitionSet.BuiltIn();
            foreach (var t in QcRequirements.Default().Tests) Assert.NotNull(set.Find(t.TestId));
            Assert.True(set.Find("Keyboard").IsBuiltIn);
            Assert.True(set.Find("ScreenColour").IsBuiltIn);   // a built-in test since 2.0 (HardwareTest.ScreenColour)
            Assert.Equal(TestVerification.MachineVerified, set.Find("Storage").Verification);
            Assert.Equal(TestVerification.Manual, set.Find("Keyboard").Verification);
        }

        [Fact]
        public void JsonRoundTrip_KeepsContentAndHash()
        {
            var set = TestDefinitionSet.BuiltIn();
            var back = TestDefinitionSet.FromJson(set.ToJson());
            Assert.Equal(set.Sha256, back.Sha256);
            Assert.Equal(set.Definitions.Count, back.Definitions.Count);
        }

        [Fact]
        public void Publish_BumpsOnlyChangedDefinitions_AndTheSetVersion()
        {
            var v1 = TestDefinitionSet.BuiltIn();
            var edit = v1.Definitions.Select(d => d).ToList();
            var copy = TestDefinitionSet.FromJson(v1.ToJson()).Definitions.ToList();
            copy.Single(d => d.Id == "Keyboard").Instructions = "Press every key once.";
            copy.Add(new TestDefinition { Id = "QcStickerCheck", Name = "Asset sticker", Assignments = { new TestAssignment { Department = Departments.Qc, Mandatory = true, Order = 99 } } });

            var v2 = v1.Publish(copy, "admin", new DateTime(2026, 12, 6, 1, 0, 0, DateTimeKind.Utc));
            Assert.Equal(2, v2.Version);
            Assert.Equal(2, v2.Find("Keyboard").Version);
            Assert.Equal(1, v2.Find("Touchpad").Version);
            Assert.Equal(1, v2.Find("QcStickerCheck").Version);
            Assert.Contains("QcStickerCheck", v2.MandatoryIds(Departments.Qc));
            Assert.Equal("", v1.Find("Keyboard").Instructions); // the published v1 is untouched
            Assert.NotEqual(v1.Sha256, v2.Sha256);
            Assert.Equal(edit.Count, v1.Definitions.Count);
        }

        [Fact]
        public void Publish_RefusesDeletion_ButAllowsRetiringAndDisabling()
        {
            var v1 = TestDefinitionSet.BuiltIn();
            var without = TestDefinitionSet.FromJson(v1.ToJson()).Definitions.Where(d => d.Id != "Camera").ToList();
            Assert.Throws<InvalidOperationException>(() => v1.Publish(without, "admin", DateTime.UtcNow));

            var retired = TestDefinitionSet.FromJson(v1.ToJson()).Definitions.ToList();
            retired.Single(d => d.Id == "Camera").Retired = true;
            retired.Single(d => d.Id == "Usb").Enabled = false;
            var v2 = v1.Publish(retired, "admin", DateTime.UtcNow);
            var offered = v2.ForDepartment(Departments.Hardware, true).Select(d => d.Id).ToList();
            Assert.DoesNotContain("Camera", offered);
            Assert.DoesNotContain("Usb", offered);
            Assert.NotNull(v2.Find("Camera")); // still there for history

            var revived = TestDefinitionSet.FromJson(v2.ToJson()).Definitions.ToList();
            revived.Single(d => d.Id == "Camera").Retired = false;
            Assert.Throws<InvalidOperationException>(() => v2.Publish(revived, "admin", DateTime.UtcNow));
            revived.Single(d => d.Id == "Camera").Retired = true;
            revived.Single(d => d.Id == "Usb").Enabled = true;
            Assert.Contains("Usb", v2.Publish(revived, "admin", DateTime.UtcNow).ForDepartment(Departments.Hardware, true).Select(d => d.Id));
        }

        [Fact]
        public void InvalidSets_AreRejected()
        {
            TestDefinition D(string id) => new TestDefinition { Id = id, Name = "n" };
            Assert.Throws<ArgumentException>(() => new TestDefinitionSet(1, null, "a", new[] { D("A"), D("A") }));
            Assert.Throws<ArgumentException>(() => new TestDefinitionSet(1, null, "a", new[] { D("has space") }));
            Assert.Throws<ArgumentException>(() => new TestDefinitionSet(0, null, "a", new[] { D("A") }));
            var bad = D("A"); bad.Assignments.Add(new TestAssignment { Department = "QC", Mandatory = true, Advanced = true });
            Assert.Throws<ArgumentException>(() => new TestDefinitionSet(1, null, "a", new[] { bad }));
            Assert.Throws<FormatException>(() => TestDefinitionSet.FromJson("{\"schema\":\"other/1\",\"version\":1,\"definitions\":[]}"));
        }

        [Fact]
        public void ModeForDepartment_HardwareIsItsOwnMode_EverythingElseIsSoftwareQc()
        {
            Assert.Equal(InspectionMode.Hardware, InspectionMode.ForDepartment("hardware"));
            Assert.Equal(InspectionMode.SoftwareQc, InspectionMode.ForDepartment(Departments.Software));
            Assert.Equal(InspectionMode.SoftwareQc, InspectionMode.ForDepartment(Departments.Qc));
        }
    }

    public class InspectionDocumentTests
    {
        internal static readonly DateTime T0 = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc);

        internal static InspectionDocument NewHardwareDocument(string serial = "PF3ABCDE", InspectionId? id = null)
        {
            var set = TestDefinitionSet.BuiltIn();
            var doc = new InspectionDocument
            {
                InspectionId = id ?? InspectionId.New(),
                Mode = InspectionMode.Hardware,
                StartedAt = RecordTime.Utc(T0), CompletedAt = RecordTime.Utc(T0.AddMinutes(12)), UtcOffsetMinutes = 480,
                ToolVersion = "1.7.0",
                Usb = new UsbSource(UsbRegistrationId.FromNumber(7), 1),
                TestDefinitionsVersion = set.Version, TestDefinitionsSha256 = set.Sha256,
                Operator = new OperatorAttribution { EmployeeId = "E-014", Name = "Employee A", Department = Departments.Hardware, ExpectedDepartment = Departments.Hardware },
                Laptop = new LaptopInfo { Manufacturer = "LENOVO", Model = "ThinkPad T14 Gen 3", ModelNumber = "21AH", SerialNumber = serial, Hostname = "DESKTOP-ABC" }.DeriveIdentity(),
            };
            foreach (var d in set.ForDepartment(Departments.Hardware))
            {
                var r = RecordTestResult.For(d, Departments.Hardware);
                r.Status = TestStatus.Pass;
                r.CompletedAt = RecordTime.Utc(T0.AddMinutes(5));
                doc.Tests.Add(r);
            }
            var inv = new TechnicalInventory { CapturedAt = T0 };
            inv.Add("ram_module", "DIMM 1", "SMBIOS type 17", DataConfidence.Detected, "SN1").Set("rated_speed_mts", 3200).Set("configured_speed_mts", 2933).Set("memory_type", "DDR4");
            inv.Add("storage", "Samsung PM9A1", "NVMe identify").Set("bus_type", "NVMe").SetUnknown("percentage_used", UnknownReason.ReadFailed);
            doc.Components = InventoryMapper.FromTechnicalInventory(inv);
            return doc;
        }

        [Fact]
        public void Seal_FreezesTheRecord_AndTheEnvelopeOpensIntact()
        {
            var doc = NewHardwareDocument();
            var sealedRecord = SealedInspection.Seal(doc);
            Assert.Equal(64, sealedRecord.Sha256.Length);
            Assert.Equal(InspectionOutcome.Passed, sealedRecord.Document.Outcome);

            var reopened = SealedInspection.Open(sealedRecord.ToEnvelopeJson());
            Assert.Equal(sealedRecord.Sha256, reopened.Sha256);
            Assert.Equal(sealedRecord.RecordJson, reopened.RecordJson);
            Assert.Equal(doc.InspectionId, reopened.InspectionId);
        }

        [Fact]
        public void ChangingTheDocumentAfterSealing_DoesNotChangeTheSealedRecord()
        {
            var doc = NewHardwareDocument();
            var sealedRecord = SealedInspection.Seal(doc);
            doc.Operator.Name = "Somebody Else";
            doc.Tests[0].Status = TestStatus.Fail;
            sealedRecord.Document.Operator.Name = "Mutated copy";
            Assert.Equal("Employee A", sealedRecord.Document.Operator.Name);
            Assert.Equal(TestStatus.Pass, sealedRecord.Document.Tests[0].Status);
        }

        [Fact]
        public void TamperedEnvelope_IsRejected()
        {
            string env = SealedInspection.Seal(NewHardwareDocument()).ToEnvelopeJson();
            Assert.Throws<FormatException>(() => SealedInspection.Open(env.Replace("Employee A", "Employee B")));
            Assert.Throws<FormatException>(() => SealedInspection.Open(env.Replace("\"status\":\"PASS\"", "\"status\":\"FAIL\"")));
            Assert.Throws<FormatException>(() => SealedInspection.Open("{\"format\":\"other\",\"sha256\":\"x\",\"record\":{}}"));
        }

        [Fact]
        public void RecordWhoseOutcomeDoesNotFollowFromItsTests_IsRejectedEvenWithAMatchingHash()
        {
            var sealedRecord = SealedInspection.Seal(NewHardwareDocument());
            var map = (Dictionary<string, object>)CanonicalJson.Parse(sealedRecord.RecordJson);
            map["outcome"] = InspectionOutcome.Failed;
            Assert.Throws<FormatException>(() => SealedInspection.FromRecord(map, CanonicalJson.Sha256Hex(map)));
        }

        [Fact]
        public void TheRecord_CarriesAllThreeIdentitiesSeparately()
        {
            var doc = NewHardwareDocument();
            var map = (Dictionary<string, object>)CanonicalJson.Parse(SealedInspection.Seal(doc).RecordJson);
            Assert.Equal(doc.InspectionId.ToString(), map["inspection_id"]);
            Assert.Equal("BBT-USB-0007", ((Dictionary<string, object>)map["source_usb"])["registration_id"]);
            var identity = (Dictionary<string, object>)((Dictionary<string, object>)map["laptop"])["identity"];
            Assert.Equal("serial:LENOVO:PF3ABCDE", identity["key"]);
            Assert.Equal(true, identity["verified"]);
            Assert.Equal("self_selected", ((Dictionary<string, object>)map["operator"])["identity_assurance"]);
            Assert.Equal(InspectionDocument.Schema, map["schema"]);
        }

        [Fact]
        public void UnregisteredUsb_IsRecordedAsNull_NeverInvented()
        {
            var doc = NewHardwareDocument();
            doc.Usb = null;
            var map = (Dictionary<string, object>)CanonicalJson.Parse(SealedInspection.Seal(doc).RecordJson);
            Assert.True(map.ContainsKey("source_usb"));
            Assert.Null(map["source_usb"]);
            Assert.Null(SealedInspection.Seal(doc).Document.Usb);
        }

        [Fact]
        public void MissingMeasurement_StaysMissingInTheSealedRecord()
        {
            var back = SealedInspection.Seal(NewHardwareDocument()).Document;
            var used = back.Components.Single(c => c.Category == "storage").Find("percentage_used");
            Assert.Null(used.Value);
            Assert.Equal(ValueStatus.ReadError, used.Status);
            var module = back.Components.Single(c => c.Category == "ram_module");
            Assert.Equal("3200", module.Get("rated_speed_mts"));
            Assert.Equal("2933", module.Get("configured_speed_mts"));
        }

        [Theory]
        [InlineData(TestStatus.Fail, false, InspectionOutcome.Failed)]
        [InlineData(TestStatus.NotTested, false, InspectionOutcome.Incomplete)]
        [InlineData(TestStatus.Skipped, false, InspectionOutcome.Incomplete)]
        [InlineData(TestStatus.Skipped, true, InspectionOutcome.Passed)]
        [InlineData(TestStatus.CouldNotCheck, false, InspectionOutcome.Unknown)]
        [InlineData(TestStatus.Warning, false, InspectionOutcome.Passed)]
        public void Outcome_FollowsFromTheMandatoryTests(string statusOfOne, bool skipAllowed, string expected)
        {
            var doc = NewHardwareDocument();
            doc.Tests[5].Status = statusOfOne;
            doc.Tests[5].SkipAllowed = skipAllowed;
            Assert.Equal(expected, SealedInspection.Seal(doc).Document.Outcome);
        }

        [Fact]
        public void Outcome_CouldNotCheckIsNeverAPass_AndAnEmptyChecklistNeverPasses()
        {
            var doc = NewHardwareDocument();
            foreach (var t in doc.Tests) t.Status = TestStatus.CouldNotCheck;
            Assert.Equal(InspectionOutcome.Unknown, InspectionOutcome.Compute(doc.Tests));
            Assert.Equal(InspectionOutcome.Incomplete, InspectionOutcome.Compute(new List<RecordTestResult>()));
            foreach (var t in doc.Tests) { t.Mandatory = false; t.Status = TestStatus.NotTested; }
            Assert.Equal(InspectionOutcome.Incomplete, InspectionOutcome.Compute(doc.Tests));
        }

        [Fact]
        public void OptionalFailedTest_StillFailsTheInspection()
        {
            var doc = NewHardwareDocument();
            doc.Tests.Add(new RecordTestResult { TestId = "Camera", Name = "Camera", Mandatory = false, Status = TestStatus.Fail });
            Assert.Equal(InspectionOutcome.Failed, SealedInspection.Seal(doc).Document.Outcome);
        }

        [Fact]
        public void HardwareOnlyAndSoftwareOnlyInspections_BothSealOnTheirOwn()
        {
            Assert.Equal(InspectionMode.Hardware, SealedInspection.Seal(NewHardwareDocument()).Document.Mode);

            var set = TestDefinitionSet.BuiltIn();
            var sw = NewHardwareDocument();
            sw.Mode = InspectionMode.SoftwareQc;
            sw.Operator.Department = Departments.Software; sw.Operator.ExpectedDepartment = Departments.Software;
            sw.Tests = set.ForDepartment(Departments.Software, true).Select(d => { var r = RecordTestResult.For(d, Departments.Software); r.Status = r.Mandatory ? TestStatus.Pass : TestStatus.NotTested; return r; }).ToList();
            var sealedSw = SealedInspection.Seal(sw);
            Assert.Equal(InspectionOutcome.Passed, sealedSw.Document.Outcome);
        }

        [Fact]
        public void DepartmentMismatch_IsRecorded_AndNeedsAReason()
        {
            var doc = NewHardwareDocument();
            doc.Operator.ExpectedDepartment = Departments.Qc;
            Assert.True(doc.Operator.DepartmentMismatch);
            Assert.Throws<InvalidOperationException>(() => SealedInspection.Seal(doc));

            doc.Operator.MismatchReason = "Covering for a colleague";
            doc.Operator.MismatchApprovedBy = "Supervisor B";
            var back = SealedInspection.Seal(doc).Document;
            Assert.True(back.Operator.DepartmentMismatch);
            Assert.Equal(Departments.Hardware, back.Operator.Department);      // the selection is kept as made
            Assert.Equal(Departments.Qc, back.Operator.ExpectedDepartment);
            Assert.Equal("Covering for a colleague", back.Operator.MismatchReason);
        }

        [Fact]
        public void IdentityThatDoesNotMatchTheIdentifiers_CannotBeSealed()
        {
            var doc = NewHardwareDocument();
            LaptopIdentityKey.TryRestore(LaptopIdentityMethod.Serial, "serial:LENOVO:SOMEONEELSE", null, out LaptopIdentityKey other);
            doc.Laptop.Identity = other;
            Assert.Throws<InvalidOperationException>(() => SealedInspection.Seal(doc));
        }

        [Fact]
        public void UnverifiedLaptop_SealsAsUnverified_WithTheReason()
        {
            var doc = NewHardwareDocument(serial: "To be filled by O.E.M.");
            var back = SealedInspection.Seal(doc).Document;
            Assert.False(back.Laptop.Identity.IsVerified);
            Assert.Equal(LaptopIdentityMethod.Unverified, back.Laptop.Identity.Method);
            Assert.False(string.IsNullOrEmpty(back.Laptop.Identity.Reason));
        }

        [Theory]
        [InlineData("mode")]
        [InlineData("operator")]
        [InlineData("tool")]
        [InlineData("times")]
        [InlineData("duplicate-test")]
        [InlineData("ok-without-value")]
        [InlineData("assurance")]
        public void InvalidDocuments_CannotBeSealed(string defect)
        {
            var doc = NewHardwareDocument();
            switch (defect)
            {
                case "mode": doc.Mode = "BOTH"; break;
                case "operator": doc.Operator.Name = " "; break;
                case "tool": doc.ToolVersion = ""; break;
                case "times": doc.CompletedAt = RecordTime.Utc(T0.AddMinutes(-1)); break;
                case "duplicate-test": doc.Tests.Add(doc.Tests[0]); break;
                case "ok-without-value": doc.Components[0].Values[0].Value = null; break;
                case "assurance": doc.Operator.IdentityAssurance = "authenticated"; break;
            }
            Assert.Throws<InvalidOperationException>(() => SealedInspection.Seal(doc));
        }

        [Fact]
        public void Correction_IsANewRevision_TheOriginalIsUntouched_AndItmsGetsADifferentStableRequestId()
        {
            var original = SealedInspection.Seal(NewHardwareDocument());
            string originalJson = original.RecordJson;

            var draft = original.Revise("Wrong battery result recorded");
            draft.Tests.Single(t => t.TestId == "Battery").Status = TestStatus.Fail;
            var corrected = SealedInspection.Seal(draft);

            Assert.Equal(original.InspectionId, corrected.InspectionId);
            Assert.Equal(2, corrected.Revision);
            Assert.Equal(original.Sha256, corrected.Document.SupersedesSha256);
            Assert.NotEqual(original.Sha256, corrected.Sha256);
            Assert.Equal(originalJson, original.RecordJson);
            Assert.Equal(InspectionOutcome.Failed, corrected.Document.Outcome);

            Assert.Equal(original.InspectionId.ToString(), original.Document.ItmsRequestId);
            string rev2 = corrected.Document.ItmsRequestId;
            Assert.NotEqual(original.InspectionId.ToString(), rev2);
            Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", rev2);
            Assert.Equal(rev2, SealedInspection.Seal(original.Revise("again")).Document.ItmsRequestId); // deterministic
            Assert.Throws<ArgumentException>(() => original.Revise(" "));
        }

        [Fact]
        public void RevisionWithoutLinkOrReason_IsRejected()
        {
            var doc = NewHardwareDocument();
            doc.Revision = 2;
            Assert.Throws<InvalidOperationException>(() => SealedInspection.Seal(doc));
        }

        [Fact]
        public void TwoInspectionsOfTheSameLaptop_AreTwoRecordsWithOneLaptopIdentity()
        {
            var a = SealedInspection.Seal(NewHardwareDocument());
            var b = SealedInspection.Seal(NewHardwareDocument());
            Assert.NotEqual(a.InspectionId, b.InspectionId);
            Assert.NotEqual(a.Sha256, b.Sha256);
            Assert.Equal(a.Document.Laptop.Identity, b.Document.Laptop.Identity);
        }

        [Fact]
        public void SealingTheSameContentTwice_GivesTheSameHash()
        {
            var id = InspectionId.New();
            Assert.Equal(SealedInspection.Seal(NewHardwareDocument(id: id)).Sha256, SealedInspection.Seal(NewHardwareDocument(id: id)).Sha256);
        }

        [Fact]
        public void LegacyStatusLabels_MapWithoutTurningAnythingIntoAPass()
        {
            Assert.Equal(TestStatus.Pass, TestStatus.FromLegacy("PASS"));
            Assert.Equal(TestStatus.Fail, TestStatus.FromLegacy("fail"));
            Assert.Equal(TestStatus.Skipped, TestStatus.FromLegacy("SKIPPED"));
            Assert.Equal(TestStatus.NotTested, TestStatus.FromLegacy("NOT TESTED"));
            Assert.Equal(TestStatus.NotTested, TestStatus.FromLegacy("TESTING"));
            Assert.Equal(TestStatus.NotTested, TestStatus.FromLegacy(null));
        }
    }

    public class DeliveryLedgerTests
    {
        private static readonly DateTime T = InspectionDocumentTests.T0.AddHours(1);

        private static (SealedInspection Record, DeliveryLedger Ledger) New()
        {
            var s = SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());
            return (s, new DeliveryLedger(s));
        }

        private static BackupReceipt Receipt(SealedInspection s) => new BackupReceipt
        {
            ReceiptId = "R-1001", InspectionId = s.InspectionId.ToString(), Revision = s.Revision, Sha256 = s.Sha256, StoredAt = RecordTime.Utc(T),
        };

        private static ItmsReply Accepted(DeliveryLedger l, string status = "queued", string itemStatus = "ready") => new ItmsReply
        {
            Success = true, Status = status, RequestId = l.ItmsRequestId, RequestNo = "REQ-000123", ItemId = "item-9", ItemStatus = itemStatus,
        };

        [Fact]
        public void NewLedger_HasNoStateAtAll()
        {
            var st = New().Ledger.Status();
            Assert.False(st.SavedOnUsb);
            Assert.Equal(BackupState.NotBackedUp, st.Backup);
            Assert.Equal(ItmsState.NotSubmitted, st.Itms);
            Assert.False(st.ItmsSystemAccepted);
        }

        [Fact]
        public void SavingBackingUpAndItms_AreIndependentStates()
        {
            var (s, l) = New();
            l.RecordSavedOnUsb(T, "Employee A");
            Assert.True(l.Status().SavedOnUsb);
            Assert.Equal(BackupState.NotBackedUp, l.Status().Backup);

            Assert.True(l.RecordBackupReceipt(Receipt(s), T));
            var st = l.Status();
            Assert.Equal(BackupState.Verified, st.Backup);
            Assert.Equal("R-1001", st.BackupReceiptId);
            Assert.Equal(ItmsState.NotSubmitted, st.Itms); // a backup never implies ITMS delivery
        }

        [Theory]
        [InlineData("hash")]
        [InlineData("inspection")]
        [InlineData("revision")]
        [InlineData("no-id")]
        [InlineData("null")]
        public void ReceiptThatDoesNotMatchTheRecord_IsNotABackup(string defect)
        {
            var (s, l) = New();
            var r = Receipt(s);
            switch (defect)
            {
                case "hash": r.Sha256 = new string('0', 64); break;
                case "inspection": r.InspectionId = InspectionId.New().ToString(); break;
                case "revision": r.Revision = 2; break;
                case "no-id": r.ReceiptId = ""; break;
                case "null": r = null; break;
            }
            Assert.False(l.RecordBackupReceipt(r, T));
            Assert.Equal(BackupState.Failed, l.Status().Backup);
            Assert.False(l.EligibleForCleanup(false));
        }

        [Fact]
        public void QrAndJsonExport_AreEvents_ThatNeverImplyDelivery()
        {
            var (_, l) = New();
            l.RecordQrGenerated(T, "Employee A");
            l.RecordQrGenerated(T.AddMinutes(1), "Employee A");
            l.RecordJsonExported(T, "Employee A", "inspection.json");
            var st = l.Status();
            Assert.Equal(2, st.QrGeneratedCount);
            Assert.Equal(1, st.JsonExportedCount);
            Assert.Equal(ItmsState.NotSubmitted, st.Itms);
            Assert.Equal(BackupState.NotBackedUp, st.Backup);
            Assert.False(st.SavedOnUsb);
        }

        [Fact]
        public void BareHttp200_IsUnconfirmed_NotAccepted()
        {
            var (_, l) = New();
            Assert.Equal(DeliveryEventType.ItmsSubmittedUnconfirmed, l.RecordItmsResponse(200, ItmsReply.TryParse("<html>OK</html>"), ItmsPath.Relay, T));
            Assert.Equal(ItmsState.Unconfirmed, l.Status().Itms);
            Assert.False(l.Status().ItmsSystemAccepted);
        }

        [Theory]
        [InlineData("{\"success\":false,\"request_id\":\"ID\",\"request_no\":\"REQ-1\",\"item_id\":\"i\"}")]
        [InlineData("{\"success\":true,\"request_id\":\"11111111-1111-1111-1111-111111111111\",\"request_no\":\"REQ-1\",\"item_id\":\"i\"}")]
        [InlineData("{\"success\":true,\"request_id\":\"ID\",\"item_id\":\"i\"}")]
        [InlineData("{\"success\":true,\"request_id\":\"ID\",\"request_no\":\"REQ-1\"}")]
        [InlineData("{\"success\":\"true\",\"request_id\":\"ID\",\"request_no\":\"REQ-1\",\"item_id\":\"i\"}")]
        [InlineData("[]")]
        [InlineData("")]
        public void TwoHundredWithAnIncompleteOrForeignBody_IsUnconfirmed(string body)
        {
            var (_, l) = New();
            var reply = ItmsReply.TryParse(body.Replace("\"ID\"", "\"" + l.ItmsRequestId + "\""));
            Assert.Equal(DeliveryEventType.ItmsSubmittedUnconfirmed, l.RecordItmsResponse(201, reply, ItmsPath.Relay, T));
            Assert.Equal(ItmsState.Unconfirmed, l.Status().Itms);
        }

        [Fact]
        public void ValidatedReply_IsSystemAccepted_ButNotReviewerApproved()
        {
            var (_, l) = New();
            string body = "{\"success\":true,\"status\":\"queued\",\"request_id\":\"" + l.ItmsRequestId.ToUpperInvariant() + "\",\"request_no\":\"REQ-000123\",\"item_id\":\"item-9\",\"item_status\":\"ready\",\"match_status\":\"new\",\"message\":\"x\"}";
            Assert.Equal(DeliveryEventType.ItmsSystemAccepted, l.RecordItmsResponse(201, ItmsReply.TryParse(body), ItmsPath.RelayOnRequest, T));
            var st = l.Status();
            Assert.Equal(ItmsState.SystemAccepted, st.Itms);
            Assert.True(st.ItmsSystemAccepted);
            Assert.False(st.ItmsReviewerDecided);
            Assert.Equal("REQ-000123", st.ItmsRequestNo);
            Assert.Equal("item-9", st.ItmsItemId);
            Assert.Equal(ItmsPath.RelayOnRequest, st.ItmsPathUsed);
        }

        [Theory]
        [InlineData("added", ItmsState.ReviewerApproved)]
        [InlineData("linked", ItmsState.ReviewerApproved)]
        [InlineData("rejected", ItmsState.ReviewerRejected)]
        [InlineData("ready", ItmsState.SystemAccepted)]
        [InlineData("possible_duplicate", ItmsState.SystemAccepted)]
        [InlineData("failed", ItmsState.SystemAccepted)]
        public void HumanReview_IsASeparateState_SetOnlyByItmsItemStatus(string itemStatus, string expected)
        {
            var (_, l) = New();
            l.RecordItmsResponse(201, Accepted(l), ItmsPath.Relay, T);
            l.RecordItmsItemStatus(itemStatus, T.AddHours(5));
            Assert.Equal(expected, l.Status().Itms);
        }

        [Fact]
        public void ReviewStatusBeforeItmsHoldsTheRecord_IsIgnored()
        {
            var (_, l) = New();
            l.RecordItmsItemStatus("added", T);
            Assert.Equal(ItmsState.NotSubmitted, l.Status().Itms);
            Assert.Empty(l.Events);
        }

        [Fact]
        public void AlreadyReceivedOnTheRelay_MeansItmsHadItFirst_ForExampleFromAQrScan()
        {
            var (_, l) = New();
            l.RecordQrGenerated(T, "Employee A");
            l.RecordItmsResponse(200, Accepted(l, "already_received", "added"), ItmsPath.Relay, T.AddHours(1));
            var st = l.Status();
            Assert.Equal(ItmsPath.AlreadyPresent, st.ItmsPathUsed);
            Assert.Equal(ItmsState.ReviewerApproved, st.Itms);
        }

        [Fact]
        public void FailuresAndRetries_EndAtTheStrongestProvenState_AndDoNotRegress()
        {
            var (_, l) = New();
            Assert.Equal(DeliveryEventType.ItmsSubmitFailed, l.RecordItmsResponse(503, null, ItmsPath.Relay, T, "SERVER_MISCONFIGURED"));
            Assert.Equal(ItmsState.Failed, l.Status().Itms);
            Assert.Contains("503", l.Status().LastError);

            l.RecordItmsResponse(201, Accepted(l), ItmsPath.Relay, T.AddMinutes(5));
            Assert.Equal(ItmsState.SystemAccepted, l.Status().Itms);

            l.RecordItmsResponse(500, null, ItmsPath.Relay, T.AddMinutes(9));   // a later poll fails
            l.RecordItmsResponse(200, null, ItmsPath.Relay, T.AddMinutes(10));  // and one comes back empty
            Assert.Equal(ItmsState.SystemAccepted, l.Status().Itms);
        }

        [Fact]
        public void Cleanup_IsRefusedWithoutAVerifiedBackup_WhateverElseHappened()
        {
            var (s, l) = New();
            l.RecordSavedOnUsb(T, "Employee A");
            l.RecordJsonExported(T, "Employee A", "x.json");
            l.RecordItmsResponse(201, Accepted(l), ItmsPath.Relay, T);
            Assert.False(l.EligibleForCleanup(false));
            Assert.Throws<InvalidOperationException>(() => l.RecordLocalCopyCleaned(T, "storage threshold", "keep 30 days"));
            Assert.False(l.Status().LocalCopyCleaned);

            l.RecordBackupReceipt(Receipt(s), T);
            Assert.True(l.EligibleForCleanup(true));
            l.RecordLocalCopyCleaned(T.AddDays(31), "storage threshold", "keep 30 days");
            var cleaned = l.Events.Last();
            Assert.Equal("R-1001", cleaned.Reference);
            Assert.Contains("keep 30 days", cleaned.Detail);
            Assert.True(l.Status().LocalCopyCleaned);
            Assert.Equal(BackupState.Verified, l.Status().Backup); // the server copy is unaffected
        }

        [Fact]
        public void CleanupPolicyRequiringItms_WaitsForItms()
        {
            var (s, l) = New();
            l.RecordBackupReceipt(Receipt(s), T);
            Assert.True(l.EligibleForCleanup(false));
            Assert.False(l.EligibleForCleanup(true));
        }

        [Fact]
        public void JsonRoundTrip_KeepsEveryEventAndTheDerivedStatus()
        {
            var (s, l) = New();
            l.RecordSavedOnUsb(T, "Employee A");
            l.RecordBackupFailed(T, "timeout");
            l.RecordBackupReceipt(Receipt(s), T.AddMinutes(1));
            l.RecordQrGenerated(T, "Employee A");
            l.RecordItmsResponse(201, Accepted(l), ItmsPath.Relay, T.AddMinutes(2));

            var back = DeliveryLedger.FromJson(l.ToJson());
            Assert.Equal(l.Events.Count, back.Events.Count);
            Assert.Equal(l.ToJson(), back.ToJson());
            Assert.Equal(BackupState.Verified, back.Status().Backup);
            Assert.Equal(ItmsState.SystemAccepted, back.Status().Itms);
            Assert.Equal(s.Sha256, back.RecordSha256);
            Assert.Throws<FormatException>(() => DeliveryLedger.FromJson(l.ToJson().Replace("QR_GENERATED", "MADE_UP")));
        }

        [Fact]
        public void EachRevision_HasItsOwnLedgerAndItsOwnItmsRequestId()
        {
            var (s, l1) = New();
            var rev2 = SealedInspection.Seal(s.Revise("fix"));
            var l2 = new DeliveryLedger(rev2);
            Assert.NotEqual(l1.ItmsRequestId, l2.ItmsRequestId);
            Assert.False(l2.RecordBackupReceipt(Receipt(s), T)); // revision 1's receipt does not back up revision 2
            Assert.Equal(DeliveryEventType.ItmsSubmittedUnconfirmed, l2.RecordItmsResponse(201, Accepted(l1), ItmsPath.Relay, T));
        }
    }
}
