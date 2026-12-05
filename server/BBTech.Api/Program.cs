using BBTech.Api;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Http.Json;
using BBTech.Core.Records;
using Npgsql;

// ---------------------------------------------------------------------------------------------
// Command-line tools (run on the server host, never exposed over HTTP):
//   BBTech.Api migrate
//   BBTech.Api create-user <userId> "<Name>" "<Role>"            (bootstrap the first Super Admin)
//   BBTech.Api create-workstation "<name>" [--admin]             (prints the API key ONCE)
// Without arguments the API runs.
// ---------------------------------------------------------------------------------------------
if (args.Length > 0 && args[0] is "migrate" or "create-user" or "create-workstation" or "assign-operators" or "set-dashboard-password")
{
    var config = new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build();
    var db = new Database(config.GetConnectionString("Postgres"));
    var applied = await db.MigrateAsync();
    Console.WriteLine(applied.Count == 0 ? "Database is up to date." : "Applied: " + string.Join(", ", applied));
    if (args[0] == "create-user" && args.Length >= 4)
    {
        await using var conn = await db.OpenAsync();
        await AdminOps.UpsertUserAsync(conn, new UserUpsertRequest { UserId = args[1], Name = args[2], Role = args[3] }, "cli");
        Console.WriteLine("User " + args[1] + " created/updated.");
    }
    else if (args[0] == "assign-operators" && args.Length >= 3 && Guid.TryParse(args[1], out var wsId))
    {
        // assign-operators <workstationId> <userId> [<userId> ...]: who may submit records (and QC decisions) with this USB key.
        await using var conn = await db.OpenAsync();
        foreach (var u in args.Skip(2))
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO workstation_operators (workstation_id, user_id) VALUES (@w, @u) ON CONFLICT DO NOTHING", conn);
            cmd.Parameters.AddWithValue("w", wsId);
            cmd.Parameters.AddWithValue("u", u);
            await cmd.ExecuteNonQueryAsync();
        }
        Console.WriteLine("Assigned " + (args.Length - 2) + " operator(s) to workstation " + wsId + ".");
    }
    else if (args[0] == "set-dashboard-password" && args.Length >= 2)
    {
        // set-dashboard-password <userId>: reads the password from standard input (one line). Never printed or logged.
        Console.Error.Write("Password for " + args[1] + " (at least 12 characters): ");
        string password = Console.ReadLine() ?? "";
        await using var conn = await db.OpenAsync();
        try { await DashboardAuth.SetPasswordAsync(conn, args[1], password, "cli"); Console.WriteLine("Dashboard password set for " + args[1] + "."); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    else if (args[0] == "create-workstation" && args.Length >= 2)
    {
        var (id, key) = await db.CreateWorkstationAsync(args[1], args.Contains("--admin"));
        Console.WriteLine("Workstation " + id + " created. API key (shown only now, store it safely):");
        Console.WriteLine(key);
    }
    return 0;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<JsonOptions>(o => ApiJson.Configure(o.SerializerOptions));
builder.Services.AddSingleton(sp => new Database(builder.Configuration.GetConnectionString("Postgres")));
builder.Services.AddSingleton<SyncProcessor>();
var itmsOptions = builder.Configuration.GetSection("Itms").Get<ItmsRelayOptions>() ?? new ItmsRelayOptions();
builder.Services.AddSingleton(itmsOptions);
builder.Services.AddSingleton(sp => new ItmsRelay(sp.GetRequiredService<Database>(), itmsOptions, new HttpClient(), sp.GetRequiredService<ILogger<ItmsRelay>>()));
if (!string.Equals(builder.Configuration["Itms:RelayWorker"], "false", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<ItmsRelayService>();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 20 * 1024 * 1024);
var hubOptions = builder.Configuration.GetSection("Hub").Get<InspectionHubOptions>() ?? new InspectionHubOptions();
if (hubOptions.Problem() is string hubProblem) throw new InvalidOperationException(InspectionHub.Name + ": " + hubProblem);
builder.Services.AddSingleton(hubOptions);
DashboardPages.PublicBaseUrl = hubOptions.PublicBaseUrl;

var app = builder.Build();
await app.Services.GetRequiredService<Database>().MigrateAsync();

if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    // Plain HTTP only from this machine (development / a TLS-terminating reverse proxy on the same host).
    // (A null remote address only occurs for the in-process test host.)
    var remote = ctx.Connection.RemoteIpAddress;
    if (!ctx.Request.IsHttps && remote != null && !System.Net.IPAddress.IsLoopback(remote)
        && !string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsync("HTTPS required");
        return;
    }
    await next();
});

app.MapGet("/health", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    await using var cmd = new NpgsqlCommand("SELECT 1", conn);
    await cmd.ExecuteScalarAsync();
    return Results.Ok(new { status = "ok", service = InspectionHub.Name });
});

