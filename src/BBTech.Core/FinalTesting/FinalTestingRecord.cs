using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Integration;
using BBTech.Core.Records;
using BBTech.Core.Security;

namespace BBTech.Core.FinalTesting
{
    /// <summary>How far something that must reach ITMS is.</summary>
    public static class FinalSendState
    {
        /// <summary>Nothing was tried yet.</summary>
        public const string None = "";
        /// <summary>Tried, and ITMS did not answer clearly (no connection, a time-out, a server fault). ITMS may or may not have it. Sending the same again is safe.</summary>
        public const string Unconfirmed = "UNCONFIRMED";
        /// <summary>ITMS answered that it has it.</summary>
        public const string Confirmed = "CONFIRMED";
        /// <summary>ITMS answered that it did not accept it. Nothing was recorded there.</summary>
        public const string Refused = "REFUSED";
    }

    /// <summary>The four steps of the workflow, always shown at the top of the screen.</summary>
    public enum FinalStage { FinalTesting, Approval, ReadyForShipment, Shipped }

    /// <summary>The shipment event of a Final Testing record: made once, sent until ITMS confirms it.</summary>
    public sealed class FinalShipmentEvent
    {
        /// <summary>Made once, when the employee confirms Mark as Shipped. Never replaced: every retry sends this id.</summary>
        public string EventId { get; set; } = "";
        public string OperatorName { get; set; } = "";
        /// <summary>The employee ID of the person who ships (2.16). A record of 2.15 holds the ITMS person id of its sign-in here.</summary>
        public string OperatorPersonId { get; set; } = "";
        /// <summary>The employee named for the shipment (2.16); null in a record made by 2.15.</summary>
        public FinalPerson Operator { get; set; }
        /// <summary>When the employee confirmed Mark as Shipped (ISO, UTC).</summary>
        public string ShippedAt { get; set; } = "";
        public string Remarks { get; set; } = "";
        public string State { get; set; } = FinalSendState.None;
        public int Attempts { get; set; }
        public string LastCode { get; set; } = "";
        public string LastMessage { get; set; } = "";
        public string LastAttemptAt { get; set; } = "";
        // What ITMS confirmed.
        public string ItmsShipmentId { get; set; } = "";
        public string ItmsShippedAt { get; set; } = "";
        public string ItmsShippedByName { get; set; } = "";
        public bool SaleUpdated { get; set; }
        public string DeliveryStatus { get; set; } = "";
        public bool AlreadyRecorded { get; set; }
        public string ConfirmedAt { get; set; } = "";

        public bool Marked => EventId.Length > 0;
        public bool Confirmed => State == FinalSendState.Confirmed;
    }

    /// <summary>
    /// "Mark as Sold" asked for from the Laptop Tool, for a laptop ITMS does not let be tested at its stage. The event
    /// and its id are made once and sent until ITMS confirms. It never sells the laptop: ITMS staff see the request and
    /// press Mark as Sold there. The same fields also hold a request ITMS already had when the laptop was looked up
    /// (then there is no event id: this program did not make it).
    /// </summary>
    public sealed class FinalSoldRequestEvent
    {
        /// <summary>Made once, when the employee asks for Mark as Sold. Never replaced: every retry sends this id.</summary>
        public string EventId { get; set; } = "";
        public FinalPerson RequestedBy { get; set; }
        /// <summary>When the employee asked (ISO, UTC).</summary>
        public string RequestedAt { get; set; } = "";
        public string Note { get; set; } = "";
        public string State { get; set; } = FinalSendState.None;
        public int Attempts { get; set; }
        public string LastCode { get; set; } = "";
        public string LastMessage { get; set; } = "";
        public string LastAttemptAt { get; set; } = "";
        // What ITMS says about the request it has.
        public string ItmsRequestId { get; set; } = "";
        /// <summary>"open", "done" or "cancelled", as ITMS last said.</summary>
        public string ItmsStatus { get; set; } = "";
        public string ItmsRequestedByName { get; set; } = "";
        public string ItmsRequestedAt { get; set; } = "";
        public bool AlreadyRequested { get; set; }
        public string ConfirmedAt { get; set; } = "";

        /// <summary>This program made a request for this record.</summary>
        public bool Marked => EventId.Length > 0;
        public bool Confirmed => State == FinalSendState.Confirmed;
        /// <summary>A request made here that ITMS has not confirmed: the test waits for it.</summary>
        public bool Waiting => Marked && !Confirmed;
        /// <summary>ITMS has an open request for this laptop (made here or by someone else).</summary>
        public bool OpenInItms => ItmsStatus == "open";

