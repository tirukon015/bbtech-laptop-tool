using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BBTech.Api;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.12.2: the Hub shows where a laptop is in the business process only from what its ITMS website reports.
/// It asks with request ids and the connection's own key, stores a stage word and the QC channel, and never
/// works a stage out for itself: no answer means "not known".
/// </summary>
public sealed class ItmsDownstreamStatusTests : IClassFixture<ApiFixture>
{
    private const string Url = "https://stage-itms.example.test", Key = "test-only-stage-key-0123456789eeee", Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ItmsDownstreamStatusTests(ApiFixture f) { _f = f; }
    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    /// <summary>An ITMS website that knows some requests. Records every status question it is asked.</summary>
    private sealed class StageItms : HttpMessageHandler
    {
        public readonly Dictionary<string, (string Stage, string Channel)> Known = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Key, string Body)> Asked = new();
        public HttpStatusCode? Fail; public bool Offline; public string RawAnswer;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string key = request.Headers.TryGetValues("x-itms-api-key", out var v) ? v.First() : null, body = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.AbsolutePath == "/api/devices/requests")   // the connection test
                return new HttpResponseMessage(key == Key ? (HttpStatusCode)422 : HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };
            Assert.Equal(ItmsStatusSync.Path, request.RequestUri.AbsolutePath);
            if (Offline) throw new HttpRequestException("connection refused");
            lock (Asked) Asked.Add((key, body));
            if (Fail is HttpStatusCode f) return new HttpResponseMessage(f) { Content = new StringContent("<html>not here</html>") };
            if (key != Key) return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"code\":\"UNAUTHORIZED\"}") };
            if (RawAnswer != null) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(RawAnswer) };
            var ids = JsonDocument.Parse(body).RootElement.GetProperty("request_ids").EnumerateArray().Select(e => e.GetString()).ToList();
            var statuses = ids.Select(id => Known.TryGetValue(id, out var k)
                ? new Dictionary<string, object> { ["request_id"] = id, ["received"] = true, ["stage"] = k.Stage, ["channel"] = k.Channel, ["final_check_known"] = true, ["updated_at"] = "2026-12-21T02:00:00Z" }
                : new Dictionary<string, object> { ["request_id"] = id, ["received"] = false });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object> { ["success"] = true, ["statuses"] = statuses })) };
        }
    }

    private async Task<string> Connection(StageItms itms, string name)
    {
        await using var c = await _f.Db.OpenAsync();
        var r = await ItmsConnections.SaveAsync(c, new HttpClient(itms), null, name, "test", Url.Replace("stage-itms", "stage-" + Guid.NewGuid().ToString("N").Substring(0, 8)), Key, false, Boss);
        Assert.Equal(200, r.Status);
        string code = (string)r.Body["code"];
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return code;
    }

    private async Task<Guid> Sent(string usb, string connection, string outcome, string serial)
    {
        var id = Guid.NewGuid();
        await _f.ExecAsync(@"INSERT INTO itms_submissions (registration_id, request_id, outcome, serial_number, integration_code, environment)
                             VALUES (@u, @q, @o, @s, @c, 'test')", ("u", usb), ("q", id), ("o", outcome), ("s", serial), ("c", connection));
        return id;
    }

    private async Task<int> Run(StageItms itms)
    {
        await using var c = await _f.Db.OpenAsync();
        return await ItmsStatusSync.RunAsync(c, new HttpClient(itms), NullLogger.Instance, TimeSpan.Zero, CancellationToken.None);
    }

    private Task<Dictionary<string, object>> Row(Guid id) =>
        _f.RowAsync("SELECT itms_stage, itms_channel, itms_stage_error, itms_stage_checked_at, itms_stage_at FROM itms_submissions WHERE request_id = @q", ("q", id));

    [Fact]
    public async Task TheHubAsksItmsForStages_WithRequestIdsOnly_AndStoresExactlyWhatItmsAnswers()
    {
        var itms = new StageItms();
        string code = await Connection(itms, "Stage one");
        var usb = await _f.NewUsb("stage-usb-1");
        var pending = await Sent(usb.Id, code, "RECEIVED", "SN-STAGE-1");
        var finalQc = await Sent(usb.Id, code, "ALREADY_RECEIVED", "SN-STAGE-2");
        var delivered = await Sent(usb.Id, code, "RECEIVED", "SN-STAGE-3");
        var waiting = await Sent(usb.Id, code, "PENDING", "SN-STAGE-4");
        var unknownToItms = await Sent(usb.Id, code, "RECEIVED", "SN-STAGE-5");
        itms.Known[pending.ToString()] = ("PENDING_INITIAL_QC", "");
        itms.Known[finalQc.ToString()] = ("PENDING_FINAL_QC", "SHP");
        itms.Known[delivered.ToString()] = ("DELIVERED", "FC");

        Assert.True(await Run(itms) >= 4);   // the four confirmed laptops of this test (other tests' laptops may be due as well)

        var asked = itms.Asked.Single(q => q.Body.Contains(pending.ToString()));
        Assert.Equal(Key, asked.Key);                                           // the connection's own credential
        Assert.DoesNotContain(waiting.ToString(), asked.Body);                  // never asked about a laptop ITMS has not confirmed
        Assert.DoesNotContain("SN-STAGE", asked.Body);                          // request ids only: no serial numbers, no inspection
        Assert.Equal(new[] { "request_ids" }, JsonDocument.Parse(asked.Body).RootElement.EnumerateObject().Select(p => p.Name).ToArray());

        Assert.Equal("PENDING_INITIAL_QC", (await Row(pending))["itms_stage"]);
        var q = await Row(finalQc);
        Assert.Equal("PENDING_FINAL_QC", q["itms_stage"]); Assert.Equal("SHP", q["itms_channel"]); Assert.Equal("", q["itms_stage_error"]); Assert.NotNull(q["itms_stage_at"]);
        Assert.Equal("DELIVERED", (await Row(delivered))["itms_stage"]);
        var w = await Row(waiting);
        Assert.Equal("", w["itms_stage"]); Assert.Null(w["itms_stage_checked_at"]);
        var u = await Row(unknownToItms);
        Assert.Equal("", u["itms_stage"]); Assert.Equal("NOT_FOUND_IN_ITMS", u["itms_stage_error"]);   // not known stays not known

        // A finished laptop is not asked about again; the others are, and a new answer replaces the old one.
        itms.Known[pending.ToString()] = ("ECOMMERCE", "FC");
        itms.Asked.Clear();
        await Run(itms);
        Assert.DoesNotContain(itms.Asked, q => q.Body.Contains(delivered.ToString()));
        var moved = await Row(pending);
        Assert.Equal("ECOMMERCE", moved["itms_stage"]); Assert.Equal("FC", moved["itms_channel"]);
    }

    [Fact]
    public async Task WhenItmsCannotAnswer_TheLastKnownStageStays_AndTheReasonIsRecorded()
    {
        var itms = new StageItms();
        string code = await Connection(itms, "Stage two");
        var usb = await _f.NewUsb("stage-usb-2");
        var a = await Sent(usb.Id, code, "RECEIVED", "SN-KEEP-1");
        var b = await Sent(usb.Id, code, "RECEIVED", "SN-KEEP-2");
        itms.Known[a.ToString()] = ("QC", "FC");
        itms.Known[b.ToString()] = ("QC", "FC");
        await Run(itms);

        foreach (var (make, expected) in new (Action Make, string Expected)[]
        {
            (() => itms.Fail = HttpStatusCode.NotFound, "NOT_SUPPORTED"),          // an older ITMS without the status address
            (() => itms.Fail = HttpStatusCode.Unauthorized, "UNAUTHORIZED"),
            (() => itms.Fail = HttpStatusCode.InternalServerError, "UNEXPECTED"),
            (() => { itms.Fail = null; itms.Offline = true; }, "UNREACHABLE"),
            (() => { itms.Offline = false; itms.RawAnswer = "<html>login</html>"; }, "UNEXPECTED"),
            (() => itms.RawAnswer = "{\"success\":true,\"statuses\":[{\"request_id\":\"" + a + "\",\"received\":true,\"stage\":\"READY_FOR_SALE_MAYBE\"}]}", "UNEXPECTED"),
        })
        {
            make();
            await Run(itms);
            var r = await Row(a);
            Assert.Equal("QC", r["itms_stage"]);            // an unknown or missing answer never replaces or invents a stage
            Assert.Equal(expected, r["itms_stage_error"]);
        }
        itms.RawAnswer = null;
        itms.Known[a.ToString()] = ("APPROVED_FOR_DELIVERY", "FC");
        await Run(itms);
        var ok = await Row(a);
        Assert.Equal("APPROVED_FOR_DELIVERY", ok["itms_stage"]); Assert.Equal("", ok["itms_stage_error"]);
    }

    [Fact]
    public async Task ADisabledConnection_IsNotAsked()
    {
        var itms = new StageItms();
        string code = await Connection(itms, "Stage three");
        var usb = await _f.NewUsb("stage-usb-3");
        var a = await Sent(usb.Id, code, "RECEIVED", "SN-OFF-1");
        itms.Known[a.ToString()] = ("QC", "");
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, false, Boss)).Status);
        await Run(itms);
        Assert.DoesNotContain(itms.Asked, q => q.Body.Contains(a.ToString()));
        Assert.Equal("", (await Row(a))["itms_stage"]);
    }

    [Fact]
    public async Task TheDashboardShowsTheFlow_CountsEachLaptopOnce_AndSaysWhenAStageIsNotAvailable()
    {
        var itms = new StageItms();
        string code = await Connection(itms, "Stage four");
        var usb = await _f.NewUsb("stage-usb-4");
        var first = await Sent(usb.Id, code, "FAILED", "SN-FLOW-1");            // the same laptop: first sending failed,
        var second = await Sent(usb.Id, code, "RECEIVED", "SN-FLOW-1");         // then it was received
        var noAnswer = await Sent(usb.Id, code, "RECEIVED", "SN-FLOW-2");
        itms.Known[second.ToString()] = ("PENDING_FINAL_INSPECTION", "FC");
        await using (var c = await _f.Db.OpenAsync())
        {
            var before = await ItmsStatusSync.CountsAsync(c);
            await ItmsStatusSync.RunAsync(c, new HttpClient(itms), NullLogger.Instance, TimeSpan.Zero, CancellationToken.None);
            var after = await ItmsStatusSync.CountsAsync(c);
            Assert.Equal(before["PENDING_FINAL_INSPECTION"] + 1, after["PENDING_FINAL_INSPECTION"]);
            Assert.Equal(before["waiting"], after["waiting"]);                  // SN-FLOW-1 is counted as received, not also as waiting
            Assert.Equal(before["unknown"] - 1, after["unknown"]);              // SN-FLOW-2 stays "not available"
            Assert.True(after["unknown"] >= 1);
        }
        Assert.NotEqual(first, noAnswer);

        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        string html = await b.GetStringAsync("/dashboard");
        Assert.Contains("<h3>Workflow</h3>", html);
        Assert.Matches(new Regex("<b>[1-9][0-9,]*</b><span>Pending Final Inspection</span>"), html);
        Assert.Contains("<span>Stage not available</span>", html);
        Assert.Contains("Nothing is assumed for these laptops.", html);

        string list = await b.GetStringAsync("/dashboard/itms?connection=" + Uri.EscapeDataString(code));
        Assert.Contains("Stage in ITMS", list);
        Assert.Contains("Pending Final Inspection <span class=\"muted\">FC</span>", list);
        Assert.Contains(">Not known</span>", list);
        Assert.DoesNotContain(Key, html + list);
    }
}
