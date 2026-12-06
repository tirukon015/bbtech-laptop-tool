using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

public sealed class UsbEnrollmentTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public UsbEnrollmentTests(ApiFixture f) { _f = f; }

    private HttpClient Admin() => _f.Client(_f.AdminKey, "touhidul");

    private async Task<string> NewCode(string usbId, int minutes = 0)
    {
        var (status, body) = await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usbId + "/enrollment", minutes == 0 ? "{}" : PlatformTestKit.Obj(("minutes", (long)minutes)));
        Assert.Equal(HttpStatusCode.OK, status);
        return (string)body["code"];
    }

    private Task<EnrollmentResult> Redeem(string code) =>
        PlatformSyncClient.EnrollAsync(_f.Factory.Server.BaseAddress.ToString().Replace("https:", "http:"), code, "2.0.0", _f.Client());

    [Fact]
    public async Task ACode_GivesTheUsbAFreshKey_AndTheOldKeyStops()
    {
        var usb = await _f.NewUsb("Enroll bench");
        string code = await NewCode(usb.Id);
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", code);

        var enrolled = await Redeem(code.ToLowerInvariant().Replace("-", " "));   // typed loosely
        Assert.Equal(usb.Id, enrolled.RegistrationId.ToString());
        Assert.Equal(2, enrolled.Generation);
        Assert.Equal("Enroll bench", enrolled.Label);

        Assert.Equal(HttpStatusCode.Unauthorized, (await usb.Http.Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}")).Status);
        var (hs, hb) = await _f.Client(enrolled.ApiKey).Send(HttpMethod.Post, "/v2/usb/heartbeat", "{}");
        Assert.Equal(HttpStatusCode.OK, hs);
        Assert.Equal(usb.Id, hb["registration_id"]);

        // Single use, and neither the code nor the key is kept in readable form.
        var again = await Assert.ThrowsAsync<SyncRefusedException>(() => Redeem(code));
        Assert.Equal(400, again.StatusCode);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM usb_enrollments WHERE code_hash = @c", ("c", code)));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE details LIKE '%' || @k || '%'", ("k", enrolled.ApiKey)));
    }

    [Fact]
    public async Task OnlyTheNewestCodeWorks_AndExpiredCodesAreRefused()
    {
        var usb = await _f.NewUsb();
        string first = await NewCode(usb.Id);
        string second = await NewCode(usb.Id);
        Assert.Equal(400, (await Assert.ThrowsAsync<SyncRefusedException>(() => Redeem(first))).StatusCode);

        await _f.ScalarAsync<int>("UPDATE usb_enrollments SET expires_at = now() - interval '1 second' WHERE registration_id = @r AND used_at IS NULL RETURNING 1", ("r", usb.Id));
        Assert.Equal(400, (await Assert.ThrowsAsync<SyncRefusedException>(() => Redeem(second))).StatusCode);
    }

    [Fact]
    public async Task LostUsbs_CannotBeEnrolled_AndOnlyAdminsCreateCodes()
    {
        var usb = await _f.NewUsb();
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/enrollment", "{}")).Status);
        string code = await NewCode(usb.Id);
        Assert.Equal(HttpStatusCode.OK, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/status", PlatformTestKit.Obj(("status", "LOST"), ("reason", "left in a taxi")))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<SyncRefusedException>(() => Redeem(code))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/enrollment", "{}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().Send(HttpMethod.Post, "/v2/admin/usb/" + usb.Id + "/enrollment", PlatformTestKit.Obj(("minutes", 600L)))).Status);
    }

    [Fact]
    public async Task WrongCodes_AreRateLimitedPerAddress()
    {
        var http = _f.Client();
        http.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.77");
        string url = _f.Factory.Server.BaseAddress.ToString();
        for (int i = 0; i < UsbEnrollment.MaxFailuresPerWindow; i++)
            Assert.Equal(400, (await Assert.ThrowsAsync<SyncRefusedException>(() => PlatformSyncClient.EnrollAsync(url.Replace("https:", "http:"), "AAAA-BBBB-CCC" + (i % 10), "2.0.0", http))).StatusCode);
        Assert.Equal(429, (await Assert.ThrowsAsync<SyncRefusedException>(() => PlatformSyncClient.EnrollAsync(url.Replace("https:", "http:"), "AAAA-BBBB-CCCC", "2.0.0", http))).StatusCode);

        var other = _f.Client();
        other.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.78");
        Assert.Equal(400, (await Assert.ThrowsAsync<SyncRefusedException>(() => PlatformSyncClient.EnrollAsync(url.Replace("https:", "http:"), "AAAA-BBBB-CCCC", "2.0.0", other))).StatusCode);
    }

    [Fact]
    public void Codes_AreNormalizedForTyping_AndMalformedOnesRejected()
    {
        Assert.Equal("7KQ2M9XD4TRB", UsbEnrollment.Normalize(" 7kq2-m9xd 4trb "));
        Assert.Equal("0000111111AA", UsbEnrollment.Normalize("OOOO-IIII-LLAA"));   // O reads as 0, I and L as 1
        Assert.Null(UsbEnrollment.Normalize("7KQ2-M9XD"));
        Assert.Null(UsbEnrollment.Normalize("7KQ2-M9XD-4TRU"));   // U is not used
        Assert.Null(UsbEnrollment.Normalize(null));
        var codes = Enumerable.Range(0, 200).Select(_ => UsbEnrollment.NewCode()).ToList();
        Assert.Equal(200, codes.Distinct().Count());
        Assert.All(codes, c => Assert.NotNull(UsbEnrollment.Normalize(c)));
    }
}