        /// <summary>"Mark as Sold was requested by NAME on DATE" for the screen; empty when ITMS has named no request.</summary>
        public string Line
        {
            get
            {
                if (ItmsRequestId.Length == 0 && ItmsStatus.Length == 0) return "";
                string by = ItmsRequestedByName.Trim().Length > 0 ? ItmsRequestedByName.Trim() : RequestedBy?.Name.Trim() ?? "";
                string on = FinalTime.Local(ItmsRequestedAt.Length > 0 ? ItmsRequestedAt : RequestedAt);
                return "Mark as Sold was requested" + (by.Length > 0 ? " by " + by : "") + (on.Length > 0 ? " on " + on : "") +
                       (ItmsStatus == "done" ? ". ITMS has marked the laptop as Sold." : ItmsStatus == "cancelled" ? ". ITMS cancelled the request." : ".");
            }
        }

        public void Take(FinalSoldRequest itms)
        {
            if (itms == null) return;
            ItmsRequestId = itms.Id; ItmsStatus = itms.Status; ItmsRequestedByName = itms.RequestedByName; ItmsRequestedAt = itms.RequestedAt;
        }
    }

    /// <summary>
    /// One Final Testing of one existing ITMS laptop, as it is kept on the USB. It is written before anything is
    /// sent, so a crash or a failed sending loses nothing. It never holds an ITMS address or a key. (A record made
    /// by 2.15 holds the name and ITMS person id of a signed-in person and never held a code; it still opens.)
    /// </summary>
    public sealed class FinalTestingRecord
    {
        /// <summary>Made once for this record. ITMS uses it to recognise a repeated sending.</summary>
        public string RecordId { get; set; } = "";
        /// <summary>True when this program made the Final Testing; false when the record only ships a round that was tested elsewhere (in ITMS or on another USB).</summary>
        public bool MadeHere { get; set; } = true;
        /// <summary>For a round tested elsewhere: the Laptop Tool record ITMS names for it (empty when it was tested in ITMS).</summary>
        public string RoundRecordId { get; set; } = "";

