using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.10.0 regression: a Super Admin granted BBT-USB-0007 the ITMS permission and the Laptop Tool still said "Sending to
/// ITMS is switched off in the Inspection Hub". The permission had been saved; the ITMS connection had no address and no
/// key, and the Hub reported that as "switched off". The permission (a decision about one USB) and the readiness to send
/// (the connection, its test, its switch and the way of sending) are now reported apart, with the one thing to fix first.
/// 2.12.0: the permission is the USB's own ITMS website (usb_devices.integration_code), assigned by a Super Admin, and
/// only a connection that is switched on can be assigned. A USB whose connection is unfinished is therefore reached here
/// by assigning first and then changing the connection.
/// Every key here is a made-up test value; nothing reaches a real ITMS.
/// </summary>
[Collection("itms-integration")]
public sealed class ItmsReadinessTests : IClassFixture<ApiFixture>
{
    private const string TestKey = "test-only-itms-key-readiness-4242";
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ItmsReadinessTests(ApiFixture f) { _f = f; }

    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    private sealed class Answer : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{}") });
        }
    }

    private static async Task<Dictionary<string, object>> Permission(HttpClient usb)
    {
        var (status, body) = await usb.Send(HttpMethod.Get, "/v2/itms/permission");
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private static void Is(Dictionary<string, object> p, string reason, string permission, string status, string text)
    {
        Assert.Equal(reason, p["reason"]); Assert.Equal(permission, p["permission"]); Assert.Equal(status, p["status"]); Assert.Equal(text, p["status_text"]);
        Assert.Equal(reason.Length == 0, p["allowed"]);
    }

    /// <summary>The 'itms' connection finished, tested and switched on, so that a USB can be given it.</summary>
    private async Task ReadyConnection()
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", TestKey, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", new HttpClient(new Answer()), Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Status);
        await IntegrationStore.SetPathAsync(c, IntegrationStore.Direct, Boss);
    }

    /// <summary>
    /// Exactly the production state of 2026-12-19: the ITMS connection without an address or a key, switched off. No
    /// function of 2.12.0 takes the address or the key away from a connection that USBs use, so it is written directly.
    /// </summary>
    private Task UnfinishedConnection() =>
        _f.ExecAsync("UPDATE integrations SET secret = '', secret_hint = '', base_url = '', enabled = false, last_test_ok = NULL, last_test_at = NULL WHERE code = 'itms'");

    [Fact]
    public async Task TheReportedCase_AnAssignedUsb_IsToldTheConnectionIsNotFinished_NotThatSendingIsSwitchedOff()
    {
        await ReadyConnection();
        var usb = await _f.NewUsb("Readiness 0007");
        await using var c = await _f.Db.OpenAsync();
        // A connection that is ready is nobody's by default: this USB has none of its own, so it may not send.
        Is(await Permission(usb.Http), "NOT_PERMITTED", "NOT_AUTHORISED", "NOT_AUTHORISED", "ITMS submission not enabled");

        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
        Assert.True(await _f.ScalarAsync<bool>("SELECT itms_submit AND integration_code = 'itms' FROM usb_devices WHERE registration_id = @r", ("r", usb.Id)));   // saved
        await UnfinishedConnection();

        var p = await Permission(usb.Http);
        Is(p, "NOT_CONFIGURED", "AUTHORISED", "CONNECTION_NOT_CONFIGURED", "Connection not configured");
        Assert.DoesNotContain("switched off", (string)p["message"]);
        Assert.Contains("not finished", (string)p["message"]); Assert.Contains("address or key is missing", (string)p["message"]);
        // The heartbeat (how a Laptop Tool learns it at every sync) says the same, and so does the credential refusal.
        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal("CONNECTION_NOT_CONFIGURED", ((Dictionary<string, object>)beat["itms"])["status"]);
        var (refused, body) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.Forbidden, refused); Assert.Equal("ITMS_NOT_CONFIGURED", body["error"]);
        Assert.DoesNotContain("api_key", body.Keys);
    }

    [Fact]
    public async Task EveryStatus_InTheOrderAnAdministratorFixesIt_EndsInReadyToSend()
    {
        await ReadyConnection();
        var usb = await _f.NewUsb("Readiness walk");
        await using var c = await _f.Db.OpenAsync();
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "itms", Boss)).Status);
        await UnfinishedConnection();
        Assert.Equal("CONNECTION_NOT_CONFIGURED", (await Permission(usb.Http))["status"]);

        // Address and key entered: not yet tested, so the next step is the test (activation needs a passing one).
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, "itms", TestKey, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, Boss)).Status);
        Is(await Permission(usb.Http), "TEST_REQUIRED", "AUTHORISED", "CONNECTION_TEST_REQUIRED", "Connection test required");

        // Tested: the last step is switching it on.
        var answer = new Answer();
        Assert.Equal(200, (await IntegrationStore.TestAsync(c, "itms", new HttpClient(answer), Boss)).Status);
        Is(await Permission(usb.Http), "INTEGRATION_DISABLED", "AUTHORISED", "CONNECTION_INACTIVE", "Connection switched off");
        Assert.Contains("switched off", (string)(await Permission(usb.Http))["message"]);   // now true, and said only now

        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, "itms", true, Boss)).Status);
        var ready = await Permission(usb.Http);
        Is(ready, "", "AUTHORISED", "READY", "Ready to send");
        Assert.NotEqual("", ready["sha256"]);
        var (ok, cred) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential");
        Assert.Equal(HttpStatusCode.OK, ok); Assert.Equal(TestKey, cred["api_key"]);

        // The way of sending set to the Hub relay: assigned still, but this program does not send.
        Assert.Equal(200, (await IntegrationStore.SetPathAsync(c, "RELAY", Boss)).Status);
        try { Is(await Permission(usb.Http), "PATH_RELAY", "AUTHORISED", "SENDING_DISABLED", "Sending disabled"); }
        finally { await IntegrationStore.SetPathAsync(c, IntegrationStore.Direct, Boss); }

        // A suspended USB is suspended, whatever its ITMS website; the assignment itself is kept for when it returns.
        // (The API refuses a suspended USB outright; the heartbeat still tells it why, so it drops its copy.)
        await _f.ExecAsync("UPDATE usb_devices SET status = 'SUSPENDED' WHERE registration_id = @r", ("r", usb.Id));
        var (_, beat) = await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Is((Dictionary<string, object>)beat["itms"], "USB_NOT_ACTIVE", "SUSPENDED", "SUSPENDED", "Suspended");
        await _f.ExecAsync("UPDATE usb_devices SET status = 'ACTIVE' WHERE registration_id = @r", ("r", usb.Id));
        Is(await Permission(usb.Http), "", "AUTHORISED", "READY", "Ready to send");

        // The ITMS website taken away: not assigned again, at once, although the connection itself is still ready.
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, usb.Id, "", Boss)).Status);
        Is(await Permission(usb.Http), "NOT_PERMITTED", "NOT_AUTHORISED", "NOT_AUTHORISED", "ITMS submission not enabled");
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, "/v2/itms/credential")).Status);
        Assert.Equal(1, answer.Calls);   // only the administrator's test reached the (fake) ITMS
    }

    [Fact]
    public async Task TheList_ThePage_AndTheLaptop_AlwaysAgree_AndTheListUsesOneQuery()
    {
        await ReadyConnection();
        await using var c = await _f.Db.OpenAsync();
        var a = await _f.NewUsb("Agree A"); var b = await _f.NewUsb("Agree B");
        Assert.Equal(200, (await IntegrationStore.AssignAsync(c, a.Id, "itms", Boss)).Status);
        await UnfinishedConnection();
        var all = await ItmsPermission.ReadinessAllAsync(c);
        foreach (var u in new[] { a, b })
        {
            var p = await Permission(u.Http);
            Assert.Equal(p["reason"], all[u.Id].Reason);
            Assert.Equal(p["reason"], (await ItmsPermission.ReadinessAsync(c, u.Id)).Reason);
        }
        Assert.Equal("NOT_CONFIGURED", all[a.Id].Reason); Assert.Equal("NOT_PERMITTED", all[b.Id].Reason);
        Assert.Equal("itms", all[a.Id].Connection["code"]); Assert.Null(all[b.Id].Connection);   // nothing is resolved for a USB without its own
    }

    [Fact]
    public async Task TheHub_SaysAfterAssigning_WhatIsStillMissing_AndShowsItOnTheListAndPage()
    {
        await ReadyConnection();
        // Switched on, but its key is gone (as after a restore without the encryption keys). No function of 2.12.0 leaves
        // a connection in this state, so it is written directly. It can still be chosen, and the Hub says what is missing.
        await _f.ExecAsync("UPDATE integrations SET secret = '', secret_hint = '' WHERE code = 'itms'");
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var br = _f.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await br.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        var usb = await _f.NewUsb("Grant message");
        string page = await br.GetStringAsync("/dashboard/usbs/" + usb.Id);
        string csrf = Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        var r = await br.PostAsync("/dashboard/usbs/" + usb.Id + "/itms", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = csrf, ["connection"] = "itms" }));
        string to = Uri.UnescapeDataString(r.Headers.Location!.OriginalString).Replace('+', ' ');
        Assert.Contains("ok=1", to); Assert.Contains("this USB now sends to", to); Assert.Contains("Not ready to send yet", to); Assert.Contains("address or key is missing", to);

        page = await br.GetStringAsync("/dashboard/usbs/" + usb.Id);
        Assert.Contains("<h3 id=\"itms\">ITMS submission</h3>", page); Assert.Contains("Connection not configured", page);
        Assert.Contains("href=\"/dashboard/connect/itms\"", page);   // straight to where it is fixed
        Assert.Contains(">Open the connection</a>", page);
        string list = await br.GetStringAsync("/dashboard/usbs?itms=attention");
        Assert.Contains(usb.Id, list); Assert.Contains("Connection not configured</span>", list);
        Assert.DoesNotContain(usb.Id, await br.GetStringAsync("/dashboard/usbs?itms=not"));
        Assert.DoesNotContain(usb.Id, await br.GetStringAsync("/dashboard/usbs?itms=ready"));
        var (_, p) = await usb.Http.Send(HttpMethod.Get, "/v2/itms/permission");
        Is(p, "NOT_CONFIGURED", "AUTHORISED", "CONNECTION_NOT_CONFIGURED", "Connection not configured");   // and the Laptop Tool is told the same
    }
}