var v1 = app.MapGroup("/v1").AddEndpointFilter<WorkstationAuth>();

v1.MapGet("/config/master", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await MasterData.BuildAsync(conn));
});

v1.MapGet("/users", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await MasterData.OperatorsAsync(conn));
});

v1.MapPost("/sync/upload", async (HttpContext ctx, SyncUploadBatchDto batch, SyncProcessor sync) =>
{
    var ws = WorkstationAuth.Current(ctx);
    if (ctx.Request.Headers.TryGetValue("X-Idempotency-Key", out var key) && batch != null && key != batch.BatchId)
        return Results.BadRequest(new SyncUploadResultDto { Success = false, ErrorMessage = "Idempotency key does not match the batch id." });
    var result = await sync.ProcessAsync(batch, ws.Id);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

v1.MapGet("/devices/{deviceId}/status", async (string deviceId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await Devices.StatusAsync(conn, deviceId));
});

v1.MapGet("/devices/{deviceId}/results", async (string deviceId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await Devices.LatestResultsAsync(conn, deviceId));
});

v1.MapPost("/devices", async (SyncQueueItemDto device, Database db) =>
{
    if (string.IsNullOrWhiteSpace(device?.DeviceId) || device.DeviceId.Length > 200) return Results.BadRequest("DeviceId required.");
    await using var conn = await db.OpenAsync();
    await using var cmd = new NpgsqlCommand(
        @"INSERT INTO devices (device_id, serial_number, manufacturer, model) VALUES (@d, @s, @m, @mo)
          ON CONFLICT (device_id) DO UPDATE SET last_seen_at = now()", conn);
    cmd.Parameters.AddWithValue("d", device.DeviceId);
    cmd.Parameters.AddWithValue("s", device.DeviceSerial ?? "");
    cmd.Parameters.AddWithValue("m", device.DeviceManufacturer ?? "");
    cmd.Parameters.AddWithValue("mo", device.DeviceModel ?? "");
    await cmd.ExecuteNonQueryAsync();
    return Results.Ok(await Devices.StatusAsync(conn, device.DeviceId));
});

// Full history of one laptop (timeline; also used by the tool to restore a history wiped by a Windows install).
v1.MapGet("/devices/{deviceId}/history", async (string deviceId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var rows = await ServerLifecycle.HistoryAsync(conn, deviceId, null, withEvidence: true);
    return Results.Ok(rows.Select(r => new DeviceHistoryDto
    {
        RecordId = r.TestResultId, DeviceId = deviceId, OperatorId = r.OperatorId, OperatorName = r.OperatorName, Department = r.Department,
        TestId = r.TestId, TestName = r.TestName, Status = r.Status, Notes = r.Comment, Details = r.Details, TestedAt = r.StartedAt ?? default,
    }));
});

// Lifecycle timeline in plain words (who did what, when, result, why returned).
v1.MapGet("/devices/{deviceId}/timeline", async (string deviceId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(BBTech.Core.Testing.LaptopLifecycle.Timeline(await ServerLifecycle.HistoryAsync(conn, deviceId)));
});

// Latest technical snapshot (identity, inventory, raw measured health with sources).
v1.MapGet("/devices/{deviceId}/snapshot", async (string deviceId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    await using var cmd = new NpgsqlCommand("SELECT inventory::text FROM device_snapshots WHERE device_id = @d ORDER BY captured_at DESC LIMIT 1", conn);
    cmd.Parameters.AddWithValue("d", deviceId);
    var json = (string)await cmd.ExecuteScalarAsync();
    return json == null ? Results.NotFound() : Results.Content(json, "application/json");
});

// ITMS: laptops whose LATEST final QC decision is PASS.
v1.MapGet("/devices/ready", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await Devices.ReadyAsync(conn));
});

