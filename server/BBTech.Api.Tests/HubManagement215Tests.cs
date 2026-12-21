using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BBTech.Api;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.15.0: the management functions of the Inspection Hub. One registration per USB (by name and by the stick's own
/// serial number, decided by the database), editing a registration, acting on many USBs at once with a result per
/// USB, the lifecycle counts ITMS reports for the seven stages and the list behind each, managing submissions and
/// what Retry really does, and what the ITMS API Connections page shows. Every change is Super Admin only, decided
/// by the server. The ITMS website is a stand-in inside the test; test-only keys and addresses.
/// </summary>
public sealed class HubManagement215Tests : IClassFixture<ApiFixture>, IDisposable
{
    private const string Key = "test-only-mgmt-key-0123456789abcd", Password = "a long test password 1";
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-mgmt-" + Guid.NewGuid().ToString("N"));
    private readonly DateTime _now = new DateTime(2023, 7, 10, 6, 0, 0, DateTimeKind.Utc);
    public HubManagement215Tests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plain-admin", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    // ------------------------------------------------------------------ the stand-in ITMS website

    /// <summary>
    /// An ITMS website as the lifecycle contract describes it: the connection test, the request status question and
    /// the lifecycle counts and lists. Each host can be made an older ITMS (404), broken (500) or unreachable.
    /// </summary>
    private sealed class StandInItms : HttpMessageHandler
    {
        public static readonly (string Key, string Label, long Count, long? Pending, long? Blocked)[] Stages =
        {
            ("hardware", "Hardware Inspection", 12, 3, 1), ("software", "Software Testing", 7, 2, null), ("initial_qc", "Initial QC", 5, 5, 0), ("inventory", "Inventory", 1234, null, null),
            ("ecommerce", "E-commerce", 41, 6, 2), ("final_testing", "Final Testing", 9, 4, 1), ("final_qc", "Final QC", 3, 3, null),
        };
        public readonly Dictionary<string, string> Mode = new();           // host -> "old" | "broken" | "down" | "html"
        public readonly HashSet<string> Has = new(StringComparer.OrdinalIgnoreCase);   // request ids this ITMS received
        public readonly List<(string Host, string Path, string Key, string Body)> Seen = new();
        public long Total = 57;

        private static object Stage((string Key, string Label, long Count, long? Pending, long? Blocked) s, int order) => new Dictionary<string, object>
        {
            ["key"] = s.Key, ["order"] = order, ["label"] = s.Label, ["itms_definition"] = "ITMS stage for " + s.Label, ["count"] = s.Count,
            ["pending"] = s.Pending, ["pending_label"] = s.Pending == null ? null : "waiting", ["blocked"] = s.Blocked, ["blocked_label"] = s.Blocked == null ? null : "returned",
        };

        private static HttpResponseMessage Json(HttpStatusCode code, object body) => new(code) { Content = new StringContent(JsonSerializer.Serialize(body)) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string host = request.RequestUri!.Host, path = request.RequestUri.AbsolutePath, key = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null;
            string body = await request.Content!.ReadAsStringAsync(ct);
            lock (Seen) Seen.Add((host, path, key, body));
            string mode = Mode.GetValueOrDefault(host, "");
            if (mode == "down") throw new HttpRequestException("connection refused");
            if (key != Key) return Json(HttpStatusCode.Unauthorized, new { success = false, code = "UNAUTHORIZED" });
            if (path == "/api/devices/requests") return Json((HttpStatusCode)422, new { success = false, code = "INVALID_REQUEST" });   // the connection test: key accepted, nothing stored
            if (path == ItmsRequestsApi.StatusPath)
            {
                if (mode == "broken") return Json(HttpStatusCode.InternalServerError, new { success = false, code = "LOOKUP_FAILED" });
                var ids = JsonDocument.Parse(body).RootElement.GetProperty("request_ids").EnumerateArray().Select(e => e.GetString()).ToList();
                return Json(HttpStatusCode.OK, new Dictionary<string, object>
                {
                    ["success"] = true,
                    ["statuses"] = ids.Select(id => Has.Contains(id)
                        ? new Dictionary<string, object> { ["request_id"] = id, ["received"] = true, ["stage"] = "QC1", ["channel"] = "FC", ["final_check_known"] = true, ["updated_at"] = "2026-12-21T02:00:00Z" }
                        : new Dictionary<string, object> { ["request_id"] = id, ["received"] = false }).ToList(),
                });
            }
            Assert.Equal(ItmsLifecycleApi.Path, path);
            if (mode == "old") return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>Not found</html>") };
            if (mode == "broken") return Json(HttpStatusCode.InternalServerError, new { success = false, code = "LOOKUP_FAILED", error = "db" });
            if (mode == "html") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in</html>") };
            var asked = JsonDocument.Parse(body).RootElement;
            if (!asked.TryGetProperty("stage", out var stageKey))
                return Json(HttpStatusCode.OK, new Dictionary<string, object> { ["success"] = true, ["generated_at"] = "2026-12-22T03:04:05Z", ["stages"] = Stages.Select((s, i) => Stage(s, i + 1)).ToList() });
            int at = Array.FindIndex(Stages, s => s.Key == stageKey.GetString());
            if (at < 0) return Json((HttpStatusCode)422, new { success = false, code = "INVALID_REQUEST" });
            int page = asked.TryGetProperty("page", out var p) ? p.GetInt32() : 1, size = asked.TryGetProperty("page_size", out var ps) ? ps.GetInt32() : 50;
            string search = asked.TryGetProperty("search", out var q) ? q.GetString() : "";
            long total = search == "nothing-like-this" ? 0 : Total;
            var laptops = Enumerable.Range(0, (int)Math.Max(0, Math.Min(size, total - (page - 1) * size))).Select(i => new Dictionary<string, object>
            {
                ["device_id"] = Guid.NewGuid().ToString(), ["stock_id"] = "STK" + ((page - 1) * size + i + 1), ["hw_serial"] = i == 0 ? null : "HWSER" + i, ["device_name"] = "Test Laptop <b>" + i + "</b>",
                ["itms_stage"] = "Hardware Check", ["status"] = i % 2 == 0 ? "waiting" : "in_progress", ["status_label"] = i % 2 == 0 ? "Waiting" : "In progress", ["channel"] = i % 3 == 0 ? "FC" : null,
                ["entered_stage_at"] = "2026-12-20T01:00:00Z", ["updated_at"] = i == 1 ? null : "2026-12-21T05:06:07Z",
            }).ToList();
            return Json(HttpStatusCode.OK, new Dictionary<string, object>
            {
                ["success"] = true, ["generated_at"] = "2026-12-22T03:04:05Z", ["stage"] = Stage(Stages[at], at + 1),
                ["statuses"] = new[] { new { key = "waiting", label = "Waiting" }, new { key = "in_progress", label = "In progress" } },
                ["total"] = total, ["page"] = page, ["page_size"] = size, ["laptops"] = laptops,
            });
        }
    }

    // ------------------------------------------------------------------ helpers

    private WebApplicationFactory<Program> AppWith(HttpMessageHandler itms) =>
        _f.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new IntegrationHttp(new HttpClient(itms)))));

    private async Task<(HttpClient Browser, string Csrf)> SignedIn(WebApplicationFactory<Program> app, string user = "touhidul", string role = "Super Admin")
    {
        await using (var c = await _f.Db.OpenAsync())
        {
            if (user != "touhidul") Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = user, EmployeeNumber = user.ToUpperInvariant(), Name = "Person " + user, Role = role }, "test"));
            await DashboardAuth.SetPasswordAsync(c, user, Password, "test");
        }
        var b = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/account");
        return (b, Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> Post(HttpClient b, string csrf, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

    private static string Told(HttpResponseMessage r) => Uri.UnescapeDataString(r.Headers.Location?.OriginalString ?? "");

    private async Task<(string Code, string Host)> Connection(StandInItms itms, string name, string environment = "test", bool enable = true)
    {
        string host = "mgmt-" + Guid.NewGuid().ToString("N").Substring(0, 10) + ".example.test";
        await using var c = await _f.Db.OpenAsync();
        var r = await ItmsConnections.SaveAsync(c, new HttpClient(itms), null, name, environment, "https://" + host, Key, false, Boss);
        Assert.Equal(200, r.Status);
        string code = (string)r.Body["code"];
        if (enable) Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return (code, host);
    }

    private async Task Assign(string usb, string code)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb, code, Boss)).Status);
    }

    private async Task SwitchOffEverything()
    {
        // The tests of this class share one database: a test that counts what was asked starts with no connection on.
        await _f.ExecAsync("UPDATE integrations SET enabled = false WHERE kind = 'ITMS'");
    }

    private Task<string> StatusOf(string usb) => _f.ScalarAsync<string>("SELECT status FROM usb_devices WHERE registration_id = @r", ("r", usb));

    private Task<long> Events(string usb, string type) => _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r AND type = @t", ("r", usb), ("t", type));

    private Task<long> Audits(string action, string target) => _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = @a AND target = @t", ("a", action), ("t", target));

    /// <summary>The bulk form: step 1 shows the confirmation and changes nothing, step 2 (with what that page holds) runs it.</summary>
    private async Task<(string ResultPage, string ConfirmPage)> Bulk(HttpClient b, string csrf, string action, IEnumerable<string> ids, string reason, string connection = null, params (string, string)[] filter)
    {
        var first = ids.Select(i => ("ids", i)).Concat(filter).Append(("action", action)).ToArray();
        var ask = await Post(b, csrf, "/dashboard/usbs/bulk", first);
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        string confirm = await ask.Content.ReadAsStringAsync();
        Assert.Contains("Nothing has been changed yet.", confirm);
        var fixedIds = Regex.Matches(confirm, "<input type=\"hidden\" name=\"ids\" value=\"([^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
        string selection = WebUtility.HtmlDecode(Regex.Match(confirm, "name=\"selection\" value=\"([^\"]*)\"").Groups[1].Value);
        var second = fixedIds.Select(i => ("ids", i)).Concat(new[] { ("action", action), ("confirm", "yes"), ("selection", selection), ("reason", reason ?? "") }).ToList();
        if (connection != null) second.Add(("connection", connection));
        var run = await Post(b, csrf, "/dashboard/usbs/bulk", second.ToArray());
        if (run.StatusCode != HttpStatusCode.Redirect) return (await run.Content.ReadAsStringAsync(), confirm);
        Assert.Matches("^/dashboard/usbs/bulk/[0-9]+$", run.Headers.Location!.OriginalString);
        return (await b.GetStringAsync(run.Headers.Location.OriginalString), confirm);
    }

    /// <summary>One line of the bulk result page: whether it succeeded and what is said beside it.</summary>
    private static (bool Ok, string Detail) Line(string resultPage, string usb)
    {
        var m = Regex.Match(resultPage, "<tr><td[^>]*><a href=\"/dashboard/usbs/" + Regex.Escape(Uri.EscapeDataString(usb)) + "\">.*?</tr>", RegexOptions.Singleline);
        Assert.True(m.Success, usb + " is not on the result page");
        return (m.Value.Contains("Succeeded</span>"), WebUtility.HtmlDecode(Regex.Replace(m.Value, "<[^>]+>", " ")));
    }

    private PlatformSyncClient Sync(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now) { Computer = ApiFixture.TestComputer };

    private async Task<(string Id, EnrollmentResult Enrolled, UsbRecordStore Store)> EnrolledUsb(string label)
    {
        var admin = _f.Client(_f.AdminKey, "touhidul");
        var (s, reg) = await admin.Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", label), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.OK, s);
        string id = (string)reg["registration_id"];
        var (cs, code) = await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + id + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "1.8.0", _f.Factory.CreateClient());
        var store = new UsbRecordStore(Path.Combine(_dir, label), () => _now);
        store.WriteRegistration(new UsbRegistrationInfo { RegistrationId = enrolled.RegistrationId, Generation = enrolled.Generation, Label = enrolled.Label });
        return (id, enrolled, store);
    }

    private static Dictionary<string, object> Stick(string serial, string volume = "1111-AAAA") =>
        new() { ["manufacturer"] = "TestVendor", ["product"] = "Test Stick", ["hardware_serial"] = serial, ["volume_serial"] = volume };

    // ------------------------------------------------------------------ one registration per USB

    [Fact]
    public async Task ASecondRegistrationWithTheSameName_IsRefused_ShowsTheExistingOne_AndChangesNothing()
    {
        var itms = new StandInItms();
        var (code, _) = await Connection(itms, "Dup House");
        var (b, csrf) = await SignedIn(_f.Factory);

        var made = await Post(b, csrf, "/dashboard/usbs", ("label", "Dup Bench 7"), ("department", "Hardware"), ("connection", code));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);                         // the page with the one-time enrollment code
        Assert.Contains("Activated BBT-USB-", await made.Content.ReadAsStringAsync());
        string id = await _f.ScalarAsync<string>("SELECT registration_id FROM usb_devices WHERE label = 'Dup Bench 7'");
        var before = await _f.RowAsync("SELECT label, status, department, integration_code, generation, workstation_id::text AS w, notes FROM usb_devices WHERE registration_id = @r", ("r", id));
        long events = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", id));

        // The same name again, written differently and with another destination and department: refused, nothing overwritten.
        var again = await Post(b, csrf, "/dashboard/usbs", ("label", "  dup   BENCH 7 "), ("department", ""), ("connection", HubPages.NoItmsValue));
        Assert.StartsWith("/dashboard/usbs?existing=" + id, again.Headers.Location!.OriginalString);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE bbtech_usb_name_key(label) = bbtech_usb_name_key('Dup Bench 7')"));
        var after = await _f.RowAsync("SELECT label, status, department, integration_code, generation, workstation_id::text AS w, notes FROM usb_devices WHERE registration_id = @r", ("r", id));
        Assert.Equal(before, after);
        Assert.Equal(events, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", id)));
        Assert.Equal(1L, await Audits("USB_DUPLICATE_REFUSED", id));

        // What the administrator is shown: the existing registration with its current information and a way to edit it.
        string page = await b.GetStringAsync(again.Headers.Location.OriginalString);
        string panel = Regex.Match(page, "<div class=\"confirm danger\" role=\"alert\" id=\"existing\">.*?</div></div>", RegexOptions.Singleline).Value;
        Assert.Contains("This USB is already registered", panel);
        Assert.Contains("No second registration was created, and the existing one was not changed.", panel);
        Assert.Contains(id, panel); Assert.Contains("Dup Bench 7", panel); Assert.Contains("Dup House", panel);
        Assert.Contains("href=\"/dashboard/usbs/" + id + "/edit\">Edit existing registration</a>", panel);

        // The API answers the same way, with the id of the existing registration.
        var (status, body) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", "DUP BENCH 7"), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("USB_ALREADY_REGISTERED", body["error"]); Assert.Equal(id, body["existing_registration_id"]); Assert.DoesNotContain("api_key", body.Keys);

        // Renaming another USB to that name is refused as well.
        var other = await _f.NewUsb("Dup Bench 8");
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/usbs/" + other.Id + "/edit", ("name", "Dup bench 7"), ("department", "Hardware"), ("notes", ""), ("connection", ""))));
        Assert.Equal("Dup Bench 8", await _f.ScalarAsync<string>("SELECT label FROM usb_devices WHERE registration_id = @r", ("r", other.Id)));

        // An archived (retired) USB no longer holds its name: the record stays, and the name can be registered again.
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await UsbRegistry.SetStatusAsync(c, id, "RETIRED", "test: stick destroyed", "touhidul")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Post(b, csrf, "/dashboard/usbs", ("label", "Dup Bench 7"), ("department", "Hardware"), ("connection", HubPages.NoItmsValue))).StatusCode);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE label = 'Dup Bench 7'"));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE label = 'Dup Bench 7' AND status <> 'RETIRED'"));
    }

    [Fact]
    public async Task SimultaneousRegistrationsOfOneName_CreateExactlyOneRegistration()
    {
        const string name = "Race Bench 1";
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            await using var c = await _f.Db.OpenAsync();
            return await UsbRegistry.RegisterAsync(c, i % 2 == 0 ? name : "race  bench 1", "Hardware", "", "", "touhidul");
        }));
        Assert.Single(answers, a => a.Status == 200);
        Assert.Equal(11, answers.Count(a => a.Status == 409 && (string)a.Body["error"] == UsbRegistry.AlreadyRegisteredCode));
        string id = (string)answers.Single(a => a.Status == 200).Body["registration_id"];
        Assert.All(answers.Where(a => a.Status == 409), a => Assert.Equal(id, a.Body["existing_registration_id"]));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE bbtech_usb_name_key(label) = bbtech_usb_name_key(@n)", ("n", name)));
        Assert.Equal(1L, await Events(id, "REGISTERED"));

        // The database itself refuses a second row, whatever the application does.
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync(
            @"INSERT INTO usb_devices (registration_id, number, label, workstation_id, department, assigned_to, notes, registered_by)
              SELECT 'BBT-USB-9999', 9999, 'RACE BENCH 1', workstation_id, '', '', '', 'test' FROM usb_devices WHERE registration_id = @r", ("r", id)));
        Assert.Equal("23505", ex.SqlState);
    }

    [Fact]
    public async Task TheSameStickUnderASecondRegistration_IsHeld_TheFirstIsUntouched_AndOnlyASuperAdminCanSettleIt()
    {
        var first = await EnrolledUsb("Twin A");
        var second = await EnrolledUsb("Twin B");
        var one = Sync(first.Enrolled.ApiKey); one.UsbIdentity = Stick("TWIN-SERIAL-00042");
        Assert.True((await one.SyncAsync(first.Store, "1.8.0")).Success);

        // The same physical stick (same hardware serial number) now reports under another registration.
        var two = Sync(second.Enrolled.ApiKey); two.UsbIdentity = Stick("twin-serial-00042", "2222-BBBB");
        var held = await two.SyncAsync(second.Store, "1.8.0");
        Assert.False(held.Success); Assert.Equal("USB_IDENTITY_CHANGED", held.RefusalCode);
        Assert.Contains("already registered", held.Errors[0]); Assert.Contains(first.Id, held.Errors[0]);
        Assert.Equal("USB_IDENTITY_CHANGED", (await two.SyncAsync(second.Store, "1.8.0")).RefusalCode);   // it stays held
        var row = await _f.RowAsync("SELECT identity_hold, duplicate_of, status FROM usb_devices WHERE registration_id = @r", ("r", second.Id));
        Assert.StartsWith(UsbRegistry.DuplicateHoldPrefix + first.Id, (string)row["identity_hold"]); Assert.Equal(first.Id, row["duplicate_of"]); Assert.Equal("ACTIVE", row["status"]);
        Assert.Equal(1L, await Events(second.Id, "USB_DUPLICATE_BLOCKED"));
        // The existing registration keeps working, with its identity and history as they were.
        Assert.True((await one.SyncAsync(first.Store, "1.8.0")).Success);
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT identity_hold FROM usb_devices WHERE registration_id = @r", ("r", first.Id)));

        var (b, csrf) = await SignedIn(_f.Factory);
        string page = await b.GetStringAsync("/dashboard/usbs/" + second.Id);
        Assert.Contains("Held: this USB is already registered", page); Assert.Contains("The existing registration was not changed.", page);
        Assert.Contains("href=\"/dashboard/usbs/" + first.Id + "/edit\"", page);
        Assert.Contains("Activation history", page); Assert.Contains("Submission history", page);

        // Not a Super Admin: refused by the server; the hold stays.
        var (admin, adminCsrf) = await SignedIn(_f.Factory, "twin-admin", "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(admin, adminCsrf, "/dashboard/usbs/" + second.Id + "/not-duplicate", ("reason", "let me"))).StatusCode);
        Assert.NotEqual("", await _f.ScalarAsync<string>("SELECT identity_hold FROM usb_devices WHERE registration_id = @r", ("r", second.Id)));

        // A Super Admin who knows it is a different stick says so, with a reason; the statement is kept and the USB works.
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/usbs/" + second.Id + "/not-duplicate", ("reason", ""))));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/usbs/" + second.Id + "/not-duplicate", ("reason", "two sticks of one batch report one serial"))));
        Assert.True((await two.SyncAsync(second.Store, "1.8.0")).Success);
        Assert.Equal(1L, await Audits("USB_CONFIRMED_DISTINCT", second.Id));
        Assert.Equal(1L, await Events(second.Id, "USB_CONFIRMED_DISTINCT"));
    }

    // ------------------------------------------------------------------ editing one registration

    [Fact]
    public async Task EditingARegistration_ChangesNameDepartmentNotesAndDestination_KeepsItsIdentity_AndIsAudited()
    {
        var itms = new StandInItms();
        var (house, _) = await Connection(itms, "Edit House");
        var (other, _) = await Connection(itms, "Edit Other", "staging");
        var usb = await _f.NewUsb("Edit Bench 1");
        await Assign(usb.Id, house);
        var (b, csrf) = await SignedIn(_f.Factory);
        var identity = await _f.RowAsync("SELECT number, generation, workstation_id::text AS w, registered_at FROM usb_devices WHERE registration_id = @r", ("r", usb.Id));

        string form = await b.GetStringAsync("/dashboard/usbs/" + usb.Id + "/edit");
        foreach (string field in new[] { "name=\"name\"", "name=\"department\"", "name=\"connection\"", "name=\"notes\"" }) Assert.Contains(field, form);
        Assert.Contains("value=\"Edit Bench 1\"", form); Assert.Contains("permanent, cannot be edited", form);

        var saved = await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/edit", ("name", "Edit Bench One"), ("department", "Software"), ("notes", "moved to the software room"), ("connection", other));
        Assert.Contains("ok=1", Told(saved)); Assert.StartsWith("/dashboard/usbs/" + usb.Id + "?", saved.Headers.Location!.OriginalString);
        var row = await _f.RowAsync("SELECT label, department, notes, integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id));
        Assert.Equal("Edit Bench One", row["label"]); Assert.Equal("Software", row["department"]); Assert.Equal("moved to the software room", row["notes"]); Assert.Equal(other, row["integration_code"]);
        Assert.Equal(identity, await _f.RowAsync("SELECT number, generation, workstation_id::text AS w, registered_at FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);   // its credential still works

        var audit = await _f.RowAsync("SELECT old_value, new_value FROM audit_logs WHERE action = 'USB_UPDATED' AND target = @r ORDER BY occurred_at DESC LIMIT 1", ("r", usb.Id));
        Assert.Contains("Edit Bench 1", (string)audit["old_value"]); Assert.Contains("Edit Bench One", (string)audit["new_value"]); Assert.Contains("Software", (string)audit["new_value"]);
        Assert.Equal(1L, await Events(usb.Id, "REGISTRATION_EDITED"));
        string page = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Edit Bench One", page); Assert.Contains("moved to the software room", page); Assert.Contains("Edit Other", page);

        // The same form again changes nothing and writes nothing.
        Assert.Contains("Nothing was changed", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/edit", ("name", "Edit Bench One"), ("department", "Software"), ("notes", "moved to the software room"), ("connection", other))));
        Assert.Equal(1L, await Events(usb.Id, "REGISTRATION_EDITED"));

        // Refused: an empty name, a department that does not exist, a connection that is switched off.
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/edit", ("name", " "), ("department", "Software"), ("notes", ""), ("connection", other))));
        Assert.Contains("Choose a department from the list", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/edit", ("name", "Edit Bench One"), ("department", "No Such Dept"), ("notes", ""), ("connection", other))));
        await _f.ExecAsync("UPDATE integrations SET enabled = false WHERE code = @c", ("c", house));
        var off = Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/edit", ("name", "Edit Bench One"), ("department", "Software"), ("notes", "moved to the software room"), ("connection", house)));
        Assert.Contains("ok=0", off); Assert.Contains("ITMS submission access was not changed", off);
        Assert.Equal(other, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));

        // Enable, disable and revoke from the USB's own page keep working, each with a reason.
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/status", ("status", "SUSPENDED"), ("reason", "bench closed"))));
        Assert.Equal("SUSPENDED", await StatusOf(usb.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/status", ("status", "ACTIVE"), ("reason", "bench open"))));
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/usbs/" + usb.Id + "/revoke", ("reason", "key may have been copied"))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await usb.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        Assert.Equal("ACTIVE", await StatusOf(usb.Id));
        Assert.Equal(other, await _f.ScalarAsync<string>("SELECT integration_code FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
    }

    // ------------------------------------------------------------------ many USBs at once

    [Fact]
    public async Task BulkActions_ChangeEachUsbOnItsOwn_ReportEveryLine_AndAPartialFailureIsANormalResult()
    {
        var (b, csrf) = await SignedIn(_f.Factory);
        var a = await _f.NewUsb("Bulk A"); var bb = await _f.NewUsb("Bulk B"); var c = await _f.NewUsb("Bulk C"); var d = await _f.NewUsb("Bulk D");
        await using (var conn = await _f.Db.OpenAsync())
        {
            Assert.Equal(200, (await UsbRegistry.SetStatusAsync(conn, bb.Id, "SUSPENDED", "test", "touhidul")).Status);
            Assert.Equal(200, (await UsbRegistry.SetStatusAsync(conn, d.Id, "RETIRED", "test", "touhidul")).Status);
        }

        // The list carries the selection controls, inside one form that posts to the server.
        string list = await b.GetStringAsync("/dashboard/usbs?retired=1");
        Assert.Contains("<form method=\"post\" action=\"/dashboard/usbs/bulk\" class=\"bulkform\" id=\"bulk\">", list);
        foreach (var u in new[] { a, bb, c, d }) Assert.Contains("name=\"ids\" value=\"" + u.Id + "\"", list);
        Assert.Contains("data-bulk-all", list); Assert.Contains("data-bulk-clear", list); Assert.Contains("data-bulk-count", list);
        foreach (string action in new[] { "enable", "disable", "revoke", "archive", "permission", "destination" }) Assert.Contains("name=\"action\" value=\"" + action + "\"", list);

        // Nothing selected, or no action: said, and nothing happens.
        Assert.Contains("No USB is selected", Told(await Post(b, csrf, "/dashboard/usbs/bulk", ("action", "disable"))));
        Assert.Contains("Choose an action", Told(await Post(b, csrf, "/dashboard/usbs/bulk", ("ids", a.Id), ("action", "delete"))));

        // Disable four, of which one is already disabled, one archived and one does not exist: two changed, the rest said why.
        long runsBefore = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_bulk_runs");
        var ask = await Post(b, csrf, "/dashboard/usbs/bulk", ("ids", a.Id), ("ids", c.Id), ("action", "disable"));
        Assert.Contains("Nothing has been changed yet.", await ask.Content.ReadAsStringAsync());
        Assert.Equal("ACTIVE", await StatusOf(a.Id));                                              // the confirmation page changed nothing
        Assert.Equal(runsBefore, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_bulk_runs"));
        // Confirmed without a reason: asked again, still nothing changed.
        var noReason = await Post(b, csrf, "/dashboard/usbs/bulk", ("ids", a.Id), ("action", "disable"), ("confirm", "yes"), ("reason", " "));
        Assert.Contains("Give a reason", await noReason.Content.ReadAsStringAsync());
        Assert.Equal("ACTIVE", await StatusOf(a.Id));

        var (result, _) = await Bulk(b, csrf, "disable", new[] { a.Id, bb.Id, c.Id, d.Id, "BBT-USB-8888" }, "stocktake");
        Assert.Contains("<b>2</b>succeeded", result); Assert.Contains("<b>3</b>failed", result); Assert.Contains("<b>5</b>selected", result);
        Assert.True(Line(result, a.Id).Ok); Assert.True(Line(result, c.Id).Ok);
        Assert.False(Line(result, bb.Id).Ok); Assert.Contains("Already disabled", Line(result, bb.Id).Detail);
        Assert.False(Line(result, d.Id).Ok); Assert.Contains("Archived", Line(result, d.Id).Detail);
        Assert.False(Line(result, "BBT-USB-8888").Ok); Assert.Contains("There is no USB with this id", Line(result, "BBT-USB-8888").Detail);
        Assert.Equal("SUSPENDED", await StatusOf(a.Id)); Assert.Equal("SUSPENDED", await StatusOf(c.Id)); Assert.Equal("SUSPENDED", await StatusOf(bb.Id)); Assert.Equal("RETIRED", await StatusOf(d.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        // Each changed USB has its own history line and audit entry with the reason; the run is stored with every line.
        foreach (var u in new[] { a, c })
            Assert.Contains("stocktake", await _f.ScalarAsync<string>("SELECT detail FROM usb_events WHERE registration_id = @r AND type = 'STATUS_SUSPENDED' ORDER BY event_id DESC LIMIT 1", ("r", u.Id)));
        var run = await _f.RowAsync("SELECT action, actor_id, total, succeeded, failed, reason, finished_at IS NOT NULL AS done, jsonb_array_length(results) AS lines FROM usb_bulk_runs ORDER BY run_id DESC LIMIT 1");
        Assert.Equal("disable", run["action"]); Assert.Equal("touhidul", run["actor_id"]); Assert.Equal(5L, Convert.ToInt64(run["total"])); Assert.Equal(2L, Convert.ToInt64(run["succeeded"])); Assert.Equal(3L, Convert.ToInt64(run["failed"]));
        Assert.Equal("stocktake", run["reason"]); Assert.Equal(true, run["done"]); Assert.Equal(5L, Convert.ToInt64(run["lines"]));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'USB_BULK_ACTION' AND new_value LIKE 'disable: 2 succeeded, 3 failed of 5'"));

        // Enable: the three disabled ones come back; the archived one cannot.
        (result, _) = await Bulk(b, csrf, "enable", new[] { a.Id, bb.Id, c.Id, d.Id }, "stocktake done");
        Assert.Contains("<b>3</b>succeeded", result); Assert.Contains("<b>1</b>failed", result);
        Assert.Contains("cannot be enabled again", Line(result, d.Id).Detail);
        Assert.Equal("ACTIVE", await StatusOf(a.Id)); Assert.Equal("ACTIVE", await StatusOf(bb.Id)); Assert.Equal("RETIRED", await StatusOf(d.Id));
        Assert.Equal(HttpStatusCode.OK, (await a.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);

        // Revoke: the keys stop working at once, the registrations stay with their status; the archived one is a failed line.
        (result, _) = await Bulk(b, csrf, "revoke", new[] { a.Id, d.Id }, "keys may have been copied");
        Assert.True(Line(result, a.Id).Ok); Assert.False(Line(result, d.Id).Ok);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        Assert.Equal(HttpStatusCode.OK, (await bb.Http.Send(HttpMethod.Get, "/v2/usb/inspections")).Status);
        Assert.Equal("ACTIVE", await StatusOf(a.Id));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT generation::bigint FROM usb_devices WHERE registration_id = @r", ("r", a.Id)));

        // Archive: retired for good, nothing deleted. There is no permanent delete.
        long inspections = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", c.Id));
        (result, var confirm) = await Bulk(b, csrf, "archive", new[] { c.Id, d.Id }, "sticks destroyed");
        Assert.Contains("Nothing is deleted.", confirm);
        Assert.True(Line(result, c.Id).Ok); Assert.Contains("Already archived", Line(result, d.Id).Detail);
        Assert.Equal("RETIRED", await StatusOf(c.Id));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM usb_events WHERE registration_id = @r", ("r", c.Id)) > inspections);   // history kept and added to
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE registration_id = @r", ("r", c.Id)));
        Assert.DoesNotContain("value=\"delete\"", list);

        // A finished run can be opened again by its address, and one that does not exist is not found.
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/usbs/bulk/987654")).StatusCode);
    }

    [Fact]
    public async Task BulkPermissionAndDestination_GoThroughTheSameAssignment_AndNeverMoveAUsbToASwitchedOffWebsite()
    {
        var itms = new StandInItms();
        var (house, _) = await Connection(itms, "Bulk House");
        var (stage, _) = await Connection(itms, "Bulk Stage", "staging");
        var (off, _) = await Connection(itms, "Bulk Off", "test", enable: false);
        var (b, csrf) = await SignedIn(_f.Factory);
        var a = await _f.NewUsb("Perm A"); var bb = await _f.NewUsb("Perm B"); var c = await _f.NewUsb("Perm C");
        async Task<string> Dest(string id) => await _f.ScalarAsync<string>("SELECT coalesce(integration_code, 'none') FROM usb_devices WHERE registration_id = @r", ("r", id));

        // Permission: grant to two.
        var (result, confirm) = await Bulk(b, csrf, "permission", new[] { a.Id, bb.Id }, "", house);
        Assert.Contains("Bulk House (TEST)", confirm); Assert.Contains("Bulk Stage (STAGING)", confirm); Assert.DoesNotContain("Bulk Off", confirm);
        Assert.True(Line(result, a.Id).Ok); Assert.True(Line(result, bb.Id).Ok);
        Assert.Equal(house, await Dest(a.Id)); Assert.Equal(house, await Dest(bb.Id)); Assert.Equal("none", await Dest(c.Id));

        // Destination: only USBs that already have permission are moved; the one without is a failed line, not a silent grant.
        (result, _) = await Bulk(b, csrf, "destination", new[] { a.Id, bb.Id, c.Id }, "moving to staging", stage);
        Assert.Contains("<b>2</b>succeeded", result); Assert.Contains("<b>1</b>failed", result); Assert.Contains("Target: Bulk Stage (staging)", result);
        Assert.Contains("Has no ITMS permission", Line(result, c.Id).Detail);
        Assert.Equal(stage, await Dest(a.Id)); Assert.Equal(stage, await Dest(bb.Id)); Assert.Equal("none", await Dest(c.Id));
        Assert.True(await Audits("USB_ITMS_DESTINATION", a.Id) >= 2);

        // A website that is switched off, or made up, or none at all: the run does not start and nothing changes.
        foreach (string target in new[] { off, "itms-of-somebody-else", "" })
        {
            var refused = await Post(b, csrf, "/dashboard/usbs/bulk", ("ids", a.Id), ("action", "destination"), ("confirm", "yes"), ("connection", target), ("reason", "x"));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("Nothing has been changed yet.", await refused.Content.ReadAsStringAsync());
            Assert.Equal(stage, await Dest(a.Id));
        }
        // Destination cannot be used to take the permission away; Permission can.
        var none = await Post(b, csrf, "/dashboard/usbs/bulk", ("ids", a.Id), ("action", "destination"), ("confirm", "yes"), ("connection", HubPages.NoItmsValue), ("reason", "x"));
        Assert.Contains("use Permission", await none.Content.ReadAsStringAsync()); Assert.Equal(stage, await Dest(a.Id));
        (result, _) = await Bulk(b, csrf, "permission", new[] { a.Id, c.Id }, "", HubPages.NoItmsValue);
        Assert.True(Line(result, a.Id).Ok); Assert.Contains("Already has no ITMS permission", Line(result, c.Id).Detail);
        Assert.Equal("none", await Dest(a.Id)); Assert.Equal(stage, await Dest(bb.Id));
    }

    [Fact]
    public async Task SelectAll_MeansEveryUsbTheFilterShows_AndTheConfirmedListIsWhatIsChanged()
    {
        var (b, csrf) = await SignedIn(_f.Factory);
        var x1 = await _f.NewUsb("Zebra Rack 1"); var x2 = await _f.NewUsb("Zebra Rack 2"); var x3 = await _f.NewUsb("Zebra Rack 3"); var outside = await _f.NewUsb("Yak Rack 1");
        await using (var conn = await _f.Db.OpenAsync()) Assert.Equal(200, (await UsbRegistry.SetStatusAsync(conn, x3.Id, "RETIRED", "test", "touhidul")).Status);

        string list = await b.GetStringAsync("/dashboard/usbs?q=zebra");
        Assert.Contains("Select all 2 USBs that match the filter", list);
        Assert.Contains("<input type=\"hidden\" name=\"q\" value=\"zebra\">", list);

        // "all" with the filter of the page: the server works out the rows; ids sent beside it are ignored.
        var ask = await Post(b, csrf, "/dashboard/usbs/bulk", ("all", "1"), ("q", "zebra"), ("ids", outside.Id), ("action", "disable"));
        string confirm = await ask.Content.ReadAsStringAsync();
        var chosen = Regex.Matches(confirm, "<input type=\"hidden\" name=\"ids\" value=\"([^\"]+)\"").Select(m => m.Groups[1].Value).OrderBy(s => s).ToArray();
        Assert.Equal(new[] { x1.Id, x2.Id }.OrderBy(s => s).ToArray(), chosen);
        Assert.Contains("all 2 USBs matching the filter (search \"zebra\")", WebUtility.HtmlDecode(confirm));
        Assert.Contains("<h2>Disable 2 USBs</h2>", confirm);

        // A USB registered after the confirmation page was shown is not swept in: what was confirmed is what is changed.
        var late = await _f.NewUsb("Zebra Rack 4");
        var (result, _) = await Bulk(b, csrf, "disable", Array.Empty<string>(), "zebra rack closed", null, ("all", "1"), ("q", "zebra"));
        Assert.Contains("<b>3</b>succeeded", result);   // this second run asked again, so it now includes the fourth
        Assert.Equal("SUSPENDED", await StatusOf(late.Id));
        var run = await Post(b, csrf, "/dashboard/usbs/bulk", chosen.Select(i => ("ids", i)).Concat(new[] { ("action", "enable"), ("confirm", "yes"), ("all", "1"), ("q", "zebra"), ("reason", "open again") }).ToArray());
        string page = await b.GetStringAsync(run.Headers.Location!.OriginalString);
        Assert.Contains("<b>2</b>succeeded", page); Assert.Contains("<b>2</b>selected", page);
        Assert.Equal("ACTIVE", await StatusOf(x1.Id)); Assert.Equal("ACTIVE", await StatusOf(x2.Id));
        Assert.Equal("SUSPENDED", await StatusOf(late.Id));     // not on the confirmed list
        Assert.Equal("ACTIVE", await StatusOf(outside.Id)); Assert.Equal("RETIRED", await StatusOf(x3.Id));

        // With "Show retired" the archived one is part of the selection, as on the page.
        confirm = await (await Post(b, csrf, "/dashboard/usbs/bulk", ("all", "1"), ("q", "zebra"), ("retired", "1"), ("action", "archive"))).Content.ReadAsStringAsync();
        Assert.Equal(4, Regex.Matches(confirm, "<input type=\"hidden\" name=\"ids\"").Count);
        // The status filter narrows it the same way.
        confirm = await (await Post(b, csrf, "/dashboard/usbs/bulk", ("all", "1"), ("q", "zebra"), ("status", "SUSPENDED"), ("action", "enable"))).Content.ReadAsStringAsync();
        Assert.Equal(new[] { late.Id }, Regex.Matches(confirm, "<input type=\"hidden\" name=\"ids\" value=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray());
        // A filter that matches nothing selects nothing.
        Assert.Contains("No USB is selected", Told(await Post(b, csrf, "/dashboard/usbs/bulk", ("all", "1"), ("q", "no-such-usb-anywhere"), ("action", "disable"))));
    }

    // ------------------------------------------------------------------ Super Admin only, decided by the server

    [Fact]
    public async Task EveryManagementAction_IsRefusedForAnyoneButASuperAdmin_AndWithoutTheFormToken()
    {
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (code, _) = await Connection(itms, "Gate House 215");
        var usb = await _f.NewUsb("Gate Bench 215");
        await Assign(usb.Id, code);
        var request = Guid.NewGuid();
        await _f.ExecAsync("INSERT INTO itms_submissions (registration_id, request_id, outcome, error_category, serial_number, integration_code, environment) VALUES (@u, @q, 'FAILED', 'TIMEOUT', 'GATE-SN-1', @c, 'test')",
            ("u", usb.Id), ("q", request), ("c", code));
        var before = await _f.RowAsync("SELECT label, status, department, coalesce(integration_code, '') AS code, generation, identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.Id));
        long runs = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_bulk_runs");

        var posts = new (string Url, (string, string)[] Fields)[]
        {
            ("/dashboard/usbs/bulk", new[] { ("ids", usb.Id), ("action", "disable"), ("confirm", "yes"), ("reason", "let me") }),
            ("/dashboard/usbs/bulk", new[] { ("all", "1"), ("action", "archive") }),
            ("/dashboard/usbs/" + usb.Id + "/edit", new[] { ("name", "Taken Over"), ("department", ""), ("notes", "x"), ("connection", HubPages.NoItmsValue) }),
            ("/dashboard/usbs/" + usb.Id + "/not-duplicate", new[] { ("reason", "let me") }),
            ("/dashboard/usbs/" + usb.Id + "/status", new[] { ("status", "SUSPENDED"), ("reason", "let me") }),
            ("/dashboard/usbs/" + usb.Id + "/revoke", new[] { ("reason", "let me") }),
            ("/dashboard/usbs/" + usb.Id + "/itms", new[] { ("connection", HubPages.NoItmsValue) }),
            ("/dashboard/usbs", new[] { ("label", "Sneaked In"), ("department", ""), ("connection", HubPages.NoItmsValue) }),
            ("/dashboard/lifecycle/refresh", Array.Empty<(string, string)>()),
            ("/dashboard/itms/" + usb.Id + "/" + request + "/retry", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + code + "/test", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + code + "/disable", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + code, new[] { ("name", "Taken"), ("environment", "test"), ("base_url", "https://elsewhere.example.test"), ("secret", "") }),
        };
        int seen = itms.Seen.Count;
        foreach (string role in new[] { "Admin", "Admin / Co-Founder" })
        {
            var (b, csrf) = await SignedIn(app, "gate215-" + Regex.Replace(role.ToLowerInvariant(), "[^a-z]", ""), role);
            foreach (var p in posts)
            {
                var r = await Post(b, csrf, p.Url, p.Fields);
                Assert.True(r.StatusCode == HttpStatusCode.Forbidden || (r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("/dashboard/login")), role + " " + p.Url + " -> " + (int)r.StatusCode);
            }
        }
        // A Super Admin without the form token (a request forged from another site) is refused as well.
        var (boss, bossCsrf) = await SignedIn(app);
        foreach (var p in posts)
        {
            var r = await Post(boss, "0000", p.Url, p.Fields);
            Assert.True((int)r.StatusCode is 400 or 403, "no token " + p.Url + " -> " + (int)r.StatusCode);
        }
        Assert.Equal(before, await _f.RowAsync("SELECT label, status, department, coalesce(integration_code, '') AS code, generation, identity_hold FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(runs, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_bulk_runs"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices WHERE label IN ('Sneaked In', 'Taken Over')"));
        Assert.True(await _f.ScalarAsync<bool>("SELECT enabled AND name = 'Gate House 215' FROM integrations WHERE code = @c", ("c", code)));
        Assert.True(await _f.ScalarAsync<bool>("SELECT retry_requested_at IS NULL FROM itms_submissions WHERE request_id = @q", ("q", request)));
        Assert.Equal(seen, itms.Seen.Count);   // ITMS was never contacted for any of them
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE'") >= posts.Length);

        // The store methods refuse on their own too, so a new route cannot forget the check.
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(403, (await UsbManagement.RunBulkAsync(c, "disable", new[] { usb.Id }, "x", "", "1 selected", PlainAdmin)).Status);
        Assert.Equal(403, (await UsbManagement.ConfirmDistinctAsync(c, usb.Id, "x", PlainAdmin)).Status);
        Assert.False((await UsbManagement.SaveEditAsync(c, usb.Id, "Taken Over", "", "", "", PlainAdmin)).Good);
        Assert.Equal(403, (await SubmissionStore.RetryAsync(c, new HttpClient(itms), usb.Id, request, PlainAdmin, CancellationToken.None)).Status);

        // People who may not change anything still read the pages, without the controls.
        var (reader, _) = await SignedIn(app, "gate215-admin", "Admin");
        string list = await reader.GetStringAsync("/dashboard/usbs");
        Assert.DoesNotContain("action=\"/dashboard/usbs/bulk\"", list); Assert.DoesNotContain("name=\"ids\"", list);
        Assert.DoesNotContain("Refresh now", await reader.GetStringAsync("/dashboard/lifecycle"));
        string detail = await reader.GetStringAsync("/dashboard/itms/" + usb.Id + "/" + request);
        Assert.Contains("Only a Super Admin can retry a submission.", detail); Assert.DoesNotContain("/retry\"", detail);
        Assert.Contains("Only a Super Admin can edit a USB registration.", await reader.GetStringAsync("/dashboard/usbs/" + usb.Id + "/edit"));
    }

    // ------------------------------------------------------------------ lifecycle counts from ITMS

    [Fact]
    public async Task LifecycleCounts_AreWhatItmsAnswered_StoredWithTheTime_AndAnOlderOrFailingItmsIsSaidNotGuessed()
    {
        await SwitchOffEverything();
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (live, liveHost) = await Connection(itms, "Life Live", "staging");
        var (old, oldHost) = await Connection(itms, "Life Old", "production");
        itms.Mode[oldHost] = "old";
        var (b, csrf) = await SignedIn(app);

        // Before anything was asked: no numbers at all.
        string Block(string html, string connection) => Regex.Match(html, "<div class=\"lifesite\" data-connection=\"" + connection + "\">.*?(?=<div class=\"lifesite\"|<p class=\"muted\">Counted by ITMS)", RegexOptions.Singleline).Value;
        string page = await b.GetStringAsync("/dashboard/lifecycle");
        Assert.Contains("ITMS has not been asked yet.", Block(page, live)); Assert.DoesNotContain("class=\"stage\"", Block(page, live));

        var refreshed = await Post(b, csrf, "/dashboard/lifecycle/refresh");
        Assert.Contains("1 of 2 ITMS websites answered", Told(refreshed));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ITMS_LIFECYCLE_REFRESHED' AND new_value = '1 of 2 answered'"));
        // What was asked: an empty request, with each connection's own key, at the lifecycle address.
        var counts = itms.Seen.Where(s => s.Path == "/api/devices/lifecycle").ToList();
        Assert.Equal(new[] { liveHost, oldHost }.OrderBy(h => h), counts.Select(s => s.Host).OrderBy(h => h));
        Assert.All(counts, s => { Assert.Equal("{}", s.Body); Assert.Equal(Key, s.Key); });

        var stored = await _f.RowAsync("SELECT last_error, last_ok_at IS NOT NULL AS ok, generated_at, jsonb_array_length(stages) AS n, requested_by FROM itms_lifecycle WHERE integration_code = @c", ("c", live));
        Assert.Equal("", stored["last_error"]); Assert.Equal(true, stored["ok"]); Assert.Equal(7L, Convert.ToInt64(stored["n"])); Assert.Equal("touhidul", stored["requested_by"]);
        Assert.StartsWith("2026-12-22", Convert.ToString(stored["generated_at"]));
        var olderRow = await _f.RowAsync("SELECT last_error, last_ok_at, stages FROM itms_lifecycle WHERE integration_code = @c", ("c", old));
        Assert.Equal("NOT_SUPPORTED", olderRow["last_error"]); Assert.Null(olderRow["last_ok_at"]); Assert.Null(olderRow["stages"]);
        Assert.True(await _f.ScalarAsync<bool>("SELECT last_ok_at IS NOT NULL FROM integrations WHERE code = @c", ("c", live)));

        page = await b.GetStringAsync("/dashboard/lifecycle");
        string liveBlock = Block(page, live), oldBlock = Block(page, old);
        // Seven stages, in order, with ITMS's numbers; no Sales, Sold, Shipping or Delivery stage.
        var tiles = Regex.Matches(liveBlock, "<a class=\"stage\" href=\"/dashboard/lifecycle/([a-z_]+)\\?connection=" + live + "\" data-stage=\"[a-z_]+\"><span class=\"o\">STAGE ([1-7])</span><span class=\"l\">([^<]+)</span><span class=\"n\">([0-9,]+)</span>");
        Assert.Equal(new[] { "hardware", "software", "initial_qc", "inventory", "ecommerce", "final_testing", "final_qc" }, tiles.Select(t => t.Groups[1].Value).ToArray());
        Assert.Equal(new[] { "Hardware Inspection", "Software Testing", "Initial QC", "Inventory", "E-commerce", "Final Testing", "Final QC" }, tiles.Select(t => WebUtility.HtmlDecode(t.Groups[3].Value)).ToArray());
        Assert.Equal(new[] { "12", "7", "5", "1,234", "41", "9", "3" }, tiles.Select(t => t.Groups[4].Value).ToArray());
        Assert.Contains("3 waiting", liveBlock); Assert.Contains("1 returned", liveBlock); Assert.Contains("ITMS stage for Hardware Inspection", liveBlock);
        Assert.Contains("Last successful synchronization: <b>", liveBlock);
        foreach (string word in new[] { "Sales", "Sold<", "Shipping", "Delivery" }) Assert.DoesNotContain(word, liveBlock);
        // The older ITMS: a plain sentence, and not one number.
        Assert.Contains("This ITMS does not report lifecycle counts yet", oldBlock); Assert.DoesNotContain("class=\"stage\"", oldBlock); Assert.DoesNotContain("class=\"n\"", oldBlock);
        // The overview shows the same card.
        string overview = await b.GetStringAsync("/dashboard");
        Assert.Contains("data-connection=\"" + live + "\"", overview); Assert.Contains("<span class=\"n\">1,234</span>", overview);

        // ITMS fails later: the last answer stays, marked as possibly out of date, with the time of the last success unchanged.
        string okAt = await _f.ScalarAsync<string>("SELECT last_ok_at::text FROM itms_lifecycle WHERE integration_code = @c", ("c", live));
        foreach (var (mode, category) in new[] { ("broken", "SERVER_ERROR"), ("down", "UNREACHABLE"), ("html", "UNEXPECTED") })
        {
            itms.Mode[liveHost] = mode;
            Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/lifecycle/refresh")));
            var failed = await _f.RowAsync("SELECT last_error, last_ok_at::text AS ok, jsonb_array_length(stages) AS n FROM itms_lifecycle WHERE integration_code = @c", ("c", live));
            Assert.Equal(category, failed["last_error"]); Assert.Equal(okAt, failed["ok"]); Assert.Equal(7L, Convert.ToInt64(failed["n"]));
        }
        page = await b.GetStringAsync("/dashboard/lifecycle");
        Assert.Contains("The numbers below are the last answer ITMS gave", page); Assert.Contains("They may be out of date.", page); Assert.Contains("<span class=\"n\">1,234</span>", page);

        // A wrong key is said as that; a switched-off connection is not asked at all.
        itms.Mode.Remove(liveHost);
        await using (var c = await _f.Db.OpenAsync())
        {
            await _f.ExecAsync("UPDATE integrations SET enabled = false WHERE code = @c", ("c", old));
            int before = itms.Seen.Count;
            var (asked, ok) = await ItmsLifecycle.RunAsync(c, new HttpClient(itms), NullLogger.Instance, "worker", CancellationToken.None);
            Assert.Equal((1, 1), (asked, ok)); Assert.Equal(before + 1, itms.Seen.Count);
        }
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT last_error FROM itms_lifecycle WHERE integration_code = @c", ("c", live)));

        // Never the key: not in a page, not in what is stored about the counts.
        foreach (string url in new[] { "/dashboard/lifecycle", "/dashboard", "/dashboard/lifecycle/hardware?connection=" + live })
            Assert.DoesNotContain(Key, await b.GetStringAsync(url));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_lifecycle WHERE stages::text LIKE '%' || @k || '%' OR last_error LIKE '%' || @k || '%'", ("k", Key)));
    }

    [Fact]
    public async Task AStageOpensItsLaptops_AskedLiveFromThatItms_WithSearchStatusSortAndPagesPassedOn()
    {
        await SwitchOffEverything();
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (live, liveHost) = await Connection(itms, "List Live", "staging");
        var (b, csrf) = await SignedIn(app);
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/lifecycle/refresh")));

        foreach (var s in StandInItms.Stages)
        {
            string html = await b.GetStringAsync("/dashboard/lifecycle/" + s.Key + "?connection=" + live);
            Assert.Contains("<h2>" + WebUtility.HtmlEncode(s.Label) + "</h2>", html);
            Assert.Contains("List Live", html); Assert.Contains("STK1<", html); Assert.Contains("STK50<", html); Assert.DoesNotContain("STK51<", html);
            Assert.Contains("57", html);
            Assert.DoesNotContain("Test Laptop <b>", html);                                            // the laptop name is shown as text, not as markup
            Assert.Contains("Test Laptop &lt;b&gt;", html);
            var asked = JsonDocument.Parse(itms.Seen.Last().Body).RootElement;
            Assert.Equal(liveHost, itms.Seen.Last().Host); Assert.Equal("/api/devices/lifecycle", itms.Seen.Last().Path);
            Assert.Equal(s.Key, asked.GetProperty("stage").GetString()); Assert.Equal(1, asked.GetProperty("page").GetInt32()); Assert.Equal(50, asked.GetProperty("page_size").GetInt32());
        }
        // With one connection switched on, a stage opens without naming it.
        Assert.Contains("STK1<", await b.GetStringAsync("/dashboard/lifecycle/inventory"));

        // Search, status, sort and page go to ITMS as they are; the page offers ITMS's own status words.
        string filtered = await b.GetStringAsync("/dashboard/lifecycle/hardware?connection=" + live + "&q=5CD%20123&status=waiting&sort=stock_asc&page=2");
        var sent = JsonDocument.Parse(itms.Seen.Last().Body).RootElement;
        Assert.Equal("5CD 123", sent.GetProperty("search").GetString()); Assert.Equal("waiting", sent.GetProperty("status").GetString());
        Assert.Equal("stock_asc", sent.GetProperty("sort").GetString()); Assert.Equal(2, sent.GetProperty("page").GetInt32());
        Assert.Contains("STK51<", filtered); Assert.Contains("STK57<", filtered); Assert.DoesNotContain("STK58<", filtered);
        Assert.Contains("<option value=\"waiting\" selected>Waiting</option>", filtered); Assert.Contains("<option value=\"in_progress\">In progress</option>", filtered);
        Assert.Contains("<option value=\"stock_asc\" selected>", filtered);
        Assert.Contains("value=\"5CD 123\"", filtered);
        Assert.Contains("page=1", filtered);                                                          // a way back to the first page
        // A sort word ITMS does not know is not passed on.
        await b.GetStringAsync("/dashboard/lifecycle/hardware?connection=" + live + "&sort=price_desc");
        Assert.False(JsonDocument.Parse(itms.Seen.Last().Body).RootElement.TryGetProperty("sort", out var badSort) && badSort.GetString() == "price_desc");
        // Nothing found is said, not shown as an error.
        Assert.Contains("No laptop", await b.GetStringAsync("/dashboard/lifecycle/hardware?connection=" + live + "&q=nothing-like-this"));

        // ITMS cannot be reached when the list is opened: said plainly, with the count from the last successful answer, and no laptops invented.
        itms.Mode[liveHost] = "down";
        string down = await b.GetStringAsync("/dashboard/lifecycle/hardware?connection=" + live);
        Assert.Contains(WebUtility.HtmlEncode(ItmsLifecycle.ErrorText("UNREACHABLE")), down); Assert.DoesNotContain("STK1<", down); Assert.Contains("12", down);
        itms.Mode[liveHost] = "old";
        Assert.Contains("This ITMS does not report lifecycle counts yet", await b.GetStringAsync("/dashboard/lifecycle/software?connection=" + live));

        // Not a stage, not a connection: nothing is asked.
        int before = itms.Seen.Count;
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/lifecycle/sold?connection=" + live)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/lifecycle/shipping")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/dashboard/lifecycle/hardware?connection=no-such-connection")).StatusCode);
        Assert.Equal(before, itms.Seen.Count);
    }

    // ------------------------------------------------------------------ submissions

    [Fact]
    public async Task Submissions_AreListedFilteredSearchedAndOpened_WithTheirDestinationErrorAndHistory()
    {
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (house, _) = await Connection(itms, "Sub House");
        var usb = await _f.NewUsb("Sub Bench 1");
        await Assign(usb.Id, house);
        Guid ok = Guid.NewGuid(), pending = Guid.NewGuid(), failed = Guid.NewGuid(), rejected = Guid.NewGuid();
        async Task Report(Guid id, string outcome, string serial, string category = "", long? http = null)
        {
            var body = new List<(string, object)> { ("request_id", id.ToString()), ("outcome", outcome), ("error_category", category), ("serial_number", serial), ("profile", house) };
            if (http != null) body.Add(("http_status", http.Value));
            Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(body.ToArray()))).Status);
        }
        await Report(failed, "FAILED", "SUB-SN-FAIL", "TIMEOUT");
        await Report(failed, "FAILED", "SUB-SN-FAIL", "SERVER_ERROR", 502);
        await Report(ok, "PENDING", "SUB-SN-OK");
        await Report(ok, "RECEIVED", "SUB-SN-OK");
        await Report(pending, "PENDING", "SUB-SN-WAIT");
        await Report(rejected, "REJECTED", "SUB-SN-REJ", "INVALID_REQUEST", 422);

        var (b, _) = await SignedIn(app);
        string Q(string query) => "/dashboard/itms?usb=" + usb.Id + query;
        string all = await b.GetStringAsync(Q(""));
        Assert.Contains("<h2>Submissions</h2>", all);
        foreach (string column in new[] { "Submission ID", "Serial number", "Laptop ID", "USB", "ITMS destination", "Status", "Submitted", "Last attempt", "Attempts", "Error details", "Stage in ITMS" })
            Assert.Contains(">" + column + "</th>", all);
        foreach (string serial in new[] { "SUB-SN-FAIL", "SUB-SN-OK", "SUB-SN-WAIT", "SUB-SN-REJ" }) Assert.Contains(serial, all);
        Assert.Contains("<b>1</b>successful", all); Assert.Contains("<b>1</b>pending", all); Assert.Contains("<b>2</b>failed", all); Assert.Contains("(1 rejected by ITMS)", all);
        Assert.Contains("Sub House", all); Assert.Contains("Sub Bench 1", all);
        Assert.Contains("href=\"/dashboard/itms/" + usb.Id + "/" + failed + "\"", all);

        // The three filters.
        string successful = await b.GetStringAsync(Q("&outcome=successful")), waiting = await b.GetStringAsync(Q("&outcome=pending")), bad = await b.GetStringAsync(Q("&outcome=failed"));
        Assert.Contains("SUB-SN-OK", successful); Assert.DoesNotContain("SUB-SN-FAIL", successful); Assert.DoesNotContain("SUB-SN-WAIT", successful); Assert.DoesNotContain("SUB-SN-REJ", successful);
        Assert.Contains("SUB-SN-WAIT", waiting); Assert.DoesNotContain("SUB-SN-OK", waiting); Assert.DoesNotContain("SUB-SN-FAIL", waiting);
        Assert.Contains("SUB-SN-FAIL", bad); Assert.Contains("SUB-SN-REJ", bad); Assert.DoesNotContain("SUB-SN-OK", bad); Assert.DoesNotContain("SUB-SN-WAIT", bad);
        Assert.Contains("SUB-SN-REJ", await b.GetStringAsync(Q("&outcome=rejected")));                 // links of before 2.15.0 still work
        Assert.Contains("SUB-SN-FAIL", await b.GetStringAsync(Q("&outcome=no-such-filter")));           // an unknown filter shows everything

        // Search: part of a serial number in any case, the start of the submission id, or the whole id.
        string bySerial = await b.GetStringAsync("/dashboard/itms?q=sub-sn-fa");
        Assert.Contains("SUB-SN-FAIL", bySerial); Assert.DoesNotContain("SUB-SN-OK", bySerial);
        string byId = await b.GetStringAsync("/dashboard/itms?q=" + pending.ToString().Substring(0, 13));
        Assert.Contains("SUB-SN-WAIT", byId); Assert.DoesNotContain("SUB-SN-FAIL", byId);
        Assert.Contains("SUB-SN-REJ", await b.GetStringAsync("/dashboard/itms?q=" + rejected.ToString().ToUpperInvariant()));
        Assert.Contains("Nothing matches.", await b.GetStringAsync("/dashboard/itms?q=%25%25%25_no_such"));   // the search text is never a pattern
        Assert.Contains("Nothing matches.", await b.GetStringAsync("/dashboard/itms?q=" + Uri.EscapeDataString("' OR 1=1 --")));

        // One submission: what is recorded, the error in words, and each report as a line of history.
        string detail = await b.GetStringAsync("/dashboard/itms/" + usb.Id + "/" + failed);
        Assert.Contains(failed.ToString(), detail); Assert.Contains("SUB-SN-FAIL", detail); Assert.Contains("Sub House", detail); Assert.Contains("Sub Bench 1", detail);
        Assert.Contains("Error details", detail); Assert.Contains("502", detail);
        Assert.Contains("<h3>History</h3>", detail);
        Assert.Equal(2, Regex.Matches(detail, "Laptop Tool report").Count);
        Assert.Contains("Retry this submission", detail);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT attempts::bigint FROM itms_submissions WHERE request_id = @q", ("q", failed)));
        Assert.Equal(new[] { "FAILED|TIMEOUT|", "FAILED|SERVER_ERROR|502" },
            (await _f.RowsAsync("SELECT outcome || '|' || error_category || '|' || coalesce(http_status::text, '') AS x FROM itms_submission_events WHERE request_id = @q AND source = 'USB' ORDER BY event_id", ("q", failed))).Select(r => (string)r["x"]).ToArray());
        string received = await b.GetStringAsync("/dashboard/itms/" + usb.Id + "/" + ok);
        Assert.Contains("It cannot be retried", received); Assert.DoesNotContain("/retry\"", received);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/itms/" + usb.Id + "/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/itms/BBT-USB-0000/" + failed)).StatusCode);

        // The USB's own page shows its submission history, and no page shows the key.
        string usbPage = await b.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("Submission history", usbPage); Assert.Contains("SUB-SN-FAIL", usbPage);
        foreach (string html in new[] { all, detail, usbPage, bySerial }) Assert.DoesNotContain(Key, html);
    }

    [Fact]
    public async Task Retry_AsksOnlyTheOriginalDestination_MarksWhatItmsAlreadyHas_RecordsTheRest_AndNeverSendsAnywhereElse()
    {
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (house, houseHost) = await Connection(itms, "Retry House");
        var (other, otherHost) = await Connection(itms, "Retry Other", "production");
        var usb = await _f.NewUsb("Retry Bench 1");
        await Assign(usb.Id, house);
        async Task<Guid> Stored(string outcome, string serial, string destination, string category = "TIMEOUT")
        {
            var id = Guid.NewGuid();
            await _f.ExecAsync("INSERT INTO itms_submissions (registration_id, request_id, outcome, error_category, serial_number, integration_code, environment) VALUES (@u, @q, @o, @e, @s, @c, 'test')",
                ("u", usb.Id), ("q", id), ("o", outcome), ("e", outcome is "RECEIVED" ? "" : category), ("s", serial), ("c", destination));
            return id;
        }
        Guid arrived = await Stored("FAILED", "RETRY-SN-1", house), missing = await Stored("FAILED", "RETRY-SN-2", house), done = await Stored("RECEIVED", "RETRY-SN-3", house),
             rejected = await Stored("REJECTED", "RETRY-SN-4", house, "INVALID_REQUEST"), nowhere = await Stored("PENDING", "RETRY-SN-5", "");
        itms.Has.Add(arrived.ToString());
        // The USB is moved to another website afterwards: a retry must still go to the website the submission was made for.
        await Assign(usb.Id, other);
        var (b, csrf) = await SignedIn(app);
        string At(Guid id) => "/dashboard/itms/" + usb.Id + "/" + id;
        async Task<string> Outcome(Guid id) => await _f.ScalarAsync<string>("SELECT outcome FROM itms_submissions WHERE request_id = @q", ("q", id));
        int Asked() => itms.Seen.Count(s => s.Path == ItmsRequestsApi.StatusPath);
        int start = Asked();

        // 1. ITMS already has it (only the confirmation was lost): marked received, nothing sent.
        var r = await Post(b, csrf, At(arrived) + "/retry");
        Assert.Contains("ok=1", Told(r)); Assert.Contains("Retry House already has this submission", Told(r));
        Assert.Equal("ALREADY_RECEIVED", await Outcome(arrived));
        var last = itms.Seen.Last();
        Assert.Equal(houseHost, last.Host); Assert.Equal(ItmsRequestsApi.StatusPath, last.Path); Assert.Equal(Key, last.Key);
        Assert.Equal(new[] { arrived.ToString() }, JsonDocument.Parse(last.Body).RootElement.GetProperty("request_ids").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(new[] { "request_ids" }, JsonDocument.Parse(last.Body).RootElement.EnumerateObject().Select(p => p.Name).ToArray());   // a question only: no laptop details
        Assert.Equal("ALREADY_RECEIVED", await _f.ScalarAsync<string>("SELECT outcome FROM itms_submission_events WHERE request_id = @q AND source = 'HUB'", ("q", arrived)));
        Assert.Equal(1L, await Audits("ITMS_SUBMISSION_RETRY", arrived.ToString()));
        // Pressing it again: refused, and ITMS is not asked again.
        int n = Asked();
        r = await Post(b, csrf, At(arrived) + "/retry");
        Assert.Contains("ok=0", Told(r)); Assert.Contains("already received", Told(r)); Assert.Equal(n, Asked());
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_submission_events WHERE request_id = @q AND source = 'HUB'", ("q", arrived)));

        // 2. ITMS does not have it: the retry is recorded, the outcome stays, and the USB is the one that sends it again.
        r = await Post(b, csrf, At(missing) + "/retry");
        Assert.Contains("ok=0", Told(r)); Assert.Contains("does not have this submission yet", Told(r)); Assert.Contains("with the same request", Told(r));
        Assert.Equal("FAILED", await Outcome(missing)); Assert.Equal(houseHost, itms.Seen.Last().Host);
        var marked = await _f.RowAsync("SELECT retry_requested_by, retry_result, integration_code FROM itms_submissions WHERE request_id = @q", ("q", missing));
        Assert.Equal("touhidul", marked["retry_requested_by"]); Assert.Equal("ITMS does not have this request", marked["retry_result"]); Assert.Equal(house, marked["integration_code"]);
        string detail = await b.GetStringAsync(At(missing));
        Assert.Contains("Hub check with ITMS", detail); Assert.Contains("Retry requested", await b.GetStringAsync("/dashboard/itms?q=RETRY-SN-2"));
        // The Laptop Tool then sends it with the same request id and reports: one submission, never a second one.
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", missing.ToString()), ("outcome", "RECEIVED"), ("serial_number", "RETRY-SN-2"), ("profile", other)))).Status);
        var after = await _f.RowAsync("SELECT outcome, integration_code, retry_result, (SELECT count(*) FROM itms_submissions WHERE serial_number = 'RETRY-SN-2') AS copies FROM itms_submissions WHERE request_id = @q", ("q", missing));
        Assert.Equal("RECEIVED", after["outcome"]); Assert.Equal(house, after["integration_code"]); Assert.Equal(1L, Convert.ToInt64(after["copies"]));   // the recorded destination is never rewritten
        Assert.Equal("The USB reported again after the request", after["retry_result"]);

        // 3. Already received: cannot be retried.
        n = Asked();
        Assert.Contains("ok=0", Told(await Post(b, csrf, At(done) + "/retry"))); Assert.Equal(n, Asked());

        // 4. Rejected by ITMS: asked, and the administrator is told what really has to happen.
        r = await Post(b, csrf, At(rejected) + "/retry");
        Assert.Contains("Send as a new request", Told(r)); Assert.Equal("REJECTED", await Outcome(rejected));

        // 5. No destination recorded: nothing to ask, nothing guessed from the USB's present website.
        n = Asked();
        r = await Post(b, csrf, At(nowhere) + "/retry");
        Assert.Contains("ok=0", Told(r)); Assert.Contains("No ITMS website was recorded", Told(r)); Assert.Equal(n, Asked());

        // 6. The destination is switched off, then removed: refused, and never sent to the other website.
        Guid stuck = await Stored("FAILED", "RETRY-SN-6", house);
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, house, false, Boss)).Status);
        n = Asked();
        r = await Post(b, csrf, At(stuck) + "/retry");
        Assert.Contains("ok=0", Told(r)); Assert.Contains("is switched off", Told(r)); Assert.Contains("never sent to another ITMS website", Told(r)); Assert.Equal(n, Asked());
        await _f.ExecAsync("UPDATE usb_devices SET integration_code = NULL WHERE integration_code = @c", ("c", house));
        await _f.ExecAsync("UPDATE integrations SET archived_at = now(), secret = '' WHERE code = @c", ("c", house));
        r = await Post(b, csrf, At(stuck) + "/retry");
        Assert.Contains("was removed", Told(r)); Assert.Equal(n, Asked()); Assert.Equal("FAILED", await Outcome(stuck));
        Assert.Equal(house, await _f.ScalarAsync<string>("SELECT integration_code FROM itms_submissions WHERE request_id = @q", ("q", stuck)));

        // In all of this the other website was never asked about a submission, and nothing but questions went out.
        Assert.DoesNotContain(itms.Seen.Skip(0), s => s.Host == otherHost && s.Path == ItmsRequestsApi.StatusPath);
        Assert.All(itms.Seen.Where(s => s.Path == ItmsRequestsApi.StatusPath), s => Assert.Equal(houseHost, s.Host));
        Assert.DoesNotContain(itms.Seen, s => s.Path == "/api/devices/requests" && s.Body != "{}");
        Assert.True(Asked() > start);

        // ITMS cannot be reached: said, the retry is recorded, the outcome is not changed.
        var (third, thirdHost) = await Connection(itms, "Retry Third");
        Guid offline = await Stored("FAILED", "RETRY-SN-7", third);
        itms.Mode[thirdHost] = "down";
        r = await Post(b, csrf, At(offline) + "/retry");
        Assert.Contains("ok=0", Told(r)); Assert.Contains("could not ask Retry Third", Told(r)); Assert.Equal("FAILED", await Outcome(offline));
        Assert.Equal("UNREACHABLE", await _f.ScalarAsync<string>("SELECT error_category FROM itms_submission_events WHERE request_id = @q AND source = 'HUB'", ("q", offline)));
        Assert.DoesNotContain(Key, Told(r));
    }

    // ------------------------------------------------------------------ ITMS API Connections

    [Fact]
    public async Task ItmsApiConnections_ShowEachConnectionWithItsHealth_TestItWithItsOwnKey_AndNeverShowAKey()
    {
        var itms = new StandInItms();
        var app = AppWith(itms);
        var (stage, stageHost) = await Connection(itms, "Conn Staging 215", "staging");
        var (prod, prodHost) = await Connection(itms, "Conn Production 215", "production", enable: false);
        var (b, csrf) = await SignedIn(app);

        string list = await b.GetStringAsync("/dashboard/connect");
        Assert.Contains("<h2>ITMS API Connections</h2>", list);
        foreach (string text in new[] { "Conn Staging 215", "Conn Production 215", "https://" + stageHost, "https://" + prodHost, "Last successful synchronization" }) Assert.Contains(text, list);
        string detail = await b.GetStringAsync("/dashboard/connect/" + stage);
        foreach (string row in new[] { "API base URL", "Authentication method", "Last successful synchronization", "Last error" }) Assert.Contains(">" + row + "</th>", detail);
        Assert.Contains("x-itms-api-key", detail); Assert.Contains("None recorded", detail);

        // Test Connection: asks that website with that connection's key, stores nothing there, and records the time.
        await _f.ExecAsync("UPDATE integrations SET last_ok_at = NULL, last_test_at = NULL WHERE code = @c", ("c", stage));
        int before = itms.Seen.Count;
        var tested = await Post(b, csrf, "/dashboard/connect/" + stage + "/test");
        Assert.Contains("ok=1", Told(tested));
        Assert.Equal(before + 1, itms.Seen.Count);
        Assert.Equal((stageHost, "/api/devices/requests", Key, "{}"), itms.Seen.Last());
        var health = await _f.RowAsync("SELECT last_test_ok, last_test_at IS NOT NULL AS tested, last_ok_at IS NOT NULL AS ok FROM integrations WHERE code = @c", ("c", stage));
        Assert.Equal(true, health["last_test_ok"]); Assert.Equal(true, health["tested"]); Assert.Equal(true, health["ok"]);

        // The website stops answering: the test says so, the last error is kept and shown, the last success stays.
        itms.Mode[stageHost] = "down";
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/connect/" + stage + "/test")));
        var failed = await _f.RowAsync("SELECT last_test_ok, last_ok_at IS NOT NULL AS ok, last_error <> '' AS err FROM integrations WHERE code = @c", ("c", stage));
        Assert.Equal(false, failed["last_test_ok"]); Assert.Equal(true, failed["ok"]); Assert.Equal(true, failed["err"]);
        detail = await b.GetStringAsync("/dashboard/connect/" + stage);
        Assert.DoesNotContain("None recorded", detail);
        itms.Mode.Remove(stageHost);

        // Disable and enable; the two connections keep separate keys and states.
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + stage + "/test")));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + stage + "/disable")));
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", stage)));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + stage + "/enable")));
        Assert.True(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", stage)));
        Assert.False(await _f.ScalarAsync<bool>("SELECT enabled FROM integrations WHERE code = @c", ("c", prod)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(DISTINCT secret) FROM integrations WHERE code IN (@a, @b) AND secret LIKE 'dp1:%'", ("a", stage), ("b", prod)));

        // The key is stored encrypted and is on no page of the Hub, whoever looks.
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE secret LIKE '%' || @k || '%'", ("k", Key)));
        foreach (string url in new[] { "/dashboard/connect", "/dashboard/connect/" + stage, "/dashboard/connect/" + prod, "/dashboard/itms", "/dashboard/lifecycle", "/dashboard/usbs", "/dashboard/audit", "/dashboard" })
            Assert.DoesNotContain(Key, await b.GetStringAsync(url));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE coalesce(old_value, '') || coalesce(new_value, '') || coalesce(details, '') LIKE '%' || @k || '%'", ("k", Key)));
    }

    // ------------------------------------------------------------------ the pieces

    [Fact]
    public void LifecycleAnswers_AreReadStrictly_UnknownOrMissingPartsAreNotReported_NeverInvented()
    {
        // A stage ITMS left out is "not reported"; extra stages (a Sold stage, say) are ignored; order is always the Hub's.
        var stages = ItmsLifecycle.ParseCounts("{\"success\":true,\"generated_at\":\"2026-12-22T03:04:05Z\",\"stages\":[{\"key\":\"final_qc\",\"count\":3},{\"key\":\"sold\",\"count\":99},{\"key\":\"hardware\",\"count\":12,\"pending\":null,\"blocked\":2,\"blocked_label\":\"returned\"},{\"key\":\"software\",\"count\":-4},{\"key\":\"inventory\",\"count\":\"many\"}]}", out var generated);
        Assert.Equal(new[] { "hardware", "software", "initial_qc", "inventory", "ecommerce", "final_testing", "final_qc" }, stages.Select(s => s.Key).ToArray());
        Assert.Equal(new long?[] { 12, null, null, null, null, null, 3 }, stages.Select(s => s.Count).ToArray());
        Assert.Null(stages[0].Pending); Assert.Equal(2, stages[0].Blocked); Assert.Equal("returned", stages[0].BlockedLabel);
        Assert.Equal(new DateTime(2026, 12, 22, 3, 4, 5, DateTimeKind.Utc), generated);
        // Not an answer of this kind at all: nothing is stored.
        foreach (string notIt in new[] { "", "<html>", "{}", "{\"success\":false,\"code\":\"LOOKUP_FAILED\"}", "{\"success\":true}", "{\"success\":true,\"stages\":\"seven\"}", "[1,2,3]" })
            Assert.Null(ItmsLifecycle.ParseCounts(notIt, out _));
        // The words for each failure never contain an address or a key, and there is one for every category the client reports.
        foreach (string category in new[] { "UNAUTHORIZED", "NOT_SUPPORTED", "INVALID_REQUEST", "SERVER_ERROR", "TIMEOUT", "UNREACHABLE", "BLOCKED_ADDRESS", "NO_KEY", "UNEXPECTED", "DISABLED" })
        {
            string text = ItmsLifecycle.ErrorText(category);
            Assert.False(string.IsNullOrWhiteSpace(text)); Assert.DoesNotContain("http", text, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("\u2014", text); Assert.DoesNotContain("\u2013", text);
        }
        Assert.Equal(new[] { "enable", "disable", "revoke", "archive", "permission", "destination" }, UsbManagement.Actions.Select(a => a.Key).ToArray());
        Assert.Null(UsbManagement.ActionOf("delete"));
    }
}
