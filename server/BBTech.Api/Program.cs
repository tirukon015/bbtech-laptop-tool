using BBTech.Api;
using BBTech.Api.Data;
using Microsoft.AspNetCore.Http.Json;
using BBTech.Core.Records;
using Npgsql;

// ---------------------------------------------------------------------------------------------
// Command-line tools (run on the server host, never exposed over HTTP):
//   BBTech.Api migrate
//   BBTech.Api check-auth-config                                 (Google and SMTP settings: what is set, what is missing)
//   BBTech.Api create-user <userId> "<Name>" "<Role>"            (bootstrap the first Super Admin)
//   BBTech.Api create-workstation "<name>" [--admin]             (prints the API key ONCE)
// Without arguments the API runs.
// ---------------------------------------------------------------------------------------------
if (args.Length > 0 && args[0] == "check-auth-config")
{
    // Reads the same settings as the server and names what is missing. Never prints a value; touches neither the database nor the network.
    string envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
    var cb = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).AddJsonFile("appsettings." + envName + ".json", optional: true).AddEnvironmentVariables();
    AuthOptions.AddAliases(cb);
    var findings = AuthOptions.Read(cb.Build(), envName == "Development").Report().ToList();
    foreach (var (good, text) in findings) Console.WriteLine((good ? "ok       " : "PROBLEM  ") + text);
    return findings.All(f => f.Ok) ? 0 : 1;
}
// verify-release <exe> ["expected publisher"]: checks a program's digital signature without a database. Exit 0 only when it holds.
if (args.Length >= 2 && args[0] == "verify-release")
{
    if (!File.Exists(args[1])) { Console.Error.WriteLine("No such file: " + args[1]); return 2; }
    var s = BBTech.Core.Security.Authenticode.Inspect(args[1]);
    string want = args.Length > 2 ? args[2] : "";
    bool ok = s.Valid && (want.Length == 0 || s.IsBy(want));
    Console.WriteLine("file        : " + Path.GetFileName(args[1]));
    Console.WriteLine("sha256      : " + BBTech.Core.Records.AppUpdater.HashFile(args[1]));
    Console.WriteLine("signed      : " + (s.Signed ? "yes" : "NO"));
    Console.WriteLine("intact      : " + (s.Intact ? "yes" : "NO"));
    Console.WriteLine("digest      : " + s.DigestAlgorithm);
    Console.WriteLine("publisher   : " + s.Publisher + (want.Length == 0 ? "" : s.IsBy(want) ? " (as expected)" : " (EXPECTED " + want + ")"));
    Console.WriteLine("certificate : " + s.Subject);
    Console.WriteLine("issuer      : " + s.Issuer);
    Console.WriteLine("thumbprint  : " + s.Thumbprint);
    Console.WriteLine("valid until : " + (s.NotAfterUtc?.ToString("yyyy-MM-dd") ?? ""));
    Console.WriteLine("timestamp   : " + (s.Timestamped ? s.TimestampUtc?.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "NONE"));
    Console.WriteLine("chain trust : " + (s.TrustedByWindows == null ? "not checked here (Windows decides; see build/verify-release.ps1)" : s.TrustedByWindows == true ? "trusted by Windows" : "NOT TRUSTED by Windows"));
    Console.WriteLine("result      : " + (ok ? "PASS" : "FAIL" + (s.Problem.Length > 0 ? ": " + s.Problem : want.Length > 0 && !s.IsBy(want) ? ": wrong publisher" : "")));
    return ok ? 0 : 1;
}
if (args.Length > 0 && args[0] is "migrate" or "create-user" or "create-workstation" or "assign-operators" or "set-dashboard-password" or "publish-release" or "set-release-publisher" or "retire-account" or "reset-two-step")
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
        string password = (Console.ReadLine() ?? "").TrimStart((char)0xFEFF);   // Windows PowerShell pipes may add a byte-order mark
        await using var conn = await db.OpenAsync();
        try { await DashboardAuth.SetPasswordAsync(conn, args[1], password, "cli"); Console.WriteLine("Dashboard password set for " + args[1] + "."); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    else if (args[0] == "retire-account" && args.Length >= 2)
    {
        // retire-account <userId> ["reason"]: the account can never sign in again and is marked inactive; its history stays.
        await using var conn = await db.OpenAsync();
        string problem = await HubAccounts.RetireAsync(conn, args[1], "cli", "Server administrator", args.Length >= 3 ? args[2] : "");
        if (problem != null) { Console.Error.WriteLine(problem); return 1; }
        Console.WriteLine("Account " + args[1] + " retired: sign-in removed, sessions ended, marked inactive.");
    }
    else if (args[0] == "reset-two-step" && args.Length >= 2)
    {
        // reset-two-step <userId>: for a lost phone. The account signs in with its password alone until it sets two-step up again.
        await using var conn = await db.OpenAsync();
        bool was = await TwoStep.DisableAsync(conn, args[1], "cli", "Server administrator", "reset on the server");
        Console.WriteLine(was ? "Two-step sign-in switched off for " + args[1] + "." : args[1] + " did not have two-step sign-in.");
    }
    else if (args[0] == "publish-release" && args.Length >= 3)
    {
        // publish-release <path-to-exe> <x.y.z> [channel] ["notes"]: stores the file and its SHA-256 for USBs to update from.
        await using var conn = await db.OpenAsync();
        var r = await AppReleases.PublishAsync(conn, AppReleases.StoreDir(config), args[1], args[2], args.Length > 3 ? args[3] : "stable", args.Length > 4 ? args[4] : "", "cli");
        if (r.Status >= 300) { Console.Error.WriteLine(r.Body.GetValueOrDefault("message")); return 1; }
        Console.WriteLine("Release " + args[2] + " published (sha256 " + r.Body["sha256"] + ", " + r.Body["size_bytes"] + " bytes, " + ((bool)r.Body["signed"] ? "signed by " + r.Body["publisher"] : "UNSIGNED") + ").");
    }
    else if (args[0] == "set-release-publisher" && args.Length >= 2)
    {
        await using var conn = await db.OpenAsync();
        var r = await AppReleases.SetPublisherAsync(conn, args[1], "cli");
        if (r.Status >= 300) { Console.Error.WriteLine(r.Body.GetValueOrDefault("message")); return 1; }
        Console.WriteLine("Stable releases must now be signed by: " + r.Body["publisher"]);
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
AuthOptions.AddAliases(builder.Configuration);
builder.Services.Configure<JsonOptions>(o => ApiJson.Configure(o.SerializerOptions));
builder.Services.AddSingleton(sp => new Database(builder.Configuration.GetConnectionString("Postgres")));
builder.Services.AddSingleton<SyncProcessor>();
var itmsOptions = builder.Configuration.GetSection("Itms").Get<ItmsRelayOptions>() ?? new ItmsRelayOptions();
builder.Services.AddSingleton(itmsOptions);
builder.Services.AddSingleton(sp => new ItmsRelay(sp.GetRequiredService<Database>(), itmsOptions, Outbound.Client(TimeSpan.FromSeconds(130)), sp.GetRequiredService<ILogger<ItmsRelay>>()));
if (!string.Equals(builder.Configuration["Itms:RelayWorker"], "false", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<ItmsRelayService>();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 20 * 1024 * 1024);
var hubOptions = builder.Configuration.GetSection("Hub").Get<InspectionHubOptions>() ?? new InspectionHubOptions();
if (hubOptions.Problem() is string hubProblem) throw new InvalidOperationException(InspectionHub.Name + ": " + hubProblem);
builder.Services.AddSingleton(hubOptions);
// Encryption keys for secrets the Hub must give back (Wi-Fi passwords). Kept outside the release folders so a
// deploy or rollback never loses them; Hub:KeyDirectory is set in the server's environment file.
string keyDir = builder.Configuration["Hub:KeyDirectory"];
if (string.IsNullOrWhiteSpace(keyDir)) keyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "bbtech-inspection-hub", "keys");
Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions.SetApplicationName(
    Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions.PersistKeysToFileSystem(
        builder.Services.AddDataProtection(), new DirectoryInfo(keyDir)), "bbtech-inspection-hub");
DashboardPages.PublicBaseUrl = hubOptions.PublicBaseUrl;

// ---- sign-in and email (Google and SMTP are optional; a missing or wrong setting switches only that part off)
var authOptions = AuthOptions.Read(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton<HubEmail>();
builder.Services.AddSingleton<IEmailTransport, SmtpTransport>();
builder.Services.AddSingleton(sp => new GoogleSignIn(authOptions, new HttpClient { Timeout = TimeSpan.FromSeconds(15) }, sp.GetRequiredService<ILogger<GoogleSignIn>>()));
builder.Services.AddHostedService<EmailWorker>();
if (!string.Equals(builder.Configuration["Integrations:Worker"], "false", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<PerformanceWorker>();
builder.Services.AddSingleton(new IntegrationHttp(Outbound.Client(TimeSpan.FromSeconds(130))));
HardwareApi.AddRateLimit(builder.Services);

var app = builder.Build();
foreach (var (good, text) in authOptions.Report())
    if (good) app.Logger.LogInformation("{Setting}", text); else app.Logger.LogError("{Setting}", text);
WifiStore.Protector = Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.CreateProtector(
    app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), "bbtech.wifi-password.v1");
IntegrationStore.Protector = Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.CreateProtector(
    app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), "bbtech.integration-secret.v1");
TwoStep.Protector = Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.CreateProtector(
    app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), "bbtech.two-step.v1");
await app.Services.GetRequiredService<Database>().MigrateAsync();

if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    // Plain HTTP only from this machine (development / a TLS-terminating reverse proxy on the same host).
    // (A null remote address only occurs for the in-process test host.)
    var remote = ctx.Connection.RemoteIpAddress;
    // The forwarded-protocol header is believed only from this machine (V2.ViaHttps): a remote caller cannot claim HTTPS with a header.
    if (!ctx.Request.IsHttps && remote != null && !System.Net.IPAddress.IsLoopback(remote))
    {
        ctx.Response.StatusCode = 403;
        await ctx.Response.WriteAsync("HTTPS required");
        return;
    }
    // TLS ends at Cloudflare, so UseHsts never fires: send HSTS when the local proxy reports the original request was HTTPS.
    if (V2.ViaHttps(ctx)) ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000";
    await next();
});

