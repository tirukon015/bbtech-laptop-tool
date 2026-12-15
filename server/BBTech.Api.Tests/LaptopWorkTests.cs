using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.4.0: a laptop's status comes from records only; QC PASS needs an approver; Final QC is a separate check by a
/// different employee; a hardware change needs a second person and makes earlier approvals stop counting.
/// </summary>
[Collection("laptop-work")]
public sealed class LaptopWorkTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public LaptopWorkTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Admin1 = new() { UserId = "lw-admin-1", Name = "Admin One", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser Admin2 = new() { UserId = "lw-admin-2", Name = "Admin Two", Role = "Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser Admin3 = new() { UserId = "lw-admin-3", Name = "Admin Three", Role = "Admin", RoleIsAdmin = true, Active = true };
    private static readonly DateTime T0 = new(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);

    private async Task Employee(string id, string name, params string[] departments)
    {
        await using var c = await _f.Db.OpenAsync();
        var req = new UserUpsertRequest { UserId = id, EmployeeNumber = id.ToUpperInvariant(), Name = name, Role = "Technician" };
        req.Departments.AddRange(departments);
        Assert.Null(await AdminOps.UpsertUserAsync(c, req, "test-admin"));
    }

    private async Task<Guid> Upload(HttpClient usb, string usbId, string serial, string mode, DateTime at, string employeeRef, string name, string failTest = null, string category = "DEPARTMENTAL")
    {
        var doc = PlatformTestKit.Document(serial: serial, usb: usbId, mode: mode, completed: at, op: name, failTest: failTest);
        doc.Operator.EmployeeRef = employeeRef; doc.Operator.WorkCategory = category;
        var sealedRecord = SealedInspection.Seal(doc);
        var (status, body) = await usb.Upload(sealedRecord);
        Assert.True(status is HttpStatusCode.OK or HttpStatusCode.Created, CanonicalJson.Write(body));
        return await _f.ScalarAsync<Guid>("SELECT laptop_id FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(doc.InspectionId.ToString())));
    }

    private async Task<string> Status(Guid laptop) => await _f.ScalarAsync<string>("SELECT status FROM laptop_work_status WHERE laptop_id = @l", ("l", laptop));

    private static Dictionary<string, string> AllPass(string fail = null) =>
        LaptopWork.FinalItems.ToDictionary(i => i.Id, i => i.Id == fail ? "FAIL" : "PASS");
    private static readonly Dictionary<string, string> NoNotes = new();

    [Fact]
    public async Task TheWholeRoute_FromHardwareToReadyForSale_IsDerivedFromRecords()
    {
        await Employee("lw-hw", "Hw Person", "Hardware");
        await Employee("lw-qc", "Qc Person", "QC");
        await Employee("lw-ec", "Ecom Person", "E-Commerce");
        var usb = await _f.NewUsb("Laptop work route");
        string sn = "LWROUTE" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();

        // General Testing never counts as departmental work.
        var laptop = await Upload(usb.Http, usb.Id, sn, InspectionMode.Hardware, T0, "lw-hw", "Hw Person", category: "GENERAL");
        Assert.Equal("RECEIVED", await Status(laptop));

        await Upload(usb.Http, usb.Id, sn, InspectionMode.Hardware, T0.AddHours(1), "lw-hw", "Hw Person", failTest: "Keyboard");
        Assert.Equal("HARDWARE_REWORK", await Status(laptop));
        await Upload(usb.Http, usb.Id, sn, InspectionMode.Hardware, T0.AddHours(2), "lw-hw", "Hw Person");
        Assert.Equal("READY_FOR_SOFTWARE_AND_QC", await Status(laptop));

        await using var c = await _f.Db.OpenAsync();
        // Final QC is refused before Departmental QC passed.
        Assert.Equal(409, (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-ec", AllPass(), NoNotes, "", "", Admin1)).Status);

        await Upload(usb.Http, usb.Id, sn, InspectionMode.SoftwareQc, T0.AddHours(3), "lw-qc", "Qc Person");
        Assert.Equal("READY_FOR_FINAL_QC", await Status(laptop));
        Assert.True(await _f.ScalarAsync<bool>("SELECT qc_authorized FROM inspections WHERE laptop_id = @l AND mode = 'SOFTWARE_QC'", ("l", laptop)));

        // The same employee who passed Departmental QC may not do the Final QC.
        var same = await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-qc", AllPass(), NoNotes, "", "", Admin1);
        Assert.Equal(409, same.Status); Assert.Equal("SAME_PERSON", same.Body["error"]);
        // Every item needs an answer, and a failed item needs a note.
        Assert.Equal(400, (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-ec", new Dictionary<string, string>(), NoNotes, "", "", Admin1)).Status);
        Assert.Equal("NOTE_REQUIRED", (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-ec", AllPass("DeliveryCharger"), NoNotes, "", "", Admin1)).Body["error"]);

        // A failed item makes the whole check FAIL: nobody chooses PASS by hand.
        var failed = await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-ec", AllPass("DeliveryCharger"), new Dictionary<string, string> { ["DeliveryCharger"] = "charger missing" }, "", "ORD-1", Admin1);
        Assert.Equal(200, failed.Status); Assert.Equal("FAIL", failed.Body["outcome"]);
        Assert.Equal("FINAL_QC_REWORK", await Status(laptop));

        // After rework, a new Final QC.
        var passed = await LaptopWork.RecordFinalQcAsync(c, laptop, "lw-ec", AllPass(), NoNotes, "charger added", "ORD-1", Admin1);
        Assert.Equal("PASS", passed.Body["outcome"]);
        Assert.Equal("READY_FOR_SALE", await Status(laptop));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM final_qc_checks WHERE laptop_id = @l", ("l", laptop)));

        var timeline = await LaptopWork.TimelineAsync(c, laptop);
        Assert.Contains(timeline, r => (string)r["what"] == "Final QC" && (string)r["result"] == "PASS");
        Assert.Contains(timeline, r => (string)r["what"] == "General Testing");
        Assert.True((await LaptopWork.CountsAsync(c))["READY_FOR_SALE"] >= 1);
    }

    [Fact]
    public async Task AHardwareChange_NeedsASecondPerson_AndMakesEarlierApprovalsStopCounting()
    {
        await Employee("lw2-qc", "Qc Two", "QC");
        await Employee("lw2-ec", "Ecom Two", "E-Commerce");
        var usb = await _f.NewUsb("Laptop work change");
        string sn = "LWCHG" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        var laptop = await Upload(usb.Http, usb.Id, sn, InspectionMode.SoftwareQc, DateTime.UtcNow.AddHours(-2), "lw2-qc", "Qc Two");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal("PASS", (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw2-ec", AllPass(), NoNotes, "", "", Admin1)).Body["outcome"]);
        Assert.Equal("READY_FOR_SALE", await Status(laptop));

        Assert.Equal(400, (await LaptopWork.RecordChangeAsync(c, laptop, "Battery", "Battery replaced", "", "", "", "", Admin1)).Status);   // a reason is required
        Assert.Equal(200, (await LaptopWork.SetRequiredApprovalsAsync(c, "2", Admin1)).Status);
        try
        {
            Assert.Equal(403, (await LaptopWork.SetRequiredApprovalsAsync(c, "1", Admin2)).Status);   // only a Super Admin
            var rec = await LaptopWork.RecordChangeAsync(c, laptop, "Battery", "Battery replaced with a new one", "Old battery at 41% health", "SN-OLD", "SN-NEW", "", Admin1);
            Assert.Equal(200, rec.Status);
            var change = Guid.Parse((string)rec.Body["change_id"]);
            Assert.Equal("CHANGE_AWAITING_APPROVAL", await Status(laptop));
            // Final QC is refused while a change is waiting.
            Assert.Equal(409, (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw2-ec", AllPass(), NoNotes, "", "", Admin1)).Status);

            // The recorder can never decide their own change, and the attempt is audited.
            var self = await LaptopWork.DecideChangeAsync(c, change, true, "", Admin1);
            Assert.Equal(403, self.Status); Assert.Equal("SELF_APPROVAL", self.Body["error"]);
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'HARDWARE_CHANGE_SELF_APPROVAL_REFUSED' AND target = @t", ("t", "change:" + change)));

            // Two approvals are needed: one is not enough, and one account counts once.
            Assert.Equal("PENDING", (await LaptopWork.DecideChangeAsync(c, change, true, "seen the part", Admin2)).Body["status"]);
            Assert.Equal(409, (await LaptopWork.DecideChangeAsync(c, change, true, "", Admin2)).Status);
            Assert.Equal("CHANGE_AWAITING_APPROVAL", await Status(laptop));
            Assert.Equal("APPROVED", (await LaptopWork.DecideChangeAsync(c, change, true, "", Admin3)).Body["status"]);
            Assert.Equal(409, (await LaptopWork.DecideChangeAsync(c, change, false, "too late", Admin3)).Status);

            // The QC decision and the Final QC are older than the approved change: they no longer count.
            Assert.Equal("RECHECK_AFTER_CHANGE", await Status(laptop));
            Assert.Equal(409, (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw2-ec", AllPass(), NoNotes, "", "", Admin1)).Status);

            // A new Departmental QC decision after the change, then a new Final QC.
            await Upload(usb.Http, usb.Id, sn, InspectionMode.SoftwareQc, DateTime.UtcNow.AddMinutes(1), "lw2-qc", "Qc Two");
            Assert.Equal("READY_FOR_FINAL_QC", await Status(laptop));
            Assert.Equal("PASS", (await LaptopWork.RecordFinalQcAsync(c, laptop, "lw2-ec", AllPass(), NoNotes, "", "", Admin1)).Body["outcome"]);

            // A rejected change does not invalidate anything, and a rejection needs a reason.
            var second = Guid.Parse((string)(await LaptopWork.RecordChangeAsync(c, laptop, "Memory (RAM)", "8 GB module added", "customer order", "", "", "", Admin2)).Body["change_id"]);
            Assert.Equal(400, (await LaptopWork.DecideChangeAsync(c, second, false, "", Admin1)).Status);
            Assert.Equal("REJECTED", (await LaptopWork.DecideChangeAsync(c, second, false, "not done in the end", Admin1)).Body["status"]);
            Assert.NotEqual("RECHECK_AFTER_CHANGE", await Status(laptop));
        }
        finally { await LaptopWork.SetRequiredApprovalsAsync(c, "1", Admin1); }
    }

    [Fact]
    public async Task OnlyAnApprover_CountsAsAuthorizedForQcPass_AndUsbsReceiveTheList()
    {
        await Employee("lw3-qc", "Qc Three", "QC");
        await Employee("lw3-hw", "Hw Three", "Hardware");
        var usb = await _f.NewUsb("Laptop work approvers");
        string tail = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        await using var c = await _f.Db.OpenAsync();
        try
        {
            // Nobody marked: the QC department's employees are the approvers.
            await Sql.ExecAsync(c, null, "UPDATE users SET qc_approver = false WHERE qc_approver");
            Assert.True(await LaptopWork.IsQcApproverAsync(c, null, "lw3-qc"));
            Assert.False(await LaptopWork.IsQcApproverAsync(c, null, "lw3-hw"));
            Assert.False(await LaptopWork.IsQcApproverAsync(c, null, ""));
            var byHw = await Upload(usb.Http, usb.Id, "LWA" + tail, InspectionMode.SoftwareQc, T0, "lw3-hw", "Hw Three");
            Assert.False(await _f.ScalarAsync<bool>("SELECT qc_authorized FROM inspections WHERE laptop_id = @l", ("l", byHw)));
            Assert.Contains(await LaptopWork.QcDecisionsAsync(c, true), r => (string)r["laptop_id"] == byHw.ToString());

            // Once someone is marked, only marked employees are approvers.
            Assert.Equal(200, (await LaptopWork.SetQcApproverAsync(c, "lw3-hw", true, Admin1)).Status);
            Assert.True(await LaptopWork.IsQcApproverAsync(c, null, "lw3-hw"));
            Assert.False(await LaptopWork.IsQcApproverAsync(c, null, "lw3-qc"));
            var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
            var list = ((List<object>)beat["qc_approvers"]).Cast<string>().ToList();
            Assert.Contains("lw3-hw", list); Assert.DoesNotContain("lw3-qc", list);
            Assert.Equal(404, (await LaptopWork.SetQcApproverAsync(c, "nobody-here", true, Admin1)).Status);
            // An earlier decision is not judged again.
            Assert.False(await _f.ScalarAsync<bool>("SELECT qc_authorized FROM inspections WHERE laptop_id = @l", ("l", byHw)));
        }
        finally { await Sql.ExecAsync(c, null, "UPDATE users SET qc_approver = false WHERE qc_approver"); }
    }

    private static string Csrf(string html) => System.Text.RegularExpressions.Regex.Match(html, "name=\"csrf\" value=\"([^\"]+)\"").Groups[1].Value;

    [Fact]
    public async Task InTheBrowser_FinalQcIsRecordedThroughTheForm_AndTheLaptopPageShowsItsHistory()
    {
        await Employee("lw4-qc", "Qc Four", "QC");
        await Employee("lw4-ec", "Ecom <b>Four</b>", "E-Commerce");
        var usb = await _f.NewUsb("Laptop work pages");
        string sn = "LWPAGE" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        var laptop = await Upload(usb.Http, usb.Id, sn, InspectionMode.SoftwareQc, T0, "lw4-qc", "Qc Four");

        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", "hardware pages test", "test");
        var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = "hardware pages test" }));

        string form = await b.GetStringAsync("/dashboard/laptops/" + laptop + "/final-qc");
        Assert.Contains("Physical condition", form); Assert.Contains("Customer setup", form);
        Assert.Contains("Ecom &lt;b&gt;Four&lt;/b&gt;", form);                 // names are escaped
        Assert.DoesNotContain("value=\"lw4-qc\"", form);                      // the QC decision-maker is not offered
        var fields = LaptopWork.FinalItems.ToDictionary(i => "r_" + i.Id, i => "PASS");
        fields["employee"] = "lw4-ec"; fields["order"] = "ORD-77";
        // Without the CSRF token nothing is recorded.
        var refused = await b.PostAsync("/dashboard/laptops/" + laptop + "/final-qc", new FormUrlEncodedContent(fields));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM final_qc_checks WHERE laptop_id = @l", ("l", laptop)));
        fields["csrf"] = Csrf(form);
        var ok = await b.PostAsync("/dashboard/laptops/" + laptop + "/final-qc", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Contains("ok=1", ok.Headers.Location.ToString());
        Assert.Equal("READY_FOR_SALE", await Status(laptop));
        Assert.Equal("touhidul", await _f.ScalarAsync<string>("SELECT recorded_by FROM final_qc_checks WHERE laptop_id = @l", ("l", laptop)));

        string page = await b.GetStringAsync("/dashboard/laptops/" + laptop);
        Assert.Contains("Ready for sale", page); Assert.Contains("Final QC", page); Assert.Contains("Record a hardware change", page);
        foreach (string url in new[] { "/dashboard/work?status=READY_FOR_SALE&q=" + sn, "/dashboard/qc-approvals", "/dashboard/final-qc", "/dashboard/changes" })
            Assert.Contains(url.StartsWith("/dashboard/work") ? sn : "<h2>", await b.GetStringAsync(url));
        // Signed out: nothing is shown.
        var anon = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await anon.GetAsync("/dashboard/work")).StatusCode);
    }
}