// ---- administration (admin workstation key + an identified admin user in X-BBTech-Actor)
var admin = v1.MapGroup("/admin").AddEndpointFilter<AdminAuth>();

admin.MapPost("/users", async (HttpContext ctx, UserUpsertRequest req, Database db) =>
{
    await using var conn = await db.OpenAsync();
    string error = await AdminOps.UpsertUserAsync(conn, req, AdminAuth.Actor(ctx).UserId);
    return error == null ? Results.Ok(await MasterData.OperatorsAsync(conn)) : Results.BadRequest(error);
});

admin.MapPost("/packages", async (HttpContext ctx, SoftwarePackageDto pkg, Database db) =>
{
    string error = MasterData.ValidatePackage(pkg);
    if (error != null) return Results.BadRequest(error);
    await using var conn = await db.OpenAsync();
    await AdminOps.UpsertPackageAsync(conn, pkg, AdminAuth.Actor(ctx).UserId);
    return Results.Ok(await MasterData.BuildAsync(conn));
});

admin.MapPut("/test-definitions", async (HttpContext ctx, List<TestRequirementDto> tests, Database db) =>
{
    await using var conn = await db.OpenAsync();
    string error = await AdminOps.ReplaceTestDefinitionsAsync(conn, tests, AdminAuth.Actor(ctx).UserId);
    return error == null ? Results.Ok(await MasterData.BuildAsync(conn)) : Results.BadRequest(error);
});

admin.MapPost("/laptop-models", async (HttpContext ctx, LaptopModelDto model, Database db) =>
{
    await using var conn = await db.OpenAsync();
    string error = await AdminOps.UpsertLaptopModelAsync(conn, model, AdminAuth.Actor(ctx).UserId);
    return error == null ? Results.Ok() : Results.BadRequest(error);
});

admin.MapPost("/workstations", async (HttpContext ctx, WorkstationRequest req, Database db) =>
{
    if (string.IsNullOrWhiteSpace(req?.Name)) return Results.BadRequest("Name required.");
    var (id, key) = await db.CreateWorkstationAsync(req.Name.Trim(), req.IsAdmin);
    await using var conn = await db.OpenAsync();
    await ServerAudit.WriteAsync(conn, null, AdminAuth.Actor(ctx).UserId, AdminAuth.Actor(ctx).Name, "WORKSTATION_CREATED", req.Name, "", id.ToString(), req.IsAdmin ? "admin" : "workstation", WorkstationAuth.Current(ctx).Id);
    return Results.Ok(new { WorkstationId = id, ApiKey = key });
});