// What each request cost, for the browser's network panel (Server-Timing) and, when it was slow, for the log.
app.Use(async (ctx, next) =>
{
    var cost = RequestCost.Begin(); long started = System.Diagnostics.Stopwatch.GetTimestamp();
    ctx.Response.OnStarting(() =>
    {
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        ctx.Response.Headers["Server-Timing"] = FormattableString.Invariant($"app;dur={ms:0.0}, db;dur={cost.DbMs:0.0};desc=\"{cost.Queries} queries\"");
        return Task.CompletedTask;
    });
    await next();
    double total = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    if (total >= 500) app.Logger.LogWarning("Slow request: {Method} {Path} took {Ms:0} ms ({Queries} queries, {DbMs:0} ms in the database)", ctx.Request.Method, ctx.Request.Path.Value, total, cost.Queries, cost.DbMs);
});

app.UseRateLimiter();

// The site root opens the Hub: /dashboard shows the overview when signed in, otherwise redirects to the sign-in page.
app.MapGet("/", () => Results.Redirect("/dashboard"));

app.MapGet("/health", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    await using var cmd = new NpgsqlCommand("SELECT 1", conn);
    await cmd.ExecuteScalarAsync();
    return Results.Ok(new { status = "ok", service = InspectionHub.Name });
});

var v1 = app.MapGroup("/v1").RequireRateLimiting(HardwareApi.DevicePolicy).AddEndpointFilter<WorkstationAuth>().AddEndpointFilter<LegacyUsbGate>();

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
    string error = await AdminOps.RoleProblemAsync(conn, AdminAuth.Actor(ctx), req?.UserId, req?.Role, signedIn: false) ?? await AdminOps.UpsertUserAsync(conn, req, AdminAuth.Actor(ctx).UserId);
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
    var reply = await UsbEnrollment.RedeemAsync(conn, b.GetValueOrDefault("code") as string, V2.ClientAddress(ctx), b.GetValueOrDefault("app_version") as string,
        b.GetValueOrDefault("computer_id") as string, b.GetValueOrDefault("computer_name") as string, b.GetValueOrDefault("computer_model") as string);
    ctx.Response.Headers["Cache-Control"] = "no-store";
    return reply.ToResult();
}).RequireRateLimiting(HardwareApi.EnrollPolicy);

var v2 = app.MapGroup("/v2").RequireRateLimiting(HardwareApi.DevicePolicy).AddEndpointFilter<WorkstationAuth>().AddEndpointFilter<InstallationGate>();

HardwareApi.Map(app, v2);
v2.MapPost("/inspections", async (HttpContext ctx, Database db) =>
{
    string body = await V2.ReadBodyAsync(ctx, InspectionStore.MaxEnvelopeBytes);
    if (body == null) return ApiReply.Error(413, "TOO_LARGE", "The record is larger than the server accepts.").ToResult();
    var ws = WorkstationAuth.Current(ctx);
    var reply = await InspectionStore.IngestAsync(db, ws, body);
    if (reply.Status >= 400) await InspectionStore.RecordRefusedUploadAsync(db, ws, reply);
    return reply.ToResult();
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
    if (await InspectionStore.OwnershipRefusalAsync(conn, WorkstationAuth.Current(ctx), id) is ApiReply refused) return refused.ToResult();
    return (await InspectionStore.AddClientEventsAsync(conn, id, revision, body)).ToResult();
});
v2.MapPost("/inspections/{id}/itms", async (HttpContext ctx, string id, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    var ws = WorkstationAuth.Current(ctx);
    if (await InspectionStore.OwnershipRefusalAsync(conn, ws, id) is ApiReply refused) return refused.ToResult();
    // Who asked is decided by the server (the USB or key), with the client's note only as a suffix.
    var caller = await UsbRegistry.ForWorkstationAsync(conn, null, ws.Id);
    string note = (body?.GetValueOrDefault("requested_by") as string ?? "").Trim();
    string by = (caller?.RegistrationId ?? ws.Name) + (note.Length == 0 ? "" : " (" + (note.Length > 60 ? note.Substring(0, 60) : note) + ")");
    return (await InspectionStore.RequestItmsAsync(conn, id, by)).ToResult();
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

v2.MapGet("/directory", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var d = await StaffDirectoryStore.BuildAsync(conn);
    ctx.Response.Headers["X-BBTech-Sha256"] = d.Sha256;
    return Results.Text(d.ToJson(), "application/json", System.Text.Encoding.UTF8);
});
v2.MapPost("/usb/pin-reset", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.").ToResult();
    return (await PinResets.RedeemAsync(conn, usb, b.GetValueOrDefault("code") as string)).ToResult();
});
v2.MapPost("/usb/admin-authorization", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.").ToResult();
    return (await PinResets.RedeemAsync(conn, usb, b.GetValueOrDefault("code") as string, PinResets.Technician)).ToResult();
});
v2.MapGet("/wifi-networks", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var w = await WifiStore.BuildAsync(conn);
    ctx.Response.Headers["X-BBTech-Sha256"] = w.Sha256;
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Text(w.ToJson(), "application/json", System.Text.Encoding.UTF8);
});
// Sending to ITMS: the permission is separate from activation. The specifications go from the laptop straight to ITMS;
// the Hub only says whether this USB may send, hands a permitted USB the address and key, and records the outcome.
v2.MapGet("/itms/permission", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    ctx.Response.Headers.CacheControl = "no-store";
    return ApiReply.Ok(ItmsPermission.Public(await ItmsPermission.StateAsync(conn, usb))).ToResult();
});
v2.MapGet("/itms/credential", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    ctx.Response.Headers.CacheControl = "no-store";
    return (await ItmsPermission.CredentialAsync(conn, usb)).ToResult();
});
v2.MapPost("/itms/submissions", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    return (await ItmsPermission.ReportAsync(conn, usb, b)).ToResult();
});
v2.MapPost("/laptops/work-events", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    return (await LaptopWork.RecordWorkEventAsync(conn, usb, b)).ToResult();
});
v2.MapGet("/laptops/work-status", async (string identity_key, HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    return (await LaptopWork.StatusForUsbAsync(conn, usb, identity_key)).ToResult();
});
v2.MapGet("/config", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    var usb = await UsbRegistry.ForWorkstationAsync(conn, null, WorkstationAuth.Current(ctx).Id);
    if (usb == null) return ApiReply.Error(404, "USB_NOT_REGISTERED", "This key does not belong to a registered USB.").ToResult();
    return Results.Text((await RemoteConfigStore.EffectiveAsync(conn, usb.RegistrationId, usb.Department)).ToJson(), "application/json");
});
v2.MapPost("/usb/events", async (HttpContext ctx, Database db) =>
{
    var body = await V2.ReadObjectAsync(ctx);
    await using var conn = await db.OpenAsync();
    return (await UsbClientEvents.RecordAsync(conn, WorkstationAuth.Current(ctx), body)).ToResult();
});
v2.MapGet("/updates/latest", async (string channel, string current, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return (await AppReleases.LatestAsync(conn, channel, current)).ToResult();
});
v2.MapGet("/updates/{version}/file", async (string version, Database db, IConfiguration config) =>
{
    await using var conn = await db.OpenAsync();
    var file = await AppReleases.FileAsync(conn, AppReleases.StoreDir(config), version);
    return file == null ? ApiReply.Error(404, "RELEASE_NOT_FOUND", "No active release with that version.").ToResult()
        : Results.File(file.Value.Path, "application/octet-stream", "BBTech.LaptopTool.exe");
});

