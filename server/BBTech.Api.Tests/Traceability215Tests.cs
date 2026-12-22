using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BBTech.Api;
using BBTech.Api.Data;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.15.0: laptop inspection history, traceability and accountability. Test records arrive exactly as the Laptop
/// Tool sends them (the request and answer examples in tests/fixtures/test-events are read here and never changed),
/// are stored once, never overwritten and never guessed onto a laptop; the backfill copies older inspections in and
/// can be run again; counts keep every result as itself; what ITMS knows is fetched through the laptop's own
/// connection and shown beside the Hub's records; a reference goes to ITMS only when a Super Admin confirms it, once,
/// and never to another environment. The ITMS website is a stand-in inside the test, answering with an answer
/// recorded from the Host STG ITMS (ids and names replaced) and with answers written to the contract.
/// </summary>
public sealed class Traceability215Tests : IClassFixture<ApiFixture>, IDisposable
{
    private const string Key = "test-only-trace-key-0123456789abcd", Password = "a long test password 1";
    private readonly ApiFixture _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-trace-" + Guid.NewGuid().ToString("N"));
    private readonly DateTime _now = new DateTime(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc);
    public Traceability215Tests(ApiFixture f) { _f = f; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    // ------------------------------------------------------------------ fixtures of the Laptop Tool (read only)

    private static string FixtureDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "tests", "fixtures", "test-events");
            if (Directory.Exists(p)) return p;
        }
        throw new DirectoryNotFoundException("tests/fixtures/test-events was not found above " + AppContext.BaseDirectory);
    }
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(FixtureDir(), name));
    private static string ServerFixture(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "server", "BBTech.Api.Tests", "Fixtures", name);
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        throw new FileNotFoundException(name);
    }
    private static string Canon(string json) => CanonicalJson.Write(LenientJson.ParseObject(json));
    private static string Canon(Dictionary<string, object> map) => CanonicalJson.Write(map);
    private static List<Dictionary<string, object>> EventsOf(string requestJson) => ((List<object>)LenientJson.ParseObject(requestJson)["events"]).Cast<Dictionary<string, object>>().ToList();
    private static string Request(params Dictionary<string, object>[] events) => CanonicalJson.Write(new Dictionary<string, object> { ["format"] = "bbtech-test-events/1", ["events"] = events.Cast<object>().ToList() });

    /// <summary>
    /// An event like the tool's example, for another laptop and with an id of its own, with its content hash made the
    /// way the tool makes it. <paramref name="change"/> sets the fields a test is about.
    /// </summary>
    private static Dictionary<string, object> Event(string serial, string testId, string status, string completed, Action<Dictionary<string, object>> change = null, string tester = "Riyad", string manufacturer = "LENOVO")
    {
        var e = EventsOf(Fixture("normal-attempt.json"))[0];
        e["event_id"] = Guid.NewGuid().ToString();
        e["laptop"] = new Dictionary<string, object>
        {
            ["identity_key"] = "serial:" + manufacturer + ":" + serial, ["identity_method"] = "SERIAL", ["serial_number"] = serial, ["system_uuid"] = null, ["board_serial"] = null, ["manufacturer"] = manufacturer, ["model"] = "ThinkPad T14 Gen 2",
        };
        e["test_id"] = testId; e["test_name"] = testId; e["status"] = status; e["completed_at"] = completed; e["started_at"] = null; e["session_id"] = "first-" + serial; e["session_number"] = 1L;
        e["kind"] = TestEventKind.Of(testId); e["category"] = TestEventCategory.Of(testId);
        e["tester"] = new Dictionary<string, object> { ["employee_ref"] = "BBE-" + tester.ToUpperInvariant(), ["employee_id"] = null, ["name"] = tester, ["department"] = "Hardware" };
        e["tester_source"] = "PER_TEST";
        e["details"] = "performed_by=" + tester + "|BBE-" + tester.ToUpperInvariant() + "|Hardware";
        change?.Invoke(e);
        e["content_sha256"] = TestEventBuilder.ContentSha256(e);
        return e;
    }

    private static (long Accepted, long Present, List<Dictionary<string, object>> Rejected) Answer(Dictionary<string, object> body) =>
        ((long)body["accepted"], (long)body["already_present"], ((List<object>)body["rejected"]).Cast<Dictionary<string, object>>().ToList());

    private async Task<Guid> LaptopId(string serial) => Guid.Parse(await _f.ScalarAsync<string>("SELECT laptop_id::text FROM laptops WHERE serial_number = @s", ("s", serial)));

    // ------------------------------------------------------------------ the stand-in ITMS website

    private sealed class StandInItms : HttpMessageHandler
    {
        public readonly Dictionary<string, string> Mode = new();                                   // host -> "old" | "broken" | "down"
        public readonly Dictionary<string, Func<JsonElement, string>> History = new();              // host -> the answer to a traceability question
        public readonly List<(string Host, string Path, string Key, string Body)> Seen = new();
        public readonly Dictionary<string, string> References = new(StringComparer.OrdinalIgnoreCase);   // reference id -> device id
        public string ReferenceError;                                                              // set to answer references with this code

        private static HttpResponseMessage Json(int code, object body) => new((HttpStatusCode)code) { Content = new StringContent(body as string ?? JsonSerializer.Serialize(body)) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string host = request.RequestUri!.Host, path = request.RequestUri.AbsolutePath, key = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null;
            string body = await request.Content!.ReadAsStringAsync(ct);
            lock (Seen) Seen.Add((host, path, key, body));
            string mode = Mode.GetValueOrDefault(host, "");
            if (mode == "down") throw new HttpRequestException("connection refused");
            if (key != Key) return Json(401, new { success = false, code = "UNAUTHORIZED" });
            if (path == "/api/devices/requests") return Json(422, new { success = false, code = "INVALID_REQUEST" });   // the connection test
            if (mode == "old") return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>Not found</html>") };
            if (mode == "broken") return Json(500, new { success = false, code = "LOOKUP_FAILED" });
            var asked = JsonDocument.Parse(body).RootElement;
            if (path == ItmsTraceabilityApi.Path)
                return History.TryGetValue(host, out var answer) ? Json(200, answer(asked)) : Json(200, new { success = true, laptops = Array.Empty<object>(), unregistered_requests = Array.Empty<object>() });
            if (path == ItmsTraceabilityApi.ReferencesPath)
            {
                if (ReferenceError != null) return Json(ReferenceError == "LAPTOP_NOT_FOUND" ? 404 : 409, new { success = false, code = ReferenceError, error = "refused" });
                string id = asked.GetProperty("reference_id").GetString(), device = asked.GetProperty("device_id").GetString();
                lock (References)
                {
                    if (References.TryGetValue(id, out var had)) return had == device ? Json(200, new { success = true, already_recorded = true, id, received_at = "2026-12-21T05:00:00Z" }) : Json(409, new { success = false, code = "RECORD_CONFLICT" });
                    References[id] = device;
                }
                return Json(201, new { success = true, already_recorded = false, id, received_at = "2026-12-21T05:00:00Z" });
            }
            return Json(404, "<html>Not found</html>");
        }

        public int Asked(string host, string path) { lock (Seen) return Seen.Count(s => s.Host == host && s.Path == path); }
    }

    /// <summary>An answer written to the contract, with everything the recorded Host STG answer does not happen to hold: a review, two Final Testing rounds with items, events and a reference.</summary>
    private static string FullAnswer(string deviceId, string stockId, string hwSerial, string requestId, string brand = "LENOVO", string model = "ThinkPad T14 Gen 2") => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["success"] = true, ["generated_at"] = "2026-12-21T04:00:00Z", ["source"] = "itms", ["final_qc_required"] = true, ["final_checklist"] = Array.Empty<object>(),
        ["unregistered_requests"] = new[] { new Dictionary<string, object> { ["request_id"] = Guid.NewGuid().ToString(), ["received_at"] = "2026-12-20T01:00:00Z", ["queue_status"] = "pending", ["decision"] = null, ["decided_by"] = null, ["decided_at"] = null, ["rejection_reason"] = null } },
        ["laptops"] = new[]
        {
            new Dictionary<string, object>
            {
                ["device_id"] = deviceId, ["stock_id"] = stockId, ["hw_serial"] = hwSerial, ["system_uuid"] = null, ["board_serial"] = null, ["device_name"] = "LENOVO T14 i5", ["model_number"] = "T14", ["brand"] = brand, ["model"] = model,
                ["itms_stage"] = "Final QC", ["lifecycle_stage"] = "final_qc", ["channel"] = "FC", ["registered_at"] = "2026-12-01T01:00:00Z", ["updated_at"] = "2026-12-20T09:00:00Z", ["removed"] = false,
                ["final_qc_approved"] = true, ["shipment_status"] = "not_shipped",
                ["inspection_reviews"] = new[] { new Dictionary<string, object>
                {
                    ["request_id"] = requestId, ["request_no"] = "REQ-0042", ["received_at"] = "2026-12-01T00:50:00Z", ["registered_from"] = true, ["overall_result"] = "PASS", ["tested_by"] = "Riyad",
                    ["queue_status"] = "done", ["decision"] = "create_new", ["decided_by"] = new { id = "10000000-0000-4000-8000-000000000001", name = "Reviewer One" }, ["decided_at"] = "2026-12-01T01:00:00Z", ["rejection_reason"] = null,
                } },
                ["final_rounds"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["check_id"] = "c1", ["round_no"] = 1, ["status"] = "closed", ["source"] = "itms", ["tool_record_id"] = null, ["started_at"] = "2026-12-18T01:00:00Z", ["started_by"] = new { id = "10000000-0000-4000-8000-000000000002", name = "Starter" },
                        ["assigned_tester"] = new { id = "10000000-0000-4000-8000-000000000003", name = "Final Tester" }, ["assigned_approver"] = new { id = "10000000-0000-4000-8000-000000000004", name = "Final Approver" },
                        ["result"] = "fail", ["tested_by"] = new { id = "10000000-0000-4000-8000-000000000003", name = "Final Tester" }, ["tested_at"] = "2026-12-18T02:00:00Z", ["tool_tested_at"] = null, ["notes"] = "Speaker crackles", ["issues"] = "speaker",
                        ["items"] = new object[]
                        {
                            new Dictionary<string, object> { ["key"] = "identity", ["label"] = "Correct laptop and serial number", ["group"] = "Identity and record", ["allow_na"] = false, ["answer"] = "pass", ["remark"] = null },
                            new Dictionary<string, object> { ["key"] = "speaker", ["label"] = "Speakers", ["group"] = "Sound and camera", ["allow_na"] = false, ["answer"] = "fail", ["remark"] = "crackles" },
                            new Dictionary<string, object> { ["key"] = "camera", ["label"] = "Camera", ["group"] = "Sound and camera", ["allow_na"] = true, ["answer"] = "na", ["remark"] = null },
                            new Dictionary<string, object> { ["key"] = "ports", ["label"] = "Ports", ["group"] = "Connections", ["allow_na"] = false, ["answer"] = "not_tested", ["remark"] = null },
                            new Dictionary<string, object> { ["key"] = "wifi", ["label"] = "Wi-Fi", ["group"] = "Connections", ["allow_na"] = false, ["answer"] = null, ["remark"] = null },
                        },
                        ["other_answers"] = new { }, ["qc_decision"] = "returned", ["qc_by"] = new { id = "10000000-0000-4000-8000-000000000004", name = "Final Approver" }, ["qc_at"] = "2026-12-18T03:00:00Z", ["qc_notes"] = "fix speaker",
                        ["return_stage"] = "hardware", ["returned_by"] = new { id = "10000000-0000-4000-8000-000000000004", name = "Final Approver" }, ["returned_at"] = "2026-12-18T03:00:00Z", ["closed_reason"] = null,
                    },
                    new Dictionary<string, object>
                    {
                        ["check_id"] = "c2", ["round_no"] = 2, ["status"] = "closed", ["source"] = "laptop_tool", ["tool_record_id"] = "t-2", ["started_at"] = "2026-12-19T01:00:00Z", ["started_by"] = null,
                        ["assigned_tester"] = null, ["assigned_approver"] = null, ["result"] = "pass", ["tested_by"] = new { id = "10000000-0000-4000-8000-000000000005", name = "Same Person" }, ["tested_at"] = "2026-12-19T02:00:00Z",
                        ["tool_tested_at"] = "2026-12-19T01:59:00Z", ["notes"] = "", ["issues"] = "", ["items"] = Array.Empty<object>(), ["other_answers"] = new { },
                        ["qc_decision"] = "approved", ["qc_by"] = new { id = "10000000-0000-4000-8000-000000000005", name = "Same Person" }, ["qc_at"] = "2026-12-19T03:00:00Z", ["qc_notes"] = "",
                        ["return_stage"] = null, ["returned_by"] = null, ["returned_at"] = null, ["closed_reason"] = null,
                    },
                },
                ["events"] = new[] { new Dictionary<string, object> { ["id"] = "e1", ["event"] = "final_qc_approved", ["at"] = "2026-12-19T03:00:00Z", ["actor"] = new { id = "10000000-0000-4000-8000-000000000005", name = "Same Person" }, ["old_value"] = null, ["new_value"] = "approved", ["reason"] = null, ["check_id"] = "c2" } },
                ["stage_changes"] = new[] { new Dictionary<string, object> { ["id"] = "s1", ["from"] = "Final Testing", ["to"] = "Final QC", ["changed_by"] = new { id = "10000000-0000-4000-8000-000000000002", name = "Starter" }, ["at"] = "2026-12-19T02:30:00Z" } },
                ["hub_references"] = Array.Empty<object>(),
            },
        },
    });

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
    private static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
    private static string Section(string html, string id) => Regex.Match(html, "<section id=\"" + id + "\">(.*?)</section>", RegexOptions.Singleline).Groups[1].Value;

    private async Task<(string Code, string Host)> Connection(StandInItms itms, string name, string environment = "test")
    {
        string host = "trace-" + Guid.NewGuid().ToString("N").Substring(0, 10) + ".example.test";
        await using var c = await _f.Db.OpenAsync();
        var r = await ItmsConnections.SaveAsync(c, new HttpClient(itms), null, name + " " + host.Substring(6, 6), environment, "https://" + host, Key, false, Boss);
        Assert.Equal(200, r.Status);
        string code = (string)r.Body["code"];
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return (code, host);
    }

    /// <summary>A laptop the Hub knows from one sealed inspection that was sent to the given ITMS connection.</summary>
    private async Task<(Guid Laptop, Guid Request, Guid Inspection)> SubmittedLaptop(string serial, string connection, string failTest = null, string op = "Employee A", DateTime? completed = null)
    {
        var usb = await _f.NewUsb();
        var doc = PlatformTestKit.Document(serial: serial, usb: usb.Id, failTest: failTest, op: op, completed: completed);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(doc))).Status);
        var inspection = Guid.Parse(doc.InspectionId.ToString());
        var request = Guid.NewGuid();
        if (connection != null)
        {
            await _f.ExecAsync("UPDATE inspections SET itms_request_id = @q WHERE inspection_id = @i", ("q", request), ("i", inspection));
            await _f.ExecAsync("INSERT INTO itms_submissions (registration_id, request_id, outcome, error_category, serial_number, integration_code, environment) VALUES (@u, @q, 'RECEIVED', '', @s, @c, 'test')",
                ("u", usb.Id), ("q", request), ("s", serial), ("c", connection));
        }
        return (await LaptopId(serial), request, inspection);
    }

    private PlatformSyncClient Sync(string key) => new("http://localhost", key, _f.Factory.CreateClient(), () => _now) { Computer = ApiFixture.TestComputer };

    // ================================================================== ingestion: exactly what the tool sends

    [Fact]
    public async Task TheToolsOwnExamples_AreAccepted_AndAnsweredAsItsExamplesSay()
    {
        var usb = await _f.NewUsb();
        Task<(HttpStatusCode Status, Dictionary<string, object> Body)> Send(string json) => usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", json);

        // One normal attempt: the answer is the tool's "accepted" example, to the letter.
        var (s1, a1) = await Send(Fixture("normal-attempt.json"));
        Assert.Equal(HttpStatusCode.OK, s1);
        Assert.Equal(Canon(Fixture("response-accepted.json")), Canon(a1));
        var normal = EventsOf(Fixture("normal-attempt.json"))[0];
        var stored = await _f.RowAsync("SELECT status, origin, attribution_level, tester_source, tester_name, tester_employee_ref, identity_state, content_sha256, test_id, session_id, started_at IS NULL AS no_start, usb_registration_id, received_from, laptop_id IS NOT NULL AS attached FROM test_attempts WHERE event_id = @e",
            ("e", Guid.Parse((string)normal["event_id"])));
        Assert.Equal(normal["status"], stored["status"]); Assert.Equal("LIVE", stored["origin"]); Assert.Equal(normal["content_sha256"], stored["content_sha256"]);
        Assert.Equal(normal["session_id"], stored["session_id"]);                                       // text, not a UUID
        Assert.Equal(normal["usb_registration_id"], stored["usb_registration_id"]);                     // the USB the row was recorded with, as sent
        Assert.Equal(usb.Id, stored["received_from"]);                                                  // the USB that uploaded it
        Assert.True((bool)stored["attached"]); Assert.Equal("MATCHED", stored["identity_state"]);

        // The three-attempts example is answered with the tool's "partial" example when one attempt is already here
        // and one id is here with other content: one new, one already present, one conflict.
        var three = EventsOf(Fixture("repeated-three-attempts.json"));
        Assert.Equal(3, three.Count);
        var other = new Dictionary<string, object>(three[2]) { ["comment"] = "something else was written here" };
        other["content_sha256"] = TestEventBuilder.ContentSha256(other);
        var before = Answer((await Send(Request(three[0], other))).Body);
        Assert.Equal((2L, 0L), (before.Accepted, before.Present));
        var (s3, a3) = await Send(Fixture("repeated-three-attempts.json"));
        Assert.Equal(HttpStatusCode.OK, s3);
        Assert.Equal(Canon(Fixture("response-partial.json")), Canon(a3));
        // The stored version of the conflicting id is still the first one, and what arrived later is kept beside it.
        Assert.Equal("something else was written here", await _f.ScalarAsync<string>("SELECT comment FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)three[2]["event_id"]))));
        Assert.Equal((string)three[2]["content_sha256"], await _f.ScalarAsync<string>("SELECT received_sha256 FROM test_attempt_conflicts WHERE event_id = @e", ("e", Guid.Parse((string)three[2]["event_id"]))));

        // Every other example of the tool is accepted whole.
        foreach (string name in new[] { "repair-row.json", "selection-row.json", "skipped-test.json", "deleted-row.json", "backfilled-row.json" })
        {
            var events = EventsOf(Fixture(name));
            var (status, body) = await Send(Fixture(name));
            Assert.True(status == HttpStatusCode.OK, name + ": " + status);
            var a = Answer(body);
            Assert.True(a.Rejected.Count == 0, name + ": " + (a.Rejected.Count > 0 ? a.Rejected[0]["reason"] : ""));
            Assert.Equal(events.Count, a.Accepted + a.Present);
            // Sent again, everything is already present and nothing is stored twice.
            var again = Answer((await Send(Fixture(name))).Body);
            Assert.Equal((0L, (long)events.Count, 0), (again.Accepted, again.Present, again.Rejected.Count));
        }

        // What each example became.
        var skipped = EventsOf(Fixture("skipped-test.json"))[0];
        Assert.Equal("SKIPPED", await _f.ScalarAsync<string>("SELECT status FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)skipped["event_id"]))));   // as recorded, not a pass and not a fail
        var selection = EventsOf(Fixture("selection-row.json"))[0];
        Assert.Equal("SELECTION", await _f.ScalarAsync<string>("SELECT kind FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)selection["event_id"]))));
        var repair = EventsOf(Fixture("repair-row.json")).First(e => (string)e["kind"] == "REPAIR");
        Assert.Equal("REPAIR", await _f.ScalarAsync<string>("SELECT kind FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)repair["event_id"]))));
        foreach (var e in EventsOf(Fixture("backfilled-row.json")))
        {
            var row = await _f.RowAsync("SELECT origin, required IS NULL AS unknown_required, definitions_version IS NULL AS unknown_version FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"])));
            Assert.Equal(e["origin"], row["origin"]);
            Assert.True((bool)row["unknown_required"]); Assert.True((bool)row["unknown_version"]);        // not known for an older row, and not made up
        }

        // The deletion is an event of its own: the attempt stays exactly as it was and is marked through the deletion.
        var deleted = EventsOf(Fixture("deleted-row.json"));
        var attempt = deleted.Single(e => e["deleted"] is false); var deletion = deleted.Single(e => e["deleted"] is true);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)attempt["event_id"]))));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)deletion["event_id"]))));
        Assert.Equal((string)attempt["event_id"], await _f.ScalarAsync<string>("SELECT deletes_event_id::text FROM test_attempt_deletions WHERE event_id = @e", ("e", Guid.Parse((string)deletion["event_id"]))));
        Assert.Equal((string)attempt["status"], await _f.ScalarAsync<string>("SELECT status FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)attempt["event_id"]))));

        // On the laptop's page: three attempts of the keyboard numbered in order, each with its own tester.
        var id = await LaptopId((string)((Dictionary<string, object>)normal["laptop"])["serial_number"]);
        await using var conn = await _f.Db.OpenAsync();
        var trace = await TraceStore.LaptopAsync(conn, id);
        var keyboard = trace.Attempts.Where(a => three.Any(t => (string)t["event_id"] == (string)a["event_id"])).ToList();
        Assert.Equal(3, keyboard.Count);
        var numbers = keyboard.Select(a => (long)a["attempt_no"]).ToList();                             // other examples hold keyboard rows of the same laptop too (the repair), so the numbers only have to rise
        Assert.True(numbers[0] < numbers[1] && numbers[1] < numbers[2], string.Join(",", numbers));
        Assert.Equal(new[] { "Riyad", "Salma", "Tanvir" }, keyboard.Select(a => (string)a["tester_name"]));
        Assert.All(keyboard, a => Assert.Equal("PER_TEST", a["attribution_level"]));
        Assert.True(trace.Attempts.Single(a => (string)a["event_id"] == (string)attempt["event_id"])["deleted"] is true);
    }

    [Fact]
    public async Task AnEvent_IsStoredOnce_NeverOverwritten_AndOneBadEventNeverFailsTheOthers()
    {
        var usb = await _f.NewUsb();
        var other = await _f.NewUsb();
        Task<(HttpStatusCode Status, Dictionary<string, object> Body)> Send(HttpClient http, string json) => http.Send(HttpMethod.Post, "/v2/laptops/test-events", json);
        string serial = "IDEM" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var e = Event(serial, "Keyboard", "FAIL", "2026-12-20T01:00:00Z", x => x["comment"] = "Key F5");

        Assert.Equal((1L, 0L, 0), Shape(Answer((await Send(usb.Http, Request(e))).Body)));
        Assert.Equal((0L, 1L, 0), Shape(Answer((await Send(usb.Http, Request(e))).Body)));
        // Another USB sends the same row with other sending details (its own USB, another origin): still the same event.
        var carried = new Dictionary<string, object>(e) { ["origin"] = "BACKFILL_CARRIER", ["usb_registration_id"] = other.Id, ["sequence"] = 9L };
        Assert.Equal(e["content_sha256"], TestEventBuilder.ContentSha256(carried));
        Assert.Equal((0L, 1L, 0), Shape(Answer((await Send(other.Http, Request(carried))).Body)));
        Assert.Equal("LIVE", await _f.ScalarAsync<string>("SELECT origin FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"]))));

        // The same id with another result: a conflict. The stored row keeps its first content however often the other arrives.
        var changed = new Dictionary<string, object>(e) { ["status"] = "PASS" };
        changed["content_sha256"] = TestEventBuilder.ContentSha256(changed);
        for (int i = 0; i < 2; i++)
        {
            var a = Answer((await Send(other.Http, Request(changed))).Body);
            Assert.Equal((0L, 0L, 1), Shape(a));
            Assert.Equal("CONFLICT", a.Rejected[0]["code"]); Assert.Equal(e["event_id"], a.Rejected[0]["event_id"]);
        }
        Assert.Equal("FAIL", await _f.ScalarAsync<string>("SELECT status FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"]))));
        var conflict = await _f.RowAsync("SELECT count(*) AS n, max(times_received)::bigint AS times, max(received_from) AS usb FROM test_attempt_conflicts WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"])));
        Assert.Equal((1L, 2L, other.Id), ((long)conflict["n"], (long)conflict["times"], (string)conflict["usb"]));

        // The database itself refuses to rewrite or delete a test record.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync("UPDATE test_attempts SET status = 'PASS' WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"]))));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync("DELETE FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)e["event_id"]))));

        // A request with good and bad events: the good ones are stored, each bad one is named with its reason.
        var good1 = Event(serial, "Camera", "PASS", "2026-12-20T01:05:00Z");
        var good2 = Event(serial, "Speaker", "NOT_TESTED", "2026-12-20T01:06:00Z");
        var badHash = Event(serial, "Display", "PASS", "2026-12-20T01:07:00Z"); badHash["comment"] = "edited after the hash was made";
        var badOrigin = Event(serial, "Display", "PASS", "2026-12-20T01:08:00Z", x => x["origin"] = "BACKFILL_SEALED");
        var future = Event(serial, "Display", "PASS", DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
        var noLaptop = Event(serial, "Display", "PASS", "2026-12-20T01:09:00Z"); noLaptop.Remove("laptop");
        var noTime = Event(serial, "Display", "TESTING", null);
        var mixed = Answer((await Send(usb.Http, Request(good1, badHash, badOrigin, good2, future, noLaptop, noTime, e))).Body);
        Assert.Equal((2L, 1L, 5), Shape(mixed));
        Assert.All(mixed.Rejected, r => Assert.Equal("INVALID", r["code"]));
        Assert.Equal(new[] { badHash, badOrigin, future, noLaptop, noTime }.Select(x => (string)x["event_id"]), mixed.Rejected.Select(r => (string)r["event_id"]));
        Assert.Contains("content_sha256 does not match", (string)mixed.Rejected[0]["reason"]);
        Assert.Equal(8L, mixed.Accepted + mixed.Present + mixed.Rejected.Count);                         // every event of the request is accounted for
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE event_id = ANY(@ids)", ("ids", new[] { badHash, badOrigin, future, noLaptop, noTime }.Select(x => Guid.Parse((string)x["event_id"])).ToArray())));

        // A row still being tested has a start and no end: accepted, with no completion time and no duration.
        var testing = Event(serial, "Battery", "TESTING", null, x => x["started_at"] = "2026-12-20T02:00:00Z");
        Assert.Equal((1L, 0L, 0), Shape(Answer((await Send(usb.Http, Request(testing))).Body)));
        Assert.True(await _f.ScalarAsync<bool>("SELECT completed_at IS NULL AND started_at IS NOT NULL FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)testing["event_id"]))));

        // Whole requests the tool must split or keep: wrong format, too many events, not JSON, no USB key.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(usb.Http, "{\"format\":\"something-else/1\",\"events\":[]}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(usb.Http, "not json")).Status);
        var many = Enumerable.Range(0, 201).Select(i => Event(serial, "Keyboard", "PASS", "2026-12-20T03:00:00Z")).ToArray();
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send(usb.Http, Request(many))).Status);
        Assert.Equal((200L, 0L, 0), Shape(Answer((await Send(usb.Http, Request(many.Take(200).ToArray()))).Body)));   // the limit itself is accepted
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Factory.CreateClient().PostAsync("/v2/laptops/test-events", new StringContent(Request(e), System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.Client("bbt_not-a-key").Send(HttpMethod.Post, "/v2/laptops/test-events", Request(e))).Status);
    }

    private static (long, long, int) Shape((long Accepted, long Present, List<Dictionary<string, object>> Rejected) a) => (a.Accepted, a.Present, a.Rejected.Count);

    [Fact]
    public async Task TheToolsOwnClient_UploadsItsJournalRows_AndADeletionLater()
    {
        var admin = _f.Client(_f.AdminKey, "touhidul");
        var (s, reg) = await admin.Send(HttpMethod.Post, "/v2/admin/usb", PlatformTestKit.Obj(("label", "Trace client " + Guid.NewGuid().ToString("N").Substring(0, 6)), ("department", "Hardware")));
        Assert.Equal(HttpStatusCode.OK, s);
        var (cs, code) = await admin.Send(HttpMethod.Post, "/v2/admin/usb/" + (string)reg["registration_id"] + "/enrollment", "{}");
        Assert.Equal(HttpStatusCode.OK, cs);
        var enrolled = await PlatformSyncClient.EnrollAsync("http://localhost", (string)code["code"], "2.15.0", _f.Factory.CreateClient());

        string serial = "CLIENT" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var laptop = new LaptopInfo { Manufacturer = "DELL", Model = "Latitude 7420", SerialNumber = serial }.DeriveIdentity();
        TestResultRecord Row(string test, string status, int minute, string comment = "", string by = null, bool deleted = false) => new()
        {
            TestResultId = Guid.NewGuid().ToString(), InspectionId = "insp-1", TestId = test, TestName = test, Status = status, Comment = comment, Department = "Hardware", OperatorName = "Operator One", OperatorId = "E-9",
            Details = by == null ? "" : InspectionSessions.WithEmployee(null, by, "BBE-" + by.ToUpperInvariant(), "Hardware"), CompletedAt = new DateTime(2026, 12, 20, 4, minute, 0, DateTimeKind.Utc), Deleted = deleted,
        };
        var rows = new List<TestResultRecord> { Row("Keyboard", "FAIL", 1, "Key F5", "Riyad"), Row("Keyboard", "PASS", 30, "replaced", "Salma"), Row("Camera", "NOT TESTED", 31), Row("Speaker", "FAIL", 32, "wrong laptop") };
        var context = new TestEventContext { Laptop = laptop, ToolVersion = "2.15.0", UsbRegistrationId = enrolled.RegistrationId.ToString(), WorkstationId = "abcd", UtcOffsetMinutes = _ => 360 };
        var box = new TestEventOutbox(Path.Combine(_dir, "usb"), () => _now);
        Assert.Equal(4, box.Enqueue("device-1", TestEventBuilder.Build(rows, context)));

        var result = new SyncPassResult();
        await Sync(enrolled.ApiKey).UploadTestEventsAsync(box, result);
        Assert.True(result.TestEventMessage == null, result.TestEventMessage);
        Assert.Equal((0, 0), (box.PendingCount, box.RejectedCount));
        var id = await LaptopId(serial);
        Assert.Equal(4L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l", ("l", id)));
        Assert.Equal("NOT_TESTED", await _f.ScalarAsync<string>("SELECT status FROM test_attempts WHERE laptop_id = @l AND test_id = 'Camera'", ("l", id)));
        Assert.Equal("SESSION_OPERATOR", await _f.ScalarAsync<string>("SELECT attribution_level FROM test_attempts WHERE laptop_id = @l AND test_id = 'Camera'", ("l", id)));   // no tester on the row: the operator, said to be that
        Assert.Equal("Operator One", await _f.ScalarAsync<string>("SELECT tester_name FROM test_attempts WHERE laptop_id = @l AND test_id = 'Camera'", ("l", id)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l AND attribution_level = 'PER_TEST' AND test_id = 'Keyboard'", ("l", id)));

        // Nothing waits, so a second pass sends nothing; enqueueing the same rows again adds nothing.
        Assert.Equal(0, box.Enqueue("device-1", TestEventBuilder.Build(rows, context)));
        // The operator deletes the wrong row: only the deletion travels, and the attempt on the Hub stays as it was.
        rows[3].Deleted = true;
        Assert.Equal(1, box.Enqueue("device-1", TestEventBuilder.Build(rows, context, new[] { rows[3].TestResultId })));
        await Sync(enrolled.ApiKey).UploadTestEventsAsync(box, new SyncPassResult());
        Assert.Equal(0, box.PendingCount);
        Assert.Equal(4L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l", ("l", id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempt_deletions d JOIN test_attempts a ON a.event_id = d.deletes_event_id WHERE a.laptop_id = @l AND a.test_id = 'Speaker' AND a.status = 'FAIL'", ("l", id)));

        await using var conn = await _f.Db.OpenAsync();
        var sum = TraceStore.Summarize(await TraceStore.LaptopAsync(conn, id));
        Assert.Equal((4, 1), (sum.Attempts, sum.Deleted));
        Assert.Equal(1, sum.Latest["PASS"]);                    // the keyboard, after its second attempt
        Assert.Equal(1, sum.Latest["NOT_TESTED"]);              // the camera: not a pass
        Assert.False(sum.Latest.ContainsKey("FAIL"));           // the only fail left was deleted on the laptop
    }

    [Fact]
    public async Task ALaptopWithoutAVerifiedIdentity_IsNeverGuessed()
    {
        var usb = await _f.NewUsb();
        Task<(HttpStatusCode Status, Dictionary<string, object> Body)> Send(params Dictionary<string, object>[] e) => usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(e));
        Dictionary<string, object> Unverified(string serial, string manufacturer, string test = "Keyboard") => Event(serial, test, "PASS", "2026-12-20T05:00:00Z", x =>
        {
            var l = (Dictionary<string, object>)x["laptop"];
            l["identity_key"] = null; l["identity_method"] = "UNVERIFIED"; l["manufacturer"] = manufacturer;
        });
        string tag = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();

        // One laptop has this serial number: the record is attached to it, and says how.
        string one = "ONE" + tag;
        await Send(Event(one, "Display", "PASS", "2026-12-20T04:00:00Z"));
        var a1 = Unverified(one.ToLowerInvariant() + " ", "LENOVO");
        Assert.Equal((1L, 0L, 0), Shape(Answer((await Send(a1)).Body)));
        var row = await _f.RowAsync("SELECT laptop_id::text AS laptop_id, identity_state, identity_key IS NULL AS no_key FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)a1["event_id"])));
        Assert.Equal(((await LaptopId(one)).ToString(), "MATCHED_BY_SERIAL", true), ((string)row["laptop_id"], (string)row["identity_state"], (bool)row["no_key"]));

        // The serial number is right but the record says another manufacturer: held.
        var a2 = Unverified(one, "HP");
        // No laptop has the serial number: held (and no laptop is invented for it).
        string none = "NONE" + tag;
        var a3 = Unverified(none, "DELL");
        // Two laptops have the serial number: held.
        string two = "TWO" + tag;
        await Send(Event(two, "Display", "PASS", "2026-12-20T04:00:00Z", manufacturer: "DELL"), Event(two, "Display", "PASS", "2026-12-20T04:00:00Z", manufacturer: "ACER"));
        var a4 = Unverified(two, "");
        // No serial number at all: held.
        var a5 = Unverified("", "DELL");
        var answer = Answer((await Send(a2, a3, a4, a5)).Body);
        Assert.Equal((4L, 0L, 0), Shape(answer));                                                    // kept, not refused: the tool must not send them forever
        foreach (var held in new[] { a2, a3, a4, a5 })
            Assert.Equal("HELD", await _f.ScalarAsync<string>("SELECT identity_state FROM test_attempts WHERE event_id = @e AND laptop_id IS NULL", ("e", Guid.Parse((string)held["event_id"]))));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM laptops WHERE serial_number = @s", ("s", none)));

        // The held records are listed for review; only a Super Admin can attach them, with a reason, and it is recorded.
        var app = AppWith(new StandInItms());
        var (boss, csrf) = await SignedIn(app);
        var (plain, plainCsrf) = await SignedIn(app, "trace-plain-" + tag.ToLowerInvariant(), "Admin");
        string heldPage = await boss.GetStringAsync("/dashboard/trace/held");
        Assert.Contains(none, heldPage); Assert.Contains("No laptop in the Hub has this serial number.", heldPage); Assert.Contains("2 laptops have this serial number.", heldPage);
        long attempt = await _f.ScalarAsync<long>("SELECT attempt_id FROM test_attempts WHERE event_id = @e", ("e", Guid.Parse((string)a3["event_id"])));
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/held/" + attempt + "/attach", ("laptop", one), ("note", "I checked the label"))).StatusCode);
        Assert.Contains("does not point to exactly one laptop", Told(await Post(boss, csrf, "/dashboard/trace/held/" + attempt + "/attach", ("laptop", two), ("note", "I checked the label"))));
        Assert.Contains("ok=0", Told(await Post(boss, csrf, "/dashboard/trace/held/" + attempt + "/attach", ("laptop", one), ("note", ""))));
        Assert.True(await _f.ScalarAsync<bool>("SELECT laptop_id IS NULL FROM test_attempts WHERE attempt_id = @a", ("a", attempt)));
        Assert.Contains("ok=1", Told(await Post(boss, csrf, "/dashboard/trace/held/" + attempt + "/attach", ("laptop", one), ("note", "The label on the lid shows this serial number"))));
        Assert.Equal("ATTACHED_BY_ADMIN", await _f.ScalarAsync<string>("SELECT identity_state FROM test_attempts WHERE attempt_id = @a AND laptop_id = @l", ("a", attempt), ("l", await LaptopId(one))));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM correction_events WHERE kind = 'HELD_RECORD_ATTACHED' AND laptop_id = @l AND recorded_by = 'touhidul'", ("l", await LaptopId(one))));
        // A record that belongs to a laptop can never be moved to another one, by anyone.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync("UPDATE test_attempts SET laptop_id = (SELECT laptop_id FROM laptops WHERE serial_number = @t LIMIT 1) WHERE attempt_id = @a", ("t", two), ("a", attempt)));
    }

    // ================================================================== counts, numbering, attribution, missing tests

    [Fact]
    public async Task Counts_KeepEveryResultAsItself_AndAttemptsAreNumberedPerTest()
    {
        var usb = await _f.NewUsb();
        string serial = "COUNT" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var events = new[]
        {
            Event(serial, "Keyboard", "PASS", "2026-12-20T01:10:00Z", tester: "Riyad"),
            Event(serial, "Keyboard", "FAIL", "2026-12-20T01:40:00Z", x => x["comment"] = "Key F5", tester: "Salma"),
            Event(serial, "Repair:Keyboard", "PASS", "2026-12-20T02:35:00Z", x => { x["started_at"] = "2026-12-20T02:30:00Z"; x["comment"] = "Keyboard replaced"; x["test_name"] = "Keyboard"; }, tester: "Tanvir"),
            Event(serial, "Camera", "NOT_TESTED", "2026-12-20T01:11:00Z"),
            Event(serial, "Battery", "WARNING", "2026-12-20T01:12:00Z", x => x["comment"] = "Wear 31%"),
            Event(serial, "Speaker", "SKIPPED", "2026-12-20T01:13:00Z"),
            Event(serial, "Wifi", "COULD_NOT_CHECK", "2026-12-20T01:14:00Z"),
            Event(serial, "Display", "FAIL", "2026-12-20T01:15:00Z", x => { x["tester_source"] = "SESSION_OPERATOR"; x["tester"] = new Dictionary<string, object> { ["employee_ref"] = null, ["employee_id"] = "E-7", ["name"] = "Operator Seven", ["department"] = "Hardware" }; x["details"] = null; }),
            Event(serial, "LC_TEST_SELECTION", "PASS", "2026-12-20T01:00:00Z", x => x["details"] = "selection_mode=REQUIRED\nselected=Keyboard\nselected=Camera\nselected=Microphone"),
        };
        Assert.Equal((9L, 0L, 0), Shape(Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(events))).Body)));
        var id = await LaptopId(serial);

        await using (var conn = await _f.Db.OpenAsync())
        {
            var t = await TraceStore.LaptopAsync(conn, id);
            var sum = TraceStore.Summarize(t);
            Assert.Equal((1, 6, 8), (sum.Sessions, sum.Tests, sum.Attempts));                           // the selection row is not a test
            Assert.Equal(1, sum.Latest["PASS"]);                                                        // only the keyboard, after its repair
            Assert.Equal(1, sum.Latest["FAIL"]);
            Assert.Equal(1, sum.Latest["NOT_TESTED"]);
            Assert.Equal(1, sum.Latest["WARNING"]); Assert.Equal(1, sum.Latest["SKIPPED"]); Assert.Equal(1, sum.Latest["COULD_NOT_CHECK"]);
            Assert.Equal(6, sum.Latest.Values.Sum());
            Assert.Equal(2, sum.ByAttempt["PASS"]); Assert.Equal(2, sum.ByAttempt["FAIL"]);
            var keyboard = t.Attempts.Where(a => (string)a["plain_test"] == "Keyboard").ToList();
            Assert.Equal(new[] { (1L, "PASS", "Riyad"), (2L, "FAIL", "Salma"), (3L, "PASS", "Tanvir") }, keyboard.Select(a => ((long)a["attempt_no"], (string)a["status"], (string)a["tester_name"])));
            Assert.All(keyboard, a => Assert.Equal(3L, a["attempts_of_test"]));
            Assert.Equal(300L, keyboard[2]["duration_s"]);                                              // a real start was recorded
            Assert.Null(keyboard[0]["duration_s"]);                                                     // no start: no duration is made up
            Assert.Equal("SESSION_OPERATOR", t.Attempts.Single(a => (string)a["test_id"] == "Display")["attribution_level"]);

            // Tests selected for the inspection without a record: Microphone. Camera has a record (Not tested).
            var gaps = await TraceStore.GapsAsync(conn, t);
            var gap = Assert.Single(gaps);
            Assert.Equal(new[] { "Microphone" }, gap.Missing);
        }

        var (b, _) = await SignedIn(AppWith(new StandInItms()));
        string page = await b.GetStringAsync("/dashboard/trace/" + id);
        string overview = Text(Section(page, "overview"));
        Assert.Matches(@"1\s*Pass\s+1\s*Fail\s+1\s*Not tested\s+0\s*N/A\s+0\s*Pending", overview);
        Assert.Contains("Could not check", overview); Assert.Contains("Skipped", overview); Assert.Contains("Warning", overview);
        Assert.Contains("Not tested is not a pass", overview);
        Assert.Contains("Not Recorded", overview);                                                      // the system UUID was never recorded for this laptop
        string tests = Section(page, "tests");
        Assert.Contains("3 <span class=\"muted\">of 3</span>", tests); Assert.Contains("Session operator", tests); Assert.Contains("Per test", tests);
        Assert.Contains("5 min 00 s", tests); Assert.Contains("Not Recorded", tests);
        string missing = Text(Section(page, "missing"));
        Assert.Matches(@"No record received for:\s+Microphone\s*\.", missing);
        Assert.DoesNotContain("failed to", missing.ToLowerInvariant()); Assert.DoesNotContain("forgot", missing.ToLowerInvariant());

        // Filters: by result, by tester, by category and by day. The attempt numbers do not change with a filter.
        string fails = Section(await b.GetStringAsync("/dashboard/trace/" + id + "?result=FAIL"), "tests");
        Assert.Equal(2, Regex.Matches(fails, "<tr><td").Count); Assert.Contains("2 <span class=\"muted\">of 3</span>", fails);
        Assert.Equal(1, Regex.Matches(Section(await b.GetStringAsync("/dashboard/trace/" + id + "?tester=salma"), "tests"), "<tr><td").Count);
        Assert.Equal(1, Regex.Matches(Section(await b.GetStringAsync("/dashboard/trace/" + id + "?cat=SELECTION"), "tests"), "<tr><td").Count);
        Assert.Contains("Nothing matches these filters.", Section(await b.GetStringAsync("/dashboard/trace/" + id + "?from=2027-01-01"), "tests"));
        // The timeline holds the tests with their source, and can be narrowed.
        string timeline = Section(page, "timeline");
        Assert.Contains("Laptop Tool", timeline); Assert.Contains("Repair recorded: Keyboard", Text(timeline));
        Assert.DoesNotContain("Test: Battery", Text(Section(await b.GetStringAsync("/dashboard/trace/" + id + "?tgrp=qc"), "timeline")));
        // The export has every attempt, and says so in the audit log.
        var csv = await b.GetAsync("/dashboard/trace/" + id + "/attempts.csv");
        string text = await csv.Content.ReadAsStringAsync();
        foreach (var e in events) Assert.Single(Regex.Matches(text, Regex.Escape((string)e["event_id"])));   // every record once (the selection row's details span lines, so lines are not counted)
        Assert.Contains("Not Recorded", text); Assert.Contains("COULD_NOT_CHECK", text);
    }

    [Fact]
    public async Task ManyAttempts_AreShownInPages()
    {
        var usb = await _f.NewUsb();
        string serial = "PAGES" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var t0 = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var events = Enumerable.Range(0, 230).Select(i => Event(serial, "Test" + (i % 23), i % 2 == 0 ? "PASS" : "FAIL", RecordTime.Utc(t0.AddMinutes(i)))).ToArray();
        Assert.Equal(200L, Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(events.Take(200).ToArray()))).Body).Accepted);
        Assert.Equal(30L, Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(events.Skip(200).ToArray()))).Body).Accepted);
        var id = await LaptopId(serial);
        var (b, _) = await SignedIn(AppWith(new StandInItms()));
        string first = Section(await b.GetStringAsync("/dashboard/trace/" + id), "tests");
        Assert.Equal(100, Regex.Matches(first, "<tr><td").Count); Assert.Contains("Page 1 of 3 (230 in all)", first);
        string last = Section(await b.GetStringAsync("/dashboard/trace/" + id + "?ap=3"), "tests");
        Assert.Equal(30, Regex.Matches(last, "<tr><td").Count);
        Assert.Equal(30, Regex.Matches(Section(await b.GetStringAsync("/dashboard/trace/" + id + "?ap=999999999"), "tests"), "<tr><td").Count);   // past the end: the last page, not an error
        string timeline = Section(await b.GetStringAsync("/dashboard/trace/" + id + "?tp=2"), "timeline");
        Assert.Equal(100, Regex.Matches(timeline, "<tr><td").Count); Assert.Contains("Page 2 of 3", timeline);
        // Search results are limited too.
        await using var conn = await _f.Db.OpenAsync();
        Assert.True((await TraceStore.SearchAsync(conn, "ThinkPad")).Count <= 50);
    }

    // ================================================================== backfill

    [Fact]
    public async Task TheBackfill_CopiesSealedInspections_Once_AndTheToolsOwnRecordsReplaceTheCopies()
    {
        var usb = await _f.NewUsb();
        string serial = "BACK" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var done = new DateTime(2025, 5, 5, 3, 0, 0, DateTimeKind.Utc);
        var doc = PlatformTestKit.Document(serial: serial, usb: usb.Id, completed: done, op: "Sealer", failTest: "Keyboard");
        // One test names its tester; one has no time of its own; the others carry only the inspection's operator.
        var others = doc.Tests.Where(t => t.TestId != "Keyboard").ToList();
        others[0].Details = InspectionSessions.WithEmployee("", "Riyad", "BBE-RIYAD", "Hardware");
        others[1].CompletedAt = null;
        string named = others[0].TestId, untimed = others[1].TestId;
        int tests = doc.Tests.Count;
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(doc))).Status);
        // A second inspection of the same laptop carries the same results forward (same test, time and status) and adds one new result.
        var later = PlatformTestKit.Document(serial: serial, usb: usb.Id, completed: done, op: "Sealer", failTest: "Keyboard");
        foreach (var t in later.Tests) { t.Details = doc.Tests.First(x => x.TestId == t.TestId).Details; }
        later.Tests.First(t => t.TestId == untimed).CompletedAt = null;
        later.CompletedAt = RecordTime.Utc(done.AddHours(2)); later.StartedAt = RecordTime.Utc(done.AddHours(1));
        var retest = later.Tests.First(t => t.TestId == "Keyboard"); retest.Status = TestStatus.Pass; retest.CompletedAt = RecordTime.Utc(done.AddHours(2));
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(later))).Status);
        var id = await LaptopId(serial);

        async Task<Dictionary<string, object>> Run()
        {
            await using var c = await _f.Db.OpenAsync();
            Dictionary<string, object> run;
            do run = await TraceBackfill.StepAsync(c, Boss, TimeSpan.FromSeconds(30)); while ((string)run["state"] == "PAUSED");
            Assert.Equal("FINISHED", run["state"]);
            return run;
        }
        Task<long> Stored() => _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l", ("l", id));
        Task<long> All() => _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE origin = 'BACKFILL_SEALED'");

        var first = await Run();
        // tests of the first inspection, plus the keyboard retest and the untimed test of the second (untimed results cannot be matched across inspections)
        Assert.Equal(tests + 2, await Stored());
        Assert.True((long)first["imported"] >= tests + 2); Assert.True((long)first["duplicates"] >= tests - 2);
        long total = await All();
        var second = await Run();
        Assert.Equal(tests + 2, await Stored()); Assert.Equal(total, await All());                    // run twice: the same rows
        Assert.Equal(0L, second["imported"]);
        Assert.Equal((long)first["imported"] + (long)first["already_present"], (long)second["already_present"]);
        Assert.Equal(first["duplicates"], second["duplicates"]);
        Assert.Equal(first["missing_details"], second["missing_details"]); Assert.Equal(first["missing_tester"], second["missing_tester"]);

        var per = await _f.RowAsync("SELECT attribution_level, tester_name, tester_employee_ref, origin FROM test_attempts WHERE laptop_id = @l AND test_id = @t", ("l", id), ("t", named));
        Assert.Equal(("PER_TEST", "Riyad", "BBE-RIYAD", "BACKFILL_SEALED"), ((string)per["attribution_level"], (string)per["tester_name"], (string)per["tester_employee_ref"], (string)per["origin"]));
        Assert.Equal(tests + 1L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l AND attribution_level = 'INSPECTION_LEVEL' AND tester_name = 'Sealer' AND tester_source = 'INSPECTION_OPERATOR'", ("l", id)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l AND test_id = @t AND time_source = 'INSPECTION'", ("l", id), ("t", untimed)));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_backfill_items WHERE run_id = @r AND kind = 'MISSING_DETAILS' AND serial_number = @s", ("r", first["run_id"]), ("s", serial)) >= 2);

        // The page: two attempts of the keyboard (fail, then pass), told apart; the rest once.
        await using (var conn = await _f.Db.OpenAsync())
        {
            var t = await TraceStore.LaptopAsync(conn, id);
            Assert.Equal(new[] { (1L, "FAIL"), (2L, "PASS") }, t.Attempts.Where(a => (string)a["test_id"] == "Keyboard").Select(a => ((long)a["attempt_no"], (string)a["status"])));
        }

        // Later the laptop's USB synchronises and sends the same keyboard attempts from its journal, with the real testers.
        var fail = Event(serial, "Keyboard", "FAIL", RecordTime.Utc(done), x => x["origin"] = "BACKFILL_JOURNAL", tester: "Salma");
        var pass = Event(serial, "Keyboard", "PASS", RecordTime.Utc(done.AddHours(2)), x => x["origin"] = "BACKFILL_JOURNAL", tester: "Tanvir");
        var earlier = Event(serial, "Keyboard", "FAIL", RecordTime.Utc(done.AddMinutes(-30)), x => x["origin"] = "BACKFILL_JOURNAL", tester: "Salma");   // an attempt no sealed inspection kept
        Assert.Equal(3L, Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(fail, pass, earlier))).Body).Accepted);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM test_attempts WHERE laptop_id = @l AND test_id = 'Keyboard' AND origin = 'BACKFILL_SEALED' AND superseded_by_attempt IS NOT NULL", ("l", id)));
        Assert.Equal(tests + 5, await Stored());                                                       // nothing was deleted
        await using (var conn = await _f.Db.OpenAsync())
        {
            var t = await TraceStore.LaptopAsync(conn, id);
            var keyboard = t.Attempts.Where(a => (string)a["test_id"] == "Keyboard").ToList();
            Assert.Equal(new[] { (1L, "FAIL", "Salma"), (2L, "FAIL", "Salma"), (3L, "PASS", "Tanvir") }, keyboard.Select(a => ((long)a["attempt_no"], (string)a["status"], (string)a["tester_name"])));   // not counted twice
            Assert.Equal(2L, t.Superseded);
        }
        // And the other way round: a backfill after the tool's records links its copies at once instead of counting them again.
        var third = await Run();
        Assert.Equal(0L, third["imported"]);

        // The report page and its CSV; only a Super Admin can start a run.
        var app = AppWith(new StandInItms());
        var (boss, csrf) = await SignedIn(app);
        string page = await boss.GetStringAsync("/dashboard/trace/backfill");
        Assert.Contains("Run the backfill again", page); Assert.Contains("Duplicates (same result carried forward)", page); Assert.Contains("Needing manual review", page);
        string csv = await boss.GetStringAsync("/dashboard/trace/backfill/" + first["run_id"] + ".csv");
        Assert.Contains("TOTAL", csv); Assert.Contains("MISSING_DETAILS", csv);
        var (plain, plainCsrf) = await SignedIn(app, "trace-bf-" + Guid.NewGuid().ToString("N").Substring(0, 6), "Admin");
        long runs = await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_backfill_runs");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/backfill")).StatusCode);
        Assert.Equal(runs, await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_backfill_runs"));
        Assert.DoesNotContain("Run the backfill", await plain.GetStringAsync("/dashboard/trace/backfill"));
        Assert.Contains("The backfill finished", Told(await Post(boss, csrf, "/dashboard/trace/backfill")));
    }

    // ================================================================== ITMS: fetch, mapping, conflicts

    [Fact]
    public async Task ItmsHistory_IsFetchedThroughTheLaptopsOwnConnection_StoredAsReceived_AndShownBesideTheHubsRecords()
    {
        var itms = new StandInItms();
        var (code, host) = await Connection(itms, "Trace STG");
        var (otherCode, otherHost) = await Connection(itms, "Trace Other", "production");
        string serial = "ITMS" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var (id, request, _) = await SubmittedLaptop(serial, code);
        var app = AppWith(itms);
        var (b, csrf) = await SignedIn(app);

        // Before anything is fetched the page says so and names the connection of the laptop's own submission, not the other one.
        string before = Section(await b.GetStringAsync("/dashboard/trace/" + id), "itms");
        Assert.Contains("Never fetched.", before); Assert.Contains("Refresh from ITMS", before);
        Assert.DoesNotContain("value=\"" + otherCode + "\"", Regex.Match(before, "<div class=\"lifesite\">.*?</div>", RegexOptions.Singleline).Value);

        // The other connection is refused without ITMS being asked: the laptop has no submission there.
        Assert.Contains("has no submission to that ITMS website", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", otherCode))));
        Assert.Equal(0, itms.Asked(otherHost, ItmsTraceabilityApi.Path));

        // ITMS answers with the laptop registered from this laptop's request, holding another serial number.
        string device = Guid.NewGuid().ToString();
        itms.History[host] = asked =>
        {
            Assert.Contains(request.ToString(), asked.GetProperty("request_ids").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(serial, asked.GetProperty("hw_serial").GetString());
            return FullAnswer(device, "STK77", "OTHER-SERIAL-1", request.ToString(), model: "Latitude 7420");
        };
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        var sent = itms.Seen.Last(x => x.Host == host);
        Assert.Equal(Key, sent.Key);

        var snap = await _f.RowAsync("SELECT snapshot_id, stock_id, hw_serial, itms_stage, lifecycle_stage, final_qc_approved, environment, device_id::text AS device_id FROM itms_history_snapshots WHERE laptop_id = @l AND is_latest", ("l", id));
        Assert.Equal(("STK77", "OTHER-SERIAL-1", "Final QC", "final_qc", true, "test", device), ((string)snap["stock_id"], (string)snap["hw_serial"], (string)snap["itms_stage"], (string)snap["lifecycle_stage"], (bool)snap["final_qc_approved"], (string)snap["environment"], (string)snap["device_id"]));
        long sid = Convert.ToInt64(snap["snapshot_id"]);
        Assert.Equal("REQUEST_ID", await _f.ScalarAsync<string>("SELECT matched_by FROM itms_laptop_links WHERE laptop_id = @l AND integration_code = @c", ("l", id), ("c", code)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_snapshot_reviews WHERE snapshot_id = @s AND decision = 'create_new' AND decided_by_name = 'Reviewer One' AND registered_from", ("s", sid)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_snapshot_rounds WHERE snapshot_id = @s", ("s", sid)));
        var answers = await _f.RowsAsync("SELECT item_key, answer FROM itms_snapshot_round_items WHERE snapshot_id = @s AND round_ordinal = 0 ORDER BY ordinal", ("s", sid));
        Assert.Equal(new[] { "pass", "fail", "na", "not_tested", null }, answers.Select(a => a["answer"] as string));   // each answer as ITMS gave it; "no answer" stays no answer
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_snapshot_events WHERE snapshot_id = @s AND event = 'final_qc_approved'", ("s", sid)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_snapshot_stage_changes WHERE snapshot_id = @s AND to_stage = 'Final QC'", ("s", sid)));
        // The Hub's own values were not touched by the answer.
        Assert.Equal(serial, await _f.ScalarAsync<string>("SELECT serial_number FROM laptops WHERE laptop_id = @l", ("l", id)));

        string page = await b.GetStringAsync("/dashboard/trace/" + id);
        string panel = Section(page, "itms"), qc = Section(page, "qc");
        // The two serial numbers side by side, each with its source; the model as a difference, not a conflict.
        Assert.Contains("Values that differ between the Hub and ITMS", panel);
        Assert.Matches("(?s)Serial number.*?Conflict.*?" + serial + ".*?read from the hardware by the Laptop Tool.*?OTHER-SERIAL-1.*?Source: ITMS", panel);
        Assert.Matches("(?s)Model.*?Different.*?Latitude 7420", panel);
        Assert.Contains("STK77", panel); Assert.Contains("matched by an inspection sent from this laptop", panel);
        // Accountability: the review, both rounds with every person apart, the item counts as answered, and the same-person note without a verdict.
        string qcText = Text(qc);
        Assert.Contains("Reviewer One", qcText); Assert.Contains("Final Tester", qcText); Assert.Contains("Final Approver", qcText);
        Assert.Contains("1 pass, 1 fail, 1 not tested, 1 N/A, 1 without an answer", qcText);
        Assert.Contains("The same ITMS user tested and approved this round. ITMS decides whether that is allowed", qcText);
        Assert.Single(Regex.Matches(qcText, "The same ITMS user tested and approved"));                 // round 1 had two different people
        Assert.Contains("No answer recorded", qc);
        Assert.Contains("ITMS stage: Final Testing -> Final QC", Text(Section(page, "timeline")));
        Assert.DoesNotContain(Key, page);

        // The same answer again: nothing new is stored, the time of the last fetch moves, and the question is logged with the answer's hash.
        var same = await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code));
        Assert.Contains("Nothing changed since the last time", Told(same));
        // The answer is shown on the page it leads back to: the message stands before the "#itms" jump, so it reaches the page.
        string backTo = same.Headers.Location!.OriginalString;
        Assert.True(backTo.IndexOf('?') > 0 && backTo.IndexOf('?') < backTo.IndexOf("#itms", StringComparison.Ordinal), backTo);
        Assert.Matches("class=\"good notice\"[^>]*>.*?Nothing changed since the last time", await b.GetStringAsync(backTo));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_history_snapshots WHERE laptop_id = @l", ("l", id)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_sync_log WHERE laptop_id = @l AND kind = 'ITMS_FETCH' AND ok AND sha256 <> ''", ("l", id)));
        // A changed answer is a new snapshot; the earlier one is kept.
        itms.History[host] = _ => FullAnswer(device, "STK77", "OTHER-SERIAL-1", request.ToString(), model: "Latitude 7420").Replace("\"Final QC\"", "\"Ready\"");
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        Assert.Equal((2L, 1L), (await _f.ScalarAsync<long>("SELECT count(*) FROM itms_history_snapshots WHERE laptop_id = @l", ("l", id)), await _f.ScalarAsync<long>("SELECT count(*) FROM itms_history_snapshots WHERE laptop_id = @l AND is_latest", ("l", id))));

        // Recording a resolution writes a correction event and changes neither value. Only a Super Admin can.
        var (plain, plainCsrf) = await SignedIn(app, "trace-res-" + Guid.NewGuid().ToString("N").Substring(0, 6), "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/" + id + "/resolve", ("connection", code), ("field", "hw_serial"), ("resolution", "HUB_CORRECT"), ("note", "checked the label"))).StatusCode);
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/resolve", ("connection", code), ("field", "hw_serial"), ("resolution", "HUB_CORRECT"), ("note", ""))));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/resolve", ("connection", code), ("field", "hw_serial"), ("resolution", "HUB_CORRECT"), ("note", "The label under the laptop shows the Hub's serial number"))));
        var fix = await _f.RowAsync("SELECT hub_value, itms_value, resolution, recorded_by FROM correction_events WHERE laptop_id = @l AND kind = 'CONFLICT_RESOLUTION'", ("l", id));
        Assert.Equal((serial, "OTHER-SERIAL-1", "HUB_CORRECT", "touhidul"), ((string)fix["hub_value"], (string)fix["itms_value"], (string)fix["resolution"], (string)fix["recorded_by"]));
        Assert.Equal(serial, await _f.ScalarAsync<string>("SELECT serial_number FROM laptops WHERE laptop_id = @l", ("l", id)));
        Assert.Equal("OTHER-SERIAL-1", await _f.ScalarAsync<string>("SELECT hw_serial FROM itms_history_snapshots WHERE laptop_id = @l AND is_latest", ("l", id)));
        string resolved = Section(await b.GetStringAsync("/dashboard/trace/" + id), "itms");
        Assert.Contains("The Hub&#39;s value is correct", resolved); Assert.Contains("Conflict", resolved);   // still shown: the values still differ
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync("UPDATE correction_events SET note = 'x' WHERE laptop_id = @l", ("l", id)));

        // A plain administrator sees the history but cannot ask ITMS.
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))).StatusCode);
        string plainPage = await plain.GetStringAsync("/dashboard/trace/" + id);
        Assert.Contains("STK77", plainPage); Assert.DoesNotContain("Refresh from ITMS</button>", plainPage); Assert.DoesNotContain("Record resolution", plainPage);

        // Failures are shown and logged, and the last answer stays on the page.
        itms.Mode[host] = "old";
        Assert.Contains("This ITMS does not provide this yet.", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        itms.Mode[host] = "down";
        Assert.Contains("ITMS could not be reached.", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        string failed = Section(await b.GetStringAsync("/dashboard/trace/" + id), "itms");
        Assert.Contains("failed: ITMS could not be reached.", Text(failed)); Assert.Contains("What is shown below is the last answer that was received.", failed); Assert.Contains("STK77", failed);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_sync_log WHERE laptop_id = @l AND kind = 'ITMS_FETCH' AND NOT ok AND error_category IN ('NOT_SUPPORTED', 'UNREACHABLE')", ("l", id)));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_sync_log WHERE detail LIKE '%' || @k || '%' OR detail LIKE '%' || @h || '%'", ("k", Key), ("h", host)));   // never a key or an address
    }

    [Fact]
    public async Task ARecordedHostStgAnswer_IsMappedAsItCame_WhenALaptopIsLinkedByHand()
    {
        // The answer recorded from the Host STG ITMS: a laptop without a hardware serial number and without requests,
        // so the Hub cannot recognise it on its own. A Super Admin links it by its Stock ID.
        string recorded = ServerFixture("itms-traceability-recorded.json");
        var itms = new StandInItms();
        var (code, host) = await Connection(itms, "Trace Recorded", "staging");
        string serial = "REC" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var (id, _, _) = await SubmittedLaptop(serial, null);
        var app = AppWith(itms);
        var (b, csrf) = await SignedIn(app);

        string before = Section(await b.GetStringAsync("/dashboard/trace/" + id), "itms");
        Assert.Contains("No submission to ITMS is recorded for this laptop", before); Assert.Contains("Link this laptop to an ITMS laptop by hand", before);

        itms.History[host] = asked => asked.TryGetProperty("stock_id", out var stock) && stock.GetString() == "ZZT42" ? recorded : JsonSerializer.Serialize(new { success = true, laptops = Array.Empty<object>() });
        Assert.Contains("ITMS has no laptop with Stock ID NOPE1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/link", ("connection", code), ("stock_id", "NOPE1"))));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_laptop_links WHERE laptop_id = @l", ("l", id)));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/link", ("connection", code), ("stock_id", "ZZT42"))));
        Assert.Equal("{\"stock_id\":\"ZZT42\"}", itms.Seen.Last(x => x.Host == host).Body);              // asked by the Stock ID only: no serial number, no model

        using var doc = JsonDocument.Parse(recorded);
        var l = doc.RootElement.GetProperty("laptops")[0];
        var snap = await _f.RowAsync("SELECT device_id::text AS device_id, stock_id, hw_serial IS NULL AS no_serial, device_name, model_number, brand, model, itms_stage, lifecycle_stage, channel, removed, final_qc_approved, shipment_status, final_qc_required, environment, snapshot_id FROM itms_history_snapshots WHERE laptop_id = @l AND is_latest", ("l", id));
        Assert.Equal(l.GetProperty("device_id").GetString(), snap["device_id"]);
        Assert.Equal(l.GetProperty("stock_id").GetString(), snap["stock_id"]);
        Assert.True((bool)snap["no_serial"]);
        Assert.Equal(l.GetProperty("device_name").GetString(), snap["device_name"]); Assert.Equal(l.GetProperty("model_number").GetString(), snap["model_number"]);
        Assert.Equal(l.GetProperty("brand").GetString(), snap["brand"]); Assert.Equal(l.GetProperty("model").GetString(), snap["model"]);
        Assert.Equal(l.GetProperty("itms_stage").GetString(), snap["itms_stage"]); Assert.Equal(l.GetProperty("lifecycle_stage").GetString(), snap["lifecycle_stage"]);
        Assert.Equal(l.GetProperty("channel").GetString(), snap["channel"]); Assert.Equal(l.GetProperty("shipment_status").GetString(), snap["shipment_status"]);
        Assert.Equal(l.GetProperty("final_qc_approved").GetBoolean(), snap["final_qc_approved"]); Assert.Equal(doc.RootElement.GetProperty("final_qc_required").GetBoolean(), snap["final_qc_required"]);
        Assert.Equal("staging", snap["environment"]);
        var changes = await _f.RowsAsync("SELECT from_stage, to_stage, changed_by_name, changed_by_id FROM itms_snapshot_stage_changes WHERE snapshot_id = @s ORDER BY ordinal", ("s", Convert.ToInt64(snap["snapshot_id"])));
        var expected = l.GetProperty("stage_changes").EnumerateArray().ToList();
        Assert.Equal(expected.Count, changes.Count); Assert.True(changes.Count >= 1);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].GetProperty("from").GetString(), changes[i]["from_stage"]); Assert.Equal(expected[i].GetProperty("to").GetString(), changes[i]["to_stage"]);
            Assert.Equal(expected[i].GetProperty("changed_by").GetProperty("name").GetString(), changes[i]["changed_by_name"]);
        }
        var link = await _f.RowAsync("SELECT matched_by, linked_by FROM itms_laptop_links WHERE laptop_id = @l", ("l", id));
        Assert.Equal(("MANUAL", "touhidul"), ((string)link["matched_by"], (string)link["linked_by"]));

        string page = await b.GetStringAsync("/dashboard/trace/" + id);
        string panel = Section(page, "itms");
        Assert.Contains("linked by an administrator", panel); Assert.Contains("matched by an administrator", panel); Assert.Contains("ZZT42", panel);
        Assert.Contains(l.GetProperty("itms_stage").GetString(), panel);
        Assert.DoesNotContain(">Conflict<", panel);                                                     // ITMS has no serial number: nothing to compare, nothing invented
        Assert.Contains("ITMS holds no Final Testing round for this laptop.", Section(page, "qc"));
        // From now on the laptop is asked by its ITMS laptop ID, and found by its Stock ID in the search.
        itms.History[host] = asked => { Assert.Equal(l.GetProperty("device_id").GetString(), asked.GetProperty("device_id").GetString()); return recorded; };
        Assert.Contains("Nothing changed since the last time", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        Assert.Equal("/dashboard/trace/" + id, (await b.GetAsync("/dashboard/trace?q=zzt42")).Headers.Location?.OriginalString);
        // Linking by hand is Super Admin only.
        var (plain, plainCsrf) = await SignedIn(app, "trace-link-" + Guid.NewGuid().ToString("N").Substring(0, 6), "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/" + id + "/itms/link", ("connection", code), ("stock_id", "ZZT42"))).StatusCode);
    }

    // ================================================================== sending a reference to ITMS

    [Fact]
    public async Task AReference_GoesToItmsOnlyOnConfirmation_Once_AndNeverToAnotherEnvironment()
    {
        var itms = new StandInItms();
        var (code, host) = await Connection(itms, "Trace Ref");
        string serial = "REF" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var (id, request, _) = await SubmittedLaptop(serial, code);
        string device = Guid.NewGuid().ToString();
        itms.History[host] = _ => FullAnswer(device, "STK88", serial, request.ToString());
        var app = AppWith(itms);
        var (b, csrf) = await SignedIn(app);
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        int Sent() => itms.Asked(host, ItmsTraceabilityApi.ReferencesPath);

        // The confirmation page shows exactly what goes and where; opening it sends nothing.
        string dest = Uri.EscapeDataString(code + "|" + device);
        string confirm = await b.GetStringAsync("/dashboard/trace/" + id + "/send?dest=" + dest + "&kind=issue&title=" + Uri.EscapeDataString("Speaker issue found") + "&note=" + Uri.EscapeDataString("See the Hub"));
        Assert.Contains("Send this reference to ITMS?", confirm); Assert.Contains("STK88", confirm); Assert.Contains(device, confirm); Assert.Contains("Speaker issue found", confirm); Assert.Contains("See the Hub", confirm);
        Assert.Contains("laptop:" + id, confirm); Assert.Contains("nowhere else", confirm); Assert.Contains("class=\"env env-test\">TEST<", confirm);
        Assert.Equal(0, Sent());
        (string, string)[] form = { ("connection", code), ("environment", "test"), ("device_id", device), ("kind", "issue"), ("title", "Speaker issue found"), ("note", "See the Hub"), ("confirm", "yes") };

        // Without the confirmation, with a kind that is not defined, or as a plain administrator: nothing is sent.
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Where(x => x.Item1 != "confirm").ToArray())));
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Select(x => x.Item1 == "kind" ? ("kind", "sale") : x).ToArray())));
        var (plain, plainCsrf) = await SignedIn(app, "trace-ref-" + Guid.NewGuid().ToString("N").Substring(0, 6), "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/trace/" + id + "/send", form)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync("/dashboard/trace/" + id + "/send?dest=" + dest + "&kind=issue&title=abc")).StatusCode);
        // The environment that was confirmed is not the connection's environment: refused, audited, nothing sent.
        var wrong = await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Select(x => x.Item1 == "environment" ? ("environment", "production") : x).ToArray());
        Assert.Contains("Nothing was sent", Told(wrong)); Assert.Contains("ok=0", Told(wrong));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ITMS_REFERENCE_REFUSED' AND target = @t", ("t", "laptop:" + id)));
        // An ITMS laptop this laptop is not linked to: refused.
        Assert.Contains("is not linked to that ITMS laptop", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Select(x => x.Item1 == "device_id" ? ("device_id", Guid.NewGuid().ToString()) : x).ToArray())));
        Assert.Equal(0, Sent());
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_references_sent WHERE laptop_id = @l", ("l", id)));

        // ITMS is down: recorded as not received. Sending again uses the same reference id.
        itms.Mode[host] = "down";
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form)));
        string referenceId = await _f.ScalarAsync<string>("SELECT reference_id::text FROM hub_references_sent WHERE laptop_id = @l AND state = 'FAILED'", ("l", id));
        itms.Mode.Remove(host);
        var received = await Post(b, csrf, "/dashboard/trace/" + id + "/send", form);
        Assert.Contains("ITMS received the reference.", Told(received));
        Assert.Contains("ITMS received the reference.", await b.GetStringAsync(received.Headers.Location!.OriginalString));   // and the page it leads back to says so
        Assert.Equal(2, Sent());
        using (var sent = JsonDocument.Parse(itms.Seen.Last(x => x.Host == host && x.Path == ItmsTraceabilityApi.ReferencesPath).Body))
        {
            var r = sent.RootElement;
            Assert.Equal(referenceId, r.GetProperty("reference_id").GetString()); Assert.Equal(device, r.GetProperty("device_id").GetString()); Assert.Equal("STK88", r.GetProperty("stock_id").GetString());
            Assert.Equal("issue", r.GetProperty("kind").GetString()); Assert.Equal("Speaker issue found", r.GetProperty("title").GetString()); Assert.Equal("See the Hub", r.GetProperty("note").GetString());
            Assert.Equal("Touhidul", r.GetProperty("sent_by").GetString());
            Assert.Equal(new[] { "device_id", "hub_name", "hub_record", "kind", "note", "reference_id", "sent_at", "sent_by", "stock_id", "title" }, r.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));   // nothing else leaves the Hub
        }
        // Pressed again (a double click, a reload): not sent a second time.
        Assert.Contains("This reference was sent before. Nothing was sent again.", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form)));
        Assert.Equal(2, Sent());
        var row = await _f.RowAsync("SELECT count(*) AS n, max(state) AS state, max(attempts)::bigint AS attempts FROM hub_references_sent WHERE laptop_id = @l", ("l", id));
        Assert.Equal((1L, "SENT", 2L), ((long)row["n"], (string)row["state"], (long)row["attempts"]));
        Assert.Single(itms.References);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ITMS_REFERENCE_SENT' AND target = @t AND actor_user_id = 'touhidul'", ("t", "laptop:" + id)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'ITMS_REFERENCE_FAILED' AND target = @t", ("t", "laptop:" + id)));

        // What ITMS refuses is said in words and stored nowhere as sent.
        itms.ReferenceError = "SERIAL_MISMATCH";
        var refused = await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Select(x => x.Item1 == "title" ? ("title", "Another reference") : x).ToArray());
        Assert.Contains("the Stock ID does not belong to that ITMS laptop", Told(refused));
        itms.ReferenceError = null;
        // The connection is switched to another environment after the page was opened: the old confirmation no longer sends.
        await _f.ExecAsync("UPDATE integrations SET environment = 'production' WHERE code = @c", ("c", code));
        Assert.Contains("now points to another environment", Told(await Post(b, csrf, "/dashboard/trace/" + id + "/send", form.Select(x => x.Item1 == "title" ? ("title", "A third reference") : x).ToArray())));
        Assert.Equal(3, Sent());
        string page = await b.GetStringAsync("/dashboard/trace/" + id);
        Assert.Contains("Received by ITMS", Section(page, "send")); Assert.Contains("Reference sent to ITMS", Text(Section(page, "timeline")));
        Assert.DoesNotContain(Key, page); Assert.DoesNotContain(Key, confirm);
    }

    // ================================================================== scheduled refresh

    [Fact]
    public async Task TheScheduledRefresh_IsOffUntilSwitchedOn_IsBounded_BacksOff_AndOnlyReads()
    {
        await _f.ExecAsync("UPDATE integrations SET trace_refresh_enabled = false WHERE kind = 'ITMS'");
        var itms = new StandInItms();
        var (code, host) = await Connection(itms, "Trace Sched");
        string tag = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        var laptops = new List<Guid>();
        for (int i = 0; i < ItmsTraceability.MaxPerRun + 3; i++) laptops.Add((await SubmittedLaptop("SCH" + tag + i.ToString("00"), code)).Laptop);
        await _f.ExecAsync("UPDATE laptops SET last_seen_at = now() WHERE laptop_id = ANY(@ids)", ("ids", laptops.ToArray()));
        var http = new HttpClient(itms);

        await using var conn = await _f.Db.OpenAsync();
        Assert.False(await _f.ScalarAsync<bool>("SELECT trace_refresh_enabled FROM integrations WHERE code = @c", ("c", code)));      // off by default
        Assert.Equal(0, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));
        Assert.Equal(0, itms.Asked(host, ItmsTraceabilityApi.Path));

        // Only a Super Admin switches it on, on the connection's page; the interval has limits.
        var app = AppWith(itms);
        var (b, csrf) = await SignedIn(app);
        var (plain, plainCsrf) = await SignedIn(app, "trace-sch-" + tag.ToLowerInvariant(), "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(plain, plainCsrf, "/dashboard/connect/" + code + "/history-refresh", ("enabled", "true"), ("minutes", "60"))).StatusCode);
        Assert.Contains("ok=0", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/history-refresh", ("enabled", "true"), ("minutes", "5"))));
        Assert.False(await _f.ScalarAsync<bool>("SELECT trace_refresh_enabled FROM integrations WHERE code = @c", ("c", code)));
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/history-refresh", ("enabled", "true"), ("minutes", "60"))));
        Assert.Contains("On, every 60 minutes", await b.GetStringAsync("/dashboard/connect/" + code));

        // One run asks about a bounded number of laptops, and nothing but the reading address.
        Assert.Equal(ItmsTraceability.MaxPerRun, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));
        Assert.Equal(ItmsTraceability.MaxPerRun, itms.Asked(host, ItmsTraceabilityApi.Path));
        Assert.Equal(0, itms.Asked(host, ItmsTraceabilityApi.ReferencesPath));
        Assert.Equal((long)ItmsTraceability.MaxPerRun, await _f.ScalarAsync<long>("SELECT count(*) FROM traceability_sync_log WHERE integration_code = @c AND trigger = 'SCHEDULED' AND ok", ("c", code)));
        // Not again before the interval has passed.
        Assert.Equal(0, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));

        // The interval passes and ITMS is down: one question, then the connection is left alone for a while.
        await _f.ExecAsync("UPDATE integrations SET trace_refresh_last_at = now() - interval '2 hours' WHERE code = @c", ("c", code));
        itms.Mode[host] = "down";
        Assert.Equal(1, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));
        var state = await _f.RowAsync("SELECT trace_refresh_failures::bigint AS failures, trace_refresh_not_before > now() + interval '90 minutes' AS waits FROM integrations WHERE code = @c", ("c", code));
        Assert.Equal((1L, true), ((long)state["failures"], (bool)state["waits"]));
        await _f.ExecAsync("UPDATE integrations SET trace_refresh_last_at = now() - interval '2 hours' WHERE code = @c", ("c", code));
        Assert.Equal(0, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));                     // still waiting
        // Switched off again: nothing is asked whatever the times say.
        Assert.Contains("ok=1", Told(await Post(b, csrf, "/dashboard/connect/" + code + "/history-refresh", ("enabled", "false"), ("minutes", "60"))));
        itms.Mode.Remove(host);
        int asked = itms.Asked(host, ItmsTraceabilityApi.Path);
        Assert.Equal(0, await ItmsTraceability.ScheduledAsync(conn, http, NullLogger.Instance, default));
        Assert.Equal(asked, itms.Asked(host, ItmsTraceabilityApi.Path));
    }

    // ================================================================== employee activity

    [Fact]
    public async Task EmployeeActivity_FindsAPersonByIdReferenceOrName_WithTheNamesAsRecorded()
    {
        var usb = await _f.NewUsb();
        string tag = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant(), serial = "EMP" + tag, reference = "BBE-EMP" + tag;
        Dictionary<string, object> By(string test, string status, string at, string name) => Event(serial, test, status, at, x =>
        {
            x["tester"] = new Dictionary<string, object> { ["employee_ref"] = reference, ["employee_id"] = null, ["name"] = name, ["department"] = "Hardware" };
            x["details"] = "performed_by=" + name + "|" + reference + "|Hardware";
        });
        var events = new[]
        {
            By("Keyboard", "PASS", "2026-11-02T03:00:00Z", "Nadia Rahman " + tag), By("Camera", "FAIL", "2026-11-02T03:05:00Z", "Nadia Rahman " + tag),
            By("Speaker", "NOT_TESTED", "2026-12-10T03:00:00Z", "Nadia R. Chowdhury " + tag),          // the same employee after a change of name
            Event(serial, "Display", "PASS", "2026-12-10T03:10:00Z", tester: "Someone" + tag),
        };
        Assert.Equal(4L, Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(events))).Body).Accepted);
        var (b, _) = await SignedIn(AppWith(new StandInItms()));

        // By reference: both names, kept as they were written.
        string byRef = await b.GetStringAsync("/dashboard/employee-activity?q=" + reference.ToLowerInvariant());
        string text = Text(byRef);
        Assert.Contains("Nadia Rahman " + tag, text); Assert.Contains("Nadia R. Chowdhury " + tag, text); Assert.Contains("Recorded under:", text);
        Assert.Matches(@"3\s*test records", text);
        Assert.Matches(@"1\s*Fail", text); Assert.Matches(@"1\s*Not tested", text); Assert.Matches(@"1\s*Pass", text);
        Assert.DoesNotContain("Someone" + tag, text);
        // By an earlier name: only the records written under that name (the Hub does not guess that two names are one person without a shared reference in the directory).
        Assert.Matches(@"2\s*test records", Text(await b.GetStringAsync("/dashboard/employee-activity?q=" + Uri.EscapeDataString("nadia rahman " + tag))));
        // Filters: result, test and dates.
        Assert.Matches(@"1\s*test records", Text(await b.GetStringAsync("/dashboard/employee-activity?q=" + reference + "&result=FAIL")));
        Assert.Matches(@"1\s*test records", Text(await b.GetStringAsync("/dashboard/employee-activity?q=" + reference + "&from=2026-12-01&to=2026-12-31")));
        Assert.Matches(@"1\s*test records", Text(await b.GetStringAsync("/dashboard/employee-activity?q=" + reference + "&test=keyboard")));
        // The overview lists people by name with plain totals and no words of ranking.
        string list = await b.GetStringAsync("/dashboard/employee-activity?from=2026-11-01&to=2026-12-31");
        Assert.Contains(reference, list); Assert.Contains("and 1 other recorded name", list); Assert.Contains("They are not a rating", list);
        foreach (string word in new[] { "best", "worst", "top performer", "ranking", "rank ", "leaderboard", "score" }) Assert.DoesNotContain(word, Text(list).ToLowerInvariant());
        // The export.
        string csv = await (await b.GetAsync("/dashboard/employee-activity.csv?q=" + reference)).Content.ReadAsStringAsync();
        Assert.Equal(4, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("Nadia R. Chowdhury " + tag, csv); Assert.Contains("NOT_TESTED", csv);
        Assert.Contains(reference, await (await b.GetAsync("/dashboard/employee-activity.csv?from=2026-11-01")).Content.ReadAsStringAsync());
    }

    // ================================================================== navigation, search, authorization, secrets

    [Fact]
    public async Task TheSidebarIsTheOwnersList_EveryEarlierPageIsStillReachable_AndTheSearchOpensTheHistory()
    {
        var usb = await _f.NewUsb();
        string serial = "NAV" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        Assert.Equal(1L, Answer((await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(Event(serial, "Keyboard", "PASS", "2026-12-20T01:00:00Z", x =>
        {
            var l = (Dictionary<string, object>)x["laptop"]; l["system_uuid"] = "6A3F2C10-AAAA-BBBB-CCCC-" + serial.PadRight(12, '0').Substring(0, 12);
        })))).Body).Accepted);
        var id = await LaptopId(serial);
        var (b, _) = await SignedIn(AppWith(new StandInItms()));
        string home = await b.GetStringAsync("/dashboard");
        string side = Regex.Match(home, "<nav class=\"main\"[^>]*>(.*?)</nav>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Equal(new[] { "Overview", "Laptop Traceability", "Laptop Lifecycle", "Employee Activity", "USB Management", "Submissions", "ITMS API Connections", "Downloads", "Activity History", "System Settings", "Help & Support" },
            Regex.Matches(side, "<span class=\"label\">(.*?)</span>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray());

        // Where each earlier page went: it opens, and its section in the sidebar is the one named here.
        foreach (var (path, section) in new[]
        {
            ("/dashboard/inspections", "/dashboard/trace"), ("/dashboard/work", "/dashboard/trace"), ("/dashboard/list?figure=unique_laptops", "/dashboard/trace"), ("/dashboard/hardware", "/dashboard/trace"),
            ("/dashboard/returns", "/dashboard/trace"), ("/dashboard/trace/held", "/dashboard/trace"), ("/dashboard/trace/backfill", "/dashboard/trace"), ("/dashboard/laptops/" + id, "/dashboard/trace"),
            ("/dashboard/qc-approvals", "/dashboard/lifecycle"), ("/dashboard/final-qc", "/dashboard/lifecycle"), ("/dashboard/changes", "/dashboard/lifecycle"),
            ("/dashboard/performance", "/dashboard/employee-activity"), ("/dashboard/employees", "/dashboard/employee-activity"), ("/dashboard/departments", "/dashboard/employee-activity"),
            ("/dashboard/reports", "/dashboard/employee-activity"), ("/dashboard/analytics", "/dashboard/employee-activity"), ("/dashboard/general-testing", "/dashboard/settings"),
        })
        {
            var r = await b.GetAsync(path);
            Assert.True(r.StatusCode == HttpStatusCode.OK, path + ": " + r.StatusCode);
            string html = await r.Content.ReadAsStringAsync();
            Assert.Matches("class=\"item on\"[^>]*href=\"" + Regex.Escape(section) + "\"", Regex.Match(html, "<nav class=\"main\"[^>]*>(.*?)</nav>", RegexOptions.Singleline).Groups[1].Value);
        }

        // The search box at the top: an exact serial number opens the laptop's history; anything else searches as before.
        Assert.Contains("action=\"/dashboard/find\"", home);
        Assert.Equal("/dashboard/trace/" + id, (await b.GetAsync("/dashboard/find?q=" + serial.ToLowerInvariant())).Headers.Location?.OriginalString);
        Assert.Equal("/dashboard/inspections?q=Riyad", (await b.GetAsync("/dashboard/find?q=Riyad")).Headers.Location?.OriginalString);
        Assert.Equal("/dashboard/inspections", (await b.GetAsync("/dashboard/find")).Headers.Location?.OriginalString);
        // Laptop Traceability search: exact identifiers open the history; a model only lists candidates.
        Assert.Equal("/dashboard/trace/" + id, (await b.GetAsync("/dashboard/trace?q=" + serial)).Headers.Location?.OriginalString);
        Assert.Equal("/dashboard/trace/" + id, (await b.GetAsync("/dashboard/trace?q=" + id)).Headers.Location?.OriginalString);
        var byModel = await b.GetAsync("/dashboard/trace?q=ThinkPad");
        Assert.Equal(HttpStatusCode.OK, byModel.StatusCode);
        string candidates = await byModel.Content.ReadAsStringAsync();
        Assert.Contains("Candidates", candidates); Assert.Contains("Model (candidates only)", candidates); Assert.DoesNotContain("Exact matches", candidates);
        var partial = await b.GetAsync("/dashboard/trace?q=" + serial.Substring(0, serial.Length - 2));
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        Assert.Contains("Part of the serial number", await partial.Content.ReadAsStringAsync());
        Assert.Contains("No laptop matches", await b.GetStringAsync("/dashboard/trace?q=no-such-laptop-anywhere"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/trace/" + Guid.NewGuid())).StatusCode);
        // The record's own page: the record as received.
        long attempt = await _f.ScalarAsync<long>("SELECT attempt_id FROM test_attempts WHERE laptop_id = @l", ("l", id));
        string record = await b.GetStringAsync("/dashboard/trace/record/" + attempt);
        Assert.Contains("The record as received (JSON)", record); Assert.Contains("content_sha256", record); Assert.Contains("Per test", record);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync("/dashboard/trace/record/999999999")).StatusCode);
    }

    [Fact]
    public async Task EveryNewAddress_NeedsASignedInAdministrator_AndEveryChangeASuperAdmin_AndNoPageShowsAKey()
    {
        var itms = new StandInItms();
        var (code, host) = await Connection(itms, "Trace Auth");
        string serial = "AUTH" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        var (id, request, _) = await SubmittedLaptop(serial, code);
        string device = Guid.NewGuid().ToString();
        itms.History[host] = _ => FullAnswer(device, "STK99", serial, request.ToString());
        var app = AppWith(itms);
        var (boss, csrf) = await SignedIn(app);
        Assert.Contains("ok=1", Told(await Post(boss, csrf, "/dashboard/trace/" + id + "/itms/refresh", ("connection", code))));
        long attempt;
        {
            var usb = await _f.NewUsb();
            await usb.Http.Send(HttpMethod.Post, "/v2/laptops/test-events", Request(Event(serial, "Keyboard", "PASS", "2026-12-20T01:00:00Z")));
            attempt = await _f.ScalarAsync<long>("SELECT min(attempt_id) FROM test_attempts WHERE laptop_id = @l", ("l", id));
        }

        string[] pages =
        {
            "/dashboard/trace", "/dashboard/trace?q=" + serial + "&list=1", "/dashboard/trace/" + id, "/dashboard/trace/" + id + "/attempts.csv", "/dashboard/trace/record/" + attempt, "/dashboard/trace/held",
            "/dashboard/trace/backfill", "/dashboard/employee-activity", "/dashboard/employee-activity?q=Riyad", "/dashboard/employee-activity.csv", "/dashboard/find?q=" + serial,
            "/dashboard/trace/" + id + "/send?dest=" + Uri.EscapeDataString(code + "|" + device) + "&kind=note&title=Hello+there", "/dashboard/connect/" + code,
        };
        // Not signed in: every one of them leads to the sign-in page and shows nothing.
        var anonymous = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (string p in pages)
        {
            var r = await anonymous.GetAsync(p);
            Assert.True(r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.StartsWith("/dashboard/login", StringComparison.Ordinal), p + ": " + r.StatusCode);
        }
        // Signed in: they open, and none of them contains the API key of the connection.
        foreach (string p in pages)
        {
            var r = await boss.GetAsync(p);
            Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, p + ": " + r.StatusCode);
            Assert.DoesNotContain(Key, await r.Content.ReadAsStringAsync());
        }

        // Every change: a plain administrator is refused and it is written to the audit log; nothing reaches ITMS.
        var (plain, plainCsrf) = await SignedIn(app, "trace-auth-" + Guid.NewGuid().ToString("N").Substring(0, 6), "Admin");
        int asked = itms.Seen.Count;
        (string Path, (string, string)[] Form)[] changes =
        {
            ("/dashboard/trace/" + id + "/itms/refresh", new[] { ("connection", code) }),
            ("/dashboard/trace/" + id + "/itms/link", new[] { ("connection", code), ("stock_id", "STK99") }),
            ("/dashboard/trace/" + id + "/resolve", new[] { ("connection", code), ("field", "model"), ("resolution", "BOTH_VALID"), ("note", "ok ok") }),
            ("/dashboard/trace/" + id + "/send", new[] { ("connection", code), ("environment", "test"), ("device_id", device), ("kind", "note"), ("title", "Hello there"), ("confirm", "yes") }),
            ("/dashboard/trace/held/recheck", Array.Empty<(string, string)>()),
            ("/dashboard/trace/held/" + attempt + "/attach", new[] { ("laptop", serial), ("note", "because") }),
            ("/dashboard/trace/backfill", Array.Empty<(string, string)>()),
            ("/dashboard/connect/" + code + "/history-refresh", new[] { ("enabled", "true"), ("minutes", "60") }),
        };
        foreach (var (path, form) in changes)
        {
            var r = await Post(plain, plainCsrf, path, form);
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, path + ": " + r.StatusCode);
            Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND target = @t", ("t", path)) >= 1, path);
            // And without the form's token even a Super Admin's browser is refused (a forged request from another site).
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(boss, "0000", path, form)).StatusCode);
        }
        Assert.Equal(asked, itms.Seen.Count);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM hub_references_sent WHERE laptop_id = @l", ("l", id)));
        Assert.False(await _f.ScalarAsync<bool>("SELECT trace_refresh_enabled FROM integrations WHERE code = @c", ("c", code)));
        // The plain administrator can read everything, except API Connections (2.15.2: Super Admin only, "not found" for others).
        foreach (string p in pages.Where(p => !p.Contains("/send?")))
            if (p.StartsWith("/dashboard/connect/", StringComparison.Ordinal) || p == "/dashboard/connect") Assert.Equal(HttpStatusCode.NotFound, (await plain.GetAsync(p)).StatusCode);
            else Assert.True((await plain.GetAsync(p)).StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, p);
        // The USB address: a dashboard session is not a USB key, and a USB key opens no dashboard page.
        Assert.Equal(HttpStatusCode.Unauthorized, (await boss.PostAsync("/v2/laptops/test-events", new StringContent(Request(), System.Text.Encoding.UTF8, "application/json"))).StatusCode);
    }
}