        // The existing laptop.
        public string DeviceId { get; set; } = "";
        public string StockId { get; set; } = "";
        /// <summary>The hardware serial this program read from the computer (empty when it could not).</summary>
        public string HwSerial { get; set; } = "";
        /// <summary>The hardware serial ITMS had on record when the laptop was confirmed (empty when it had none).</summary>
        public string ItmsHwSerial { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Stage { get; set; } = "";
        public bool Sold { get; set; }
        /// <summary>How the identity was confirmed, for the record: "hw_serial" or "stock_id".</summary>
        public string ConfirmedBy { get; set; } = "";

        // The ITMS website this record belongs to (never moved to another one).
        public string Profile { get; set; } = "";
        public string Environment { get; set; } = "";
        public string ProfileName { get; set; } = "";

        // The checklist as ITMS gave it, and the answers.
        public string ChecklistVersion { get; set; } = "";
        public List<FinalChecklistItem> Checklist { get; set; } = new List<FinalChecklistItem>();
        public List<string> ReturnStages { get; set; } = new List<string>();
        public Dictionary<string, string> Answers { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Remarks { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>
        /// Checklist keys whose answer was filled in from a test run inside this Final Testing (value: "test"). An
        /// answer the tester chose by hand is not in it. Kept on the USB only; ITMS is not sent it.
        /// </summary>
        public Dictionary<string, string> AnswerSources { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public string Notes { get; set; } = "";
        public string Issues { get; set; } = "";
        public string Result { get; set; } = "";
        public string ReturnStage { get; set; } = "";
        /// <summary>This program's own test results for this Final Testing: the tests run inside it, and the newest earlier result of a test a checklist item uses. Sent as "results".</summary>
        public List<FinalEvidence> ToolResults { get; set; } = new List<FinalEvidence>();

        // Who and when.
        public string TesterName { get; set; } = "";
        /// <summary>The employee ID of the tester (2.16). A record of 2.15 holds the ITMS person id of its sign-in here.</summary>
        public string TesterPersonId { get; set; } = "";
        /// <summary>The employee named as the tester, from the employee list of the Inspection Hub (2.16); null in a record made by 2.15.</summary>
        public FinalPerson Tester { get; set; }
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
        /// <summary>When the tester finished the test (set at the first sending and kept).</summary>
        public string TestedAt { get; set; } = "";
        public string ToolVersion { get; set; } = "";
        public string Computer { get; set; } = "";
        public string Usb { get; set; } = "";

        // Sending the test ("submit").
        public string SubmitState { get; set; } = FinalSendState.None;
        public int SubmitAttempts { get; set; }
        public string SubmitLastCode { get; set; } = "";
        public string SubmitLastMessage { get; set; } = "";
        public string SubmitLastAttemptAt { get; set; } = "";

        // What ITMS confirmed about the round.
        public string CheckId { get; set; } = "";
        public int RoundNo { get; set; }
        public string RoundStatus { get; set; } = "";
        public string RoundStatusLabel { get; set; } = "";
        /// <summary>"final_qc", "ready_for_shipment" or "rework", as ITMS answered.</summary>
        public string Next { get; set; } = "";
        public bool AlreadyRecorded { get; set; }
        public string ConfirmedAt { get; set; } = "";

        // The last thing ITMS said about approval and shipping.
        public string WorkflowStatus { get; set; } = "";
        public string WorkflowLabel { get; set; } = "";
        public bool Approved { get; set; }
        public bool CanShip { get; set; }
        public string CannotShipReason { get; set; } = "";
        public string QcDecision { get; set; } = "";
        public string QcByName { get; set; } = "";
        public string QcNotes { get; set; } = "";
        /// <summary>When ITMS last answered about this laptop (ISO, UTC, this computer's clock).</summary>
        public string ItmsCheckedAt { get; set; } = "";

        public FinalShipmentEvent Shipment { get; set; } = new FinalShipmentEvent();
        public FinalSoldRequestEvent SoldRequest { get; set; } = new FinalSoldRequestEvent();

        public bool HasLaptopId => Guid.TryParse(DeviceId, out _);
        public bool SubmitConfirmed => SubmitState == FinalSendState.Confirmed;
        /// <summary>The answers can no longer be changed: ITMS has them, or may have them.</summary>
        public bool AnswersLocked => !MadeHere || SubmitState == FinalSendState.Confirmed || SubmitState == FinalSendState.Unconfirmed;
        /// <summary>ITMS has the test and it did not pass, or Final QC rejected or returned it: the laptop goes back for work and a new Final Testing.</summary>
        public bool Rework => (SubmitConfirmed || !MadeHere) && !Shipment.Confirmed &&
            (Next == "rework" || WorkflowStatus == "failed" || RoundStatus == "inspection_failed" || RoundStatus == "needs_correction" || RoundStatus == "rejected" || RoundStatus == "returned" || RoundStatus == "cancelled");
        public bool HasDestination => Profile.Length > 0 || Environment.Length > 0;
        /// <summary>True when this record belongs to the ITMS website the USB sends to now.</summary>
        public bool IsFor(ItmsAuthorization auth) => auth != null && (!HasDestination || (Profile == auth.Profile && string.Equals(Environment, auth.Environment, StringComparison.OrdinalIgnoreCase)));
        /// <summary>The record id ITMS is told with a shipment: this record's when it made the round, otherwise the one ITMS named (or none).</summary>
        public string ShipRecordId => MadeHere ? RecordId : RoundRecordId;
        /// <summary>Something still has to reach ITMS.</summary>
        public bool HasPending => (MadeHere && !SubmitConfirmed && FinalResult.IsValid(Result)) || (Shipment.Marked && !Shipment.Confirmed) || SoldRequest.Waiting;

        /// <summary>Where the laptop is in the workflow. "Shipped" only when ITMS confirmed the shipment.</summary>
        public FinalStage CurrentStage
        {
            get
            {
                if (Shipment.Confirmed) return FinalStage.Shipped;
                if (MadeHere && !SubmitConfirmed) return FinalStage.FinalTesting;
                if (Rework) return FinalStage.FinalTesting;
                if (CanShip || Next == "ready_for_shipment" || Approved) return FinalStage.ReadyForShipment;
                return FinalStage.Approval;
            }
        }

        // ------------------------------------------------------------------ file form

        public const string Schema = "bbtech.final-testing/1";

        private static object Map(IDictionary<string, string> m) => m.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? ""), StringComparer.Ordinal);

        public Dictionary<string, object> ToMap()
        {
            var s = Shipment ?? new FinalShipmentEvent();
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["schema"] = Schema,
                ["record_id"] = RecordId, ["made_here"] = MadeHere, ["round_record_id"] = RoundRecordId,
                ["device_id"] = DeviceId, ["stock_id"] = StockId, ["hw_serial"] = HwSerial, ["itms_hw_serial"] = ItmsHwSerial,
                ["device_name"] = DeviceName, ["stage"] = Stage, ["sold"] = Sold, ["confirmed_by"] = ConfirmedBy,
                ["profile"] = Profile, ["environment"] = Environment, ["profile_name"] = ProfileName,
                ["checklist_version"] = ChecklistVersion,
                ["checklist"] = Checklist.Select(i => (object)new Dictionary<string, object>(StringComparer.Ordinal) { ["key"] = i.Key, ["label"] = i.Label, ["group"] = i.Group, ["allow_na"] = i.AllowNa }).ToList(),
                ["return_stages"] = ReturnStages.Select(x => (object)x).ToList(),
                ["answers"] = Map(Answers), ["remarks"] = Map(Remarks), ["answer_sources"] = Map(AnswerSources), ["notes"] = Notes, ["issues"] = Issues, ["result"] = Result, ["return_stage"] = ReturnStage,
                ["tool_results"] = ToolResults.Select(e => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                    { ["id"] = e.TestId, ["label"] = e.Label, ["status"] = e.Status, ["detail"] = e.Detail, ["at"] = e.At == null ? "" : FinalTime.Iso(e.At.Value), ["by"] = e.By }).ToList(),
                ["tester_name"] = TesterName, ["tester_person_id"] = TesterPersonId, ["tester"] = Tester?.ToMap(),
                ["created_at"] = CreatedAt, ["updated_at"] = UpdatedAt, ["tested_at"] = TestedAt,
                ["tool_version"] = ToolVersion, ["computer"] = Computer, ["usb"] = Usb,
                ["submit"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["state"] = SubmitState, ["attempts"] = (long)SubmitAttempts, ["last_code"] = SubmitLastCode, ["last_message"] = SubmitLastMessage, ["last_attempt_at"] = SubmitLastAttemptAt,
                },
                ["itms"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["check_id"] = CheckId, ["round_no"] = (long)RoundNo, ["round_status"] = RoundStatus, ["round_status_label"] = RoundStatusLabel, ["next"] = Next,
                    ["already_recorded"] = AlreadyRecorded, ["confirmed_at"] = ConfirmedAt,
                    ["workflow_status"] = WorkflowStatus, ["workflow_label"] = WorkflowLabel, ["approved"] = Approved, ["can_ship"] = CanShip, ["cannot_ship_reason"] = CannotShipReason,
                    ["qc_decision"] = QcDecision, ["qc_by_name"] = QcByName, ["qc_notes"] = QcNotes, ["checked_at"] = ItmsCheckedAt,
                },
                ["shipment"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["event_id"] = s.EventId, ["operator_name"] = s.OperatorName, ["operator_person_id"] = s.OperatorPersonId, ["operator"] = s.Operator?.ToMap(), ["shipped_at"] = s.ShippedAt, ["remarks"] = s.Remarks,
                    ["state"] = s.State, ["attempts"] = (long)s.Attempts, ["last_code"] = s.LastCode, ["last_message"] = s.LastMessage, ["last_attempt_at"] = s.LastAttemptAt,
                    ["itms_shipment_id"] = s.ItmsShipmentId, ["itms_shipped_at"] = s.ItmsShippedAt, ["itms_shipped_by_name"] = s.ItmsShippedByName,
                    ["sale_updated"] = s.SaleUpdated, ["delivery_status"] = s.DeliveryStatus, ["already_recorded"] = s.AlreadyRecorded, ["confirmed_at"] = s.ConfirmedAt,
                },
                ["sold_request"] = SoldMap(SoldRequest ?? new FinalSoldRequestEvent()),
            };
        }

        private static Dictionary<string, object> SoldMap(FinalSoldRequestEvent q) => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["event_id"] = q.EventId, ["requested_by"] = q.RequestedBy?.ToMap(), ["requested_at"] = q.RequestedAt, ["note"] = q.Note,
            ["state"] = q.State, ["attempts"] = (long)q.Attempts, ["last_code"] = q.LastCode, ["last_message"] = q.LastMessage, ["last_attempt_at"] = q.LastAttemptAt,
            ["itms_request_id"] = q.ItmsRequestId, ["itms_status"] = q.ItmsStatus, ["itms_requested_by_name"] = q.ItmsRequestedByName, ["itms_requested_at"] = q.ItmsRequestedAt,
            ["already_requested"] = q.AlreadyRequested, ["confirmed_at"] = q.ConfirmedAt,
        };