var admin2 = v2.MapGroup("/admin").AddEndpointFilter<AdminAuth>();
admin2.MapGet("/config", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(new { versions = await RemoteConfigStore.ListAsync(conn), keys = RemoteSettings.Keys });
});
admin2.MapPost("/config", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await RemoteConfigStore.PublishAsync(conn, b.GetValueOrDefault("scope") as string, b.GetValueOrDefault("target") as string,
        b.GetValueOrDefault("settings") as Dictionary<string, object>, b.GetValueOrDefault("note") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/config/{version:long}/deactivate", async (HttpContext ctx, long version, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return (await RemoteConfigStore.DeactivateAsync(conn, version, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapGet("/releases", async (Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(new { releases = await AppReleases.ListAsync(conn) });
});
admin2.MapPost("/releases/{version}/status", async (HttpContext ctx, string version, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await AppReleases.SetStatusAsync(conn, version, b.GetValueOrDefault("status") as string, b.GetValueOrDefault("reason") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapGet("/usb/{registrationId}/events", async (string registrationId, Database db) =>
{
    await using var conn = await db.OpenAsync();
    return Results.Ok(new { events = await HubQueries.UsbEventsAsync(conn, registrationId, null, 500), sync = await HubQueries.SyncLogAsync(conn, registrationId, 200) });
});
admin2.MapGet("/departments", async (Database db) => { await using var c = await db.OpenAsync(); return ApiReply.Ok(new() { ["departments"] = (await StaffDirectoryStore.DepartmentsAsync(c)).Cast<object>().ToList() }).ToResult(); });
admin2.MapPost("/departments", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var c = await db.OpenAsync();
    return (await StaffDirectoryStore.UpsertDepartmentAsync(c, b.GetValueOrDefault("code") as string, b.GetValueOrDefault("name") as string, b.GetValueOrDefault("workflow") as string,
        b.GetValueOrDefault("sort_order") is long o ? (int)Math.Clamp(o, -1, 100000) : 0, b.GetValueOrDefault("active") is not false, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/employees/{id}/active", async (HttpContext ctx, string id, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var c = await db.OpenAsync();
    if (await AdminOps.RoleProblemAsync(c, AdminAuth.Actor(ctx), id, null, signedIn: false) is { } problem) return ApiReply.Error(403, "SUPER_ADMIN_ONLY", problem).ToResult();
    return (await StaffDirectoryStore.SetEmployeeActiveAsync(c, id, b.GetValueOrDefault("active") is true, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapGet("/directory", async (Database db) => { await using var c = await db.OpenAsync(); var d = await StaffDirectoryStore.BuildAsync(c); return Results.Text(d.ToJson(), "application/json"); });
admin2.MapGet("/installations", async (HttpContext ctx, Database db) =>
{
    await using var c = await db.OpenAsync();
    string usb = V2.Q(ctx, "usb");
    return ApiReply.Ok(new() { ["installations"] = (await Installations.ListAsync(c, string.IsNullOrEmpty(usb) ? null : usb)).Cast<object>().ToList() }).ToResult();
});
admin2.MapPost("/installations/{id}/status", async (HttpContext ctx, string id, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var c = await db.OpenAsync();
    return (await Installations.SetStatusAsync(c, id, b.GetValueOrDefault("status") as string, b.GetValueOrDefault("reason") as string, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{id}/accept-identity", async (HttpContext ctx, string id, Database db) =>
{
    await using var c = await db.OpenAsync();
    return (await UsbRegistry.AcceptIdentityAsync(c, id, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{id}/technician-code", async (HttpContext ctx, string id, Database db) =>
{
    await using var c = await db.OpenAsync();
    return (await PinResets.CreateAsync(c, id, AdminAuth.Actor(ctx).UserId, PinResets.Technician)).ToResult();
});
admin2.MapPost("/departments/{code}/tasks", async (HttpContext ctx, string code, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var c = await db.OpenAsync();
    var f = new WorkConfig.TaskForm
    {
        Department = code, Id = b.GetValueOrDefault("id") as string, Name = b.GetValueOrDefault("name") as string,
        Instructions = b.GetValueOrDefault("instructions") as string ?? "", ExpectedResult = b.GetValueOrDefault("expected_result") as string ?? "",
        Mandatory = b.GetValueOrDefault("mandatory") is true, SkipAllowed = b.GetValueOrDefault("skip_allowed") is true,
        Order = b.GetValueOrDefault("order") is long o ? (int)o : 0, Evidence = b.GetValueOrDefault("evidence") as string ?? EvidenceRequirement.None,
    };
    return (await WorkConfig.SaveTaskAsync(c, f, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/wifi-networks", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var c = await db.OpenAsync();
    return (await WifiStore.UpsertAsync(c, b.GetValueOrDefault("ssid") as string, b.GetValueOrDefault("security") as string, b.GetValueOrDefault("password") as string,
        b.GetValueOrDefault("hidden") is true, b.GetValueOrDefault("active") is not false, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapPost("/usb/{id}/pin-reset", async (HttpContext ctx, string id, Database db) =>
{
    await using var c = await db.OpenAsync();
    return (await PinResets.CreateAsync(c, id, AdminAuth.Actor(ctx).UserId)).ToResult();
});
admin2.MapGet("/analytics", async (HttpContext ctx, Database db) =>
{
    await using var conn = await db.OpenAsync();
    string tz = await Dashboard.TimeZoneAsync(conn);
    ReportPeriod p;
    try { p = ReportPeriod.Parse(V2.Q(ctx, "period"), V2.Q(ctx, "from"), V2.Q(ctx, "to"), await Dashboard.TodayAsync(conn, tz)); }
    catch (ArgumentException ex) { return ApiReply.Error(400, "INVALID_PERIOD", ex.Message).ToResult(); }
    return Results.Ok(new Dictionary<string, object>
    {
        ["period"] = p.Name, ["from"] = p.From.ToString("yyyy-MM-dd"), ["to"] = p.ToExclusive.AddDays(-1).ToString("yyyy-MM-dd"),
        ["hardware_tests"] = await HubQueries.TestOutcomesAsync(conn, p, tz, "HARDWARE"),
        ["software_qc_tests"] = await HubQueries.TestOutcomesAsync(conn, p, tz, "SOFTWARE_QC"),
        ["departments"] = await HubQueries.GroupedAsync(conn, p, tz, "department"),
        ["operators"] = await HubQueries.GroupedAsync(conn, p, tz, "operator"),
        ["models"] = await HubQueries.GroupedAsync(conn, p, tz, "model"),
    });
});
admin2.MapPost("/usb", async (HttpContext ctx, Database db) =>
{
    var b = await V2.ReadObjectAsync(ctx) ?? new();
    await using var conn = await db.OpenAsync();
    return (await UsbRegistry.RegisterAsync(conn, b.GetValueOrDefault("label") as string, b.GetValueOrDefault("department") as string,
        "", b.GetValueOrDefault("notes") as string, AdminAuth.Actor(ctx).UserId)).ToResult();   // "assigned_to" is accepted but ignored: USBs are shared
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
    var b = await V2.ReadObjectAsync(ctx);
    string value = b?.GetValueOrDefault("value") as string;
    if (PlatformSettings.EditProblem(key, value) is string problem)
        return ApiReply.Error(400, PlatformSettings.Editable.Contains(key) ? "INVALID_VALUE" : "NOT_EDITABLE", problem).ToResult();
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
    DashboardPages.Theme = ctx.HttpContext.Request.Cookies[DashboardPages.ThemeCookie];
    DashboardPages.MiniNav = ctx.HttpContext.Request.Cookies[DashboardPages.NavCookie] == "mini";
    DashboardPages.CurrentPath = ctx.HttpContext.Request.Path + ctx.HttpContext.Request.QueryString.Value;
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
// Light, Dark or System theme for the administrator's browser (a cookie; no scripts). Only local dashboard paths are accepted as "back".
static string BackPath(HttpContext ctx)
{
    string back = V2.Q(ctx, "back") ?? "/dashboard";
    return back.StartsWith("/dashboard", StringComparison.Ordinal) && !back.Contains('\\') ? back : "/dashboard";
}
web.MapGet("/nav", (HttpContext ctx) =>
{
    // hub.js writes the same cookie, so it is readable by the page; it holds only "mini" or "full".
    ctx.Response.Cookies.Append(DashboardPages.NavCookie, V2.Q(ctx, "mode") == "mini" ? "mini" : "full", new CookieOptions { Path = "/dashboard", MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, Secure = V2.ViaHttps(ctx) });
    return Results.Redirect(BackPath(ctx));
});
web.MapGet("/theme", (HttpContext ctx) =>
{
    string mode = V2.Q(ctx, "mode") is "light" or "dark" ? V2.Q(ctx, "mode") : "system", back = BackPath(ctx);
    ctx.Response.Cookies.Append(DashboardPages.ThemeCookie, mode, new CookieOptions { Path = "/dashboard", MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, HttpOnly = true, Secure = V2.ViaHttps(ctx) });
    return Results.Redirect(back);
});

static async ValueTask<object> NextWithHeaders(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
{
    var h = ctx.HttpContext.Response.Headers;
    h["Content-Security-Policy"] = "default-src 'none'; style-src 'self'; script-src 'self'; img-src 'self'; font-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h["Cache-Control"] = "no-store";
    // 2.10.0: a page whose link the pointer rests on is fetched before the click, so the click shows it at once (Chromium
    // browsers; others ignore it). Links that change something on a GET, sign-in links and downloads are never fetched early.
    if (ctx.HttpContext.Request.Path.StartsWithSegments("/dashboard") && !ctx.HttpContext.Request.Path.StartsWithSegments("/dashboard/assets"))
        h["Speculation-Rules"] = "\"" + HubAssets.Url("speculation.json") + "\"";
    return await next(ctx);
}
AuthRoutes.Map(web);
app.MapGet("/dashboard/assets/{name}", (HttpContext ctx, string name) => HubAssets.Serve(ctx, name));
web.MapPost("/logout", async (HttpContext ctx, Database db) => { await DashboardAuth.SignOutAsync(ctx, db); return Results.Redirect("/dashboard/login?done=out"); });

// Where to go without a valid session: back to the same page after signing in; "expired" only when there was a session before.
static IResult ToSignIn(HttpContext ctx)
{
    string here = HubAccounts.SafeReturn(HttpMethods.IsGet(ctx.Request.Method) ? ctx.Request.Path + ctx.Request.QueryString.Value : null);
    var q = new List<string>();
    if (here != "/dashboard") q.Add("next=" + Uri.EscapeDataString(here));
    if (!string.IsNullOrEmpty(ctx.Request.Cookies[DashboardAuth.Cookie])) q.Add("expired=1");
    return Results.Redirect("/dashboard/login" + (q.Count == 0 ? "" : "?" + string.Join("&", q)));
}

async Task<IResult> Signed(HttpContext ctx, Database db, Func<ServerUser, Npgsql.NpgsqlConnection, ReportPeriod, string, Task<IResult>> page)
{
    var user = await DashboardAuth.CurrentAsync(ctx, db);
    if (user == null) return ToSignIn(ctx);
    await using var c = await db.OpenAsync();
    string tz = await Dashboard.TimeZoneAsync(c);
    HubText.Zone = tz;
    ReportPeriod p;
    var today = await Dashboard.TodayAsync(c, tz);
    DashboardPages.Facts = await NavFacts.LoadAsync(c, today, tz);
    try { p = ReportPeriod.Parse(V2.Q(ctx, "period"), V2.Q(ctx, "from"), V2.Q(ctx, "to"), today); }
    catch (ArgumentException ex) { return DashboardPages.Page("Error", "<p class=\"bad\">" + System.Net.WebUtility.HtmlEncode(ex.Message) + "</p>", user); }
    return await page(user, c, p, tz);
}

web.MapGet("", (HttpContext ctx, Database db, IConfiguration cfg, ItmsRelayOptions itms) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var summary = db.ReadAsync(x => Dashboard.SummaryAsync(x, p, tz)); var overview = db.ReadAsync(x => OverviewData.LoadAsync(x, p, tz, cfg, itms));
    return DashboardPages.Page("Dashboard", DashboardPages.Overview(p, await summary, await overview), u);
}));
web.MapGet("/usbs", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    bool retired = V2.Q(ctx, "retired") == "1"; string q = (V2.Q(ctx, "q") ?? "").Trim();
    var all = await Dashboard.UsbTableAsync(c, p, tz);
    var ready = await ItmsPermission.ReadinessAllAsync(c);
    return DashboardPages.Page("USB devices", HubPages.UsbList(all, retired, q, V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0", ready, V2.Q(ctx, "status") ?? "", V2.Q(ctx, "itms") ?? "") +
        HubPages.RegisterUsbForm(DashboardAuth.Csrf(ctx), await StaffDirectoryStore.DepartmentsAsync(c)), u);
}));
// One page that asks for the reason and confirms a lifecycle action; it posts to the same /status and /revoke routes as the USB's own page.
web.MapGet("/usbs/{id}/action", (HttpContext ctx, string id, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var usb = await HubQueries.UsbAsync(c, id);
    string body = usb == null ? null : HubPages.UsbAction(usb, V2.Q(ctx, "do"), DashboardAuth.Csrf(ctx));
    return body == null ? Results.NotFound() : DashboardPages.Page(id, body, u);
}));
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
    return l == null ? Results.NotFound() : DashboardPages.Page("Laptop", HubPages.Notice(Msg(ctx), Good(ctx)) + DashboardPages.Laptop(l) +
        HubPages.LaptopWorkBlock(DashboardAuth.Csrf(ctx), await LaptopWork.StateAsync(c, id), await LaptopWork.TimelineAsync(c, id), await LaptopWork.ChangesAsync(c, id, false),
            await ActiveEmployeesAsync(c), u.UserId, await LaptopWork.InspectionSessionsAsync(c, id)), u);
}));

// ---- 2.4.0: laptop status, QC approvals, Final QC, hardware change approvals
web.MapGet("/work", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    string status = V2.Q(ctx, "status") ?? "", q = V2.Q(ctx, "q") ?? "";
    if (!LaptopWork.Statuses.Any(s => s.Code == status)) status = "";
    string dept = V2.Q(ctx, "department") ?? "", state = V2.Q(ctx, "state") ?? "";
    if (!LaptopWork.DepartmentColumns.Contains(dept) || !LaptopWork.DepartmentStates.Any(s => s.Code == state)) { dept = ""; state = ""; }
    // 2.10.0: 100 laptops a page (500 at once made a 240 KB page of 9,000 elements at volume).
    const int size = 100; int pg = HardwarePages.PageNumber(ctx);
    var rows = await LaptopWork.ListAsync(c, status, q, dept, state, size, (pg - 1) * size);
    string path = "/dashboard/work?" + string.Join("&", new[] { ("status", status), ("q", q), ("department", dept), ("state", state) }.Where(x => x.Item2.Length > 0).Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2)));
    return DashboardPages.Page("Laptop status", HubPages.LaptopStatus(await LaptopWork.CountsAsync(c), rows, status, q,
        await LaptopWork.DepartmentCountsAsync(c), dept, state, HardwarePages.Pager(path.TrimEnd('?'), pg, size, rows.Count, rows.Count == 0 ? 0 : (long)rows[0]["total"])), u);
}));
web.MapGet("/qc-approvals", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var employees = await Sql.RowsAsync(c, null,
        @"SELECT u.user_id, u.employee_number, u.name, u.qc_approver,
                 coalesce((SELECT string_agg(d.name, ', ' ORDER BY d.name) FROM user_departments ud JOIN departments d ON d.code = ud.department_code WHERE ud.user_id = u.user_id), '') AS departments
          FROM users u WHERE u.active AND u.deleted_at IS NULL AND u.employee_kind = 'EMPLOYEE' ORDER BY u.name");
    return DashboardPages.Page("QC approvals", HubPages.QcApprovals(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), employees,
        (await LaptopWork.QcApproverRefsAsync(c)).ToHashSet(StringComparer.Ordinal), employees.Any(e => (bool)e["qc_approver"]), await LaptopWork.QcDecisionsAsync(c, false)), u);
}));
web.MapPost("/qc-approvals/{id}", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/qc-approvals", await LaptopWork.SetQcApproverAsync(c, id, f["approver"] == "true", u), "Saved. USBs receive the list at their next sync.")));
web.MapGet("/final-qc", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("E-commerce Final QC", HubPages.FinalQcQueue(Msg(ctx), Good(ctx), await LaptopWork.ListAsync(c, "READY_FOR_FINAL_QC", ""),
        await LaptopWork.ListAsync(c, "FINAL_QC_REWORK", ""), await LaptopWork.FinalQcHistoryAsync(c, null)), u)));
web.MapGet("/laptops/{id:guid}/final-qc", (HttpContext ctx, Guid id, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var state = await LaptopWork.StateAsync(c, id);
    return state == null ? Results.NotFound() : DashboardPages.Page("Final QC", HubPages.FinalQcForm(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), state,
        await ActiveEmployeesAsync(c), await LaptopWork.FinalQcHistoryAsync(c, id)), u);
}));
web.MapPost("/laptops/{id:guid}/final-qc", (HttpContext ctx, Guid id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var results = LaptopWork.FinalItems.ToDictionary(i => i.Id, i => f["r_" + i.Id].ToString());
    var notes = LaptopWork.FinalItems.ToDictionary(i => i.Id, i => f["n_" + i.Id].ToString());
    var r = await LaptopWork.RecordFinalQcAsync(c, id, f["employee"], results, notes, f["notes"], f["order"], u);
    return Back(r.Status < 300 ? "/dashboard/laptops/" + id : "/dashboard/laptops/" + id + "/final-qc", r, "Final QC recorded.");
}));
web.MapGet("/changes", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Change approvals", HubPages.ChangeApprovals(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await LaptopWork.ChangesAsync(c, null, true),
        await LaptopWork.ChangesAsync(c, null, false), await LaptopWork.RequiredApprovalsAsync(c), IntegrationStore.MayManage(u), u.UserId), u)));
web.MapPost("/changes/required", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/changes", await LaptopWork.SetRequiredApprovalsAsync(c, f["required"], u), "Saved. It applies to changes recorded from now on.")));
web.MapPost("/laptops/{id:guid}/changes", (HttpContext ctx, Guid id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/laptops/" + id, await LaptopWork.RecordChangeAsync(c, id, f["component"], f["description"], f["reason"], f["old_part"], f["new_part"], f["performed_by"], u),
        "Change recorded. Another administrator must approve it.")));
web.MapPost("/changes/{id:guid}/decide", (HttpContext ctx, Guid id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back(f["back"].ToString().StartsWith("/dashboard/laptops/", StringComparison.Ordinal) && !f["back"].ToString().Contains("//") ? f["back"].ToString() : "/dashboard/changes",
        await LaptopWork.DecideChangeAsync(c, id, f["decision"] == "approve", f["note"], u), f["decision"] == "approve" ? "Approval recorded." : "Change rejected.")));
web.MapGet("/inspections/{id:guid}", (HttpContext ctx, Guid id, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var i = await Dashboard.InspectionAsync(c, id);
    return i == null ? Results.NotFound() : DashboardPages.Page("Inspection", DashboardPages.Inspection(i), u);
}));


async Task<IResult> Posted(HttpContext ctx, Database db, Func<ServerUser, Npgsql.NpgsqlConnection, IFormCollection, Task<IResult>> act)
{
    var user = await DashboardAuth.CurrentAsync(ctx, db);
    if (user == null) return ToSignIn(ctx);
    if (!ctx.Request.HasFormContentType) return DashboardPages.Error(400, "Bad request", "The form could not be read.");
    var form = await ctx.Request.ReadFormAsync();
    if (!DashboardAuth.CsrfOk(ctx, form["csrf"])) return DashboardPages.Error(403, "Form expired", "The form was not sent from this signed-in page. Reload the page and try again.");
    await using var c = await db.OpenAsync();
    if (DashboardAuth.SuperAdminOnly(ctx.Request.Path) && !IntegrationStore.MayManage(user))
    {
        await ServerAudit.WriteAsync(c, null, user.UserId, user.Name, "FORBIDDEN_CHANGE", ctx.Request.Path.Value ?? "", "", "", "Super Admin only", null);
        return DashboardPages.Error(403, "Super Admin only", "Only a Super Admin can change credentials, sign-in accounts, updates or Hub-wide settings. Nothing was changed.");
    }
    return await act(user, c, form);
}
static string Msg(HttpContext ctx) => V2.Q(ctx, "msg");
static bool Good(HttpContext ctx) => V2.Q(ctx, "ok") != "0";
static Task<List<Dictionary<string, object>>> ActiveEmployeesAsync(Npgsql.NpgsqlConnection c) =>
    Sql.RowsAsync(c, null, "SELECT user_id, employee_number, name FROM users WHERE active AND deleted_at IS NULL AND employee_kind = 'EMPLOYEE' ORDER BY name");
static IResult Back(string path, ApiReply r, string okMessage) =>
    Results.Redirect(path + (path.Contains('?') ? "&" : "?") + "ok=" + (r.Status < 300 ? "1" : "0") + "&msg=" +
        Uri.EscapeDataString(r.Status < 300 ? okMessage : (r.Body.GetValueOrDefault("message") as string ?? "The change was refused.")));

AccountRoutes.Map(web, Signed, Posted);
HardwarePages.Map(web, Signed, Posted);
PerformancePages.Map(web, Signed);
UsbGroupRoutes.Map(web, Signed, Posted, Back);
ConnectionRoutes.Map(web, Signed, Posted, Back);
UsbIdentity.Map(web, Signed, Posted, Back);

web.MapPost("/usbs", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await UsbRegistry.RegisterAsync(c, f["label"], f["department"], "", "", u.UserId);   // USBs are shared devices: no assignee
    if (r.Status >= 300) return Back("/dashboard/usbs", r, "");
    string id = (string)r.Body["registration_id"]; // the API key in r.Body is discarded: USBs get their key by enrollment code
    return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, "Registered " + id + ". Create an enrollment code to put it on a USB.");
}));

