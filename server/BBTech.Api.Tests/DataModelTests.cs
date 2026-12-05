using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>Facts sealed into a record are also stored as columns (migration 013), so renames do not split history.</summary>
public sealed class DataModelTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public DataModelTests(ApiFixture f) { _f = f; }

    [Fact]
    public async Task DepartmentCode_TestDefinitionHash_AndMismatchReason_AreStoredAsColumns()
    {
        var usb = await _f.NewUsb("Columns");
        var doc = PlatformTestKit.Document(serial: "COLUMNS001", usb: usb.Id);
        doc.Operator.DepartmentCode = "HW";
        doc.Operator.MismatchReason = "covering for a colleague";
        var s = SealedInspection.Seal(doc);
        Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(s)).Status);
        var id = ("i", (object)Guid.Parse(s.InspectionId.ToString()));
        Assert.Equal("HW", await _f.ScalarAsync<string>("SELECT department_code FROM inspections WHERE inspection_id = @i", id));
        Assert.Equal(doc.TestDefinitionsSha256, await _f.ScalarAsync<string>("SELECT test_definitions_sha256 FROM inspections WHERE inspection_id = @i", id));
        Assert.Equal("covering for a colleague", await _f.ScalarAsync<string>("SELECT mismatch_reason FROM inspections WHERE inspection_id = @i", id));
    }
}
