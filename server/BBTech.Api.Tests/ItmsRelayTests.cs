using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using BBTech.Core.Records;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// A stand-in for ITMS POST /api/devices/requests that follows the behaviour read from the ITMS source:
/// key check, request_id pattern, identity requirement, idempotency on request_id (a changed body is ignored),
/// 201 "queued" / 200 "already_received". Modes simulate outages and misleading replies.
/// </summary>
public sealed class FakeItms : HttpMessageHandler
{
    public const string Key = "test-itms-key";
    private static readonly Regex Id = new("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase);
    public readonly Dictionary<string, (int No, string Item, string Body)> Stored = new();
    public readonly List<string> Bodies = new();
    public string Mode = "normal";          // normal | down | 503 | html200 | timeout | bare200
    public string ItemStatus = "ready";
    private int _no = 1000;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        Bodies.Add(body);
        switch (Mode)
        {
            case "down": throw new HttpRequestException("connection refused");
            case "timeout": await Task.Delay(Timeout.Infinite, ct); break;
            case "503": return Json(503, "{\"success\":false,\"code\":\"SERVER_MISCONFIGURED\",\"error\":\"x\"}");
            case "html200": return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>ok</html>") };
            case "bare200": return Json(200, "{\"success\":true}");
        }
        if (request.RequestUri!.AbsolutePath != "/api/devices/requests") return Json(404, "{}");
        if (!request.Headers.TryGetValues("x-itms-api-key", out var k) || k.Single() != Key) return Json(401, "{\"success\":false,\"code\":\"UNAUTHORIZED\"}");
        var m = LenientJson.ParseObject(body);
        string rid = (m.GetValueOrDefault("request_id") as string ?? "").Trim().ToLowerInvariant();
        if (m.GetValueOrDefault("schema_version") is not (null or "1.0")) return Json(422, "{\"success\":false,\"code\":\"UNSUPPORTED_SCHEMA_VERSION\"}");
        if (!Id.IsMatch(rid)) return Json(422, "{\"success\":false,\"code\":\"VALIDATION_ERROR\"}");
        var dev = m.GetValueOrDefault("device") as Dictionary<string, object>;
        if (dev == null || !(dev.ContainsKey("serial_number") || dev.ContainsKey("system_uuid") || dev.ContainsKey("board_serial")))
            return Json(422, "{\"success\":false,\"code\":\"VALIDATION_ERROR\",\"error\":\"No valid hardware identity found.\"}");
        foreach (var v in dev.Values) if (v is not (string or long or decimal)) return Json(422, "{\"success\":false,\"code\":\"VALIDATION_ERROR\"}");
        if (Stored.TryGetValue(rid, out var s))
            return Json(200, "{\"success\":true,\"status\":\"already_received\",\"request_id\":\"" + rid + "\",\"request_no\":" + s.No + ",\"item_id\":\"" + s.Item + "\",\"item_status\":\"" + ItemStatus + "\"}");
        var entry = (++_no, Guid.NewGuid().ToString(), body);
        Stored[rid] = entry;
        return Json(201, "{\"success\":true,\"status\":\"queued\",\"request_id\":\"" + rid + "\",\"request_no\":" + entry.Item1 + ",\"item_id\":\"" + entry.Item2 + "\",\"item_status\":\"" + ItemStatus + "\",\"match_status\":\"NO_MATCH\"}");
    }

    private static HttpResponseMessage Json(int status, string json) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public sealed class ItmsRelayTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public ItmsRelayTests(ApiFixture f) { _f = f; }

    private static ItmsRelayOptions Staging() => new() { BaseUrl = "https://itms-staging.example.test", ApiKey = FakeItms.Key, Environment = "staging", TimeoutSeconds = 5 };

    private ItmsRelay Relay(FakeItms itms, ItmsRelayOptions opt = null) => new(_f.Db, opt ?? Staging(), new HttpClient(itms), NullLogger<ItmsRelay>.Instance);