async Task<IResult> UsbPage(HttpContext ctx, ServerUser u, Npgsql.NpgsqlConnection c, string id, string code, string codeExpires, string message, bool good, string pinResetCode = null)
{
    var usb = await HubQueries.UsbAsync(c, id);
    if (usb == null) return Results.NotFound();
    var cfg = await RemoteConfigStore.EffectiveAsync(c, id, (string)usb["department"]);
    string hwJson = (string)await Sql.ScalarAsync(c, null, "SELECT hardware_identity::text FROM usb_devices WHERE registration_id = @r", ("r", id));
    string hold = (string)await Sql.ScalarAsync(c, null, "SELECT identity_hold FROM usb_devices WHERE registration_id = @r", ("r", id));
    var hw = hwJson == null ? null : CanonicalJson.ParseLenient(hwJson) as Dictionary<string, object>;
    string csrf = DashboardAuth.Csrf(ctx);
    var groups = await UsbGroups.ListAsync(c);
    var readiness = await ItmsPermission.ReadinessAsync(c, id);
    return DashboardPages.Page(id, HubPages.UsbDetail(usb, csrf, code, codeExpires, message, good,
        await HubQueries.UsbEventsAsync(c, id, null, 200), await HubQueries.SyncLogAsync(c, id, 50), await HubQueries.RecentReceiptsAsync(c, id, 25), cfg, readiness.Reason) +
        HubPages.UsbGroupBlock(usb, groups, csrf) +
        HubPages.UsbItms(usb, csrf, IntegrationStore.MayManage(u), await ItmsPermission.RecentAsync(c, id, 25), await IntegrationStore.ListAsync(c), groups, readiness) +
        HubPages.UsbSecurity(id, csrf, await Installations.ListAsync(c, id), hw, pinResetCode, hold), u);
}
web.MapGet("/usbs/{id}", (HttpContext ctx, string id, Database db) => Signed(ctx, db, (u, c, p, tz) => UsbPage(ctx, u, c, id, null, null, Msg(ctx), Good(ctx))));
web.MapPost("/usbs/{id}/enrollment", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    int.TryParse(f["minutes"], out int minutes);
    var r = await UsbEnrollment.CreateAsync(c, id, minutes, u.UserId);
    if (r.Status >= 300) return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, "");
    ctx.Response.Headers.CacheControl = "no-store";
    // Shown in this response only; never put in a URL or stored in clear.
    return await UsbPage(ctx, u, c, id, (string)r.Body["code"], (string)r.Body["expires_at"], "Enrollment code created.", true);
}));
web.MapPost("/usbs/{id}/status", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/usbs/" + Uri.EscapeDataString(id), await UsbRegistry.SetStatusAsync(c, id, f["status"], f["reason"], u.UserId), "Status changed.")));
web.MapPost("/usbs/{id}/itms", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await ItmsPermission.SetAsync(c, id, f["allow"] == "true", f["reason"], u);
    if (r.Status >= 300 || f["allow"] != "true") return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, "Permission withdrawn. The USB stops sending at its next contact with the Hub.");
    // Saying "may now send" when the connection is not ready was what made a granted USB look refused: say exactly what is still missing.
    var (reason, _) = await ItmsPermission.ReadinessAsync(c, id);
    return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, reason.Length == 0
        ? "Authorised. This USB can send to ITMS now; the Laptop Tool picks it up at its next sync, or at once with Refresh permission."
        : "Authorised, saved. Not ready to send yet: " + ItmsReadiness.Message(reason));
}));
web.MapGet("/api", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("API & Environments", HubPages.ApiManagement(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await IntegrationStore.ListAsync(c, true),
        await IntegrationStore.PermissionHoursAsync(c),
        await Sql.RowsAsync(c, null,
            @"SELECT u.registration_id, u.label, u.status, u.itms_granted_by, u.itms_granted_at, u.itms_reason, u.last_seen_at, coalesce(u.integration_code, g.integration_code) AS integration_code, CASE WHEN u.integration_code IS NULL AND g.integration_code IS NOT NULL THEN g.name END AS group_name,
                     i.name AS profile_name, i.environment AS profile_environment
              FROM usb_devices u LEFT JOIN usb_groups g ON g.group_id = u.group_id AND g.archived_at IS NULL
              LEFT JOIN integrations i ON i.kind = 'ITMS' AND i.archived_at IS NULL AND (i.code = coalesce(u.integration_code, g.integration_code) OR (coalesce(u.integration_code, g.integration_code) IS NULL AND i.is_default))
              WHERE u.itms_submit ORDER BY u.registration_id"),
        await ItmsPermission.RecentAsync(c, "", 50),
        await Sql.RowsAsync(c, null, "SELECT occurred_at, actor_name, action, target, old_value, new_value, details FROM audit_logs WHERE action LIKE 'API\\_%' OR action LIKE 'ITMS\\_PERMISSION\\_%' ORDER BY occurred_at DESC LIMIT 100"),
        IntegrationStore.MayManage(u), await IntegrationStore.PathAsync(c),
        PlatformSettings.IsTrue(await PlatformSettings.AllAsync(c), PlatformSettings.RelayEnabled),
        (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM itms_outbox WHERE state IN ('PENDING', 'FAILED', 'UNCONFIRMED')"),
        (long)await Sql.ScalarAsync(c, null, "SELECT count(*) FROM usb_devices WHERE status = 'ACTIVE'")), u)));
web.MapPost("/api/permission-hours", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api", await IntegrationStore.SetPermissionHoursAsync(c, f["hours"], u), "Saved.")));
web.MapPost("/api/path", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api", await IntegrationStore.SetPathAsync(c, f["path"], u), "Saved. Only the chosen way sends to ITMS from now on.")));
web.MapPost("/api/new", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await IntegrationStore.CreateAsync(c, f["name"], f["kind"], f["environment"], u);
    return Back(r.Status == 200 ? "/dashboard/api/" + Uri.EscapeDataString((string)r.Body["code"]) : "/dashboard/api", r, "Profile created, switched off. Enter its address and credential.");
}));
web.MapGet("/api/{code}", (HttpContext ctx, string code, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var r = await IntegrationStore.FindAsync(c, code);
    if (r == null) return DashboardPages.Page("API & Environments", HubPages.Notice("No such profile.", false) + "<p><a href=\"/dashboard/api\">All profiles</a></p>", u);
    return DashboardPages.Page((string)r["name"], HubPages.ApiProfile(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), r,
        await Sql.RowsAsync(c, null, "SELECT u.registration_id, u.label, u.status, u.itms_submit, u.last_seen_at FROM usb_devices u LEFT JOIN usb_groups g ON g.group_id = u.group_id AND g.archived_at IS NULL WHERE coalesce(u.integration_code, g.integration_code) = @c ORDER BY u.registration_id", ("c", code)),
        await Sql.RowsAsync(c, null, "SELECT occurred_at, actor_name, action, old_value, new_value FROM audit_logs WHERE action LIKE 'API\\_%' AND target = @c ORDER BY occurred_at DESC LIMIT 50", ("c", code)),
        IntegrationStore.MayManage(u)), u);
}));
// A form of 2.4 sends only address, environment and state: the other fields then keep their values.
web.MapPost("/api/{code}", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    string back = "/dashboard/api/" + Uri.EscapeDataString(code);
    // 2.10.0: switching a connection on needs a passed test here too, as in Connections (it could be switched on untested
    // from this page). A connection already on stays on; a changed address shows as "not tested" on its page.
    if (f["enabled"] == "true")
    {
        var was = await IntegrationStore.FindAsync(c, code);
        if (was != null && !(bool)was["enabled"] && (was["last_test_ok"] is not true || !string.Equals(((string)was["base_url"]).TrimEnd('/'), f["base_url"].ToString().Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            return Back(back, ApiReply.Error(409, "TEST_REQUIRED", "Save the address and credential first, press Test, and switch the connection on after the test passes."), "");
    }
    return Back(back, await IntegrationStore.SaveAsync(c, code, f["base_url"], f["environment"], f["enabled"] == "true", u,
        f.ContainsKey("name") ? new IntegrationStore.ProfileEdit(f["name"], f["api_version"], f["auth_type"], f["auth_header"], f["auth_user"], f["timeout_seconds"], f.ContainsKey("test_path") ? f["test_path"].ToString() : null) : null), "Saved.");
}));
web.MapPost("/api/{code}/credential", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api/" + Uri.EscapeDataString(code), await IntegrationStore.RotateAsync(c, code, f["secret"], u), "Credential saved. It will not be shown again.")));
web.MapPost("/api/{code}/credential/remove", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api/" + Uri.EscapeDataString(code), await IntegrationStore.ClearAsync(c, code, u), "Credential removed and profile switched off.")));
web.MapPost("/api/{code}/test", (HttpContext ctx, string code, Database db, IntegrationHttp http) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api/" + Uri.EscapeDataString(code), await IntegrationStore.TestAsync(c, code, http.Client, u), "The connection works and the credential was accepted.")));
web.MapPost("/api/{code}/default", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/api/" + Uri.EscapeDataString(code), await IntegrationStore.SetDefaultAsync(c, code, u), "This is now the default profile.")));
web.MapPost("/api/{code}/archive", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await IntegrationStore.ArchiveAsync(c, code, u);
    return Back(r.Status == 200 ? "/dashboard/api" : "/dashboard/api/" + Uri.EscapeDataString(code), r, "Profile archived and its credential erased.");
}));
web.MapPost("/usbs/{id}/itms-profile", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/usbs/" + Uri.EscapeDataString(id), await IntegrationStore.AssignAsync(c, id, f["profile"], u), "Profile changed. It applies at the USB's next sync.")));
web.MapPost("/usbs/{id}/revoke", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    if (string.IsNullOrWhiteSpace(f["reason"])) return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), ApiReply.Error(400, "REASON_REQUIRED", "Give a reason."), "");
    var r = await UsbRegistry.ReissueAsync(c, id, "revoked: " + f["reason"], u.UserId, keepStatus: true);
    return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r.Status < 300 ? ApiReply.Ok(new()) : r,
        "Credential revoked. The key on the USB no longer works; create an enrollment code to use the USB again.");
}));