// Restrict which operators may submit records from a workstation key (empty list = no restriction).
admin.MapPut("/workstations/{workstationId:guid}/operators", async (HttpContext ctx, Guid workstationId, List<string> userIds, Database db) =>
{
    await using var conn = await db.OpenAsync();
    await using var tx = await conn.BeginTransactionAsync();
    await using (var del = new NpgsqlCommand("DELETE FROM workstation_operators WHERE workstation_id = @w", conn, tx))
    {
        del.Parameters.AddWithValue("w", workstationId);
        await del.ExecuteNonQueryAsync();
    }
    foreach (var u in (userIds ?? new()).Distinct())
    {
        await using var ins = new NpgsqlCommand(
            @"INSERT INTO workstation_operators (workstation_id, user_id)
              SELECT @w, user_id FROM users WHERE user_id = @u AND deleted_at IS NULL
              AND EXISTS (SELECT 1 FROM workstations WHERE workstation_id = @w)", conn, tx);
        ins.Parameters.AddWithValue("w", workstationId);
        ins.Parameters.AddWithValue("u", u);
        if (await ins.ExecuteNonQueryAsync() == 0) return Results.BadRequest("Unknown workstation or user: " + u);
    }
    var actor = AdminAuth.Actor(ctx);
    await ServerAudit.WriteAsync(conn, tx, actor.UserId, actor.Name, "PERMISSION_CHANGED", "workstation:" + workstationId, "",
        string.Join(", ", userIds ?? new()), "workstation operator allow-list", WorkstationAuth.Current(ctx).Id);
    await tx.CommitAsync();
    return Results.Ok();
});

admin.MapDelete("/results/{recordId}", async (HttpContext ctx, string recordId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    string error = await AdminOps.TombstoneResultAsync(conn, recordId, AdminAuth.Actor(ctx));
    return error == null ? Results.Ok() : Results.BadRequest(error);
});

// Management report: where laptops are, time per stage, rework, QC failure reasons, work per operator.
admin.MapGet("/reports/lifecycle", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await ServerLifecycle.ReportAsync(conn));
});

admin.MapGet("/audit", async (int? limit, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(await AdminOps.AuditAsync(conn, Math.Clamp(limit ?? 200, 1, 2000)));
});

// ---- v2: sealed inspections, registered USBs, versioned test definitions (see docs/platform/API.md)
// A stick redeeming its one-time enrollment code has no key yet: this is the only unauthenticated v2 route.
app.MapPost("/v2/usb/enroll", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    var reply = await UsbEnrollment.RedeemAsync(conn, b.GetValueOrDefault("code") as string, V2.ClientAddress(ctx), b.GetValueOrDefault("app_version") as string);
    ctx.Response.Headers["Cache-Control"] = "no-store";
    return reply.ToResult();
});

var v2 = app.MapGroup("/v2").AddEndpointFilter<WorkstationAuth>();

v2.MapPost("/inspections", async (HttpContext ctx, Database db) =>
{
    string body = await V2.ReadBodyAsync(ctx, InspectionStore.MaxEnvelopeBytes);
    if (body == null) return ApiReply.Error(413, "TOO_LARGE", "The record is larger than the server accepts.").ToResult();
    return (await InspectionStore.IngestAsync(db, WorkstationAuth.Current(ctx), body)).ToResult();
});
v2.MapPost("/inspections/status", async (HttpContext ctx, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.StatusManyAsync(conn, body)).ToResult();
});
v2.MapGet("/inspections/{id}", async (string id, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.StatusAsync(conn, id)).ToResult();
});
v2.MapGet("/inspections/{id}/revisions/{revision:int}/record", async (HttpContext ctx, string id, int revision, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.RecordAsync(conn, WorkstationAuth.Current(ctx), id, revision)).ToResult();
});
v2.MapPost("/inspections/{id}/revisions/{revision:int}/events", async (HttpContext ctx, string id, int revision, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.AddClientEventsAsync(conn, id, revision, body)).ToResult();
});
v2.MapPost("/inspections/{id}/itms", async (HttpContext ctx, string id, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.RequestItmsAsync(conn, id, body?.GetValueOrDefault("requested_by") as string)).ToResult();
});
v2.MapPost("/usb/heartbeat", async (HttpContext ctx, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.HeartbeatAsync(conn, WorkstationAuth.Current(ctx), body)).ToResult();
});
v2.MapGet("/usb/inspections", async (HttpContext ctx, int? limit, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return (await InspectionStore.ManifestAsync(conn, WorkstationAuth.Current(ctx), Math.Clamp(limit ?? 5000, 1, 20000))).ToResult();
});
v2.MapGet("/test-definitions", async (int? version, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var set = version == null ? await TestDefinitionStore.CurrentAsync(conn) : await TestDefinitionStore.VersionAsync(conn, version.Value);
    return set == null ? ApiReply.Error(404, "NOT_FOUND", "No such version.").ToResult() : Results.Text(set.ToJson(), "application/json");
});

