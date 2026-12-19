using System.Threading.RateLimiting;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

public sealed record IntegrationClient(Guid Id, string Name, bool CanWrite);

/// <summary>A key for another BBTech system such as ITMS. It opens only /api/v1/hardware: no USB, employee, Wi-Fi or admin function.</summary>
public sealed class IntegrationAuth : IEndpointFilter
{
    private const string ItemKey = "bbtech.integration";
    public static IntegrationClient Current(HttpContext ctx) => (IntegrationClient)ctx.Items[ItemKey];

    public static string Presented(HttpContext ctx)
    {
        string h = ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && h.Length <= 200 ? h.Substring(7).Trim() : "";
    }

    public async ValueTask<object> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ctx = context.HttpContext;
        ctx.Response.Headers.CacheControl = "no-store";
        string key = Presented(ctx);
        if (key.Length == 0) return ApiReply.Error(401, "KEY_REQUIRED", "Send Authorization: Bearer <key>.").ToResult();
        await using (var conn = await ctx.RequestServices.GetRequiredService<Database>().OpenAsync())
        {
            var r = await Sql.RowsAsync(conn, null, "UPDATE integration_keys SET last_used_at = now() WHERE key_hash = @h AND active RETURNING key_id, name, can_write", ("h", Database.Sha256Hex(key)));
            if (r.Count == 0) return ApiReply.Error(401, "KEY_REFUSED", "This key is not valid.").ToResult();
            var client = new IntegrationClient(Guid.Parse((string)r[0]["key_id"]), (string)r[0]["name"], r[0]["can_write"] is true);
            if (!client.CanWrite && !HttpMethods.IsGet(ctx.Request.Method)) return ApiReply.Error(403, "READ_ONLY_KEY", "This key can only read.").ToResult();
            ctx.Items[ItemKey] = client;
        }
        return await next(context);
    }

    /// <summary>Creates a key; it is shown once and only its SHA-256 is stored.</summary>
    public static async Task<string> CreateAsync(NpgsqlConnection conn, string name, bool canWrite, string actorId, string by)
    {
        string key = "bbi_" + AuthTokens.NewSecret();
        await Sql.ExecAsync(conn, null, "INSERT INTO integration_keys (key_id, name, key_hash, can_write, created_by) VALUES (@i, @n, @h, @w, @b)", ("i", Guid.NewGuid()), ("n", name), ("h", Database.Sha256Hex(key)), ("w", canWrite), ("b", by));
        await ServerAudit.WriteAsync(conn, null, actorId, by, "INTEGRATION_KEY_CREATED", name, "", canWrite ? "read and write" : "read only", "", null);
        return key;
    }
}

public static class HardwareApi
{
    public const string RatePolicy = "integration";