web.MapGet("/analytics", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    // Seven independent summaries of the same period: read side by side, not one after the other.
    var r = await db.TogetherAsync(x => HubQueries.TestOutcomesAsync(x, p, tz, "HARDWARE"), x => HubQueries.TestOutcomesAsync(x, p, tz, "SOFTWARE_QC"),
        x => HubQueries.GroupedAsync(x, p, tz, "department"), x => HubQueries.GroupedAsync(x, p, tz, "operator"), x => HubQueries.GroupedAsync(x, p, tz, "model"),
        x => HubQueries.GroupedAsync(x, p, tz, "work"), x => HubQueries.GroupedAsync(x, p, tz, "performer_department"));
    return DashboardPages.Page("Analytics", HubPages.Analytics(p, r[0], r[1], r[2], r[3], r[4], r[5], r[6]), u);
}));
web.MapGet("/sync", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Sync and backup", HubPages.Sync(p, await Dashboard.UsbTableAsync(c, p, tz), await HubQueries.ReceiptsPerDayAsync(c, p, tz),
        await HubQueries.SyncLogAsync(c, null, 100), await HubQueries.RecentReceiptsAsync(c, null, 50)), u)));
web.MapGet("/itms", (HttpContext ctx, Database db, ItmsRelayOptions opt) => Signed(ctx, db, async (u, c, p, tz) =>
{
    string state = V2.Q(ctx, "state");
    var settings = await PlatformSettings.AllAsync(c);
    const int size = 100; int pg = HardwarePages.PageNumber(ctx);   // 2.10.0: pages of 100 (500 at once was 350 KB at volume)
    var data = await HubQueries.ItmsAsync(c, state, size, (pg - 1) * size);
    var rows = (List<Dictionary<string, object>>)data["rows"];
    return DashboardPages.Page("ITMS delivery", HubPages.Itms(data, state, PlatformSettings.IsTrue(settings, PlatformSettings.RelayEnabled), opt.Problem(),
        HardwarePages.Pager(state == null ? "/dashboard/itms" : "/dashboard/itms?state=" + Uri.EscapeDataString(state), pg, size, rows.Count, (long)data["total"])), u);
}));
web.MapGet("/recovery", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Storage and recovery", HubPages.Recovery(await HubQueries.UsbEventsAsync(c, null, HubPages.RecoveryEventTypes, 500),
        // The latest sync of each USB, one index lookup per USB (not a pass over the whole sync log).
        await Sql.RowsAsync(c, null, @"SELECT s.registration_id, s.at, s.storage_free_bytes, s.storage_total_bytes, s.local_records, s.pending_records,
                                              CASE WHEN s.storage_total_bytes > 0 THEN round(100.0 * s.storage_free_bytes / s.storage_total_bytes, 1) END AS free_percent
                                       FROM usb_devices d CROSS JOIN LATERAL (SELECT * FROM usb_sync_log l WHERE l.registration_id = d.registration_id ORDER BY l.at DESC LIMIT 1) s
                                       ORDER BY s.registration_id")), u)));

web.MapGet("/config", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Configuration", HubPages.Config(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await RemoteConfigStore.ListAsync(c), await TestDefinitionStore.CurrentAsync(c)), u)));
web.MapPost("/config", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var settings = f.Keys.Where(k => k.StartsWith("s:", StringComparison.Ordinal) && f[k].ToString().Trim().Length > 0)
                    .ToDictionary(k => k.Substring(2), k => (object)f[k].ToString().Trim(), StringComparer.Ordinal);
    var r = await RemoteConfigStore.PublishAsync(c, f["scope"], f["target"], settings, f["note"], u.UserId);
    return Back("/dashboard/config", r, r.Status < 300 ? "Published configuration version " + r.Body["version"] + "." : "");
}));
web.MapPost("/config/{version:long}/deactivate", (HttpContext ctx, long version, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/config", await RemoteConfigStore.DeactivateAsync(c, version, u.UserId), "Version " + version + " deactivated.")));
web.MapPost("/config/test-definitions", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await TestDefinitionStore.PublishAsync(c, f["json"], u.UserId);
    return Back("/dashboard/config", r, r.Status < 300 ? "Published test definitions version " + r.Body.GetValueOrDefault("version") + "." : "");
}));

web.MapGet("/updates", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Updates", HubPages.Updates(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await AppReleases.ListAsync(c),
        await Sql.RowsAsync(c, null, "SELECT COALESCE(NULLIF(app_version, ''), 'not reported') AS version, count(*) AS usbs, max(last_seen_at) AS last_seen FROM usb_devices WHERE status <> 'RETIRED' GROUP BY 1 ORDER BY 1 DESC")), u)));