var admin2 = v2.MapGroup("/admin").AddEndpointFilter<AdminAuth>();
admin2.MapPost("/usb", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.RegisterAsync(conn, b.GetValueOrDefault("label") as string, b.GetValueOrDefault("department") as string,
        b.GetValueOrDefault("assigned_to") as string, b.GetValueOrDefault("notes") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{registrationId}/reissue", async (HttpContext ctx, string registrationId, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.ReissueAsync(conn, registrationId, b.GetValueOrDefault("reason") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{registrationId}/enrollment", async (HttpContext ctx, string registrationId, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    int minutes = b.GetValueOrDefault("minutes") is long m ? (int)Math.Min(m, int.MaxValue) : 0;
    await using var conn = await db.OpenAsync();
    return (await UsbEnrollment.CreateAsync(conn, registrationId, minutes, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{registrationId}/status", async (HttpContext ctx, string registrationId, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.SetStatusAsync(conn, registrationId, b.GetValueOrDefault("status") as string, b.GetValueOrDefault("reason") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPut("/usb/{registrationId}", async (HttpContext ctx, string registrationId, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.UpdateAsync(conn, registrationId, b.GetValueOrDefault("label") as string, b.GetValueOrDefault("department") as string,
        b.GetValueOrDefault("assigned_to") as string, b.GetValueOrDefault("notes") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapGet("/settings", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    var all = await PlatformSettings.AllAsync(conn);
    return ApiReply.Ok(all.ToDictionary(kv => kv.Key, kv => (object)kv.Value)).ToResult();
});
admin2.MapPut("/settings/{key}", async (HttpContext ctx, string key, Database db) =>
{
    // Only these non-secret switches can be changed over the API. Secrets live in the server's environment.
    var allowed = new[] { PlatformSettings.RelayEnabled, PlatformSettings.RelayAuto, PlatformSettings.RelayAutoModes,
                          PlatformSettings.RetentionDays, PlatformSettings.RetentionRequireItms };
    if (!allowed.Contains(key)) return ApiReply.Error(400, "NOT_EDITABLE", "This setting cannot be changed here.").ToResult();
    var b = await V2.ReadObjectAsync(ctx);
    string value = b?.GetValueOrDefault("value") as string;
    if (value == null || value.Length > 200) return ApiReply.Error(400, "INVALID_VALUE", "Send {\"value\": \"...\"}.").ToResult();
    if ((key.EndsWith(".enabled") || key.EndsWith(".auto") || key.EndsWith("require_itms")) && value is not ("true" or "false"))
        return ApiReply.Error(400, "INVALID_VALUE", "Use true or false.").ToResult();
    if (key == PlatformSettings.RetentionDays && !(int.TryParse(value, out int days) && days >= 1 && days <= 3650))
        return ApiReply.Error(400, "INVALID_VALUE", "Retention must be 1 to 3650 days.").ToResult();
    await using var conn = await db.OpenAsync();
    await PlatformSettings.SetAsync(conn, key, value, AdminAuth.Actor(ctx).UserId);
    await ServerAudit.WriteAsync(conn, null, AdminAuth.Actor(ctx).UserId, AdminAuth.Actor(ctx).Name, "SETTING_CHANGED", key, "", value, "", null);
    return ApiReply.Ok(new Dictionary<string, object> { ["key"] = key, ["value"] = value }).ToResult();
});
admin2.MapGet("/itms/status", async (Database db, ItmsRelayOptions opt) =>
{
    await using var conn = await db.OpenAsync();
    var counts = await Sql.RowsAsync(conn, null, "SELECT state, count(*) AS n FROM itms_outbox GROUP BY state ORDER BY state");
    var settings = await PlatformSettings.AllAsync(conn);
    return ApiReply.Ok(new Dictionary<string, object>
    {
        ["relay_enabled"] = PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled),
        ["configuration_problem"] = opt.Problem(), ["environment"] = opt.Environment ?? "",
        ["queue"] = counts.ToDictionary(r => (string)r["state"], r => r["n"]),
    }).ToResult();
});
admin2.MapPost("/itms/relay-once", async (ItmsRelay relay) =>
{
    var r = await relay.RunOnceAsync();
    return ApiReply.Ok(new Dictionary<string, object> { ["attempted"] = (long)r.Attempted, ["accepted"] = (long)r.Accepted,
        ["unconfirmed"] = (long)r.Unconfirmed, ["failed"] = (long)r.Failed, ["skipped"] = r.Skipped }).ToResult();
});
// ---- dashboard data (the HTML pages use the same queries)
var dash = admin2.MapGroup("/dashboard");
dash.MapGet("/summary", async (HttpContext ctx, Database db) => await V2.DashboardAsync(ctx, db, async (c, p, tz) => ApiReply.Ok(await Dashboard.SummaryAsync(c, p, tz))));
dash.MapGet("/list", async (HttpContext ctx, Database db) => await V2.DashboardAsync(ctx, db, async (c, p, tz) =>
{
    string figure = ctx.Request.Query["figure"].ToString();
    var rows = Dashboard.LaptopFigures.ContainsKey(figure)
        ? await Dashboard.LaptopListAsync(c, p, tz, figure)
        : await Dashboard.InspectionListAsync(c, p, tz, string.IsNullOrEmpty(figure) ? "total_inspections" : figure,
            V2.Q(ctx, "usb"), V2.Q(ctx, "serial"), V2.Q(ctx, "operator"));
    return ApiReply.Ok(new Dictionary<string, object> { ["figure"] = figure, ["count"] = (long)rows.Count, ["rows"] = rows.Cast<object>().ToList() });
}));
dash.MapGet("/daily", async (HttpContext ctx, Database db) => await V2.DashboardAsync(ctx, db, async (c, p, tz) =>
    ApiReply.Ok(new Dictionary<string, object> { ["days"] = (await Dashboard.DailyAsync(c, p, tz)).Cast<object>().ToList() })));
dash.MapGet("/usbs", async (HttpContext ctx, Database db) => await V2.DashboardAsync(ctx, db, async (c, p, tz) =>
    ApiReply.Ok(new Dictionary<string, object> { ["usbs"] = (await Dashboard.UsbTableAsync(c, p, tz)).Cast<object>().ToList() })));
dash.MapGet("/laptops/{id:guid}", async (Guid id, Database db) =>
{
    await using var c = await db.OpenAsync();
    var r = await Dashboard.LaptopAsync(c, id, await Dashboard.TimeZoneAsync(c));
    return (r == null ? ApiReply.Error(404, "NOT_FOUND", "No such laptop.") : ApiReply.Ok(r)).ToResult();
});
dash.MapGet("/inspections/{id:guid}", async (Guid id, Database db) =>
{
    await using var c = await db.OpenAsync();
    var r = await Dashboard.InspectionAsync(c, id);
    return (r == null ? ApiReply.Error(404, "NOT_FOUND", "No such inspection.") : ApiReply.Ok(r)).ToResult();
});

admin2.MapPut("/test-definitions", async (HttpContext ctx, Database db) =>
{
    string body = await V2.ReadBodyAsync(ctx, 1024 * 1024);
    if (body == null) return ApiReply.Error(413, "TOO_LARGE", "Too large.").ToResult();
    await using var conn = await db.OpenAsync();
    return (await TestDefinitionStore.PublishAsync(conn, body, AdminAuth.Actor(ctx).UserId)).ToResult();
});

// ---- dashboard pages (administrator sign-in, read-only, no scripts)
var web = app.MapGroup("/dashboard").AddEndpointFilter(async (ctx, next) =>
{
    object result;
    try { result = await NextWithHeaders(ctx, next); }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        ctx.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>().LogError(ex, "Dashboard page failed");
        return DashboardPages.Error(500, "Something went wrong", "The page could not be shown. Nothing was changed. Try again; if it keeps happening, tell an administrator.");
    }
    return result is IResult r && r.GetType().Name.StartsWith("NotFound", StringComparison.Ordinal)
        ? DashboardPages.Error(404, "Not found", "There is no such page or record.")
        : result;
});
web.MapFallback(() => DashboardPages.Error(404, "Not found", "There is no such page."));

static async ValueTask<object> NextWithHeaders(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
{
    var h = ctx.HttpContext.Response.Headers;
    h["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h["Cache-Control"] = "no-store";
    return await next(ctx);
}
web.MapGet("/login", () => DashboardPages.Login(null));
web.MapPost("/login", async (HttpContext ctx, Database db) =>
{
    if (!ctx.Request.HasFormContentType) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    await using var conn = await db.OpenAsync();
    var (token, problem) = await DashboardAuth.SignInAsync(conn, form["user"].ToString(), form["password"].ToString());
    if (token == null) return DashboardPages.Login(problem ?? "Sign-in failed.");
    ctx.Response.Cookies.Append(DashboardAuth.Cookie, token, DashboardAuth.CookieOptions(ctx));
    return Results.Redirect("/dashboard");
});
web.MapPost("/logout", async (HttpContext ctx, Database db) => { await DashboardAuth.SignOutAsync(ctx, db); return Results.Redirect("/dashboard/login"); });

async Task<IResult> Signed(HttpContext ctx, Database db, Func<ServerUser, Npgsql.NpgsqlConnection, ReportPeriod, string, Task<IResult>> page)
{
    var user = await DashboardAuth.CurrentAsync(ctx, db);
    if (user == null) return Results.Redirect("/dashboard/login");
    await using var c = await db.OpenAsync();
    string tz = await Dashboard.TimeZoneAsync(c);
    ReportPeriod p;
    try { p = ReportPeriod.Parse(V2.Q(ctx, "period"), V2.Q(ctx, "from"), V2.Q(ctx, "to"), await Dashboard.TodayAsync(c, tz)); }
    catch (ArgumentException ex) { return DashboardPages.Page("Error", "<p class=\"bad\">" + System.Net.WebUtility.HtmlEncode(ex.Message) + "</p>", user); }
    return await page(user, c, p, tz);
}

web.MapGet("", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Overview", DashboardPages.Overview(p, await Dashboard.SummaryAsync(c, p, tz), await Dashboard.UsbTableAsync(c, p, tz), await Dashboard.DailyAsync(c, p, tz)), u)));
web.MapGet("/usbs", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("USB devices", "<h2>USB devices</h2>" + DashboardPages.UsbTable(await Dashboard.UsbTableAsync(c, p, tz)), u)));
web.MapGet("/list", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    string figure = V2.Q(ctx, "figure") ?? "total_inspections";
    string usb = V2.Q(ctx, "usb"), serial = V2.Q(ctx, "serial"), op = V2.Q(ctx, "operator");
    if (!Dashboard.Figures.ContainsKey(figure) && !Dashboard.LaptopFigures.ContainsKey(figure))
        return DashboardPages.Page("Error", "<p class=\"bad\">Unknown figure.</p>", u);
    var rows = Dashboard.LaptopFigures.ContainsKey(figure) ? await Dashboard.LaptopListAsync(c, p, tz, figure) : await Dashboard.InspectionListAsync(c, p, tz, figure, usb, serial, op);
    string extra = (usb == null ? "" : "&usb=" + Uri.EscapeDataString(usb)) + (serial == null ? "" : "&serial=" + Uri.EscapeDataString(serial)) + (op == null ? "" : "&operator=" + Uri.EscapeDataString(op));
    return DashboardPages.Page("List", DashboardPages.List(p, figure, rows, extra), u);
}));
web.MapGet("/laptops/{id:guid}", (HttpContext ctx, Guid id, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var l = await Dashboard.LaptopAsync(c, id, tz);
    return l == null ? Results.NotFound() : DashboardPages.Page("Laptop", DashboardPages.Laptop(l), u);
}));
web.MapGet("/inspections/{id:guid}", (HttpContext ctx, Guid id, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var i = await Dashboard.InspectionAsync(c, id);
    return i == null ? Results.NotFound() : DashboardPages.Page("Inspection", DashboardPages.Inspection(i), u);
}));

