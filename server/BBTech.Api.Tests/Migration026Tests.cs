using System.Net;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// Migration 026 on a database that already holds 2.8.0 data: nothing existing is re-labelled, the undo script returns the
/// schema to 025 with every row as it was, refuses while 2.9.0-only data exists, and the migration applies again cleanly.
/// Its own database (own fixture), because it takes the schema down and up.
/// </summary>
public sealed class Migration026Tests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _f;
    public Migration026Tests(ApiFixture f) { _f = f; }
    private static readonly ServerUser Boss = new() { UserId = "mig-boss", Name = "Migration Boss", Role = "Super Admin", RoleIsAdmin = true, Active = true };

    private static string DownScript()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "deploy", "inspection-hub", "rollback", "026_integration_platform.down.sql");
            if (File.Exists(f)) return File.ReadAllText(f);
        }
        throw new FileNotFoundException("026_integration_platform.down.sql");
    }

    private async Task<string> Columns(string table) => await _f.ScalarAsync<string>(
        "SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_name = @t AND table_schema = 'public'", ("t", table));

    private async Task<string> Data(string table, string columns, string order) =>
        await _f.ScalarAsync<string>("SELECT count(*) || ':' || coalesce(md5(string_agg(t::text, ';' ORDER BY " + order + ")), '') FROM (SELECT " + columns + " FROM " + table + ") t");

    [Fact]
    public async Task Migration026_ReLabelsNothing_CanBeUndoneToThe025Schema_AndAppliedAgain()
    {
        // 2.8.0-style data: inspections waiting in the relay queue, an ITMS connection with a key.
        var usb = await _f.NewUsb("Bench 026");
        foreach (string serial in new[] { "MIG026A1", "MIG026B1" })
            Assert.Equal(HttpStatusCode.Created, (await usb.Http.Upload(SealedInspection.Seal(PlatformTestKit.Document(serial: serial, usb: usb.Id)))).Status);
        await using var c = await _f.Db.OpenAsync();
        string itms = (string)(await IntegrationStore.CreateAsync(c, "ITMS 026", "ITMS", "staging", Boss)).Body["code"];
        Assert.Equal(200, (await IntegrationStore.SaveAsync(c, itms, "https://itms-026.example.test", "staging", false, Boss)).Status);
        Assert.Equal(200, (await IntegrationStore.RotateAsync(c, itms, "a-key-for-migration-026-test", Boss)).Status);
        await Sql.ExecAsync(c, null, "UPDATE itms_outbox SET state = 'FAILED', attempts = 3, last_error = 'old error' WHERE inspection_id IN (SELECT inspection_id FROM inspections WHERE serial_number = 'MIG026B1')");
        string[] states = (await Sql.RowsAsync(c, null, "SELECT o.state FROM itms_outbox o JOIN inspections i USING (inspection_id, revision) WHERE i.serial_number LIKE 'MIG026%' ORDER BY i.serial_number")).Select(r => (string)r["state"]).ToArray();
        Assert.Equal(2, states.Length);
        Assert.Equal("FAILED", states[1]);                                             // an old state stays the old state

        const string Outbox025 = "inspection_id,revision,request_id,state,path,requested_by,attempts,next_attempt_at,last_attempt_at,last_error,request_no,item_id,item_status,created_at,updated_at";
        string integrations025Cols = "code,name,base_url,environment,secret,enabled,is_default,updated_at,updated_by,kind,auth_type,auth_header,auth_user,timeout_seconds,test_path,last_test_at,last_test_ok,last_ok_at,last_error,archived_at";
        string now = "," + await Columns("integrations") + ",";
        integrations025Cols = string.Join(",", integrations025Cols.Split(',').Where(col => now.Contains("," + col + ",")));
        string outbox = await Data("itms_outbox", Outbox025, "inspection_id, revision"), integrations = await Data("integrations", integrations025Cols, "code");
        string inspections = await Data("inspections", "inspection_id, revision, sha256, outcome, is_latest", "inspection_id, revision");

        // The undo refuses while 2.9.0-only data exists, and then changes nothing.
        string perf = (string)(await IntegrationStore.CreateAsync(c, "HR 026", "PERFORMANCE", "staging", Boss)).Body["code"];
        string down = DownScript();
        await using (var tx = await c.BeginTransactionAsync())
        {
            var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecAsync(c, tx, down));
            Assert.Contains("performance connections", ex.MessageText);
            await tx.RollbackAsync();
        }
        Assert.Contains("performance_deliveries", await _f.ScalarAsync<string>("SELECT string_agg(table_name, ',') FROM information_schema.tables WHERE table_schema = 'public'"));
        await Sql.ExecAsync(c, null, "DELETE FROM integrations WHERE code = @p", ("p", perf));

        // Undo: the 025 schema, every row as it was.
        await using (var tx = await c.BeginTransactionAsync()) { await Sql.ExecAsync(c, tx, down); await tx.CommitAsync(); }
        Assert.Equal(Outbox025, await Columns("itms_outbox"));
        Assert.DoesNotContain("connection_id", await Columns("integrations"));
        Assert.DoesNotContain("performance_deliveries", await _f.ScalarAsync<string>("SELECT string_agg(table_name, ',') FROM information_schema.tables WHERE table_schema = 'public'"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM schema_migrations WHERE name LIKE '026%'"));
        Assert.Equal(outbox, await Data("itms_outbox", Outbox025, "inspection_id, revision"));
        Assert.Equal(integrations, await Data("integrations", integrations025Cols, "code"));
        Assert.Equal(inspections, await Data("inspections", "inspection_id, revision, sha256, outcome, is_latest", "inspection_id, revision"));

        // And again: the same rows, new columns at their neutral values (nothing bound, nothing cancelled, nothing re-labelled).
        await _f.Db.MigrateAsync();
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM schema_migrations WHERE name LIKE '026%'"));
        Assert.Equal(outbox, await Data("itms_outbox", Outbox025, "inspection_id, revision"));
        Assert.Equal(integrations, await Data("integrations", integrations025Cols, "code"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM itms_outbox WHERE connection_code IS NOT NULL OR cancel_reason <> '' OR used_backup OR lease_until IS NOT NULL"));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM integrations WHERE saved_at IS DISTINCT FROM updated_at OR created_at <> updated_at OR report_period <> 'OFF' OR backup_code IS NOT NULL OR allow_internal"));
        Assert.Equal("FAILED", await _f.ScalarAsync<string>("SELECT o.state FROM itms_outbox o JOIN inspections i USING (inspection_id, revision) WHERE i.serial_number = 'MIG026B1'"));
        Assert.Equal("ok", (await IntegrationStore.FindAsync(c, itms))["credential"] is "SET" ? "ok" : "key lost");
    }
}