        public static FinalTestingRecord FromMap(Dictionary<string, object> m)
        {
            if (m == null || !Guid.TryParse(J.S(m, "record_id"), out _)) return null;
            var submit = J.O(m, "submit"); var itms = J.O(m, "itms"); var ship = J.O(m, "shipment"); var sold = J.O(m, "sold_request");
            var r = new FinalTestingRecord
            {
                RecordId = J.S(m, "record_id"), MadeHere = !m.ContainsKey("made_here") || J.B(m, "made_here"), RoundRecordId = J.S(m, "round_record_id"),
                DeviceId = J.S(m, "device_id"), StockId = J.S(m, "stock_id"), HwSerial = J.S(m, "hw_serial"), ItmsHwSerial = J.S(m, "itms_hw_serial"),
                DeviceName = J.S(m, "device_name"), Stage = J.S(m, "stage"), Sold = J.B(m, "sold"), ConfirmedBy = J.S(m, "confirmed_by"),
                Profile = J.S(m, "profile"), Environment = J.S(m, "environment"), ProfileName = J.S(m, "profile_name"),
                ChecklistVersion = J.S(m, "checklist_version"),
                Checklist = J.Objects(m, "checklist").Select(FinalChecklistItem.From).Where(x => x != null).ToList(),
                ReturnStages = J.A(m, "return_stages").OfType<string>().ToList(),
                Answers = J.Texts(m, "answers"), Remarks = J.Texts(m, "remarks"), AnswerSources = J.Texts(m, "answer_sources"), Notes = J.S(m, "notes"), Issues = J.S(m, "issues"), Result = J.S(m, "result"), ReturnStage = J.S(m, "return_stage"),
                ToolResults = J.Objects(m, "tool_results").Select(e => new FinalEvidence
                    { TestId = J.S(e, "id"), Label = J.S(e, "label"), Status = J.S(e, "status"), Detail = J.S(e, "detail"), At = FinalTime.Parse(J.S(e, "at")), By = J.S(e, "by") }).ToList(),
                TesterName = J.S(m, "tester_name"), TesterPersonId = J.S(m, "tester_person_id"), Tester = FinalPerson.FromMap(J.O(m, "tester")),
                CreatedAt = J.S(m, "created_at"), UpdatedAt = J.S(m, "updated_at"), TestedAt = J.S(m, "tested_at"),
                ToolVersion = J.S(m, "tool_version"), Computer = J.S(m, "computer"), Usb = J.S(m, "usb"),
                SubmitState = J.S(submit, "state"), SubmitAttempts = J.I(submit, "attempts"), SubmitLastCode = J.S(submit, "last_code"),
                SubmitLastMessage = J.S(submit, "last_message"), SubmitLastAttemptAt = J.S(submit, "last_attempt_at"),
                CheckId = J.S(itms, "check_id"), RoundNo = J.I(itms, "round_no"), RoundStatus = J.S(itms, "round_status"), RoundStatusLabel = J.S(itms, "round_status_label"),
                Next = J.S(itms, "next"), AlreadyRecorded = J.B(itms, "already_recorded"), ConfirmedAt = J.S(itms, "confirmed_at"),
                WorkflowStatus = J.S(itms, "workflow_status"), WorkflowLabel = J.S(itms, "workflow_label"), Approved = J.B(itms, "approved"),
                CanShip = J.B(itms, "can_ship"), CannotShipReason = J.S(itms, "cannot_ship_reason"),
                QcDecision = J.S(itms, "qc_decision"), QcByName = J.S(itms, "qc_by_name"), QcNotes = J.S(itms, "qc_notes"), ItmsCheckedAt = J.S(itms, "checked_at"),
                Shipment = new FinalShipmentEvent
                {
                    EventId = J.S(ship, "event_id"), OperatorName = J.S(ship, "operator_name"), OperatorPersonId = J.S(ship, "operator_person_id"), Operator = FinalPerson.FromMap(J.O(ship, "operator")), ShippedAt = J.S(ship, "shipped_at"),
                    Remarks = J.S(ship, "remarks"), State = J.S(ship, "state"), Attempts = J.I(ship, "attempts"), LastCode = J.S(ship, "last_code"), LastMessage = J.S(ship, "last_message"),
                    LastAttemptAt = J.S(ship, "last_attempt_at"), ItmsShipmentId = J.S(ship, "itms_shipment_id"), ItmsShippedAt = J.S(ship, "itms_shipped_at"),
                    ItmsShippedByName = J.S(ship, "itms_shipped_by_name"), SaleUpdated = J.B(ship, "sale_updated"), DeliveryStatus = J.S(ship, "delivery_status"),
                    AlreadyRecorded = J.B(ship, "already_recorded"), ConfirmedAt = J.S(ship, "confirmed_at"),
                },
                // Not in a record made by 2.15: every field then reads as empty, which is "no request".
                SoldRequest = new FinalSoldRequestEvent
                {
                    EventId = J.S(sold, "event_id"), RequestedBy = FinalPerson.FromMap(J.O(sold, "requested_by")), RequestedAt = J.S(sold, "requested_at"), Note = J.S(sold, "note"),
                    State = J.S(sold, "state"), Attempts = J.I(sold, "attempts"), LastCode = J.S(sold, "last_code"), LastMessage = J.S(sold, "last_message"), LastAttemptAt = J.S(sold, "last_attempt_at"),
                    ItmsRequestId = J.S(sold, "itms_request_id"), ItmsStatus = J.S(sold, "itms_status"), ItmsRequestedByName = J.S(sold, "itms_requested_by_name"),
                    ItmsRequestedAt = J.S(sold, "itms_requested_at"), AlreadyRequested = J.B(sold, "already_requested"), ConfirmedAt = J.S(sold, "confirmed_at"),
                },
            };
            return r;
        }
    }

