using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BBTech.Core.Records;

namespace BBTech.Core.FinalTesting
{
    /// <summary>
    /// Reads values out of an ITMS answer without ever throwing: a field of another type, or a missing one, reads as
    /// empty. What ITMS says is shown to staff, so nothing here guesses a value that was not sent.
    /// </summary>
    internal static class J
    {
        public static string S(IDictionary<string, object> m, string key)
        {
            if (m == null || !m.TryGetValue(key, out object v) || v == null) return "";
            if (v is string s) return s;
            if (v is bool b) return b ? "true" : "false";
            if (v is long || v is int || v is decimal || v is double) return Convert.ToString(v, CultureInfo.InvariantCulture);
            return "";
        }

        public static bool B(IDictionary<string, object> m, string key) => m != null && m.TryGetValue(key, out object v) && v is bool b && b;

        public static int I(IDictionary<string, object> m, string key)
        {
            if (m == null || !m.TryGetValue(key, out object v) || v == null) return 0;
            if (v is long l) return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, l));
            if (v is int i) return i;
            return v is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
        }

        public static Dictionary<string, object> O(IDictionary<string, object> m, string key) =>
            m != null && m.TryGetValue(key, out object v) ? v as Dictionary<string, object> : null;

        public static List<object> A(IDictionary<string, object> m, string key) =>
            m != null && m.TryGetValue(key, out object v) && v is List<object> list ? list : new List<object>();

        public static IEnumerable<Dictionary<string, object>> Objects(IDictionary<string, object> m, string key) => A(m, key).OfType<Dictionary<string, object>>();

        /// <summary>An object whose values are all text: { key: "text" }. Anything else is left out.</summary>
        public static Dictionary<string, string> Texts(IDictionary<string, object> m, string key)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var o = O(m, key);
            if (o == null) return result;
            foreach (var kv in o) if (kv.Value is string s) result[kv.Key] = s;
            return result;
        }
    }

    /// <summary>Times as ITMS and this program write them (ISO 8601, UTC).</summary>
    public static class FinalTime
    {
        public static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        public static DateTime? Parse(string iso) =>
            !string.IsNullOrWhiteSpace(iso) && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime d) ? d : (DateTime?)null;

        /// <summary>For the screen: "22 Dec 2026, 14:05" in this computer's time, or empty when there is no time.</summary>
        public static string Local(string iso)
        {
            var d = Parse(iso);
            return d == null ? "" : d.Value.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>One item of the Final Testing checklist, exactly as ITMS defines it.</summary>
    public sealed class FinalChecklistItem
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Group { get; set; } = "";
        public bool AllowNa { get; set; }

        internal static FinalChecklistItem From(Dictionary<string, object> m)
        {
            string key = J.S(m, "key").Trim();
            if (key.Length == 0) return null;
            string label = J.S(m, "label").Trim();
            return new FinalChecklistItem { Key = key, Label = label.Length > 0 ? label : key.Replace('_', ' '), Group = J.S(m, "group").Trim(), AllowNa = J.B(m, "allow_na") };
        }
    }

    /// <summary>One Final Testing round of a laptop in ITMS.</summary>
    public sealed class FinalRound
    {
        public string CheckId { get; set; } = "";
        public int RoundNo { get; set; }
        public string Status { get; set; } = "";
        public string StatusLabel { get; set; } = "";
        /// <summary>"itms" or "laptop_tool".</summary>
        public string Source { get; set; } = "";
        /// <summary>The Laptop Tool record that made this round; empty when it was made in ITMS.</summary>
        public string RecordId { get; set; } = "";
        public string InspectionResult { get; set; } = "";
        public string InspectedByName { get; set; } = "";
        public string InspectedAt { get; set; } = "";
        /// <summary>The tester is not in the E-Commerce team and confirmed the work by typing their name.</summary>
        public bool TesterOutsideTeam { get; set; }
        public string Notes { get; set; } = "";
        public string Issues { get; set; } = "";
        public Dictionary<string, string> Checklist { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> ChecklistRemarks { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public string QcDecision { get; set; } = "";
        public string QcByName { get; set; } = "";
        public string QcAt { get; set; } = "";
        public string QcNotes { get; set; } = "";
        public string ReturnStage { get; set; } = "";
        public string ClosedReason { get; set; } = "";

        public string StatusText => StatusLabel.Length > 0 ? StatusLabel : Status.Replace('_', ' ');

        internal static FinalRound From(Dictionary<string, object> m)
        {
            if (m == null) return null;
            return new FinalRound
            {
                CheckId = J.S(m, "check_id"), RoundNo = J.I(m, "round_no"), Status = J.S(m, "status"), StatusLabel = J.S(m, "status_label"),
                Source = J.S(m, "source"), RecordId = J.S(m, "record_id"), InspectionResult = J.S(m, "inspection_result"),
                InspectedByName = J.S(m, "inspected_by_name"), InspectedAt = J.S(m, "inspected_at"), TesterOutsideTeam = J.B(m, "tester_outside_team"), Notes = J.S(m, "notes"), Issues = J.S(m, "issues"),
                Checklist = J.Texts(m, "checklist"), ChecklistRemarks = J.Texts(m, "checklist_remarks"),
                QcDecision = J.S(m, "qc_decision"), QcByName = J.S(m, "qc_by_name"), QcAt = J.S(m, "qc_at"), QcNotes = J.S(m, "qc_notes"),
                ReturnStage = J.S(m, "return_stage"), ClosedReason = J.S(m, "closed_reason"),
            };
        }
    }

    /// <summary>An earlier inspection request of the laptop and what QC decided about it.</summary>
    public sealed class ItmsInspectionSummary
    {
        public int RequestNo { get; set; }
        public string OverallResult { get; set; } = "";
        public string TestedBy { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string Decision { get; set; } = "";
        public string DecisionLabel { get; set; } = "";
        public string DecidedByName { get; set; } = "";
        public string DecidedAt { get; set; } = "";
    }

    public sealed class ItmsTimelineEntry
    {
        public string At { get; set; } = "";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Actor { get; set; } = "";
    }

    /// <summary>The shipment ITMS has recorded for a laptop.</summary>
    public sealed class ItmsShipment
    {
        public string ShipmentId { get; set; } = "";
        public string ShippedAt { get; set; } = "";
        public string ShippedByName { get; set; } = "";
        public string TesterName { get; set; } = "";
        public string Remarks { get; set; } = "";
        public string CheckId { get; set; } = "";
        /// <summary>Only in the answer to "ship": whether an existing sale was set to shipped.</summary>
        public bool SaleUpdated { get; set; }
        public string DeliveryStatus { get; set; } = "";

        internal static ItmsShipment From(Dictionary<string, object> m)
        {
            if (m == null) return null;
            return new ItmsShipment
            {
                ShipmentId = J.S(m, "shipment_id"), ShippedAt = J.S(m, "shipped_at"), ShippedByName = J.S(m, "shipped_by_name"), TesterName = J.S(m, "tester_name"),
                Remarks = J.S(m, "remarks"), CheckId = J.S(m, "check_id"), SaleUpdated = J.B(m, "sale_updated"), DeliveryStatus = J.S(m, "delivery_status"),
            };
        }
    }

    /// <summary>The laptop as ITMS has it. Nothing in it is typed or changed by this program.</summary>
    public sealed class ItmsLaptopRecord
    {
        /// <summary>The permanent ITMS laptop ID.</summary>
        public string DeviceId { get; set; } = "";
        /// <summary>The Stock ID printed on the label (ITMS calls it "serial number").</summary>
        public string StockId { get; set; } = "";
        /// <summary>The manufacturer's serial ITMS has on record; empty when it has none.</summary>
        public string HwSerial { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Brand { get; set; } = "";
        public string Model { get; set; } = "";
        public string Stage { get; set; } = "";
        public string Channel { get; set; } = "";
        public bool Sold { get; set; }
        public string DeliveryStatus { get; set; } = "";
        public string SoldAt { get; set; } = "";
        public string WorkflowStatus { get; set; } = "";
        public string WorkflowLabel { get; set; } = "";
        public bool Approved { get; set; }
        /// <summary>The latest Final Testing round; null when there is none.</summary>
        public FinalRound Round { get; set; }
        public ItmsShipment Shipment { get; set; }
        public List<FinalRound> Rounds { get; set; } = new List<FinalRound>();
        public List<ItmsInspectionSummary> Inspections { get; set; } = new List<ItmsInspectionSummary>();
        public List<ItmsTimelineEntry> Timeline { get; set; } = new List<ItmsTimelineEntry>();
        public bool CanTest { get; set; }
        public string CannotTestReason { get; set; } = "";
        public bool CanShip { get; set; }
        public string CannotShipReason { get; set; } = "";
        /// <summary>ITMS's own word for the shipment of this laptop ("not_shipped", "shipped"). Shown only; what the tool acts on is <see cref="Shipment"/>.</summary>
        public string ShipmentStatus { get; set; } = "";
        /// <summary>ITMS accepts a "Mark as Sold" request for this laptop from the Laptop Tool now.</summary>
        public bool CanRequestSold { get; set; }
        /// <summary>The latest "Mark as Sold" request ITMS has for this laptop; null when there is none.</summary>
        public FinalSoldRequest SoldRequest { get; set; }

        public bool HasLaptopId => Guid.TryParse(DeviceId, out _);
        /// <summary>The name to show: ITMS's device name, or brand and model.</summary>
        public string DisplayName => DeviceName.Trim().Length > 0 ? DeviceName.Trim() : (Brand + " " + Model).Trim();
        public string WorkflowText => WorkflowLabel.Length > 0 ? WorkflowLabel : WorkflowStatus.Replace('_', ' ');
        /// <summary>The sale and delivery state in words.</summary>
        public string SaleText => !Sold ? "Not sold" : "Sold" + (DeliveryStatus.Length > 0 && DeliveryStatus != "not_applicable" ? ", delivery " + DeliveryStatus.Replace('_', ' ') : "");

        internal static ItmsLaptopRecord From(Dictionary<string, object> m)
        {
            if (m == null) return null;
            var sale = J.O(m, "sale");
            var final = J.O(m, "final");
            var r = new ItmsLaptopRecord
            {
                DeviceId = J.S(m, "device_id").Trim(), StockId = J.S(m, "stock_id").Trim(), HwSerial = J.S(m, "hw_serial").Trim(),
                DeviceName = J.S(m, "device_name"), Brand = J.S(m, "brand"), Model = J.S(m, "model"), Stage = J.S(m, "stage"), Channel = J.S(m, "channel"),
                Sold = J.B(sale, "sold"), DeliveryStatus = J.S(sale, "delivery_status"), SoldAt = J.S(sale, "sold_at"),
                WorkflowStatus = J.S(final, "workflow_status"), WorkflowLabel = J.S(final, "workflow_label"), Approved = J.B(final, "approved"),
                Round = FinalRound.From(J.O(final, "round")), Shipment = ItmsShipment.From(J.O(m, "shipment")),
                CanTest = J.B(m, "can_test"), CannotTestReason = J.S(m, "cannot_test_reason"), CanShip = J.B(m, "can_ship"), CannotShipReason = J.S(m, "cannot_ship_reason"), ShipmentStatus = J.S(m, "shipment_status"),
                CanRequestSold = J.B(m, "can_request_sold"), SoldRequest = FinalSoldRequest.From(J.O(m, "sold_request")),
            };
            r.Rounds = J.Objects(m, "rounds").Select(FinalRound.From).Where(x => x != null).ToList();
            r.Inspections = J.Objects(m, "inspections").Select(i => new ItmsInspectionSummary
            {
                RequestNo = J.I(i, "request_no"), OverallResult = J.S(i, "overall_result"), TestedBy = J.S(i, "tested_by"), CreatedAt = J.S(i, "created_at"),
                Decision = J.S(i, "decision"), DecisionLabel = J.S(i, "decision_label"), DecidedByName = J.S(i, "decided_by_name"), DecidedAt = J.S(i, "decided_at"),
            }).ToList();
            r.Timeline = J.Objects(m, "timeline").Select(t => new ItmsTimelineEntry { At = J.S(t, "at"), Title = J.S(t, "title"), Detail = J.S(t, "detail"), Actor = J.S(t, "actor") }).ToList();
            return r;
        }
    }

    /// <summary>The answer to "lookup": the checklist ITMS wants answered now, and the laptops that match.</summary>
    public sealed class FinalLookup
    {
        public string ServerTime { get; set; } = "";
        public bool FinalQcRequired { get; set; }
        public string ChecklistVersion { get; set; } = "";
        public List<FinalChecklistItem> Checklist { get; set; } = new List<FinalChecklistItem>();
        public List<string> ReturnStages { get; set; } = new List<string>();
        public List<ItmsLaptopRecord> Matches { get; set; } = new List<ItmsLaptopRecord>();
        /// <summary>What this ITMS website can do, as it says itself ("named_tester", "sold_request"). Empty for an ITMS that was not updated.</summary>
        public List<string> Features { get; set; } = new List<string>();

        public const string NamedTesterFeature = "named_tester";
        public const string SoldRequestFeature = "sold_request";
        /// <summary>This ITMS records the tester by employee name. Without it nothing of a Final Testing is sent.</summary>
        public bool NamedTester => Features.Contains(NamedTesterFeature);
        /// <summary>This ITMS takes a "Mark as Sold" request from the Laptop Tool.</summary>
        public bool SoldRequests => NamedTester && Features.Contains(SoldRequestFeature);

        /// <summary>Reads the JSON text of a "lookup" answer. Null when the text is not a JSON object.</summary>
        public static FinalLookup FromJson(string json)
        {
            try { return BBTech.Core.Records.CanonicalJson.ParseLenient(json ?? "") is Dictionary<string, object> m ? From(m) : null; }
            catch (FormatException) { return null; }
        }

        internal static FinalLookup From(Dictionary<string, object> m) => new FinalLookup
        {
            ServerTime = J.S(m, "server_time"), FinalQcRequired = J.B(m, "final_qc_required"), ChecklistVersion = J.S(m, "checklist_version"),
            Checklist = J.Objects(m, "checklist").Select(FinalChecklistItem.From).Where(x => x != null).GroupBy(x => x.Key, StringComparer.Ordinal).Select(g => g.First()).ToList(),
            ReturnStages = J.A(m, "return_stages").OfType<string>().Where(s => s.Trim().Length > 0).ToList(),
            Matches = J.Objects(m, "matches").Select(ItmsLaptopRecord.From).Where(x => x != null).ToList(),
            Features = J.A(m, "features").OfType<string>().Select(f => f.Trim()).Where(f => f.Length > 0).Distinct(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>A "Mark as Sold" request as ITMS has it. ITMS staff press Mark as Sold there; the request never sells the laptop by itself.</summary>
    public sealed class FinalSoldRequest
    {
        public string Id { get; set; } = "";
        /// <summary>"open", "done" or "cancelled".</summary>
        public string Status { get; set; } = "";
        public string RequestedByName { get; set; } = "";
        public string RequestedAt { get; set; } = "";

        public bool Open => Status == "open";

        internal static FinalSoldRequest From(Dictionary<string, object> m) =>
            m == null ? null : new FinalSoldRequest { Id = J.S(m, "id"), Status = J.S(m, "status"), RequestedByName = J.S(m, "requested_by_name"), RequestedAt = J.S(m, "requested_at") };
    }

    /// <summary>
    /// The employee named for a Final Testing, a shipment or a "Mark as Sold" request: chosen from the employee list of
    /// the Inspection Hub, the same list a normal inspection uses. There is no sign-in and no code. Final Testing is
    /// the work of the E-Commerce team: an employee of that team only chooses their name, anyone else must also type
    /// their own full name to confirm.
    /// </summary>
    public sealed class FinalPerson
    {
        /// <summary>The employee ID of the Inspection Hub, as this program knows it.</summary>
        public string EmployeeId { get; set; } = "";
        /// <summary>The Hub's permanent reference of the employee. Kept in the record only; ITMS is not sent it.</summary>
        public string EmployeeRef { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>The Hub's role text; empty when the Hub gives none.</summary>
        public string Role { get; set; } = "";
        /// <summary>Department names, exactly as the Hub gives them.</summary>
        public List<string> Departments { get; set; } = new List<string>();
        /// <summary>What the employee typed to confirm; empty for an employee of the E-Commerce team.</summary>
        public string ConfirmedName { get; set; } = "";

        /// <summary>A department name without case, hyphens and spaces: "E-Commerce", "e commerce" and "ECOMMERCE" are the same.</summary>
        public static string NormalDepartment(string name) =>
            new string((name ?? "").Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

        public static bool IsEcommerce(IEnumerable<string> departments) =>
            departments != null && departments.Any(d => NormalDepartment(d) == "ecommerce");

        /// <summary>True when the typed text is this name: case and spaces around it do not matter, everything else does.</summary>
        public static bool NameMatches(string name, string typed)
        {
            string n = (name ?? "").Trim(), t = (typed ?? "").Trim();
            return n.Length > 0 && t.Length > 0 && string.Equals(n, t, StringComparison.OrdinalIgnoreCase);
        }

        public bool Ecommerce => IsEcommerce(Departments);
        public bool HasName => !string.IsNullOrWhiteSpace(Name);
        /// <summary>True when this person may be named as they are: in the E-Commerce team, or confirmed by their typed name.</summary>
        public bool Confirmed => HasName && (Ecommerce || NameMatches(Name, ConfirmedName));
        public string DepartmentsText => Departments.Count == 0 ? "no department" : string.Join(", ", Departments);
        /// <summary>"Shadin (Hardware, E-Commerce)" for the screen.</summary>
        public string Display => Name.Trim() + " (" + DepartmentsText + ")";

        /// <summary>The same employee: by employee ID when both have one, otherwise by name.</summary>
        public bool SameAs(FinalPerson other)
        {
            if (other == null) return false;
            if (EmployeeId.Trim().Length > 0 && other.EmployeeId.Trim().Length > 0) return string.Equals(EmployeeId.Trim(), other.EmployeeId.Trim(), StringComparison.OrdinalIgnoreCase);
            return string.Equals(Name.Trim(), other.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Why this person cannot be named for the step; null when they can. The same rule ITMS enforces.
        /// </summary>
        /// <param name="who">For the sentence: "the tester", "the person who ships the laptop", "the person who asks for Mark as Sold".</param>
        public static string Problem(FinalPerson p, string who)
        {
            if (p == null || !p.HasName) return "Choose " + who + " from the employee list first. The name is required.";
            if (!p.Confirmed)
                return p.Name.Trim() + " is not in the E-Commerce team. Final Testing belongs to the E-Commerce team, so " + p.Name.Trim() + " must type their own full name to confirm. Choose the name again and confirm it.";
            return null;
        }

        /// <summary>The employee of the Hub's list as a person, with the department names of that list.</summary>
        public static FinalPerson From(DirectoryEmployee employee, StaffDirectory directory, string confirmedName = null)
        {
            if (employee == null) return null;
            var p = new FinalPerson
            {
                EmployeeId = (employee.EmployeeId ?? "").Trim(), EmployeeRef = (employee.Ref ?? employee.EmployeeId ?? "").Trim(), Name = (employee.Name ?? "").Trim(),
                Departments = (employee.Departments ?? new List<string>()).Select(code => (directory?.Department(code)?.Name ?? code ?? "").Trim()).Where(n => n.Length > 0).ToList(),
            };
            p.ConfirmedName = p.Ecommerce ? "" : (confirmedName ?? "").Trim();
            return p;
        }

        /// <summary>The "person" object of the ITMS contract. Nothing else about the employee is sent.</summary>
        public Dictionary<string, object> ToRequest() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["employee_id"] = EmployeeId.Trim(), ["name"] = Name.Trim(), ["role"] = (Role ?? "").Trim(),
            ["departments"] = Departments.Select(d => (object)d).ToList(),
            ["ecommerce"] = Ecommerce,
            ["confirmed_name"] = Ecommerce ? "" : (ConfirmedName ?? "").Trim(),
        };

        /// <summary>As it is kept in a record on the USB.</summary>
        public Dictionary<string, object> ToMap()
        {
            var m = ToRequest();
            m["employee_ref"] = EmployeeRef ?? "";
            m["confirmed_name"] = (ConfirmedName ?? "").Trim();
            return m;
        }

        public static FinalPerson FromMap(Dictionary<string, object> m)
        {
            if (m == null || J.S(m, "name").Trim().Length == 0) return null;
            return new FinalPerson
            {
                EmployeeId = J.S(m, "employee_id"), EmployeeRef = J.S(m, "employee_ref"), Name = J.S(m, "name"), Role = J.S(m, "role"),
                Departments = J.A(m, "departments").OfType<string>().ToList(), ConfirmedName = J.S(m, "confirmed_name"),
            };
        }

        public override string ToString() => "FinalPerson(" + Name + ")";
    }

    /// <summary>What ITMS answered to "submit".</summary>
    public sealed class FinalSubmitAnswer
    {
        public bool AlreadyRecorded { get; set; }
        /// <summary>"final_qc", "ready_for_shipment" or "rework".</summary>
        public string Next { get; set; } = "";
        public FinalRound Round { get; set; }
        public ItmsLaptopRecord Laptop { get; set; }

        internal static FinalSubmitAnswer From(Dictionary<string, object> m) => new FinalSubmitAnswer
        {
            AlreadyRecorded = J.B(m, "already_recorded"), Next = J.S(m, "next"), Round = FinalRound.From(J.O(m, "round")), Laptop = ItmsLaptopRecord.From(J.O(m, "laptop")),
        };
    }

    /// <summary>What ITMS answered to "ship".</summary>
    public sealed class FinalShipAnswer
    {
        public bool AlreadyRecorded { get; set; }
        public ItmsShipment Shipment { get; set; }
        public ItmsLaptopRecord Laptop { get; set; }

        internal static FinalShipAnswer From(Dictionary<string, object> m) => new FinalShipAnswer
        {
            AlreadyRecorded = J.B(m, "already_recorded"), Shipment = ItmsShipment.From(J.O(m, "shipment")), Laptop = ItmsLaptopRecord.From(J.O(m, "laptop")),
        };
    }

    /// <summary>What ITMS answered to "sold-request".</summary>
    public sealed class FinalSoldAnswer
    {
        /// <summary>True when ITMS already had an open request for this laptop (this one, sent before, or someone else's).</summary>
        public bool AlreadyRequested { get; set; }
        public FinalSoldRequest Request { get; set; }
        public ItmsLaptopRecord Laptop { get; set; }

        internal static FinalSoldAnswer From(Dictionary<string, object> m) => new FinalSoldAnswer
        {
            AlreadyRequested = J.B(m, "already_requested"), Request = FinalSoldRequest.From(J.O(m, "request")), Laptop = ItmsLaptopRecord.From(J.O(m, "laptop")),
        };
    }
}