app.Run();
return 0;

public partial class Program { }

internal static class V2
{
    /// <summary>
    /// The caller's address for rate limiting. X-Forwarded-For is believed only from a proxy on this host
    /// (the deployment design puts the TLS proxy in front on the same machine); otherwise the socket address.
    /// </summary>
    public static string ClientAddress(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote == null || System.Net.IPAddress.IsLoopback(remote))
        {
            string fwd = ctx.Request.Headers["X-Forwarded-For"].ToString();
            string first = fwd.Split(',')[0].Trim();
            if (first.Length > 0 && System.Net.IPAddress.TryParse(first, out var ip)) return ip.ToString();
        }
        return remote?.ToString() ?? "local";
    }

    public static string Q(HttpContext ctx, string key) { string v = ctx.Request.Query[key].ToString(); return string.IsNullOrWhiteSpace(v) ? null : v.Trim(); }

    /// <summary>Resolves ?period=&amp;from=&amp;to= in the reporting time zone and runs a dashboard query.</summary>
    public static async Task<IResult> DashboardAsync(HttpContext ctx, Database db, Func<Npgsql.NpgsqlConnection, ReportPeriod, string, Task<ApiReply>> query)
    {
        await using var c = await db.OpenAsync();
        string tz = await Dashboard.TimeZoneAsync(c);
        ReportPeriod p;
        try { p = ReportPeriod.Parse(Q(ctx, "period"), Q(ctx, "from"), Q(ctx, "to"), await Dashboard.TodayAsync(c, tz)); }
        catch (ArgumentException ex) { return ApiReply.Error(400, "INVALID_PERIOD", ex.Message).ToResult(); }
        try { return (await query(c, p, tz)).ToResult(); }
        catch (ArgumentException ex) { return ApiReply.Error(400, "INVALID_REQUEST", ex.Message).ToResult(); }
    }

    /// <summary>Reads the request body as UTF-8 text; null when it is larger than <paramref name="maxBytes"/>.</summary>
    public static async Task<string> ReadBodyAsync(HttpContext ctx, int maxBytes)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(buffer)) > 0)
        {
            if (ms.Length + n > maxBytes) return null;
            ms.Write(buffer, 0, n);
        }
        return new System.Text.UTF8Encoding(false, false).GetString(ms.ToArray());
    }

    /// <summary>Reads a small JSON object body; null when the body is empty, too large or not an object.</summary>
    public static async Task<Dictionary<string, object>> ReadObjectAsync(HttpContext ctx)
    {
        string body = await ReadBodyAsync(ctx, 256 * 1024);
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return BBTech.Core.Records.LenientJson.ParseObject(body); } catch (FormatException) { return null; }
    }
}
