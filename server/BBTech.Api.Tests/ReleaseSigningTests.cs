using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BBTech.Api.Tests;

internal static class SigningFixtures
{
    public const string TestPublisher = "BBTech Test Publisher (not a real certificate)";
    public static string Path(string name)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(System.IO.Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return System.IO.Path.Combine(d!.FullName, "tests", "fixtures", "signing", name);
    }
}

/// <summary>2.8.0: the Hub offers USBs only a digitally signed program on the stable channel. The certificates are throwaway test ones.</summary>
[Collection("itms-integration")]
public sealed class ReleaseSigningTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public ReleaseSigningTests(ApiFixture f) { _f = f; }
    private string Store => AppReleases.StoreDir(_f.Factory.Services.GetRequiredService<IConfiguration>());

    private static string Copy(string fixture)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bbt-rel-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        string exe = System.IO.Path.Combine(dir, "BBTech.LaptopTool.exe"); File.Copy(SigningFixtures.Path(fixture), exe); return exe;
    }

    [Fact]
    public async Task TheStableChannel_TakesOnlyAProgramSignedByTheExpectedPublisher()
    {
        await using var c = await _f.Db.OpenAsync();
        await Sql.ExecAsync(c, null, "UPDATE platform_settings SET value = '' WHERE key = 'release.publisher'");
        // The release store outlives a test run, so each run uses version numbers of its own.
        int n = Random.Shared.Next(1000, 60000); string V = "8." + n + ".0", V1 = "8." + n + ".1";

        var r = await AppReleases.PublishAsync(c, Store, Copy("unsigned.exe"), V, "stable", "", "test");
        Assert.Equal(422, r.Status); Assert.Equal("UNSIGNED_RELEASE", r.Body["error"]);
        r = await AppReleases.PublishAsync(c, Store, Copy("signed-by-test-publisher.exe"), V, "stable", "", "test");
        Assert.Equal(422, r.Status); Assert.Equal("PUBLISHER_NOT_SET", r.Body["error"]);                       // signed, but the Hub was never told by whom

        Assert.Equal(400, (await AppReleases.SetPublisherAsync(c, " ", "test")).Status);
        Assert.Equal(200, (await AppReleases.SetPublisherAsync(c, SigningFixtures.TestPublisher, "test")).Status);
        r = await AppReleases.PublishAsync(c, Store, Copy("signed-by-someone-else.exe"), V, "stable", "", "test");
        Assert.Equal(422, r.Status); Assert.Equal("WRONG_PUBLISHER", r.Body["error"]);
        r = await AppReleases.PublishAsync(c, Store, Copy("signed-by-someone-else.exe"), V, "preview", "", "test");
        Assert.Equal("WRONG_PUBLISHER", r.Body["error"]);                                                        // not on a trial channel either

        string changed = Copy("signed-by-test-publisher.exe"); byte[] b = File.ReadAllBytes(changed); b[0x400] ^= 1; File.WriteAllBytes(changed, b);
        r = await AppReleases.PublishAsync(c, Store, changed, V, "stable", "", "test");
        Assert.Equal(422, r.Status); Assert.Equal("SIGNATURE_INVALID", r.Body["error"]);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM app_releases WHERE version = @v", ("v", V)));
        Assert.False(Directory.Exists(System.IO.Path.Combine(Store, V)));                                   // nothing reached the store

        r = await AppReleases.PublishAsync(c, Store, Copy("signed-by-test-publisher.exe"), V, "stable", "", "test");
        Assert.Equal(200, r.Status); Assert.Equal(true, r.Body["signed"]); Assert.Equal(SigningFixtures.TestPublisher, r.Body["publisher"]);
        Assert.True(await _f.ScalarAsync<bool>("SELECT signed FROM app_releases WHERE version = @v", ("v", V)));
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'APP_RELEASE_PUBLISHED' AND target = @v AND details LIKE '%signed by%'", ("v", V)));

        // An unsigned build may go to a trial channel, and is recorded as unsigned.
        r = await AppReleases.PublishAsync(c, Store, Copy("unsigned.exe"), V1, "preview", "", "test");
        Assert.Equal(200, r.Status); Assert.Equal(false, r.Body["signed"]);
        var latest = (Dictionary<string, object>)(await AppReleases.LatestAsync(c, "preview", "8.0.0")).Body["release"];
        Assert.Equal(false, latest["signed"]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'RELEASE_PUBLISHER_SET'"));
    }
}
