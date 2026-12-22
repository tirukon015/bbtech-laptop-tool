using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using BBTech.Core.Records;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// Stand-in for several systems at once, by host name. ITMS hosts answer like ITMS (see <see cref="FakeItms"/>); other
/// hosts answer like a reporting system. Each host can be made to fail in a chosen way. Nothing leaves this process.
/// </summary>
public sealed class FakeSystems : HttpMessageHandler
{
    public const string Key = "fake-systems-key-0123456789";
    public readonly Dictionary<string, FakeItms> Itms = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Mode = new(StringComparer.OrdinalIgnoreCase);   // ok | refused | timeout | 503 | 401 | 422 | 409 | false200
    public readonly List<(string Host, string Path, string Body, Dictionary<string, string> Headers)> Seen = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string host = request.RequestUri!.Host, body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        switch (Mode.GetValueOrDefault(host, "ok"))
        {
            case "refused": throw new HttpRequestException(HttpRequestError.ConnectionError, "connection refused", new SocketException((int)SocketError.ConnectionRefused));
            case "timeout": await Task.Delay(Timeout.Infinite, ct); break;
            case "503": Seen.Add((host, request.RequestUri.AbsolutePath, body, headers)); return Json(503, "{\"error\":\"down\"}");
            case "401": Seen.Add((host, request.RequestUri.AbsolutePath, body, headers)); return Json(401, "{\"error\":\"key\"}");
            case "422": Seen.Add((host, request.RequestUri.AbsolutePath, body, headers)); return Json(422, "{\"error\":\"format\"}");
            case "409": Seen.Add((host, request.RequestUri.AbsolutePath, body, headers)); return Json(409, "{\"status\":\"duplicate\"}");
            case "false200": Seen.Add((host, request.RequestUri.AbsolutePath, body, headers)); return Json(200, "{\"success\":false,\"error\":\"not accepted\"}");
        }
        Seen.Add((host, request.RequestUri.AbsolutePath, body, headers));
        string key = headers.GetValueOrDefault("x-itms-api-key") ?? headers.GetValueOrDefault("Authorization")?.Replace("Bearer ", "");
        if (key != Key) return Json(401, "{\"code\":\"UNAUTHORIZED\"}");
        if (Itms.TryGetValue(host, out var itms))
        {
            // The ITMS stand-in checks its own key: hand it the one it knows.
            using var forward = new HttpRequestMessage(request.Method, request.RequestUri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            forward.Headers.TryAddWithoutValidation("x-itms-api-key", FakeItms.Key);
            return await new HttpMessageInvoker(itms, false).SendAsync(forward, ct);
        }
        return Json(202, "{\"accepted\":true}");
    }

    private static HttpResponseMessage Json(int status, string json) => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public sealed class IntegrationPlatformTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public IntegrationPlatformTests(ApiFixture f) { _f = f; }
    private static readonly ServerUser Boss = new() { UserId = "plat-boss", Name = "Platform Boss", Role = "Super Admin", RoleIsAdmin = true, Active = true };
    private static readonly ServerUser PlainAdmin = new() { UserId = "plat-admin", Name = "Plain Admin", Role = "Admin", RoleIsAdmin = true, Active = true };