    /// <summary>
    /// Final Testing records on the USB, one small file per record, beside the tool's other records. Every write
    /// replaces the file in one step (the earlier version stays as ".bak"), so an interrupted write never leaves half a
    /// record. Nothing in this folder is sent to the Inspection Hub.
    /// </summary>
    public sealed class FinalTestingStore
    {
        public const string Folder = "final-testing";
        private readonly string _dir;
        private readonly Func<DateTime> _clock;
        private readonly object _lock = new object();

        public FinalTestingStore(string dataRoot, Func<DateTime> clock = null)
        {
            _dir = Path.Combine(dataRoot ?? "", Folder);
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public string Dir => _dir;
        private string PathOf(string recordId) => Path.Combine(_dir, Guid.Parse(recordId).ToString("D") + ".json");

        /// <summary>Writes the record. Its id must be a UUID: it is made once and never changes.</summary>
        public void Save(FinalTestingRecord record)
        {
            if (record == null || !Guid.TryParse(record.RecordId, out Guid id)) throw new ArgumentException("A Final Testing record needs a record id (UUID).");
            record.RecordId = id.ToString("D");
            if (record.CreatedAt.Length == 0) record.CreatedAt = FinalTime.Iso(_clock());
            record.UpdatedAt = FinalTime.Iso(_clock());
            byte[] bytes = CanonicalJson.WriteBytes(record.ToMap());
            lock (_lock)
            {
                Directory.CreateDirectory(_dir);
                SafeFile.WriteAllBytesAtomic(PathOf(record.RecordId), bytes);
            }
        }

        private static FinalTestingRecord Read(string path)
        {
            try { return FinalTestingRecord.FromMap(LenientJson.ParseObject(File.ReadAllText(path, Encoding.UTF8))); }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { return null; }
        }

        public FinalTestingRecord Find(string recordId)
        {
            if (!Guid.TryParse(recordId, out _)) return null;
            lock (_lock) { string p = PathOf(recordId); return File.Exists(p) ? Read(p) : null; }
        }

        /// <summary>Every readable record, newest first. A damaged file is renamed to ".damaged" and left for an administrator.</summary>
        public List<FinalTestingRecord> All()
        {
            var list = new List<FinalTestingRecord>();
            lock (_lock)
            {
                if (!Directory.Exists(_dir)) return list;
                foreach (string f in Directory.GetFiles(_dir, "*.json"))
                {
                    var r = Read(f);
                    if (r != null) { list.Add(r); continue; }
                    try { string bad = f + ".damaged"; if (File.Exists(bad)) File.Delete(bad); File.Move(f, bad); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            return list.OrderByDescending(r => r.CreatedAt, StringComparer.Ordinal).ToList();
        }

        /// <summary>The Final Testing rounds done with this tool for one ITMS laptop, newest first.</summary>
        public List<FinalTestingRecord> ForLaptop(string deviceId) =>
            string.IsNullOrWhiteSpace(deviceId) ? new List<FinalTestingRecord>() : All().Where(r => string.Equals(r.DeviceId, deviceId.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        /// <summary>Records with something that has not reached ITMS yet, newest first.</summary>
        public List<FinalTestingRecord> Pending() => All().Where(r => r.HasPending).ToList();
    }
}