web.MapPost("/updates/{version}/status", (HttpContext ctx, string version, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/updates", await AppReleases.SetStatusAsync(c, version, f["status"], f["reason"], u.UserId), "Release " + version + " is now " + f["status"].ToString().ToLowerInvariant() + ".")));

web.MapGet("/employees", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var roles = (await Sql.RowsAsync(c, null, "SELECT code FROM roles ORDER BY code")).Select(r => (string)r["code"]);
    var users = await HubQueries.UsersAsync(c);
    string edit = V2.Q(ctx, "edit");
    var editing = string.IsNullOrEmpty(edit) ? null : users.FirstOrDefault(r => (string)r["user_id"] == edit);
    var editingDepts = editing == null ? null : (await Sql.RowsAsync(c, null, "SELECT department_code FROM user_departments WHERE user_id = @u", ("u", edit))).Select(r => (string)r["department_code"]).ToList();
    return DashboardPages.Page("Employees", HubPages.Employees(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), users, roles,
        await StaffDirectoryStore.DepartmentsAsync(c), editing, editingDepts), u);
}));
web.MapPost("/employees", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var req = new UserUpsertRequest
    {
        UserId = f["user_id"].ToString().Trim(), EmployeeNumber = f["employee_number"].ToString().Trim(), Name = f["name"].ToString().Trim(), Role = f["role"], Active = f["active"] != "inactive",
        Departments = f["dept"].Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!.Trim()).Distinct().ToList(),
    };
    bool registering = string.IsNullOrWhiteSpace(req.UserId);
    string problem = await AdminOps.RoleProblemAsync(c, u, req.UserId, req.Role) ?? await AdminOps.UpsertUserAsync(c, req, u.UserId);
    return Back("/dashboard/employees", problem == null ? ApiReply.Ok(new()) : ApiReply.Error(400, "INVALID", problem),
        registering ? "Registered " + req.Name + " with employee ID " + req.EmployeeNumber + ". USBs receive it at their next sync."
                    : "Saved " + req.Name + " (" + req.UserId + "). USBs receive it at their next sync.");
}));
web.MapPost("/employees/{id}/active", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/employees", await AdminOps.RoleProblemAsync(c, u, id, null) is { } refused ? ApiReply.Error(403, "NOT_ALLOWED", refused) : await StaffDirectoryStore.SetEmployeeActiveAsync(c, id, f["active"] == "true", u.UserId),
        f["active"] == "true" ? "Enabled " + id + "." : "Disabled " + id + ". It is no longer offered for new inspections after the next sync.")));

