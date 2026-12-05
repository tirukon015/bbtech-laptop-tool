using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Testing;

namespace BBTech.Core.Records
{
    /// <summary>The two independent inspection modes. Neither requires the other.</summary>
    public static class InspectionMode
    {
        public const string Hardware = "HARDWARE";
        public const string SoftwareQc = "SOFTWARE_QC";
        /// <summary>Departmental Work run from a checklist the administrator published in the Hub (platform 2.0).</summary>
        public const string Checklist = "CHECKLIST";

        public static bool IsKnown(string mode) => mode == Hardware || mode == SoftwareQc || mode == Checklist;

        /// <summary>Hardware department runs Hardware mode; every other department runs Software/QC.</summary>
        public static string ForDepartment(string department) =>
            string.Equals(department, Departments.Hardware, StringComparison.OrdinalIgnoreCase) ? Hardware : SoftwareQc;
    }

    /// <summary>Whether a test result is decided by a person or checked by the application.</summary>
    public static class TestVerification
    {
        public const string Manual = "MANUAL";
        public const string MachineVerified = "MACHINE_VERIFIED";
        public static bool IsKnown(string v) => v == Manual || v == MachineVerified;
    }

    /// <summary>What an operator must attach or enter before a result is accepted.</summary>
    public static class EvidenceRequirement
    {
        public const string None = "NONE";
        public const string CommentOnFail = "COMMENT_ON_FAIL";
        public const string CommentAlways = "COMMENT_ALWAYS";
        public const string Measurement = "MEASUREMENT";
        public static bool IsKnown(string v) => v == None || v == CommentOnFail || v == CommentAlways || v == Measurement;
    }

    /// <summary>A test's place in one department's checklist.</summary>
    public sealed class TestAssignment
    {
        public string Department { get; set; }
        public bool Mandatory { get; set; }
        /// <summary>SKIPPED is an acceptable outcome (for example no headphone jack on this model).</summary>
        public bool SkipAllowed { get; set; }
        /// <summary>Shown only under Advanced Testing, not in the default checklist.</summary>
        public bool Advanced { get; set; }
        public int Order { get; set; }

        internal Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["department"] = Department, ["mandatory"] = Mandatory, ["skip_allowed"] = SkipAllowed, ["advanced"] = Advanced, ["order"] = (long)Order,
        };

