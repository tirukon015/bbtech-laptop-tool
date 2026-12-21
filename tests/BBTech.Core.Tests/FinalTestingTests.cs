using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.FinalTesting;
using BBTech.Core.Integration;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>A stand-in for ITMS: answers in the order given and keeps every request it received.</summary>
    public sealed class FakeItms : HttpMessageHandler
    {
        public sealed class Call { public string Url; public string Body; public Dictionary<string, object> Json; public string ApiKey; }

        private readonly Queue<Func<HttpResponseMessage>> _answers = new Queue<Func<HttpResponseMessage>>();
        public List<Call> Calls { get; } = new List<Call>();
        /// <summary>When set, a request waits here until the test lets it go on.</summary>
        public TaskCompletionSource<bool> Hold { get; set; }

        public FakeItms Answer(HttpStatusCode status, string body, string contentType = "application/json")
        {
            _answers.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) });
            return this;
        }

        public FakeItms Throw(Exception ex) { _answers.Enqueue(() => throw ex); return this; }

        public IEnumerable<Call> For(string operation) => Calls.Where(c => c.Url.EndsWith("/api/devices/final-testing/" + operation, StringComparison.Ordinal));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
            request.Headers.TryGetValues("x-itms-api-key", out IEnumerable<string> keys);
            Calls.Add(new Call { Url = request.RequestUri.ToString(), Body = body, Json = LenientJson.ParseObject(body), ApiKey = keys?.FirstOrDefault() });
            if (Hold != null) await Hold.Task;
            if (_answers.Count == 0) throw new HttpRequestException("no answer prepared");
            return _answers.Dequeue()();
        }
    }

    public class FinalTestingTests : IDisposable
    {
        private const string Device = "0b5c2c8e-5a0e-4f0b-9a55-2d9a4f6f1001";
        private const string Device2 = "0b5c2c8e-5a0e-4f0b-9a55-2d9a4f6f1002";
        private const string Check = "7a1d3f52-11aa-4c6b-8e21-000000000001";
        private const string Shipment = "9c9c9c9c-22bb-4c6b-8e21-000000000002";
        private const string Code = "48151623";
        private const string Login = "sample.tester";

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-final-tests-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        // ------------------------------------------------------------------ sample ITMS answers

        private static string Round(string status = "pending_final_qc", string recordId = null) =>
            "{\"check_id\":\"" + Check + "\",\"round_no\":2,\"status\":\"" + status + "\",\"status_label\":\"Pending Final QC\",\"source\":\"laptop_tool\",\"record_id\":" +
            (recordId == null ? "null" : "\"" + recordId + "\"") + ",\"inspection_result\":\"pass\",\"inspected_by_name\":\"Sample Tester\",\"inspected_at\":\"2026-12-22T08:00:00Z\"," +
            "\"notes\":null,\"issues\":null,\"checklist\":{\"identity\":\"pass\"},\"checklist_remarks\":{},\"qc_decision\":null,\"qc_by_name\":null,\"qc_at\":null,\"qc_notes\":null,\"return_stage\":null,\"closed_reason\":null}";

        private static string Laptop(string deviceId = Device, string stockId = "HPA28", string hwSerial = "5CD1234XYZ", bool sold = false, bool canShip = false, bool canTest = true,
            string cannotShip = "Final QC has not approved this laptop yet.", string round = null, string shipment = null, bool approved = false) =>
            "{\"device_id\":" + (deviceId == null ? "null" : "\"" + deviceId + "\"") + ",\"stock_id\":\"" + stockId + "\",\"hw_serial\":" + (hwSerial == null ? "null" : "\"" + hwSerial + "\"") +
            ",\"device_name\":\"HP EliteBook 840 G8\",\"brand\":\"HP\",\"model\":\"EliteBook 840 G8\",\"stage\":\"Posted\",\"channel\":\"FC\"," +
            "\"sale\":{\"sold\":" + (sold ? "true" : "false") + ",\"delivery_status\":" + (sold ? "\"pending\"" : "null") + ",\"sold_at\":null}," +
            "\"final\":{\"workflow_status\":\"" + (approved ? "approved" : "pending_final_testing") + "\",\"workflow_label\":\"" + (approved ? "Approved for Sale/Delivery" : "Pending Final Testing") +
            "\",\"approved\":" + (approved ? "true" : "false") + ",\"round\":" + (round ?? "null") + "}," +
            "\"shipment\":" + (shipment ?? "null") + ",\"rounds\":[" + (round ?? "") + "]," +
            "\"inspections\":[{\"request_no\":1075,\"overall_result\":\"PASS\",\"tested_by\":\"Sample Employee A\",\"created_at\":\"2026-12-01T03:00:00Z\",\"decision\":\"create_new\",\"decision_label\":\"Registered as new\",\"decided_by_name\":\"Sample Reviewer\",\"decided_at\":\"2026-12-01T05:00:00Z\"}]," +
            "\"timeline\":[{\"at\":\"2026-12-01T05:00:00Z\",\"title\":\"Registered\",\"detail\":null,\"actor\":\"Sample Reviewer\"}]," +
            "\"can_test\":" + (canTest ? "true" : "false") + ",\"cannot_test_reason\":" + (canTest ? "null" : "\"The laptop is not at Final Testing.\"") +
            ",\"can_ship\":" + (canShip ? "true" : "false") + ",\"cannot_ship_reason\":" + (canShip ? "null" : "\"" + cannotShip + "\"") + "}";

        private const string ChecklistJson =
            "[{\"key\":\"identity\",\"label\":\"Correct laptop and serial number\",\"group\":\"Identity and record\",\"allow_na\":false}," +
            "{\"key\":\"keyboard\",\"label\":\"Keyboard and touchpad\",\"group\":\"Keyboard and touchpad\",\"allow_na\":false}," +
            "{\"key\":\"camera\",\"label\":\"Camera\",\"group\":\"Sound and camera\",\"allow_na\":true}," +
            "{\"key\":\"hinge_torque\",\"label\":\"Hinge torque (new in ITMS)\",\"group\":\"Condition and packing\",\"allow_na\":false}]";

        private static string LookupJson(params string[] laptops) =>
            "{\"success\":true,\"server_time\":\"2026-12-22T08:00:00Z\",\"final_qc_required\":true,\"checklist_version\":\"2\",\"checklist\":" + ChecklistJson +
            ",\"return_stages\":[\"Hardware Check\",\"Software Check\",\"QC Check\"],\"matches\":[" + string.Join(",", laptops) + "]}";

        private static string SubmitJson(string next = "final_qc", bool already = false, string laptop = null, string round = null) =>
            "{\"success\":true,\"already_recorded\":" + (already ? "true" : "false") + ",\"next\":\"" + next + "\",\"round\":" + (round ?? Round()) + ",\"laptop\":" + (laptop ?? Laptop(round: Round())) + "}";

        private static string ShipJson(bool already = false) =>
            "{\"success\":true,\"already_recorded\":" + (already ? "true" : "false") + ",\"shipment\":{\"shipment_id\":\"" + Shipment + "\",\"shipped_at\":\"2026-12-22T09:00:00Z\",\"shipped_by_name\":\"Sample Shipper\"," +
            "\"tester_name\":\"Sample Tester\",\"check_id\":\"" + Check + "\",\"sale_updated\":true,\"delivery_status\":\"shipped\"},\"laptop\":" + Laptop(sold: true) + "}";

        private static string Error(string code, string sentence) => "{\"success\":false,\"code\":\"" + code + "\",\"error\":\"" + sentence + "\"}";

        private static FinalLookup Parse(string lookupJson) => FinalLookup.From(LenientJson.ParseObject(lookupJson));
        private static List<ItmsLaptopRecord> Matches(params string[] laptops) => Parse(LookupJson(laptops)).Matches;

        private static PersonCredential Tester(string id = "p-tester", bool canTest = true, bool canShip = false) =>
            new PersonCredential(Login, Code, new ItmsPerson { Id = id, Name = "Sample Tester", CanTest = canTest, CanShip = canShip });
        private static PersonCredential Shipper(string id = "p-shipper", bool canShip = true) =>
            new PersonCredential("sample.shipper", "99887766", new ItmsPerson { Id = id, Name = "Sample Shipper", CanShip = canShip });

        private readonly List<string> _log = new List<string>();
        private FinalTestingClient Client(FakeItms itms) => new FinalTestingClient(() => "http://localhost:8000", () => "sample-key", itms, line => _log.Add(line)) { ToolVersion = "2.15.0" };
        private FinalTestingWorkflow Workflow() => new FinalTestingWorkflow(new FinalTestingStore(_dir));

        private FinalTestingRecord Started(FinalTestingWorkflow w, string laptop = null, string typedStockId = null, IEnumerable<TestResultRecord> history = null)
        {
            var lookup = Parse(LookupJson(laptop ?? Laptop()));
            var identity = FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ", null, typedStockId);
            Assert.True(identity.Accepted, identity.Message);
            return w.Start(lookup, identity, "5CD1234XYZ", null, "2.15.0", "BENCH-PC", "BBT-USB-0012", history);
        }

        private static void AnswerAllPass(FinalTestingRecord r)
        {
            foreach (var item in r.Checklist) r.Answers[item.Key] = FinalAnswer.Pass;
            r.Result = FinalResult.Pass;
        }

        private static TestResultRecord Test(string id, string status, int minute, string by = "Sample Employee A") =>
            new TestResultRecord { TestResultId = id + minute, TestId = id, TestName = id, Status = status, CompletedAt = new DateTime(2026, 12, 20, 9, minute, 0, DateTimeKind.Utc), OperatorName = by };

        // ================================================================== identity

        [Fact]
        public void Identity_NoMatch_Stops_WithTheReason()
        {
            var d = FinalIdentity.Evaluate(new List<ItmsLaptopRecord>(), "5CD1234XYZ");
            Assert.Equal(FinalIdentityStatus.NoMatch, d.Status);
            Assert.True(d.Stops);
            Assert.False(d.Accepted);
            Assert.Contains("no laptop that matches", d.Message);
        }

        [Fact]
        public void Identity_OneMatch_WithTheSameHardwareSerial_IsAccepted_WithoutTypingAStockId()
        {
            var d = FinalIdentity.Evaluate(Matches(Laptop(hwSerial: "5cd-1234 xyz")), "5CD1234XYZ");
            Assert.True(d.Accepted);
            Assert.False(d.StockIdRequired);
            Assert.False(d.HwSerialNotOnRecord);
        }

        [Fact]
        public void Identity_DifferentHardwareSerial_Stops_AndNothingOverridesIt()
        {
            var matches = Matches(Laptop(hwSerial: "OTHERSERIAL9"));
            foreach (string typed in new[] { null, "HPA28" })
            {
                var d = FinalIdentity.Evaluate(matches, "5CD1234XYZ", Device, typed);
                Assert.Equal(FinalIdentityStatus.SerialMismatch, d.Status);
                Assert.True(d.Stops);
                Assert.Contains("OTHERSERIAL9", d.Message);
                Assert.Contains("5CD1234XYZ", d.Message);
            }
            var lookup = Parse(LookupJson(Laptop(hwSerial: "OTHERSERIAL9")));
            Assert.Throws<InvalidOperationException>(() => Workflow().Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ", Device, "HPA28"), "5CD1234XYZ", null, "2.15.0", "PC", "USB"));
            Assert.False(Directory.Exists(Path.Combine(_dir, FinalTestingStore.Folder)));   // no record was made
        }

        [Fact]
        public void Identity_NoHardwareSerialInItms_IsAllowedOnlyAfterTheStockIdIsConfirmed()
        {
            var matches = Matches(Laptop(hwSerial: null));
            var asked = FinalIdentity.Evaluate(matches, "5CD1234XYZ");
            Assert.Equal(FinalIdentityStatus.ConfirmStockId, asked.Status);
            Assert.True(asked.HwSerialNotOnRecord);
            Assert.Contains("not on record in ITMS", asked.Message);

            var wrong = FinalIdentity.Evaluate(matches, "5CD1234XYZ", null, "HPA29");
            Assert.Equal(FinalIdentityStatus.ConfirmStockId, wrong.Status);
            Assert.False(wrong.Accepted);

            var right = FinalIdentity.Evaluate(matches, "5CD1234XYZ", null, " hpa28 ");
            Assert.True(right.Accepted);
            Assert.True(right.HwSerialNotOnRecord);
            Assert.Contains("not on record in ITMS", right.Message);
        }

        [Fact]
        public void Identity_SeveralMatches_NeedAChoice_AndTheStockIdOfThatChoice()
        {
            var matches = Matches(Laptop(Device, "HPA28"), Laptop(Device2, "HPA31"));
            Assert.Equal(FinalIdentityStatus.ChooseOne, FinalIdentity.Evaluate(matches, "5CD1234XYZ").Status);
            Assert.Equal(FinalIdentityStatus.ChooseOne, FinalIdentity.Evaluate(matches, "5CD1234XYZ", "not-one-of-them", "HPA28").Status);
            Assert.Equal(FinalIdentityStatus.ConfirmStockId, FinalIdentity.Evaluate(matches, "5CD1234XYZ", Device2).Status);
            // The Stock ID of the other record does not confirm this one.
            Assert.Equal(FinalIdentityStatus.ConfirmStockId, FinalIdentity.Evaluate(matches, "5CD1234XYZ", Device2, "HPA28").Status);
            var ok = FinalIdentity.Evaluate(matches, "5CD1234XYZ", Device2, "HPA31");
            Assert.True(ok.Accepted);
            Assert.Equal(Device2, ok.Laptop.DeviceId);
            Assert.True(ok.StockIdRequired);
        }

        [Fact]
        public void Identity_SeveralMatches_AChoiceWithAnotherHardwareSerial_StillStops()
        {
            var matches = Matches(Laptop(Device, "HPA28"), Laptop(Device2, "HPA31", "OTHERSERIAL9"));
            Assert.Equal(FinalIdentityStatus.SerialMismatch, FinalIdentity.Evaluate(matches, "5CD1234XYZ", Device2, "HPA31").Status);
        }

        [Fact]
        public void Identity_NoItmsLaptopId_MeansNoUpdate()
        {
            var d = FinalIdentity.Evaluate(Matches(Laptop(deviceId: null)), "5CD1234XYZ", null, "HPA28");
            Assert.Equal(FinalIdentityStatus.NoLaptopId, d.Status);
            Assert.True(d.Stops);
        }

        [Fact]
        public void Identity_APlaceholderSerialOnThisComputer_IsNotASerial_SoTheStockIdIsNeeded()
        {
            var matches = Matches(Laptop());
            var d = FinalIdentity.Evaluate(matches, "To be filled by O.E.M.");
            Assert.Equal(FinalIdentityStatus.ConfirmStockId, d.Status);
            Assert.True(d.HwSerialNotDetected);
            Assert.True(FinalIdentity.Evaluate(matches, "", null, "HPA28").Accepted);
        }

        [Fact]
        public void Search_IsByLaptopIdOrStockId_NeverByModelName()
        {
            FinalIdentity.ReadSearch("  " + Device.ToUpperInvariant() + " ", out string id, out string stock);
            Assert.Equal(Device, id);
            Assert.Equal("", stock);
            FinalIdentity.ReadSearch("EliteBook 840 G8", out id, out stock);
            Assert.Equal("", id);
            Assert.Equal("EliteBook 840 G8", stock);   // sent as a Stock ID: it finds nothing, it is never a model search
            var body = FinalRequests.Lookup(id, stock, "5CD1234XYZ");
            Assert.Equal(new[] { "hw_serial", "stock_id" }, body.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Throws<ArgumentException>(() => FinalRequests.Lookup("", " ", null));
        }

        [Fact]
        public void Start_IsRefused_WhenItmsDoesNotAllowTesting()
        {
            var lookup = Parse(LookupJson(Laptop(canTest: false)));
            var ex = Assert.Throws<InvalidOperationException>(() => Workflow().Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.15.0", "PC", "USB"));
            Assert.Contains("not at Final Testing", ex.Message);
        }

        // ================================================================== checklist

        [Fact]
        public void Checklist_ComesFromItms_InItsGroupsAndOrder_IncludingKeysThisProgramDoesNotKnow()
        {
            var lookup = Parse(LookupJson(Laptop()));
            Assert.Equal(new[] { "identity", "keyboard", "camera", "hinge_torque" }, lookup.Checklist.Select(i => i.Key).ToArray());
            var groups = FinalChecklist.Groups(lookup.Checklist);
            Assert.Equal(new[] { "Identity and record", "Keyboard and touchpad", "Sound and camera", "Condition and packing" }, groups.Select(g => g.Key).ToArray());
            var unknown = lookup.Checklist.Single(i => i.Key == "hinge_torque");
            Assert.False(FinalChecklistMap.IsMapped(unknown.Key));
            Assert.Equal(new[] { "pass", "fail", "not_tested" }, FinalChecklist.AllowedAnswers(unknown).ToArray());
            Assert.Equal("", FinalChecklistMap.Suggest(unknown.Key, new[] { Test("Keyboard", "PASS", 1) }).Answer);
        }

        [Fact]
        public void Checklist_PassIsBlocked_ByFailed_NotTested_AndUnansweredItems()
        {
            var items = Parse(LookupJson(Laptop())).Checklist;
            var answers = new Dictionary<string, string> { ["identity"] = "pass", ["keyboard"] = "fail", ["camera"] = "not_tested" };
            var b = FinalChecklist.PassBlockers(items, answers);
            Assert.True(b.Any);
            Assert.Equal(new[] { "Keyboard and touchpad" }, b.Failed.ToArray());
            Assert.Equal(new[] { "Camera" }, b.NotTested.ToArray());
            Assert.Equal(new[] { "Hinge torque (new in ITMS)" }, b.Unanswered.ToArray());
            Assert.Contains(FinalChecklist.Problems("pass", items, answers, "", "", "", new[] { "QC Check" }, false), p => p.StartsWith("Passed needs every item"));

            answers["keyboard"] = "pass"; answers["camera"] = "na"; answers["hinge_torque"] = "pass";
            Assert.False(FinalChecklist.PassBlockers(items, answers).Any);
            Assert.Empty(FinalChecklist.Problems("pass", items, answers, "", "", "", new[] { "QC Check" }, false));
        }

        [Fact]
        public void Checklist_NotApplicable_OnlyWhereItmsAllowsIt()
        {
            var items = Parse(LookupJson(Laptop())).Checklist;
            var camera = items.Single(i => i.Key == "camera"); var keyboard = items.Single(i => i.Key == "keyboard");
            Assert.Contains("na", FinalChecklist.AllowedAnswers(camera));
            Assert.DoesNotContain("na", FinalChecklist.AllowedAnswers(keyboard));
            var answers = items.ToDictionary(i => i.Key, i => "pass");
            answers["keyboard"] = "na";
            Assert.Equal(new[] { "Keyboard and touchpad" }, FinalChecklist.PassBlockers(items, answers).Unanswered.ToArray());
            Assert.Contains(FinalChecklist.Problems("needs_correction", items, answers, "see issues", "", "", null, false), p => p.Contains("cannot be answered N/A"));
            Assert.False(FinalChecklist.CleanAnswers(items, answers).ContainsKey("keyboard"));   // an answer that is not allowed is never sent
        }

        [Fact]
        public void Checklist_FailedNeedsWhatWasFound_AndWhereToSendItBack_UnlessSold()
        {
            var items = Parse(LookupJson(Laptop())).Checklist;
            var answers = new Dictionary<string, string> { ["keyboard"] = "fail" };
            var stages = new[] { "Hardware Check", "Software Check", "QC Check" };
            var none = FinalChecklist.Problems("fail", items, answers, " ", "", "", stages, false);
            Assert.Contains(none, p => p.StartsWith("Write what was found"));
            Assert.Contains(none, p => p.StartsWith("Choose where the laptop is sent back"));
            Assert.Contains(FinalChecklist.Problems("fail", items, answers, "", "Key F5 dead", "Sales", stages, false), p => p.Contains("not a stage ITMS offers"));
            Assert.Empty(FinalChecklist.Problems("fail", items, answers, "", "Key F5 dead", "Hardware Check", stages, false));
            // Sold: not asked, and not accepted.
            Assert.Empty(FinalChecklist.Problems("fail", items, answers, "", "Key F5 dead", "", stages, true));
            Assert.NotEmpty(FinalChecklist.Problems("fail", items, answers, "", "Key F5 dead", "Hardware Check", stages, true));
            // Needs correction: remarks, no stage.
            Assert.Empty(FinalChecklist.Problems("needs_correction", items, answers, "Clean the lid", "", "", stages, false));
            Assert.NotEmpty(FinalChecklist.Problems("needs_correction", items, answers, "", "", "", stages, false));
            Assert.NotEmpty(FinalChecklist.Problems("", items, answers, "x", "", "", stages, false));
        }

        [Fact]
        public void Suggestion_IsOffered_FromTheNewestResultOfEveryPart_AndNeverFilledIn()
        {
            // "keyboard" is keyboard and touchpad together: one part alone is not a pass.
            Assert.Equal("", FinalChecklistMap.Suggest("keyboard", new[] { Test("Keyboard", "PASS", 1) }).Answer);
            Assert.Equal("pass", FinalChecklistMap.Suggest("keyboard", new[] { Test("Keyboard", "PASS", 1), Test("SoftwareTouchpad", "PASS", 2) }).Answer);
            Assert.Equal("fail", FinalChecklistMap.Suggest("keyboard", new[] { Test("Keyboard", "PASS", 1), Test("Touchpad", "FAIL", 2) }).Answer);
            // The newest result counts.
            Assert.Equal("pass", FinalChecklistMap.Suggest("camera", new[] { Test("Camera", "FAIL", 1), Test("Camera", "PASS", 5) }).Answer);
            Assert.Equal("fail", FinalChecklistMap.Suggest("camera", new[] { Test("Camera", "PASS", 1), Test("SoftwareCamera", "FAIL", 5) }).Answer);
            // A warning or a skipped test is shown, not turned into an answer.
            var warning = FinalChecklistMap.Suggest("ssd_health", new[] { Test("Storage", "WARNING", 1) });
            Assert.Equal("", warning.Answer);
            Assert.True(warning.HasEvidence);
            Assert.Contains("WARNING", warning.Text);
            Assert.False(FinalChecklistMap.Suggest("camera", new TestResultRecord[0]).HasEvidence);

            // A new record has the results beside it, and not one answer.
            var r = Started(Workflow(), history: new[] { Test("Keyboard", "PASS", 1), Test("Touchpad", "PASS", 2), Test("Camera", "PASS", 3) });
            Assert.Empty(r.Answers);
            Assert.Equal("", r.Result);
            Assert.Equal(new[] { "Keyboard", "Touchpad", "Camera" }, r.ToolResults.Select(e => e.TestId).ToArray());
            Assert.True(FinalChecklist.PassBlockers(r.Checklist, r.Answers).Unanswered.Count == r.Checklist.Count);
        }

        [Fact]
        public void TheMappingTable_OnlyNamesTestsThisProgramHas()
        {
            foreach (string id in FinalChecklistMap.MappedTestIds)
                Assert.True(Enum.TryParse(id, out BBTech.Core.Testing.HardwareTest _), id + " is not a test of this program");
        }

        // ================================================================== request bodies

        [Fact]
        public void SubmitBody_HasExactlyTheFieldsOfTheContract()
        {
            var r = Started(Workflow(), history: new[] { Test("Camera", "PASS", 3) });
            r.Answers["identity"] = "pass"; r.Answers["keyboard"] = "fail"; r.Answers["hinge_torque"] = "not_tested";
            r.Remarks["keyboard"] = "  Key F5 does not register  "; r.Remarks["not_an_item"] = "ignored";
            r.Result = FinalResult.Fail; r.Issues = "Key F5 dead"; r.ReturnStage = "Hardware Check"; r.TestedAt = "2026-12-22T08:30:00.000Z";
            var body = FinalRequests.Submit(r, Tester());

            Assert.Equal(new[] { "checklist", "device_id", "hw_serial", "issues", "notes", "record_id", "remarks", "result", "results", "return_stage", "stock_id", "tested_at", "tester", "tool" },
                body.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal(r.RecordId, body["record_id"]);
            Assert.Equal(Device, body["device_id"]);
            Assert.Equal("HPA28", body["stock_id"]);
            Assert.Equal("5CD1234XYZ", body["hw_serial"]);
            Assert.Equal("fail", body["result"]);
            Assert.Null(body["notes"]);
            Assert.Equal("Key F5 dead", body["issues"]);
            Assert.Equal("Hardware Check", body["return_stage"]);
            Assert.Equal("2026-12-22T08:30:00.000Z", body["tested_at"]);
            var tester = (Dictionary<string, object>)body["tester"];
            Assert.Equal(new[] { "code", "login" }, tester.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal(Login, tester["login"]); Assert.Equal(Code, tester["code"]);
            var checklist = (Dictionary<string, object>)body["checklist"];
            Assert.Equal(new[] { "hinge_torque", "identity", "keyboard" }, checklist.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());   // unanswered "camera" is left out, the unknown key is sent
            Assert.Equal("not_tested", checklist["hinge_torque"]);
            var remarks = (Dictionary<string, object>)body["remarks"];
            Assert.Equal("Key F5 does not register", Assert.Single(remarks).Value);
            var tool = (Dictionary<string, object>)body["tool"];
            Assert.Equal(new[] { "computer", "usb", "version" }, tool.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("2.15.0", tool["version"]);
            var result = (Dictionary<string, object>)Assert.Single((List<object>)body["results"]);
            Assert.Equal(new[] { "detail", "id", "label", "status" }, result.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("Camera", result["id"]); Assert.Equal("PASS", result["status"]);
            Assert.DoesNotContain("\"model\"", CanonicalJson.Write(body));   // the laptop is named by its ids only

            // Sold: a failed test is not sent back to a stage. No hardware serial read: an empty text, not a missing field.
            r.Sold = true; r.HwSerial = "";
            body = FinalRequests.Submit(r, Tester());
            Assert.Null(body["return_stage"]);
            Assert.Equal("", body["hw_serial"]);
        }

        [Fact]
        public void ShipBody_HasExactlyTheFieldsOfTheContract()
        {
            var r = Started(Workflow());
            r.CheckId = Check;
            r.Shipment = new FinalShipmentEvent { EventId = "11111111-2222-4333-8444-555555555555", ShippedAt = "2026-12-22T09:00:00.000Z", Remarks = "Courier box 3" };
            var body = FinalRequests.Ship(r, Shipper());
            Assert.Equal(new[] { "check_id", "device_id", "event_id", "hw_serial", "operator", "record_id", "remarks", "shipped_at", "stock_id" }, body.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("11111111-2222-4333-8444-555555555555", body["event_id"]);
            Assert.Equal(Check, body["check_id"]);
            Assert.Equal(r.RecordId, body["record_id"]);
            Assert.Equal("Courier box 3", body["remarks"]);
            var op = (Dictionary<string, object>)body["operator"];
            Assert.Equal("sample.shipper", op["login"]); Assert.Equal("99887766", op["code"]);

            // A round that was tested in ITMS has no Laptop Tool record: null, never this record's own id.
            r.MadeHere = false; r.RoundRecordId = ""; r.Shipment.Remarks = "";
            body = FinalRequests.Ship(r, Shipper());
            Assert.Null(body["record_id"]);
            Assert.Null(body["remarks"]);
        }

        [Fact]
        public async Task ThePersonalCode_IsSentToItms_AndIsNeverWrittenAnywhere()
        {
            var w = Workflow();
            var r = Started(w, Laptop(sold: true));
            AnswerAllPass(r);
            var itms = new FakeItms()
                .Answer(HttpStatusCode.OK, "{\"success\":true,\"person\":{\"id\":\"p-tester\",\"name\":\"Sample Tester\",\"can_test\":true,\"can_approve\":false,\"can_ship\":true}}")
                .Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", laptop: Laptop(sold: true, canShip: true, round: Round())))
                .Answer(HttpStatusCode.OK, ShipJson());
            var client = Client(itms);
            var person = await client.PersonAsync(Login, Code);
            Assert.True(person.Ok);
            var who = new PersonCredential(Login, Code, person.Value);
            Assert.True((await w.SubmitAsync(client, r, who)).Ok);
            Assert.NotNull(w.MarkShipped(r, who.Person, "Box 3"));
            Assert.True((await w.ShipAsync(client, r, who)).Ok);

            // ITMS received it ...
            Assert.Equal(Code, ((Dictionary<string, object>)itms.For("submit").Single().Json["tester"])["code"]);
            Assert.Equal(Code, ((Dictionary<string, object>)itms.For("ship").Single().Json["operator"])["code"]);
            // ... and nothing on the USB, in a log line or in the text form of any object holds it, or the login.
            var files = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            foreach (string f in files)
            {
                string text = File.ReadAllText(f);
                Assert.DoesNotContain(Code, text);
                Assert.DoesNotContain(Login, text);
                Assert.DoesNotContain("sample-key", text);
                Assert.DoesNotContain("localhost", text);
            }
            Assert.NotEmpty(_log);
            foreach (string line in _log) { Assert.DoesNotContain(Code, line); Assert.DoesNotContain(Login, line); Assert.DoesNotContain("sample-key", line); }
            Assert.DoesNotContain(Code, who.ToString());
            Assert.DoesNotContain(Code, CanonicalJson.Write(r.ToMap()));
            // The record names the tester by name and ITMS person id.
            var stored = w.Store.Find(r.RecordId);
            Assert.Equal("Sample Tester", stored.TesterName);
            Assert.Equal("p-tester", stored.TesterPersonId);
        }

        // ================================================================== the client and ITMS's answers

        [Fact]
        public async Task Lookup_ReadsTheItmsRecord_AndUsesTheSameKeyHeaderAndHost()
        {
            string shipment = "{\"shipment_id\":\"" + Shipment + "\",\"shipped_at\":\"2026-12-22T09:00:00Z\",\"shipped_by_name\":\"Sample Shipper\",\"tester_name\":null,\"remarks\":null,\"check_id\":\"" + Check + "\"}";
            var itms = new FakeItms().Answer(HttpStatusCode.OK, LookupJson(Laptop(sold: true, round: Round("approved"), shipment: shipment, approved: true)));
            var reply = await Client(itms).LookupAsync(null, "HPA28", "5CD1234XYZ");
            Assert.True(reply.Ok);
            var call = itms.Calls.Single();
            Assert.Equal("http://localhost:8000/api/devices/final-testing/lookup", call.Url);
            Assert.Equal("sample-key", call.ApiKey);
            Assert.Equal("{\"hw_serial\":\"5CD1234XYZ\",\"stock_id\":\"HPA28\"}", call.Body);

            Assert.True(reply.Value.FinalQcRequired);
            Assert.Equal("2", reply.Value.ChecklistVersion);
            Assert.Equal(new[] { "Hardware Check", "Software Check", "QC Check" }, reply.Value.ReturnStages.ToArray());
            var l = reply.Value.Matches.Single();
            Assert.Equal(Device, l.DeviceId); Assert.Equal("HPA28", l.StockId); Assert.Equal("5CD1234XYZ", l.HwSerial);
            Assert.Equal("HP EliteBook 840 G8", l.DisplayName); Assert.Equal("Posted", l.Stage);
            Assert.True(l.Sold); Assert.Equal("Sold, delivery pending", l.SaleText);
            Assert.True(l.Approved); Assert.Equal("Approved for Sale/Delivery", l.WorkflowText);
            Assert.Equal(Check, l.Round.CheckId); Assert.Equal(2, l.Round.RoundNo); Assert.Equal("pass", l.Round.Checklist["identity"]);
            Assert.Equal(Shipment, l.Shipment.ShipmentId);
            Assert.Equal(1075, l.Inspections.Single().RequestNo); Assert.Equal("Registered as new", l.Inspections.Single().DecisionLabel);
            Assert.Equal("Registered", l.Timeline.Single().Title);
            Assert.False(l.CanShip);
        }

        [Fact]
        public async Task Person_WrongCode_AndLockedCode_AreSaidClearly()
        {
            var itms = new FakeItms()
                .Answer(HttpStatusCode.Unauthorized, Error("PERSON_NOT_RECOGNISED", "Login or code is wrong."))
                .Answer((HttpStatusCode)423, Error("PERSON_LOCKED", "Too many wrong tries."))
                .Answer(HttpStatusCode.Unauthorized, Error("UNAUTHORIZED", "Bad API key."));
            var client = Client(itms);
            var wrong = await client.PersonAsync(Login, "000000");
            Assert.False(wrong.Ok); Assert.Equal(FinalCode.PersonNotRecognised, wrong.Code); Assert.Contains("did not recognise this login and personal code", wrong.Message);
            var locked = await client.PersonAsync(Login, "000000");
            Assert.Equal(FinalCode.PersonLocked, locked.Code); Assert.Contains("locked", locked.Message);
            var key = await client.PersonAsync(Login, "000000");
            Assert.Equal(FinalCode.Unauthorized, key.Code); Assert.Contains("USB's authorization", key.Message);
        }

        [Fact]
        public async Task Submit_Success_IsConfirmed_AndWaitsForFinalQc()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms().Answer(HttpStatusCode.OK, SubmitJson("final_qc"));
            var reply = await w.SubmitAsync(Client(itms), r, Tester());
            Assert.True(reply.Ok);
            Assert.Equal(FinalSendState.Confirmed, r.SubmitState);
            Assert.Equal(Check, r.CheckId); Assert.Equal(2, r.RoundNo); Assert.Equal("pending_final_qc", r.RoundStatus); Assert.Equal("final_qc", r.Next);
            Assert.False(r.AlreadyRecorded);
            Assert.Equal(FinalStage.Approval, r.CurrentStage);
            Assert.False(r.CanShip);
            Assert.Equal("Final QC has not approved this laptop yet.", FinalTestingWorkflow.ShipBlocker(r, Shipper().Person));
            Assert.True(r.AnswersLocked);
            Assert.Throws<InvalidOperationException>(() => w.SaveDraft(r));
            var stored = w.Store.Find(r.RecordId);
            Assert.Equal(Check, stored.CheckId); Assert.Equal("final_qc", stored.Next); Assert.NotEqual("", stored.ConfirmedAt);
        }

        [Fact]
        public async Task Submit_AlreadyRecorded_IsTheSameRound_NotASecondOne()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms().Answer(HttpStatusCode.OK, SubmitJson("final_qc", already: true));
            var reply = await w.SubmitAsync(Client(itms), r, Tester());
            Assert.True(reply.Ok);
            Assert.True(reply.Value.AlreadyRecorded);
            Assert.True(r.AlreadyRecorded);
            Assert.Equal(FinalSendState.Confirmed, r.SubmitState);
            // Confirmed: a further press sends nothing.
            var again = await w.SubmitAsync(Client(itms), r, Tester());
            Assert.False(again.Ok);
            Assert.Single(itms.Calls);
        }

        [Theory]
        [InlineData(409, "SERIAL_MISMATCH", "different hardware serial")]
        [InlineData(403, "NOT_PERMITTED", "does not allow this person")]
        [InlineData(401, "PERSON_NOT_RECOGNISED", "did not recognise this login")]
        [InlineData(409, "STAGE_NOT_ALLOWED", "current stage")]
        [InlineData(409, "RECORD_CONFLICT", "other content")]
        [InlineData(422, "VALIDATION_ERROR", "did not accept the content")]
        public async Task Submit_Refused_IsNeverShownAsDone(int status, string code, string expected)
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms().Answer((HttpStatusCode)status, Error(code, "Sentence from ITMS."));
            var reply = await w.SubmitAsync(Client(itms), r, Tester());
            Assert.False(reply.Ok);
            Assert.False(reply.Unconfirmed);
            Assert.Equal(code, reply.Code);
            Assert.Contains(expected, reply.Message);
            Assert.Equal(FinalSendState.Refused, r.SubmitState);
            Assert.Equal("", r.CheckId);
            Assert.Equal(FinalStage.FinalTesting, r.CurrentStage);
            Assert.False(r.AnswersLocked);   // ITMS recorded nothing: the tester may correct and send the same record again
            Assert.Equal(code, w.Store.Find(r.RecordId).SubmitLastCode);
            Assert.Null(w.MarkShipped(r, Shipper().Person, ""));
        }

        [Fact]
        public async Task Submit_ServerError_NetworkFailure_AndUnreadableAnswers_AreNotConfirmed_AndRetryUsesTheSameRecordId()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms()
                .Answer(HttpStatusCode.InternalServerError, Error("SERVER_ERROR", "Database busy."))
                .Throw(new HttpRequestException("connection reset"))
                .Throw(new TaskCanceledException())
                .Answer(HttpStatusCode.OK, "<html>Welcome</html>", "text/html")
                .Answer(HttpStatusCode.OK, "{\"success\":false}")
                .Answer(HttpStatusCode.OK, "{\"success\":true}")                // success without the round it made
                .Answer(HttpStatusCode.OK, SubmitJson("final_qc", already: true));
            var client = Client(itms);
            string[] codes = { FinalCode.ServerError, FinalCode.NetworkError, FinalCode.Timeout, FinalCode.BadAnswer, FinalCode.BadAnswer, FinalCode.BadAnswer };
            foreach (string expected in codes)
            {
                var failed = await w.SubmitAsync(client, r, Tester());
                Assert.False(failed.Ok);
                Assert.True(failed.Unconfirmed);
                Assert.Equal(expected, failed.Code);
                Assert.Equal(FinalSendState.Unconfirmed, r.SubmitState);
                Assert.Equal(FinalStage.FinalTesting, r.CurrentStage);
                Assert.Equal("", r.CheckId);
                Assert.True(r.AnswersLocked);   // ITMS may have it: it is not changed any more, only sent again
            }
            // What the screen holds is changed meanwhile: the retry still sends exactly what was sent.
            r.Answers["keyboard"] = "fail"; r.Notes = "changed after sending";
            var ok = await w.SubmitAsync(client, r, Tester());
            Assert.True(ok.Ok);
            Assert.Equal(FinalSendState.Confirmed, r.SubmitState);
            Assert.Equal(7, r.SubmitAttempts);
            var bodies = itms.For("submit").Select(c => c.Body).Distinct().ToList();
            Assert.Single(bodies);   // seven sendings, one and the same body: same record_id, same answers, same tested_at
            Assert.Equal(r.RecordId, itms.Calls[0].Json["record_id"]);
            Assert.Single(Directory.GetFiles(Path.Combine(_dir, FinalTestingStore.Folder), "*.json"));
        }

        [Fact]
        public async Task Submit_UnconfirmedSending_IsRepeatedByTheSameTesterOnly()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms().Throw(new HttpRequestException("down"));
            await w.SubmitAsync(Client(itms), r, Tester("p-tester"));
            var other = await w.SubmitAsync(Client(itms), r, Tester("p-someone-else"));
            Assert.False(other.Ok);
            Assert.Equal(FinalCode.NotAllowedHere, other.Code);
            Assert.Single(itms.Calls);
        }

        [Fact]
        public async Task Submit_IsNotSent_WhenTheRulesAreNotMet_OrTheTesterMayNotTest()
        {
            var w = Workflow(); var r = Started(w);
            var itms = new FakeItms();
            r.Result = FinalResult.Pass;   // nothing answered
            Assert.Contains("Passed needs every item", (await w.SubmitAsync(Client(itms), r, Tester())).Message);
            AnswerAllPass(r);
            Assert.Contains("sign in", (await w.SubmitAsync(Client(itms), r, null)).Message);
            Assert.Contains("not allowed to do Final Testing", (await w.SubmitAsync(Client(itms), r, Tester(canTest: false))).Message);
            Assert.Empty(itms.Calls);
            Assert.Equal(FinalSendState.None, r.SubmitState);
        }

        [Fact]
        public async Task AnOlderItms_WithoutTheRoutes_IsSaidPlainly()
        {
            var itms = new FakeItms()
                .Answer(HttpStatusCode.NotFound, "<!DOCTYPE html><html><body>404: This page could not be found.</body></html>", "text/html")
                .Answer(HttpStatusCode.NotFound, Error("NOT_FOUND", "Not found"))
                .Answer(HttpStatusCode.NotImplemented, Error("NOT_SUPPORTED", "Not available"))
                .Answer(HttpStatusCode.NotFound, Error("LAPTOP_NOT_FOUND", "No such laptop."));
            var client = Client(itms);
            for (int i = 0; i < 3; i++)
            {
                var reply = await client.LookupAsync(Device, null, null);
                Assert.False(reply.Ok);
                Assert.Equal(FinalCode.NotSupported, reply.Code);
                Assert.StartsWith("This ITMS does not support Final Testing updates yet", reply.Message);
                Assert.False(reply.Unconfirmed);
            }
            var notFound = await client.LookupAsync(Device, null, null);
            Assert.Equal(FinalCode.LaptopNotFound, notFound.Code);
            Assert.DoesNotContain("does not support", notFound.Message);
        }

        [Fact]
        public async Task NothingIsSent_OverAnInsecureAddress_OrWithoutConnectionDetails()
        {
            var itms = new FakeItms();
            var insecure = new FinalTestingClient(() => "http://itms.example.org", () => "sample-key", itms);
            Assert.Equal(FinalCode.InsecureAddress, (await insecure.LookupAsync(Device, null, null)).Code);
            var none = new FinalTestingClient(() => "", () => "", itms);
            Assert.Equal(FinalCode.NotAuthorized, (await none.LookupAsync(Device, null, null)).Code);
            Assert.Empty(itms.Calls);
        }

        [Fact]
        public void BeforeTheFirstSending_TheChecklistIsTheOneItmsHasNow_AndTheLaptopMustStillBeTheSame()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            // ITMS added an item since the record was made: Passed is blocked again until it is answered.
            string withNewItem = LookupJson(Laptop()).Replace("{\"key\":\"hinge_torque\"", "{\"key\":\"packaging\",\"label\":\"Cleanliness and packaging\",\"group\":\"Condition and packing\",\"allow_na\":false},{\"key\":\"hinge_torque\"");
            Assert.Null(w.RefreshBeforeSubmit(r, Parse(withNewItem)));
            Assert.Equal(5, r.Checklist.Count);
            Assert.Equal(new[] { "Cleanliness and packaging" }, FinalChecklist.PassBlockers(r.Checklist, r.Answers).Unanswered.ToArray());
            Assert.NotEmpty(FinalTestingWorkflow.SubmitProblems(r));

            Assert.Contains("OTHERSERIAL9", w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop(hwSerial: "OTHERSERIAL9")))));
            Assert.Contains("not at Final Testing", w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop(canTest: false)))));
            Assert.Contains("no longer finds this laptop", w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop(Device2, "HPA31")))));
            Assert.Null(FinalLookup.FromJson("<html>"));

            // A sending ITMS may already have is repeated as it was: nothing is refreshed.
            r.SubmitState = FinalSendState.Unconfirmed;
            Assert.Null(w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop(canTest: false)))));
            Assert.Equal(5, r.Checklist.Count);
        }

        // ================================================================== approval

        [Fact]
        public async Task CheckApproval_AsksByLaptopId_AndKeepsWhatItmsAnswered_WithTheTime()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms()
                .Answer(HttpStatusCode.OK, SubmitJson("final_qc"))
                .Answer(HttpStatusCode.OK, LookupJson(Laptop(round: Round())))
                .Throw(new HttpRequestException("down"))
                .Answer(HttpStatusCode.OK, LookupJson(Laptop(canShip: true, approved: true, round: Round("approved"))));
            var client = Client(itms);
            await w.SubmitAsync(client, r, Tester());

            Assert.True((await w.CheckApprovalAsync(client, r)).Ok);
            Assert.Equal("{\"device_id\":\"" + Device + "\"}", itms.For("lookup").First().Body);
            Assert.Equal(FinalStage.Approval, r.CurrentStage);
            string firstCheck = r.ItmsCheckedAt;
            Assert.NotEqual("", firstCheck);

            Assert.False((await w.CheckApprovalAsync(client, r)).Ok);   // ITMS not reached: nothing changes
            Assert.Equal(FinalStage.Approval, r.CurrentStage);
            Assert.False(r.CanShip);

            Assert.True((await w.CheckApprovalAsync(client, r)).Ok);
            Assert.True(r.Approved); Assert.True(r.CanShip); Assert.Equal("approved", r.RoundStatus);
            Assert.Equal(FinalStage.ReadyForShipment, r.CurrentStage);
            Assert.True(w.Store.Find(r.RecordId).CanShip);
        }

        [Fact]
        public async Task FailedOrRejectedRounds_GoBackToFinalTesting_NotForward()
        {
            var w = Workflow(); var r = Started(w);
            r.Answers["keyboard"] = "fail"; r.Result = FinalResult.Fail; r.Issues = "Key F5 dead"; r.ReturnStage = "Hardware Check";
            var itms = new FakeItms().Answer(HttpStatusCode.OK, SubmitJson("rework", round: Round("inspection_failed")));
            Assert.True((await w.SubmitAsync(Client(itms), r, Tester())).Ok);
            Assert.True(r.Rework);
            Assert.Equal(FinalStage.FinalTesting, r.CurrentStage);
            Assert.Null(w.MarkShipped(r, Shipper().Person, ""));
            Assert.Equal("Hardware Check", itms.Calls.Single().Json["return_stage"]);
        }

        // ================================================================== Mark as Shipped

        private async Task<FinalTestingRecord> ReadyToShip(FinalTestingWorkflow w, FakeItms itms)
        {
            var r = Started(w, Laptop(sold: true)); AnswerAllPass(r);
            itms.Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", laptop: Laptop(sold: true, canShip: true, round: Round("approved"), approved: true)));
            Assert.True((await w.SubmitAsync(Client(itms), r, Tester())).Ok);
            Assert.Equal(FinalStage.ReadyForShipment, r.CurrentStage);
            return r;
        }

        [Fact]
        public async Task MarkAsShipped_NeedsItmsToAllowIt_AnOperatorWhoMayShip_AndALaptopId()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            Assert.Contains("must sign in", FinalTestingWorkflow.ShipBlocker(r, null));
            Assert.Contains("not allowed to record shipments", FinalTestingWorkflow.ShipBlocker(r, Shipper(canShip: false).Person));
            Assert.Null(w.MarkShipped(r, Shipper(canShip: false).Person, ""));
            // The tester may ship too, when ITMS says so.
            Assert.Null(FinalTestingWorkflow.ShipBlocker(r, Tester(canShip: true).Person));

            r.CanShip = false; r.CannotShipReason = "Final QC has not approved this laptop yet.";
            Assert.Equal("Final QC has not approved this laptop yet.", FinalTestingWorkflow.ShipBlocker(r, Shipper().Person));
            Assert.Null(w.MarkShipped(r, Shipper().Person, ""));
            r.CanShip = true; r.DeviceId = "";
            Assert.Contains("not tied to an ITMS laptop ID", FinalTestingWorkflow.ShipBlocker(r, Shipper().Person));
            Assert.Null(w.MarkShipped(r, Shipper().Person, ""));
            Assert.False(r.Shipment.Marked);
        }

        [Fact]
        public async Task MarkAsShipped_MakesTheEventOnce_AndASecondClickNeverMakesASecondEvent()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            var first = w.MarkShipped(r, Shipper().Person, "Courier box 3");
            Assert.NotNull(first);
            Assert.True(Guid.TryParse(first.EventId, out _));
            var second = w.MarkShipped(r, Shipper().Person, "pressed again");
            Assert.Same(first, second);
            Assert.Equal("Courier box 3", second.Remarks);
            // Not "Shipped": ITMS has not been told yet.
            Assert.Equal(FinalStage.ReadyForShipment, r.CurrentStage);
            Assert.False(r.Shipment.Confirmed);
            Assert.Equal(first.EventId, w.Store.Find(r.RecordId).Shipment.EventId);

            itms.Answer(HttpStatusCode.OK, ShipJson());
            var sent = await w.ShipAsync(Client(itms), r, Shipper());
            Assert.True(sent.Ok);
            Assert.Equal(FinalStage.Shipped, r.CurrentStage);
            Assert.Equal(Shipment, r.Shipment.ItmsShipmentId); Assert.Equal("Sample Shipper", r.Shipment.ItmsShippedByName);
            Assert.True(r.Shipment.SaleUpdated); Assert.Equal("shipped", r.Shipment.DeliveryStatus);

            // After the confirmation nothing more is made or sent.
            Assert.Null(w.MarkShipped(r, Shipper().Person, "again"));
            Assert.False((await w.ShipAsync(Client(itms), r, Shipper())).Ok);
            Assert.Single(itms.For("ship"));
            Assert.Equal(first.EventId, itms.For("ship").Single().Json["event_id"]);
            Assert.Equal(first.EventId, w.Store.Find(r.RecordId).Shipment.EventId);
        }

        [Fact]
        public async Task Ship_FailedOrUnanswered_IsNotShownAsShipped_AndTheRetryUsesTheSameIds()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            var e = w.MarkShipped(r, Shipper().Person, "Box 3");
            itms.Answer(HttpStatusCode.InternalServerError, Error("SERVER_ERROR", "Busy.")).Throw(new HttpRequestException("down")).Answer(HttpStatusCode.OK, ShipJson(already: true));
            var client = Client(itms);
            for (int i = 0; i < 2; i++)
            {
                var failed = await w.ShipAsync(client, r, Shipper());
                Assert.False(failed.Ok); Assert.True(failed.Unconfirmed);
                Assert.Equal(FinalSendState.Unconfirmed, r.Shipment.State);
                Assert.NotEqual(FinalStage.Shipped, r.CurrentStage);
                Assert.Same(e, w.MarkShipped(r, Shipper().Person, "pressed again while waiting"));
                Assert.Equal(new[] { "ship" }, FinalTestingWorkflow.PendingOperations(r).ToArray());
                Assert.Equal(FinalSendState.Unconfirmed, w.Store.Find(r.RecordId).Shipment.State);
            }
            // While ITMS may have the event, only the person who marked it sends it again.
            Assert.Contains("must sign in to send it again", FinalTestingWorkflow.ShipBlocker(r, Shipper("p-other").Person));

            var ok = await w.ShipAsync(client, r, Shipper());
            Assert.True(ok.Ok);
            Assert.True(r.Shipment.AlreadyRecorded);   // ITMS had the first sending: the same shipment, not a second one
            Assert.Equal(FinalStage.Shipped, r.CurrentStage);
            Assert.Equal(3, r.Shipment.Attempts);
            Assert.Single(itms.For("ship").Select(c => c.Body).Distinct());
            Assert.Equal(e.EventId, itms.For("ship").First().Json["event_id"]);
            Assert.Equal(r.RecordId, itms.For("ship").First().Json["record_id"]);
            Assert.Equal(Check, itms.For("ship").First().Json["check_id"]);
            Assert.Empty(FinalTestingWorkflow.PendingOperations(r));
        }

        [Fact]
        public async Task Ship_NotApproved_IsRefused_AndSaysWhy()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            w.MarkShipped(r, Shipper().Person, "");
            itms.Answer(HttpStatusCode.Conflict, Error("NOT_APPROVED", "Final QC has not approved round 2."));
            var reply = await w.ShipAsync(Client(itms), r, Shipper());
            Assert.False(reply.Ok); Assert.False(reply.Unconfirmed);
            Assert.Equal(FinalCode.NotApproved, reply.Code);
            Assert.Contains("Final QC has not approved this laptop in ITMS yet", reply.Message);
            Assert.Contains("Final QC has not approved round 2.", reply.Message);
            Assert.Equal(FinalSendState.Refused, r.Shipment.State);
            Assert.NotEqual(FinalStage.Shipped, r.CurrentStage);
            Assert.False(r.CanShip);
            Assert.Equal(reply.Message, FinalTestingWorkflow.ShipBlocker(r, Shipper().Person));
        }

        [Fact]
        public async Task Ship_WhileOneSendingIsOnItsWay_ASecondOneIsNotSent()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            w.MarkShipped(r, Shipper().Person, "");
            itms.Hold = new TaskCompletionSource<bool>();
            itms.Answer(HttpStatusCode.OK, ShipJson());
            var client = Client(itms);
            var first = w.ShipAsync(client, r, Shipper());
            Assert.True(w.Sending);
            var second = await w.ShipAsync(client, r, Shipper());
            Assert.False(second.Ok);
            Assert.Equal(FinalCode.Busy, second.Code);
            itms.Hold.SetResult(true);
            Assert.True((await first).Ok);
            Assert.Single(itms.For("ship"));
            Assert.False(w.Sending);
        }

        [Fact]
        public async Task ARoundTestedElsewhere_CanBeShipped_WithoutSendingATest()
        {
            var w = Workflow();
            var lookup = Parse(LookupJson(Laptop(sold: true, canShip: true, approved: true, round: Round("approved"))));
            var identity = FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ");
            var r = w.StartShipmentOnly(identity, "5CD1234XYZ", null, "2.15.0", "PC", "USB");
            Assert.False(r.MadeHere);
            Assert.Equal(Check, r.CheckId);
            Assert.Equal(FinalStage.ReadyForShipment, r.CurrentStage);
            Assert.Empty(FinalTestingWorkflow.PendingOperations(r));
            var itms = new FakeItms().Answer(HttpStatusCode.OK, ShipJson());
            Assert.NotNull(w.MarkShipped(r, Shipper().Person, ""));
            var outcome = await w.UpdateExistingAsync(Client(itms), r, null, Shipper());
            Assert.True(outcome.AllConfirmed);
            Assert.Empty(itms.For("submit"));
            Assert.Null(itms.For("ship").Single().Json["record_id"]);   // the round was made in ITMS: no Laptop Tool record is named
            Assert.Equal(FinalStage.Shipped, r.CurrentStage);

            var notReady = Parse(LookupJson(Laptop(round: Round())));
            Assert.Throws<InvalidOperationException>(() => w.StartShipmentOnly(FinalIdentity.Evaluate(notReady.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.15.0", "PC", "USB"));
        }

        [Fact]
        public async Task CheckApproval_FindsAShipmentItmsAlreadyHas_ForThisRound()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            w.MarkShipped(r, Shipper().Person, "");
            string shipment = "{\"shipment_id\":\"" + Shipment + "\",\"shipped_at\":\"2026-12-22T09:00:00Z\",\"shipped_by_name\":\"Sample Shipper\",\"tester_name\":null,\"remarks\":null,\"check_id\":\"" + Check + "\"}";
            itms.Throw(new HttpRequestException("answer lost")).Answer(HttpStatusCode.OK, LookupJson(Laptop(sold: true, round: Round("approved"), shipment: shipment, approved: true)));
            Assert.False((await w.ShipAsync(Client(itms), r, Shipper())).Ok);
            Assert.NotEqual(FinalStage.Shipped, r.CurrentStage);
            Assert.True((await w.CheckApprovalAsync(Client(itms), r)).Ok);
            Assert.Equal(FinalStage.Shipped, r.CurrentStage);
            Assert.Equal(Shipment, r.Shipment.ItmsShipmentId);
        }

        // ================================================================== Update Existing Laptop

        [Fact]
        public async Task UpdateExistingLaptop_SendsTheTestThenTheShipment_AndStopsAtTheFirstThingNotConfirmed()
        {
            var w = Workflow(); var r = Started(w, Laptop(sold: true)); AnswerAllPass(r);
            Assert.Equal(new[] { "submit" }, FinalTestingWorkflow.PendingOperations(r).ToArray());
            var itms = new FakeItms().Throw(new HttpRequestException("down"));
            var client = Client(itms);
            var first = await w.UpdateExistingAsync(client, r, Tester(canShip: true), Tester(canShip: true));
            Assert.False(first.AllConfirmed);
            Assert.Null(first.Ship);
            Assert.Contains("could not be reached", first.Message);
            Assert.Empty(itms.For("ship"));

            itms.Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", already: true, laptop: Laptop(sold: true, canShip: true, round: Round("approved"), approved: true)));
            Assert.True((await w.UpdateExistingAsync(client, r, Tester(canShip: true), null)).AllConfirmed);
            Assert.NotNull(w.MarkShipped(r, Tester(canShip: true).Person, ""));
            itms.Answer(HttpStatusCode.OK, ShipJson());
            var done = await w.UpdateExistingAsync(client, r, Tester(canShip: true), Tester(canShip: true));
            Assert.True(done.AllConfirmed);
            Assert.Null(done.Submit);   // already confirmed: not sent again
            Assert.Equal(2, itms.For("submit").Count());
            Assert.Single(itms.For("ship"));
            // Every request went to the Final Testing routes of ITMS: never the new-request route.
            Assert.All(itms.Calls, c => Assert.Contains("/api/devices/final-testing/", c.Url));
            Assert.DoesNotContain(itms.Calls, c => c.Url.EndsWith("/api/devices/requests", StringComparison.Ordinal));
        }

        // ================================================================== the store

        [Fact]
        public void Store_RoundTrip_KeepsEverything_AndListsTheRoundsOfALaptop()
        {
            var store = new FinalTestingStore(_dir);
            var r = new FinalTestingRecord
            {
                RecordId = Guid.NewGuid().ToString("D"), MadeHere = true, DeviceId = Device, StockId = "HPA28", HwSerial = "5CD1234XYZ", ItmsHwSerial = "5CD1234XYZ",
                DeviceName = "HP EliteBook 840 G8", Stage = "Posted", Sold = true, ConfirmedBy = "hw_serial", Profile = "house-test", Environment = "test", ProfileName = "House Test",
                ChecklistVersion = "2", Checklist = Parse(LookupJson(Laptop())).Checklist, ReturnStages = new List<string> { "Hardware Check", "QC Check" },
                Notes = "Line one\nline \"two\"", Issues = "Key F5", Result = "fail", ReturnStage = "Hardware Check",
                TesterName = "Sample Tester", TesterPersonId = "p-tester", TestedAt = "2026-12-22T08:30:00.000Z", ToolVersion = "2.15.0", Computer = "BENCH-PC", Usb = "BBT-USB-0012",
                SubmitState = FinalSendState.Confirmed, SubmitAttempts = 2, SubmitLastCode = "", SubmitLastAttemptAt = "2026-12-22T08:31:00.000Z",
                CheckId = Check, RoundNo = 2, RoundStatus = "pending_final_qc", RoundStatusLabel = "Pending Final QC", Next = "final_qc", AlreadyRecorded = true, ConfirmedAt = "2026-12-22T08:31:01.000Z",
                WorkflowStatus = "pending_final_qc", WorkflowLabel = "Pending Final QC", Approved = false, CanShip = true, CannotShipReason = "", QcDecision = "approved", QcByName = "Sample Approver", QcNotes = "ok",
                ItmsCheckedAt = "2026-12-22T08:40:00.000Z",
                Shipment = new FinalShipmentEvent
                {
                    EventId = Guid.NewGuid().ToString("D"), OperatorName = "Sample Shipper", OperatorPersonId = "p-shipper", ShippedAt = "2026-12-22T09:00:00.000Z", Remarks = "Box 3",
                    State = FinalSendState.Confirmed, Attempts = 3, ItmsShipmentId = Shipment, ItmsShippedAt = "2026-12-22T09:00:02Z", ItmsShippedByName = "Sample Shipper",
                    SaleUpdated = true, DeliveryStatus = "shipped", AlreadyRecorded = true, ConfirmedAt = "2026-12-22T09:00:03.000Z",
                },
            };
            r.Answers["keyboard"] = "fail"; r.Answers["camera"] = "na"; r.Remarks["keyboard"] = "F5";
            r.ToolResults.Add(new FinalEvidence { TestId = "Camera", Label = "Camera", Status = "PASS", Detail = "ok", At = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc), By = "Sample Employee A" });
            store.Save(r);
            store.Save(r);   // the earlier version is kept beside it

            var back = store.Find(r.RecordId);
            Assert.Equal(CanonicalJson.Write(r.ToMap()), CanonicalJson.Write(back.ToMap()));
            Assert.Equal(FinalStage.Shipped, back.CurrentStage);
            Assert.Equal("fail", back.Answers["keyboard"]); Assert.Equal("F5", back.Remarks["keyboard"]);
            Assert.True(back.Checklist.Single(i => i.Key == "camera").AllowNa);
            Assert.Equal("Line one\nline \"two\"", back.Notes);
            Assert.Equal(r.Shipment.EventId, back.Shipment.EventId);
            Assert.True(File.Exists(Path.Combine(store.Dir, r.RecordId + ".json.bak")));
            Assert.Empty(Directory.GetFiles(store.Dir, "*.tmp"));

            var other = new FinalTestingRecord { RecordId = Guid.NewGuid().ToString("D"), DeviceId = Device2, StockId = "HPA31", CreatedAt = "2026-12-23T00:00:00.000Z", Result = "pass" };
            store.Save(other);
            Assert.Equal(new[] { r.RecordId }, store.ForLaptop(Device.ToUpperInvariant()).Select(x => x.RecordId).ToArray());
            Assert.Equal(2, store.All().Count);
            Assert.Equal(new[] { other.RecordId }, store.Pending().Select(x => x.RecordId).ToArray());

            // A damaged file is set aside, never read as a record and never lost.
            File.WriteAllText(Path.Combine(store.Dir, Guid.NewGuid().ToString("D") + ".json"), "{ not json");
            Assert.Equal(2, store.All().Count);
            Assert.Single(Directory.GetFiles(store.Dir, "*.damaged"));
            Assert.Throws<ArgumentException>(() => store.Save(new FinalTestingRecord { RecordId = "not-a-uuid" }));
        }

        [Fact]
        public void ARecord_IsSavedBeforeAnythingIsSent_AndBelongsToOneItmsWebsite()
        {
            var w = Workflow();
            var lookup = Parse(LookupJson(Laptop()));
            var auth = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["profile"] = "house-test", ["profile_name"] = "House Test", ["environment"] = "test" }, DateTime.UtcNow);
            var r = w.Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ"), "5CD1234XYZ", auth, "2.15.0", "BENCH-PC", "BBT-USB-0012");
            Assert.True(Guid.TryParse(r.RecordId, out _));
            var stored = w.Store.Find(r.RecordId);
            Assert.NotNull(stored);
            Assert.Equal(Device, stored.DeviceId); Assert.Equal("HPA28", stored.StockId); Assert.Equal("5CD1234XYZ", stored.HwSerial); Assert.Equal("hw_serial", stored.ConfirmedBy);
            Assert.Equal("house-test", stored.Profile);
            Assert.True(stored.IsFor(auth));
            var production = ItmsAuthorization.FromHub(new Dictionary<string, object> { ["allowed"] = true, ["profile"] = "own-server", ["profile_name"] = "Own Server", ["environment"] = "production" }, DateTime.UtcNow);
            Assert.False(stored.IsFor(production));

            // The tester's work is saved as it goes, with the same record id.
            r.Answers["identity"] = "pass"; r.Remarks["identity"] = "Label matches";
            w.SaveDraft(r);
            Assert.Equal("pass", w.Store.Find(r.RecordId).Answers["identity"]);
            Assert.Single(Directory.GetFiles(w.Store.Dir, "*.json"));
        }

        // ------------------------------------------------------------------ the answers of a real ITMS (Host STG, 2026-12-22)

        /// <summary>
        /// tests/fixtures/final-testing holds what the ITMS test website really answered to this client (ids and names
        /// replaced). The stand-in answers above were written from the contract; these were not.
        /// </summary>
        private static string RealAnswer(string name)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "tests", "fixtures", "final-testing"))) d = d.Parent;
            Assert.NotNull(d);
            return File.ReadAllText(Path.Combine(d.FullName, "tests", "fixtures", "final-testing", name), Encoding.UTF8);
        }

        private static FinalTestingRecord RealRecord() => new FinalTestingRecord
        {
            RecordId = "00000000-0000-4000-8000-000000000003", DeviceId = "00000000-0000-4000-8000-000000000001", StockId = "ZZ-E2E-1", HwSerial = "ZZE2EHW0001", MadeHere = true,
            Result = FinalResult.Pass, TestedAt = "2026-12-21T19:44:43.000Z", CheckId = "00000000-0000-4000-8000-000000000002",
            Shipment = new FinalShipmentEvent { EventId = "00000000-0000-4000-8000-000000000009", ShippedAt = "2026-12-21T19:44:44.000Z" },
        };

        private static readonly PersonCredential RealPerson = new PersonCredential("sample.login", "123456", new ItmsPerson { Id = "p1", Name = "Sample Person 1", CanTest = true, CanShip = true });

        [Fact]
        public async Task RealItms_LookupOfAShippedLaptop_IsReadCompletely()
        {
            var itms = new FakeItms().Answer(HttpStatusCode.OK, RealAnswer("lookup-shipped.json"));
            var reply = await new FinalTestingClient(() => "https://itms.example.test", () => "k", itms).LookupAsync("00000000-0000-4000-8000-000000000001", null, null);
            Assert.True(reply.Ok, reply.Message);
            var lookup = reply.Value;
            Assert.True(lookup.FinalQcRequired); Assert.Equal(23, lookup.Checklist.Count); Assert.NotEmpty(lookup.ReturnStages); Assert.NotEqual("", lookup.ChecklistVersion);
            Assert.NotNull(FinalTime.Parse(lookup.ServerTime));                                          // "2026-12-21T19:44:44.531Z"
            var laptop = Assert.Single(lookup.Matches);
            Assert.Equal("ZZ-E2E-1", laptop.StockId); Assert.Equal("ZZE2EHW0001", laptop.HwSerial); Assert.Equal("Posted", laptop.Stage); Assert.False(laptop.Sold);
            Assert.Equal("ZZ E2E laptop 1", laptop.DisplayName);                                         // brand and model are null in ITMS: the name is used
            Assert.Equal("approved", laptop.WorkflowStatus); Assert.True(laptop.Approved); Assert.Equal("shipped", laptop.ShipmentStatus);
            Assert.False(laptop.CanTest); Assert.False(laptop.CanShip);
            Assert.Equal("This laptop has already been shipped.", laptop.CannotTestReason);
            var round = Assert.Single(laptop.Rounds);
            Assert.Equal(1, round.RoundNo); Assert.Equal("laptop_tool", round.Source); Assert.Equal("pass", round.InspectionResult); Assert.Equal("approved", round.Status);
            Assert.Equal("approved", round.QcDecision); Assert.NotEqual("", round.QcByName); Assert.NotEqual(round.QcByName, round.InspectedByName);   // approved by a different person
            // Times as the database writes them: an offset instead of "Z", and five or six digits after the second.
            Assert.NotNull(FinalTime.Parse(round.InspectedAt)); Assert.NotNull(FinalTime.Parse(round.QcAt));
            Assert.Equal(DateTimeKind.Utc, FinalTime.Parse(round.InspectedAt).Value.Kind);
            Assert.Equal(new DateTime(2026, 12, 21, 19, 44, 43, DateTimeKind.Utc), FinalTime.Parse(round.InspectedAt).Value.AddTicks(-(FinalTime.Parse(round.InspectedAt).Value.Ticks % TimeSpan.TicksPerSecond)));
            Assert.NotNull(laptop.Shipment); Assert.Equal(round.CheckId, laptop.Shipment.CheckId); Assert.NotNull(FinalTime.Parse(laptop.Shipment.ShippedAt));
            Assert.NotEqual("", laptop.Shipment.ShippedByName); Assert.NotEqual("", laptop.Shipment.TesterName);
            Assert.Equal(new[] { "Marked as shipped", "Final QC approved for Sale/Delivery", "Final Testing passed", "Sent to Final Testing" }, laptop.Timeline.Select(t => t.Title));
            Assert.All(laptop.Timeline, t => { Assert.NotNull(FinalTime.Parse(t.At)); Assert.NotEqual("", t.Actor); });
            Assert.Empty(laptop.Inspections);
            // The record the tool keeps follows it: the shipment ITMS lists for this round confirms a waiting one.
            var record = RealRecord(); record.SubmitState = FinalSendState.Confirmed; record.Shipment.State = FinalSendState.Unconfirmed; record.Shipment.OperatorName = "x";
            FinalTestingWorkflow.ApplyLaptop(record, laptop);
            Assert.True(record.Shipment.Confirmed); Assert.Equal(FinalStage.Shipped, record.CurrentStage);
        }

        [Fact]
        public async Task RealItms_WaitingForApproval_SubmitAndShipAnswers_AreRead()
        {
            var client = new FinalTestingClient(() => "https://itms.example.test", () => "k", new FakeItms()
                .Answer(HttpStatusCode.OK, RealAnswer("lookup-waiting-for-approval.json"))
                .Answer(HttpStatusCode.OK, RealAnswer("submit-confirmed.json"))
                .Answer(HttpStatusCode.OK, RealAnswer("submit-already-recorded.json"))
                .Answer(HttpStatusCode.OK, RealAnswer("ship-confirmed.json"))
                .Answer(HttpStatusCode.OK, RealAnswer("ship-already-recorded.json"))
                .Answer(HttpStatusCode.OK, RealAnswer("person-tester.json")));
            var waiting = (await client.LookupAsync("00000000-0000-4000-8000-000000000001", null, null)).Value.Matches.Single();
            Assert.Equal("pending_final_qc", waiting.WorkflowStatus); Assert.False(waiting.Approved); Assert.False(waiting.CanShip); Assert.Null(waiting.Shipment); Assert.Equal("not_shipped", waiting.ShipmentStatus);
            Assert.Equal("Final QC has not approved this laptop yet.", waiting.CannotShipReason);
            Assert.Equal("", waiting.Round.QcDecision); Assert.Equal("", waiting.Round.QcByName);        // null in ITMS until someone decides

            var submit = await client.SubmitAsync(RealRecord(), RealPerson);
            Assert.True(submit.Ok, submit.Message); Assert.False(submit.Value.AlreadyRecorded); Assert.Equal("final_qc", submit.Value.Next);
            Assert.Equal("pending_final_qc", submit.Value.Round.Status); Assert.Equal("00000000-0000-4000-8000-000000000003", submit.Value.Round.RecordId);
            Assert.Equal("92 percent", submit.Value.Round.ChecklistRemarks["battery"]); Assert.Equal(23, submit.Value.Round.Checklist.Count);
            Assert.Single(submit.Value.Laptop.Rounds);
            var again = await client.SubmitAsync(RealRecord(), RealPerson);
            Assert.True(again.Ok); Assert.True(again.Value.AlreadyRecorded); Assert.Equal(submit.Value.Round.CheckId, again.Value.Round.CheckId);

            var ship = await client.ShipAsync(RealRecord(), RealPerson);
            Assert.True(ship.Ok, ship.Message); Assert.False(ship.Value.AlreadyRecorded); Assert.False(ship.Value.Shipment.SaleUpdated); Assert.Equal("", ship.Value.Shipment.DeliveryStatus);
            Assert.NotEqual("", ship.Value.Shipment.ShipmentId); Assert.NotNull(FinalTime.Parse(ship.Value.Shipment.ShippedAt)); Assert.Equal("shipped", ship.Value.Laptop.ShipmentStatus);
            var shipAgain = await client.ShipAsync(RealRecord(), RealPerson);
            Assert.True(shipAgain.Value.AlreadyRecorded); Assert.Equal(ship.Value.Shipment.ShipmentId, shipAgain.Value.Shipment.ShipmentId);

            var person = await client.PersonAsync("sample.login", "123456");
            Assert.True(person.Ok); Assert.True(person.Value.CanTest); Assert.False(person.Value.CanShip); Assert.NotEqual("", person.Value.Id);
        }

        [Theory]
        [InlineData("unauthorized.json", 401, FinalCode.Unauthorized, "authorization")]
        [InlineData("person-not-recognised.json", 401, FinalCode.PersonNotRecognised, "personal code")]
        [InlineData("ship-not-approved.json", 409, FinalCode.NotApproved, "Final QC has not approved")]
        [InlineData("ship-not-permitted.json", 403, FinalCode.NotPermitted, "does not have the Shipment role")]
        [InlineData("submit-validation-error.json", 422, FinalCode.ValidationError, "Failed: Speakers")]
        public async Task RealItms_Refusals_AreNeverASuccess_AndSayWhy(string file, int status, string code, string words)
        {
            var client = new FinalTestingClient(() => "https://itms.example.test", () => "k", new FakeItms().Answer((HttpStatusCode)status, RealAnswer(file)));
            var reply = await client.ShipAsync(RealRecord(), RealPerson);
            Assert.False(reply.Ok); Assert.Null(reply.Value); Assert.False(reply.Unconfirmed);
            Assert.Equal(code, reply.Code); Assert.Equal(status, reply.HttpStatus);
            Assert.Contains(words, reply.Message);
        }
    }
}
