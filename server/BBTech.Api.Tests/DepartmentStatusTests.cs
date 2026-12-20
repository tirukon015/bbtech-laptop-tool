using System.Net;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.4.2: every department is counted on its own from the laptop's latest inspection, "Save as new inspection" starts
/// a fresh inspection without touching the earlier one, and the tool and the Hub work out the same states from the
/// same work. The desktop side here is the real code: the journal records, the sealer and the sync client.
/// </summary>
[Collection("department-status")]
public sealed class DepartmentStatusTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public DepartmentStatusTests(ApiFixture f) { _f = f; }

    private const string H = Departments.Hardware, S = Departments.Software, Q = Departments.Qc;
    private static readonly ServerUser Admin = new() { UserId = "ds-admin", Name = "Admin One", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    private async Task Employee(string id, string name, params string[] departments)
    {
        await using var c = await _f.Db.OpenAsync();
        var req = new UserUpsertRequest { UserId = id, EmployeeNumber = id.ToUpperInvariant(), Name = name, Role = "Technician" };
        req.Departments.AddRange(departments);
        Assert.Null(await AdminOps.UpsertUserAsync(c, req, "test-admin"));
    }

    /// <summary>One laptop on the bench, worked on with the tool's own code and reported to the Hub the way the tool does it.</summary>
    private sealed class Bench
    {
        public readonly List<TestResultRecord> Journal = new();
        public readonly QcRequirements Req = QcRequirements.Default();
        public readonly DetectionResult Detection;
        public readonly PlatformSyncClient Client;
        public readonly string UsbId;
        public readonly HttpClient Http;
        public DateTime Now = DateTime.Now.AddHours(-6);
        public HubLaptopStatus Hub;

        public Bench(string serial, string usbId, string key, HttpClient http, HttpClient raw)
        {
            Detection = new DetectionResult { Brand = "Lenovo", Model = "ThinkPad T14 Gen 3", ModelNumber = "21AH", System = new SystemDetails { RawManufacturer = "LENOVO", SerialNumber = serial, ComputerName = "BENCH" } };
            UsbId = usbId; Http = http;
            Client = new PlatformSyncClient("http://localhost", key, raw) { Computer = ApiFixture.TestComputer };
        }

        public LaptopInfo Laptop => InspectionSealer.LaptopFrom(Detection);
        public InspectionSession Latest
        {
            get
            {
                var s = InspectionSessions.Latest(Journal, Req);
                if (Hub != null) InspectionSessions.ApplyHubFinalQc(s, Hub.FinalQcOutcome, Hub.FinalQcAtLocal, Hub.FinalQcBy);
                return s;
            }
        }
        private List<TestResultRecord> Work => Latest.Records;

        public TestResultRecord Rec(string dept, string testId, string status, string details = null, string comment = null)
        {
            Now = Now.AddMinutes(1);
            var r = new TestResultRecord
            {
                TestResultId = Guid.NewGuid().ToString("D"), TestId = testId, TestName = QcGate.Label(testId), Status = status, Department = dept, DeviceId = "bench",
                StartedAt = Now, CompletedAt = Now, OperatorName = "USB session", OperatorId = "usb", Details = details, Comment = comment,
            };
            Journal.Add(r);
            return r;
        }

        public void Tests(string dept, string fail = null) { foreach (string t in Req.Required(dept)) Rec(dept, t, t == fail ? "FAIL" : "PASS"); }

        private async Task Upload(InspectionRecord inspection, List<TestResultRecord> results, string mode, string dept, string employeeRef, string name)
        {
            var op = InspectionSealer.Attribution(new SealerOperator { EmployeeId = employeeRef.ToUpperInvariant(), Name = name, ListedDepartments = new[] { dept } }, dept);
            op.EmployeeRef = employeeRef; op.WorkCategory = WorkCategory.Departmental; op.DepartmentCode = dept;
            var doc = InspectionSealer.Build(inspection, results, Detection, null, op, new UsbSource(UsbRegistrationId.Parse(UsbId), 1), TestDefinitionSet.BuiltIn(), mode, "2.4.2", 480);
            var (status, body) = await Http.Upload(SealedInspection.Seal(doc));
            Assert.True(status is HttpStatusCode.OK or HttpStatusCode.Created, CanonicalJson.Write(body));
        }

        private async Task Tell(string type, TestResultRecord record, string result, string employeeRef, string name, string note = "")
        {
            var s = InspectionSessions.Latest(Journal, Req);
            var e = new WorkEvent
            {
                EventId = record.TestResultId, Type = type, IdentityKey = Laptop.Identity.Key, IdentityMethod = Laptop.Identity.Method, Manufacturer = Laptop.Manufacturer, Model = Laptop.Model,
                SerialNumber = Laptop.SerialNumber, SessionId = s.Id, PreviousSessionId = s.PreviousId ?? "", SessionNumber = s.Number,
                OccurredAt = RecordTime.Utc(record.CompletedAt.Value.ToUniversalTime()), Result = result, EmployeeRef = employeeRef, EmployeeName = name, Note = note,
            };
            Assert.True(await Client.SendWorkEventAsync(e));
            Assert.True(await Client.SendWorkEventAsync(e));      // the tool may send it again after a lost answer: nothing changes
        }

        public async Task SaveHardware(string employeeRef, string name)
        {
            var saved = Rec(H, LifecycleEvents.HardwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("saved", name, employeeRef, H));
            var hw = InspectionSealer.HardwareSession(Work, saved, "2.4.2", TestCatalog.RequiredTests.Select(t => t.ToString()), carryForward: true).Value;
            await Upload(hw.Inspection, hw.Results, InspectionMode.Hardware, H, employeeRef, name);
        }

        public async Task SaveSoftware(string employeeRef, string name)
        {
            var saved = Rec(S, InspectionSessions.SoftwareInspectionSaved, "PASS", InspectionSessions.WithEmployee("saved", name, employeeRef, S));
            await Tell(WorkEvent.SoftwareSaved, saved, InspectionSessions.Latest(Journal, Req).Software.Result, employeeRef, name);
        }

        public async Task Decide(string outcome, string employeeRef, string name)
        {
            var decision = Rec(Q, LifecycleEvents.QcDecision, outcome, InspectionSessions.WithEmployee("snapshot", name, employeeRef, Q));
            var qc = InspectionSealer.SoftwareQcSession(Work, decision, "2.4.2").Value;
            await Upload(qc.Inspection, qc.Results, InspectionMode.SoftwareQc, Q, employeeRef, name);
        }

        public async Task DeliveryCheck(bool ready, string name)
        {
            var check = Rec(Q, LifecycleEvents.DeliveryDecision, ready ? "PASS" : "FAIL");
            await Tell(WorkEvent.DeliveryCheck, check, ready ? "PASS" : "FAIL", "", name);
        }

        public async Task<string> NewInspection(string employeeRef, string name, string reason)
        {
            string id = Guid.NewGuid().ToString("D");
            var marker = Rec(Q, InspectionSessions.NewInspection, "PASS", InspectionSessions.WithEmployee(InspectionSessions.MarkerDetails(id, Latest.Id), name, employeeRef, Q), reason);
            await Tell(WorkEvent.NewInspection, marker, "", employeeRef, name, reason);
            return id;
        }

        public async Task AskHub() { Hub = await Client.GetLaptopWorkStatusAsync(Laptop.Identity.Key); }
    }

    private async Task<Bench> NewBench(string prefix)
    {
        var usb = await _f.NewUsb("Bench " + prefix, "Hardware");
        return new Bench(prefix + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant(), usb.Id, usb.Key, usb.Http, _f.Factory.CreateClient());
    }

    private async Task<Dictionary<string, object>> HubRow(Bench b)
    {
        await using var c = await _f.Db.OpenAsync();
        var id = await _f.ScalarAsync<Guid>("SELECT laptop_id FROM laptops WHERE identity_key = @k", ("k", b.Laptop.Identity.Key));
        return await LaptopWork.StateAsync(c, id);
    }

    /// <summary>The tool and the Hub must show the same state for every department and for the whole inspection.</summary>
    private async Task<Dictionary<string, object>> AssertSame(Bench b, string step)
    {
        await b.AskHub();
        var desk = b.Latest; var hub = await HubRow(b);
        string D(DepartmentProgress p) => p.State;
        Assert.True(D(desk.Hardware) == (string)hub["hardware_state"] && D(desk.Software) == (string)hub["software_state"] && D(desk.Qc) == (string)hub["qc_state"]
                    && D(desk.Ecommerce) == (string)hub["ecommerce_state"] && desk.Overall == (string)hub["overall_state"] && desk.Number == Convert.ToInt32(hub["inspection_number"]),
            step + ": tool " + desk.Number + " H=" + D(desk.Hardware) + " S=" + D(desk.Software) + " Q=" + D(desk.Qc) + " E=" + D(desk.Ecommerce) + " all=" + desk.Overall +
            " / Hub " + hub["inspection_number"] + " H=" + hub["hardware_state"] + " S=" + hub["software_state"] + " Q=" + hub["qc_state"] + " E=" + hub["ecommerce_state"] + " all=" + hub["overall_state"]);
        // What the tool is told by the Hub is the same picture.
        Assert.Equal((string)hub["overall_state"], b.Hub.Overall);
        Assert.Equal((string)hub["hardware_state"], b.Hub.Hardware);
        return hub;
    }

    [Fact]
    public async Task TheToolAndTheHub_AgreeOnEveryDepartment_ThroughReworkFinalQcAndANewInspection()
    {
        await Employee("ds-hw", "Hw Person", "Hardware");
        await Employee("ds-sw", "Sw Person", "Software");
        await Employee("ds-qc", "Qc Person", "QC");
        await Employee("ds-ec", "Ecom Person", "E-Commerce");
        var b = await NewBench("AGREE");
        await using var c = await _f.Db.OpenAsync();
        var before = await LaptopWork.DepartmentCountsAsync(c);

        // Hardware fails on one test: Hardware FAILED, nothing else started, and one department never completes the laptop.
        b.Tests(H, fail: "Keyboard");
        await b.SaveHardware("ds-hw", "Hw Person");
        var hub = await AssertSame(b, "hardware failed");
        Assert.Equal("FAILED", hub["hardware_state"]); Assert.Equal("PENDING", hub["software_state"]); Assert.Equal("PENDING", hub["qc_state"]); Assert.Equal("FAILED", hub["overall_state"]);
        Assert.Equal("HARDWARE_REWORK", hub["status"]);

        // Rework: only the failed test is run again and saved. The earlier save stays stored.
        b.Rec(H, "Keyboard", "PASS");
        await b.SaveHardware("ds-hw", "Hw Person");
        hub = await AssertSame(b, "hardware reworked");
        Assert.Equal("COMPLETED", hub["hardware_state"]); Assert.Equal("Hw Person", hub["hardware_by"]); Assert.Equal("IN_PROGRESS", hub["overall_state"]);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE laptop_id = @l::uuid AND mode = 'HARDWARE'", ("l", (string)hub["laptop_id"])));

        // Software saves on its own, by its own employee; QC is still pending.
        b.Tests(S);
        await b.SaveSoftware("ds-sw", "Sw Person");
        hub = await AssertSame(b, "software saved");
        Assert.Equal("COMPLETED", hub["software_state"]); Assert.Equal("Sw Person", hub["software_by"]); Assert.Equal("PENDING", hub["qc_state"]); Assert.Equal("IN_PROGRESS", hub["overall_state"]);

        // QC FAIL: failed, and the laptop can not be complete.
        b.Tests(Q);
        await b.Decide("FAIL", "ds-qc", "Qc Person");
        hub = await AssertSame(b, "qc failed");
        Assert.Equal("FAILED", hub["qc_state"]); Assert.Equal("FAILED", hub["overall_state"]); Assert.Equal("COMPLETED", hub["hardware_state"]);

        // QC PASS by the approver: every required department completed.
        b.Tests(Q);
        await b.Decide("PASS", "ds-qc", "Qc Person");
        hub = await AssertSame(b, "qc passed");
        Assert.Equal("COMPLETED", hub["qc_state"]); Assert.Equal("COMPLETED", hub["overall_state"]); Assert.Equal("PENDING", hub["ecommerce_state"]);
        Assert.Equal("READY_FOR_FINAL_QC", hub["status"]);

        var mid = await LaptopWork.DepartmentCountsAsync(c);
        Assert.Equal(before["hardware:COMPLETED"] + 1, mid["hardware:COMPLETED"]);
        Assert.Equal(before["software:COMPLETED"] + 1, mid["software:COMPLETED"]);
        Assert.Equal(before["qc:COMPLETED"] + 1, mid["qc:COMPLETED"]);
        Assert.Equal(before["overall:COMPLETED"] + 1, mid["overall:COMPLETED"]);
        Assert.Equal(before["ecommerce:PENDING"] + 1, mid["ecommerce:PENDING"]);
        Assert.Equal(before["qc:FAILED"], mid["qc:FAILED"]);

        // Final QC is entered in the Hub by another employee; the tool learns it at its next sync.
        var laptopId = Guid.Parse((string)hub["laptop_id"]);
        var final = await LaptopWork.RecordFinalQcAsync(c, laptopId, "ds-ec", LaptopWork.FinalItems.ToDictionary(i => i.Id, _ => "PASS"), new Dictionary<string, string>(), "", "ORD-7", Admin);
        Assert.Equal(200, final.Status);
        await Sql.ExecAsync(c, null, "UPDATE final_qc_checks SET performed_at = @t WHERE laptop_id = @l", ("t", b.Now.AddMinutes(1).ToUniversalTime()), ("l", laptopId));   // on the bench's clock
        b.Now = b.Now.AddMinutes(2);
        hub = await AssertSame(b, "final qc in the hub");
        Assert.Equal("COMPLETED", hub["ecommerce_state"]); Assert.Equal("READY_FOR_SALE", hub["status"]);
        Assert.Equal("Final QC in the Inspection Hub", b.Latest.Ecommerce.Responsibility);

        // Save as new inspection: a new id, everything pending again on both sides, the old records untouched.
        long inspectionsBefore = await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE laptop_id = @l", ("l", laptopId));
        string oldSums = await _f.ScalarAsync<string>("SELECT string_agg(sha256, ',' ORDER BY inspection_id, revision) FROM inspections WHERE laptop_id = @l", ("l", laptopId));
        string firstId = b.Latest.Id;
        string secondId = await b.NewInspection("ds-qc", "Qc Person", "Returned by customer");
        hub = await AssertSame(b, "new inspection");
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(2, Convert.ToInt32(hub["inspection_number"])); Assert.Equal(secondId, hub["inspection_session_id"]);
        Assert.Equal("Qc Person", hub["inspection_started_by"]); Assert.Equal("Returned by customer", hub["inspection_reason"]);
        Assert.All(new[] { "hardware_state", "software_state", "qc_state", "ecommerce_state", "overall_state" }, k => Assert.Equal("PENDING", hub[k]));
        Assert.Equal("RECEIVED", hub["status"]);
        Assert.Equal(inspectionsBefore, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE laptop_id = @l", ("l", laptopId)));
        Assert.Equal(oldSums, await _f.ScalarAsync<string>("SELECT string_agg(sha256, ',' ORDER BY inspection_id, revision) FROM inspections WHERE laptop_id = @l", ("l", laptopId)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM final_qc_checks WHERE laptop_id = @l", ("l", laptopId)));
        var sessions = await LaptopWork.InspectionSessionsAsync(c, laptopId);
        Assert.Equal(firstId, Assert.Single(sessions)["previous_session_id"]);
        var after = await LaptopWork.DepartmentCountsAsync(c);
        Assert.Equal(before["overall:COMPLETED"], after["overall:COMPLETED"]);       // the laptop is no longer counted as completed
        Assert.Equal(before["overall:PENDING"] + 1, after["overall:PENDING"]);

        // The old inspection is still there, in the tool and in the Hub's history.
        var all = InspectionSessions.Split(b.Journal, b.Req);
        Assert.Equal(2, all.Count); Assert.False(all[0].IsLatest); Assert.True(all[1].IsLatest);
        Assert.Equal(DepartmentState.Completed, all[0].Overall);
        var timeline = await LaptopWork.TimelineAsync(c, laptopId);
        Assert.Contains(timeline, r => ((string)r["what"]).StartsWith("New inspection started") && (string)r["who"] == "Qc Person");
        Assert.Contains(timeline, r => (string)r["what"] == "Software inspection saved" && (string)r["result"] == "PASS");
        Assert.Equal(3, timeline.Count(r => (string)r["what"] == "Hardware inspection" || (string)r["what"] == "Software / QC decision") - 1);

        // The new inspection is worked independently. QC PASS without a Software save confirms Software on both sides.
        b.Tests(H);
        await b.SaveHardware("ds-hw", "Hw Person");
        hub = await AssertSame(b, "second: hardware");
        Assert.Equal("COMPLETED", hub["hardware_state"]); Assert.Equal("PENDING", hub["software_state"]); Assert.Equal("IN_PROGRESS", hub["overall_state"]);
        b.Tests(S); b.Tests(Q);
        await b.Decide("PASS", "ds-qc", "Qc Person");
        hub = await AssertSame(b, "second: qc pass");
        Assert.Equal("COMPLETED", hub["software_state"]); Assert.Equal("COMPLETED", hub["overall_state"]);

        // The delivery check recorded on the USB completes E-Commerce on both sides; a later hold fails it.
        await b.DeliveryCheck(true, "Ecom Person");
        hub = await AssertSame(b, "second: delivery check");
        Assert.Equal("COMPLETED", hub["ecommerce_state"]);
        await b.DeliveryCheck(false, "Ecom Person");
        hub = await AssertSame(b, "second: delivery hold");
        Assert.Equal("FAILED", hub["ecommerce_state"]); Assert.Equal("COMPLETED", hub["overall_state"]);

        // The pages show it.
        string page = HubPages.LaptopStatus(await LaptopWork.CountsAsync(c), await LaptopWork.ListAsync(c, "", b.Laptop.SerialNumber), "", "", await LaptopWork.DepartmentCountsAsync(c));
        Assert.Contains("Departments", page); Assert.Contains("department=software&amp;state=COMPLETED", page); Assert.Contains(b.Laptop.SerialNumber, page);
        Assert.Single(await LaptopWork.ListAsync(c, "", b.Laptop.SerialNumber, "ecommerce", "FAILED"));
        Assert.Empty(await LaptopWork.ListAsync(c, "", b.Laptop.SerialNumber, "ecommerce", "PENDING"));
        string block = HubPages.LaptopWorkBlock("csrf", hub, timeline, new(), new(), "ds-admin", sessions);
        Assert.Contains("Inspection 2", block); Assert.Contains("Latest", block); Assert.Contains("All inspections of this laptop (2)", block); Assert.Contains("confirmed by the QC PASS", block);
    }

    [Fact]
    public async Task AQcPassByNonApprover_GeneralTesting_AndBadEvents_NeverCompleteADepartment()
    {
        await Employee("ds2-hw", "Hw Two", "Hardware");
        await Employee("ds2-qc", "Qc Two", "QC");
        var b = await NewBench("NOAUTH");

        // General Testing first: the laptop is known, nothing counts.
        var general = PlatformTestKit.Document(serial: b.Laptop.SerialNumber, usb: b.UsbId, mode: InspectionMode.Hardware, completed: b.Now.ToUniversalTime(), op: "Hw Two");
        general.Operator.EmployeeRef = "ds2-hw"; general.Operator.WorkCategory = WorkCategory.General;
        Assert.True((await b.Http.Upload(SealedInspection.Seal(general))).Status is HttpStatusCode.OK or HttpStatusCode.Created);
        var hub = await HubRow(b);
        Assert.All(new[] { "hardware_state", "software_state", "qc_state", "ecommerce_state", "overall_state" }, k => Assert.Equal("PENDING", hub[k]));

        // A QC PASS that reaches the Hub under an employee who is not a QC approver (the tool refuses it; an older or altered tool might not).
        b.Now = b.Now.AddMinutes(5);
        b.Tests(H); await b.SaveHardware("ds2-hw", "Hw Two");
        b.Tests(S); b.Tests(Q);
        await b.Decide("PASS", "ds2-hw", "Hw Two");
        hub = await HubRow(b);
        Assert.Equal(false, hub["qc_authorized"]);
        Assert.Equal("IN_PROGRESS", hub["qc_state"]); Assert.Equal("PENDING", hub["software_state"]); Assert.Equal("IN_PROGRESS", hub["overall_state"]);
        // The approver's PASS completes it.
        b.Tests(Q);
        await b.Decide("PASS", "ds2-qc", "Qc Two");
        hub = await HubRow(b);
        Assert.Equal("COMPLETED", hub["qc_state"]); Assert.Equal("COMPLETED", hub["overall_state"]);

        // Events the Hub does not accept.
        string key = b.Laptop.Identity.Key;
        async Task<(HttpStatusCode, Dictionary<string, object>)> Post(params (string, object)[] kv) =>
            await b.Http.Send(HttpMethod.Post, "/v2/laptops/work-events", PlatformTestKit.Obj(kv));
        var ok = new (string, object)[] { ("event_id", Guid.NewGuid().ToString()), ("type", "SOFTWARE_SAVED"), ("identity_key", key), ("identity_method", "SERIAL"), ("occurred_at", RecordTime.Utc(DateTime.UtcNow)), ("result", "PASS") };
        (string, object)[] With(string k, object v) => ok.Select(x => x.Item1 == k ? (k, v) : x).ToArray();
        Assert.Equal("INVALID_TYPE", (await Post(With("type", "QC_PASS"))).Item2["error"]);
        Assert.Equal("INVALID_EVENT_ID", (await Post(With("event_id", "x"))).Item2["error"]);
        Assert.Equal("INVALID_RESULT", (await Post(With("result", "DONE"))).Item2["error"]);
        Assert.Equal("IDENTITY_REQUIRED", (await Post(With("identity_method", "UNVERIFIED"))).Item2["error"]);
        Assert.Equal("INVALID_TIME", (await Post(With("occurred_at", "yesterday"))).Item2["error"]);
        Assert.Equal("TIME_IN_FUTURE", (await Post(With("occurred_at", RecordTime.Utc(DateTime.UtcNow.AddDays(3))))).Item2["error"]);
        Assert.Equal("SESSION_REQUIRED", (await Post(With("type", "NEW_INSPECTION"))).Item2["error"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Factory.CreateClient().Send(HttpMethod.Post, "/v2/laptops/work-events", PlatformTestKit.Obj(ok))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Http.Send(HttpMethod.Get, "/v2/laptops/work-status?identity_key=SERIAL%3ANOBODY%3A000000")).Status);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM laptop_work_events e JOIN laptops l ON l.laptop_id = e.laptop_id WHERE l.identity_key = @k", ("k", key)));
    }

    /// <summary>
    /// 2.11 (migration 028): a handover in any direction and an issue report are stored once, listed in the laptop's history
    /// with who, from, to and why, and never change a department's state.
    /// </summary>
    [Fact]
    public async Task Handovers_And_IssueReports_AreStoredAndListed_AndChangeNoDepartmentState()
    {
        await Employee("ho-hw", "Hw Hand", "Hardware");
        var b = await NewBench("HAND");
        b.Tests(H);
        await b.SaveHardware("ho-hw", "Hw Hand");
        var before = await HubRow(b);
        Assert.Equal("COMPLETED", before["hardware_state"]);
        string key = b.Laptop.Identity.Key;
        async Task<(HttpStatusCode, Dictionary<string, object>)> Post(params (string, object)[] kv) =>
            await b.Http.Send(HttpMethod.Post, "/v2/laptops/work-events", PlatformTestKit.Obj(kv));
        (string, object)[] Event(string type, params (string, object)[] more) => new (string, object)[]
        {
            ("event_id", Guid.NewGuid().ToString()), ("type", type), ("identity_key", key), ("identity_method", "SERIAL"), ("occurred_at", RecordTime.Utc(DateTime.UtcNow)),
            ("employee_ref", "ho-hw"), ("employee_name", "Hw Hand"), ("department", "Hardware"),
        }.Concat(more).ToArray();

        // Forward, then back from E-Commerce to Hardware (not the usual order), then an issue report.
        var forward = Event("TRANSFER", ("from_department", "Hardware"), ("to_department", "Software"), ("direction", "FORWARD"), ("to_person", "Sw Person"));
        Assert.Equal(HttpStatusCode.OK, (await Post(forward)).Item1);
        Assert.Equal(false, (await Post(forward)).Item2["stored"]);                      // sent again: stored once
        Assert.Equal(HttpStatusCode.OK, (await Post(Event("TRANSFER", ("from_department", "E-Commerce"), ("to_department", "Hardware"), ("direction", "BACKWARD"),
            ("note", "Hinge is loose"), ("section", "Physical Inspection")))).Item1);
        Assert.Equal(HttpStatusCode.OK, (await Post(Event("ISSUE_REPORT", ("note", "Three keys do not register"), ("section", "Keyboard"), ("result", "FAIL")))).Item1);

        // What is refused.
        Assert.Equal("REASON_REQUIRED", (await Post(Event("TRANSFER", ("from_department", "QC"), ("to_department", "Hardware"), ("direction", "BACKWARD")))).Item2["error"]);
        Assert.Equal("DEPARTMENT_REQUIRED", (await Post(Event("TRANSFER", ("from_department", "QC"), ("direction", "FORWARD")))).Item2["error"]);
        Assert.Equal("INVALID_DIRECTION", (await Post(Event("TRANSFER", ("from_department", "QC"), ("to_department", "Hardware"), ("direction", "UP"), ("note", "x")))).Item2["error"]);
        Assert.Equal("DESCRIPTION_REQUIRED", (await Post(Event("ISSUE_REPORT", ("section", "Keyboard")))).Item2["error"]);

        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM laptop_work_events e JOIN laptops l ON l.laptop_id = e.laptop_id WHERE l.identity_key = @k AND e.type IN ('TRANSFER','ISSUE_REPORT')", ("k", key)));
        var after = await HubRow(b);
        foreach (string col in new[] { "hardware_state", "software_state", "qc_state", "ecommerce_state", "overall_state", "status" }) Assert.Equal(before[col], after[col]);

        await using var c = await _f.Db.OpenAsync();
        var id = await _f.ScalarAsync<Guid>("SELECT laptop_id FROM laptops WHERE identity_key = @k", ("k", key));
        var timeline = await LaptopWork.TimelineAsync(c, id);
        Assert.Contains(timeline, t => (string)t["what"] == "Handed over: Hardware → Software (Sw Person)" && (string)t["result"] == "HANDED OVER" && (string)t["who"] == "Hw Hand");
        Assert.Contains(timeline, t => (string)t["what"] == "Returned: E-Commerce → Hardware" && (string)t["result"] == "RETURNED" && ((string)t["detail"]).StartsWith("[Physical Inspection] Hinge is loose"));
        Assert.Contains(timeline, t => (string)t["what"] == "Issue reported: Keyboard (Hardware)" && (string)t["result"] == "REPORTED" && ((string)t["detail"]).StartsWith("Three keys do not register"));
    }

    /// <summary>
    /// Migration 020 on a database that already holds 2.4.0 data: the old status of every laptop is unchanged, no row is
    /// touched, and the migration can be undone and applied again.
    /// </summary>
    [Fact]
    public async Task Migration020_KeepsEveryExistingStatus_AndCanBeUndoneAndReapplied()
    {
        await Employee("ds3-hw", "Hw Three", "Hardware");
        await Employee("ds3-qc", "Qc Three", "QC");
        var usb = await _f.NewUsb("Bench migration");
        DateTime t = DateTime.UtcNow.AddDays(-3);
        async Task Up(string serial, string mode, DateTime at, string who, string name, string fail = null, string category = "DEPARTMENTAL")
        {
            var doc = PlatformTestKit.Document(serial: serial, usb: usb.Id, mode: mode, completed: at, op: name, failTest: fail);
            doc.Operator.EmployeeRef = who; doc.Operator.WorkCategory = category;
            Assert.True((await usb.Http.Upload(SealedInspection.Seal(doc))).Status is HttpStatusCode.OK or HttpStatusCode.Created);
        }
        string p = "MIG" + Guid.NewGuid().ToString("N").Substring(0, 5).ToUpperInvariant();
        await Up(p + "A1", InspectionMode.Hardware, t, "ds3-hw", "Hw Three");
        await Up(p + "B1", InspectionMode.Hardware, t, "ds3-hw", "Hw Three", fail: "Keyboard");
        await Up(p + "C1", InspectionMode.Hardware, t, "ds3-hw", "Hw Three"); await Up(p + "C1", InspectionMode.SoftwareQc, t.AddHours(1), "ds3-qc", "Qc Three");
        await Up(p + "D1", InspectionMode.Hardware, t, "ds3-hw", "Hw Three", category: "GENERAL");

        const string Old = "laptop_id, status, hardware_outcome, hardware_at, qc_outcome, qc_at, qc_authorized, final_outcome, final_at, changes_pending, last_change_at";
        async Task<string> Snapshot(string columns) => await _f.ScalarAsync<string>(
            // Laptops without a 2.4.2 event: one that started a new inspection reads differently on purpose.
            "SELECT string_agg(t::text, ';' ORDER BY laptop_id) FROM (SELECT " + columns + " FROM laptop_work_status WHERE serial_number LIKE @p) t", ("p", p + "%"));
        async Task<string> Rows() => await _f.ScalarAsync<string>(
            @"SELECT (SELECT count(*) || ':' || coalesce(md5(string_agg(inspection_id::text || revision || sha256 || outcome || is_latest, ',' ORDER BY inspection_id, revision)), '') FROM inspections)
                     || '/' || (SELECT count(*) FROM laptops) || '/' || (SELECT count(*) FROM final_qc_checks) || '/' || (SELECT count(*) FROM material_changes)");
        string Sql020 = Resource("020_inspection_sessions_and_departments.sql"), sql019 = Resource("019_work_status_final_qc_changes.sql");
        string view019 = sql019.Substring(sql019.IndexOf("CREATE VIEW laptop_work_status", StringComparison.Ordinal));

        string with020 = await Snapshot(Old), rows = await Rows();
        await using var c = await _f.Db.OpenAsync();
        // First undo 2.8.0's status table (024), as its header says: the rules are a plain view again.
        string sql024 = Resource("024_laptop_status_table.sql");
        foreach (string table in new[] { "inspections", "laptop_work_events", "final_qc_checks", "material_changes", "laptops" }) await Sql.ExecAsync(c, null, "DROP TRIGGER trg_work_status ON " + table);
        await Sql.ExecAsync(c, null, "DROP FUNCTION laptop_work_status_touch(), laptop_work_status_refresh(uuid), laptop_work_status_rebuild(), laptop_work_status_drift()");
        await Sql.ExecAsync(c, null, "DROP TABLE laptop_work_status; ALTER VIEW laptop_work_status_live RENAME TO laptop_work_status");
        Assert.Equal(with020, await Snapshot(Old));            // the view alone gives what the table gave
        // Undo, as the migration's header says.
        await Sql.ExecAsync(c, null, "DROP VIEW laptop_work_status");
        await Sql.ExecAsync(c, null, "DROP TABLE laptop_work_events");
        await Sql.ExecAsync(c, null, view019);
        string with019 = await Snapshot(Old);
        Assert.Equal(with019, with020);                        // 2.4.0 data reads exactly the same under 2.4.2
        Assert.Equal(rows, await Rows());
        // Apply again on the 2.4.0-level database.
        await Sql.ExecAsync(c, null, Sql020);
        Assert.Equal(with019, await Snapshot(Old));
        Assert.Equal(rows, await Rows());
        // And 024 again on top: the table is rebuilt from the rules and reads the same.
        await Sql.ExecAsync(c, null, sql024);
        Assert.Equal(with019, await Snapshot(Old));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT laptop_work_status_drift()"));

        var states = (await Sql.RowsAsync(c, null, "SELECT serial_number, hardware_state, software_state, qc_state, overall_state, inspection_number FROM laptop_work_status WHERE serial_number LIKE @p", ("p", p + "%")))
            .ToDictionary(r => ((string)r["serial_number"]).Substring(p.Length), r => r["hardware_state"] + "/" + r["software_state"] + "/" + r["qc_state"] + "/" + r["overall_state"] + "/" + r["inspection_number"]);
        Assert.Equal("COMPLETED/PENDING/PENDING/IN_PROGRESS/1", states["A1"]);
        Assert.Equal("FAILED/PENDING/PENDING/FAILED/1", states["B1"]);
        Assert.Equal("COMPLETED/COMPLETED/COMPLETED/COMPLETED/1", states["C1"]);   // a 2.4.0 laptop that passed QC is complete, with no Software save of its own
        Assert.Equal("PENDING/PENDING/PENDING/PENDING/1", states["D1"]);            // General Testing only
    }

    private static string Resource(string file)
    {
        var asm = typeof(LaptopWork).Assembly;
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith(file, StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name));
        return reader.ReadToEnd();
    }
}