web.MapGet("/departments", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var rows = await StaffDirectoryStore.DepartmentsAsync(c);
    string edit = V2.Q(ctx, "edit");
    var editing = string.IsNullOrEmpty(edit) ? null : rows.FirstOrDefault(r => (string)r["code"] == edit);
    return DashboardPages.Page("Departments", HubPages.Departments(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), rows, editing), u);
}));
web.MapPost("/departments", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    int.TryParse(f["sort_order"], out int order);
    return Back("/dashboard/departments", await StaffDirectoryStore.UpsertDepartmentAsync(c, f["code"], f["name"], f["workflow"], order, f["active"] != "inactive", u.UserId),
        "Saved " + f["name"] + ". USBs receive it at their next sync.");
}));

web.MapGet("/activations", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Activations", HubPages.Activations(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await Installations.ListAsync(c), await PlatformSettings.AllAsync(c)), u)));
web.MapPost("/activations/{id}/status", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back(string.IsNullOrEmpty(f["back"]) ? "/dashboard/activations" : "/dashboard/activations", await Installations.SetStatusAsync(c, id, f["status"], f["reason"], u.UserId),
        f["status"] == "ACTIVE" ? "Computer approved." : "Computer revoked.")));
web.MapPost("/usbs/{id}/accept-identity", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/usbs/" + Uri.EscapeDataString(id), await UsbRegistry.AcceptIdentityAsync(c, id, u.UserId), "Accepted. The stick's next report becomes its evidence.")));
web.MapPost("/usbs/{id}/pin-reset", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await PinResets.CreateAsync(c, id, u.UserId);
    if (r.Status >= 300) return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, "");
    return await UsbPage(ctx, u, c, id, null, null, "PIN reset code created.", true, (string)r.Body["code"]);
}));

web.MapPost("/usbs/{id}/technician-code", (HttpContext ctx, string id, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await PinResets.CreateAsync(c, id, u.UserId, PinResets.Technician);
    if (r.Status >= 300) return Back("/dashboard/usbs/" + Uri.EscapeDataString(id), r, "");
    return await UsbPage(ctx, u, c, id, null, null, "Technician code created.", true, (string)r.Body["code"]);
}));

