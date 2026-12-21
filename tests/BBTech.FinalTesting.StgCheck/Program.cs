using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.FinalTesting;

namespace BBTech.FinalTesting.StgCheck
{
    /// <summary>
    /// Drives the Laptop Tool's own Final Testing classes (client, identity rules, workflow, record store) against a
    /// real ITMS test website. Two phases, because Final QC approval is given by another person in ITMS between them:
    ///   before-approval : find, sign in, identity rules, refusals, submit, retry, ship before approval
    ///   after-approval  : check approval, ship, second ship
    /// Environment: ITMS_BASE (address), ITMS_KEY (intake key), STG_STATE (folder kept between the phases),
    /// TESTER_LOGIN/TESTER_CODE, OPER_LOGIN/OPER_CODE. Nothing of these is printed.
    /// </summary>
    internal static class Program
    {
        private static int _pass, _fail;
        private static string _state;

        private static void Check(string name, bool ok, string detail = null)
        {
            if (ok) { _pass++; Console.WriteLine("PASS  " + name); }
            else { _fail++; Console.WriteLine("FAIL  " + name + (detail == null ? "" : "  -> " + detail)); }
        }

        /// <summary>Keeps what ITMS really answered (answers only, never a request) so a regression test can be made from it.</summary>
        private sealed class Recorder : DelegatingHandler
        {
            private int _n;
            public Recorder() : base(new HttpClientHandler()) { }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var resp = await base.SendAsync(request, ct).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                string op = request.RequestUri.AbsolutePath.TrimEnd('/').Split('/').Last();
                File.WriteAllText(Path.Combine(_state, "raw", (++_n).ToString("D3") + "-" + _phase + "-" + op + "-" + (int)resp.StatusCode + ".json"), body, new UTF8Encoding(false));
                resp.Content = new StringContent(body, Encoding.UTF8, resp.Content.Headers.ContentType?.MediaType ?? "application/json");
                return resp;
            }
        }

        private static string _phase = "";
        private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

        private static int Main(string[] args)
        {
            _phase = args.Length > 0 ? args[0] : "";
            _state = Env("STG_STATE");
            if (_state.Length == 0 || Env("ITMS_BASE").Length == 0 || Env("ITMS_KEY").Length == 0) { Console.WriteLine("ITMS_BASE, ITMS_KEY and STG_STATE are required."); return 2; }
            Directory.CreateDirectory(Path.Combine(_state, "raw"));
            try
            {
                if (_phase == "before-approval") Before().GetAwaiter().GetResult();
                else if (_phase == "after-approval") After().GetAwaiter().GetResult();
                else { Console.WriteLine("Phase: before-approval or after-approval."); return 2; }
            }
            catch (Exception ex) { _fail++; Console.WriteLine("FAIL  the run stopped: " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace); }
            Console.WriteLine("STG CHECK " + _phase + ": passed " + _pass + " | failed " + _fail);
            return _fail == 0 ? 0 : 1;
        }

        private static FinalTestingClient Client(string key = null, string baseUrl = null) =>
            new FinalTestingClient(() => baseUrl ?? Env("ITMS_BASE"), () => key ?? Env("ITMS_KEY"), baseUrl == null ? new Recorder() : null) { ToolVersion = "2.15.0", TimeoutSeconds = baseUrl == null ? 20 : 4 };

        private const string Stock1 = "ZZ-E2E-1", Serial1 = "ZZE2EHW0001", Stock2 = "ZZ-E2E-2";

        private static FinalTestingRecord Copy(FinalTestingRecord r) => FinalTestingRecord.FromMap(r.ToMap());

        private static void AnswerAll(FinalTestingRecord r, string failKey = null)
        {
            foreach (var item in r.Checklist) r.Answers[item.Key] = item.Key == failKey ? FinalAnswer.Fail : item.AllowNa && (item.Key == "touchscreen" || item.Key == "ssd_health") ? FinalAnswer.Na : FinalAnswer.Pass;
        }