    private async Task SetRelay(bool on)
    {
        await using var c = await _f.Db.OpenAsync();
        await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, on ? "true" : "false", "test");
        await PlatformSettings.SetAsync(c, IntegrationStore.PathKey, IntegrationStore.Relay, "test");   // these tests are about the relay
    }

    private async Task<SealedInspection> Uploaded(string serial)
    {
        var usb = await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usb.Id));
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(s)).Status);
        return s;
    }

    private Task<string> State(SealedInspection s) =>
        _f.ScalarAsync<string>("SELECT state FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString())));

    private async Task DueNow() { await using var c = await _f.Db.OpenAsync(); await Sql.ExecAsync(c, null, "UPDATE itms_outbox SET next_attempt_at = now() WHERE state <> 'HELD'"); }

    private async Task Drain(ItmsRelay relay) { for (int i = 0; i < 20 && (await relay.RunOnceAsync()).Attempted > 0; i++) { } }

    [Fact]
    public async Task NothingIsSent_WhileTheRelayIsOff_OrNotConfigured_OrPointedAtProduction()
    {
        await SetRelay(false);
        var s = await Uploaded("RELAYOFF01");
        var itms = new FakeItms();
        Assert.Equal("relay switched off", (await Relay(itms).RunOnceAsync()).Skipped);
        await SetRelay(true);
        try
        {
            Assert.NotNull((await Relay(itms, new ItmsRelayOptions { BaseUrl = "https://itms.example.test", ApiKey = "k", Environment = "production" }).RunOnceAsync()).Skipped);
            Assert.NotNull((await Relay(itms, new ItmsRelayOptions { BaseUrl = "https://itms.example.test", Environment = "staging" }).RunOnceAsync()).Skipped);
            Assert.NotNull((await Relay(itms, new ItmsRelayOptions { BaseUrl = "http://itms.example.test", ApiKey = "k", Environment = "staging" }).RunOnceAsync()).Skipped);
            Assert.Empty(itms.Bodies);
            Assert.Equal("PENDING", await State(s));
        }
        finally { await SetRelay(false); }
    }

    [Fact]
    public async Task AcceptedReply_IsRecordedAsSystemAccepted_WithItmsNumbers_AndTheUsbSeesIt()
    {
        var s = await Uploaded("RELAYOK001");
        var itms = new FakeItms();
        await SetRelay(true);
        try { await Drain(Relay(itms)); } finally { await SetRelay(false); }

        Assert.Equal("SYSTEM_ACCEPTED", await State(s));
        var sent = LenientJson.ParseObject(itms.Stored[s.InspectionId.ToString()].Body);
        Assert.Equal(s.InspectionId.ToString(), sent["request_id"]);
        Assert.Equal(s.Sha256, sent["record_sha256"]);
        Assert.True(sent.ContainsKey("bbtech_record"));
        Assert.Equal("RELAYOK001", ((Dictionary<string, object>)sent["device"])["serial_number"]);

        // The USB's ledger takes the ITMS facts from the server, and only for its own record hash.
        var ledger = new DeliveryLedger(s);
        var st = (await _f.Client(_f.WorkstationKey).Send(HttpMethod.Get, "/v2/inspections/" + s.InspectionId)).Body["revisions"].L().Single().M();
        ledger.MergeServerItmsEvents(st["events"].L().Cast<Dictionary<string, object>>().Select(DeliveryEvent.FromMap));
        Assert.Equal(ItmsState.SystemAccepted, ledger.Status().Itms);
        Assert.False(ledger.Status().ItmsReviewerDecided);
        Assert.Equal("1001", ledger.Status().ItmsRequestNo);
    }

    [Theory]
    [InlineData("html200", "UNCONFIRMED")]
    [InlineData("bare200", "UNCONFIRMED")]
    [InlineData("503", "FAILED")]
    [InlineData("down", "FAILED")]
    public async Task MisleadingOrFailedReplies_AreNeverAcceptance_AndAreRetriedWithTheSameRequestId(string mode, string expected)
    {
        var s = await Uploaded("RELAY" + mode.ToUpperInvariant().PadRight(5, 'X'));
        var itms = new FakeItms { Mode = mode };
        await SetRelay(true);
        try
        {
            await Relay(itms).RunOnceAsync();
            Assert.Equal(expected, await State(s));
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM inspection_events WHERE inspection_id = @i AND type = 'ITMS_SYSTEM_ACCEPTED'", ("i", Guid.Parse(s.InspectionId.ToString()))));
            Assert.True(await _f.ScalarAsync<bool>("SELECT next_attempt_at > now() FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString()))));

            itms.Mode = "normal";
            await DueNow();
            await Drain(Relay(itms));
            Assert.Equal("SYSTEM_ACCEPTED", await State(s));
            Assert.Single(itms.Stored.Keys.Where(k => k == s.InspectionId.ToString()));
        }
        finally { await SetRelay(false); }
    }

    [Fact]
    public async Task RecordAlreadyInItms_ForExampleFromAQrScan_IsRecognised()
    {
        var s = await Uploaded("RELAYQR001");
        var itms = new FakeItms { ItemStatus = "added" };
        itms.Stored[s.InspectionId.ToString()] = (1500, Guid.NewGuid().ToString(), "{qr}");
        await SetRelay(true);
        try { await Drain(Relay(itms)); } finally { await SetRelay(false); }
        Assert.Equal("REVIEWER_APPROVED", await State(s));
        Assert.Equal("ALREADY_PRESENT", await _f.ScalarAsync<string>("SELECT path FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString()))));
    }

    [Fact]
    public async Task AdminEndpoints_ShowTheQueue_AndOnlyNonSecretSettingsCanChange()
    {
        var admin = _f.Client(_f.AdminKey, "touhidul");
        var (st, body) = await admin.Send(HttpMethod.Get, "/v2/admin/itms/status");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.NotNull(body["configuration_problem"]); // the test host has no ITMS configured
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Send(HttpMethod.Put, "/v2/admin/settings/itms.api_key", PlatformTestKit.Obj(("value", "x")))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Send(HttpMethod.Put, "/v2/admin/settings/itms.relay.enabled", PlatformTestKit.Obj(("value", "yes")))).Status);
        Assert.Equal(HttpStatusCode.OK, (await admin.Send(HttpMethod.Put, "/v2/admin/settings/retention.local.days", PlatformTestKit.Obj(("value", "45")))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.Client(_f.WorkstationKey).Send(HttpMethod.Put, "/v2/admin/settings/retention.local.days", PlatformTestKit.Obj(("value", "1")))).Status);
        await admin.Send(HttpMethod.Put, "/v2/admin/settings/retention.local.days", PlatformTestKit.Obj(("value", "30")));
        var (_, once) = await admin.Send(HttpMethod.Post, "/v2/admin/itms/relay-once");
        Assert.Equal(0L, once["attempted"]);
    }
}