web.MapGet("/departments/{code}/checklist", (HttpContext ctx, string code, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var dept = (await StaffDirectoryStore.DepartmentsAsync(c)).FirstOrDefault(r => (string)r["code"] == code);
    if (dept == null) return Results.NotFound();
    return DashboardPages.Page("Checklist", HubPages.DepartmentChecklistPage(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), dept, await TestDefinitionStore.CurrentAsync(c), V2.Q(ctx, "edit"), await WorkConfig.VersionsAsync(c)), u);
}));
web.MapPost("/departments/{code}/checklist", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    int.TryParse(f["order"], out int order);
    var form = new WorkConfig.TaskForm
    {
        Department = code, Id = f["id"], Name = f["name"], Instructions = f["instructions"], ExpectedResult = f["expected"],
        Mandatory = f["mandatory"] == "true", SkipAllowed = f["skip_allowed"] == "true", Order = order, Evidence = f["evidence"].ToString() is { Length: > 0 } ev ? ev : EvidenceRequirement.None,
    };
    var r = await WorkConfig.SaveTaskAsync(c, form, u.UserId);
    return Back("/dashboard/departments/" + Uri.EscapeDataString(code) + "/checklist", r, "Published test configuration version " + r.Body.GetValueOrDefault("version") + ". USBs receive it at their next sync.");
}));
web.MapPost("/departments/{code}/checklist/restore", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    if (!int.TryParse(f["version"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int version)) return Back("/dashboard/departments/" + Uri.EscapeDataString(code) + "/checklist", ApiReply.Error(400, "INVALID", "Choose a version."), "");
    var r = await WorkConfig.RestoreVersionAsync(c, version, u.UserId);
    return Back("/dashboard/departments/" + Uri.EscapeDataString(code) + "/checklist", r, "Restored version " + version + " as version " + r.Body.GetValueOrDefault("version") + ".");
}));
web.MapPost("/departments/{code}/checklist/remove", (HttpContext ctx, string code, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    var r = await WorkConfig.RemoveTaskAsync(c, code, f["id"], u.UserId);
    return Back("/dashboard/departments/" + Uri.EscapeDataString(code) + "/checklist", r, "Removed. Published version " + r.Body.GetValueOrDefault("version") + ".");
}));
web.MapGet("/general-testing", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("General Testing", HubPages.GeneralTesting(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await TestDefinitionStore.CurrentAsync(c)), u)));
web.MapPost("/general-testing", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    int.TryParse(f["order"], out int order);
    var r = await WorkConfig.SetGeneralAsync(c, f["id"], f["department"], f["enabled"] == "true", f["mandatory"] == "true", f["advanced"] == "true", f["skip_allowed"] == "true", order, u.UserId);
    return Back("/dashboard/general-testing", r, "Published test configuration version " + r.Body.GetValueOrDefault("version") + ".");
}));
web.MapGet("/inspections", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var f = InspectionFilter.Read(k => V2.Q(ctx, k)); int page = HardwarePages.PageNumber(ctx);
    return DashboardPages.Page("Inspection history", HubPages.InspectionHistory(await HubHistory.SearchAsync(c, f, tz, 100, (page - 1) * 100), f, page), u);
}));
web.MapGet("/inspections.csv", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var rows = await HubHistory.SearchAsync(c, InspectionFilter.Read(k => V2.Q(ctx, k)), tz, 50000, 0);
    await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "INSPECTIONS_EXPORTED", "", "", rows.Count + " rows", "dashboard", null);
    return HubCsv.File("inspections.csv", rows, ("completed_at", "Completed"), ("serial_number", "Serial number"), ("manufacturer", "Manufacturer"), ("model", "Model"), ("outcome", "Result"), ("mode", "Inspection"), ("work_category", "Work"),
        ("department", "Department"), ("operator_name", "Performed by"), ("operator_employee_id", "Employee ID"), ("performer_department", "Performer's departments"), ("usb_registration_id", "USB"), ("receipt_id", "Receipt"), ("itms_status", "ITMS"), ("inspection_id", "Inspection ID"),
        ("revision", "Revision"), ("current", "Current revision"), ("operator_employee_ref", "Employee reference"));
}));
web.MapGet("/backups", (HttpContext ctx, Database db, IConfiguration cfg) => Signed(ctx, db, (u, c, p, tz) =>
{
    var (dir, files, problem) = HubHistory.Backups(cfg);
    return Task.FromResult(DashboardPages.Page("Server backups", HubPages.Backups(dir, files, problem), u));
}));
web.MapGet("/health", (HttpContext ctx, Database db, IConfiguration cfg, ItmsRelayOptions itms) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var facts = new List<(string, string, string)>();   // (item, value, state: ok / warn / bad)
    var asm = typeof(InspectionHub).Assembly;
    string version = (asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion ?? asm.GetName().Version?.ToString();
    facts.Add(("Hub version", (version ?? "unknown").Split('+')[0], "ok"));
    var started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
    facts.Add(("Running since", HubTime.Show(started, tz), "ok"));
    var db1 = (await Sql.RowsAsync(c, null, "SELECT version() AS v, pg_size_pretty(pg_database_size(current_database())) AS size, (SELECT count(*) FROM schema_migrations) AS migrations, (SELECT max(name) FROM schema_migrations) AS latest"))[0];
    facts.Add(("Database", ((string)db1["v"]).Split(" on ")[0] + " · " + db1["size"], "ok"));
    facts.Add(("Migrations applied", db1["migrations"] + " (latest " + db1["latest"] + ")", "ok"));
    var (bdir, bfiles, bproblem) = HubHistory.Backups(cfg);
    var last = bfiles.OrderByDescending(f => f.ModifiedUtc).FirstOrDefault();
    facts.Add(("Last server backup", last == null ? (bproblem ?? "none found") : last.Name + " · " + HubTime.Show(last.ModifiedUtc, tz) + (last.HasChecksum ? " · checksum present" : " · NO checksum"),
        last == null || !last.HasChecksum || last.ModifiedUtc < DateTime.UtcNow.AddHours(-36) ? "bad" : "ok"));
    string keyDir = cfg["Hub:KeyDirectory"];
    bool keys = !string.IsNullOrEmpty(keyDir) && Directory.Exists(keyDir);
    facts.Add(("Encryption key directory", keys ? "configured and present" : "not configured: Wi-Fi passwords cannot be kept after a restart", keys ? "ok" : "bad"));
    var usb = (await Sql.RowsAsync(c, null, "SELECT count(*) FILTER (WHERE status = 'ACTIVE') AS active, max(last_sync_at) AS last FROM usb_devices"))[0];
    facts.Add(("Active USBs", usb["active"] + " · last sync " + (usb["last"] != null ? HubTime.Show(usb["last"], tz) : "never"), "ok"));
    long refused = Convert.ToInt64(await Sql.ScalarAsync(c, null, "SELECT count(*) FROM usb_events WHERE type = 'UPLOAD_REJECTED' AND occurred_at > now() - interval '24 hours'"));
    facts.Add(("Refused uploads (24 h)", refused.ToString(), refused == 0 ? "ok" : "warn"));
    facts.Add(("ITMS relay", string.IsNullOrWhiteSpace(itms.BaseUrl) ? "not configured (disabled until staging credentials are provided)" : "configured for " + (string.IsNullOrEmpty(itms.Environment) ? "unspecified environment" : itms.Environment), "ok"));
    bool https = V2.ViaHttps(ctx);
    facts.Add(("HTTPS", https ? "this request arrived over HTTPS" : "this request did not arrive over HTTPS", https ? "ok" : "warn"));
    return DashboardPages.Page("System health", HubPages.SystemHealth(facts), u);
}));
web.MapGet("/wifi", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Wi-Fi", HubPages.Wifi(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await WifiStore.ListAsync(c)), u)));
web.MapPost("/wifi", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
    Back("/dashboard/wifi", await WifiStore.UpsertAsync(c, f["ssid"], f["security"], f["password"], f["hidden"] == "true", f["active"] != "false", u.UserId),
        "Saved " + f["ssid"] + ". USBs receive it at their next sync.")));

web.MapGet("/audit", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    int page = HardwarePages.PageNumber(ctx); string action = V2.Q(ctx, "action"), actor = V2.Q(ctx, "actor");
    return DashboardPages.Page("Audit log", HubPages.Audit(await HubQueries.AuditAsync(c, action, actor, 100, (page - 1) * 100), action, actor, page), u);
}));
web.MapGet("/audit.csv", (HttpContext ctx, Database db) => Signed(ctx, db, async (u, c, p, tz) =>
{
    var rows = await HubQueries.AuditAsync(c, V2.Q(ctx, "action"), V2.Q(ctx, "actor"), 50000, 0);
    await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "AUDIT_EXPORTED", "", "", rows.Count + " rows", "dashboard", null);
    return HubCsv.File("audit.csv", rows, ("occurred_at", "When"), ("actor_name", "Who"), ("action", "Action"), ("target", "Target"), ("details", "Details"), ("source", "Source"));
}));

web.MapGet("/settings", (HttpContext ctx, Database db, ItmsRelayOptions opt, InspectionHubOptions hub) => Signed(ctx, db, async (u, c, p, tz) =>
    DashboardPages.Page("Settings", HubPages.Settings(DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), await PlatformSettings.AllAsync(c), opt.Environment, opt.Problem(), hub.PublicBaseUrl), u)));
web.MapPost("/settings", (HttpContext ctx, Database db) => Posted(ctx, db, async (u, c, f) =>
{
    string key = f["key"], value = f["value"].ToString().Trim();
    if (PlatformSettings.EditProblem(key, value) is string problem) return Back("/dashboard/settings", ApiReply.Error(400, "INVALID_VALUE", problem), "");
    await PlatformSettings.SetAsync(c, key, value, u.UserId);
    await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "SETTING_CHANGED", key, "", value, "dashboard", null);
    return Back("/dashboard/settings", ApiReply.Ok(new()), key + " saved.");
}));

app.Run();
return 0;

public partial class Program { }

internal static class V2
{
    /// <summary>HTTPS directly, or via the reverse proxy on this machine reporting X-Forwarded-Proto: https (only trusted from loopback).</summary>
    public static bool ViaHttps(HttpContext ctx) => ctx.Request.IsHttps ||
        (ctx.Connection.RemoteIpAddress is { } r && System.Net.IPAddress.IsLoopback(r) &&
         string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase));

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