        private static async Task Before()
        {
            var client = Client();
            var workflow = new FinalTestingWorkflow(new FinalTestingStore(_state));

            // ---- finding the existing laptop
            var byStock = await client.LookupAsync(null, Stock1.ToLowerInvariant(), null);
            Check("lookup by Stock ID finds the one laptop", byStock.Ok && byStock.Value.Matches.Count == 1 && byStock.Value.Matches[0].StockId == Stock1, byStock.Code + " " + byStock.Message);
            var laptop = byStock.Value.Matches[0];
            Check("the record is read: laptop ID, hardware serial, stage, name", laptop.HasLaptopId && laptop.HwSerial == Serial1 && laptop.Stage == "Posted" && laptop.DisplayName.Length > 0,
                  laptop.DeviceId.Length + "|" + laptop.HwSerial + "|" + laptop.Stage + "|" + laptop.DisplayName);
            Check("the checklist comes from ITMS with groups and N/A marks", byStock.Value.Checklist.Count >= 20 && byStock.Value.Checklist.All(i => i.Key.Length > 0 && i.Label.Length > 0 && i.Group.Length > 0)
                  && byStock.Value.Checklist.Any(i => i.AllowNa) && byStock.Value.Checklist.Any(i => !i.AllowNa), byStock.Value.Checklist.Count.ToString());
            Check("the server time, the approval rule and the return stages are read", byStock.Value.ServerTime.Length > 0 && FinalTime.Parse(byStock.Value.ServerTime) != null && byStock.Value.ReturnStages.Count > 0 && byStock.Value.ChecklistVersion.Length > 0,
                  byStock.Value.ServerTime + "|" + byStock.Value.ReturnStages.Count + "|" + byStock.Value.ChecklistVersion);
            bool qcRequired = byStock.Value.FinalQcRequired;
            Check("ITMS says the laptop can be tested and cannot be shipped yet", laptop.CanTest && !laptop.CanShip, laptop.CanTest + "|" + laptop.CanShip + "|" + laptop.CannotShipReason);
            var bySerial = await client.LookupAsync(null, null, Serial1.ToLowerInvariant());
            Check("lookup by hardware serial finds the same laptop", bySerial.Ok && bySerial.Value.Matches.Count == 1 && bySerial.Value.Matches[0].DeviceId == laptop.DeviceId, bySerial.Code + " " + bySerial.Message);
            var byId = await client.LookupAsync(laptop.DeviceId, null, null);
            Check("lookup by ITMS laptop ID finds the same laptop", byId.Ok && byId.Value.Matches.Count == 1 && byId.Value.Matches[0].StockId == Stock1, byId.Code + " " + byId.Message);
            var none = await client.LookupAsync(null, "ZZ-E2E-NONE", null);
            var noMatch = none.Ok ? FinalIdentity.Evaluate(none.Value.Matches, Serial1) : null;
            Check("an unknown laptop: no match, the rules stop", none.Ok && none.Value.Matches.Count == 0 && noMatch.Status == FinalIdentityStatus.NoMatch && noMatch.Stops, none.Code + " " + none.Message);
            Console.WriteLine("      staff sentence: " + (noMatch?.Message ?? ""));

            // ---- wrong key, unreachable address
            var wrongKey = await Client("wrong-key").LookupAsync(null, Stock1, null);
            Check("a wrong API key is refused with a clear message and is never a success", !wrongKey.Ok && wrongKey.Value == null && wrongKey.Code == FinalCode.Unauthorized && !wrongKey.Unconfirmed && wrongKey.Message.Length > 20, wrongKey.Code + " " + wrongKey.Message);
            Console.WriteLine("      staff sentence: " + wrongKey.Message);
            var unreachable = await Client(null, "http://127.0.0.1:9").LookupAsync(null, Stock1, null);
            Check("an unreachable address is 'not confirmed', never a success", !unreachable.Ok && unreachable.Unconfirmed && unreachable.Value == null, unreachable.Code + " " + unreachable.Message);
            Console.WriteLine("      staff sentence: " + unreachable.Message);

            // ---- people
            var testerReply = await client.PersonAsync(Env("TESTER_LOGIN"), Env("TESTER_CODE"));
            Check("the tester signs in: may test, may not ship", testerReply.Ok && testerReply.Value.Id.Length > 0 && testerReply.Value.Name.Length > 0 && testerReply.Value.CanTest && !testerReply.Value.CanShip, testerReply.Code + " " + testerReply.Message);
            var operReply = await client.PersonAsync(Env("OPER_LOGIN"), Env("OPER_CODE"));
            Check("the shipment operator signs in: may ship and approve", operReply.Ok && operReply.Value.CanShip && operReply.Value.CanApprove, operReply.Code + " " + operReply.Message);
            var wrongCode = await client.PersonAsync(Env("TESTER_LOGIN"), "000000");
            Check("a wrong personal code is not recognised, with the staff sentence", !wrongCode.Ok && wrongCode.Code == FinalCode.PersonNotRecognised && !wrongCode.Unconfirmed, wrongCode.Code + " " + wrongCode.Message);
            Console.WriteLine("      staff sentence: " + wrongCode.Message);
            var tester = new PersonCredential(Env("TESTER_LOGIN"), Env("TESTER_CODE"), testerReply.Value);
            var oper = new PersonCredential(Env("OPER_LOGIN"), Env("OPER_CODE"), operReply.Value);

            // ---- identity rules with the real record
            var same = FinalIdentity.Evaluate(byStock.Value.Matches, Serial1);
            Check("identity: the same hardware serial is accepted without typing a Stock ID", same.Accepted && !same.StockIdRequired && same.Laptop.DeviceId == laptop.DeviceId, same.Status + " " + same.Message);
            var other = FinalIdentity.Evaluate(byStock.Value.Matches, "OTHERSERIAL9", null, Stock1);
            Check("identity: another hardware serial stops, also with the right Stock ID typed", other.Status == FinalIdentityStatus.SerialMismatch && other.Stops && !other.Accepted, other.Status + " " + other.Message);
            Console.WriteLine("      staff sentence: " + other.Message);
            var two = await client.LookupAsync(null, Stock2, null);
            var noSerial = two.Ok ? FinalIdentity.Evaluate(two.Value.Matches, "SOMESERIAL77") : null;
            Check("identity: no hardware serial on record needs the Stock ID from the label", two.Ok && two.Value.Matches[0].HwSerial.Length == 0 && noSerial.Status == FinalIdentityStatus.ConfirmStockId && noSerial.HwSerialNotOnRecord && !noSerial.Accepted,
                  noSerial?.Status + " " + noSerial?.Message);
            var noSerialWrong = FinalIdentity.Evaluate(two.Value.Matches, "SOMESERIAL77", null, Stock1);
            var noSerialRight = FinalIdentity.Evaluate(two.Value.Matches, "SOMESERIAL77", null, " zz-e2e-2 ");
            Check("identity: a wrong Stock ID is not accepted, the right one is", !noSerialWrong.Accepted && noSerialRight.Accepted && noSerialRight.StockIdRequired, noSerialWrong.Status + " / " + noSerialRight.Status);

            // ---- the test: a failed mandatory item blocks Passed, here and in ITMS
            var record = workflow.Start(byStock.Value, same, Serial1, null, "2.15.0", "STG-CHECK", "stg-check");
            AnswerAll(record, "speakers");
            var blockers = FinalChecklist.PassBlockers(record.Checklist, record.Answers);
            record.Result = FinalResult.Pass;
            Check("a failed mandatory test blocks Passed in the tool", blockers.Any && blockers.Failed.Count == 1 && FinalTestingWorkflow.SubmitProblems(record).Count > 0, string.Join(" | ", blockers.Lines()));
            var localStop = await workflow.SubmitAsync(client, record, tester);
            Check("... and the workflow sends nothing", !localStop.Ok && localStop.HttpStatus == null && record.SubmitState.Length == 0, localStop.Code + " " + localStop.Message + " state=" + record.SubmitState);
            var forced = await client.SubmitAsync(Copy(record), tester);   // past the tool's own rule, straight to ITMS
            Check("... and ITMS refuses it too, with a sentence that names the item", !forced.Ok && forced.Code == FinalCode.ValidationError && !forced.Unconfirmed && forced.Message.IndexOf("Speakers", StringComparison.OrdinalIgnoreCase) >= 0, forced.Code + " " + forced.Message);
            Console.WriteLine("      staff sentence: " + forced.Message);

            // ---- submit pass
            AnswerAll(record);
            record.Remarks["battery"] = "92 percent"; record.Notes = "ZZ E2E all good (Laptop Tool client check)";
            workflow.SaveDraft(record);
            string stop = workflow.RefreshBeforeSubmit(record, (await client.LookupAsync(record.DeviceId, null, null)).Value);
            Check("before sending, the laptop and checklist are read again and still match", stop == null, stop);
            var sent = await workflow.SubmitAsync(client, record, tester);
            string wantNext = qcRequired ? "final_qc" : "ready_for_shipment";
            Check("submit pass: ITMS confirms and says what comes next (" + wantNext + ")", sent.Ok && !sent.Value.AlreadyRecorded && sent.Value.Next == wantNext && record.SubmitConfirmed && record.CheckId.Length > 0 && record.RoundNo == 1,
                  sent.Code + " " + sent.Message + " next=" + sent.Value?.Next + " round=" + record.RoundNo);
            Check("the round is read back: source, tester, remark, times", sent.Ok && sent.Value.Round.Source == "laptop_tool" && sent.Value.Round.InspectedByName.Length > 0 && FinalTime.Parse(sent.Value.Round.InspectedAt) != null
                  && sent.Value.Round.InspectionResult == "pass" && sent.Value.Round.RecordId == record.RecordId, sent.Value?.Round.Source + "|" + sent.Value?.Round.InspectedByName + "|" + sent.Value?.Round.InspectedAt + "|" + sent.Value?.Round.RecordId);
            Check("the record's stage is " + (qcRequired ? "Approval" : "Ready for Shipment"), record.CurrentStage == (qcRequired ? FinalStage.Approval : FinalStage.ReadyForShipment) && !record.Rework, record.CurrentStage + " status=" + record.RoundStatus + " workflow=" + record.WorkflowStatus);
            Check("the answers can no longer be changed", record.AnswersLocked && Throws(() => workflow.SaveDraft(record)));

            // ---- retry of the same record (as after a lost answer): already recorded, one round
            var again = await client.SubmitAsync(Copy(record), tester);
            Check("retry of the same record: already recorded, the same round, one round only", again.Ok && again.Value.AlreadyRecorded && again.Value.Round.CheckId == record.CheckId && again.Value.Laptop != null && again.Value.Laptop.Rounds.Count == 1,
                  again.Code + " " + again.Message + " rounds=" + again.Value?.Laptop?.Rounds.Count);
            var stored = workflow.Store.Find(record.RecordId);
            Check("the record on the 'USB' holds no code and no key", stored != null && !File.ReadAllText(Directory.GetFiles(Path.Combine(_state, FinalTestingStore.Folder), record.RecordId + "*.json").First()).Contains(Env("TESTER_CODE"))
                  && !Directory.GetFiles(Path.Combine(_state, FinalTestingStore.Folder)).Any(f => File.ReadAllText(f).Contains(Env("ITMS_KEY"))));

            // ---- ship before approval
            if (qcRequired)
            {
                string blocker = FinalTestingWorkflow.ShipBlocker(record, oper.Person);
                Check("ship before approval: the tool does not offer it and says why", blocker != null && workflow.MarkShipped(record, oper.Person, "x") == null, blocker);
                Console.WriteLine("      staff sentence: " + blocker);
                var early = Copy(record);
                early.CanShip = true;   // past the tool's own rule, straight to ITMS
                early.Shipment = new FinalShipmentEvent { EventId = Guid.NewGuid().ToString("D"), OperatorName = oper.Person.Name, OperatorPersonId = oper.Person.Id, ShippedAt = FinalTime.Iso(DateTime.UtcNow) };
                var refused = await client.ShipAsync(early, oper);
                Check("ship before approval: ITMS answers NOT_APPROVED and the staff sentence says so", !refused.Ok && refused.Code == FinalCode.NotApproved && !refused.Unconfirmed && refused.Message.IndexOf("approv", StringComparison.OrdinalIgnoreCase) >= 0, refused.Code + " " + refused.Message);
                Console.WriteLine("      staff sentence: " + refused.Message);
                var check = await workflow.CheckApprovalAsync(client, record);
                Check("Check approval: still waiting, with ITMS's reason", check.Ok && !record.CanShip && record.CannotShipReason.Length > 0 && record.CurrentStage == FinalStage.Approval, record.CannotShipReason);
            }
            File.WriteAllText(Path.Combine(_state, "check-id.txt"), record.CheckId);
            File.WriteAllText(Path.Combine(_state, "record-id.txt"), record.RecordId);
        }