    public const string DevicePolicy = "device";
    public const string EnrollPolicy = "enroll";
    public static void AddRateLimit(IServiceCollection services) => services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = 429;
        // Before anything else, by caller address: a flood with made-up keys (each of which would otherwise get a
        // bucket of its own and cost a database lookup) is turned away here. Far above any real use from one site.
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
            "addr:" + V2.ClientAddress(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = 12000, Window = TimeSpan.FromMinutes(1) }));
        // Redeeming an enrollment code needs no key, so it is limited by address alone.
        o.AddPolicy(EnrollPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
            "enroll:" + V2.ClientAddress(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
        o.AddPolicy(RatePolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
            IntegrationAuth.Presented(ctx) is { Length: > 0 } k ? Database.Sha256Hex(k) : V2.ClientAddress(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
        // Far above what restoring a full USB needs; stops one key from flooding the Hub.
        o.AddPolicy(DevicePolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
            ctx.Request.Headers[WorkstationAuth.Header].ToString() is { Length: > 0 and <= 200 } k ? Database.Sha256Hex(k) : V2.ClientAddress(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = 3000, Window = TimeSpan.FromMinutes(1) }));
    });

    private static Dictionary<string, object> Body(params (string, object)[] kv) => kv.ToDictionary(x => x.Item1, x => x.Item2);
    private static ApiReply Missing() => ApiReply.Error(404, "NOT_FOUND", "There is no such laptop or record.");

    public static void Map(WebApplication app, RouteGroupBuilder v2)
    {
        // ---- from registered USBs (their existing key, activation and hold checks apply)
        v2.MapPost("/hardware/snapshots", async (HttpContext ctx, Database db) =>
        {
            string text = await V2.ReadBodyAsync(ctx, HardwareStore.MaxBytes);
            if (text == null) return ApiReply.Error(413, "TOO_LARGE", "The snapshot is larger than the server accepts.").ToResult();
            Dictionary<string, object> b = null;
            try { b = BBTech.Core.Records.LenientJson.ParseObject(text); } catch (FormatException) { }
            await using var c = await db.OpenAsync();
            return (await HardwareStore.SubmitAsync(c, WorkstationAuth.Current(ctx), b)).ToResult();
        });
        v2.MapPost("/hardware/scan-requests/claim", async (HttpContext ctx, Database db) => { var b = await V2.ReadObjectAsync(ctx); await using var c = await db.OpenAsync(); return (await HardwareStore.ClaimAsync(c, WorkstationAuth.Current(ctx), b)).ToResult(); });
        v2.MapPost("/hardware/scan-requests/{id}/status", async (HttpContext ctx, string id, Database db) => { var b = await V2.ReadObjectAsync(ctx); await using var c = await db.OpenAsync(); return (await HardwareStore.ScanStatusAsync(c, WorkstationAuth.Current(ctx), id, b)).ToResult(); });

        // ---- for ITMS and other authorised BBTech systems
        var api = app.MapGroup("/api/v1/hardware").RequireRateLimiting(RatePolicy).AddEndpointFilter<IntegrationAuth>();
        void Get(string route, Func<HttpContext, NpgsqlConnection, Guid, Task<ApiReply>> act) => api.MapGet(route, async (HttpContext ctx, Guid id, Database db) => { await using var c = await db.OpenAsync(); return (await act(ctx, c, id)).ToResult(); });
        void Post(string route, Func<HttpContext, NpgsqlConnection, Guid, Dictionary<string, object>, Task<ApiReply>> act) => api.MapPost(route, async (HttpContext ctx, Guid id, Database db) => { var b = await V2.ReadObjectAsync(ctx) ?? new(); await using var c = await db.OpenAsync(); return (await act(ctx, c, id, b)).ToResult(); });
        static string By(HttpContext ctx) => IntegrationAuth.Current(ctx).Name;
        static string T(Dictionary<string, object> b, string k) => b.GetValueOrDefault(k) as string;

        api.MapGet("/devices", async (HttpContext ctx, Database db) =>
        {
            string q = V2.Q(ctx, "q") ?? V2.Q(ctx, "serial") ?? "";
            int.TryParse(V2.Q(ctx, "offset"), out int offset);
            if (q.Length > 100 || offset < 0) return ApiReply.Error(400, "INVALID_REQUEST", "q may have up to 100 characters; offset must not be negative.").ToResult();
            await using var c = await db.OpenAsync();
            var rows = await HardwareStore.SearchAsync(c, q, false, 100, offset);
            object total = rows.Count > 0 ? rows[0]["total"] : 0L;
            foreach (var r in rows) r.Remove("total");
            return ApiReply.Ok(Body(("devices", rows), ("total", total), ("offset", (long)offset))).ToResult();
        });
        Get("/devices/{id:guid}", async (ctx, c, id) =>
        {
            var l = await HardwareStore.LaptopAsync(c, id);
            if (l == null) return Missing();
            var (row, inv) = await HardwareStore.SnapshotAsync(c, id, null);
            if (row != null) row["inventory"] = BBTech.Core.Records.LenientJson.ParseObject(inv.ToJson());
            return ApiReply.Ok(Body(("device", l), ("latest_snapshot", row)));
        });
        Get("/devices/{id:guid}/snapshots", async (ctx, c, id) => await HardwareStore.LaptopAsync(c, id) == null ? Missing() : ApiReply.Ok(Body(("snapshots", await HardwareStore.SnapshotsAsync(c, id)))));
        api.MapGet("/devices/{id:guid}/snapshots/{snapshot:guid}", async (Guid id, Guid snapshot, Database db) =>
        {
            await using var c = await db.OpenAsync();
            var (row, inv) = await HardwareStore.SnapshotAsync(c, id, snapshot);
            if (row == null) return Missing().ToResult();
            row["inventory"] = BBTech.Core.Records.LenientJson.ParseObject(inv.ToJson());
            return ApiReply.Ok(Body(("snapshot", row))).ToResult();
        });
        Get("/devices/{id:guid}/changes", async (ctx, c, id) => await HardwareStore.LaptopAsync(c, id) == null ? Missing() : ApiReply.Ok(Body(("changes", await HardwareStore.ChangesAsync(c, id)))));
        Get("/devices/{id:guid}/compare", async (ctx, c, id) =>
            Guid.TryParse(V2.Q(ctx, "from"), out var a) && Guid.TryParse(V2.Q(ctx, "to"), out var b) ? await HardwareStore.CompareAsync(c, id, a, b) is { } d ? ApiReply.Ok(Body(("differences", d))) : Missing() : ApiReply.Error(400, "INVALID_REQUEST", "Send from and to as snapshot ids."));
        Get("/devices/{id:guid}/returns", async (ctx, c, id) => ApiReply.Ok(Body(("returns", await HardwareStore.ReturnsAsync(c, id)))));
        Get("/returns/{id:guid}", async (ctx, c, id) => await HardwareStore.ReturnAsync(c, id) is { } r ? ApiReply.Ok(Body(("return", r))) : Missing());
        Get("/scan-requests/{id:guid}", async (ctx, c, id) => await HardwareStore.ScanAsync(c, id) is { } r ? ApiReply.Ok(Body(("request", r))) : Missing());
        Post("/devices/{id:guid}/scan-requests", (ctx, c, id, b) => HardwareStore.RequestScanAsync(c, id, By(ctx), "integration", T(b, "reason")));
        Post("/devices/{id:guid}/returns", (ctx, c, id, b) => HardwareStore.OpenReturnAsync(c, id, T(b, "reference"), T(b, "reason"), "integration", By(ctx)));
        Post("/devices/{id:guid}/references", (ctx, c, id, b) => HardwareStore.SetReferenceAsync(c, id, T(b, "kind"), T(b, "reference"), "integration", By(ctx)));
    }
}
