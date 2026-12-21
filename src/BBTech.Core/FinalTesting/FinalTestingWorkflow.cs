using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Integration;
using BBTech.Core.Storage;

namespace BBTech.Core.FinalTesting
{
    /// <summary>
    /// The steps of "Final Testing before delivery" for one record: save first, then send, and never show more than
    /// ITMS confirmed. It guards what the screen also guards: one record id and one shipment event id for good, no
    /// second sending while one is on its way, and no shipment unless ITMS said the laptop can be shipped.
    /// </summary>
    public sealed class FinalTestingWorkflow
    {
        private readonly FinalTestingStore _store;
        private readonly Func<DateTime> _clock;
        private int _sending;

        public FinalTestingWorkflow(FinalTestingStore store, Func<DateTime> clock = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public FinalTestingStore Store => _store;
        /// <summary>True while a request to ITMS is on its way.</summary>
        public bool Sending => Volatile.Read(ref _sending) == 1;
        private string Now => FinalTime.Iso(_clock());

        // ------------------------------------------------------------------ starting

        /// <summary>
        /// A new Final Testing record for a laptop whose identity was accepted. The record id is made here, once.
        /// Throws when the identity was not accepted or ITMS does not allow testing: a record is never made for a
        /// laptop that is not tied to an ITMS laptop ID.
        /// </summary>
        public FinalTestingRecord Start(FinalLookup lookup, FinalIdentityDecision identity, string detectedHwSerial, ItmsAuthorization destination,
            string toolVersion, string computer, string usb, IEnumerable<TestResultRecord> toolHistory = null)
        {
            if (lookup == null) throw new ArgumentNullException(nameof(lookup));
            var laptop = RequireAccepted(identity);
            if (!laptop.CanTest) throw new InvalidOperationException(laptop.CannotTestReason.Length > 0 ? laptop.CannotTestReason : "ITMS does not allow Final Testing for this laptop now.");
            if (lookup.Checklist.Count == 0) throw new InvalidOperationException("ITMS sent no checklist, so Final Testing cannot start.");
            var r = NewRecord(laptop, identity, detectedHwSerial, destination, toolVersion, computer, usb);
            r.MadeHere = true;
            r.ChecklistVersion = lookup.ChecklistVersion;
            r.Checklist = lookup.Checklist.ToList();
            r.ReturnStages = lookup.ReturnStages.ToList();
            r.ToolResults = FinalChecklistMap.Evidence(r.Checklist, toolHistory);
            _store.Save(r);
            return r;
        }

        /// <summary>
        /// A record that only ships a round that was tested elsewhere (in ITMS, or with another USB) and that ITMS
        /// says can be shipped. It has no answers of its own and sends no "submit".
        /// </summary>
        public FinalTestingRecord StartShipmentOnly(FinalIdentityDecision identity, string detectedHwSerial, ItmsAuthorization destination, string toolVersion, string computer, string usb)
        {
            var laptop = RequireAccepted(identity);
            if (laptop.Round == null || laptop.Round.CheckId.Length == 0) throw new InvalidOperationException("ITMS has no Final Testing round for this laptop.");
            if (!laptop.CanShip) throw new InvalidOperationException(laptop.CannotShipReason.Length > 0 ? laptop.CannotShipReason : "ITMS does not allow this laptop to be shipped now.");
            var r = NewRecord(laptop, identity, detectedHwSerial, destination, toolVersion, computer, usb);
            r.MadeHere = false;
            r.RoundRecordId = laptop.Round.RecordId;
            r.TesterName = laptop.Round.InspectedByName;
            r.Result = laptop.Round.InspectionResult;
            ApplyLaptop(r, laptop);
            _store.Save(r);
            return r;
        }

        private static ItmsLaptopRecord RequireAccepted(FinalIdentityDecision identity)
        {
            if (identity == null || !identity.Accepted || identity.Laptop == null) throw new InvalidOperationException(identity?.Message ?? "The laptop was not confirmed.");
            if (!identity.Laptop.HasLaptopId) throw new InvalidOperationException("This ITMS record has no ITMS laptop ID, so it cannot be updated.");
            return identity.Laptop;
        }

        private FinalTestingRecord NewRecord(ItmsLaptopRecord laptop, FinalIdentityDecision identity, string detectedHwSerial, ItmsAuthorization destination, string toolVersion, string computer, string usb)
        {
            var r = new FinalTestingRecord
            {
                RecordId = Guid.NewGuid().ToString("D"),
                DeviceId = Guid.Parse(laptop.DeviceId).ToString("D"), StockId = laptop.StockId, HwSerial = FinalIdentity.UsableSerial(detectedHwSerial), ItmsHwSerial = laptop.HwSerial,
                DeviceName = laptop.DisplayName, Stage = laptop.Stage, Sold = laptop.Sold,
                ConfirmedBy = identity.StockIdRequired ? "stock_id" : "hw_serial",
                CreatedAt = Now, ToolVersion = toolVersion ?? "", Computer = computer ?? "", Usb = usb ?? "",
            };
            if (destination != null && destination.Allowed) { r.Profile = destination.Profile; r.Environment = destination.Environment; r.ProfileName = destination.ProfileName; }
            return r;
        }

        // ------------------------------------------------------------------ answering (local only)

        /// <summary>Saves the tester's work on the USB. Refused once ITMS has, or may have, the test: it is no longer changed then.</summary>
        public void SaveDraft(FinalTestingRecord r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            var stored = _store.Find(r.RecordId);
            if (stored != null && stored.AnswersLocked) throw new InvalidOperationException("This Final Testing was already sent to ITMS and can no longer be changed.");
            _store.Save(r);
        }

        /// <summary>Why this record cannot be sent as it is; empty when it can. The same rules ITMS enforces.</summary>
        public static List<string> SubmitProblems(FinalTestingRecord r)
        {
            if (r == null) return new List<string> { "There is no Final Testing record." };
            if (!r.HasLaptopId) return new List<string> { "This record is not tied to an ITMS laptop ID, so nothing can be updated." };
            if (!r.MadeHere) return new List<string>();
            return FinalChecklist.Problems(r.Result, r.Checklist, r.Answers, r.Notes, r.Issues, r.ReturnStage, r.ReturnStages, r.Sold);
        }

        /// <summary>
        /// Before a Final Testing is sent for the first time, ITMS is asked for the laptop again ("lookup" by ITMS
        /// laptop ID): the checklist that is sent must be the one ITMS has now, not a copy kept on the USB, and the
        /// laptop must still be the same one. Returns why the test cannot be sent, or null when it can go on.
        /// A sending that ITMS may already have is not touched here: it is repeated exactly as it was.
        /// </summary>
        public string RefreshBeforeSubmit(FinalTestingRecord r, FinalLookup fresh)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (!r.MadeHere || r.AnswersLocked) return null;
            var laptop = fresh?.Matches.FirstOrDefault(m => string.Equals(m.DeviceId, r.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (laptop == null) return FinalCode.Sentence(FinalCode.LaptopNotFound, null, null);
            string onRecord = FinalIdentity.Compact(laptop.HwSerial), detected = FinalIdentity.Compact(r.HwSerial);
            if (onRecord.Length > 0 && detected.Length > 0 && onRecord != detected)
                return "ITMS now has hardware serial " + laptop.HwSerial + " on record for this laptop, and this Final Testing was done on " + r.HwSerial + ". Nothing was sent. Find the laptop in ITMS again.";
            if (!laptop.CanTest) return laptop.CannotTestReason.Length > 0 ? laptop.CannotTestReason : "ITMS does not allow Final Testing for this laptop now.";
            if (fresh.Checklist.Count == 0) return "ITMS sent no checklist. Nothing was sent.";
            r.Checklist = fresh.Checklist.ToList();
            r.ChecklistVersion = fresh.ChecklistVersion;
            r.ReturnStages = fresh.ReturnStages.ToList();
            r.Sold = laptop.Sold; r.Stage = laptop.Stage; r.ItmsHwSerial = laptop.HwSerial;
            _store.Save(r);
            return null;
        }

        // ------------------------------------------------------------------ submit

        /// <summary>
        /// Sends the Final Testing to ITMS as an update of the existing laptop. Saved first; confirmed only when ITMS
        /// answers. A repeated call sends the same record id, so ITMS never records the test twice.
        /// </summary>
        public async Task<FinalReply<FinalSubmitAnswer>> SubmitAsync(FinalTestingClient client, FinalTestingRecord r, PersonCredential tester)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (!r.MadeHere) return Local<FinalSubmitAnswer>("This round was tested elsewhere. There is no test to send from this record.");
            if (r.SubmitConfirmed) return Local<FinalSubmitAnswer>("ITMS already confirmed this Final Testing.");
            if (tester == null || tester.Person == null || tester.Person.Id.Length == 0) return Local<FinalSubmitAnswer>("The tester must sign in with their ITMS login and personal code first.");
            if (!tester.Person.CanTest) return Local<FinalSubmitAnswer>(tester.Person.Name + " is not allowed to do Final Testing in ITMS.");
            // A sending that may have reached ITMS is repeated by the same tester only: the record must stay the same.
            if (r.SubmitState == FinalSendState.Unconfirmed && r.TesterPersonId.Length > 0 && r.TesterPersonId != tester.Person.Id)
                return Local<FinalSubmitAnswer>("This Final Testing was sent by " + r.TesterName + " and ITMS has not confirmed it yet. " + r.TesterName + " must sign in to send it again.");
            // ITMS may already have this test: exactly what was sent before is sent again, whatever the screen holds now.
            var stored = r.SubmitState == FinalSendState.Unconfirmed ? _store.Find(r.RecordId) : null;
            if (stored != null && stored.SubmitState == FinalSendState.Unconfirmed)
            {
                r.Answers = stored.Answers; r.Remarks = stored.Remarks; r.Notes = stored.Notes; r.Issues = stored.Issues;
                r.Result = stored.Result; r.ReturnStage = stored.ReturnStage; r.TestedAt = stored.TestedAt; r.ToolResults = stored.ToolResults;
            }
            var problems = SubmitProblems(r);
            if (problems.Count > 0) return Local<FinalSubmitAnswer>(string.Join(" ", problems));

            if (Interlocked.Exchange(ref _sending, 1) == 1) return FinalReply<FinalSubmitAnswer>.Fail(FinalCode.Busy, "This is already being sent to ITMS. Wait for the answer.");
            try
            {
                // Saved before anything leaves the computer.
                r.TesterName = tester.Person.Name; r.TesterPersonId = tester.Person.Id;
                if (r.TestedAt.Length == 0) r.TestedAt = Now;
                r.SubmitAttempts++; r.SubmitLastAttemptAt = Now;
                r.SubmitState = FinalSendState.Unconfirmed; r.SubmitLastCode = ""; r.SubmitLastMessage = "Sent. ITMS has not answered yet.";
                _store.Save(r);

                var reply = await client.SubmitAsync(r, tester).ConfigureAwait(false);
                if (reply.Ok)
                {
                    var a = reply.Value;
                    r.SubmitState = FinalSendState.Confirmed; r.SubmitLastCode = ""; r.SubmitLastMessage = "";
                    r.CheckId = a.Round.CheckId; r.RoundNo = a.Round.RoundNo; r.RoundStatus = a.Round.Status; r.RoundStatusLabel = a.Round.StatusLabel;
                    r.Next = a.Next; r.AlreadyRecorded = a.AlreadyRecorded; r.ConfirmedAt = Now;
                    ApplyRound(r, a.Round);
                    if (a.Laptop != null) ApplyLaptop(r, a.Laptop);
                    r.ItmsCheckedAt = Now;
                }
                else
                {
                    r.SubmitState = reply.Unconfirmed ? FinalSendState.Unconfirmed : FinalSendState.Refused;
                    r.SubmitLastCode = reply.Code; r.SubmitLastMessage = reply.Message;
                }
                _store.Save(r);
                return reply;
            }
            finally { Interlocked.Exchange(ref _sending, 0); }
        }

        // ------------------------------------------------------------------ approval

        /// <summary>"Check approval": asks ITMS for the laptop by its ITMS laptop ID and keeps what it answered, with the time.</summary>
        public async Task<FinalReply<FinalLookup>> CheckApprovalAsync(FinalTestingClient client, FinalTestingRecord r)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (!r.HasLaptopId) return Local<FinalLookup>("This record is not tied to an ITMS laptop ID.");
            var reply = await client.LookupAsync(r.DeviceId, null, null).ConfigureAwait(false);
            if (!reply.Ok) return reply;
            var laptop = reply.Value.Matches.FirstOrDefault(m => string.Equals(m.DeviceId, r.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (laptop == null) return FinalReply<FinalLookup>.Fail(FinalCode.LaptopNotFound, FinalCode.Sentence(FinalCode.LaptopNotFound, reply.HttpStatus, null), reply.HttpStatus);
            ApplyLaptop(r, laptop);
            r.ItmsCheckedAt = Now;
            _store.Save(r);
            return reply;
        }

        /// <summary>Takes over what ITMS says about the laptop now. Only ITMS's own statements are stored.</summary>
        public static void ApplyLaptop(FinalTestingRecord r, ItmsLaptopRecord laptop)
        {
            r.Stage = laptop.Stage; r.Sold = r.AnswersLocked ? r.Sold : laptop.Sold;
            r.WorkflowStatus = laptop.WorkflowStatus; r.WorkflowLabel = laptop.WorkflowLabel; r.Approved = laptop.Approved;
            r.CanShip = laptop.CanShip; r.CannotShipReason = laptop.CannotShipReason;
            // The round of this record, when ITMS still lists it; for a record that ships a round tested elsewhere, the latest round.
            var round = r.CheckId.Length > 0 ? laptop.Rounds.Concat(new[] { laptop.Round }).FirstOrDefault(x => x != null && x.CheckId == r.CheckId) : (r.MadeHere ? null : laptop.Round);
            if (round != null)
            {
                if (r.CheckId.Length == 0) { r.CheckId = round.CheckId; r.RoundNo = round.RoundNo; }
                r.RoundStatus = round.Status; r.RoundStatusLabel = round.StatusLabel;
                ApplyRound(r, round);
            }
            // A newer round than this record's is the one ITMS ships: this record's round is then closed.
            if (laptop.Round != null && r.CheckId.Length > 0 && laptop.Round.CheckId != r.CheckId) { r.CanShip = false; if (r.CannotShipReason.Length == 0) r.CannotShipReason = "ITMS has a newer Final Testing round for this laptop. Find the laptop in ITMS again."; }
            // ITMS already has a shipment for this round (for example the answer to an earlier sending was lost).
            if (laptop.Shipment != null && laptop.Shipment.ShipmentId.Length > 0 && r.CheckId.Length > 0 && laptop.Shipment.CheckId == r.CheckId)
                Confirm(r, laptop.Shipment, alreadyRecorded: true, at: FinalTime.Iso(DateTime.UtcNow));
        }

        private static void ApplyRound(FinalTestingRecord r, FinalRound round)
        {
            r.QcDecision = round.QcDecision; r.QcByName = round.QcByName; r.QcNotes = round.QcNotes;
        }

        private static void Confirm(FinalTestingRecord r, ItmsShipment s, bool alreadyRecorded, string at)
        {
            var e = r.Shipment;
            e.State = FinalSendState.Confirmed; e.LastCode = ""; e.LastMessage = "";
            e.ItmsShipmentId = s.ShipmentId; e.ItmsShippedAt = s.ShippedAt; e.ItmsShippedByName = s.ShippedByName;
            e.SaleUpdated = s.SaleUpdated; if (s.DeliveryStatus.Length > 0) e.DeliveryStatus = s.DeliveryStatus;
            e.AlreadyRecorded = alreadyRecorded;
            if (e.ConfirmedAt.Length == 0) e.ConfirmedAt = at;
        }

        // ------------------------------------------------------------------ shipment

        /// <summary>Why "Mark as Shipped" is not possible now; null when it is. The screen shows this sentence.</summary>
        public static string ShipBlocker(FinalTestingRecord r, ItmsPerson op)
        {
            if (r == null) return "There is no Final Testing record.";
            if (!r.HasLaptopId) return "This record is not tied to an ITMS laptop ID, so no shipment can be recorded.";
            if (r.Shipment.Confirmed) return "ITMS already confirmed the shipment of this laptop.";
            if (r.MadeHere && !r.SubmitConfirmed) return "ITMS has not confirmed the Final Testing yet. Use Update Existing Laptop first.";
            if (r.CheckId.Length == 0) return "ITMS has not named a Final Testing round for this laptop.";
            if (!r.CanShip) return r.CannotShipReason.Length > 0 ? r.CannotShipReason : "ITMS does not allow this laptop to be shipped yet.";
            if (op == null || op.Id.Length == 0) return "The person who ships the laptop must sign in with their ITMS login and personal code.";
            if (!op.CanShip) return op.Name + " is not allowed to record shipments in ITMS.";
            // A sending that may have reached ITMS is repeated by the same person only: the event must stay the same.
            if (r.Shipment.Marked && r.Shipment.State == FinalSendState.Unconfirmed && r.Shipment.OperatorPersonId.Length > 0 && r.Shipment.OperatorPersonId != op.Id)
                return "This shipment was marked by " + r.Shipment.OperatorName + " and ITMS has not confirmed it yet. " + r.Shipment.OperatorName + " must sign in to send it again.";
            return null;
        }

        /// <summary>
        /// The employee confirmed "Mark as Shipped". The shipment event and its id are made once and saved; a second
        /// call, a second click or a retry returns the same event and never makes another. Nothing is sent here.
        /// </summary>
        /// <returns>The event; null when shipping is not possible (see <see cref="ShipBlocker"/>).</returns>
        public FinalShipmentEvent MarkShipped(FinalTestingRecord r, ItmsPerson op, string remarks)
        {
            if (ShipBlocker(r, op) != null) return null;
            lock (r)
            {
                if (r.Shipment.Marked) return r.Shipment;   // made once: the same event, the same id
                r.Shipment = new FinalShipmentEvent
                {
                    EventId = Guid.NewGuid().ToString("D"), OperatorName = op.Name, OperatorPersonId = op.Id, ShippedAt = Now,
                    Remarks = (remarks ?? "").Trim(), State = FinalSendState.None,
                };
                _store.Save(r);
                return r.Shipment;
            }
        }

        /// <summary>
        /// Sends the marked shipment to ITMS. "Shipped" is recorded only when ITMS answers that it has the shipment.
        /// A failed or unanswered sending keeps the event waiting with the same ids, so trying again is safe.
        /// </summary>
        public async Task<FinalReply<FinalShipAnswer>> ShipAsync(FinalTestingClient client, FinalTestingRecord r, PersonCredential op)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (!r.Shipment.Marked) return Local<FinalShipAnswer>("Nothing is marked as shipped for this laptop.");
            string blocker = ShipBlocker(r, op?.Person);
            if (blocker != null) return Local<FinalShipAnswer>(blocker);

            if (Interlocked.Exchange(ref _sending, 1) == 1) return FinalReply<FinalShipAnswer>.Fail(FinalCode.Busy, "This is already being sent to ITMS. Wait for the answer.");
            try
            {
                var e = r.Shipment;
                // ITMS has recorded nothing for this event yet, so the person who sends it now is the one named (the event id stays).
                if (e.State != FinalSendState.Unconfirmed) { e.OperatorName = op.Person.Name; e.OperatorPersonId = op.Person.Id; }
                e.Attempts++; e.LastAttemptAt = Now; e.State = FinalSendState.Unconfirmed; e.LastCode = ""; e.LastMessage = "Sent. ITMS has not answered yet.";
                _store.Save(r);

                var reply = await client.ShipAsync(r, op).ConfigureAwait(false);
                if (reply.Ok)
                {
                    Confirm(r, reply.Value.Shipment, reply.Value.AlreadyRecorded, Now);
                    if (reply.Value.Laptop != null) { r.Stage = reply.Value.Laptop.Stage; r.WorkflowStatus = reply.Value.Laptop.WorkflowStatus; r.WorkflowLabel = reply.Value.Laptop.WorkflowLabel; }
                    r.ItmsCheckedAt = Now;
                }
                else
                {
                    // Not confirmed. A clear refusal says why; anything else may have reached ITMS and is sent again with the same ids.
                    e.State = reply.Unconfirmed ? FinalSendState.Unconfirmed : FinalSendState.Refused;
                    e.LastCode = reply.Code; e.LastMessage = reply.Message;
                    if (reply.Code == FinalCode.NotApproved || reply.Code == FinalCode.FinalTestNotPassed || reply.Code == FinalCode.AlreadyDelivered || reply.Code == FinalCode.StageNotAllowed)
                    { r.CanShip = false; r.CannotShipReason = reply.Message; }
                }
                _store.Save(r);
                return reply;
            }
            finally { Interlocked.Exchange(ref _sending, 0); }
        }

        // ------------------------------------------------------------------ "Update Existing Laptop"

        /// <summary>What "Update Existing Laptop" would send now, in order: "submit", then "ship". Empty when nothing is waiting.</summary>
        public static List<string> PendingOperations(FinalTestingRecord r)
        {
            var ops = new List<string>();
            if (r == null) return ops;
            if (r.MadeHere && !r.SubmitConfirmed && FinalResult.IsValid(r.Result)) ops.Add("submit");
            if (r.Shipment.Marked && !r.Shipment.Confirmed) ops.Add("ship");
            return ops;
        }

        public sealed class UpdateOutcome
        {
            public FinalReply<FinalSubmitAnswer> Submit { get; set; }
            public FinalReply<FinalShipAnswer> Ship { get; set; }
            /// <summary>True when everything that was waiting is now confirmed by ITMS.</summary>
            public bool AllConfirmed { get; set; }
            /// <summary>The sentence of the first thing that was not confirmed; empty when all was.</summary>
            public string Message { get; set; } = "";
        }

        /// <summary>
        /// Sends what is waiting for this existing laptop: the test first, and the shipment only after ITMS confirmed
        /// the test. It never sends a new inspection request, and it stops at the first thing ITMS does not confirm.
        /// </summary>
        public async Task<UpdateOutcome> UpdateExistingAsync(FinalTestingClient client, FinalTestingRecord r, PersonCredential tester, PersonCredential shipper)
        {
            var outcome = new UpdateOutcome();
            var ops = PendingOperations(r);
            if (ops.Contains("submit"))
            {
                outcome.Submit = await SubmitAsync(client, r, tester).ConfigureAwait(false);
                if (!outcome.Submit.Ok) { outcome.Message = outcome.Submit.Message; return outcome; }
            }
            if (r.Shipment.Marked && !r.Shipment.Confirmed)
            {
                outcome.Ship = await ShipAsync(client, r, shipper).ConfigureAwait(false);
                if (!outcome.Ship.Ok) { outcome.Message = outcome.Ship.Message; return outcome; }
            }
            outcome.AllConfirmed = true;
            return outcome;
        }

        private static FinalReply<T> Local<T>(string message) where T : class => FinalReply<T>.Fail(FinalCode.NotAllowedHere, message);
    }
}
