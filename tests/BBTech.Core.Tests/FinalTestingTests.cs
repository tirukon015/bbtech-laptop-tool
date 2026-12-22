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

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-final-tests-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        // ------------------------------------------------------------------ sample ITMS answers

        private static string Round(string status = "pending_final_qc", string recordId = null) =>
            "{\"check_id\":\"" + Check + "\",\"round_no\":2,\"status\":\"" + status + "\",\"status_label\":\"Pending Final QC\",\"source\":\"laptop_tool\",\"record_id\":" +
            (recordId == null ? "null" : "\"" + recordId + "\"") + ",\"inspection_result\":\"pass\",\"inspected_by_name\":\"Sample Tester\",\"inspected_at\":\"2026-12-22T08:00:00Z\"," +
            "\"notes\":null,\"issues\":null,\"checklist\":{\"identity\":\"pass\"},\"checklist_remarks\":{},\"qc_decision\":null,\"qc_by_name\":null,\"qc_at\":null,\"qc_notes\":null,\"return_stage\":null,\"closed_reason\":null}";

        private static string Laptop(string deviceId = Device, string stockId = "HPA28", string hwSerial = "5CD1234XYZ", bool sold = false, bool canShip = false, bool canTest = true,
            string cannotShip = "Final QC has not approved this laptop yet.", string round = null, string shipment = null, bool approved = false, bool? canRequestSold = null, string soldRequest = null) =>
            "{\"device_id\":" + (deviceId == null ? "null" : "\"" + deviceId + "\"") + ",\"stock_id\":\"" + stockId + "\",\"hw_serial\":" + (hwSerial == null ? "null" : "\"" + hwSerial + "\"") +
            ",\"device_name\":\"HP EliteBook 840 G8\",\"brand\":\"HP\",\"model\":\"EliteBook 840 G8\",\"stage\":\"Posted\",\"channel\":\"FC\"," +
            "\"sale\":{\"sold\":" + (sold ? "true" : "false") + ",\"delivery_status\":" + (sold ? "\"pending\"" : "null") + ",\"sold_at\":null}," +
            "\"final\":{\"workflow_status\":\"" + (approved ? "approved" : "pending_final_testing") + "\",\"workflow_label\":\"" + (approved ? "Approved for Sale/Delivery" : "Pending Final Testing") +
            "\",\"approved\":" + (approved ? "true" : "false") + ",\"round\":" + (round ?? "null") + "}," +
            "\"shipment\":" + (shipment ?? "null") + ",\"rounds\":[" + (round ?? "") + "]," +
            "\"inspections\":[{\"request_no\":1075,\"overall_result\":\"PASS\",\"tested_by\":\"Sample Employee A\",\"created_at\":\"2026-12-01T03:00:00Z\",\"decision\":\"create_new\",\"decision_label\":\"Registered as new\",\"decided_by_name\":\"Sample Reviewer\",\"decided_at\":\"2026-12-01T05:00:00Z\"}]," +
            "\"timeline\":[{\"at\":\"2026-12-01T05:00:00Z\",\"title\":\"Registered\",\"detail\":null,\"actor\":\"Sample Reviewer\"}]," +
            "\"can_test\":" + (canTest ? "true" : "false") + ",\"cannot_test_reason\":" + (canTest ? "null" : "\"The laptop is not at Final Testing.\"") +
            ",\"can_ship\":" + (canShip ? "true" : "false") + ",\"cannot_ship_reason\":" + (canShip ? "null" : "\"" + cannotShip + "\"") +
            (canRequestSold == null && soldRequest == null ? "" : ",\"can_request_sold\":" + (canRequestSold == true ? "true" : "false") + ",\"sold_request\":" + (soldRequest ?? "null")) + "}";

        private const string ChecklistJson =
            "[{\"key\":\"identity\",\"label\":\"Correct laptop and serial number\",\"group\":\"Identity and record\",\"allow_na\":false}," +
            "{\"key\":\"keyboard\",\"label\":\"Keyboard and touchpad\",\"group\":\"Keyboard and touchpad\",\"allow_na\":false}," +
            "{\"key\":\"camera\",\"label\":\"Camera\",\"group\":\"Sound and camera\",\"allow_na\":true}," +
            "{\"key\":\"hinge_torque\",\"label\":\"Hinge torque (new in ITMS)\",\"group\":\"Condition and packing\",\"allow_na\":false}]";

        /// <summary>A lookup answer of an ITMS that has the 2.16 update (it names its features).</summary>
        private static string LookupJson(params string[] laptops) => LookupJsonOf("[\"named_tester\",\"sold_request\"]", laptops);

        /// <param name="features">The JSON of "features"; null leaves the field out, as an ITMS without the update does.</param>
        private static string LookupJsonOf(string features, params string[] laptops) =>
            "{\"success\":true," + (features == null ? "" : "\"features\":" + features + ",") + "\"server_time\":\"2026-12-22T08:00:00Z\",\"final_qc_required\":true,\"checklist_version\":\"2\",\"checklist\":" + ChecklistJson +
            ",\"return_stages\":[\"Hardware Check\",\"Software Check\",\"QC Check\"],\"matches\":[" + string.Join(",", laptops) + "]}";

        private static string SubmitJson(string next = "final_qc", bool already = false, string laptop = null, string round = null) =>
            "{\"success\":true,\"already_recorded\":" + (already ? "true" : "false") + ",\"next\":\"" + next + "\",\"round\":" + (round ?? Round()) + ",\"laptop\":" + (laptop ?? Laptop(round: Round())) + "}";

        private static string ShipJson(bool already = false) =>
            "{\"success\":true,\"already_recorded\":" + (already ? "true" : "false") + ",\"shipment\":{\"shipment_id\":\"" + Shipment + "\",\"shipped_at\":\"2026-12-22T09:00:00Z\",\"shipped_by_name\":\"Sample Shipper\"," +
            "\"tester_name\":\"Sample Tester\",\"check_id\":\"" + Check + "\",\"sale_updated\":true,\"delivery_status\":\"shipped\"},\"laptop\":" + Laptop(sold: true) + "}";

        private static string Error(string code, string sentence) => "{\"success\":false,\"code\":\"" + code + "\",\"error\":\"" + sentence + "\"}";

        private static FinalLookup Parse(string lookupJson) => FinalLookup.From(LenientJson.ParseObject(lookupJson));
        private static List<ItmsLaptopRecord> Matches(params string[] laptops) => Parse(LookupJson(laptops)).Matches;

        /// <summary>An employee of the Hub's list. In the E-Commerce team unless said otherwise; <paramref name="typed"/> is what they typed to confirm.</summary>
        private static FinalPerson Tester(string id = "BBE-0001", bool ecommerce = true, string typed = "") => new FinalPerson
        {
            EmployeeId = id, EmployeeRef = "ref-" + id, Name = "Sample Tester", Role = "Technician",
            Departments = ecommerce ? new List<string> { "Hardware", "E-Commerce" } : new List<string> { "Hardware" }, ConfirmedName = typed,
        };
        private static FinalPerson Shipper(string id = "BBE-0002", bool ecommerce = true, string typed = "") => new FinalPerson
        {
            EmployeeId = id, EmployeeRef = "ref-" + id, Name = "Sample Shipper",
            Departments = ecommerce ? new List<string> { "E-Commerce" } : new List<string> { "QC" }, ConfirmedName = typed,
        };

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
            // Also when asked for a Mark as Sold request that ITMS does not take for this laptop.
            Assert.Throws<InvalidOperationException>(() => Workflow().Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.16.0", "PC", "USB", null, forSoldRequest: true));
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
        public void Suggestion_IsOffered_FromTheNewestResultOfEveryPart_AndAnEarlierResultIsNeverFilledIn()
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
            // The tester is the "person" object of the contract: an employee of the Hub's list. No login and no code.
            var tester = (Dictionary<string, object>)body["tester"];
            Assert.Equal(new[] { "confirmed_name", "departments", "ecommerce", "employee_id", "name", "role" }, tester.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("BBE-0001", tester["employee_id"]); Assert.Equal("Sample Tester", tester["name"]); Assert.Equal("Technician", tester["role"]);
            Assert.Equal(new object[] { "Hardware", "E-Commerce" }, ((List<object>)tester["departments"]).ToArray());
            Assert.Equal(true, tester["ecommerce"]); Assert.Equal("", tester["confirmed_name"]);
            string json = CanonicalJson.Write(body);
            Assert.DoesNotContain("\"login\"", json); Assert.DoesNotContain("\"code\"", json); Assert.DoesNotContain("ref-BBE-0001", json);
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

            // Outside the E-Commerce team: the typed name goes with it, trimmed, and "ecommerce" is false.
            tester = (Dictionary<string, object>)FinalRequests.Submit(r, Tester(ecommerce: false, typed: "  sample tester "))["tester"];
            Assert.Equal(false, tester["ecommerce"]); Assert.Equal("sample tester", tester["confirmed_name"]);
            Assert.Equal(new object[] { "Hardware" }, ((List<object>)tester["departments"]).ToArray());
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
            Assert.Equal(new[] { "confirmed_name", "departments", "ecommerce", "employee_id", "name", "role" }, op.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("BBE-0002", op["employee_id"]); Assert.Equal("Sample Shipper", op["name"]); Assert.Equal("", op["role"]); Assert.Equal(true, op["ecommerce"]);
            Assert.DoesNotContain("\"login\"", CanonicalJson.Write(body)); Assert.DoesNotContain("\"code\"", CanonicalJson.Write(body));

            // A round that was tested in ITMS has no Laptop Tool record: null, never this record's own id.
            r.MadeHere = false; r.RoundRecordId = ""; r.Shipment.Remarks = "";
            body = FinalRequests.Ship(r, Shipper());
            Assert.Null(body["record_id"]);
            Assert.Null(body["remarks"]);
        }

        [Fact]
        public async Task NobodySignsIn_SubmitAndShipCarryThePersonObject_AndNoLoginOrCodeIsSentOrSaved()
        {
            var w = Workflow();
            var r = Started(w, Laptop(sold: true));
            AnswerAllPass(r);
            var itms = new FakeItms()
                .Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", laptop: Laptop(sold: true, canShip: true, round: Round())))
                .Answer(HttpStatusCode.OK, ShipJson());
            var client = Client(itms);
            Assert.Null(w.ChooseTester(r, Tester()));
            Assert.True((await w.SubmitAsync(client, r)).Ok);                       // the tester named in the record
            var outside = Shipper(ecommerce: false, typed: "SAMPLE SHIPPER");       // not in the E-Commerce team: confirmed by the typed name
            Assert.NotNull(w.MarkShipped(r, outside, "Box 3"));
            Assert.True((await w.ShipAsync(client, r)).Ok);                         // the person named when it was marked

            // The "person" route of 2.15 is never called, and no request has a login or a code.
            Assert.Empty(itms.For("person"));
            Assert.Equal(2, itms.Calls.Count);
            Assert.All(itms.Calls, c => { Assert.DoesNotContain("\"login\"", c.Body); Assert.DoesNotContain("\"code\"", c.Body); Assert.Equal("sample-key", c.ApiKey); });
            var tester = (Dictionary<string, object>)itms.For("submit").Single().Json["tester"];
            Assert.Equal("BBE-0001", tester["employee_id"]); Assert.Equal("Sample Tester", tester["name"]); Assert.Equal(true, tester["ecommerce"]); Assert.Equal("", tester["confirmed_name"]);
            var op = (Dictionary<string, object>)itms.For("ship").Single().Json["operator"];
            Assert.Equal("BBE-0002", op["employee_id"]); Assert.Equal(false, op["ecommerce"]); Assert.Equal("SAMPLE SHIPPER", op["confirmed_name"]);
            Assert.Equal(new object[] { "QC" }, ((List<object>)op["departments"]).ToArray());

            // Nothing on the USB or in a log line holds the key or the address.
            var files = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            foreach (string f in files)
            {
                string text = File.ReadAllText(f);
                Assert.DoesNotContain("sample-key", text);
                Assert.DoesNotContain("localhost", text);
                Assert.DoesNotContain("\"login\"", text); Assert.DoesNotContain("\"code\"", text);
            }
            Assert.NotEmpty(_log);
            foreach (string line in _log) { Assert.DoesNotContain("sample-key", line); Assert.DoesNotContain("Sample Tester", line); Assert.DoesNotContain("Sample Shipper", line); }
            // The record names the tester and the person who shipped, with their departments and what was typed.
            var stored = w.Store.Find(r.RecordId);
            Assert.Equal("Sample Tester", stored.TesterName);
            Assert.Equal("BBE-0001", stored.TesterPersonId);
            Assert.Equal("ref-BBE-0001", stored.Tester.EmployeeRef);
            Assert.True(stored.Tester.Ecommerce);
            Assert.Equal("Sample Shipper", stored.Shipment.OperatorName);
            Assert.False(stored.Shipment.Operator.Ecommerce); Assert.Equal("SAMPLE SHIPPER", stored.Shipment.Operator.ConfirmedName); Assert.True(stored.Shipment.Operator.Confirmed);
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
        public async Task TheRefusalsOf216_AreSaidPlainly_AndAreNeverASuccess()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms()
                .Answer((HttpStatusCode)422, Error("TESTER_REQUIRED", "No person was given."))
                .Answer((HttpStatusCode)422, Error("TESTER_CONFIRMATION_REQUIRED", "The typed name is missing."))
                .Answer(HttpStatusCode.Conflict, Error("SOLD_REQUEST_NOT_ALLOWED", "The laptop is already Sold."))
                .Answer(HttpStatusCode.Unauthorized, Error("UNAUTHORIZED", "Bad API key."));
            var client = Client(itms);
            var required = await client.SubmitAsync(r, Tester());
            Assert.False(required.Ok); Assert.False(required.Unconfirmed); Assert.Equal(FinalCode.TesterRequired, required.Code); Assert.Contains("needs the name of the employee", required.Message);
            var confirm = await client.SubmitAsync(r, Tester());
            Assert.False(confirm.Ok); Assert.False(confirm.Unconfirmed); Assert.Equal(FinalCode.TesterConfirmationRequired, confirm.Code); Assert.Contains("type your full name", confirm.Message);
            r.SoldRequest = new FinalSoldRequestEvent { EventId = Guid.NewGuid().ToString("D"), RequestedBy = Tester(), RequestedAt = "2026-12-23T01:00:00.000Z" };
            var sold = await client.SoldRequestAsync(r);
            Assert.False(sold.Ok); Assert.False(sold.Unconfirmed); Assert.Equal(FinalCode.SoldRequestNotAllowed, sold.Code); Assert.Equal(409, sold.HttpStatus);
            Assert.Contains("does not take a Mark as Sold request", sold.Message); Assert.Contains("already Sold", sold.Message);
            var key = await client.SubmitAsync(r, Tester());
            Assert.Equal(FinalCode.Unauthorized, key.Code); Assert.Contains("USB's authorization", key.Message);
            // No sentence of this program asks for a login or a code any more.
            foreach (string code in new[] { FinalCode.TesterRequired, FinalCode.TesterConfirmationRequired, FinalCode.SoldRequestNotAllowed, FinalCode.NotPermitted, FinalCode.Unauthorized, FinalCode.ValidationError, "PERSON_NOT_RECOGNISED", "PERSON_LOCKED" })
            {
                string sentence = FinalCode.Sentence(code, 401, "");
                Assert.DoesNotContain("login", sentence, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("personal code", sentence, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("sign in", sentence, StringComparison.OrdinalIgnoreCase);
            }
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
            Assert.Equal("Final QC has not approved this laptop yet.", FinalTestingWorkflow.ShipBlocker(r, Shipper()));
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
        [InlineData(422, "TESTER_REQUIRED", "needs the name of the employee")]
        [InlineData(422, "TESTER_CONFIRMATION_REQUIRED", "typed name")]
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
            Assert.Null(w.MarkShipped(r, Shipper(), ""));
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
        public async Task Submit_UnconfirmedSending_IsRepeatedUnderTheNameItWasSentWith()
        {
            var w = Workflow(); var r = Started(w); AnswerAllPass(r);
            var itms = new FakeItms().Throw(new HttpRequestException("down")).Answer(HttpStatusCode.OK, SubmitJson(already: true));
            await w.SubmitAsync(Client(itms), r, Tester("BBE-0001"));
            Assert.Equal(FinalSendState.Unconfirmed, r.SubmitState);
            // ITMS may have the test: the tester can no longer be changed, and another name given now does not replace the one it was sent with.
            Assert.Contains("can no longer be changed", w.ChooseTester(r, Shipper("BBE-0009")));
            var again = await w.SubmitAsync(Client(itms), r, Shipper("BBE-0009"));
            Assert.True(again.Ok);
            Assert.Equal(2, itms.For("submit").Count());
            Assert.Single(itms.For("submit").Select(c => c.Body).Distinct());   // the same record, the same tester, byte for byte
            Assert.Equal("BBE-0001", ((Dictionary<string, object>)itms.For("submit").Last().Json["tester"])["employee_id"]);
            Assert.Equal("Sample Tester", w.Store.Find(r.RecordId).TesterName);
        }

        [Fact]
        public async Task Submit_IsNotSent_WhenTheRulesAreNotMet_OrNobodyIsNamed_OrTheNameWasNotConfirmed()
        {
            var w = Workflow(); var r = Started(w);
            var itms = new FakeItms();
            r.Result = FinalResult.Pass;   // nothing answered
            Assert.Contains("Passed needs every item", (await w.SubmitAsync(Client(itms), r, Tester())).Message);
            AnswerAllPass(r);
            // Nobody named: refused. The name is required.
            var nobody = await w.SubmitAsync(Client(itms), r, null);
            Assert.Equal(FinalCode.NotAllowedHere, nobody.Code); Assert.Contains("Choose the tester", nobody.Message); Assert.Contains("required", nobody.Message);
            Assert.Contains("Choose the tester", (await w.SubmitAsync(Client(itms), r, new FinalPerson { EmployeeId = "BBE-0001", Name = "  " })).Message);
            // Outside the E-Commerce team: without the typed name, or with another name, it is refused.
            foreach (string typed in new[] { "", "   ", "Sample", "Sample Tester Jr", "Someone Else" })
            {
                var refused = await w.SubmitAsync(Client(itms), r, Tester(ecommerce: false, typed: typed));
                Assert.False(refused.Ok); Assert.Equal(FinalCode.NotAllowedHere, refused.Code);
                Assert.Contains("is not in the E-Commerce team", refused.Message); Assert.Contains("must type their own full name", refused.Message);
                Assert.NotNull(w.ChooseTester(r, Tester(ecommerce: false, typed: typed)));   // and such a person is never saved as the tester
            }
            Assert.Null(r.Tester);
            Assert.Empty(itms.Calls);
            Assert.Equal(FinalSendState.None, r.SubmitState);

            // With their own name typed (capital letters and spaces around it do not matter) it is sent.
            itms.Answer(HttpStatusCode.OK, SubmitJson());
            var sent = await w.SubmitAsync(Client(itms), r, Tester(ecommerce: false, typed: "  sAMPLE tESTER "));
            Assert.True(sent.Ok, sent.Message);
            var tester = (Dictionary<string, object>)itms.For("submit").Single().Json["tester"];
            Assert.Equal(false, tester["ecommerce"]); Assert.Equal("sAMPLE tESTER", tester["confirmed_name"]); Assert.Equal("Sample Tester", tester["name"]);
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
            Assert.Null(w.MarkShipped(r, Shipper(), ""));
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
        public async Task MarkAsShipped_NeedsItmsToAllowIt_ANamedEmployee_AndALaptopId()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            // Nobody named: refused. No sign-in is asked for; the name comes from the employee list.
            Assert.Contains("Choose the person who ships the laptop", FinalTestingWorkflow.ShipBlocker(r, null));
            Assert.Null(w.MarkShipped(r, null, ""));
            // The same rule as for the tester: someone outside the E-Commerce team must have typed their own name.
            Assert.Contains("must type their own full name", FinalTestingWorkflow.ShipBlocker(r, Shipper(ecommerce: false)));
            Assert.Contains("must type their own full name", FinalTestingWorkflow.ShipBlocker(r, Shipper(ecommerce: false, typed: "Sample Tester")));
            Assert.Null(w.MarkShipped(r, Shipper(ecommerce: false), ""));
            Assert.Null(FinalTestingWorkflow.ShipBlocker(r, Shipper(ecommerce: false, typed: "sample shipper")));
            // The tester may ship too.
            Assert.Null(FinalTestingWorkflow.ShipBlocker(r, Tester()));

            r.CanShip = false; r.CannotShipReason = "Final QC has not approved this laptop yet.";
            Assert.Equal("Final QC has not approved this laptop yet.", FinalTestingWorkflow.ShipBlocker(r, Shipper()));
            Assert.Null(w.MarkShipped(r, Shipper(), ""));
            r.CanShip = true; r.DeviceId = "";
            Assert.Contains("not tied to an ITMS laptop ID", FinalTestingWorkflow.ShipBlocker(r, Shipper()));
            Assert.Null(w.MarkShipped(r, Shipper(), ""));
            Assert.False(r.Shipment.Marked);
        }

        [Fact]
        public async Task MarkAsShipped_MakesTheEventOnce_AndASecondClickNeverMakesASecondEvent()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            var first = w.MarkShipped(r, Shipper(), "Courier box 3");
            Assert.NotNull(first);
            Assert.True(Guid.TryParse(first.EventId, out _));
            var second = w.MarkShipped(r, Shipper(), "pressed again");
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
            Assert.Null(w.MarkShipped(r, Shipper(), "again"));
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
            var e = w.MarkShipped(r, Shipper(), "Box 3");
            itms.Answer(HttpStatusCode.InternalServerError, Error("SERVER_ERROR", "Busy.")).Throw(new HttpRequestException("down")).Answer(HttpStatusCode.OK, ShipJson(already: true));
            var client = Client(itms);
            for (int i = 0; i < 2; i++)
            {
                var failed = await w.ShipAsync(client, r, Shipper());
                Assert.False(failed.Ok); Assert.True(failed.Unconfirmed);
                Assert.Equal(FinalSendState.Unconfirmed, r.Shipment.State);
                Assert.NotEqual(FinalStage.Shipped, r.CurrentStage);
                Assert.Same(e, w.MarkShipped(r, Shipper(), "pressed again while waiting"));
                Assert.Equal(new[] { "ship" }, FinalTestingWorkflow.PendingOperations(r).ToArray());
                Assert.Equal(FinalSendState.Unconfirmed, w.Store.Find(r.RecordId).Shipment.State);
            }
            // While ITMS may have the event, it is sent again under the name it was sent with, whoever presses the button.
            var ok = await w.ShipAsync(client, r, Tester("BBE-0009"));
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
            w.MarkShipped(r, Shipper(), "");
            itms.Answer(HttpStatusCode.Conflict, Error("NOT_APPROVED", "Final QC has not approved round 2."));
            var reply = await w.ShipAsync(Client(itms), r, Shipper());
            Assert.False(reply.Ok); Assert.False(reply.Unconfirmed);
            Assert.Equal(FinalCode.NotApproved, reply.Code);
            Assert.Contains("Final QC has not approved this laptop in ITMS yet", reply.Message);
            Assert.Contains("Final QC has not approved round 2.", reply.Message);
            Assert.Equal(FinalSendState.Refused, r.Shipment.State);
            Assert.NotEqual(FinalStage.Shipped, r.CurrentStage);
            Assert.False(r.CanShip);
            Assert.Equal(reply.Message, FinalTestingWorkflow.ShipBlocker(r, Shipper()));
        }

        [Fact]
        public async Task Ship_WhileOneSendingIsOnItsWay_ASecondOneIsNotSent()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            w.MarkShipped(r, Shipper(), "");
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
            var r = w.StartShipmentOnly(lookup, identity, "5CD1234XYZ", null, "2.15.0", "PC", "USB");
            Assert.False(r.MadeHere);
            Assert.Equal(Check, r.CheckId);
            Assert.Equal(FinalStage.ReadyForShipment, r.CurrentStage);
            Assert.Empty(FinalTestingWorkflow.PendingOperations(r));
            var itms = new FakeItms().Answer(HttpStatusCode.OK, ShipJson());
            Assert.NotNull(w.MarkShipped(r, Shipper(), ""));
            var outcome = await w.UpdateExistingAsync(Client(itms), r, null, Shipper());
            Assert.True(outcome.AllConfirmed);
            Assert.Empty(itms.For("submit"));
            Assert.Null(itms.For("ship").Single().Json["record_id"]);   // the round was made in ITMS: no Laptop Tool record is named
            Assert.Equal(FinalStage.Shipped, r.CurrentStage);

            var notReady = Parse(LookupJson(Laptop(round: Round())));
            Assert.Throws<InvalidOperationException>(() => w.StartShipmentOnly(notReady, FinalIdentity.Evaluate(notReady.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.15.0", "PC", "USB"));
        }

        [Fact]
        public async Task CheckApproval_FindsAShipmentItmsAlreadyHas_ForThisRound()
        {
            var w = Workflow(); var itms = new FakeItms();
            var r = await ReadyToShip(w, itms);
            w.MarkShipped(r, Shipper(), "");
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
            var first = await w.UpdateExistingAsync(client, r, Tester(), Tester());
            Assert.False(first.AllConfirmed);
            Assert.Null(first.Ship);
            Assert.Contains("could not be reached", first.Message);
            Assert.Empty(itms.For("ship"));

            itms.Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", already: true, laptop: Laptop(sold: true, canShip: true, round: Round("approved"), approved: true)));
            Assert.True((await w.UpdateExistingAsync(client, r, Tester(), null)).AllConfirmed);
            Assert.NotNull(w.MarkShipped(r, Tester(), ""));
            itms.Answer(HttpStatusCode.OK, ShipJson());
            var done = await w.UpdateExistingAsync(client, r, Tester(), Tester());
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
                TesterName = "Sample Tester", TesterPersonId = "BBE-0001", Tester = Tester(ecommerce: false, typed: "Sample Tester"), TestedAt = "2026-12-22T08:30:00.000Z", ToolVersion = "2.15.0", Computer = "BENCH-PC", Usb = "BBT-USB-0012",
                SubmitState = FinalSendState.Confirmed, SubmitAttempts = 2, SubmitLastCode = "", SubmitLastAttemptAt = "2026-12-22T08:31:00.000Z",
                CheckId = Check, RoundNo = 2, RoundStatus = "pending_final_qc", RoundStatusLabel = "Pending Final QC", Next = "final_qc", AlreadyRecorded = true, ConfirmedAt = "2026-12-22T08:31:01.000Z",
                WorkflowStatus = "pending_final_qc", WorkflowLabel = "Pending Final QC", Approved = false, CanShip = true, CannotShipReason = "", QcDecision = "approved", QcByName = "Sample Approver", QcNotes = "ok",
                ItmsCheckedAt = "2026-12-22T08:40:00.000Z",
                Shipment = new FinalShipmentEvent
                {
                    EventId = Guid.NewGuid().ToString("D"), OperatorName = "Sample Shipper", OperatorPersonId = "BBE-0002", Operator = Shipper(), ShippedAt = "2026-12-22T09:00:00.000Z", Remarks = "Box 3",
                    State = FinalSendState.Confirmed, Attempts = 3, ItmsShipmentId = Shipment, ItmsShippedAt = "2026-12-22T09:00:02Z", ItmsShippedByName = "Sample Shipper",
                    SaleUpdated = true, DeliveryStatus = "shipped", AlreadyRecorded = true, ConfirmedAt = "2026-12-22T09:00:03.000Z",
                },
            };
            r.SoldRequest = new FinalSoldRequestEvent
            {
                EventId = Guid.NewGuid().ToString("D"), RequestedBy = Tester(), RequestedAt = "2026-12-22T08:00:00.000Z", Note = "customer waits", State = FinalSendState.Confirmed, Attempts = 2,
                LastAttemptAt = "2026-12-22T08:00:05.000Z", ItmsRequestId = "5d5d5d5d-33cc-4c6b-8e21-000000000003", ItmsStatus = "done", ItmsRequestedByName = "Sample Tester",
                ItmsRequestedAt = "2026-12-22T08:00:06Z", AlreadyRequested = true, ConfirmedAt = "2026-12-22T08:00:07.000Z",
            };
            r.Answers["keyboard"] = "fail"; r.Answers["camera"] = "na"; r.Remarks["keyboard"] = "F5"; r.AnswerSources["keyboard"] = "test";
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
            Assert.Equal("Sample Tester", back.Tester.ConfirmedName); Assert.False(back.Tester.Ecommerce); Assert.Equal(new[] { "Hardware" }, back.Tester.Departments.ToArray());
            Assert.Equal("ref-BBE-0002", back.Shipment.Operator.EmployeeRef);
            Assert.Equal(r.SoldRequest.EventId, back.SoldRequest.EventId); Assert.Equal("done", back.SoldRequest.ItmsStatus); Assert.Equal("BBE-0001", back.SoldRequest.RequestedBy.EmployeeId);
            Assert.Equal("test", back.AnswerSources["keyboard"]);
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

        // ================================================================== 2.16: employees by name, the E-Commerce rule, the Mark as Sold request

        [Theory]
        [InlineData("E-Commerce", true)]
        [InlineData("e-commerce", true)]
        [InlineData("E Commerce", true)]
        [InlineData("ECOMMERCE", true)]
        [InlineData("  e - Commerce ", true)]
        [InlineData("Ecommerce", true)]
        [InlineData("Commerce", false)]
        [InlineData("E-Commerce Support", false)]
        [InlineData("Hardware", false)]
        [InlineData("", false)]
        public void TheEcommerceRule_ComparesTheDepartmentName_IgnoringCapitalsHyphensAndSpaces(string department, bool expected)
        {
            Assert.Equal(expected, FinalPerson.IsEcommerce(new[] { "QC", department }));
            Assert.Equal(expected, new FinalPerson { Name = "Sample Tester", Departments = new List<string> { department } }.Ecommerce);
            Assert.False(FinalPerson.IsEcommerce(null));
            Assert.False(FinalPerson.IsEcommerce(new string[0]));
        }

        [Theory]
        [InlineData("Sample Tester", "Sample Tester", true)]
        [InlineData("Sample Tester", "  sample tester  ", true)]
        [InlineData("Sample Tester", "SAMPLE TESTER", true)]
        [InlineData("  Sample Tester ", "Sample Tester", true)]
        [InlineData("Sample Tester", "Sample", false)]
        [InlineData("Sample Tester", "SampleTester", false)]
        [InlineData("Sample Tester", "Sample  Tester", false)]
        [InlineData("Sample Tester", "Sample Tester 2", false)]
        [InlineData("Sample Tester", "", false)]
        [InlineData("Sample Tester", "   ", false)]
        [InlineData("Sample Tester", null, false)]
        [InlineData("", "", false)]
        public void TheTypedName_MustBeTheChosenEmployeesName_IgnoringCapitalsAndSpacesAroundIt(string name, string typed, bool expected)
        {
            Assert.Equal(expected, FinalPerson.NameMatches(name, typed));
            // Outside the E-Commerce team the person counts only with the typed name; inside the team nothing is typed.
            Assert.Equal(expected, new FinalPerson { Name = name, Departments = new List<string> { "Hardware" }, ConfirmedName = typed }.Confirmed);
            Assert.Equal(name.Trim().Length > 0, new FinalPerson { Name = name, Departments = new List<string> { "E-Commerce" }, ConfirmedName = typed }.Confirmed);
        }

        [Fact]
        public void ThePerson_IsTheEmployeeOfTheHubsList_WithItsDepartmentNames()
        {
            var directory = new StaffDirectory
            {
                Departments = { new DirectoryDepartment { Code = "HW", Name = "Hardware" }, new DirectoryDepartment { Code = "ECOM", Name = "E-Commerce" }, new DirectoryDepartment { Code = "QC", Name = "QC" } },
                Employees =
                {
                    new DirectoryEmployee { EmployeeId = "BBE-0001", Ref = "ref-1", Name = " Sample Tester ", Departments = { "HW", "ECOM" } },
                    new DirectoryEmployee { EmployeeId = "BBE-0002", Ref = "ref-2", Name = "Sample Employee B", Departments = { "QC", "GONE" } },
                },
            };
            // In the E-Commerce team: the name alone. Whatever was typed is not sent.
            var inTeam = FinalPerson.From(directory.Employees[0], directory, "anything");
            Assert.True(inTeam.Ecommerce); Assert.True(inTeam.Confirmed); Assert.Equal("", inTeam.ConfirmedName);
            Assert.Equal("Sample Tester (Hardware, E-Commerce)", inTeam.Display);
            Assert.Null(FinalPerson.Problem(inTeam, FinalTestingWorkflow.TesterWords));
            var request = inTeam.ToRequest();
            Assert.Equal(new[] { "confirmed_name", "departments", "ecommerce", "employee_id", "name", "role" }, request.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("BBE-0001", request["employee_id"]); Assert.Equal("Sample Tester", request["name"]); Assert.Equal("", request["role"]);
            Assert.Equal(new object[] { "Hardware", "E-Commerce" }, ((List<object>)request["departments"]).ToArray());   // the names of the Hub's list, not its codes
            Assert.Equal(true, request["ecommerce"]); Assert.Equal("", request["confirmed_name"]);

            // In another team: not confirmed until their own name was typed. A department the list no longer names is sent as it is.
            var outside = FinalPerson.From(directory.Employees[1], directory);
            Assert.False(outside.Ecommerce); Assert.False(outside.Confirmed);
            Assert.Equal(new[] { "QC", "GONE" }, outside.Departments.ToArray());
            Assert.Contains("Sample Employee B is not in the E-Commerce team", FinalPerson.Problem(outside, FinalTestingWorkflow.TesterWords));
            Assert.False(FinalPerson.From(directory.Employees[1], directory, "Sample Tester").Confirmed);   // somebody else's name
            var confirmed = FinalPerson.From(directory.Employees[1], directory, " sample employee b ");
            Assert.True(confirmed.Confirmed);
            Assert.Equal(false, confirmed.ToRequest()["ecommerce"]); Assert.Equal("sample employee b", confirmed.ToRequest()["confirmed_name"]);

            // Kept on the USB and read back the same; the Hub's own reference is kept there and never sent to ITMS.
            var back = FinalPerson.FromMap(LenientJson.ParseObject(CanonicalJson.Write(confirmed.ToMap())));
            Assert.Equal("ref-2", back.EmployeeRef); Assert.Equal("sample employee b", back.ConfirmedName); Assert.True(back.Confirmed); Assert.True(back.SameAs(confirmed));
            Assert.False(confirmed.ToRequest().ContainsKey("employee_ref"));
            Assert.Null(FinalPerson.From(null, directory)); Assert.Null(FinalPerson.FromMap(null));
            Assert.Contains("Choose the tester", FinalPerson.Problem(null, FinalTestingWorkflow.TesterWords));
        }

        [Fact]
        public void TheFeaturesOfItms_AreRead_AndWithoutNamedTesterNothingIsStartedOrSent()
        {
            const string sentence = "This ITMS website does not have the Final Testing update for employee names yet. Ask the administrator to update ITMS.";
            Assert.Equal(sentence, FinalCode.NamedTesterMissingSentence);

            var updated = Parse(LookupJson(Laptop()));
            Assert.Equal(new[] { "named_tester", "sold_request" }, updated.Features.ToArray());
            Assert.True(updated.NamedTester); Assert.True(updated.SoldRequests);
            var namesOnly = Parse(LookupJsonOf("[\"named_tester\"]", Laptop()));
            Assert.True(namesOnly.NamedTester); Assert.False(namesOnly.SoldRequests);

            var w = Workflow();
            foreach (string features in new[] { null, "[]", "[\"sold_request\"]", "[\"something_else\"]", "null", "\"named_tester\"" })
            {
                var old = Parse(LookupJsonOf(features, Laptop(canShip: true, approved: true, round: Round("approved"))));
                Assert.False(old.NamedTester, features); Assert.False(old.SoldRequests, features);
                var identity = FinalIdentity.Evaluate(old.Matches, "5CD1234XYZ");
                Assert.True(identity.Accepted);
                Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => w.Start(old, identity, "5CD1234XYZ", null, "2.16.0", "PC", "USB")).Message);
                Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => w.Start(old, identity, "5CD1234XYZ", null, "2.16.0", "PC", "USB", null, forSoldRequest: true)).Message);
                Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => w.StartShipmentOnly(old, identity, "5CD1234XYZ", null, "2.16.0", "PC", "USB")).Message);
            }
            Assert.Empty(w.Store.All());   // nothing was made for an ITMS that was not updated

            // A record started against an updated ITMS is not sent when ITMS no longer names the feature at sending time.
            var r = Started(w); AnswerAllPass(r);
            string refused = w.RefreshBeforeSubmit(r, Parse(LookupJsonOf(null, Laptop())));
            Assert.StartsWith(sentence, refused); Assert.Contains("Nothing was sent", refused);
            Assert.Null(w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop()))));
            Assert.DoesNotContain("sign in", sentence, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("login", sentence, StringComparison.OrdinalIgnoreCase);
        }

        private const string SoldRequestId = "5d5d5d5d-33cc-4c6b-8e21-000000000003";

        private static string SoldRequestOf(string status = "open", string by = "Sample Tester") =>
            "{\"id\":\"" + SoldRequestId + "\",\"status\":\"" + status + "\",\"requested_by_name\":\"" + by + "\",\"requested_at\":\"2026-12-23T01:00:05Z\"}";

        private static string SoldJson(bool already = false, string laptop = null) =>
            "{\"success\":true,\"already_requested\":" + (already ? "true" : "false") + ",\"request\":" + SoldRequestOf() + ",\"laptop\":" + (laptop ?? Laptop(canRequestSold: false, soldRequest: SoldRequestOf())) + "}";

        /// <summary>A laptop that is not Sold yet: ITMS does not let it be tested, and takes a Mark as Sold request.</summary>
        private static string NotSold() => Laptop(canTest: false, canRequestSold: true);

        private FinalTestingRecord StartedForSoldRequest(FinalTestingWorkflow w)
        {
            var lookup = Parse(LookupJson(NotSold()));
            return w.Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.16.0", "BENCH-PC", "BBT-USB-0012", null, forSoldRequest: true);
        }

        [Fact]
        public void Lookup_ReadsWhetherMarkAsSoldCanBeRequested_AndARequestThatIsOpen()
        {
            var notSold = Assert.Single(Matches(NotSold()));
            Assert.False(notSold.CanTest); Assert.True(notSold.CanRequestSold); Assert.Null(notSold.SoldRequest);
            var open = Assert.Single(Matches(Laptop(canRequestSold: false, soldRequest: SoldRequestOf("open", "Sample Employee B"))));
            Assert.True(open.CanTest); Assert.False(open.CanRequestSold);
            Assert.Equal(SoldRequestId, open.SoldRequest.Id); Assert.Equal("open", open.SoldRequest.Status); Assert.True(open.SoldRequest.Open);
            Assert.Equal("Sample Employee B", open.SoldRequest.RequestedByName); Assert.NotNull(FinalTime.Parse(open.SoldRequest.RequestedAt));
            Assert.False(Assert.Single(Matches(Laptop(soldRequest: SoldRequestOf("done")))).SoldRequest.Open);
            // An answer of before 2.16 has neither field: nothing can be requested.
            var before = Assert.Single(Matches(Laptop(canTest: false)));
            Assert.False(before.CanRequestSold); Assert.Null(before.SoldRequest);
            // Who tested a round, and whether that employee was outside the E-Commerce team.
            var round = FinalRound.From(LenientJson.ParseObject(Round().Replace("\"notes\":null", "\"tester_outside_team\":true,\"notes\":null")));
            Assert.Equal("Sample Tester", round.InspectedByName); Assert.True(round.TesterOutsideTeam);
            Assert.False(FinalRound.From(LenientJson.ParseObject(Round())).TesterOutsideTeam);

            // A request that is open in ITMS is shown on the record that is started for the laptop, with who asked and when.
            var w = Workflow();
            var lookup = Parse(LookupJson(Laptop(canRequestSold: false, soldRequest: SoldRequestOf("open", "Sample Employee B"))));
            var r = w.Start(lookup, FinalIdentity.Evaluate(lookup.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.16.0", "PC", "USB");
            Assert.True(r.SoldRequest.OpenInItms); Assert.False(r.SoldRequest.Marked); Assert.False(r.SoldRequest.Waiting);
            Assert.StartsWith("Mark as Sold was requested by Sample Employee B on ", r.SoldRequest.Line);
            Assert.Empty(FinalTestingWorkflow.SubmitProblems(r).Where(p => p.Contains("Mark as Sold")));
        }

        [Fact]
        public void TheSoldRequest_NeedsItmsToTakeIt_AndANamedEmployee_AndIsMadeOnce()
        {
            var w = Workflow();
            // ITMS does not name the "sold_request" feature, or does not take a request for this laptop: no record is made for it.
            var noFeature = Parse(LookupJsonOf("[\"named_tester\"]", NotSold()));
            Assert.Contains("not at Final Testing", Assert.Throws<InvalidOperationException>(() => w.Start(noFeature, FinalIdentity.Evaluate(noFeature.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.16.0", "PC", "USB", null, forSoldRequest: true)).Message);
            var notAsked = Parse(LookupJson(NotSold()));
            Assert.Throws<InvalidOperationException>(() => w.Start(notAsked, FinalIdentity.Evaluate(notAsked.Matches, "5CD1234XYZ"), "5CD1234XYZ", null, "2.16.0", "PC", "USB"));   // not without asking for the request
            Assert.Empty(w.Store.All());

            var r = StartedForSoldRequest(w);
            Assert.True(r.MadeHere); Assert.False(r.SoldRequest.Marked);
            // Nobody named, or somebody outside the E-Commerce team who did not type their name: no request.
            Assert.Contains("Choose the person who asks for Mark as Sold", FinalTestingWorkflow.SoldRequestBlocker(r, null));
            Assert.Null(w.MarkSoldRequest(r, null));
            Assert.Contains("must type their own full name", FinalTestingWorkflow.SoldRequestBlocker(r, Tester(ecommerce: false)));
            Assert.Null(w.MarkSoldRequest(r, Tester(ecommerce: false, typed: "Someone Else")));
            Assert.False(r.SoldRequest.Marked);

            var first = w.MarkSoldRequest(r, Tester(ecommerce: false, typed: "sample tester"), "  customer is waiting ");
            Assert.NotNull(first);
            Assert.True(Guid.TryParse(first.EventId, out _)); Assert.Equal("customer is waiting", first.Note); Assert.True(r.SoldRequest.Waiting);
            Assert.Equal(first.EventId, w.Store.Find(r.RecordId).SoldRequest.EventId);   // saved before anything is sent
            // A second click makes no second request.
            var second = w.MarkSoldRequest(r, Tester(ecommerce: false, typed: "sample tester"), "pressed again");
            Assert.Same(first, second); Assert.Equal(first.EventId, r.SoldRequest.EventId); Assert.Equal("customer is waiting", second.Note);

            var body = FinalRequests.SoldRequest(r);
            Assert.Equal(new[] { "device_id", "event_id", "hw_serial", "note", "requested_by", "stock_id" }, body.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal(first.EventId, body["event_id"]); Assert.Equal(Device, body["device_id"]); Assert.Equal("HPA28", body["stock_id"]); Assert.Equal("5CD1234XYZ", body["hw_serial"]);
            Assert.Equal("customer is waiting", body["note"]);
            var by = (Dictionary<string, object>)body["requested_by"];
            Assert.Equal(new[] { "confirmed_name", "departments", "ecommerce", "employee_id", "name", "role" }, by.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("BBE-0001", by["employee_id"]); Assert.Equal("Sample Tester", by["name"]); Assert.Equal(false, by["ecommerce"]); Assert.Equal("sample tester", by["confirmed_name"]);
            r.SoldRequest.Note = "";
            Assert.Equal("", FinalRequests.SoldRequest(r)["note"]);   // an empty text, never a missing field
            Assert.Throws<ArgumentException>(() => FinalRequests.SoldRequest(Started(Workflow())));   // no request in the record

            // While the request waits, the Final Testing itself is not sent.
            Assert.Contains("Mark as Sold request", Assert.Single(FinalTestingWorkflow.SubmitProblems(r)));
        }

        [Fact]
        public async Task TheSoldRequest_Sent_IsConfirmedOnlyByItms_AndThenFinalTestingGoesOn()
        {
            var w = Workflow(); var r = StartedForSoldRequest(w);
            var itms = new FakeItms().Answer(HttpStatusCode.OK, SoldJson());
            var nothing = await w.RequestSoldAsync(Client(itms), r);
            Assert.False(nothing.Ok); Assert.Contains("No Mark as Sold request was made", nothing.Message); Assert.Empty(itms.Calls);

            var e = w.MarkSoldRequest(r, Tester());
            var reply = await w.RequestSoldAsync(Client(itms), r);
            Assert.True(reply.Ok, reply.Message);
            Assert.False(reply.Value.AlreadyRequested); Assert.Equal(SoldRequestId, reply.Value.Request.Id); Assert.True(reply.Value.Laptop.CanTest);
            var call = Assert.Single(itms.Calls);
            Assert.EndsWith("/api/devices/final-testing/sold-request", call.Url); Assert.Equal("sample-key", call.ApiKey);
            Assert.Equal(e.EventId, call.Json["event_id"]); Assert.Equal("", call.Json["note"]);
            Assert.Equal("BBE-0001", ((Dictionary<string, object>)call.Json["requested_by"])["employee_id"]);
            Assert.DoesNotContain("\"login\"", call.Body); Assert.DoesNotContain("\"code\"", call.Body);

            Assert.True(r.SoldRequest.Confirmed); Assert.False(r.SoldRequest.Waiting); Assert.True(r.SoldRequest.OpenInItms);
            Assert.Equal(SoldRequestId, r.SoldRequest.ItmsRequestId); Assert.Equal("Sample Tester", r.SoldRequest.ItmsRequestedByName); Assert.NotEqual("", r.SoldRequest.ConfirmedAt);
            Assert.StartsWith("Mark as Sold was requested by Sample Tester on ", r.SoldRequest.Line);
            Assert.False(r.Sold);   // the request never marks the laptop Sold: ITMS staff do that
            var stored = w.Store.Find(r.RecordId);
            Assert.True(stored.SoldRequest.Confirmed); Assert.Equal(e.EventId, stored.SoldRequest.EventId); Assert.False(stored.HasPending);

            // Not a second time: ITMS has it.
            Assert.Null(w.MarkSoldRequest(r, Tester()));
            Assert.False((await w.RequestSoldAsync(Client(itms), r)).Ok);
            Assert.Single(itms.Calls);

            // Final Testing goes on with the same record: the lookup that follows allows the test and brings the checklist.
            Assert.Null(w.RefreshBeforeSubmit(r, Parse(LookupJson(Laptop(canRequestSold: false, soldRequest: SoldRequestOf())))));
            Assert.Null(w.ChooseTester(r, Tester()));
            AnswerAllPass(r);
            itms.Answer(HttpStatusCode.OK, SubmitJson());
            Assert.True((await w.SubmitAsync(Client(itms), r)).Ok);
            Assert.Equal(r.RecordId, itms.For("submit").Single().Json["record_id"]);
        }

        [Fact]
        public async Task TheSoldRequest_FailedOrUnanswered_IsNotShownAsRequested_AndIsSentAgainWithTheSameId()
        {
            var w = Workflow(); var r = StartedForSoldRequest(w);
            var e = w.MarkSoldRequest(r, Tester(), "Box 3");
            var itms = new FakeItms()
                .Answer(HttpStatusCode.InternalServerError, Error("SERVER_ERROR", "Busy."))
                .Throw(new HttpRequestException("down"))
                .Answer(HttpStatusCode.OK, "{\"success\":true,\"already_requested\":false}")   // an answer without the request: not a confirmation
                .Answer(HttpStatusCode.OK, SoldJson(already: true));
            var client = Client(itms);
            for (int i = 0; i < 3; i++)
            {
                var failed = await w.RequestSoldAsync(client, r);
                Assert.False(failed.Ok); Assert.True(failed.Unconfirmed);
                Assert.Equal(FinalSendState.Unconfirmed, r.SoldRequest.State); Assert.True(r.SoldRequest.Waiting); Assert.False(r.SoldRequest.OpenInItms);
                Assert.Equal(FinalSendState.Unconfirmed, w.Store.Find(r.RecordId).SoldRequest.State);
                Assert.True(w.Store.Find(r.RecordId).HasPending);
                // ITMS may have it: pressing again, also as someone else, makes no other request and names no other person.
                Assert.Same(e, w.MarkSoldRequest(r, Shipper(), "pressed again while waiting"));
                Assert.Equal("BBE-0001", r.SoldRequest.RequestedBy.EmployeeId);
            }
            var ok = await w.RequestSoldAsync(client, r);
            Assert.True(ok.Ok);
            Assert.True(ok.Value.AlreadyRequested); Assert.True(r.SoldRequest.AlreadyRequested);   // ITMS had an earlier sending: the same request, not a second one
            Assert.True(r.SoldRequest.Confirmed); Assert.Equal(4, r.SoldRequest.Attempts);
            Assert.Equal(4, itms.For("sold-request").Count());
            Assert.Single(itms.For("sold-request").Select(c => c.Body).Distinct());   // byte for byte the same every time
            Assert.All(itms.For("sold-request"), c => Assert.Equal(e.EventId, c.Json["event_id"]));
        }

        [Fact]
        public async Task TheSoldRequest_Refused_SaysWhy_AndCanBeAskedAgainByAnotherEmployee_WithTheSameId()
        {
            var w = Workflow(); var r = StartedForSoldRequest(w);
            var e = w.MarkSoldRequest(r, Tester(ecommerce: false, typed: "Sample Tester"));
            var itms = new FakeItms()
                .Answer((HttpStatusCode)422, Error("TESTER_CONFIRMATION_REQUIRED", "The typed name does not match."))
                .Answer(HttpStatusCode.Conflict, Error("SOLD_REQUEST_NOT_ALLOWED", "This laptop is already marked as Sold."));
            var refused = await w.RequestSoldAsync(Client(itms), r);
            Assert.False(refused.Ok); Assert.False(refused.Unconfirmed); Assert.Equal(FinalCode.TesterConfirmationRequired, refused.Code);
            Assert.Equal(FinalSendState.Refused, r.SoldRequest.State); Assert.True(r.SoldRequest.Waiting); Assert.Equal(refused.Message, r.SoldRequest.LastMessage);
            // ITMS recorded nothing: another employee may be named for the same request.
            Assert.Same(e, w.MarkSoldRequest(r, Shipper()));
            Assert.Equal("BBE-0002", r.SoldRequest.RequestedBy.EmployeeId);
            var notAllowed = await w.RequestSoldAsync(Client(itms), r);
            Assert.Equal(FinalCode.SoldRequestNotAllowed, notAllowed.Code); Assert.False(notAllowed.Unconfirmed);
            Assert.Contains("already marked as Sold", notAllowed.Message);
            Assert.Equal(new[] { e.EventId, e.EventId }, itms.For("sold-request").Select(c => (string)c.Json["event_id"]).ToArray());
            Assert.Equal("BBE-0002", ((Dictionary<string, object>)itms.For("sold-request").Last().Json["requested_by"])["employee_id"]);
            Assert.False(r.SoldRequest.Confirmed);
        }

        // ================================================================== 2.16: the tests run inside Final Testing

        private static readonly DateTime FinalStart = new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);

        [Fact]
        public void TheTestsOfFinalTesting_AreTheNormalTestScreens_AndEveryOneExists()
        {
            foreach (string id in FinalChecklistMap.RunnableTests)
            {
                Assert.True(Enum.TryParse(id, out BBTech.Core.Testing.HardwareTest _), id + " is not a test of this program");
                Assert.True(BBTech.Core.Testing.LifecycleEvents.IsPlainTest(id), id);
            }
            Assert.Equal(FinalChecklistMap.RunnableTests.Count, FinalChecklistMap.RunnableTests.Distinct().Count());
            Assert.Equal(new[] { "Keyboard", "Touchpad" }, FinalChecklistMap.TestsFor("keyboard").ToArray());
            Assert.Equal(new[] { "Keyboard" }, FinalChecklistMap.TestsFor("keyboard_keys").ToArray());
            Assert.Equal(new[] { "Display" }, FinalChecklistMap.TestsFor("screen").ToArray());
            Assert.Equal(new[] { "Storage" }, FinalChecklistMap.TestsFor("ssd_health").ToArray());
            Assert.Equal(new[] { "Battery" }, FinalChecklistMap.TestsFor("battery").ToArray());
            // Items no test screen stands for are answered by hand.
            Assert.Empty(FinalChecklistMap.TestsFor("identity")); Assert.Empty(FinalChecklistMap.TestsFor("packaging")); Assert.Empty(FinalChecklistMap.TestsFor("hinge_torque"));
            Assert.Empty(FinalChecklistMap.TestsFor("windows_activation")); Assert.Empty(FinalChecklistMap.TestsFor("charger"));
            Assert.Equal(new[] { "keyboard", "keyboard_keys" }, FinalChecklistMap.KeysFor("Keyboard").OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Empty(FinalChecklistMap.KeysFor("Ram"));
            // Every test a checklist item can be run with is offered on the screen.
            foreach (string key in FinalChecklistMap.Table.Keys) Assert.All(FinalChecklistMap.TestsFor(key), id => Assert.Contains(id, FinalChecklistMap.RunnableTests));
        }

        [Fact]
        public void ATestRunInsideFinalTesting_FillsInItsChecklistItem_AndTheTesterCanStillChangeIt()
        {
            var w = Workflow();
            var earlier = new[] { Test("Camera", "PASS", 3), Test("Keyboard", "PASS", 4), Test("Touchpad", "PASS", 5) };   // 09:03-09:05, before this Final Testing
            var r = Started(w, history: earlier);
            // What an earlier inspection found fills in nothing.
            Assert.Empty(FinalChecklistMap.Prefill(r, earlier, FinalStart));
            Assert.Empty(r.Answers); Assert.Empty(r.AnswerSources);

            var history = earlier.ToList();
            history.Add(Test("Camera", "PASS", 31, "Sample Tester"));
            Assert.Equal(new[] { "camera" }, FinalChecklistMap.Prefill(r, history, FinalStart, "Camera").ToArray());
            Assert.Equal("pass", r.Answers["camera"]); Assert.Equal("test", r.AnswerSources["camera"]);
            // "keyboard" is keyboard and touchpad together: the keyboard alone, run now, is not a pass yet.
            history.Add(Test("Keyboard", "PASS", 32, "Sample Tester"));
            Assert.Empty(FinalChecklistMap.Prefill(r, history, FinalStart, "Keyboard"));
            Assert.False(r.Answers.ContainsKey("keyboard"));
            history.Add(Test("Touchpad", "FAIL", 33, "Sample Tester"));
            Assert.Equal(new[] { "keyboard" }, FinalChecklistMap.Prefill(r, history, FinalStart, "Touchpad").ToArray());
            Assert.Equal("fail", r.Answers["keyboard"]);
            // Run again and passed: the newest result counts.
            history.Add(Test("Touchpad", "PASS", 34, "Sample Tester"));
            Assert.Equal(new[] { "keyboard" }, FinalChecklistMap.Prefill(r, history, FinalStart, "Touchpad").ToArray());
            Assert.Equal("pass", r.Answers["keyboard"]);

            // The tester changes an answer by hand: drawing the screen again does not put the test's answer back ...
            r.Answers["camera"] = "fail"; FinalChecklistMap.AnsweredByHand(r, "camera");
            Assert.Empty(FinalChecklistMap.Prefill(r, history, FinalStart));
            Assert.Equal("fail", r.Answers["camera"]); Assert.False(r.AnswerSources.ContainsKey("camera"));
            // ... only running that test again does.
            history.Add(Test("Camera", "PASS", 40, "Sample Tester"));
            Assert.Equal(new[] { "camera" }, FinalChecklistMap.Prefill(r, history, FinalStart, "Camera").ToArray());
            Assert.Equal("pass", r.Answers["camera"]);

            // A warning or a skipped test is no answer: it takes back the one a run had filled in, and never one chosen by hand.
            history.Add(Test("Camera", "WARNING", 41, "Sample Tester"));
            Assert.Equal(new[] { "camera" }, FinalChecklistMap.Prefill(r, history, FinalStart, "Camera").ToArray());
            Assert.False(r.Answers.ContainsKey("camera")); Assert.False(r.AnswerSources.ContainsKey("camera"));
            r.Answers["camera"] = "na"; FinalChecklistMap.AnsweredByHand(r, "camera");
            history.Add(Test("Camera", "SKIPPED", 42, "Sample Tester"));
            Assert.Empty(FinalChecklistMap.Prefill(r, history, FinalStart, "Camera"));
            Assert.Equal("na", r.Answers["camera"]);
            // Items without a test are never touched, and the checklist keys are ITMS's own.
            Assert.False(r.Answers.ContainsKey("identity")); Assert.False(r.Answers.ContainsKey("hinge_torque"));
            Assert.Equal(new[] { "identity", "keyboard", "camera", "hinge_torque" }, r.Checklist.Select(i => i.Key).ToArray());

            // Once it was sent, nothing is filled in any more.
            r.SubmitState = FinalSendState.Confirmed;
            history.Add(Test("Camera", "FAIL", 50, "Sample Tester"));
            Assert.Empty(FinalChecklistMap.Prefill(r, history, FinalStart, "Camera"));
            Assert.Equal("na", r.Answers["camera"]);
        }

        [Fact]
        public void TheResultsSentToItms_AreTheTestsRunInsideThisFinalTesting_WithTheEarlierOnesOfMappedItems()
        {
            var items = Parse(LookupJson(Laptop())).Checklist;
            var history = new[]
            {
                Test("Camera", "PASS", 3), Test("Touchpad", "PASS", 5),                 // earlier inspection
                Test("Camera", "FAIL", 31, "Sample Tester"), Test("Camera", "PASS", 35, "Sample Tester"),
                Test("Ram", "PASS", 36, "Sample Tester"),                                // a test no checklist item uses: still part of the record
                Test("Keyboard", "WARNING", 37, "Sample Tester"),
            };
            var results = FinalChecklistMap.Results(items, history, FinalStart);
            Assert.Equal(new[] { "Camera", "Keyboard", "Ram", "Touchpad" }, results.Select(e => e.TestId).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            var camera = results.Single(e => e.TestId == "Camera");
            Assert.Equal("PASS", camera.Status); Assert.Equal(new DateTime(2026, 12, 20, 9, 35, 0, DateTimeKind.Utc), camera.At); Assert.Equal("Sample Tester", camera.By);
            Assert.Equal("WARNING", results.Single(e => e.TestId == "Keyboard").Status);
            Assert.Equal("Sample Employee A", results.Single(e => e.TestId == "Touchpad").By);   // the earlier result of a mapped item, as before
            Assert.Equal(new[] { "Camera", "Keyboard", "Ram" }, FinalChecklistMap.Since(history, FinalStart).Select(x => x.TestId).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray());

            // They go to ITMS as "results", in the shape of the contract.
            var w = Workflow(); var r = Started(w);
            r.ToolResults = results; AnswerAllPass(r); r.TestedAt = "2026-12-22T08:30:00.000Z";
            var sent = ((List<object>)FinalRequests.Submit(r, Tester())["results"]).Cast<Dictionary<string, object>>().ToList();
            Assert.Equal(4, sent.Count);
            Assert.All(sent, x => Assert.Equal(new[] { "detail", "id", "label", "status" }, x.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray()));
            Assert.Equal("PASS", sent.Single(x => (string)x["id"] == "Ram")["status"]);
        }

        // ================================================================== 2.16: a record of 2.15 still opens

        [Fact]
        public async Task ARecordSavedBy215_WithASignedInPerson_StillOpens_AndIsSentUnderAnEmployeesName()
        {
            // As 2.15.3 wrote it: the name and the ITMS person id of who signed in, no employee, no Mark as Sold request, no answer sources.
            var w = Workflow();
            var made = Started(w, Laptop(sold: true)); AnswerAllPass(made);
            made.TesterName = "Sample Tester"; made.TesterPersonId = "3f0c5c1e-0000-4000-8000-00000000aaaa"; made.TestedAt = "2026-12-22T08:30:00.000Z";
            made.SubmitState = FinalSendState.Unconfirmed; made.SubmitAttempts = 1; made.ToolVersion = "2.15.3";
            var map = made.ToMap();
            map.Remove("tester"); map.Remove("answer_sources"); map.Remove("sold_request");
            ((Dictionary<string, object>)map["shipment"]).Remove("operator");
            var old = FinalTestingRecord.FromMap(LenientJson.ParseObject(CanonicalJson.Write(map)));
            Assert.NotNull(old);
            Assert.Equal("Sample Tester", old.TesterName); Assert.Equal("3f0c5c1e-0000-4000-8000-00000000aaaa", old.TesterPersonId);
            Assert.Null(old.Tester); Assert.Null(old.Shipment.Operator); Assert.Empty(old.AnswerSources); Assert.False(old.SoldRequest.Marked); Assert.False(old.SoldRequest.Waiting);
            Assert.Equal(made.RecordId, old.RecordId); Assert.Equal(4, old.Answers.Count); Assert.Equal(FinalSendState.Unconfirmed, old.SubmitState); Assert.True(old.HasPending);
            w.Store.Save(old);
            var opened = w.Store.Find(made.RecordId);
            Assert.NotNull(opened);
            Assert.Equal(CanonicalJson.Write(old.ToMap()), CanonicalJson.Write(opened.ToMap()));

            // Nobody is signed in any more: without an employee's name it is not sent; with one it is, with the same record id.
            var itms = new FakeItms().Answer(HttpStatusCode.OK, SubmitJson("ready_for_shipment", already: true, laptop: Laptop(sold: true, canShip: true, round: Round("approved"), approved: true)));
            Assert.Contains("Choose the tester", (await w.SubmitAsync(Client(itms), opened)).Message);
            Assert.Empty(itms.Calls);
            var sent = await w.SubmitAsync(Client(itms), opened, Tester());
            Assert.True(sent.Ok, sent.Message);
            var call = Assert.Single(itms.For("submit"));
            Assert.Equal(made.RecordId, call.Json["record_id"]);
            Assert.Equal("BBE-0001", ((Dictionary<string, object>)call.Json["tester"])["employee_id"]);
            Assert.DoesNotContain("\"login\"", call.Body); Assert.DoesNotContain("\"code\"", call.Body);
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

        private static readonly FinalPerson RealPerson = new FinalPerson { EmployeeId = "BBE-0001", Name = "Sample Person 1", Departments = new List<string> { "E-Commerce" } };

        [Fact]
        public async Task RealItms_LookupOfAShippedLaptop_IsReadCompletely()
        {
            var itms = new FakeItms().Answer(HttpStatusCode.OK, RealAnswer("lookup-shipped.json"));
            var reply = await new FinalTestingClient(() => "https://itms.example.test", () => "k", itms).LookupAsync("00000000-0000-4000-8000-000000000001", null, null);
            Assert.True(reply.Ok, reply.Message);
            var lookup = reply.Value;
            // This answer is from an ITMS of 2026-12-22, before the update for employee names: it names no features, and the tool says so and starts nothing.
            Assert.Empty(lookup.Features); Assert.False(lookup.NamedTester); Assert.False(lookup.SoldRequests);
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
                .Answer(HttpStatusCode.OK, RealAnswer("ship-already-recorded.json")));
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
        }

        [Theory]
        [InlineData("unauthorized.json", 401, FinalCode.Unauthorized, "authorization")]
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