        private static async Task After()
        {
            var client = Client();
            var workflow = new FinalTestingWorkflow(new FinalTestingStore(_state));
            var record = workflow.Store.Find(File.ReadAllText(Path.Combine(_state, "record-id.txt")).Trim());
            Check("the record is read back from the 'USB' after a restart", record != null && record.SubmitConfirmed && record.CheckId.Length > 0);
            var tester = new PersonCredential(Env("TESTER_LOGIN"), Env("TESTER_CODE"), (await client.PersonAsync(Env("TESTER_LOGIN"), Env("TESTER_CODE"))).Value);
            var oper = new PersonCredential(Env("OPER_LOGIN"), Env("OPER_CODE"), (await client.PersonAsync(Env("OPER_LOGIN"), Env("OPER_CODE"))).Value);

            var check = await workflow.CheckApprovalAsync(client, record);
            Check("after approval: Check approval says the laptop can be shipped", check.Ok && record.CanShip && record.Approved && record.CurrentStage == FinalStage.ReadyForShipment && record.ItmsCheckedAt.Length > 0,
                  check.Code + " " + check.Message + " stage=" + record.CurrentStage + " workflow=" + record.WorkflowStatus + " approved=" + record.Approved + " reason=" + record.CannotShipReason);
            Check("the Final QC decision is read (who approved)", record.QcDecision.Length > 0 && record.QcByName.Length > 0, record.QcDecision + "|" + record.QcByName);

            // ---- a person without the Shipment permission
            string blocker = FinalTestingWorkflow.ShipBlocker(record, tester.Person);
            Check("a person without the Shipment permission: the tool refuses", blocker != null && workflow.MarkShipped(record, tester.Person, "x") == null && !record.Shipment.Marked, blocker);
            Console.WriteLine("      staff sentence: " + blocker);
            var asTester = Copy(record);
            asTester.Shipment = new FinalShipmentEvent { EventId = Guid.NewGuid().ToString("D"), OperatorName = tester.Person.Name, OperatorPersonId = tester.Person.Id, ShippedAt = FinalTime.Iso(DateTime.UtcNow) };
            var refused = await client.ShipAsync(asTester, tester);   // past the tool's own rule, straight to ITMS
            Check("... and ITMS refuses too (NOT_PERMITTED) with the staff sentence", !refused.Ok && refused.Code == FinalCode.NotPermitted && !refused.Unconfirmed, refused.Code + " " + refused.Message);
            Console.WriteLine("      staff sentence: " + refused.Message);

            // ---- Mark as Shipped
            var marked = workflow.MarkShipped(record, oper.Person, "ZZ E2E courier (Laptop Tool client check)");
            var markedAgain = workflow.MarkShipped(record, oper.Person, "second click");
            Check("Mark as Shipped makes one event; a second click returns the same", marked != null && markedAgain != null && marked.EventId == markedAgain.EventId && markedAgain.Remarks.StartsWith("ZZ E2E"));
            Check("not shown as Shipped before ITMS confirms", record.CurrentStage != FinalStage.Shipped && !record.Shipment.Confirmed);
            var shipped = await workflow.ShipAsync(client, record, oper);
            Check("ship: ITMS confirms, the record is Shipped", shipped.Ok && !shipped.Value.AlreadyRecorded && record.Shipment.Confirmed && record.CurrentStage == FinalStage.Shipped && record.Shipment.ItmsShipmentId.Length > 0
                  && FinalTime.Parse(record.Shipment.ItmsShippedAt) != null && record.Shipment.ItmsShippedByName.Length > 0, shipped.Code + " " + shipped.Message + " at=" + record.Shipment.ItmsShippedAt + " by=" + record.Shipment.ItmsShippedByName);
            Check("ITMS did not create a sale for a laptop that is not sold", shipped.Ok && !shipped.Value.Shipment.SaleUpdated && shipped.Value.Shipment.CheckId == record.CheckId, shipped.Value?.Shipment.SaleUpdated + "|" + shipped.Value?.Shipment.DeliveryStatus);
            string shipmentId = record.Shipment.ItmsShipmentId;

            // ---- second Mark as Shipped
            Check("second Mark as Shipped in the tool: nothing new is made or sent", workflow.MarkShipped(record, oper.Person, "again") == null && FinalTestingWorkflow.PendingOperations(record).Count == 0
                  && !(await workflow.ShipAsync(client, record, oper)).Ok);
            var retry = Copy(record); retry.Shipment.State = FinalSendState.Unconfirmed;
            var same = await client.ShipAsync(retry, oper);   // the same event again, as after a lost answer
            Check("retry of the same shipment event: already recorded, the same shipment", same.Ok && same.Value.AlreadyRecorded && same.Value.Shipment.ShipmentId == shipmentId, same.Code + " " + same.Message);
            var second = Copy(record);
            second.Shipment = new FinalShipmentEvent { EventId = Guid.NewGuid().ToString("D"), OperatorName = oper.Person.Name, OperatorPersonId = oper.Person.Id, ShippedAt = FinalTime.Iso(DateTime.UtcNow) };
            var other = await client.ShipAsync(second, oper);   // a new event id, as from a second USB
            Check("a second shipment event for the same round answers the first shipment", other.Ok && other.Value.AlreadyRecorded && other.Value.Shipment.ShipmentId == shipmentId, other.Code + " " + other.Message + " id=" + other.Value?.Shipment.ShipmentId);

            // ---- what ITMS shows afterwards
            var after = await client.LookupAsync(record.DeviceId, null, null);
            var laptop = after.Ok ? after.Value.Matches.FirstOrDefault() : null;
            Check("afterwards ITMS lists the shipment, the round and a timeline, and offers no further test or shipment", laptop != null && laptop.Shipment != null && laptop.Shipment.ShipmentId == shipmentId && laptop.Rounds.Count == 1
                  && laptop.Timeline.Count >= 3 && laptop.Timeline.All(t => t.Title.Length > 0 && FinalTime.Parse(t.At) != null) && !laptop.CanTest && !laptop.CanShip,
                  after.Code + " rounds=" + laptop?.Rounds.Count + " timeline=" + laptop?.Timeline.Count + " canTest=" + laptop?.CanTest + " canShip=" + laptop?.CanShip + " shipment=" + (laptop?.Shipment != null));
            Check("the stage is unchanged and the laptop is not Sold", laptop != null && laptop.Stage == "Posted" && !laptop.Sold, laptop?.Stage + "|" + laptop?.Sold);
            var decision = FinalIdentity.Evaluate(after.Value.Matches, Serial1);
            Check("a new Final Testing of the shipped laptop cannot be started in the tool", decision.Accepted && Throws(() => workflow.Start(after.Value, decision, Serial1, null, "2.15.0", "STG-CHECK", "stg-check")), laptop?.CannotTestReason);
            Console.WriteLine("      staff sentence: " + laptop?.CannotTestReason);
        }

        private static bool Throws(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }
    }
}
