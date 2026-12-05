using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BBTech.Core.Records
{
    /// <summary>Result of one test inside a record. Persisted as text.</summary>
    public static class TestStatus
    {
        public const string Pass = "PASS";
        public const string Fail = "FAIL";
        /// <summary>Works, with a condition the reviewer should see (for example battery wear near the limit).</summary>
        public const string Warning = "WARNING";
        public const string Skipped = "SKIPPED";
        public const string NotTested = "NOT_TESTED";
        /// <summary>The test ran but the result could not be measured or verified. Never shown as a pass.</summary>
        public const string CouldNotCheck = "COULD_NOT_CHECK";

        public static readonly string[] All = { Pass, Fail, Warning, Skipped, NotTested, CouldNotCheck };

        /// <summary>Maps the existing <c>TestState</c> labels ("PASS", "FAIL", "SKIPPED", "NOT TESTED", "TESTING").</summary>
        public static string FromLegacy(string label)
        {
            switch ((label ?? "").Trim().ToUpperInvariant().Replace(' ', '_'))
            {
                case "PASS": return Pass;
                case "FAIL": return Fail;
                case "WARNING": return Warning;
                case "SKIPPED": return Skipped;
                case "COULD_NOT_CHECK": return CouldNotCheck;
                default: return NotTested; // NOT_TESTED, TESTING (never finished), anything unknown
            }
        }
    }

    /// <summary>Overall result of an inspection. Every record has exactly one.</summary>
    public static class InspectionOutcome
    {
        public const string Passed = "PASSED";
        public const string Failed = "FAILED";
        /// <summary>Saved before every mandatory test had a result.</summary>
        public const string Incomplete = "INCOMPLETE";
        /// <summary>Complete, but a mandatory result could not be measured or verified.</summary>
        public const string Unknown = "UNKNOWN";

        public static readonly string[] All = { Passed, Failed, Incomplete, Unknown };

        /// <summary>
        /// Any failed test fails the inspection. Otherwise a mandatory test that is not tested, or skipped
        /// where skipping is not allowed, makes it incomplete; a mandatory test that could not be checked
        /// makes it unknown; otherwise it passed. An inspection with no mandatory test and no result at all
        /// is incomplete, so an empty checklist can never pass.
        /// </summary>
        public static string Compute(IEnumerable<RecordTestResult> tests)
        {
            var list = (tests ?? Enumerable.Empty<RecordTestResult>()).ToList();
            if (list.Any(t => t.Status == TestStatus.Fail)) return Failed;
            var mandatory = list.Where(t => t.Mandatory).ToList();
            if (mandatory.Any(t => t.Status == TestStatus.NotTested || (t.Status == TestStatus.Skipped && !t.SkipAllowed))) return Incomplete;
            if (!list.Any(t => t.Status == TestStatus.Pass || t.Status == TestStatus.Warning || t.Status == TestStatus.CouldNotCheck)) return Incomplete;
            if (mandatory.Any(t => t.Status == TestStatus.CouldNotCheck)) return Unknown;
            return Passed;
        }
    }

    /// <summary>
    /// One test's result together with a copy of the definition that was in force, so changing or
    /// retiring the test later cannot change what this record says.
    /// </summary>
    public sealed class RecordTestResult
    {
        public string TestId { get; set; }
        public int DefinitionVersion { get; set; } = 1;
        public string Name { get; set; }
        public string Instructions { get; set; } = "";
        public string ExpectedResult { get; set; } = "";
        public bool Mandatory { get; set; }
        public bool SkipAllowed { get; set; }
        public string Verification { get; set; } = TestVerification.Manual;
        public string Status { get; set; } = TestStatus.NotTested;
        public string Comment { get; set; } = "";
        /// <summary>Measurements or evidence recorded by the test panel (free text or compact JSON).</summary>
        public string Details { get; set; } = "";
        /// <summary>UTC completion time; null when the test has no result.</summary>
        public string CompletedAt { get; set; }

        public static RecordTestResult For(TestDefinition definition, string department)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            var a = definition.AssignmentFor(department);
            return new RecordTestResult
            {
                TestId = definition.Id, DefinitionVersion = definition.Version, Name = definition.Name,
                Instructions = definition.Instructions ?? "", ExpectedResult = definition.ExpectedResult ?? "",
                Mandatory = a != null && a.Mandatory, SkipAllowed = a != null && a.SkipAllowed, Verification = definition.Verification,
            };
        }

        internal Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["test_id"] = TestId, ["definition_version"] = (long)DefinitionVersion, ["name"] = Name,
                ["instructions"] = Instructions ?? "", ["expected_result"] = ExpectedResult ?? "",
                ["mandatory"] = Mandatory, ["skip_allowed"] = SkipAllowed, ["verification"] = Verification,
                ["status"] = Status, ["comment"] = Comment ?? "", ["details"] = Details ?? "",
            };
            if (CompletedAt != null) m["completed_at"] = CompletedAt;
            return m;
        }

        internal static RecordTestResult FromMap(Dictionary<string, object> m) => new RecordTestResult
        {
            TestId = CanonicalJson.Str(m, "test_id"), DefinitionVersion = (int)(CanonicalJson.Int(m, "definition_version") ?? 1),
            Name = CanonicalJson.Str(m, "name"), Instructions = CanonicalJson.Str(m, "instructions") ?? "",
            ExpectedResult = CanonicalJson.Str(m, "expected_result") ?? "", Mandatory = CanonicalJson.Bool(m, "mandatory") ?? false,
            SkipAllowed = CanonicalJson.Bool(m, "skip_allowed") ?? false, Verification = CanonicalJson.Str(m, "verification"),
            Status = CanonicalJson.Str(m, "status"), Comment = CanonicalJson.Str(m, "comment") ?? "",
            Details = CanonicalJson.Str(m, "details") ?? "", CompletedAt = CanonicalJson.Str(m, "completed_at"),
        };
    }

    /// <summary>
    /// Who did the inspection, as chosen on screen. This is attribution, not authentication: nobody signed in.
    /// Records from platform 1.8 state <c>identity_assurance = selected_at_finish</c> (the employee chose their name
    /// from the Hub's list at Finish Inspection); older records say <c>self_selected</c>.
    /// </summary>
    public sealed class OperatorAttribution
    {
        public const string SelfSelected = "self_selected";
        /// <summary>The employee was chosen from the Hub's employee list at Finish Inspection (platform 1.8+).</summary>
        public const string SelectedAtFinish = "selected_at_finish";

        public string EmployeeId { get; set; } = "";
        public string Name { get; set; }
        /// <summary>The department the employee chose for this inspection.</summary>
        public string Department { get; set; }
        /// <summary>The department the employee is registered in; null when not known.</summary>
        public string ExpectedDepartment { get; set; }
        public string MismatchReason { get; set; }
        public string MismatchApprovedBy { get; set; }
        public string IdentityAssurance { get; set; } = SelfSelected;
        /// <summary>The Hub's code of the inspection department (platform 1.8+; null in older records).</summary>
        public string DepartmentCode { get; set; }
        /// <summary>The employee confirmed cross-department work ("Proceed Anyway").</summary>
        public bool MismatchOverride { get; set; }
        /// <summary>When the performing employee was chosen (UTC).</summary>
        public string AttributedAt { get; set; }
        /// <summary>The mismatch as decided when the record was made; null = derive from the department names.</summary>
        public bool? ForceMismatch { get; set; }
        /// <summary>GENERAL or DEPARTMENTAL (platform 2.0+; null in older records).</summary>
        public string WorkCategory { get; set; }
        /// <summary>The Hub's permanent employee reference (platform 2.0+), unchanged when the employee ID is edited.</summary>
        public string EmployeeRef { get; set; }

        /// <summary>True when the performing employee is registered in a different department from the inspection's.</summary>
        public bool DepartmentMismatch => ForceMismatch ??
            (!string.IsNullOrWhiteSpace(ExpectedDepartment) && !string.Equals(ExpectedDepartment.Trim(), (Department ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

        internal Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["employee_id"] = EmployeeId ?? "", ["name"] = Name, ["department"] = Department,
                ["identity_assurance"] = IdentityAssurance, ["department_mismatch"] = DepartmentMismatch,
            };
            if (ExpectedDepartment != null) m["expected_department"] = ExpectedDepartment;
            if (MismatchReason != null) m["mismatch_reason"] = MismatchReason;
            if (MismatchApprovedBy != null) m["mismatch_approved_by"] = MismatchApprovedBy;
            if (DepartmentCode != null)
            {
                m["department_code"] = DepartmentCode;
                m["mismatch_override"] = MismatchOverride;
                if (AttributedAt != null) m["attributed_at"] = AttributedAt;
            }
            if (WorkCategory != null) m["work_category"] = WorkCategory;
            if (EmployeeRef != null) m["employee_ref"] = EmployeeRef;
            return m;
        }

        internal static OperatorAttribution FromMap(Dictionary<string, object> m) => new OperatorAttribution
        {
            EmployeeId = CanonicalJson.Str(m, "employee_id") ?? "", Name = CanonicalJson.Str(m, "name"), Department = CanonicalJson.Str(m, "department"),
            ExpectedDepartment = CanonicalJson.Str(m, "expected_department"), MismatchReason = CanonicalJson.Str(m, "mismatch_reason"),
            MismatchApprovedBy = CanonicalJson.Str(m, "mismatch_approved_by"), IdentityAssurance = CanonicalJson.Str(m, "identity_assurance"),
            DepartmentCode = CanonicalJson.Str(m, "department_code"),
            MismatchOverride = m.TryGetValue("mismatch_override", out object mo) && mo is bool b && b,
            AttributedAt = CanonicalJson.Str(m, "attributed_at"),
            WorkCategory = CanonicalJson.Str(m, "work_category"), EmployeeRef = CanonicalJson.Str(m, "employee_ref"),
            ForceMismatch = m.TryGetValue("department_mismatch", out object dm) && dm is bool flag ? flag : (bool?)null,
        };
    }

    /// <summary>The laptop as read from firmware, plus the identity derived from it.</summary>
    public sealed class LaptopInfo
    {
        public string Manufacturer { get; set; } = "";
        public string Model { get; set; } = "";
        public string ModelNumber { get; set; } = "";
        public string ProductName { get; set; }
        /// <summary>Raw values as reported; null when missing or a placeholder.</summary>
        public string SerialNumber { get; set; }
        public string SystemUuid { get; set; }
        public string BoardSerial { get; set; }
        public string AssetTag { get; set; }
        /// <summary>Stored for reference only. Never used to identify the laptop.</summary>
        public string Hostname { get; set; }
        public LaptopIdentityKey Identity { get; set; } = LaptopIdentityKey.Unverified(null);

        /// <summary>Derives <see cref="Identity"/> from the identifiers currently set.</summary>
        public LaptopInfo DeriveIdentity(bool allowBoardSerial = false)
        {
            Identity = LaptopIdentityKey.From(Manufacturer, SerialNumber, SystemUuid, BoardSerial, allowBoardSerial);
            return this;
        }

        internal Dictionary<string, object> ToMap()
        {
            var id = new Dictionary<string, object>(StringComparer.Ordinal) { ["method"] = Identity.Method, ["verified"] = Identity.IsVerified };
            if (Identity.Key != null) id["key"] = Identity.Key;
            if (Identity.Reason != null) id["reason"] = Identity.Reason;
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["manufacturer"] = Manufacturer ?? "", ["model"] = Model ?? "", ["model_number"] = ModelNumber ?? "", ["identity"] = id,
            };
            if (ProductName != null) m["product_name"] = ProductName;
            if (SerialNumber != null) m["serial_number"] = SerialNumber;
            if (SystemUuid != null) m["system_uuid"] = SystemUuid;
            if (BoardSerial != null) m["board_serial"] = BoardSerial;
            if (AssetTag != null) m["asset_tag"] = AssetTag;
            if (Hostname != null) m["hostname"] = Hostname;
            return m;
        }

        internal static LaptopInfo FromMap(Dictionary<string, object> m)
        {
            var id = CanonicalJson.Obj(m, "identity") ?? throw new FormatException("Record: laptop.identity is missing.");
            if (!LaptopIdentityKey.TryRestore(CanonicalJson.Str(id, "method"), CanonicalJson.Str(id, "key"), CanonicalJson.Str(id, "reason"), out LaptopIdentityKey key))
                throw new FormatException("Record: laptop.identity is not valid.");
            return new LaptopInfo
            {
                Manufacturer = CanonicalJson.Str(m, "manufacturer") ?? "", Model = CanonicalJson.Str(m, "model") ?? "",
                ModelNumber = CanonicalJson.Str(m, "model_number") ?? "", ProductName = CanonicalJson.Str(m, "product_name"),
                SerialNumber = CanonicalJson.Str(m, "serial_number"), SystemUuid = CanonicalJson.Str(m, "system_uuid"),
                BoardSerial = CanonicalJson.Str(m, "board_serial"), AssetTag = CanonicalJson.Str(m, "asset_tag"),
                Hostname = CanonicalJson.Str(m, "hostname"), Identity = key,
            };
        }
    }

    /// <summary>
    /// The complete content of one inspection: who, which laptop, which USB, every collected value with
    /// its provenance, every test with the definition that applied. This object is editable while the
    /// inspection is in progress; <see cref="SealedInspection.Seal"/> freezes it.
    ///
    /// Delivery information (backup receipts, ITMS replies, QR and export events) is deliberately not
    /// part of the document, because it changes after sealing. It lives in <see cref="DeliveryLedger"/>.
    /// </summary>
    public sealed class InspectionDocument
    {
        public const string Schema = "bbtech-inspection/2";
        /// <summary>Raised when fields are added in a backwards-compatible way.</summary>
        public const int SchemaMinor = 0;

        public InspectionId InspectionId { get; set; }
        /// <summary>1 for the original; each correction adds one. Original and corrections share the inspection id.</summary>
        public int Revision { get; set; } = 1;
        /// <summary>SHA-256 of the revision this one corrects; null for revision 1.</summary>
        public string SupersedesSha256 { get; set; }
        public string CorrectionReason { get; set; }

        /// <summary>One of <see cref="InspectionMode"/>.</summary>
        public string Mode { get; set; }
        /// <summary>One of <see cref="InspectionOutcome"/>; set by <see cref="SealedInspection.Seal"/> from the tests.</summary>
        public string Outcome { get; set; }
        public string StartedAt { get; set; }
        public string CompletedAt { get; set; }
        /// <summary>The laptop clock's offset from UTC in minutes when the inspection completed (480 for Malaysia).</summary>
        public int UtcOffsetMinutes { get; set; }

        public string ToolName { get; set; } = "BBTech Laptop Tool";
        public string ToolVersion { get; set; } = "";
        /// <summary>Null while the stick is not registered. A registration id is never invented.</summary>
        public UsbSource Usb { get; set; }
        /// <summary>Version of the configuration bundle in force; null when none has been received.</summary>
        public long? ConfigVersion { get; set; }
        public int TestDefinitionsVersion { get; set; } = 1;
        public string TestDefinitionsSha256 { get; set; }

        public OperatorAttribution Operator { get; set; } = new OperatorAttribution();
        public LaptopInfo Laptop { get; set; } = new LaptopInfo();
        public List<RecordComponent> Components { get; set; } = new List<RecordComponent>();
        public List<RecordTestResult> Tests { get; set; } = new List<RecordTestResult>();
        public string Notes { get; set; } = "";

        /// <summary>
        /// The id this revision uses as the ITMS <c>request_id</c>. Revision 1 uses the inspection id
        /// itself. ITMS ignores a second body under an id it already holds, so a correction needs its own
        /// id; it is derived from the inspection id and the revision number, so retries stay idempotent.
        /// </summary>
        public string ItmsRequestId
        {
            get
            {
                if (Revision <= 1) return InspectionId.ToString();
                byte[] hash;
                using (var sha = SHA256.Create())
                    hash = sha.ComputeHash(Encoding.UTF8.GetBytes("bbtech-inspection-revision|" + InspectionId + "|" + Revision.ToString(CultureInfo.InvariantCulture)));
                var bytes = new byte[16];
                Array.Copy(hash, bytes, 16);
                bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80); // version 8 (custom, RFC 9562) in .NET's byte layout
                bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC variant
                return new Guid(bytes).ToString("D").ToLowerInvariant();
            }
        }

        public List<string> Validate()
        {
            var e = new List<string>();
            if (InspectionId.IsEmpty) e.Add("The inspection id is missing.");
            if (Revision < 1) e.Add("Revision must be 1 or higher.");
            if (Revision == 1 && SupersedesSha256 != null) e.Add("Revision 1 cannot supersede another record.");
            if (Revision > 1 && !IsSha256(SupersedesSha256)) e.Add("A correction must name the SHA-256 of the revision it replaces.");
            if (Revision > 1 && string.IsNullOrWhiteSpace(CorrectionReason)) e.Add("A correction needs a reason.");
            if (!InspectionMode.IsKnown(Mode)) e.Add("Unknown inspection mode \"" + Mode + "\".");
            if (!RecordTime.IsValid(StartedAt)) e.Add("The start time is missing or not in UTC format.");
            if (!RecordTime.IsValid(CompletedAt)) e.Add("The completion time is missing or not in UTC format.");
            if (RecordTime.TryParse(StartedAt, out DateTime s) && RecordTime.TryParse(CompletedAt, out DateTime c) && c < s) e.Add("The inspection completes before it starts.");
            if (UtcOffsetMinutes < -14 * 60 || UtcOffsetMinutes > 14 * 60) e.Add("The UTC offset is out of range.");
            if (string.IsNullOrWhiteSpace(ToolVersion)) e.Add("The tool version is missing.");
            if (TestDefinitionsVersion < 1) e.Add("The test definitions version is missing.");
            if (TestDefinitionsSha256 != null && !IsSha256(TestDefinitionsSha256)) e.Add("The test definitions hash is not a SHA-256.");

            if (Operator == null) e.Add("The operator is missing.");
            else
            {
                if (string.IsNullOrWhiteSpace(Operator.Name)) e.Add("The operator name is missing.");
                if (string.IsNullOrWhiteSpace(Operator.Department)) e.Add("The department is missing.");
                if (Operator.IdentityAssurance != OperatorAttribution.SelfSelected && Operator.IdentityAssurance != OperatorAttribution.SelectedAtFinish)
                    e.Add("Operator identity assurance must be \"" + OperatorAttribution.SelfSelected + "\" or \"" + OperatorAttribution.SelectedAtFinish + "\".");
                if (Operator.DepartmentMismatch && string.IsNullOrWhiteSpace(Operator.MismatchReason)) e.Add("A department mismatch needs a recorded reason.");
                if (Operator.WorkCategory != null && !WorkCategory.IsKnown(Operator.WorkCategory)) e.Add("Unknown work category \"" + Operator.WorkCategory + "\".");
            }

            if (Laptop == null || Laptop.Identity == null) e.Add("The laptop identity is missing.");
            else
            {
                // The stored identity must be exactly what the stored identifiers produce, with or without the board rule.
                var strict = LaptopIdentityKey.From(Laptop.Manufacturer, Laptop.SerialNumber, Laptop.SystemUuid, Laptop.BoardSerial, false);
                var withBoard = LaptopIdentityKey.From(Laptop.Manufacturer, Laptop.SerialNumber, Laptop.SystemUuid, Laptop.BoardSerial, true);
                bool matches = (Laptop.Identity.Method == strict.Method && Laptop.Identity.Key == strict.Key) ||
                               (Laptop.Identity.Method == withBoard.Method && Laptop.Identity.Key == withBoard.Key);
                if (!matches) e.Add("The laptop identity does not match the laptop's identifiers.");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in Tests ?? new List<RecordTestResult>())
            {
                string label = "Test \"" + (t.TestId ?? "") + "\": ";
                if (string.IsNullOrWhiteSpace(t.TestId)) e.Add("A test has no id.");
                else if (!ids.Add(t.TestId)) e.Add(label + "listed twice.");
                if (string.IsNullOrWhiteSpace(t.Name)) e.Add(label + "the name is missing.");
                if (t.DefinitionVersion < 1) e.Add(label + "the definition version is missing.");
                if (!TestStatus.All.Contains(t.Status)) e.Add(label + "unknown status \"" + t.Status + "\".");
                if (!TestVerification.IsKnown(t.Verification)) e.Add(label + "unknown verification \"" + t.Verification + "\".");
                if (t.CompletedAt != null && !RecordTime.IsValid(t.CompletedAt)) e.Add(label + "the completion time is not in UTC format.");
            }

            foreach (var comp in Components ?? new List<RecordComponent>())
            {
                if (string.IsNullOrWhiteSpace(comp.Category)) { e.Add("A component has no category."); continue; }
                foreach (var v in comp.Values)
                {
                    string label = comp.Category + "." + (v.Field ?? "") + ": ";
                    if (string.IsNullOrWhiteSpace(v.Field)) e.Add(comp.Category + ": a value has no field name.");
                    if (!ValueStatus.All.Contains(v.Status)) e.Add(label + "unknown status \"" + v.Status + "\".");
                    if (!Evidence.All.Contains(v.Evidence)) e.Add(label + "unknown evidence \"" + v.Evidence + "\".");
                    if (v.Status == ValueStatus.Ok && v.Value == null) e.Add(label + "status OK without a value.");
                    if (v.Status != ValueStatus.Ok && v.Value != null) e.Add(label + "a value is given although the status says it is missing.");
                    if (v.Status != ValueStatus.Ok && string.IsNullOrWhiteSpace(v.Reason)) e.Add(label + "a missing value needs a reason.");
                    if (v.CollectedAt != null && !RecordTime.IsValid(v.CollectedAt)) e.Add(label + "the collection time is not in UTC format.");
                }
            }
            return e;
        }

        internal static bool IsSha256(string s) => s != null && s.Length == 64 && s.All(ch => (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'));

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["schema"] = Schema, ["schema_minor"] = (long)SchemaMinor,
                ["inspection_id"] = InspectionId.ToString(), ["revision"] = (long)Revision,
                ["itms_request_id"] = ItmsRequestId,
                ["mode"] = Mode, ["outcome"] = Outcome,
                ["started_at"] = StartedAt, ["completed_at"] = CompletedAt, ["utc_offset_minutes"] = (long)UtcOffsetMinutes,
                ["tool"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["name"] = ToolName ?? "", ["version"] = ToolVersion ?? "" },
                ["source_usb"] = Usb == null ? null : new Dictionary<string, object>(StringComparer.Ordinal)
                    { ["registration_id"] = Usb.RegistrationId.ToString(), ["generation"] = (long)Usb.Generation },
                ["test_definitions"] = TestDefsMap(),
                ["operator"] = Operator.ToMap(), ["laptop"] = Laptop.ToMap(),
                ["components"] = Components.Select(c => (object)c.ToMap()).ToList(),
                ["tests"] = Tests.Select(t => (object)t.ToMap()).ToList(),
                ["notes"] = Notes ?? "",
            };
            if (ConfigVersion.HasValue) m["config_version"] = ConfigVersion.Value;
            if (SupersedesSha256 != null) m["supersedes_sha256"] = SupersedesSha256;
            if (CorrectionReason != null) m["correction_reason"] = CorrectionReason;
            return m;
        }

        private Dictionary<string, object> TestDefsMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal) { ["version"] = (long)TestDefinitionsVersion };
            if (TestDefinitionsSha256 != null) m["sha256"] = TestDefinitionsSha256;
            return m;
        }

        public static InspectionDocument FromMap(Dictionary<string, object> m)
        {
            if (m == null) throw new FormatException("Record: the document must be an object.");
            string schema = CanonicalJson.Str(m, "schema");
            if (schema != Schema) throw new FormatException("Record: unsupported schema \"" + schema + "\" (this version reads " + Schema + ").");
            var tool = CanonicalJson.Obj(m, "tool") ?? new Dictionary<string, object>();
            var usb = CanonicalJson.Obj(m, "source_usb");
            var defs = CanonicalJson.Obj(m, "test_definitions") ?? new Dictionary<string, object>();
            var doc = new InspectionDocument
            {
                InspectionId = Records.InspectionId.Parse(CanonicalJson.Str(m, "inspection_id")),
                Revision = (int)(CanonicalJson.Int(m, "revision") ?? 1),
                SupersedesSha256 = CanonicalJson.Str(m, "supersedes_sha256"), CorrectionReason = CanonicalJson.Str(m, "correction_reason"),
                Mode = CanonicalJson.Str(m, "mode"), Outcome = CanonicalJson.Str(m, "outcome"),
                StartedAt = CanonicalJson.Str(m, "started_at"), CompletedAt = CanonicalJson.Str(m, "completed_at"),
                UtcOffsetMinutes = (int)(CanonicalJson.Int(m, "utc_offset_minutes") ?? 0),
                ToolName = CanonicalJson.Str(tool, "name") ?? "", ToolVersion = CanonicalJson.Str(tool, "version") ?? "",
                Usb = usb == null ? null : new UsbSource(UsbRegistrationId.Parse(CanonicalJson.Str(usb, "registration_id")), (int)(CanonicalJson.Int(usb, "generation") ?? 0)),
                ConfigVersion = CanonicalJson.Int(m, "config_version"),
                TestDefinitionsVersion = (int)(CanonicalJson.Int(defs, "version") ?? 0), TestDefinitionsSha256 = CanonicalJson.Str(defs, "sha256"),
                Operator = OperatorAttribution.FromMap(CanonicalJson.Obj(m, "operator") ?? throw new FormatException("Record: operator is missing.")),
                Laptop = LaptopInfo.FromMap(CanonicalJson.Obj(m, "laptop") ?? throw new FormatException("Record: laptop is missing.")),
                Components = (CanonicalJson.Arr(m, "components") ?? new List<object>())
                    .Select(o => RecordComponent.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Record: a component must be an object."))).ToList(),
                Tests = (CanonicalJson.Arr(m, "tests") ?? new List<object>())
                    .Select(o => RecordTestResult.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Record: a test must be an object."))).ToList(),
                Notes = CanonicalJson.Str(m, "notes") ?? "",
            };
            return doc;
        }
    }

    /// <summary>
    /// An inspection frozen at the moment it was saved: the canonical JSON text and its SHA-256.
    /// Nothing can change a sealed inspection. A correction is a new revision (<see cref="Revise"/>)
    /// that names the hash of the one it replaces; the original stays.
    /// </summary>
    public sealed class SealedInspection
    {
        public const string EnvelopeFormat = "bbtech-sealed-inspection/1";

        /// <summary>Canonical JSON of the record; the bytes that are hashed, stored, backed up and sent.</summary>
        public string RecordJson { get; }
        /// <summary>Lower-case hex SHA-256 of <see cref="RecordJson"/> in UTF-8.</summary>
        public string Sha256 { get; }

        public InspectionId InspectionId { get; }
        public int Revision { get; }

        private SealedInspection(string recordJson, string sha256, InspectionId id, int revision)
        {
            RecordJson = recordJson; Sha256 = sha256; InspectionId = id; Revision = revision;
        }

        /// <summary>A fresh copy of the content. Changing it does not affect the sealed record.</summary>
        public InspectionDocument Document => InspectionDocument.FromMap((Dictionary<string, object>)CanonicalJson.Parse(RecordJson));

        /// <summary>
        /// Computes the outcome from the tests, validates and freezes the document.
        /// Throws <see cref="InvalidOperationException"/> listing every problem when it is not valid.
        /// </summary>
        public static SealedInspection Seal(InspectionDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            document.Outcome = InspectionOutcome.Compute(document.Tests);
            var errors = document.Validate();
            if (errors.Count > 0) throw new InvalidOperationException("The inspection cannot be saved: " + string.Join(" ", errors));
            string json = CanonicalJson.Write(document.ToMap());
            return new SealedInspection(json, CanonicalJson.Sha256Hex(new UTF8Encoding(false).GetBytes(json)), document.InspectionId, document.Revision);
        }

        /// <summary>The stored form: the record with its hash beside it.</summary>
        public string ToEnvelopeJson() => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["format"] = EnvelopeFormat, ["sha256"] = Sha256, ["record"] = CanonicalJson.Parse(RecordJson),
        });

        /// <summary>
        /// Opens a stored envelope and proves it is intact: the hash is recomputed from the record and the
        /// record is validated again. Throws <see cref="FormatException"/> when anything does not match.
        /// </summary>
        public static SealedInspection Open(string envelopeJson)
        {
            var env = CanonicalJson.Parse(envelopeJson) as Dictionary<string, object> ?? throw new FormatException("Sealed inspection: the envelope must be an object.");
            string format = CanonicalJson.Str(env, "format");
            if (format != EnvelopeFormat) throw new FormatException("Sealed inspection: unsupported format \"" + format + "\".");
            var record = CanonicalJson.Obj(env, "record") ?? throw new FormatException("Sealed inspection: the record is missing.");
            return FromRecord(record, CanonicalJson.Str(env, "sha256"));
        }

        /// <summary>Rebuilds a sealed inspection from a parsed record and the hash it is expected to have.</summary>
        public static SealedInspection FromRecord(Dictionary<string, object> record, string expectedSha256)
        {
            string json = CanonicalJson.Write(record);
            string actual = CanonicalJson.Sha256Hex(new UTF8Encoding(false).GetBytes(json));
            if (!string.Equals(actual, expectedSha256, StringComparison.Ordinal))
                throw new FormatException("Sealed inspection: the content does not match its hash (the record was altered or damaged).");
            var doc = InspectionDocument.FromMap(record);
            var errors = doc.Validate();
            if (!InspectionOutcome.All.Contains(doc.Outcome)) errors.Add("Unknown outcome \"" + doc.Outcome + "\".");
            else if (doc.Outcome != InspectionOutcome.Compute(doc.Tests)) errors.Add("The outcome does not follow from the test results.");
            if (CanonicalJson.Str(record, "itms_request_id") != doc.ItmsRequestId) errors.Add("The ITMS request id does not belong to this inspection and revision.");
            if (errors.Count > 0) throw new FormatException("Sealed inspection: " + string.Join(" ", errors));
            return new SealedInspection(json, actual, doc.InspectionId, doc.Revision);
        }

        /// <summary>
        /// Starts a correction: an editable copy with the same inspection id, the next revision number and
        /// a link to this revision's hash. Seal it to produce the corrected record. This record is unchanged.
        /// </summary>
        public InspectionDocument Revise(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A correction needs a reason.", nameof(reason));
            var doc = Document;
            doc.Revision = Revision + 1;
            doc.SupersedesSha256 = Sha256;
            doc.CorrectionReason = reason.Trim();
            return doc;
        }
    }
}
