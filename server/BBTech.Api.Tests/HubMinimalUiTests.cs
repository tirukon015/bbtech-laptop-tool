using System.Net;
using System.Text.RegularExpressions;
using BBTech.Core.Records;
using BBTech.Core.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// The minimal Hub (seven sections): nothing that existed is lost, employee figures use employee references and latest
/// revisions, the inspection history keeps its revisions, and the USB lifecycle is reachable from the list.
/// </summary>
public sealed class HubMinimalUiTests : IClassFixture<ApiFixture>
{
    private const string Password = "correct horse battery", Tz = "Asia/Kuala_Lumpur";
    private readonly ApiFixture _f;
    public HubMinimalUiTests(ApiFixture f) { _f = f; }

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var r = await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return b;
    }

    private static string Csrf(string html) => Regex.Match(html, "name=\"csrf\" value=\"([0-9a-f]{64})\"").Groups[1].Value;

    private static Task<HttpResponseMessage> Post(HttpClient b, string url, string csrf, params (string, string)[] fields)
    {
        var d = fields.ToDictionary(x => x.Item1, x => x.Item2);
        d["csrf"] = csrf;
        return b.PostAsync(url, new FormUrlEncodedContent(d));
    }

    private static string Sidebar(string html) => Regex.Match(html, "<nav class=\"main\"[^>]*>(.*?)</nav>", RegexOptions.Singleline).Groups[1].Value;

    // ------------------------------------------------------------------ navigation

    /// <summary>Every page the Hub had before the redesign (2.4.2), by address.</summary>
    private static readonly string[] EarlierPages =
    {
        "/dashboard", "/dashboard/inspections", "/dashboard/work", "/dashboard/qc-approvals", "/dashboard/final-qc", "/dashboard/changes", "/dashboard/list?figure=unique_laptops",
        "/dashboard/hardware", "/dashboard/returns", "/dashboard/analytics", "/dashboard/employees", "/dashboard/departments", "/dashboard/usbs", "/dashboard/activations",
        "/dashboard/general-testing", "/dashboard/config", "/dashboard/wifi", "/dashboard/connect", "/dashboard/updates", "/dashboard/settings", "/dashboard/sync", "/dashboard/backups",
        "/dashboard/recovery", "/dashboard/itms", "/dashboard/connections", "/dashboard/audit", "/dashboard/health", "/dashboard/accounts", "/dashboard/signin-settings", "/dashboard/account", "/dashboard/usb-groups",
    };

    [Fact]
    public async Task TheSidebar_HasExactlyTheElevenSections_InOrder()
    {
        var b = await SignedIn();
        var labels = Regex.Matches(Sidebar(await b.GetStringAsync("/dashboard")), "<span class=\"label\">(.*?)</span>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
        Assert.Equal(new[] { "Overview", "Laptop Traceability", "Laptop Lifecycle", "Employee Activity", "USB Management", "Submissions", "ITMS API Connections",
            "Downloads", "Activity History", "System Settings", "Help & Support" }, labels);   // 2.17.0: Downloads; 2.18.0: Help & Support
    }

    [Fact]
    public async Task EveryEarlierPage_StillOpens_AndIsReachableFromItsSection()
    {
        var b = await SignedIn();
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        string home = await b.GetStringAsync("/dashboard");
        foreach (Match section in Regex.Matches(Sidebar(home), "href=\"([^\"]+)\""))
        {
            string href = WebUtility.HtmlDecode(section.Groups[1].Value);
            var r = await b.GetAsync(href);
            Assert.True(r.StatusCode == HttpStatusCode.OK, href + " → " + (int)r.StatusCode);
            reachable.Add(href);
            string html = await r.Content.ReadAsStringAsync();
            foreach (Match tab in Regex.Matches(Regex.Match(html, "<nav class=\"(?:tabs|subnav)\"[^>]*>(.*?)</nav>", RegexOptions.Singleline).Groups[1].Value, "href=\"([^\"]+)\""))
                reachable.Add(WebUtility.HtmlDecode(tab.Groups[1].Value));
        }
        foreach (string page in EarlierPages)
        {
            Assert.True(reachable.Contains(page), page + " is not in the sidebar or in a section's tabs");
            var r = await b.GetAsync(page);
            string html = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode == HttpStatusCode.OK, page + " → " + (int)r.StatusCode);
            // The page knows which section it belongs to: one sidebar entry is marked, and a tab when the section has several pages.
            Assert.Single(Regex.Matches(Sidebar(html), "class=\"item on\""));
            // 2.15.0: Submissions, ITMS API Connections and Activity History are sidebar entries of their own, so they have no tab to mark.
            if (page is not ("/dashboard" or "/dashboard/itms" or "/dashboard/connect" or "/dashboard/audit")) Assert.Contains("class=\"on\" aria-current=\"page\"", html);
        }
        // The new pages open as well, and a detail page keeps its section marked.
        foreach (string page in new[] { "/dashboard/performance", "/dashboard/reports", "/dashboard/performance?period=year", "/dashboard/reports?period=custom&from=2025-01-01&to=2025-01-31" })
            Assert.Equal(HttpStatusCode.OK, (await b.GetAsync(page)).StatusCode);
        var usb = await _f.NewUsb("Section USB");
        Assert.Matches("class=\"item on\"[^>]*href=\"/dashboard/usbs\"", Sidebar(await b.GetStringAsync("/dashboard/usbs/" + usb.Id)));
    }

    [Fact]
    public async Task TheDashboard_ShowsFiveFigures_Alerts_TheTrend_RecentWork_AndQcState()
    {
        var b = await SignedIn();
        string html = await b.GetStringAsync("/dashboard?period=year");
        Assert.Equal(5, Regex.Matches(html, "class=\"fig[ \"]").Count);
        foreach (string label in new[] { "Total inspections", "Unique laptops", "Passed", "Failed", "Incomplete" }) Assert.Contains("<div class=\"l\">" + label + "</div>", html);
        Assert.Contains("<h3>Needs attention</h3>", html);
        Assert.Contains("<h4>Inspections per ", html);
        // 2.6.0: the latest inspections and the QC state are cards on the Dashboard, each leading to its full page.
        Assert.Contains("<h3>Recent inspections</h3>", html);
        // 2.12.2: the card shows the whole flow, not QC counters. Stages after "Received by ITMS" come from ITMS only.
        Assert.Contains("<h3>Workflow</h3>", html);
        foreach (string tile in new[] { "Laptops inspected", "Waiting to reach ITMS", "Received by ITMS", "Pending initial QC", "E-commerce", "Pending Final QC", "Approved for delivery", "Sold" }) Assert.Contains("<span>" + tile + "</span>", html);
        foreach (string gone in new[] { "QC pending", "QC completed", "QC failed: rework" }) Assert.DoesNotContain("<span>" + gone + "</span>", html);
        Assert.Contains("href=\"/dashboard/itms?outcome=received\"", html);
        Assert.Contains("<a href=\"/dashboard/work\">Laptop status</a>", html);   // the USB-recorded Hardware and Software/QC work is one click away
        foreach (string moved in new[] { "System status", "<h3>USB devices</h3>", "Laptops by status" }) Assert.DoesNotContain(moved, html);
        // What left the Dashboard is on Reports: every figure of the period.
        string reports = await b.GetStringAsync("/dashboard/reports?period=year");
        foreach (string label in new[] { "Repeat inspections", "Identity unverified", "Waiting for ITMS", "Department mismatches", "Clock suspect" }) Assert.Contains(label, reports);
        Assert.True(Regex.Matches(reports, "class=\"fig[ \"]").Count > 15);
    }

    // ------------------------------------------------------------------ employee performance

    private static readonly ReportPeriod March = new("custom", new DateOnly(2024, 3, 1), new DateOnly(2024, 4, 1));
    private const string MarchQuery = "period=custom&from=2024-03-01&to=2024-03-31";

    private async Task<SealedInspection> Add(HttpClient usb, string usbId, string serial, int day, string name, string employeeId, string employeeRef, string failTest = null)
    {
        var doc = PlatformTestKit.Document(serial: serial, usb: usbId, completed: new DateTime(2024, 3, day, 4, 0, 0, DateTimeKind.Utc), failTest: failTest);
        doc.Operator = new OperatorAttribution { EmployeeId = employeeId, EmployeeRef = employeeRef, Name = name, Department = Departments.Hardware, ExpectedDepartment = Departments.Hardware };
        var s = SealedInspection.Seal(doc);
        Assert.Equal(HttpStatusCode.Created, (await usb.Upload(s)).Status);
        return s;
    }

    [Fact]
    public async Task EmployeePerformance_CountsByEmployeeReference_AndLatestRevisionOnly()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("Performance USB");
        await using (var c = await _f.Db.OpenAsync())
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "perf-u1", EmployeeNumber = "P-001", Name = "Aisha Rahman", Role = "Technician", Departments = { "Hardware" } }, "test"));
        // perf-u1: three inspections of two laptops, one of them failed, one corrected afterwards (a second revision).
        var first = await Add(usb.Http, usb.Id, "PERF-A", 4, "Aisha Rahman", "P-001", "perf-u1");
        await Add(usb.Http, usb.Id, "PERF-A", 5, "Aisha Rahman", "P-001", "perf-u1", failTest: "Battery");
        await Add(usb.Http, usb.Id, "PERF-B", 5, "Aisha Rahman", "P-001", "perf-u1");
        var correction = first.Revise("Keyboard result was entered wrongly");
        correction.Tests.Single(t => t.TestId == "Keyboard").Status = TestStatus.Fail;
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(correction))).Status);
        // perf-u1 is renamed afterwards: the earlier inspections stay hers. A new employee then takes the old name.
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "perf-u1", EmployeeNumber = "P-001", Name = "Aisha Binti Rahman", Role = "Technician", Departments = { "Hardware" } }, "test"));
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "perf-u2", EmployeeNumber = "P-002", Name = "Aisha Rahman", Role = "Technician", Departments = { "Hardware" } }, "test"));
        }
        // perf-u2 (same name as perf-u1 used to have): one inspection with a reference, one older record that only carries the employee number.
        await Add(usb.Http, usb.Id, "PERF-C", 6, "Aisha Rahman", "P-002", "perf-u2");
        await Add(usb.Http, usb.Id, "PERF-D", 7, "A. Rahman", "P-002", null);
        // Nobody the Hub knows.
        await Add(usb.Http, usb.Id, "PERF-E", 8, "Visitor", "X-999", null);

        List<Dictionary<string, object>> rows; Dictionary<string, object> figures;
        await using (var c = await _f.Db.OpenAsync())
        {
            rows = await EmployeePerformance.RankingAsync(c, March, Tz);
            figures = (Dictionary<string, object>)(await Dashboard.SummaryAsync(c, March, Tz))["figures"];
        }
        var u1 = rows.Single(r => (string)r["emp_id"] == "perf-u1"); var u2 = rows.Single(r => (string)r["emp_id"] == "perf-u2"); var none = rows.Single(r => r["emp_id"] == null);
        Assert.Equal("Aisha Binti Rahman", u1["name"]);                 // the current name, one row: a rename does not split her
        Assert.Equal(3L, u1["inspections"]);                           // the correction is not a fourth inspection
        Assert.Equal(2L, u1["unique_laptops"]);
        Assert.Equal(1L, u1["passed"]); Assert.Equal(2L, u1["failed"]); // the corrected one now counts as failed, once
        Assert.Equal(2L, u1["active_days"]);
        Assert.Equal(2L, u2["inspections"]);                           // the person who now has her old name is a separate row; the older record is matched by employee number
        Assert.Equal(1L, none["inspections"]);
        // Every latest inspection is attributed exactly once: the rows add up to the Dashboard's total.
        Assert.Equal(figures["total_inspections"], rows.Sum(r => (long)r["inspections"]));
        Assert.Equal(6L, figures["total_inspections"]);

        string page = await b.GetStringAsync("/dashboard/performance?" + MarchQuery);
        Assert.Contains("Aisha Binti Rahman", page);
        Assert.Contains("href=\"/dashboard/employees/perf-u1/history?", page);
        Assert.Contains("Not linked to an employee", page);
        // The employee's own page: the same figures, a trend, and her inspections with their revision.
        string own = await b.GetStringAsync("/dashboard/employees/perf-u1/history?" + MarchQuery);
        Assert.Matches("<div class=\"n\">3</div><div class=\"l\">inspections</div>", own);
        Assert.Matches("<div class=\"n\">2</div><div class=\"l\">unique laptops</div>", own);
        Assert.Matches("<div class=\"n\">2</div><div class=\"l\">failed</div>", own);
        Assert.Contains("class=\"chart\"", own);
        Assert.Equal(3, Regex.Matches(own, "href=\"/dashboard/inspections/[0-9a-f-]{36}\"").Count);
        // Another period shows nothing of March.
        Assert.Contains("No inspection in this period", await b.GetStringAsync("/dashboard/employees/perf-u1/history?period=custom&from=2024-05-01&to=2024-05-31"));
        // The admin API's analytics keeps its shape (operators grouped as before): the contract is unchanged.
        var (st, api) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Get, "/v2/admin/analytics?" + MarchQuery);
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.True(api.ContainsKey("operators"));
    }

    // ------------------------------------------------------------------ inspection history

    [Fact]
    public async Task InspectionHistory_ListsCurrentRevisions_AndKeepsEveryRevisionTraceable()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("History USB");
        var r1 = SealedInspection.Seal(PlatformTestKit.Document(serial: "HISTREV01", usb: usb.Id, completed: new DateTime(2024, 6, 3, 4, 0, 0, DateTimeKind.Utc)));
        var draft = r1.Revise("Battery result was entered wrongly");
        draft.Tests.Single(t => t.TestId == "Battery").Status = TestStatus.Fail;
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(r1)).Status);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(draft))).Status);
        string id = r1.InspectionId.ToString(), link = "href=\"/dashboard/inspections/" + id + "\"";

        string current = await b.GetStringAsync("/dashboard/inspections?q=HISTREV01");
        Assert.Single(Regex.Matches(current, Regex.Escape(link)));
        Assert.Contains("2 <span class=\"muted\">of 2</span>", current);
        string all = await b.GetStringAsync("/dashboard/inspections?q=HISTREV01&revisions=all");
        Assert.Equal(2, Regex.Matches(all, Regex.Escape(link)).Count);
        Assert.Contains("superseded", all);
        // Both revisions stay stored, and the inspection's own page still shows them.
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE inspection_id = @i", ("i", Guid.Parse(id))));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/inspections/" + id)).StatusCode);
        // The export says which revision each row is.
        string csv = await b.GetStringAsync("/dashboard/inspections.csv?q=HISTREV01");
        Assert.Contains("\"Revision\",\"Current revision\"", csv);
        Assert.Equal(2, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);                     // header + the current revision
        string csvAll = await b.GetStringAsync("/dashboard/inspections.csv?q=HISTREV01&revisions=all");
        Assert.Equal(3, csvAll.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("no (superseded)", csvAll);
    }

    // ------------------------------------------------------------------ USB lifecycle

    [Fact]
    public async Task UsbLifecycle_IsReachableFromTheList_Confirmed_Audited_AndRetiredUsbsAreKeptButHidden()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("Lifecycle stick 7Q");
        string open = "/dashboard/usbs/" + usb.Id;
        string Row(string html) => Regex.Match(html, "<td><span class=\"usbcell\"><span class=\"usbid\"><span class=\"mono\">" + Regex.Escape(usb.Id) + "</span>.*?</tr>", RegexOptions.Singleline).Value;

        string list = await b.GetStringAsync("/dashboard/usbs");
        string row = Row(list);
        foreach (string action in new[] { ">Open</a>", "action?do=suspend\">Disable (suspend)</a>", "action?do=lost\">Mark lost</a>", "action?do=retire\">Archive (retire)</a>", "action?do=revoke\">Revoke credential</a>" }) Assert.Contains(action, row);
        // The three operations are told apart on the page.
        foreach (string term in new[] { "Retire (remove from use)", "Revoke credential", "Eject from Windows" }) Assert.Contains("<b>" + term + "</b>", list);

        // A destructive action is a confirmation page first: opening it changes nothing.
        string ask = await b.GetStringAsync(open + "/action?do=suspend");
        Assert.Contains("Suspend this USB", ask);
        Assert.Equal("ACTIVE", await _f.ScalarAsync<string>("SELECT status FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(open + "/action?do=delete")).StatusCode);
        // Suspend: uploads refused, key kept.
        string csrf = Csrf(ask);
        Assert.Contains("ok=1", (await Post(b, open + "/status", csrf, ("status", "SUSPENDED"), ("reason", "bench closed"))).Headers.Location!.OriginalString);
        var doc = SealedInspection.Seal(PlatformTestKit.Document(serial: "LIFECYC01", usb: usb.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Upload(doc)).Status);
        Assert.Contains("action?do=activate\">Enable (make active)</a>", Row(await b.GetStringAsync("/dashboard/usbs")));
        // Reactivate: uploads accepted again.
        Assert.Contains("ok=1", (await Post(b, open + "/status", csrf, ("status", "ACTIVE"), ("reason", "bench open"))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(doc)).Status);
        // Revoke credential: the key stops working, the status stays.
        Assert.Contains("Revoke the credential", await b.GetStringAsync(open + "/action?do=revoke"));
        Assert.Contains("ok=1", (await Post(b, open + "/revoke", csrf, ("reason", "key copied"))).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);
        Assert.Equal("ACTIVE", await _f.ScalarAsync<string>("SELECT status FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(2, await _f.ScalarAsync<int>("SELECT generation FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        // Mark lost, then retire.
        Assert.Contains("ok=1", (await Post(b, open + "/status", csrf, ("status", "LOST"), ("reason", "left in a taxi"))).Headers.Location!.OriginalString);
        string lost = Row(await b.GetStringAsync("/dashboard/usbs"));
        Assert.DoesNotContain("do=revoke", lost); Assert.Contains("do=retire", lost);
        Assert.Contains("cannot be undone", await b.GetStringAsync(open + "/action?do=retire"));
        Assert.Contains("ok=1", (await Post(b, open + "/status", csrf, ("status", "RETIRED"), ("reason", "written off"))).Headers.Location!.OriginalString);

        // Retired: hidden by default, shown on request, with no actions left but Open.
        string hidden = await b.GetStringAsync("/dashboard/usbs");
        Assert.Equal("", Row(hidden));
        Assert.Matches("Show retired \\([1-9][0-9]*\\)", hidden);
        string shown = Row(await b.GetStringAsync("/dashboard/usbs?retired=1"));
        Assert.Contains("Lifecycle stick 7Q", shown);
        Assert.DoesNotContain("action?do=", shown);
        Assert.Contains("does not apply", await b.GetStringAsync(open + "/action?do=activate"));
        Assert.Contains("ok=0", (await Post(b, open + "/status", csrf, ("status", "ACTIVE"), ("reason", "changed my mind"))).Headers.Location!.OriginalString);
        // Nothing was deleted: the USB, its history, its inspection and the audit trail are all there.
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE registration_id = @r AND status = 'RETIRED'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspections WHERE usb_registration_id = @r", ("r", usb.Id)));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync(open)).StatusCode);
        foreach (string type in new[] { "REGISTERED", "STATUS_SUSPENDED", "STATUS_ACTIVE", "REISSUED", "STATUS_LOST", "STATUS_RETIRED" })
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = @t", ("r", usb.Id), ("t", type)));
        Assert.Equal(4L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_STATUS_CHANGED' AND target = @r", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_STATUS_CHANGED' AND target = @r AND new_value = 'RETIRED' AND details = 'written off'", ("r", usb.Id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_REISSUED' AND target = @r", ("r", usb.Id)));
        string audit = await b.GetStringAsync("/dashboard/audit?action=USB_STATUS");
        Assert.Contains(usb.Id, audit);
        // Search in the list.
        Assert.Contains("No USB matches", await b.GetStringAsync("/dashboard/usbs?q=no-such-stick-zz"));
    }

    // ------------------------------------------------------------------ nothing mandatory was lost

    [Fact]
    public async Task MandatoryTests_AreUnchanged_AndStillManagedFromTheHub()
    {
        var set = TestDefinitionSet.BuiltIn();
        var mandatory = set.ForDepartment(Departments.Hardware).Where(d => d.AssignmentFor(Departments.Hardware)?.Mandatory == true).Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Battery", "Display", "Keyboard", "ScreenColour", "Storage", "Touchpad" }, mandatory);
        var usb = await _f.NewUsb("Definitions USB");
        var (st, served) = await usb.Http.Send(HttpMethod.Get, "/v2/test-definitions");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.NotNull(served);
        var b = await SignedIn();
        string page = await b.GetStringAsync("/dashboard/general-testing");
        Assert.Matches("class=\"item on\"[^>]*href=\"/dashboard/settings\"", Sidebar(page));       // 2.15.0: General Testing sits under System Settings
        foreach (string id in mandatory) Assert.Contains(id, page);
    }

    // ------------------------------------------------------------------ 2.6.0 application shell and design system

    [Fact]
    public async Task TheShell_HasTheSidebarGroups_TheTopBar_TheAccountArea_AndLiveFigures()
    {
        var b = await SignedIn();
        string html = await b.GetStringAsync("/dashboard/usbs");
        // Eleven sections in three groups, in the agreed order (2.15.0: the owner's list; 2.17.0: Downloads; 2.18.0: Help & Support).
        Assert.Equal(new[] { "Overview", "Operations", "System" }, Regex.Matches(html, "<span class=\"gl\">([^<]+)</span>").Select(m => m.Groups[1].Value).ToArray());
        Assert.Equal(11, Regex.Matches(Sidebar(html), "class=\"item").Count);
        // Top bar: search opens a laptop's history on an exact serial number and the inspection history otherwise; the quick tasks are links to existing pages.
        Assert.Contains("<form class=\"topsearch\" method=\"get\" action=\"/dashboard/find\" role=\"search\">", html);
        Assert.Contains("aria-label=\"Find a laptop or inspection\"", html);
        foreach (string href in new[] { "/dashboard/usbs#activate", "/dashboard/employees#add", "/dashboard/returns", "/dashboard/connect/new", "/dashboard/reports" }) Assert.Contains("<a href=\"" + href + "\">", html);
        Assert.Contains("role=\"group\" aria-label=\"Colour theme\"", html);
        // Account area: initials, name, role, sign-out as a POST with the session's protection (no link signs anyone out).
        Assert.Matches("<span class=\"avatar\" aria-hidden=\"true\">[A-Z?]{1,2}</span>", html);
        Assert.Contains("<form method=\"post\" action=\"/dashboard/logout\">", html);
        // Figures come from the database, not from the page: no inspection today, and the active USBs are counted.
        long active; await using (var c = await _f.Db.OpenAsync()) active = (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM usb_devices WHERE status = 'ACTIVE'");
        Assert.Matches("class=\"sidestat\"[^>]*><b>\\d+</b> inspections? today", html);
        Assert.Contains(" of " + active + " USBs synced today</a>", html);
        // The targets of the quick tasks exist.
        Assert.Contains("<h3 id=\"activate\">Activate a USB</h3>", html);
        Assert.Contains("id=\"add\"", await b.GetStringAsync("/dashboard/employees"));
        Assert.Contains("name=\"base_url\"", await b.GetStringAsync("/dashboard/connect/new"));
    }

    [Fact]
    public async Task ASectionCount_AppearsOnlyWhenSomethingWaits()
    {
        var b = await SignedIn();
        var usb = await _f.NewUsb("Count USB");
        await using (var c = await _f.Db.OpenAsync()) await Sql.ExecAsync(c, null, "UPDATE usb_devices SET status = 'SUSPENDED' WHERE registration_id = @r", ("r", usb.Id));
        string html = await b.GetStringAsync("/dashboard");
        Assert.Matches("href=\"/dashboard/usbs\"[^>]*>.*?<span class=\"count\" title=\"\\d+ need attention\">", Sidebar(html));
        await using (var c = await _f.Db.OpenAsync()) await Sql.ExecAsync(c, null, "UPDATE usb_devices SET status = 'ACTIVE' WHERE registration_id = @r", ("r", usb.Id));
    }

    [Fact]
    public async Task ThePageHead_HasCrumbTitleAndDescription_AndSettingsUseAListBesideThePage()
    {
        var b = await SignedIn();
        string usbs = await b.GetStringAsync("/dashboard/usbs");
        Assert.Matches("<header class=\"head\"><div><div class=\"crumb\">USB Management › USB devices</div><h2>[^<]+</h2><p class=\"lead\">", usbs);
        Assert.Contains("<nav class=\"tabs\" aria-label=\"USB Management\">", usbs);
        string settings = await b.GetStringAsync("/dashboard/settings");
        Assert.Contains("<div class=\"split\"><nav class=\"subnav\" aria-label=\"System Settings\">", settings);
        Assert.Equal(new[] { "Configuration", "Operations", "Access" }, Regex.Matches(settings, "<span class=\"tgl\">([^<]+)</span>").Select(m => m.Groups[1].Value).ToArray());
        Assert.Contains("<a href=\"/dashboard/settings\" class=\"on\" aria-current=\"page\">Settings</a>", settings);
        Assert.DoesNotContain("environment file, never here", settings);
    }

    [Fact]
    public async Task TheDesignSystem_IsOneStylesheet_WithItsOwnFont_AndNoInlineStyles()
    {
        var b = await SignedIn();
        var page = await b.GetAsync("/dashboard");
        string html = await page.Content.ReadAsStringAsync();
        string csp = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("font-src 'self'", csp);
        Assert.Contains("style-src 'self'", csp);
        Assert.DoesNotContain(" style=\"", html);                                    // nothing the policy would refuse
        Assert.Single(Regex.Matches(html, "<link rel=\"stylesheet\""));
        string css = await b.GetStringAsync(Regex.Match(html, "/dashboard/assets/hub\\.css\\?v=[0-9a-f]+").Value);
        foreach (string token in new[] { "--accent:#0c7fab", "--sky:#20a9d6", "--side-bg:#102536", "--r-card:20px", "prefers-reduced-motion:reduce", "@media print" }) Assert.Contains(token, css);
        // The font is served by the Hub itself and cached by its content.
        string font = Regex.Match(css, "url\\((urbanist\\.woff2\\?v=[0-9a-f]+)\\)").Groups[1].Value;
        Assert.NotEmpty(font);
        var f = await b.GetAsync("/dashboard/assets/" + font);
        Assert.Equal("font/woff2", f.Content.Headers.ContentType.MediaType);
        Assert.Contains("immutable", f.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task ApiConnections_AreCards_ThatNeverShowACredential()
    {
        var b = await SignedIn();
        await _f.ItmsWebsite();
        string html = await b.GetStringAsync("/dashboard/connect");
        Assert.Contains("<div class=\"conns\">", html);
        Assert.Matches("<div class=\"conn[ \"]", html); Assert.Contains("href=\"/dashboard/connect/itms\"", html);
        Assert.Contains("https://itms.example.test", html); Assert.Contains("Connected", html);
        Assert.DoesNotContain("type=\"password\" value=\"", html); Assert.DoesNotContain("0123456789abcd", html);
        // The old address of this page leads here.
        var old = await b.GetAsync("/dashboard/api");
        Assert.Equal(HttpStatusCode.Redirect, old.StatusCode); Assert.Equal("/dashboard/connect", old.Headers.Location!.OriginalString);
    }
}