        internal static TestAssignment FromMap(Dictionary<string, object> m) => new TestAssignment
        {
            Department = CanonicalJson.Str(m, "department"), Mandatory = CanonicalJson.Bool(m, "mandatory") ?? false,
            SkipAllowed = CanonicalJson.Bool(m, "skip_allowed") ?? false, Advanced = CanonicalJson.Bool(m, "advanced") ?? false,
            Order = (int)(CanonicalJson.Int(m, "order") ?? 0),
        };
    }

    /// <summary>
    /// One version of one test. <see cref="Id"/> is permanent: it is the string stored with every result
    /// ("Keyboard", "SoftwareDrivers", "QcWindows" ...), which for built-in tests is the existing
    /// <see cref="HardwareTest"/> enum name, so results saved by earlier versions stay readable.
    /// Editing a test produces a new <see cref="Version"/>; earlier versions are kept in the records
    /// that used them.
    /// </summary>
    public sealed class TestDefinition
    {
        public string Id { get; set; }
        public int Version { get; set; } = 1;
        public string Name { get; set; }
        public string Description { get; set; } = "";
        public string Instructions { get; set; } = "";
        public string ExpectedResult { get; set; } = "";
        public string Verification { get; set; } = TestVerification.Manual;
        public string EvidenceRequirement { get; set; } = Records.EvidenceRequirement.None;
        /// <summary>Disabled tests are hidden from new inspections but can be enabled again.</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>Retired tests are never offered again. The definition stays so history can name it.</summary>
        public bool Retired { get; set; }
        public List<TestAssignment> Assignments { get; set; } = new List<TestAssignment>();

        public bool IsActive => Enabled && !Retired;

        public TestAssignment AssignmentFor(string department) =>
            Assignments.FirstOrDefault(a => string.Equals(a.Department, department, StringComparison.OrdinalIgnoreCase));

        /// <summary>True when the built-in enum knows this id (a panel exists for it in the application).</summary>
        public bool IsBuiltIn => Enum.TryParse(Id, out HardwareTest _);

        internal Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["id"] = Id, ["version"] = (long)Version, ["name"] = Name, ["description"] = Description ?? "",
            ["instructions"] = Instructions ?? "", ["expected_result"] = ExpectedResult ?? "",
            ["verification"] = Verification, ["evidence_requirement"] = EvidenceRequirement,
            ["enabled"] = Enabled, ["retired"] = Retired,
            ["assignments"] = Assignments.Select(a => (object)a.ToMap()).ToList(),
        };

        internal static TestDefinition FromMap(Dictionary<string, object> m) => new TestDefinition
        {
            Id = CanonicalJson.Str(m, "id"), Version = (int)(CanonicalJson.Int(m, "version") ?? 1), Name = CanonicalJson.Str(m, "name"),
            Description = CanonicalJson.Str(m, "description") ?? "", Instructions = CanonicalJson.Str(m, "instructions") ?? "",
            ExpectedResult = CanonicalJson.Str(m, "expected_result") ?? "",
            Verification = CanonicalJson.Str(m, "verification") ?? TestVerification.Manual,
            EvidenceRequirement = CanonicalJson.Str(m, "evidence_requirement") ?? Records.EvidenceRequirement.None,
            Enabled = CanonicalJson.Bool(m, "enabled") ?? true, Retired = CanonicalJson.Bool(m, "retired") ?? false,
            Assignments = (CanonicalJson.Arr(m, "assignments") ?? new List<object>())
                .Select(o => TestAssignment.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Test definition: an assignment must be an object."))).ToList(),
        };

        internal TestDefinition Clone() => FromMap(ToMap());
        /// <summary>An independent copy (used when an administrator restores an earlier version).</summary>
        public TestDefinition Copy() => Clone();
    }

    /// <summary>
    /// A published set of test definitions. Sets are immutable once published: an administrator's change
    /// produces the next <see cref="Version"/> through <see cref="Publish"/>. Each inspection record stores
    /// the set version and a copy of every definition it used, so later changes cannot rewrite history.
    /// </summary>
    public sealed class TestDefinitionSet
    {
        public const string Schema = "bbtech-test-definitions/1";

        public int Version { get; }
        /// <summary>UTC publication time (<see cref="RecordTime"/>); null for the built-in set.</summary>
        public string PublishedAt { get; }
        public string Author { get; }
        public IReadOnlyList<TestDefinition> Definitions { get; }

        public TestDefinitionSet(int version, string publishedAt, string author, IEnumerable<TestDefinition> definitions)
        {
            Version = version;
            PublishedAt = publishedAt;
            Author = author ?? "";
            Definitions = (definitions ?? Enumerable.Empty<TestDefinition>()).Select(d => d.Clone()).ToList().AsReadOnly();
            var errors = Validate();
            if (errors.Count > 0) throw new ArgumentException("Invalid test definition set: " + string.Join(" ", errors));
        }

        public TestDefinition Find(string id) => Definitions.FirstOrDefault(d => d.Id == id);

        /// <summary>Tests offered to a department for a new inspection, in checklist order.</summary>
        public IReadOnlyList<TestDefinition> ForDepartment(string department, bool includeAdvanced = false) =>
            Definitions.Where(d => d.IsActive)
                       .Select(d => new { d, a = d.AssignmentFor(department) })
                       .Where(x => x.a != null && (includeAdvanced || !x.a.Advanced))
                       .OrderBy(x => x.a.Order).ThenBy(x => x.d.Id, StringComparer.Ordinal)
                       .Select(x => x.d).ToList();

        public IReadOnlyList<string> MandatoryIds(string department) =>
            ForDepartment(department, includeAdvanced: true).Where(d => d.AssignmentFor(department).Mandatory).Select(d => d.Id).ToList();

        public List<string> Validate()
        {
            var errors = new List<string>();
            if (Version < 1) errors.Add("Version must be 1 or higher.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in Definitions)
            {
                string label = "Test \"" + (d.Id ?? "") + "\": ";
                if (string.IsNullOrWhiteSpace(d.Id) || d.Id != d.Id.Trim() || d.Id.Length > 64 || d.Id.Any(c => !(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') || c > 127))
                    errors.Add(label + "the id must be 1 to 64 ASCII letters, digits, '.', '_' or '-'.");
                else if (!seen.Add(d.Id)) errors.Add(label + "the id is used twice.");
                if (d.Version < 1) errors.Add(label + "version must be 1 or higher.");
                if (string.IsNullOrWhiteSpace(d.Name)) errors.Add(label + "a name is required.");
                if (!TestVerification.IsKnown(d.Verification)) errors.Add(label + "unknown verification \"" + d.Verification + "\".");
                if (!Records.EvidenceRequirement.IsKnown(d.EvidenceRequirement)) errors.Add(label + "unknown evidence requirement \"" + d.EvidenceRequirement + "\".");
                var depts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in d.Assignments)
                {
                    if (string.IsNullOrWhiteSpace(a.Department)) errors.Add(label + "an assignment has no department.");
                    else if (!depts.Add(a.Department)) errors.Add(label + "assigned twice to " + a.Department + ".");
                    if (a.Mandatory && a.Advanced) errors.Add(label + "a mandatory test cannot be Advanced-only in " + a.Department + ".");
                }
            }
            return errors;
        }

        /// <summary>
        /// Produces the next version from an edited list. Rules that protect history:
        /// an id that existed before must still exist (retire it instead of deleting it); a retired test
        /// stays retired; a definition whose content changed gets its version number increased by one;
        /// an unchanged definition keeps its version.
        /// </summary>
        public TestDefinitionSet Publish(IEnumerable<TestDefinition> edited, string author, DateTime publishedAtUtc)
        {
            var next = (edited ?? Enumerable.Empty<TestDefinition>()).Select(d => d.Clone()).ToList();
            foreach (var old in Definitions)
            {
                var now = next.FirstOrDefault(d => d.Id == old.Id);
                if (now == null) throw new InvalidOperationException("Test \"" + old.Id + "\" cannot be deleted because inspections may refer to it. Retire it instead.");
                if (old.Retired && !now.Retired) throw new InvalidOperationException("Test \"" + old.Id + "\" is retired and cannot be brought back. Create a new test.");
                now.Version = old.Version;
                bool changed = CanonicalJson.Write(now.ToMap()) != CanonicalJson.Write(old.ToMap());
                if (changed) now.Version = old.Version + 1;
            }
            foreach (var added in next.Where(d => Find(d.Id) == null)) added.Version = 1;
            return new TestDefinitionSet(Version + 1, RecordTime.Utc(publishedAtUtc), author, next);
        }

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["schema"] = Schema, ["version"] = (long)Version, ["author"] = Author,
                ["definitions"] = Definitions.Select(d => (object)d.ToMap()).ToList(),
            };
            if (PublishedAt != null) m["published_at"] = PublishedAt;
            return m;
        }

        public string ToJson() => CanonicalJson.Write(ToMap());

        /// <summary>SHA-256 of the canonical form: identifies exactly this content.</summary>
        public string Sha256 => CanonicalJson.Sha256Hex(ToMap());

        public static TestDefinitionSet FromJson(string json)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("Test definitions: the document must be an object.");
            string schema = CanonicalJson.Str(m, "schema");
            if (schema != Schema) throw new FormatException("Test definitions: unsupported schema \"" + schema + "\".");
            var defs = (CanonicalJson.Arr(m, "definitions") ?? new List<object>())
                .Select(o => TestDefinition.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Test definitions: a definition must be an object.")));
            try
            {
                return new TestDefinitionSet((int)(CanonicalJson.Int(m, "version") ?? 0), CanonicalJson.Str(m, "published_at"), CanonicalJson.Str(m, "author"), defs);
            }
            catch (ArgumentException ex) { throw new FormatException(ex.Message); }
        }

        // ------------------------------------------------------------------ built-in set

        public const string ScreenColourId = "ScreenColour";

        /// <summary>The six tests of the default hardware checklist, in order.</summary>
        public static readonly string[] DefaultHardwareIds =
        {
            nameof(HardwareTest.Keyboard), nameof(HardwareTest.Touchpad), nameof(HardwareTest.Display),
            ScreenColourId, nameof(HardwareTest.Battery), nameof(HardwareTest.Storage),
        };

        /// <summary>Tests whose verdict comes from a measurement the application reads itself.</summary>
        private static readonly string[] MachineVerifiedIds =
        {
            nameof(HardwareTest.Battery), nameof(HardwareTest.Storage), nameof(HardwareTest.Ram),
            nameof(HardwareTest.SoftwareDrivers), nameof(HardwareTest.SoftwareWindowsActivation), nameof(HardwareTest.SoftwareOfficeActivation),
        };

        /// <summary>
        /// Version 1: the tests the application has always had (from <see cref="QcRequirements.Default"/>),
        /// with the Hardware department's default checklist reduced to the six standard tests and the
        /// remaining hardware tests kept under Advanced Testing. Software, QC and Delivery lists are
        /// unchanged. Used until an administrator publishes a set from the server.
        /// </summary>
        public static TestDefinitionSet BuiltIn()
        {
            var defs = new List<TestDefinition>();
            TestDefinition Get(string id, string name)
            {
                var d = defs.FirstOrDefault(x => x.Id == id);
                if (d != null) return d;
                d = new TestDefinition
                {
                    Id = id, Name = name,
                    Verification = MachineVerifiedIds.Contains(id) ? TestVerification.MachineVerified : TestVerification.Manual,
                    EvidenceRequirement = Records.EvidenceRequirement.CommentOnFail,
                };
                defs.Add(d);
                return d;
            }

            // Hardware: the six defaults first, mandatory, in the stated order.
            string[] defaultNames = { "Keyboard", "Touchpad", "Display", "Screen Colour", "Battery Health", "SSD Health" };
            for (int i = 0; i < DefaultHardwareIds.Length; i++)
                Get(DefaultHardwareIds[i], defaultNames[i]).Assignments.Add(new TestAssignment { Department = Departments.Hardware, Mandatory = true, Order = i + 1 });
            Get(ScreenColourId, "Screen Colour").Description = "Solid colour screens to check colour, backlight and dead pixels.";

            var legacy = QcRequirements.Default();
            var orders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Departments.Hardware] = 100 };
            foreach (var t in legacy.Tests)
            {
                bool isDefaultHardware = t.Department == Departments.Hardware && DefaultHardwareIds.Contains(t.TestId);
                if (isDefaultHardware) continue;
                var d = Get(t.TestId, t.Label);
                if (d.AssignmentFor(t.Department) != null) continue;
                orders.TryGetValue(t.Department, out int order);
                orders[t.Department] = ++order;
                bool hardware = t.Department == Departments.Hardware;
                d.Assignments.Add(new TestAssignment
                {
                    Department = t.Department, Order = order, SkipAllowed = t.SkipAllowed,
                    Mandatory = hardware ? false : t.Required, Advanced = hardware,
                });
            }
            return new TestDefinitionSet(1, null, "built-in", defs);
        }
    }
}
