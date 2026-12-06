using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// Dashboard counting rules (architecture review section 24.3), each checked against real stored records.
/// Every test works in its own month of 2025 so the tests cannot affect each other's figures.
/// Times are UTC; the reporting zone is Asia/Kuala_Lumpur (UTC+8).
/// </summary>
public sealed class DashboardCountingTests : IClassFixture<ApiFixture>
{
    private const string Tz = "Asia/Kuala_Lumpur";
    private readonly ApiFixture _f;
    public DashboardCountingTests(ApiFixture f) { _f = f; }

    private static DateTime At(int month, int day, int hourUtc = 4) => new(2025, month, day, hourUtc, 0, 0, DateTimeKind.Utc);

    private async Task<SealedInspection> Add(HttpClient usbHttp, string usbId, string serial, DateTime completed,
        string mode = InspectionMode.Hardware, string failTest = null, string manufacturer = "LENOVO")
    {
        var s = SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usbId, completed: completed, mode: mode, failTest: failTest, manufacturer: manufacturer));
        var (status, _) = await usbHttp.Upload(s);
        Assert.Equal(HttpStatusCode.Created, status);
        return s;
    }

    private static ReportPeriod Month(int month) => new("custom", new DateOnly(2025, month, 1), new DateOnly(2025, month, 1).AddMonths(1));
    private static ReportPeriod Day(int month, int day) => new("custom", new DateOnly(2025, month, day), new DateOnly(2025, month, day).AddDays(1));

    private async Task<Dictionary<string, object>> Figures(ReportPeriod p)
    {
        await using var c = await _f.Db.OpenAsync();
        return (Dictionary<string, object>)(await Dashboard.SummaryAsync(c, p, Tz))["figures"];
    }

    private async Task<int> ListLength(ReportPeriod p, string figure)
    {
        await using var c = await _f.Db.OpenAsync();
        return Dashboard.LaptopFigures.ContainsKey(figure)
            ? (await Dashboard.LaptopListAsync(c, p, Tz, figure)).Count
            : (await Dashboard.InspectionListAsync(c, p, Tz, figure)).Count;
    }

    [Fact] // 1: the owner's worked example
    public async Task WorkedExample_A5_B10_C1_D4_Gives20Total_4Unique_16Repeat_Average5()
    {
        var usb = await _f.NewUsb();
        int n = 0;
        foreach (var (serial, times) in new[] { ("LAPTOP-A", 5), ("LAPTOP-B", 10), ("LAPTOP-C", 1), ("LAPTOP-D", 4) })
            for (int i = 0; i < times; i++) await Add(usb.Http, usb.Id, serial, At(1, 1 + (n++ % 28)));
        var f = await Figures(Month(1));
        Assert.Equal(20L, f["total_inspections"]);
        Assert.Equal(4L, f["unique_laptops"]);
        Assert.Equal(16L, f["repeat_inspections"]);
        Assert.Equal("5", f["average_per_laptop"]);
    }

    [Fact] // 2 and 3: unverified records have their own figure and never join unique laptops
    public async Task IdentityUnverified_IsItsOwnFigure_AndNeverCountedUnique()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "VERIFIED01", At(2, 3));
        await Add(usb.Http, usb.Id, "Default string", At(2, 4));
        await Add(usb.Http, usb.Id, "To be filled by O.E.M.", At(2, 5));
        var f = await Figures(Month(2));
        Assert.Equal(3L, f["total_inspections"]);
        Assert.Equal(1L, f["unique_laptops"]);
        Assert.Equal(2L, f["identity_unverified"]);
        Assert.Equal(0L, f["repeat_inspections"]);   // repeats are counted among verified inspections only
        Assert.Equal(2, await ListLength(Month(2), "identity_unverified"));
    }

    [Fact] // 4: a laptop with both modes counts once in each and once overall
    public async Task ModeBreakdown_CountsALaptopOncePerMode_AndOnceOverall()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "BOTHMODES1", At(3, 2));
        await Add(usb.Http, usb.Id, "BOTHMODES1", At(3, 3), InspectionMode.SoftwareQc);
        await Add(usb.Http, usb.Id, "BOTHMODES1", At(3, 4), InspectionMode.SoftwareQc);
        await Add(usb.Http, usb.Id, "HWONLY0001", At(3, 5));
        var f = await Figures(Month(3));
        Assert.Equal(2L, f["hardware_inspections"]);
        Assert.Equal(2L, f["hardware_unique_laptops"]);
        Assert.Equal(2L, f["software_qc_inspections"]);
        Assert.Equal(1L, f["software_qc_unique_laptops"]);
        Assert.Equal(2L, f["unique_laptops"]);
    }

    [Fact] // 5: every record has exactly one outcome
    public async Task Outcomes_AddUpToTheTotal()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "OUTCOME001", At(4, 2));
        await Add(usb.Http, usb.Id, "OUTCOME002", At(4, 3), failTest: "Battery");
        await Add(usb.Http, usb.Id, "OUTCOME003", At(4, 4), failTest: "Keyboard");
        var f = await Figures(Month(4));
        Assert.Equal(1L, f["passed"]);
        Assert.Equal(2L, f["failed"]);
        Assert.Equal((long)f["total_inspections"], (long)f["passed"] + (long)f["failed"] + (long)f["incomplete"] + (long)f["unknown"]);
    }

    [Fact] // 6: unique counts are per period, never summed from days
    public async Task ALaptopOnFiveDays_CountsOncePerDay_AndOnceForTheMonth()
    {
        var usb = await _f.NewUsb();
        for (int d = 10; d < 15; d++) await Add(usb.Http, usb.Id, "FIVEDAYS01", At(5, d));
        for (int d = 10; d < 15; d++) Assert.Equal(1L, (await Figures(Day(5, d)))["unique_laptops"]);
        Assert.Equal(1L, (await Figures(Month(5)))["unique_laptops"]);
        await using var c = await _f.Db.OpenAsync();
        var daily = await Dashboard.DailyAsync(c, Month(5), Tz);
        Assert.Equal(5, daily.Count);
        Assert.All(daily, d => Assert.Equal(1L, d["unique_laptops"]));
    }

    [Fact] // 7: the day is the Kuala Lumpur day
    public async Task AnInspectionAt1730Utc_CountsOnTheNextKualaLumpurDay()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "KLDAY00001", At(6, 10, 17).AddMinutes(30)); // 01:30 on 11 June in KL
        await Add(usb.Http, usb.Id, "KLDAY00002", At(6, 10, 15).AddMinutes(59)); // 23:59 on 10 June in KL
        Assert.Equal(1L, (await Figures(Day(6, 10)))["total_inspections"]);
        Assert.Equal(1L, (await Figures(Day(6, 11)))["total_inspections"]);
    }

    [Fact] // 8: weeks start on Monday
    public void WeekPeriod_StartsOnMonday()
    {
        var saturday = new DateOnly(2026, 12, 5);
        var w = ReportPeriod.Parse("week", null, null, saturday);
        Assert.Equal(new DateOnly(2026, 11, 30), w.From);
        Assert.Equal(DayOfWeek.Monday, w.From.DayOfWeek);
        Assert.Equal(new DateOnly(2026, 12, 7), w.ToExclusive);
        var monday = ReportPeriod.Parse("week", null, null, new DateOnly(2026, 11, 30));
        Assert.Equal(new DateOnly(2026, 11, 30), monday.From);
        var sunday = ReportPeriod.Parse("week", null, null, new DateOnly(2026, 12, 6));
        Assert.Equal(new DateOnly(2026, 11, 30), sunday.From);
        Assert.Equal(new DateOnly(2026, 12, 4), ReportPeriod.Parse("yesterday", null, null, saturday).From);
        Assert.Equal(new DateOnly(2026, 12, 1), ReportPeriod.Parse("month", null, null, saturday).From);
        Assert.Equal(new DateOnly(2026, 1, 1), ReportPeriod.Parse("year", null, null, saturday).From);
        Assert.Throws<ArgumentException>(() => ReportPeriod.Parse("custom", "2026-12-05", "2026-12-01", saturday));
    }

    [Fact] // 9: late sync counts on the day the work was done
    public async Task ALateSync_CountsOnTheDayOfTheInspection_NotTheDayItArrived()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "LATESYNC01", At(7, 2)); // uploaded today, done in July 2025
        Assert.Equal(1L, (await Figures(Day(7, 2)))["total_inspections"]);
    }

    [Fact] // 10: a correction does not add an inspection
    public async Task ACorrection_ReplacesTheOriginalInTheFigures()
    {
        var usb = await _f.NewUsb();
        var original = await Add(usb.Http, usb.Id, "CORRECT001", At(8, 5));
        var draft = original.Revise("battery was wrong");
        draft.Tests.Single(t => t.TestId == "Battery").Status = TestStatus.Fail;
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(draft))).Status);
        var f = await Figures(Month(8));
        Assert.Equal(1L, f["total_inspections"]);
        Assert.Equal(0L, f["passed"]);
        Assert.Equal(1L, f["failed"]);
    }

    [Fact] // 11: the same laptop on different USBs is one laptop
    public async Task TheSameLaptopOnDifferentUsbs_CountsOnce()
    {
        var a = await _f.NewUsb();
        var b = await _f.NewUsb();
        await Add(a.Http, a.Id, "ACROSSUSB1", At(9, 2));
        await Add(b.Http, b.Id, "across-usb-1".Replace("-", "").ToUpperInvariant(), At(9, 3));
        await Add(b.Http, b.Id, "ACROSSUSB1", At(9, 4), manufacturer: "Lenovo");
        var f = await Figures(Month(9));
        Assert.Equal(3L, f["total_inspections"]);
        Assert.Equal(1L, f["unique_laptops"]);
        await using var c = await _f.Db.OpenAsync();
        var usbs = (await Dashboard.UsbTableAsync(c, Month(9), Tz)).Where(r => (string)r["registration_id"] == a.Id || (string)r["registration_id"] == b.Id).ToList();
        Assert.Equal(1L, usbs.Single(r => (string)r["registration_id"] == a.Id)["unique_laptops"]);
        Assert.Equal(1L, usbs.Single(r => (string)r["registration_id"] == b.Id)["unique_laptops"]);
    }

    [Fact] // 12: the list behind every figure has exactly that many rows
    public async Task EveryFigure_OpensAListOfTheSameLength()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "LISTS00001", At(10, 2));
        await Add(usb.Http, usb.Id, "LISTS00001", At(10, 3), InspectionMode.SoftwareQc);
        await Add(usb.Http, usb.Id, "LISTS00002", At(10, 4), failTest: "Display");
        await Add(usb.Http, usb.Id, "Default string", At(10, 5));
        var f = await Figures(Month(10));
        foreach (var figure in Dashboard.Figures.Keys.Concat(Dashboard.LaptopFigures.Keys))
            Assert.True((long)f[figure] == await ListLength(Month(10), figure), figure);
    }

    [Fact] // 13: custom ranges include both end dates
    public async Task CustomRange_IncludesBothEndDays()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "RANGE00001", At(11, 3));
        await Add(usb.Http, usb.Id, "RANGE00002", At(11, 5));
        await Add(usb.Http, usb.Id, "RANGE00003", At(11, 6));
        var p = ReportPeriod.Parse("custom", "2025-11-03", "2025-11-05", new DateOnly(2026, 12, 5));
        Assert.Equal(2L, (await Figures(p))["total_inspections"]);
    }

    [Fact] // 14: a clearly wrong laptop clock is counted on its stated date and flagged for review
    public async Task ARecordFromTheFuture_IsCountedOnItsDate_AndFlagged()
    {
        var usb = await _f.NewUsb();
        var future = DateTime.UtcNow.AddDays(400);
        await Add(usb.Http, usb.Id, "CLOCKWRONG", new DateTime(future.Year, future.Month, future.Day, 4, 0, 0, DateTimeKind.Utc));
        var day = new DateOnly(future.Year, future.Month, future.Day);
        var p = new ReportPeriod("custom", day, day.AddDays(1));
        var f = await Figures(p);
        Assert.Equal(1L, f["total_inspections"]);
        Assert.Equal(1L, f["clock_suspect"]);
        Assert.Equal(1, await ListLength(p, "clock_suspect"));
    }

    [Fact]
    public async Task DashboardApi_RequiresAnAdmin_AndReturnsTheSameFigures()
    {
        var usb = await _f.NewUsb();
        await Add(usb.Http, usb.Id, "APIFIGURE1", At(12, 2));
        string url = "/v2/admin/dashboard/summary?period=custom&from=2025-12-01&to=2025-12-31";
        Assert.Equal(HttpStatusCode.Forbidden, (await usb.Http.Send(HttpMethod.Get, url)).Status);
        var (status, body) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Get, url);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1L, body["figures"].M()["total_inspections"]);
        var (ls, list) = await _f.Client(_f.AdminKey, "touhidul").Send(HttpMethod.Get, "/v2/admin/dashboard/list?figure=total_inspections&period=custom&from=2025-12-01&to=2025-12-31");
        Assert.Equal(HttpStatusCode.OK, ls);
        Assert.Single(list["rows"].L());
    }
}