    /// <summary>A saved, tested (as the other system would have answered), switched-on connection.</summary>
    private async Task<string> Live(string name, string kind, string env, string url, string endpoint = null)
    {
        await using var c = await _f.Db.OpenAsync();
        var made = await IntegrationStore.CreateAsync(c, name, kind, env, Boss);
        Assert.Equal(200, made.Status);
        string code = (string)made.Body["code"];
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, url, env, false, Boss,
            new IntegrationStore.ProfileEdit(null, null, kind == "ITMS" ? "API_KEY" : "BEARER", kind == "ITMS" ? "x-itms-api-key" : null, null, "5", null, endpoint))).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, code, FakeSystems.Key, Boss)).Status);
        await Sql.ExecAsync(c, null, "UPDATE integrations SET last_test_ok = true, last_test_at = now(), last_ok_at = now() WHERE code = @c", ("c", code));
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return code;
    }

    private async Task Relay(bool on)
    {
        await using var c = await _f.Db.OpenAsync();
        await PlatformSettings.SetAsync(c, PlatformSettings.RelayEnabled, on ? "true" : "false", "test");
        await PlatformSettings.SetAsync(c, IntegrationStore.PathKey, on ? IntegrationStore.Relay : IntegrationStore.Direct, "test");
    }

    private ItmsRelay RelayWith(FakeSystems systems) => new(_f.Db, new ItmsRelayOptions(), new HttpClient(systems), NullLogger<ItmsRelay>.Instance);

    private async Task<(SealedInspection Record, string Usb)> Upload(string serial, (string Id, string Key, HttpClient Http)? usb = null, DateTime? completed = null)
    {
        var u = usb ?? await _f.NewUsb();
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: u.Id, completed: completed));
        Assert.Equal(HttpStatusCode.Created, (await u.Http.Upload(s)).Status);
        return (s, u.Id);
    }

    private Task<Dictionary<string, object>> Outbox(SealedInspection s) => _f.RowAsync("SELECT * FROM itms_outbox WHERE inspection_id = @i", ("i", Guid.Parse(s.InspectionId.ToString())));
    private async Task DueNow() { await using var c = await _f.Db.OpenAsync(); await Sql.ExecAsync(c, null, "UPDATE itms_outbox SET next_attempt_at = now() WHERE state IN ('PENDING', 'FAILED', 'UNCONFIRMED')"); }

    // ------------------------------------------------------------------ the address guard

    [Theory]
    [InlineData("127.0.0.1", true)] [InlineData("10.0.0.5", true)] [InlineData("172.16.4.1", true)] [InlineData("172.32.0.1", false)] [InlineData("192.168.8.173", true)]
    [InlineData("169.254.169.254", true)] [InlineData("100.64.12.34", true)] [InlineData("0.0.0.0", true)] [InlineData("224.0.0.1", true)] [InlineData("::1", true)]
    [InlineData("fd7a:115c:a1e0::1", true)] [InlineData("fe80::1", true)] [InlineData("::ffff:10.1.2.3", true)] [InlineData("64:ff9b::a01:203", true)]
    [InlineData("8.8.8.8", false)] [InlineData("104.21.16.1", false)] [InlineData("2606:4700:3030::6815:1001", false)] [InlineData("64:ff9b::808:808", false)]
    public void InternalAddresses_AreRecognised(string ip, bool internalAddress) => Assert.Equal(internalAddress, Outbound.IsInternal(IPAddress.Parse(ip)));

    [Fact]
    public async Task TheGuard_RefusesToConnectToThisServer_UnlessAuthorised_AndNeverFollowsARedirect()
    {
        Assert.NotNull(Outbound.SaveProblem("https://localhost:8443", false)); Assert.NotNull(Outbound.SaveProblem("https://10.0.0.1", false));
        Assert.NotNull(Outbound.SaveProblem("https://[::1]", false)); Assert.NotNull(Outbound.SaveProblem("http://api.example.com", false));
        Assert.Null(Outbound.SaveProblem("https://api.example.com", false)); Assert.Null(Outbound.SaveProblem("http://10.0.0.1", true));

        // A tiny server on this machine that answers every request with a redirect to a cloud metadata address.
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port; int connections = 0;
        var serve = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client; try { client = await listener.AcceptTcpClientAsync(); } catch { return; }
                Interlocked.Increment(ref connections);
                using (client) { var st = client.GetStream(); var buf = new byte[4096]; await st.ReadAsync(buf); await st.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")); }
            }
        });
        try
        {
            using var http = Outbound.Client(TimeSpan.FromSeconds(5));
            foreach (string url in new[] { "http://127.0.0.1:" + port + "/", "http://localhost:" + port + "/" })
            {
                var ex = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(url));
                Assert.Equal(("BLOCKED_ADDRESS", true), Outbound.Classify(ex));
            }
            Assert.Equal(0, connections);                                                    // refused before a single byte

            using var allowed = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/");
            allowed.Options.Set(Outbound.AllowInternal, true);
            using var resp = await http.SendAsync(allowed);
            Assert.Equal(HttpStatusCode.Found, resp.StatusCode);                             // the redirect is reported, not followed
            Assert.Equal(1, connections);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task InternalAddresses_NeedASuperAdminsAuthorisation_WithAReason()
    {
        await using var c = await _f.Db.OpenAsync();
        string code = (string)(await IntegrationStore.CreateAsync(c, "Internal reporting", "PERFORMANCE", "production", Boss)).Body["code"];
        Assert.Equal("INVALID_ADDRESS", (await IntegrationStore.SaveAsync(c, code, "https://192.168.8.50", "production", false, Boss)).Body["error"]);
        Assert.Equal(403, (await IntegrationStore.SetInternalAsync(c, code, true, "HR server in the office", PlainAdmin)).Status);
        Assert.Equal("REASON_REQUIRED", (await IntegrationStore.SetInternalAsync(c, code, true, "x", Boss)).Body["error"]);
        Assert.Equal(200, (await IntegrationStore.SetInternalAsync(c, code, true, "HR server in the office network", Boss)).Status);
        // 2.12.0: the authorisation allows the internal address, but production data and its key still never travel over plain HTTP.
        var plain = await IntegrationStore.SaveAsync(c, code, "http://192.168.8.50", "production", false, Boss);
        Assert.Equal(400, plain.Status); Assert.Equal("INVALID_ADDRESS", plain.Body["error"]); Assert.Contains("https://", (string)plain.Body["message"]);
        Assert.Equal("", await _f.ScalarAsync<string>("SELECT base_url FROM integrations WHERE code = @c", ("c", code)));
        string staging = (string)(await IntegrationStore.CreateAsync(c, "Internal reporting staging", "PERFORMANCE", "staging", Boss)).Body["code"];
        Assert.Equal(200, (await IntegrationStore.SetInternalAsync(c, staging, true, "HR test server in the office network", Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, staging, "http://192.168.8.51", "staging", false, Boss)).Status);   // outside production plain HTTP stays possible for an authorised internal service
        Assert.Equal("INVALID_ADDRESS", (await IntegrationStore.SaveAsync(c, staging, "http://192.168.8.51", "production", false, Boss)).Body["error"]);   // and it cannot be relabelled production afterwards
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, code, "https://192.168.8.50", "production", false, Boss)).Status);
        Assert.Equal("ADDRESS_IS_INTERNAL", (await IntegrationStore.SetInternalAsync(c, code, false, "", Boss)).Body["error"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_INTERNAL_ADDRESS' AND target = @c AND details = 'HR server in the office network'", ("c", code)));
    }

    // ------------------------------------------------------------------ several connections, environments, routing

    [Fact]
    public async Task ManyConnectionsPerService_EachWithItsOwnIdAndKey_AndABackupOnlyInTheSameEnvironment()
    {
        string prod = await Live("ITMS production A", "ITMS", "production", "https://itms-a.example.test");
        string backup = await Live("ITMS production backup A", "ITMS", "production", "https://itms-a-backup.example.test");
        string staging = await Live("ITMS staging A", "ITMS", "staging", "https://itms-a-staging.example.test");
        string hr = await Live("HR reporting A", "PERFORMANCE", "production", "https://hr-a.example.test", "/api/reports");
        await using var c = await _f.Db.OpenAsync();
        var ids = await Sql.RowsAsync(c, null, "SELECT connection_id::text AS id FROM integrations WHERE code = ANY(@c)", ("c", new[] { prod, backup, staging, hr }));
        Assert.Equal(4, ids.Select(r => r["id"]).Distinct().Count());
        Assert.Equal("ADDRESS_IN_OTHER_ENVIRONMENT", (await IntegrationStore.SaveAsync(c, staging, "https://itms-a.example.test", "staging", false, Boss)).Body["error"]);

        Assert.Equal(403, (await IntegrationStore.SetBackupAsync(c, prod, backup, 2, PlainAdmin)).Status);
        Assert.Equal("OTHER_ENVIRONMENT", (await IntegrationStore.SetBackupAsync(c, prod, staging, 2, Boss)).Body["error"]);   // production never falls back to staging
        Assert.Equal("OTHER_SERVICE", (await IntegrationStore.SetBackupAsync(c, prod, hr, 2, Boss)).Body["error"]);
        Assert.Equal("SAME_CONNECTION", (await IntegrationStore.SetBackupAsync(c, prod, prod, 2, Boss)).Body["error"]);
        Assert.Equal(200, (await IntegrationStore.SetBackupAsync(c, prod, backup, 2, Boss)).Status);
        Assert.Equal(backup, await _f.ScalarAsync<string>("SELECT backup_code FROM integrations WHERE code = @c", ("c", prod)));

        // Archiving the backup unlinks it, recorded; the history of the archived connection stays.
        Assert.Equal(200, (await IntegrationStore.ArchiveAsync(c, backup, Boss)).Status);
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT backup_code FROM integrations WHERE code = @c", ("c", prod)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'API_ROUTING_CHANGED' AND target = @c AND new_value LIKE 'no backup (backup archived)'", ("c", prod)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE code = @c AND archived_at IS NOT NULL", ("c", backup)));
    }

    /// <summary>A new USB that sends to the given connection (2.12.0: its own connection is the only place a USB's laptops go).</summary>
    private async Task<(string Id, string Key, HttpClient Http)> UsbOf(string connection)
    {
        var usb = await _f.NewUsb();
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, connection, Boss)).Status);
        return usb;
    }

    [Fact]
    public async Task TheRelay_SendsEachLaptop_OnlyToItsUsbsOwnConnection_NeverThroughAGroupOrADefault_AndRecordsEveryAttempt()
    {
        string own = await Live("ITMS own B", "ITMS", "production", "https://itms-own.example.test");
        string grp = await Live("ITMS group B", "ITMS", "production", "https://itms-group.example.test");
        string def = await Live("ITMS default B", "ITMS", "production", "https://itms-default.example.test");
        var u1 = await _f.NewUsb(); var u2 = await _f.NewUsb(); var u3 = await _f.NewUsb();
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Equal(200, (await IntegrationStore.AssignAsync(c, u1.Id, own, Boss)).Status);
            int g = Convert.ToInt32((await UsbGroups.CreateAsync(c, "Routing bench B", "", Boss)).Body["group_id"]);
            Assert.Equal(200, (await UsbGroups.AssignAsync(c, u2.Id, g, Boss)).Status);
            Assert.Equal(200, (await UsbGroups.AssignAsync(c, u1.Id, g, Boss)).Status);
            // What a database from before 2.12 can still hold: a group that names a connection, and a connection flagged as the
            // default. No function writes either any more, so both are written directly. Neither may route anything.
            await Sql.ExecAsync(c, null, "UPDATE usb_groups SET integration_code = @p WHERE group_id = @g", ("p", grp), ("g", g));
            await Sql.ExecAsync(c, null, "UPDATE integrations SET is_default = (code = @p) WHERE kind = 'ITMS'", ("p", def));
        }
        var a = await Upload("ROUTEOWN01", u1); var b = await Upload("ROUTEGRP01", u2); var d = await Upload("ROUTEDEF01", u3);
        var sys = new FakeSystems();
        foreach (var h in new[] { "itms-own.example.test", "itms-group.example.test", "itms-default.example.test" }) sys.Itms[h] = new FakeItms();
        await Relay(true);
        try { for (int i = 0; i < 5 && (await RelayWith(sys).RunOnceAsync()).Attempted > 0; i++) { } } finally { await Relay(false); }

        Assert.Equal(new[] { "ROUTEOWN01" }, sys.Itms["itms-own.example.test"].Stored.Values.Select(v => (string)((Dictionary<string, object>)LenientJson.ParseObject(v.Body)["device"])["serial_number"]));
        var o = await Outbox(a.Record);
        Assert.Equal("SYSTEM_ACCEPTED", o["state"]); Assert.Equal(own, o["connection_code"]); Assert.Equal("production", o["environment"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM integration_attempts WHERE queue = 'ITMS' AND item_ref LIKE @i AND connection_code = @c AND result = 'SUCCEEDED'",
            ("i", a.Record.InspectionId + "/%"), ("c", own)));

        // The laptops of the USBs without a connection of their own wait. They were sent nowhere: not to the group's, not to the default.
        Assert.Empty(sys.Itms["itms-group.example.test"].Stored); Assert.Empty(sys.Itms["itms-default.example.test"].Stored);
        Assert.All(sys.Seen, x => Assert.Equal("itms-own.example.test", x.Host));
        foreach (var x in new[] { b, d })
        {
            o = await Outbox(x.Record);
            Assert.Equal("PENDING", o["state"]); Assert.Equal(0L, o["attempts"]); Assert.Null(o["connection_code"]); Assert.Contains("No ITMS connection is chosen for this USB", (string)o["last_error"]);
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM integration_attempts WHERE queue = 'ITMS' AND item_ref LIKE @i", ("i", x.Record.InspectionId + "/%")));
        }
    }

    [Fact]
    public async Task TheBackup_IsUsedOnlyAfterAttemptsThatCertainlyNeverArrived_AndAnItemNeverMovesAfterThat()
    {
        string main = await Live("ITMS main C", "ITMS", "production", "https://itms-main-c.example.test");
        string spare = await Live("ITMS spare C", "ITMS", "production", "https://itms-spare-c.example.test");
        var usb = await UsbOf(main);
        await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.SetBackupAsync(c, main, spare, 2, Boss)).Status);
        var sys = new FakeSystems(); sys.Itms["itms-main-c.example.test"] = new FakeItms(); sys.Itms["itms-spare-c.example.test"] = new FakeItms();

        // 1. A timeout is ambiguous: ITMS may have the laptop. It never goes to the backup, however often it happens.
        var timedOut = await Upload("BACKUPTO01", usb);
        sys.Mode["itms-main-c.example.test"] = "timeout";
        await Relay(true);
        try
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                for (int i = 0; i < 3; i++) { await RelayWith(sys).RunOnceAsync(cts.Token); await DueNow(); }
            Assert.Empty(sys.Itms["itms-spare-c.example.test"].Stored);
            Assert.Equal(main, (await Outbox(timedOut.Record))["connection_code"]);
            await using (var c = await _f.Db.OpenAsync())
                Assert.Equal(200, (await ItmsRelay.CancelAsync(c, Guid.Parse(timedOut.Record.InspectionId.ToString()), 1, "test item no longer needed", Boss)).Status);

            // 2. Two attempts that could not connect at all: the third goes to the backup, with the same request id, and stays there.
            var refused = await Upload("BACKUPRF01", usb);
            sys.Mode["itms-main-c.example.test"] = "refused";
            for (int i = 0; i < 3; i++) { await RelayWith(sys).RunOnceAsync(); await DueNow(); }
            var o = await Outbox(refused.Record);
            Assert.Equal("SYSTEM_ACCEPTED", o["state"]); Assert.Equal(spare, o["connection_code"]); Assert.True((bool)o["used_backup"]);
            Assert.True(sys.Itms["itms-spare-c.example.test"].Stored.ContainsKey(await RequestId(refused.Record)));
            Assert.Equal(new[] { "NOT_DELIVERED", "NOT_DELIVERED", "SUCCEEDED" },
                (await _f.RowsAsync("SELECT result FROM integration_attempts WHERE item_ref = @i ORDER BY attempt_id", ("i", refused.Record.InspectionId + "/1"))).Select(r => (string)r["result"]));

            // 3. Never broadcast: each laptop reached exactly one system.
            Assert.Empty(sys.Itms["itms-main-c.example.test"].Stored);
        }
        finally { await Relay(false); }
    }

    [Fact]
    public async Task Retries_AreBounded_ARefusalIsNotRetried_AndRetryAndCancelAreASuperAdmins()
    {
        string code = await Live("ITMS bounded D", "ITMS", "staging", "https://itms-bounded.example.test");
        var usb = await UsbOf(code);
        await using (var c = await _f.Db.OpenAsync()) await PlatformSettings.SetAsync(c, ItmsRelay.MaxAttemptsKey, "2", "test");
        var sys = new FakeSystems(); sys.Itms["itms-bounded.example.test"] = new FakeItms();
        var flaky = await Upload("BOUNDED503", usb);
        sys.Mode["itms-bounded.example.test"] = "503";
        await Relay(true);
        try
        {
            for (int i = 0; i < 4; i++) { await RelayWith(sys).RunOnceAsync(); await DueNow(); }
            var o = await Outbox(flaky.Record);
            Assert.Equal("GAVE_UP", o["state"]); Assert.Equal(2L, o["attempts"]); Assert.StartsWith("Stopped after 2 attempts", (string)o["last_error"]);
            Guid id = Guid.Parse(flaky.Record.InspectionId.ToString());
            await using (var c = await _f.Db.OpenAsync())
            {
                Assert.Equal(403, (await ItmsRelay.RetryAsync(c, id, 1, PlainAdmin)).Status);
                Assert.Equal(200, (await ItmsRelay.RetryAsync(c, id, 1, Boss)).Status);
            }
            sys.Mode["itms-bounded.example.test"] = "ok";
            await RelayWith(sys).RunOnceAsync();
            o = await Outbox(flaky.Record);
            Assert.Equal("SYSTEM_ACCEPTED", o["state"]); Assert.Equal(code, o["connection_code"]);
            Assert.Single(sys.Itms["itms-bounded.example.test"].Stored);

            // ITMS refuses the content: not retried, and the reason is kept.
            var bad = await Upload("BOUNDED422", usb);
            sys.Mode["itms-bounded.example.test"] = "422";
            await RelayWith(sys).RunOnceAsync();
            o = await Outbox(bad.Record);
            Assert.Equal("GAVE_UP", o["state"]); Assert.Equal(1L, o["attempts"]); Assert.StartsWith("Rejected by ITMS", (string)o["last_error"]);

            // Cancel keeps the item and its history; a cancelled item is never sent, not even on request from a USB.
            await using (var c = await _f.Db.OpenAsync())
            {
                Guid bid = Guid.Parse(bad.Record.InspectionId.ToString());
                Assert.Equal(403, (await ItmsRelay.CancelAsync(c, bid, 1, "wrong laptop", PlainAdmin)).Status);
                Assert.Equal("REASON_REQUIRED", (await ItmsRelay.CancelAsync(c, bid, 1, "", Boss)).Body["error"]);
                Assert.Equal(200, (await ItmsRelay.CancelAsync(c, bid, 1, "wrong laptop", Boss)).Status);
                Assert.False((bool)(await PlatformRelayRequest(c, bad.Record)).Body["queued"]);
            }
            Assert.Equal("CANCELLED", (await Outbox(bad.Record))["state"]);
            Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'DELIVERY_CANCELLED' AND details = 'wrong laptop'"));
        }
        finally
        {
            await Relay(false);
            await using var c = await _f.Db.OpenAsync(); await PlatformSettings.SetAsync(c, ItmsRelay.MaxAttemptsKey, "12", "test");
        }
    }

    private static Task<ApiReply> PlatformRelayRequest(Npgsql.NpgsqlConnection c, SealedInspection s) => InspectionStore.RequestItmsAsync(c, s.InspectionId.ToString(), "test");
    private async Task<string> RequestId(SealedInspection s) => (string)(await Outbox(s))["request_id"];

    [Fact]
    public async Task ALaptopAlreadyReceivedByDirectSending_IsNotSentAgainByTheRelay_AndASwitchedOffConnectionMakesItemsWait()
    {
        string code = await Live("ITMS reconcile E", "ITMS", "production", "https://itms-reconcile.example.test");
        var usb = await UsbOf(code);
        await using (var c = await _f.Db.OpenAsync())
        {
            await Sql.ExecAsync(c, null, "INSERT INTO itms_submissions (registration_id, request_id, outcome, serial_number, integration_code, environment) VALUES (@r, @q, 'RECEIVED', 'RECONCILE01', @c, 'production')",
                ("r", usb.Id), ("q", Guid.NewGuid()), ("c", code));
        }
        var already = await Upload("RECONCILE01", usb);
        var waiting = await Upload("RECONCILE02", await UsbOf(code));
        var sys = new FakeSystems(); sys.Itms["itms-reconcile.example.test"] = new FakeItms();
        await Relay(true);
        try
        {
            await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, false, Boss)).Status);
            await Live("ITMS other E", "ITMS", "staging", "https://itms-other-e.example.test");   // another connection is on, so the relay runs
            await RelayWith(sys).RunOnceAsync();
            var w = await Outbox(waiting.Record);
            Assert.Equal("PENDING", w["state"]); Assert.Equal(0L, w["attempts"]); Assert.Contains("switched off", (string)w["last_error"]);
            Assert.Empty(sys.Seen);

            await using (var c = await _f.Db.OpenAsync()) Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
            await DueNow();
            for (int i = 0; i < 3; i++) await RelayWith(sys).RunOnceAsync();
            var o = await Outbox(already.Record);
            Assert.Equal("CANCELLED", o["state"]); Assert.Contains("Already received by ITMS through direct sending", (string)o["cancel_reason"]);
            Assert.False(sys.Itms["itms-reconcile.example.test"].Stored.ContainsKey(await RequestId(already.Record)));
            Assert.Equal("SYSTEM_ACCEPTED", (await Outbox(waiting.Record))["state"]);
        }
        finally { await Relay(false); }
    }

    // ------------------------------------------------------------------ employee performance

    [Fact]
    public async Task ThePerformancePayload_MatchesThePerformancePage_AndNamesAreSentOnlyWhenSwitchedOn()
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "perf-emp-1", EmployeeNumber = "PERF-001", Name = "Performance Person", Role = "Technician" }, "test"));
        var usb = await _f.NewUsb();
        var day = new DateTime(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc);
        foreach (var (serial, fail) in new[] { ("PERFPAY001", (string)null), ("PERFPAY002", null), ("PERFPAY003", "battery") })
        {
            var doc = PlatformTestKit.Document(serial: serial, usb: usb.Id, completed: day, failTest: fail);
            doc.Operator.EmployeeId = "PERF-001";
            Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(doc))).Status);
        }
        string code = await Live("HR payload F", "PERFORMANCE", "staging", "https://hr-payload.example.test", "/api/reports");
        string tz = await Dashboard.TimeZoneAsync(c);
        var conn = await IntegrationStore.FindAsync(c, code);
        var (json, employees) = await PerformanceReporting.BuildAsync(c, conn, "DAILY", new DateOnly(2026, 11, 10), tz, Guid.NewGuid(), 1);
        var doc2 = LenientJson.ParseObject(json);
        Assert.Equal(PerformanceReporting.Schema, doc2["schema"]);
        var period = (Dictionary<string, object>)doc2["period"];
        Assert.Equal("2026-11-10", period["start"]); Assert.Equal("2026-11-10", period["end"]); Assert.Equal(tz, period["time_zone"]);

        // Every figure is the Performance page's own.
        var ranking = await EmployeePerformance.RankingAsync(c, new ReportPeriod("custom", new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 11)), tz);
        var mine = ranking.Single(r => r["emp_id"] as string == "perf-emp-1");
        var sent = ((List<object>)doc2["employees"]).Cast<Dictionary<string, object>>().Single(e => (string)e["employee_ref"] == "perf-emp-1");
        Assert.Equal("PERF-001", sent["employee_id"]);
        foreach (var k in new[] { "passed", "failed", "incomplete", "unique_laptops", "active_days" }) Assert.Equal(Convert.ToInt64(mine[k]), Convert.ToInt64(sent[k]));
        Assert.Equal(Convert.ToInt64(mine["inspections"]), Convert.ToInt64(sent["total_inspections"]));
        long p = Convert.ToInt64(mine["passed"]), f = Convert.ToInt64(mine["failed"]);
        Assert.Equal(Math.Round(100.0 * p / (p + f), 1), Convert.ToDouble(sent["pass_rate"]), 3);
        Assert.Equal(ranking.Sum(r => Convert.ToInt64(r["inspections"])),
            ((List<object>)doc2["employees"]).Cast<Dictionary<string, object>>().Sum(e => Convert.ToInt64(e["total_inspections"])) + Convert.ToInt64(doc2["unattributed_inspections"]));
        Assert.Equal(employees, ((List<object>)doc2["employees"]).Count);
        Assert.False(sent.ContainsKey("name")); Assert.False(sent.ContainsKey("departments")); Assert.DoesNotContain("Performance Person", json);

        Assert.Equal(403, (await IntegrationStore.SetReportingAsync(c, code, "DAILY", 0, true, true, PlainAdmin)).Status);
        Assert.Equal(200, (await IntegrationStore.SetReportingAsync(c, code, "OFF", 0, true, true, Boss)).Status);
        (json, _) = await PerformanceReporting.BuildAsync(c, await IntegrationStore.FindAsync(c, code), "DAILY", new DateOnly(2026, 11, 10), tz, Guid.NewGuid(), 1);
        Assert.Contains("\"name\":\"Performance Person\"", json); Assert.Contains("\"departments\":", json);
    }

    [Fact]
    public async Task PerformanceReports_AreQueuedOncePerPeriod_SentWithAnIdempotencyKey_AndRetriedWithinBounds()
    {
        string code = await Live("HR queue G", "PERFORMANCE", "production", "https://hr-queue.example.test", "/api/reports");
        var sys = new FakeSystems();
        await using var c = await _f.Db.OpenAsync();
        var day = new DateOnly(2026, 11, 3);

        Assert.Equal(403, (await PerformanceReporting.SendPeriodAsync(c, code, "WEEKLY", day, false, PlainAdmin)).Status);
        Assert.Equal("PERIOD_NOT_ENDED", (await PerformanceReporting.SendPeriodAsync(c, code, "MONTHLY", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)), false, Boss)).Body["error"]);
        var q = await PerformanceReporting.SendPeriodAsync(c, code, "WEEKLY", day, false, Boss);
        Assert.Equal(200, q.Status);
        Assert.Equal("ALREADY_QUEUED", (await PerformanceReporting.SendPeriodAsync(c, code, "WEEKLY", day.AddDays(2), true, Boss)).Body["error"]);   // same week, still waiting

        Assert.Equal(1, await PerformanceReporting.SendDueAsync(c, new HttpClient(sys), null, CancellationToken.None));
        var d = await _f.RowAsync("SELECT *, period_start::text AS period_start FROM performance_deliveries WHERE delivery_id = @i", ("i", Guid.Parse((string)q.Body["delivery_id"])));
        Assert.Equal("SUCCEEDED", d["state"]); Assert.Equal("2026-11-02", d["period_start"]);   // the week starts on Monday
        var seen = sys.Seen.Single();
        Assert.Equal("/api/reports", seen.Path); Assert.Equal(d["payload_json"], seen.Body);                                      // exactly the snapshot
        Assert.Equal(d["idempotency_key"], seen.Headers["Idempotency-Key"]); Assert.Equal(PerformanceReporting.Schema, seen.Headers["X-BBTech-Schema"]);

        // Once reported, only a deliberate correction sends it again: a new revision with its own key.
        Assert.Equal("ALREADY_REPORTED", (await PerformanceReporting.SendPeriodAsync(c, code, "WEEKLY", day, false, Boss)).Body["error"]);
        var again = await PerformanceReporting.SendPeriodAsync(c, code, "WEEKLY", day, true, Boss);
        Assert.Equal(2L, again.Body["revision"]);
        sys.Mode["hr-queue.example.test"] = "401";
        await PerformanceReporting.SendDueAsync(c, new HttpClient(sys), null, CancellationToken.None);
        var r2 = await _f.RowAsync("SELECT * FROM performance_deliveries WHERE delivery_id = @i", ("i", Guid.Parse((string)again.Body["delivery_id"])));
        Assert.Equal("RETRY_SCHEDULED", r2["state"]); Assert.NotEqual(d["idempotency_key"], r2["idempotency_key"]);
        Assert.Contains("did not accept the key", (string)r2["last_error"]);

        await PlatformSettings.SetAsync(c, PerformanceReporting.MaxAttemptsKey, "2", "test");
        await Sql.ExecAsync(c, null, "UPDATE performance_deliveries SET next_attempt_at = now() WHERE delivery_id = @i", ("i", Guid.Parse((string)again.Body["delivery_id"])));
        await PerformanceReporting.SendDueAsync(c, new HttpClient(sys), null, CancellationToken.None);
        Assert.Equal("FAILED", await _f.ScalarAsync<string>("SELECT state FROM performance_deliveries WHERE delivery_id = @i", ("i", Guid.Parse((string)again.Body["delivery_id"]))));
        await PlatformSettings.SetAsync(c, PerformanceReporting.MaxAttemptsKey, "10", "test");

        // A retry sends the same request again; "already received" (409) counts as delivered.
        Assert.Equal(200, (await PerformanceReporting.RetryAsync(c, Guid.Parse((string)again.Body["delivery_id"]), Boss)).Status);
        sys.Mode["hr-queue.example.test"] = "409";
        await PerformanceReporting.SendDueAsync(c, new HttpClient(sys), null, CancellationToken.None);
        Assert.Equal("SUCCEEDED", await _f.ScalarAsync<string>("SELECT state FROM performance_deliveries WHERE delivery_id = @i", ("i", Guid.Parse((string)again.Body["delivery_id"]))));
        Assert.Equal(new[] { "SUCCEEDED", "AUTH_FAILED", "AUTH_FAILED", "ALREADY_RECEIVED" },
            (await _f.RowsAsync("SELECT result FROM integration_attempts WHERE queue = 'PERFORMANCE' AND connection_code = @c ORDER BY attempt_id", ("c", code))).Select(r => (string)r["result"]));
    }

    [Theory]
    [InlineData("422", "FAILED", "REJECTED")]
    [InlineData("false200", "FAILED", "REJECTED")]
    [InlineData("503", "RETRY_SCHEDULED", "SERVER_ERROR")]
    [InlineData("refused", "RETRY_SCHEDULED", "NOT_DELIVERED")]
    [InlineData("timeout", "RETRY_SCHEDULED", "NO_ANSWER")]
    public async Task PerformanceAnswers_AreJudgedByWhatTheySay(string mode, string state, string result)
    {
        string code = await Live("HR answers " + mode, "PERFORMANCE", "test", "https://hr-" + mode + ".example.test", "/in");
        var sys = new FakeSystems(); sys.Mode["hr-" + mode + ".example.test"] = mode;
        await using var c = await _f.Db.OpenAsync();
        await Sql.ExecAsync(c, null, "UPDATE integrations SET timeout_seconds = 3 WHERE code = @c", ("c", code));
        var q = await PerformanceReporting.SendPeriodAsync(c, code, "DAILY", new DateOnly(2026, 10, 1), false, Boss);
        await PerformanceReporting.SendDueAsync(c, new HttpClient(sys), null, CancellationToken.None);
        var d = await _f.RowAsync("SELECT state, attempts FROM performance_deliveries WHERE delivery_id = @i", ("i", Guid.Parse((string)q.Body["delivery_id"])));
        Assert.Equal(state, d["state"]); Assert.Equal(1L, d["attempts"]);
        Assert.Equal(result, await _f.ScalarAsync<string>("SELECT result FROM integration_attempts WHERE item_ref = @i", ("i", (string)q.Body["delivery_id"])));
    }

    [Fact]
    public async Task TheSchedule_QueuesEachEndedPeriodOnce_FromWhenReportingStarted_AndNeverHistoryBySurprise()
    {
        string code = await Live("HR schedule H", "PERFORMANCE", "production", "https://hr-schedule.example.test", "/in");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.SetReportingAsync(c, code, "WEEKLY", 0, false, false, Boss)).Status);
        await PerformanceReporting.ScheduleAsync(c);                                              // first pass: reporting starts with the current week
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM performance_deliveries WHERE connection_code = @c", ("c", code)));
        var from = await _f.ScalarAsync<DateTime>("SELECT report_from FROM integrations WHERE code = @c", ("c", code));
        Assert.Equal(DayOfWeek.Monday, from.DayOfWeek);

        await Sql.ExecAsync(c, null, "UPDATE integrations SET report_from = report_from - 21 WHERE code = @c", ("c", code));   // as if switched on three weeks ago
        Assert.Equal(3, await PerformanceReporting.ScheduleAsync(c));
        Assert.Equal(0, await PerformanceReporting.ScheduleAsync(c));                              // never twice
        var weeks = (await _f.RowsAsync("SELECT period_start::text AS period_start, period_end::text AS period_end FROM performance_deliveries WHERE connection_code = @c ORDER BY 1", ("c", code))).ToList();
        Assert.Equal(3, weeks.Count);
        Assert.All(weeks, w => { var s0 = DateOnly.Parse((string)w["period_start"]); Assert.Equal(DayOfWeek.Monday, s0.DayOfWeek); Assert.Equal(s0.AddDays(7), DateOnly.Parse((string)w["period_end"])); });

        // A connection that is switched off is not scheduled; archiving waits for queued reports.
        Assert.Equal("IN_USE", (await IntegrationStore.ArchiveAsync(c, code, Boss)).Body["error"]);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, false, Boss)).Status);
        await Sql.ExecAsync(c, null, "UPDATE integrations SET report_from = report_from - 7 WHERE code = @c", ("c", code));
        Assert.Equal(0, await PerformanceReporting.ScheduleAsync(c));
    }

    [Fact]
    public async Task AConnectionThatWasNeverSaved_CannotBeUsed_AndSavingIsSeparateFromActivating()
    {
        await using var c = await _f.Db.OpenAsync();
        var usb = await _f.NewUsb();
        // A connection that was begun and never saved (left by the guided set-up of before 2.12, which is gone): complete in every other way, still unusable.
        string draft = (string)(await IntegrationStore.CreateAsync(c, "ITMS draft I", "ITMS", "staging", Boss, draft: true)).Body["code"];
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, draft, FakeSystems.Key, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, draft, "https://itms-draft.example.test", "staging", false, Boss)).Status);
        await Sql.ExecAsync(c, null, "UPDATE integrations SET last_test_ok = true WHERE code = @c", ("c", draft));
        Assert.Null((await IntegrationStore.FindAsync(c, draft))["saved_at"]);
        Assert.Equal("NOT_SAVED", (await IntegrationStore.SetEnabledAsync(c, draft, true, Boss)).Body["error"]);
        Assert.Equal(404, (await IntegrationStore.AssignAsync(c, usb.Id, draft, Boss)).Status);                                         // it cannot be given to a USB
        Assert.DoesNotContain(await ItmsConnections.AvailableAsync(c), r => (string)r["code"] == draft);

        // Saving (which tests at once) never switches a connection on, and a connection that is off cannot be given to a USB.
        var sys = new FakeSystems(); sys.Itms["itms-saved-i.example.test"] = new FakeItms();
        var saved = await ItmsConnections.SaveAsync(c, new HttpClient(sys), null, "ITMS saved I", "staging", "https://itms-saved-i.example.test", FakeSystems.Key, false, Boss);
        Assert.Equal(200, saved.Status); Assert.Equal(true, saved.Body["test_ok"]); Assert.Equal(false, saved.Body["enabled"]);
        string code = (string)saved.Body["code"];
        Assert.False((bool)(await IntegrationStore.FindAsync(c, code))["enabled"]);
        Assert.Equal("CONNECTION_DISABLED", (await IntegrationStore.AssignAsync(c, usb.Id, code, Boss)).Body["error"]);
        Assert.Empty(sys.Itms["itms-saved-i.example.test"].Stored);                                                                     // the test created nothing in ITMS
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, code, Boss)).Status);
    }

    // ------------------------------------------------------------------ the pages

    [Fact]
    public async Task EveryPage_Loads_ShowsNoKey_OnlyItmsConnectionsHaveAScreen_AndOnlyASuperAdminCanChangeAnything()
    {
        string hr = await Live("HR pages J", "PERFORMANCE", "staging", "https://hr-pages.example.test", "/api/reports");
        string itms = await Live("ITMS pages J", "ITMS", "staging", "https://itms-pages.example.test");
        var usb = await UsbOf(itms);
        string request = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.OK, (await usb.Http.Send(HttpMethod.Post, "/v2/itms/submissions", PlatformTestKit.Obj(("request_id", request), ("outcome", "RECEIVED"), ("serial_number", "PAGES-SN-1"), ("profile", itms)))).Status);
        await using (var c = await _f.Db.OpenAsync())
        {
            await DashboardAuth.SetPasswordAsync(c, "touhidul", "a long test password 1", "test");
            Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "plat-viewer", EmployeeNumber = "PLAT-VIEWER", Name = "Plat Viewer", Role = "Admin" }, "test"));
            await DashboardAuth.SetPasswordAsync(c, "plat-viewer", "a long test password 1", "test");
        }
        async Task<HttpClient> SignIn(string user)
        {
            var b = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = "a long test password 1" }));
            return b;
        }
        var boss = await SignIn("touhidul");
        string[] pages = { "/dashboard/connect", "/dashboard/connect/new", "/dashboard/connect/" + itms, "/dashboard/connect/" + hr, "/dashboard/connect/no-such-connection",
            "/dashboard/itms", "/dashboard/itms?connection=" + itms, "/dashboard/itms?outcome=received&usb=" + usb.Id, "/dashboard/usbs", "/dashboard/usbs/" + usb.Id };
        foreach (string page in pages)
        {
            var r = await boss.GetAsync(page);
            Assert.True(r.StatusCode == HttpStatusCode.OK, page + " " + r.StatusCode);
            string html = await r.Content.ReadAsStringAsync();
            Assert.DoesNotContain(FakeSystems.Key, html); Assert.DoesNotContain("dp1:", html); Assert.DoesNotContain(" style=", html);
        }
        string list = await boss.GetStringAsync("/dashboard/connect");
        Assert.Contains("ITMS pages J", list); Assert.Contains("https://itms-pages.example.test", list); Assert.Contains("1 USB assigned", list);
        string detail = await boss.GetStringAsync("/dashboard/connect/" + itms);
        Assert.Contains("<h3>USBs that send here</h3>", detail); Assert.Contains(usb.Id, detail); Assert.Contains("PAGES-SN-1", detail); Assert.Contains("1 received by ITMS", detail);
        string sent = await boss.GetStringAsync("/dashboard/itms?connection=" + itms);
        Assert.Contains("<h2>Submissions</h2>", sent); Assert.Contains("PAGES-SN-1", sent); Assert.Contains("ITMS pages J", sent); Assert.Contains("env-staging", sent);

        // 2.12.0: a connection that is not ITMS has no screen: not in the list, no page of its own, and nothing left of the
        // screens for reporting, routing, the delivery queues and the guided set-up.
        Assert.DoesNotContain("HR pages J", list); Assert.DoesNotContain("hr-pages.example.test", list);
        string gone = await boss.GetStringAsync("/dashboard/connect/" + hr);
        Assert.Contains("This connection does not exist or was removed.", gone); Assert.DoesNotContain("hr-pages.example.test", gone); Assert.DoesNotContain("name=\"secret\"", gone);
        foreach (string removed in new[] { "/dashboard/connect/" + hr + "/activity", "/dashboard/connect/" + hr + "/auth", "/dashboard/connect/" + itms + "/activity",
            "/dashboard/connect/queue/itms", "/dashboard/connect/queue/performance", "/dashboard/connect/queue/performance/" + Guid.NewGuid() + "/cancel" })
        {
            var r = await boss.GetAsync(removed);
            Assert.True(r.StatusCode == HttpStatusCode.NotFound, removed + " " + r.StatusCode);
        }
        string bcsrf = Regex.Match(detail, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", bcsrf);
        foreach (string post in new[] { "/dashboard/connect/" + hr + "/disable", "/dashboard/connect/" + hr + "/enable", "/dashboard/connect/" + hr + "/test", "/dashboard/connect/" + hr + "/remove", "/dashboard/connect/" + hr,
            "/dashboard/connect/" + hr + "/report-now", "/dashboard/connect/" + hr + "/reporting", "/dashboard/connect/" + hr + "/backup", "/dashboard/connect/" + itms + "/backup", "/dashboard/connect/" + itms + "/default", "/dashboard/connect/" + hr + "/auth" })
        {
            // Even the Super Admin changes nothing about it from a page: refused in plain words, or no such form at all.
            var r = await boss.PostAsync(post, new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = bcsrf, ["name"] = "HR pages J", ["environment"] = "staging", ["base_url"] = "https://hr-pages-2.example.test",
                ["secret"] = "", ["backup"] = itms, ["period"] = "DAILY", ["day"] = "2026-09-02", ["period_kind"] = "DAILY" }));
            Assert.True(r.StatusCode == HttpStatusCode.NotFound || (r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("ok=0")), post + " " + r.StatusCode + " " + r.Headers.Location);
        }
        var hrRow = await _f.RowAsync("SELECT enabled, base_url, archived_at, secret <> '' AS has_key, report_period, backup_code FROM integrations WHERE code = @c", ("c", hr));
        Assert.True((bool)hrRow["enabled"]); Assert.Equal("https://hr-pages.example.test", hrRow["base_url"]); Assert.Null(hrRow["archived_at"]); Assert.True((bool)hrRow["has_key"]); Assert.Equal("OFF", hrRow["report_period"]); Assert.Null(hrRow["backup_code"]);
        Assert.Equal(DBNull.Value, await _f.ScalarAsync<object>("SELECT backup_code FROM integrations WHERE code = @c", ("c", itms)));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM performance_deliveries WHERE connection_code = @c", ("c", hr)));

        // An Admin who is not a Super Admin can read the pages, and every change is refused on the server.
        var viewer = await SignIn("plat-viewer");
        // 2.15.2: they do not see API Connections at all; every change stays refused on the server.
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/dashboard/connect")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/dashboard/connect/" + itms)).StatusCode);
        string seen = await viewer.GetStringAsync("/dashboard/account");
        Assert.DoesNotContain("ITMS pages J", await (await viewer.GetAsync("/dashboard/connect")).Content.ReadAsStringAsync()); Assert.DoesNotContain("href=\"/dashboard/connect\"", seen);
        string vcsrf = Regex.Match(seen, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        if (vcsrf.Length == 0) vcsrf = Regex.Match(await viewer.GetStringAsync("/dashboard/account"), "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", vcsrf);
        long usbs = await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices");
        string[] refusedPosts = { "/dashboard/connect/" + itms + "/disable", "/dashboard/connect/" + itms + "/remove", "/dashboard/connect/" + itms + "/test", "/dashboard/connect/" + itms, "/dashboard/connect/new",
            "/dashboard/connect/" + hr + "/disable", "/dashboard/usbs", "/dashboard/usbs/" + usb.Id + "/itms", "/dashboard/usbs/" + usb.Id + "/status" };
        foreach (string post in refusedPosts)
        {
            var r = await viewer.PostAsync(post, new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = vcsrf, ["reason"] = "not mine", ["name"] = "Viewer ITMS", ["environment"] = "staging",
                ["base_url"] = "https://viewer-pages.example.test", ["secret"] = FakeSystems.Key, ["label"] = "Viewer USB", ["connection"] = "", ["status"] = "SUSPENDED" }));
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, post + " " + r.StatusCode);
        }
        Assert.Equal((long)refusedPosts.Length, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'FORBIDDEN_CHANGE' AND actor_user_id = 'plat-viewer'"));
        Assert.True((bool)(await _f.RowAsync("SELECT enabled FROM integrations WHERE code = @c", ("c", hr)))["enabled"]);
        Assert.Equal("ITMS pages J/https://itms-pages.example.test/true", await _f.ScalarAsync<string>("SELECT name || '/' || base_url || '/' || enabled FROM integrations WHERE code = @c AND archived_at IS NULL", ("c", itms)));
        Assert.Equal(itms + "/ACTIVE", await _f.ScalarAsync<string>("SELECT integration_code || '/' || status FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));
        Assert.Equal(usbs, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_devices"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE name = 'Viewer ITMS'"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE (old_value || new_value || details || target) LIKE '%' || @k || '%'", ("k", FakeSystems.Key)));
    }
}
