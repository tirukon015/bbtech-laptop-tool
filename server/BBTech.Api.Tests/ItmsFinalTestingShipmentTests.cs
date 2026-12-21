using System.Net;
using System.Text.Json;
using BBTech.Api;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.15.0: Final Testing and shipment are recorded in ITMS (the Laptop Tool sends them there itself). The Hub only
/// reads four optional fields from the stage answer it already asks for and shows them beside the stage. A field
/// ITMS does not send, or a word the Hub does not know, is "not reported": never guessed, never a reason to fail.
/// </summary>
public sealed class ItmsFinalTestingShipmentTests : IClassFixture<ApiFixture>
{
    private const string Key = "test-only-final-key-0123456789ffff", Password = "a long test password 1";
    private readonly ApiFixture _f;
    public ItmsFinalTestingShipmentTests(ApiFixture f) { _f = f; }
    private static readonly ServerUser Boss = new() { UserId = "touhidul", Name = "Touhidul", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    /// <summary>An ITMS website that answers each request with the stage and whatever extra fields the test gives it.</summary>
    private sealed class FinalItms : HttpMessageHandler
    {
        public readonly Dictionary<string, (string Stage, Dictionary<string, object> Extra)> Known = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Asked = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.AbsolutePath == "/api/devices/requests")   // the connection test
                return new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{}") };
            Assert.Equal(ItmsStatusSync.Path, request.RequestUri.AbsolutePath);
            lock (Asked) Asked.Add(body);
            var statuses = JsonDocument.Parse(body).RootElement.GetProperty("request_ids").EnumerateArray().Select(e => e.GetString()).Select(id =>
            {
                if (!Known.TryGetValue(id, out var k)) return new Dictionary<string, object> { ["request_id"] = id, ["received"] = false };
                var s = new Dictionary<string, object> { ["request_id"] = id, ["received"] = true, ["stage"] = k.Stage, ["channel"] = "FC", ["final_check_known"] = true, ["updated_at"] = "2026-12-21T02:00:00Z" };
                foreach (var kv in k.Extra ?? new()) s[kv.Key] = kv.Value;
                return s;
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object> { ["success"] = true, ["statuses"] = statuses })) };
        }
    }

    private async Task<string> Connection(FinalItms itms, string name)
    {
        await using var c = await _f.Db.OpenAsync();
        var r = await ItmsConnections.SaveAsync(c, new HttpClient(itms), null, name, "test", "https://final-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".example.test", Key, false, Boss);
        Assert.Equal(200, r.Status);
        string code = (string)r.Body["code"];
        Assert.Equal(200, (await IntegrationStore.SetEnabledAsync(c, code, true, Boss)).Status);
        return code;
    }

    private async Task<Guid> Sent(string usb, string connection, string serial)
    {
        var id = Guid.NewGuid();
        await _f.ExecAsync(@"INSERT INTO itms_submissions (registration_id, request_id, outcome, serial_number, integration_code, environment)
                             VALUES (@u, @q, 'RECEIVED', @s, @c, 'test')", ("u", usb), ("q", id), ("s", serial), ("c", connection));
        return id;
    }

    private async Task Run(FinalItms itms)
    {
        await using var c = await _f.Db.OpenAsync();
        await ItmsStatusSync.RunAsync(c, new HttpClient(itms), NullLogger.Instance, TimeSpan.Zero, CancellationToken.None);
    }

    private Task<Dictionary<string, object>> Row(Guid id) =>
        _f.RowAsync(@"SELECT itms_stage, itms_stage_error, itms_final_testing_status, itms_final_tested_at, itms_shipment_status, itms_shipped_at, itms_reported_at
                      FROM itms_submissions WHERE request_id = @q", ("q", id));

    private static Dictionary<string, object> Fields(object finalTesting, object testedAt, object shipment, object shippedAt) =>
        new() { ["final_testing_status"] = finalTesting, ["final_tested_at"] = testedAt, ["shipment_status"] = shipment, ["shipped_at"] = shippedAt };

    private async Task<HttpClient> SignedIn()
    {
        await using (var c = await _f.Db.OpenAsync()) await DashboardAuth.SetPasswordAsync(c, "touhidul", Password, "test");
        var b = _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = "touhidul", ["password"] = Password }));
        return b;
    }

    [Fact]
    public async Task FinalTestingAndShipment_AreStoredExactlyAsItmsReportsThem_AndShownAsReportedByItms()
    {
        var itms = new FinalItms();
        string code = await Connection(itms, "Final one");
        var usb = await _f.NewUsb("final-usb-1");
        var shipped = await Sent(usb.Id, code, "SN-FT-1");
        var waiting = await Sent(usb.Id, code, "SN-FT-2");
        var arrived = await Sent(usb.Id, code, "SN-FT-3");
        itms.Known[shipped.ToString()] = ("DELIVERED", Fields("approved", "2026-12-20T09:30:00Z", "shipped", "2026-12-21T04:15:00Z"));
        itms.Known[waiting.ToString()] = ("PENDING_FINAL_QC", Fields("pending_final_qc", null, "not_shipped", null));
        itms.Known[arrived.ToString()] = ("DELIVERED", Fields("approved", "2026-12-19T09:30:00Z", "delivered", "2026-12-19T12:00:00Z"));

        await Run(itms);

        var s = await Row(shipped);
        Assert.Equal("DELIVERED", s["itms_stage"]);                              // the stored stage word does not change
        Assert.Equal("approved", s["itms_final_testing_status"]); Assert.StartsWith("2026-12-20T09:30:00", (string)s["itms_final_tested_at"]);
        Assert.Equal("shipped", s["itms_shipment_status"]); Assert.StartsWith("2026-12-21T04:15:00", (string)s["itms_shipped_at"]);
        Assert.NotNull(s["itms_reported_at"]);                                   // when the Hub got this answer
        var w = await Row(waiting);
        Assert.Equal("pending_final_qc", w["itms_final_testing_status"]); Assert.Null(w["itms_final_tested_at"]);
        Assert.Equal("not_shipped", w["itms_shipment_status"]); Assert.Null(w["itms_shipped_at"]);
        Assert.Equal("delivered", (await Row(arrived))["itms_shipment_status"]);

        // The Hub only asked; it sent nothing about Final Testing or shipment to ITMS.
        Assert.All(itms.Asked, body => Assert.Equal(new[] { "request_ids" }, JsonDocument.Parse(body).RootElement.EnumerateObject().Select(p => p.Name).ToArray()));

        var b = await SignedIn();
        string list = await b.GetStringAsync("/dashboard/itms?connection=" + Uri.EscapeDataString(code));
        foreach (string column in new[] { "Stage in ITMS", "Final Testing in ITMS", "Shipment in ITMS", "ITMS last answered" }) Assert.Contains(">" + column + "</th>", list);
        Assert.Contains("Sold <span class=\"muted\">FC</span>", list);           // ITMS's DELIVERED means sold, and is called that
        Assert.DoesNotContain("Delivered <span class=\"muted\">FC</span>", list);
        Assert.Contains("Approved <span class=\"muted\">tested ", list);
        Assert.Contains("Shipped <span class=\"muted\">on ", list);
        Assert.Contains("Delivered <span class=\"muted\">shipped ", list);
        Assert.Contains("<td>Not shipped</td>", list);
        Assert.Contains("<td>Pending Final QC</td>", list);
        Assert.Contains("They are recorded in ITMS only. Nothing in the Hub changes them", list);
        Assert.DoesNotContain("\u2014", list); Assert.DoesNotContain("\u2013", list);   // no long dashes in the page
        // Nothing on the page changes what ITMS reported: the only forms are the filter and signing out.
        Assert.DoesNotContain("shipment", string.Join(" ", System.Text.RegularExpressions.Regex.Matches(list, "<form[^>]*>").Select(m => m.Value)).ToLowerInvariant());

        string home = await b.GetStringAsync("/dashboard");
        Assert.Contains("<span>Sold</span>", home);
        Assert.Matches("ITMS last answered [0-9]{1,2} [A-Z][a-z]{2} 20[0-9]{2}, [0-9:]{5}\\. ", home);   // when the Hub last got an answer
        Assert.Contains("Final Testing reported by ITMS: ", home);
        Assert.Contains("Shipment reported by ITMS: ", home);
        Assert.Matches("[1-9][0-9,]* shipped, [1-9][0-9,]* delivered, [1-9][0-9,]* not shipped", home);
    }

    [Fact]
    public async Task AnOlderItms_ThatSendsNoneOfTheNewFields_StillWorks_AndTheyAreShownAsNotReported()
    {
        var itms = new FinalItms();
        string code = await Connection(itms, "Final two");
        var usb = await _f.NewUsb("final-usb-2");
        var a = await Sent(usb.Id, code, "SN-OLD-1");
        var nulls = await Sent(usb.Id, code, "SN-OLD-2");
        itms.Known[a.ToString()] = ("ECOMMERCE", null);                          // the 2.12.2 answer, unchanged
        itms.Known[nulls.ToString()] = ("QC", Fields(null, null, null, null));   // the fields are there but empty

        await Run(itms);

        foreach (var (id, stage) in new[] { (a, "ECOMMERCE"), (nulls, "QC") })
        {
            var r = await Row(id);
            Assert.Equal(stage, r["itms_stage"]); Assert.Equal("", r["itms_stage_error"]);
            Assert.Null(r["itms_final_testing_status"]); Assert.Null(r["itms_final_tested_at"]);
            Assert.Null(r["itms_shipment_status"]); Assert.Null(r["itms_shipped_at"]);   // not known, not "not shipped"
            Assert.NotNull(r["itms_reported_at"]);
        }
        string list = await (await SignedIn()).GetStringAsync("/dashboard/itms?connection=" + Uri.EscapeDataString(code));
        Assert.Contains("E-commerce <span class=\"muted\">FC</span>", list);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(list, "<td><span class=\"muted\">Not reported by ITMS</span></td>").Count);   // two laptops, two columns
        Assert.DoesNotContain("<td>Not shipped</td>", list);
    }

    [Fact]
    public async Task UnknownWordsAndWrongShapes_AreLeftOut_AndNeverBreakTheStageCheck()
    {
        var itms = new FinalItms();
        string code = await Connection(itms, "Final three");
        var usb = await _f.NewUsb("final-usb-3");
        var words = await Sent(usb.Id, code, "SN-ODD-1");
        var shapes = await Sent(usb.Id, code, "SN-ODD-2");
        var mixed = await Sent(usb.Id, code, "SN-ODD-3");
        itms.Known[words.ToString()] = ("QC", Fields("almost_done", "last tuesday", "in_transit", "soon"));
        itms.Known[shapes.ToString()] = ("QC", Fields(7, true, new[] { "shipped" }, new Dictionary<string, object> { ["at"] = "2026-12-21T04:15:00Z" }));
        itms.Known[mixed.ToString()] = ("QC", Fields(" Approved ", "2026-12-20T09:30:00Z", "RETURNED", "2026-12-21T04:15:00Z"));

        await Run(itms);

        foreach (var id in new[] { words, shapes })
        {
            var r = await Row(id);
            Assert.Equal("QC", r["itms_stage"]); Assert.Equal("", r["itms_stage_error"]);   // the stage is still taken
            Assert.Null(r["itms_final_testing_status"]); Assert.Null(r["itms_final_tested_at"]);
            Assert.Null(r["itms_shipment_status"]); Assert.Null(r["itms_shipped_at"]);
        }
        var m = await Row(mixed);
        Assert.Equal("approved", m["itms_final_testing_status"]);                // a known word, whatever its case or spacing
        Assert.Null(m["itms_shipment_status"]);                                  // an unknown word is not stored and not turned into a known one
        Assert.NotNull(m["itms_shipped_at"]);                                    // the time ITMS gave is kept as given

        // The same through the reader alone.
        var parsed = ItmsStatusSync.Parse("{\"statuses\":[{\"request_id\":\"a\",\"received\":true,\"stage\":\"QC\",\"final_testing_status\":\"failed\",\"shipment_status\":\"lost\"},{\"request_id\":\"b\",\"received\":true,\"stage\":\"QC\"}]}");
        Assert.Equal("failed", parsed["a"].FinalTesting); Assert.Null(parsed["a"].Shipment); Assert.Null(parsed["a"].ShippedAt);
        Assert.Null(parsed["b"].FinalTesting); Assert.Null(parsed["b"].Shipment);
        Assert.Equal("Not reported by ITMS", ItmsStatusSync.ShipmentLabel(null)); Assert.Equal("Not reported by ITMS", ItmsStatusSync.FinalTestingLabel("almost_done"));
    }

    [Fact]
    public async Task ASoldLaptop_IsStillAskedAbout_UntilItmsReportsItDelivered_AndAFieldItmsStopsSendingIsNoLongerShown()
    {
        var itms = new FinalItms();
        string code = await Connection(itms, "Final four");
        var usb = await _f.NewUsb("final-usb-4");
        var sold = await Sent(usb.Id, code, "SN-SOLD-1");
        var soldOldItms = await Sent(usb.Id, code, "SN-SOLD-2");
        itms.Known[sold.ToString()] = ("DELIVERED", Fields("approved", "2026-12-20T09:30:00Z", "not_shipped", null));
        itms.Known[soldOldItms.ToString()] = ("DELIVERED", null);
        await Run(itms);
        Assert.Equal("not_shipped", (await Row(sold))["itms_shipment_status"]);

        // Sold, then shipped: the Hub learns it because it keeps asking about a sold laptop whose shipment is open.
        itms.Known[sold.ToString()] = ("DELIVERED", Fields("approved", "2026-12-20T09:30:00Z", "shipped", "2026-12-22T03:00:00Z"));
        itms.Asked.Clear();
        await Run(itms);
        Assert.Contains(itms.Asked, body => body.Contains(sold.ToString()));
        Assert.DoesNotContain(itms.Asked, body => body.Contains(soldOldItms.ToString()));   // an ITMS that reports no shipment is not asked every time (once a day)
        var r = await Row(sold);
        Assert.Equal("shipped", r["itms_shipment_status"]); Assert.StartsWith("2026-12-22T03:00:00", (string)r["itms_shipped_at"]);

        // An answer without the fields replaces the earlier one: the Hub shows what ITMS says now, not what it said before.
        itms.Known[sold.ToString()] = ("DELIVERED", null);
        await Run(itms);
        r = await Row(sold);
        Assert.Equal("DELIVERED", r["itms_stage"]); Assert.Null(r["itms_shipment_status"]); Assert.Null(r["itms_shipped_at"]); Assert.Null(r["itms_final_testing_status"]);

        // Delivered ends it.
        await _f.ExecAsync("UPDATE itms_submissions SET itms_shipment_status = 'delivered' WHERE request_id = @q", ("q", sold));
        itms.Asked.Clear();
        await Run(itms);
        Assert.DoesNotContain(itms.Asked, body => body.Contains(sold.ToString()));
    }

    [Fact]
    public async Task Migration031_IsAdditive_AndItsRollbackRemovesOnlyWhatItAdded()
    {
        string up = File.ReadAllText(Path.Combine(RepoRoot(), "server", "BBTech.Api", "Migrations", "031_itms_final_testing_shipment.sql"));
        string down = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "inspection-hub", "rollback", "031_itms_final_testing_shipment.down.sql"));
        var itms = new FinalItms();
        string code = await Connection(itms, "Final five");
        var usb = await _f.NewUsb("final-usb-5");
        var a = await Sent(usb.Id, code, "SN-M31-1");
        itms.Known[a.ToString()] = ("QC", Fields("approved", null, "shipped", "2026-12-21T04:15:00Z"));
        await Run(itms);
        Task<long> Columns() => _f.ScalarAsync<long>(@"SELECT count(*) FROM information_schema.columns WHERE table_name = 'itms_submissions'
            AND column_name IN ('itms_final_testing_status', 'itms_final_tested_at', 'itms_shipment_status', 'itms_shipped_at', 'itms_reported_at')");
        Assert.Equal(5L, await Columns());
        Assert.Equal(0L, await _f.ScalarAsync<long>(@"SELECT count(*) FROM information_schema.columns WHERE table_name = 'itms_submissions' AND is_nullable = 'NO'
            AND column_name IN ('itms_final_testing_status', 'itms_final_tested_at', 'itms_shipment_status', 'itms_shipped_at', 'itms_reported_at')"));

        await _f.ExecAsync(down);
        try
        {
            Assert.Equal(0L, await Columns());
            Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM schema_migrations WHERE name = '031_itms_final_testing_shipment.sql'"));
            var kept = await _f.RowAsync("SELECT outcome, itms_stage, itms_channel FROM itms_submissions WHERE request_id = @q", ("q", a));
            Assert.Equal("RECEIVED", kept["outcome"]); Assert.Equal("QC", kept["itms_stage"]); Assert.Equal("FC", kept["itms_channel"]);   // the submission and its stage stay
        }
        finally
        {
            await _f.ExecAsync(up);
            await _f.ExecAsync("INSERT INTO schema_migrations (name) VALUES ('031_itms_final_testing_shipment.sql')");
        }
        Assert.Equal(5L, await Columns());
        var again = await Row(a);
        Assert.Null(again["itms_shipment_status"]);                              // nothing is made up for what was removed
        Assert.NotNull(again["itms_reported_at"]);                               // the time of the answer that gave the stage is filled from the last check
        await _f.ExecAsync(up);                                                  // running it twice changes nothing
        Assert.Equal(5L, await Columns());
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "BBTechLaptopTool.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Repository root not found.");
    }
}
