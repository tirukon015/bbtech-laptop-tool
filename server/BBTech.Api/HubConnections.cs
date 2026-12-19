using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Connections (2.8.0, extended in 2.9.0): the one place for every system the Hub sends data to, in four sections
/// (ITMS, employee performance, cloud, custom). A six-step guide: type, name and address, sign-in, a real test, save,
/// and activation as a separate, deliberate step. The same encrypted store as API &amp; Environments
/// (<see cref="IntegrationStore"/>): nothing is entered twice or kept twice. See docs/INTEGRATIONS.md.
/// The one-call <see cref="CreateAsync"/> with <see cref="Presets"/> is the 2.8.0 way, kept for scripts and tests.
/// </summary>
public static class Connections
{
    public sealed record Preset(string Id, string Title, string About, string Kind, string Environment, string AuthType, string Header, string DefaultName, string Example, string KeyLabel);

    public static readonly Preset[] Presets =
    {
        new("itms", "ITMS", "The live ITMS system that receives inspected laptops.", "ITMS", "production", "API_KEY", "x-itms-api-key", "ITMS", "https://itms.yourcompany.com", "API key"),
        new("staging", "Staging server", "The test copy of ITMS. Use it to try things without touching live data.", "ITMS", "staging", "API_KEY", "x-itms-api-key", "ITMS staging", "https://itms-staging.yourcompany.com", "API key"),
        new("production", "Production server", "Another live BBTech server, for example a second Inspection Hub.", "HUB", "production", "BEARER", "x-api-key", "Production server", "https://hub.yourcompany.com", "API key"),
        new("cloud", "Cloud API", "A cloud service that gave you an API key or token.", "CLOUD", "cloud", "BEARER", "x-api-key", "Cloud service", "https://api.example.com", "API key or token"),
        new("custom", "Custom service", "Any other system. You choose how it signs in.", "OTHER", "custom", "BEARER", "x-api-key", "Custom service", "https://service.example.com", "API key or password"),
    };

    public static Preset PresetOf(string id) => Presets.FirstOrDefault(p => p.Id == id);

    /// <summary>The preset a saved connection belongs to, for the wording of its page.</summary>
    public static Preset PresetOf(Dictionary<string, object> r) =>
        Presets.FirstOrDefault(p => p.Kind == (string)r["kind"] && p.Environment == (string)r["environment"]) ?? Presets.First(p => p.Kind == (string)r["kind"] || p.Id == "custom");

    /// <summary>
    /// What one can connect to (2.9.0), each in its own section of the Connections page. Each type has the settings it
    /// needs and nothing else; ITMS and employee performance are separate services with separate connections.
    /// </summary>
    public sealed record ServiceType(string Id, string Kind, string Title, string About, string[] Environments, string AuthType, string Header,
        string DefaultName, string Example, string KeyLabel, bool Endpoint, string EndpointExample, bool ChooseAuth);

    public static readonly ServiceType[] Types =
    {
        new("itms", "ITMS", "ITMS: laptop inspection submission", "Receives inspected laptops. You can add several: production, staging, a backup, other ITMS systems.",
            new[] { "production", "staging", "test" }, "API_KEY", "x-itms-api-key", "ITMS", "https://itms.yourcompany.com", "API key", false, "", false),
        new("performance", "PERFORMANCE", "Employee performance reporting", "Receives employee performance figures for each period: an HR system, management analytics or another reporting system.",
            new[] { "production", "staging", "test" }, "BEARER", "x-api-key", "Employee performance", "https://hr.yourcompany.com", "API key or token", true, "/api/performance-reports", true),
        new("cloud", "CLOUD", "Cloud service", "A cloud API that gave you a key or token.",
            new[] { "cloud" }, "BEARER", "x-api-key", "Cloud service", "https://api.example.com", "API key or token", false, "", true),
        new("custom", "OTHER", "Custom integration", "Any other business system, or another authorised Inspection Hub.",
            new[] { "custom", "production", "staging", "test" }, "BEARER", "x-api-key", "Custom service", "https://service.example.com", "API key or password", false, "", true),
    };

    public static ServiceType TypeOf(string id) => Types.FirstOrDefault(t => t.Id == id);
    public static ServiceType TypeOfKind(string kind) => Types.FirstOrDefault(t => t.Kind == kind) ?? Types.First(t => t.Id == "custom");

    /// <summary>The sections of the Connections page and the kinds of connection each holds.</summary>
    public static readonly (string Id, string Title, string Lead, string[] Kinds)[] Sections =
    {
        ("itms", "ITMS: laptop inspection submission", "Where inspected laptops are sent. Each USB uses its own connection, else its group's, else the default.", new[] { "ITMS" }),
        ("performance", "Employee performance: reporting", "Where employee performance figures are sent, period by period. Separate from ITMS in every way.", new[] { "PERFORMANCE" }),
        ("cloud", "Cloud services", "Cloud APIs this Hub can reach.", new[] { "CLOUD" }),
        ("custom", "Custom integrations", "Other business systems and other Inspection Hubs.", new[] { "OTHER", "HUB" }),
    };

    /// <summary>Step 2 of the guide: a draft with its name, environment and address. Nothing is sent anywhere, and nothing can use a draft.</summary>
    public static async Task<ApiReply> CreateDraftAsync(NpgsqlConnection conn, ServiceType type, string name, string environment, string baseUrl, string endpoint, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        if (type == null) return ApiReply.Error(400, "INVALID_SERVICE", "Choose what you are connecting to.");
        environment = (environment ?? "").Trim().ToLowerInvariant();
        if (!type.Environments.Contains(environment)) return ApiReply.Error(400, "INVALID_ENVIRONMENT", "Choose the environment.");
        baseUrl = (baseUrl ?? "").Trim().TrimEnd('/'); endpoint = (endpoint ?? "").Trim();
        if ((IntegrationStore.AddressProblem(baseUrl) ?? Outbound.SaveProblem(baseUrl, false)) is string bad) return ApiReply.Error(400, "INVALID_ADDRESS", bad);
        if (type.Endpoint && endpoint.Length == 0) return ApiReply.Error(400, "INVALID_ENDPOINT", "Enter the endpoint that receives the data, for example " + type.EndpointExample + ".");
        if (IntegrationStore.PathProblem(endpoint) is string ep) return ApiReply.Error(400, "INVALID_ENDPOINT", ep);
        var made = await IntegrationStore.CreateAsync(conn, name, type.Kind, environment, by, draft: true);
        if (made.Status != 200) return made;
        string code = (string)made.Body["code"];
        var saved = await IntegrationStore.SaveAsync(conn, code, baseUrl, environment, false, by,
            new IntegrationStore.ProfileEdit(null, null, type.AuthType, type.Header, null, null, null, type.Endpoint ? endpoint : null));
        if (saved.Status != 200) { await IntegrationStore.DiscardDraftAsync(conn, code, by); return saved; }
        return made;
    }

    /// <summary>Step 3 of the guide: how the other system checks who is calling, and the key (stored encrypted, never shown again).</summary>
    public static async Task<ApiReply> SetAuthAsync(NpgsqlConnection conn, string code, string authType, string header, string user, string secret, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        var r = await IntegrationStore.FindAsync(conn, code);
        if (r == null || r["archived_at"] != null) return ApiReply.Error(404, "NOT_FOUND", "No such connection.");
        var type = TypeOfKind((string)r["kind"]);
        authType = type.ChooseAuth && IntegrationStore.AuthTypes.Contains((authType ?? "").Trim().ToUpperInvariant()) ? authType.Trim().ToUpperInvariant() : type.ChooseAuth ? (string)r["auth_type"] : type.AuthType;
        if (authType == "NONE" && type.Kind is "ITMS" or "PERFORMANCE") return ApiReply.Error(400, "INVALID_AUTH_TYPE", "This service always needs a key.");
        secret = (secret ?? "").Trim();
        bool keep = secret.Length == 0 && (string)r["credential"] == "SET" && (string)r["auth_type"] == authType;
        if (authType != "NONE" && !keep && IntegrationStore.CredentialProblem(secret) is string bad) return ApiReply.Error(400, "INVALID_CREDENTIAL", bad);
        if (authType == "BASIC" && string.IsNullOrWhiteSpace(user)) return ApiReply.Error(400, "INVALID_USER", "Enter the user name.");
        var saved = await IntegrationStore.SaveAsync(conn, code, (string)r["base_url"], (string)r["environment"], (bool)r["enabled"] && authType == (string)r["auth_type"], by,
            new IntegrationStore.ProfileEdit(null, null, authType, authType == "API_KEY" && !string.IsNullOrWhiteSpace(header) ? header.Trim() : null, authType == "BASIC" ? user.Trim() : null, null, null));
        if (saved.Status != 200) return saved;
        if (authType != "NONE" && !keep) return await IntegrationStore.RotateAsync(conn, code, secret, by);
        if (authType == "NONE" && (string)r["credential"] != "NOT_SET") return await IntegrationStore.ClearAsync(conn, code, by);
        return saved;
    }

    /// <summary>The address as shown to people: the server and the endpoint. It never holds a user name or key (both are refused when saved).</summary>
    public static string ShownAddress(Dictionary<string, object> r) =>
        ((string)r["base_url"]).Length == 0 ? "" : (string)r["base_url"] + ((string)r["kind"] == "ITMS" ? "/api/devices/requests" : (string)r["endpoint_path"]);

    /// <summary>The queue states shown to people, the same words for both queues.</summary>
    public static (string Text, string Tone) QueueState(string queue, string state) => (queue, state) switch
    {
        (_, "PENDING" or "HELD") => ("Pending", "warn"),
        (_, "PROCESSING") => ("Processing", "warn"),
        ("ITMS", "FAILED" or "UNCONFIRMED") or ("PERFORMANCE", "RETRY_SCHEDULED") => ("Retry scheduled", "warn"),
        ("ITMS", "GAVE_UP") or ("PERFORMANCE", "FAILED") => ("Failed", "bad"),
        (_, "CANCELLED") => ("Cancelled", ""),
        _ => ("Successful", "ok"),
    };

    public sealed record Health(string Code, string Text, string Tone, string Detail);

    /// <summary>One plain state per connection. "Connected" is only ever said after a real, successful answer from the other system.</summary>
    public static Health HealthOf(Dictionary<string, object> r)
    {
        bool needsKey = (string)r["auth_type"] != "NONE";
        string error = r["last_error"] as string ?? "";
        if (((string)r["base_url"]).Length == 0 || needsKey && (string)r["credential"] != "SET")
            return new("NOT_CONFIGURED", "Not configured", "warn", ((string)r["base_url"]).Length == 0 ? "The server address is missing." : (string)r["credential"] == "UNREADABLE" ? "The saved key can no longer be read. Enter it again." : "The key is missing.");
        if ((string)r["kind"] == "PERFORMANCE" && ((string)r["endpoint_path"]).Length == 0) return new("NOT_CONFIGURED", "Not configured", "warn", "The endpoint is missing.");
        if (r["last_test_ok"] is not bool ok) return new("NOT_TESTED", "Not tested", "warn", "Press Test connection to check it.");
        if (!ok) return error is "UNAUTHORIZED" or "FORBIDDEN"
            ? new("AUTH_FAILED", "Authentication failed", "bad", Explain(error, r).Title)
            : new("UNAVAILABLE", "Unavailable", "bad", Explain(error, r).Title);
        return (bool)r["enabled"] ? new("CONNECTED", "Connected", "ok", "The last test succeeded and the connection is switched on.")
                                  : new("DISABLED", "Disabled", "", "The last test succeeded. The connection is switched off: nothing is sent to it.");
    }

    /// <summary>What a test result means and what to do next, in plain words. Never contains the key or an internal detail.</summary>
    public static (string Title, string Next) Explain(string category, Dictionary<string, object> r)
    {
        bool basic = (string)r["auth_type"] == "BASIC";
        string seconds = Convert.ToString(r["timeout_seconds"], CultureInfo.InvariantCulture);
        return category switch
        {
            "" or null => ("Connected successfully.", "The server answered and accepted the key."),
            "UNAUTHORIZED" => (basic ? "Incorrect user name or password." : "Incorrect API key.",
                "The server answered but did not accept it. Copy it again from the other system, paste it here and save. Check for a missing character at either end."),
            "FORBIDDEN" => ("Authentication rejected.", "The server knows this key but does not allow it to connect. Ask the administrator of the other system to give the key access, or use the key made for this Hub."),
            "UNREACHABLE" => ("Server unavailable.", "Nothing answered at this address. Check the address for a typing mistake, and that the other server is running and can be reached from the internet."),
            "SERVER_ERROR" => ("Server unavailable.", "The server answered with an error of its own. The address and key may be right: try again in a few minutes, and tell that system's administrator if it continues."),
            "TIMEOUT" => ("Timeout.", "The server did not answer within " + seconds + " seconds. Try again. If it keeps happening, the server is overloaded or a firewall blocks the Hub."),
            "INVALID_ADDRESS" => ("Invalid URL.", "The address must start with https:// and contain only the server, for example https://itms.yourcompany.com."),
            "NOT_FOUND" => ("Invalid URL.", "A server answered, but it has nothing at this address. Check that the address is the one the other system gave you, without extra words at the end."),
            "NOT_CONFIGURED" => ("Service configuration incomplete.", (string)r["kind"] == "PERFORMANCE" && ((string)r["endpoint_path"]).Length == 0 ? "Enter the endpoint that receives the reports, then test again." : "Enter the key first, then test again."),
            "BLOCKED_ADDRESS" => ("Address not allowed.", "This address is on this server or an internal network. The Hub only connects to addresses on the internet, unless a Super Admin authorises the connection as an internal service under Advanced settings."),
            "NEEDS_TEST_PATH" => ("Reachable, key not checked.", "The server answered, but this address only accepts sending, so the key could not be checked. Ask the other system for an address that can be read with the key (for example /health) and enter it as the test page under Advanced settings."),
            _ => ("Server unavailable.", "The server gave an answer the Hub did not expect. Check the address: it may belong to a different system."),
        };
    }

    /// <summary>
    /// Step 2 of the guide in one go: creates the connection (switched off), saves its address and settings, and stores
    /// the key encrypted. Everything is checked before anything is created, so a mistake leaves nothing half made.
    /// </summary>
    public static async Task<ApiReply> CreateAsync(NpgsqlConnection conn, Preset preset, string name, string baseUrl, string secret, string authType, string authUser, ServerUser by)
    {
        if (!IntegrationStore.MayManage(by)) return IntegrationStore.Forbidden();
        if (preset == null) return ApiReply.Error(400, "INVALID_SERVICE", "Choose what you are connecting to.");
        authType = preset.Id == "custom" && IntegrationStore.AuthTypes.Contains((authType ?? "").Trim().ToUpperInvariant()) ? authType.Trim().ToUpperInvariant() : preset.AuthType;
        baseUrl = (baseUrl ?? "").Trim().TrimEnd('/'); secret = (secret ?? "").Trim();
        string problem = IntegrationStore.AddressProblem(baseUrl);
        if (problem != null) return ApiReply.Error(400, "INVALID_ADDRESS", problem);
        if (authType != "NONE" && (problem = IntegrationStore.CredentialProblem(secret)) != null) return ApiReply.Error(400, "INVALID_CREDENTIAL", problem);
        if (authType == "BASIC" && string.IsNullOrWhiteSpace(authUser)) return ApiReply.Error(400, "INVALID_USER", "Enter the user name.");

        var made = await IntegrationStore.CreateAsync(conn, name, preset.Kind, preset.Environment, by);
        if (made.Status != 200) return made;
        string code = (string)made.Body["code"];
        var saved = await IntegrationStore.SaveAsync(conn, code, baseUrl, preset.Environment, false, by,
            new IntegrationStore.ProfileEdit(null, null, authType, preset.Header, authType == "BASIC" ? authUser : null, null, null));
        if (saved.Status == 200 && authType != "NONE") saved = await IntegrationStore.RotateAsync(conn, code, secret, by);
        if (saved.Status != 200)
        {
            // Refused by a rule that only the store knows (for example the address already belongs to another environment): take the empty shell away again.
            await IntegrationStore.DiscardNewAsync(conn, code, by);
            return saved;
        }
        return made;
    }
}

public static class ConnectionRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        static string At(string code) => "/dashboard/connect/" + Uri.EscapeDataString(code);
        static string From(IFormCollection f, string code) => f.ContainsKey("from") && f["from"] == "list" ? "/dashboard/connect" : At(code);
        static IResult Gone(ServerUser u) => DashboardPages.Page("Connections", HubPages.Notice("This connection does not exist or was archived.", false) + "<p><a href=\"/dashboard/connect\">Back to Connections</a></p>", u);
        static IResult OnlyBoss(ServerUser u) => DashboardPages.Page("Connections", HubPages.Notice("Only a Super Admin can add or change a connection.", false) + "<p><a href=\"/dashboard/connect\">Back to Connections</a></p>", u);

        web.MapGet("/connect", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
            DashboardPages.Page("Connections", HubPages.ConnectionList(await IntegrationStore.ListAsync(c), await ConnectionFacts.QueueCountsAsync(c), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx),
                IntegrationStore.MayManage(u), await IntegrationStore.PathAsync(c)), u)));

        // ---- the guide: 1 choose, 2 name and address, 3 sign-in, 4 test, 5 save, 6 activate
        web.MapGet("/connect/new", (HttpContext ctx, Database db) => signed(ctx, db, (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return Task.FromResult(OnlyBoss(u));
            var type = Connections.TypeOf(ctx.Request.Query["type"].ToString());
            return Task.FromResult(DashboardPages.Page("Add a connection", type == null ? HubPages.ConnectionChoose() :
                HubPages.ConnectionNew(type, DashboardAuth.Csrf(ctx), Msg(ctx), ctx.Request.Query["name"].ToString(), ctx.Request.Query["env"].ToString(), ctx.Request.Query["url"].ToString(), ctx.Request.Query["endpoint"].ToString()), u));
        }));
        web.MapPost("/connect/new", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var type = Connections.TypeOf(f["type"]);
            var r = await Connections.CreateDraftAsync(c, type, f["name"], f["environment"], f["base_url"], f["endpoint_path"], u);
            if (r.Status == 200) return Results.Redirect(At((string)r.Body["code"]) + "/auth");
            return back("/dashboard/connect/new?type=" + Uri.EscapeDataString(type?.Id ?? "") + "&name=" + Uri.EscapeDataString(f["name"].ToString()) + "&env=" + Uri.EscapeDataString(f["environment"].ToString())
                + "&url=" + Uri.EscapeDataString(f["base_url"].ToString()) + "&endpoint=" + Uri.EscapeDataString(f["endpoint_path"].ToString()), r, "");
        }));
        web.MapGet("/connect/{code}/auth", (HttpContext ctx, string code, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return OnlyBoss(u);
            var r = await IntegrationStore.FindAsync(c, code);
            return r == null || r["archived_at"] != null ? Gone(u) : DashboardPages.Page("Add a connection", HubPages.ConnectionAuth(r, DashboardAuth.Csrf(ctx), Msg(ctx)), u);
        }));
        web.MapPost("/connect/{code}/auth", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await Connections.SetAuthAsync(c, code, f["auth_type"], f["auth_header"], f["auth_user"], f["secret"], u);
            return r.Status == 200 ? back(At(code), r, "Saved. The key is stored encrypted and will not be shown again. Now test the connection.") : back(At(code) + "/auth", r, "");
        }));

        web.MapGet("/connect/{code}", (HttpContext ctx, string code, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var r = await IntegrationStore.FindAsync(c, code);
            if (r == null || r["archived_at"] != null) return Gone(u);
            return DashboardPages.Page((string)r["name"], HubPages.ConnectionDetail(r, await ConnectionFacts.AboutAsync(c, r), await IntegrationStore.ListAsync(c), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)), u);
        }));

        // Edit: address, endpoint, name and, only when a new one is typed, the key. Changing where it points makes it "not tested" again.
        web.MapPost("/connect/{code}", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var old = await IntegrationStore.FindAsync(c, code);
            if (old == null) return back("/dashboard/connect", ApiReply.Error(404, "NOT_FOUND", "No such connection."), "");
            string secret = f["secret"].ToString().Trim();
            if (secret.Length > 0 && IntegrationStore.CredentialProblem(secret) is string bad) return back(At(code), ApiReply.Error(400, "INVALID_CREDENTIAL", bad), "");
            string O(string k) => f.ContainsKey(k) ? f[k].ToString() : null;
            var r = await IntegrationStore.SaveAsync(c, code, f["base_url"], f.ContainsKey("environment") && old["saved_at"] == null ? f["environment"].ToString() : (string)old["environment"], (bool)old["enabled"], u,
                new IntegrationStore.ProfileEdit(f["name"], null, null, O("auth_header"), O("auth_user"), O("timeout_seconds"), O("test_path"), O("endpoint_path")));
            if (r.Status == 200 && secret.Length > 0) r = await IntegrationStore.RotateAsync(c, code, secret, u);
            return back(At(code), r, secret.Length > 0 ? "Saved. The new key is stored encrypted. Test the connection again." : "Saved.");
        }));

        // The test: a real request to the other system. It records the result and changes nothing else: it never switches a connection on.
        web.MapPost("/connect/{code}/test", (HttpContext ctx, string code, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await IntegrationStore.TestAsync(c, code, http.Client, u);
            var row = await IntegrationStore.FindAsync(c, code);
            if (row == null || r.Status is 403 or 404) return back("/dashboard/connect", r, "");
            var (title, next) = Connections.Explain(r.Status == 200 ? "" : r.Body.GetValueOrDefault("error") as string, row);
            string to = From(f, code);
            if (r.Status != 200) return back(to, ApiReply.Error(409, "TEST_FAILED", row["name"] + ": " + title + " " + next), "");
            return back(to, r, row["name"] + ": " + title + " " + next + (row["saved_at"] == null ? " Next: save the connection." : (bool)row["enabled"] ? "" : " It is still switched off: activate it when you are ready."));
        }));
        web.MapPost("/connect/{code}/save", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(code), await IntegrationStore.MarkSavedAsync(c, code, u), "Saved. It is still switched off: nothing is sent until you activate it.")));
        web.MapPost("/connect/{code}/discard", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/connect", await IntegrationStore.DiscardDraftAsync(c, code, u), "The unfinished connection was discarded.")));
        web.MapPost("/connect/{code}/activate", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(From(f, code), await IntegrationStore.SetEnabledAsync(c, code, true, u), "Activated. The connection is switched on.")));
        web.MapPost("/connect/{code}/disable", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(From(f, code), await IntegrationStore.SetEnabledAsync(c, code, false, u), "Switched off. Nothing is sent to this connection.")));
        web.MapPost("/connect/{code}/default", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(code), await IntegrationStore.SetDefaultAsync(c, code, u), "This is now the default connection of its kind.")));
        web.MapPost("/connect/{code}/backup", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(code), await IntegrationStore.SetBackupAsync(c, code, f["backup_code"], int.TryParse(f["failover_after"], out int n) ? n : -1, u), "Backup saved.")));
        web.MapPost("/connect/{code}/reporting", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(code), await IntegrationStore.SetReportingAsync(c, code, f["report_period"], int.TryParse(f["report_delay_hours"], out int h) ? h : -1, f["report_names"] == "on", f["report_departments"] == "on", u), "Reporting saved.")));
        web.MapPost("/connect/{code}/report-now", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            if (!DateOnly.TryParseExact(f["day"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return back(At(code), ApiReply.Error(400, "INVALID_DAY", "Choose a day in the period."), "");
            var r = await PerformanceReporting.SendPeriodAsync(c, code, f["period_kind"], day, f["correction"] == "on", u);
            return back(At(code), r, r.Status == 200 ? "Queued: " + r.Body["employees"] + " employee(s). It is sent in the background; see the activity." : "");
        }));
        web.MapPost("/connect/{code}/internal", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(At(code), await IntegrationStore.SetInternalAsync(c, code, f["allow"] == "on", f["reason"], u), f["allow"] == "on" ? "Authorised as an internal service. Test it again." : "Internal addresses are no longer allowed for this connection.")));
        web.MapPost("/connect/{code}/archive", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await IntegrationStore.ArchiveAsync(c, code, u);
            return back(r.Status == 200 ? "/dashboard/connect" : At(code), r, "Archived. Its history is kept; the key was erased.");
        }));

        web.MapGet("/connect/{code}/activity", (HttpContext ctx, string code, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var r = await IntegrationStore.FindAsync(c, code);
            if (r == null) return Gone(u);
            return DashboardPages.Page((string)r["name"] + ": activity", await HubPages.ConnectionActivityAsync(c, r), u);
        }));

        // ---- the two delivery queues
        web.MapGet("/connect/queue/{queue}", (HttpContext ctx, string queue, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (queue is not ("itms" or "performance")) return Results.NotFound();
            return DashboardPages.Page(queue == "itms" ? "ITMS delivery queue" : "Performance delivery queue",
                await HubPages.QueuePageAsync(c, queue, ctx.Request.Query["state"].ToString(), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)), u);
        }));
        web.MapGet("/connect/queue/itms/{id}/{revision:int}/cancel", (HttpContext ctx, string id, int revision, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return OnlyBoss(u);
            if (!Guid.TryParse(id, out var g)) return Results.NotFound();
            var r = (await Sql.RowsAsync(c, null, "SELECT o.request_id, o.state, o.attempts, i.serial_number FROM itms_outbox o JOIN inspections i USING (inspection_id, revision) WHERE o.inspection_id = @i AND o.revision = @r", ("i", g), ("r", revision))).FirstOrDefault();
            return r == null ? Results.NotFound() : DashboardPages.Page("Cancel a delivery", HubPages.QueueCancel("itms", r, "/dashboard/connect/queue/itms/" + g + "/" + revision + "/cancel", DashboardAuth.Csrf(ctx), Msg(ctx)), u);
        }));
        web.MapGet("/connect/queue/performance/{id}/cancel", (HttpContext ctx, string id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return OnlyBoss(u);
            if (!Guid.TryParse(id, out var g)) return Results.NotFound();
            var r = (await Sql.RowsAsync(c, null, "SELECT period_kind, period_start::text AS period_start, revision, state, attempts FROM performance_deliveries WHERE delivery_id = @i", ("i", g))).FirstOrDefault();
            return r == null ? Results.NotFound() : DashboardPages.Page("Cancel a delivery", HubPages.QueueCancel("performance", r, "/dashboard/connect/queue/performance/" + g + "/cancel", DashboardAuth.Csrf(ctx), Msg(ctx)), u);
        }));
        web.MapPost("/connect/queue/itms/{id}/{revision:int}/{action}", (HttpContext ctx, string id, int revision, string action, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            const string To = "/dashboard/connect/queue/itms";
            if (!Guid.TryParse(id, out var g)) return back(To, ApiReply.Error(400, "INVALID_ID", "Not an item."), "");
            return action switch
            {
                "retry" => back(To, await ItmsRelay.RetryAsync(c, g, revision, u), "Queued to be sent again now, to the same connection with the same request id."),
                "cancel" => await ItmsRelay.CancelAsync(c, g, revision, f["reason"], u) is var r && r.Status == 200 ? back(To, r, "Cancelled. The item is kept with its history.") : back(To + "/" + g + "/" + revision + "/cancel", r, ""),
                _ => Results.NotFound(),
            };
        }));
        web.MapPost("/connect/queue/performance/{id}/{action}", (HttpContext ctx, string id, string action, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            const string To = "/dashboard/connect/queue/performance";
            if (!Guid.TryParse(id, out var g)) return back(To, ApiReply.Error(400, "INVALID_ID", "Not a delivery."), "");
            return action switch
            {
                "retry" => back(To, await PerformanceReporting.RetryAsync(c, g, u), "Queued to be sent again now, with the same idempotency key."),
                "cancel" => await PerformanceReporting.CancelAsync(c, g, f["reason"], u) is var r && r.Status == 200 ? back(To, r, "Cancelled. The report is kept with its history.") : back(To + "/" + g + "/cancel", r, ""),
                _ => Results.NotFound(),
            };
        }));
    }
}

/// <summary>Figures the Connections pages show: queue sizes, and what uses a connection.</summary>
public static class ConnectionFacts
{
    public static async Task<Dictionary<string, long>> QueueCountsAsync(NpgsqlConnection c)
    {
        var d = new Dictionary<string, long>();
        foreach (var r in await Sql.RowsAsync(c, null,
            @"SELECT 'itms_open' AS k, count(*) AS n FROM itms_outbox WHERE state IN ('PENDING', 'HELD', 'PROCESSING', 'FAILED', 'UNCONFIRMED')
              UNION ALL SELECT 'itms_failed', count(*) FROM itms_outbox WHERE state = 'GAVE_UP'
              UNION ALL SELECT 'performance_open', count(*) FROM performance_deliveries WHERE state IN ('PENDING', 'PROCESSING', 'RETRY_SCHEDULED')
              UNION ALL SELECT 'performance_failed', count(*) FROM performance_deliveries WHERE state = 'FAILED'"))
            d[(string)r["k"]] = (long)r["n"];
        return d;
    }

    public static async Task<Dictionary<string, object>> AboutAsync(NpgsqlConnection c, Dictionary<string, object> r) =>
        (await Sql.RowsAsync(c, null,
            @"SELECT (SELECT count(*) FROM usb_devices WHERE integration_code = @c) AS own_usbs,
                     (SELECT count(*) FROM usb_groups WHERE integration_code = @c AND archived_at IS NULL) AS groups,
                     (SELECT string_agg(name, ', ' ORDER BY name) FROM integrations WHERE backup_code = @c AND archived_at IS NULL) AS backup_for,
                     (SELECT count(*) FROM integration_attempts WHERE connection_code = @c) AS attempts,
                     (SELECT max(started_at) FROM integration_attempts WHERE connection_code = @c AND result IN ('SUCCEEDED', 'ALREADY_RECEIVED')) AS last_delivered",
            ("c", r["code"])))[0];
}

public static partial class HubPages
{
    private static string Pill(Connections.Health h) =>
        "<span class=\"pill " + h.Tone + "\">" + (h.Tone.Length == 0 ? "" : HubIcons.Svg(h.Tone == "ok" ? "ok" : h.Tone == "bad" ? "bad" : "warn", 13)) + E(h.Text) + "</span>";

    private static string StatePill((string Text, string Tone) s) =>
        "<span class=\"pill " + s.Tone + "\">" + (s.Tone.Length == 0 ? "" : HubIcons.Svg(s.Tone == "ok" ? "ok" : s.Tone == "bad" ? "bad" : "warn", 13)) + E(s.Text) + "</span>";

    private static string Act(string action, string csrf, string label, string cls = "", string confirm = null, string busy = "Working…", string extra = "") =>
        "<form method=\"post\" action=\"" + E(action) + "\" class=\"inline\"" + (confirm == null ? "" : " data-confirm=\"" + HubText.Raw(confirm) + "\"") + "><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" + extra +
        "<button type=\"submit\"" + (cls.Length == 0 ? "" : " class=\"" + cls + "\"") + " data-busy=\"" + E(busy) + "\">" + E(label) + "</button></form>";

    private static string ActivateConfirm(Dictionary<string, object> r) => (string)r["environment"] == "production"
        ? "Activate \"" + r["name"] + "\"? This is a PRODUCTION connection: live data can be sent to " + r["base_url"] + " from now on."
        : "Activate \"" + r["name"] + "\" (" + r["environment"] + ")?";

    private static string When(object t) => t == null || t.ToString().Length == 0 ? "never" : E(t);   // stored times arrive as UTC text; the page shows them in the Hub's time zone

    /// <summary>System Settings, Connections: four sections, a card per connection, one place for every outgoing connection.</summary>
    public static string ConnectionList(List<Dictionary<string, object>> rows, Dictionary<string, long> queues, string csrf, string message, bool good, bool mayManage, string path)
    {
        var sb = new StringBuilder("<h2>Connections</h2><p class=\"lead\">Every system this Hub sends data to. Each connection is entered once, tested, and switched on separately.</p>").Append(Notice(message, good));
        if (mayManage) sb.Append("<p><a class=\"btn primary\" href=\"/dashboard/connect/new\">").Append(HubIcons.Svg("plus", 16)).Append("Add connection</a></p>");
        else sb.Append("<p class=\"warn notice\" role=\"status\"><span>You can view this page. Only a Super Admin can change a connection.</span></p>");

        // Where laptops go right now, said once and unmistakably.
        var dest = rows.FirstOrDefault(r => (string)r["kind"] == "ITMS" && (bool)r["is_default"]);
        bool live = dest != null && (bool)dest["enabled"] && ((string)dest["base_url"]).Length > 0;
        sb.Append("<div class=\"dest ").Append(live ? "env-" + E(dest["environment"]) : "off").Append("\"><span class=\"k\">Laptops are sent to</span>");
        if (live) sb.Append("<b>").Append(E(dest["name"])).Append("</b>").Append(EnvBadge(dest["environment"])).Append("<span class=\"addr\">").Append(E(dest["base_url"])).Append("</span>")
                    .Append("<span class=\"muted\">").Append(path == IntegrationStore.Direct ? "by each USB that has permission, unless its USB or group names another connection" : "by the Hub relay, unless a USB or its group names another connection").Append("</span>");
        else sb.Append("<b>Nowhere yet</b><span class=\"muted\">").Append(dest == null ? "No ITMS connection is the default." : "The default ITMS connection \"" + E(dest["name"]) + "\" is switched off.").Append("</span>");
        sb.Append("</div>");

        foreach (var (id, title, lead, kinds) in Connections.Sections)
        {
            var mine = rows.Where(r => kinds.Contains((string)r["kind"])).ToList();
            sb.Append("<section class=\"connsec\" id=\"").Append(id).Append("\"><h3>").Append(E(title)).Append("</h3><p class=\"muted\">").Append(E(lead)).Append("</p><p class=\"acts\">");
            if (mayManage) sb.Append("<a class=\"btn\" href=\"/dashboard/connect/new?type=").Append(id).Append("\">").Append(HubIcons.Svg("plus", 14)).Append("Add</a>");
            if (id is "itms" or "performance")
            {
                long open = queues.GetValueOrDefault(id + "_open"), failed = queues.GetValueOrDefault(id + "_failed");
                sb.Append("<a class=\"btn\" href=\"/dashboard/connect/queue/").Append(id).Append("\">Delivery queue: ").Append(open).Append(" waiting").Append(failed > 0 ? ", " + failed + " failed" : "").Append("</a>");
            }
            sb.Append("</p>");
            if (mine.Count == 0) sb.Append("<p class=\"empty\">No connections yet.</p>");
            else sb.Append("<div class=\"conns\">").Append(string.Concat(mine.Select(r => Card(r, rows, csrf, mayManage)))).Append("</div>");
            sb.Append("</section>");
        }
        sb.Append("<details class=\"adv\"><summary>Advanced</summary><p class=\"muted\">Which USBs may send, the choice between sending from the laptop and the Hub relay, archived connections and the full change history are under ")
          .Append("<a href=\"/dashboard/api\">API &amp; Environments</a>. Each USB's own connection is chosen on the USB's page, a group's under USB groups. Keys that let other systems read from this Hub are under <a href=\"/dashboard/connections\">Connected systems</a>.</p></details>");
        return sb.ToString();
    }

    private static string Card(Dictionary<string, object> r, List<Dictionary<string, object>> all, string csrf, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/connect/" + U(code), name = (string)r["name"];
        var h = Connections.HealthOf(r);
        bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true, draft = r["saved_at"] == null;
        const string FromList = "<input type=\"hidden\" name=\"from\" value=\"list\">";
        var backupOf = all.Where(o => o["backup_code"] as string == code).Select(o => (string)o["name"]).ToList();
        var sb = new StringBuilder("<div class=\"conn").Append((string)r["environment"] == "production" ? " prod" : "").Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(name))).Append("</span><span><b>")
          .Append(E(name)).Append("</b><span>").Append(E(Connections.TypeOfKind((string)r["kind"]).Title)).Append("</span></span></span>")
          .Append("<span>").Append(EnvBadge(r["environment"]))
          .Append(draft ? " <span class=\"tag\">unfinished</span>" : "")
          .Append((bool)r["is_default"] && (string)r["kind"] == "ITMS" ? " <span class=\"tag\">default</span>" : "")
          .Append(backupOf.Count > 0 ? " <span class=\"tag\">backup for " + E(string.Join(", ", backupOf)) + "</span>" : "")
          .Append(r["backup_code"] is string b ? " <span class=\"tag\">has a backup</span>" : "").Append("</span>")
          .Append("<span class=\"addr\">").Append(((string)r["base_url"]).Length == 0 ? "Address not entered" : E(Connections.ShownAddress(r))).Append("</span>")
          .Append("<span class=\"foot\">").Append(Pill(h)).Append("<span>").Append(on ? "Enabled" : "Disabled").Append("</span></span>")
          .Append("<span class=\"addr\">").Append(E(h.Detail)).Append("</span>")
          .Append("<span class=\"addr\">Last tested: ").Append(When(r["last_test_at"])).Append(r["last_test_ok"] is true ? " (succeeded)" : r["last_test_ok"] is false ? " (failed)" : "").Append("</span>")
          .Append("<span class=\"acts\">");
        if (mayManage && draft) sb.Append("<a class=\"btn primary\" href=\"").Append(at).Append(r["credential"] is "NOT_SET" && (string)r["auth_type"] != "NONE" ? "/auth" : "").Append("\">Continue set-up</a>");
        else if (mayManage)
        {
            sb.Append(Act(at + "/test", csrf, "Test", "", null, "Testing…", FromList));
            if (on) sb.Append(Act(at + "/disable", csrf, "Deactivate", "", "Switch off \"" + name + "\"? Nothing will be sent to it until it is activated again.", "Working…", FromList));
            else if (tested) sb.Append(Act(at + "/activate", csrf, "Activate", "", ActivateConfirm(r), "Working…", FromList));
        }
        sb.Append("<a class=\"btn\" href=\"").Append(at).Append("\">").Append(mayManage ? "Edit" : "View").Append("</a>")
          .Append("<a class=\"btn\" href=\"").Append(at).Append("/activity\">View activity</a></span></div>");
        return sb.ToString();
    }

    private static string WizardSteps(int current) =>
        "<ol class=\"wiz\" aria-label=\"Steps\">" + string.Concat(new[] { "Choose type", "Name and address", "Sign-in", "Test", "Save", "Activate" }.Select((s, i) =>
            "<li class=\"" + (i + 1 < current ? "done" : i + 1 == current ? "now" : "") + "\"" + (i + 1 == current ? " aria-current=\"step\"" : "") + "><span>" + (i + 1) + "</span>" + E(s) + "</li>")) + "</ol>";

    /// <summary>Step 1: what are you connecting to.</summary>
    public static string ConnectionChoose()
    {
        var sb = new StringBuilder("<h2>Add connection</h2>").Append(WizardSteps(1)).Append("<p class=\"lead\">What do you want to connect to?</p><div class=\"conns\">");
        foreach (var t in Connections.Types)
            sb.Append("<a class=\"conn\" href=\"/dashboard/connect/new?type=").Append(U(t.Id)).Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(t.Title))).Append("</span><span><b>")
              .Append(E(t.Title)).Append("</b></span></span><span class=\"addr wrap\">").Append(E(t.About)).Append("</span></a>");
        return sb.Append("</div><p><a href=\"/dashboard/connect\">Cancel</a></p>").ToString();
    }

    private static string EnvText(string e) => e switch
    {
        "production" => "Production: the live system with real data",
        "staging" => "Staging: a test copy, for trying things safely",
        "test" => "Test: a system used only for testing",
        "cloud" => "Cloud",
        _ => "Custom",
    };

    /// <summary>Step 2: name, environment and address. Nothing else.</summary>
    public static string ConnectionNew(Connections.ServiceType t, string csrf, string error, string name, string env, string url, string endpoint)
    {
        var sb = new StringBuilder("<h2>Add connection: ").Append(E(t.Title)).Append("</h2>").Append(WizardSteps(2)).Append(Notice(error, false));
        string chosen = t.Environments.Contains(env) ? env : t.Environments[0];
        string inner = "<input type=\"hidden\" name=\"type\" value=\"" + E(t.Id) + "\">" +
            Field("name", "Connection name", string.IsNullOrEmpty(name) ? t.DefaultName + (chosen is "staging" or "test" ? " " + chosen : "") : name, "required minlength=\"2\" maxlength=\"60\"") +
            "<p class=\"hint\">Your own name for it, for example \"" + E(t.DefaultName) + " production\" or \"" + E(t.DefaultName) + " backup\". It is shown on cards and in lists.</p>" +
            (t.Environments.Length > 1 ? Choice("environment", "Environment", t.Environments.Select(e => (e, EnvText(e))), chosen) +
                "<p class=\"hint\">Production and staging are kept apart: data is never moved from one to the other by itself.</p>" : "<input type=\"hidden\" name=\"environment\" value=\"" + E(chosen) + "\">") +
            Field("base_url", "Server address", url, "type=\"url\" required maxlength=\"300\" placeholder=\"" + E(t.Example) + "\"") +
            "<p class=\"hint\">The web address of the other system, starting with https://. Example: " + E(t.Example) + ". Only the server, nothing after it.</p>" +
            (t.Endpoint ? Field("endpoint_path", "Endpoint that receives the data", string.IsNullOrEmpty(endpoint) ? "" : endpoint, "required maxlength=\"200\" placeholder=\"" + E(t.EndpointExample) + "\"") +
                "<p class=\"hint\">The path the other system's administrator gives you, starting with /. Example: " + E(t.EndpointExample) + ".</p>" : "");
        sb.Append(Form("/dashboard/connect/new", csrf, inner, "Continue", "block stack"));
        sb.Append("<p class=\"muted\">Nothing is sent to the other system yet. The connection stays unfinished and switched off until you save and activate it.</p><p><a href=\"/dashboard/connect/new\">Back</a></p>");
        return sb.ToString();
    }

    /// <summary>Step 3: how the other system checks who is calling.</summary>
    public static string ConnectionAuth(Dictionary<string, object> r, string csrf, string error)
    {
        var t = Connections.TypeOfKind((string)r["kind"]);
        string code = (string)r["code"];
        bool has = (string)r["credential"] == "SET";
        var sb = new StringBuilder("<h2>").Append(E(r["name"])).Append(" ").Append(EnvBadge(r["environment"])).Append("</h2>").Append(r["saved_at"] == null ? WizardSteps(3) : "").Append(Notice(error, false));
        string inner = (t.ChooseAuth ? Choice("auth_type", "How it signs in", AuthChoices.Where(a => a.Item1 != "NONE" || t.Kind is not ("ITMS" or "PERFORMANCE")), (string)r["auth_type"]) +
                "<p class=\"hint\">The other system's administrator tells you which one. Most use a key or token.</p>" +
                Optional("auth_user", "User name", (string)r["auth_user"], "maxlength=\"100\" autocomplete=\"off\"") + "<p class=\"hint\">Only for \"User name and password\".</p>" : "") +
            (has ? Optional("secret", t.KeyLabel, "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"") + "<p class=\"hint\">A key is saved (ends in ••••" + E(r["secret_hint"]) + "). Leave empty to keep it.</p>"
                 : Field("secret", t.KeyLabel, "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"" + (t.Kind is "ITMS" or "PERFORMANCE" ? " required" : ""))) +
            "<p class=\"hint\">Paste it exactly as the other system issued it. It is stored encrypted on the server and can never be shown again, only replaced.</p>" +
            "<details class=\"adv\"><summary>Advanced settings</summary>" + Optional("auth_header", "Header that carries an API key", (string)r["auth_header"], "maxlength=\"60\"") +
            "<p class=\"hint\">Only for \"API key in a header\". Leave as it is unless told otherwise.</p></details>";
        sb.Append(Form("/dashboard/connect/" + U(code) + "/auth", csrf, inner, "Continue to the test", "block stack"));
        return sb.Append("<p><a href=\"/dashboard/connect/").Append(U(code)).Append("\">Back</a></p>").ToString();
    }

    /// <summary>Steps 4 to 6 for an unfinished connection, and afterwards the place to manage it.</summary>
    public static string ConnectionDetail(Dictionary<string, object> r, Dictionary<string, object> about, List<Dictionary<string, object>> all, string csrf, string message, bool good, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/connect/" + U(code), kind = (string)r["kind"], name = (string)r["name"];
        var t = Connections.TypeOfKind(kind);
        var h = Connections.HealthOf(r);
        bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true, none = (string)r["auth_type"] == "NONE", draft = r["saved_at"] == null;
        var sb = new StringBuilder("<h2>").Append(E(name)).Append(" ").Append(EnvBadge(r["environment"])).Append("</h2>");
        if (draft) sb.Append(WizardSteps(h.Code == "NOT_CONFIGURED" ? 3 : tested ? 5 : 4));
        else if (!on) sb.Append(WizardSteps(tested ? 6 : 4));
        sb.Append(Notice(message, good)).Append("<p><a href=\"/dashboard/connect#").Append(Connections.Sections.First(s => s.Kinds.Contains(kind)).Id).Append("\">All connections</a> · <a href=\"").Append(at).Append("/activity\">View activity</a></p>");

        // One obvious next action.
        if (mayManage)
        {
            sb.Append("<div class=\"actions\">");
            if (h.Code == "NOT_CONFIGURED") sb.Append("<a class=\"btn primary\" href=\"").Append(at).Append("/auth\">Enter the sign-in details</a>");
            else if (draft && !tested) sb.Append(Act(at + "/test", csrf, "TEST CONNECTION", "primary", null, "Testing…")).Append(Act(at + "/save", csrf, "Save without a successful test", "", "Save \"" + name + "\" without a successful test? It cannot be activated until a test succeeds."));
            else if (draft) sb.Append(Act(at + "/save", csrf, "Save connection", "primary")).Append(Act(at + "/test", csrf, "Test again", "", null, "Testing…"));
            else if (!tested) sb.Append(Act(at + "/test", csrf, "TEST CONNECTION", "primary", null, "Testing…"));
            else if (!on) sb.Append(Act(at + "/activate", csrf, "Activate", "primary", ActivateConfirm(r))).Append(Act(at + "/test", csrf, "Test again", "", null, "Testing…"));
            else sb.Append(Act(at + "/test", csrf, "Test connection", "primary", null, "Testing…"))
                   .Append(Act(at + "/disable", csrf, "Deactivate", "", "Switch off \"" + name + "\"? Nothing will be sent to it until it is activated again."));
            if (draft) sb.Append(Act(at + "/discard", csrf, "Discard", "danger", "Discard the unfinished connection \"" + name + "\"?"));
            sb.Append("</div><p class=\"muted\">").Append(kind == "ITMS"
                ? "The test asks ITMS whether it accepts the key by sending an empty request, which ITMS refuses. Nothing is created there."
                : "The test reads one page from the server with the key. Nothing is written there.")
              .Append(" Testing never switches a connection on; activating is always a separate step.</p>");
        }

        sb.Append("<div class=\"tablewrap\"><table>")
          .Append("<tr><th scope=\"row\">Status</th><td>").Append(Pill(h)).Append(" <span class=\"muted\">").Append(E(h.Detail)).Append("</span></td></tr>")
          .Append("<tr><th scope=\"row\">Enabled</th><td>").Append(on ? "<b>Yes</b>" : "No").Append(draft ? " (unfinished: save it first)" : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Service</th><td>").Append(E(t.Title)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Address</th><td>").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Not entered</span>" : E(Connections.ShownAddress(r))).Append((bool)r["allow_internal"] ? " <span class=\"tag\">internal service, authorised</span>" : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Sign-in</th><td>").Append(AuthText(r)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Key</th><td>").Append(none ? "None needed" : CredentialText(r)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last test</th><td>").Append(When(r["last_test_at"])).Append(r["last_test_ok"] is true ? ", succeeded" : r["last_test_ok"] is false ? ", failed" : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last successful test</th><td>").Append(When(r["last_ok_at"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last delivery</th><td>").Append(When(about["last_delivered"])).Append(" <span class=\"muted\">(").Append(about["attempts"]).Append(" attempt(s) in total)</span></td></tr>");
        if (r["last_test_ok"] is false || ((string)r["last_error"]).Length > 0)
        {
            var (title, next) = Connections.Explain(r["last_error"] as string, r);
            sb.Append("<tr><th scope=\"row\">Last error</th><td>").Append(When(r["last_error_at"])).Append(": <b>").Append(E(title)).Append("</b> ").Append(E(next)).Append("</td></tr>");
        }
        if (kind == "ITMS")
            sb.Append("<tr><th scope=\"row\">Used by</th><td>").Append((bool)r["is_default"] ? "<b>Default</b>: every USB without a connection of its own or of its group. " : "")
              .Append(about["own_usbs"]).Append(" USB(s) chosen directly, ").Append(about["groups"]).Append(" USB group(s).</td></tr>");
        sb.Append("<tr><th scope=\"row\">Connection ID</th><td><code>").Append(E(r["connection_id"])).Append("</code></td></tr>")
          .Append("<tr><th scope=\"row\">Created</th><td>").Append(When(r["created_at"])).Append(((string)r["created_by"]).Length > 0 ? " by " + E(r["created_by"]) : "").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last changed</th><td>").Append(When(r["updated_at"])).Append(((string)r["updated_by"]).Length > 0 ? " by " + E(r["updated_by"]) : "").Append("</td></tr>")
          .Append("</table></div>");
        if (!mayManage) return sb.Append("<p class=\"muted\">Only a Super Admin can change a connection.</p>").ToString();

        // Routing: default and backup. Only the services that deliver data have them.
        if (!draft && kind is "ITMS" or "PERFORMANCE")
        {
            sb.Append("<h3>Routing</h3>");
            if (kind == "ITMS" && !(bool)r["is_default"]) sb.Append(Act(at + "/default", csrf, "Make this the default ITMS connection", "", "Make \"" + name + "\" the default? Every USB without a connection of its own or of its group will send here."));
            var candidates = all.Where(o => (string)o["code"] != code && (string)o["kind"] == kind && (string)o["environment"] == (string)r["environment"] && o["saved_at"] != null).ToList();
            sb.Append(Form(at + "/backup", csrf,
                Choice("backup_code", "Backup connection", new[] { ("", "No backup") }.Concat(candidates.Select(o => ((string)o["code"], (string)o["name"]))), r["backup_code"] as string ?? "") +
                Choice("failover_after", "Use it after", Enumerable.Range(1, 5).Select(n => (n.ToString(CultureInfo.InvariantCulture), n + " attempt(s) that could not reach this connection")), Math.Max(1, (int)(long)r["failover_after"]).ToString(CultureInfo.InvariantCulture)) +
                "<p class=\"hint\">Only for data the Hub delivers itself" + (kind == "ITMS" ? " (the Hub relay; a laptop sending directly always uses its own connection)" : "") + ". The backup must be in the same environment. It is used only when this connection could not be reached at all, never after a timeout or an answer, so the same data never reaches two systems. Nothing is ever sent to all connections at once.</p>" +
                (candidates.Count == 0 ? "<p class=\"hint\">No other saved " + E(t.Title) + " connection in " + E(r["environment"]) + " exists yet.</p>" : ""),
                "Save routing", "block stack"));
        }
        if (!draft && kind == "PERFORMANCE")
        {
            sb.Append("<h3>Reporting</h3>").Append(Form(at + "/reporting", csrf,
                Choice("report_period", "Send automatically", new[] { ("OFF", "Off: only when I send a period"), ("DAILY", "Every day, for the day before"), ("WEEKLY", "Every week (Monday to Sunday)"), ("MONTHLY", "Every month") }, (string)r["report_period"]) +
                Field("report_delay_hours", "Hours to wait after a period ends", Convert.ToString(r["report_delay_hours"], CultureInfo.InvariantCulture), "type=\"number\" min=\"0\" max=\"168\" required") +
                "<p class=\"hint\">Gives laptops that were offline time to sync, so the figures are complete. Reporting starts with the current period; earlier periods are sent only when you ask.</p>" +
                "<label class=\"check\"><input type=\"checkbox\" name=\"report_names\"" + ((bool)r["report_names"] ? " checked" : "") + "> Include employee names</label>" +
                "<label class=\"check\"><input type=\"checkbox\" name=\"report_departments\"" + ((bool)r["report_departments"] ? " checked" : "") + "> Include departments</label>" +
                "<p class=\"hint\">Without these, employees are identified by their employee ID only. Switch names on only if this system is authorised to receive them. Figures sent: inspections, passed, failed, incomplete, pass rate, unique laptops, active days, and the same for the period before. See the documentation for the exact format.</p>",
                "Save reporting", "block stack"));
            sb.Append(Form(at + "/report-now", csrf,
                Choice("period_kind", "Period", new[] { ("DAILY", "Day"), ("WEEKLY", "Week"), ("MONTHLY", "Month") }, (string)r["report_period"] is "OFF" ? "WEEKLY" : (string)r["report_period"]) +
                Field("day", "Any day in it", DateTime.UtcNow.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "type=\"date\" required") +
                "<label class=\"check\"><input type=\"checkbox\" name=\"correction\"> Send again as a correction if it was already sent</label>",
                "Send this period", "block stack"));
        }

        sb.Append("<h3>Details</h3>").Append(Form(at, csrf,
            Field("name", "Connection name", name, "required minlength=\"2\" maxlength=\"60\"") +
            Field("base_url", "Server address", (string)r["base_url"], "type=\"url\" required maxlength=\"300\" placeholder=\"https://\"") +
            (t.Endpoint ? Field("endpoint_path", "Endpoint that receives the data", (string)r["endpoint_path"], "required maxlength=\"200\" placeholder=\"" + E(t.EndpointExample) + "\"") : "") +
            ((string)r["auth_type"] == "BASIC" ? Field("auth_user", "User name", (string)r["auth_user"], "required maxlength=\"100\" autocomplete=\"off\"") : "") +
            (none ? "" : Optional("secret", (string)r["credential"] == "SET" ? "New key" : "Key", "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"") +
                "<p class=\"hint\">" + ((string)r["credential"] == "SET" ? "Leave empty to keep the saved key (ends in ••••" + E(r["secret_hint"]) + "). Type a new one only to replace it." : "Paste the key the other system issued.") + "</p>") +
            "<details class=\"adv\"><summary>Advanced settings</summary>" +
                ((string)r["auth_type"] == "API_KEY" ? Field("auth_header", "Header that carries the key", (string)r["auth_header"], "required maxlength=\"60\"") : "") +
                (kind == "ITMS" ? "" : Optional("test_path", "Page read by the test", (string)r["test_path"], "maxlength=\"200\" placeholder=\"/health\"")) +
                Field("timeout_seconds", "Seconds to wait for an answer", Convert.ToString(r["timeout_seconds"], CultureInfo.InvariantCulture), "type=\"number\" min=\"3\" max=\"120\" required") +
                "<p class=\"hint\">These have working defaults. Change them only if the other system's administrator tells you to.</p></details>",
            "Save changes", "block stack"));
        sb.Append("<p><a href=\"").Append(at).Append("/auth\">Change how it signs in</a></p>");

        sb.Append("<details class=\"adv\"><summary>Advanced: internal service, archive</summary>")
          .Append("<p class=\"muted\">The Hub connects only to addresses on the internet. A service on this server or the company network needs a Super Admin's authorisation, with the reason recorded.</p>")
          .Append(Form(at + "/internal", csrf, "<label class=\"check\"><input type=\"checkbox\" name=\"allow\"" + ((bool)r["allow_internal"] ? " checked" : "") + "> This is a legitimate internal service</label>" +
                Optional("reason", "Which service and why", (string)r["allow_internal_reason"], "maxlength=\"300\""), "Save", "block stack"));
        if (!draft && !(bool)r["is_default"])
            sb.Append(Act(at + "/archive", csrf, "Archive this connection", "danger", "Archive \"" + name + "\"? It stops being used, its key is erased, and its history is kept."));
        sb.Append("</details>");
        return sb.ToString();
    }

    /// <summary>What a connection did: every delivery attempt, the items bound to it, and its change history.</summary>
    public static async Task<string> ConnectionActivityAsync(NpgsqlConnection c, Dictionary<string, object> r)
    {
        string code = (string)r["code"];
        var sb = new StringBuilder("<h2>").Append(E(r["name"])).Append(": activity ").Append(EnvBadge(r["environment"])).Append("</h2><p><a href=\"/dashboard/connect/").Append(U(code)).Append("\">Back to the connection</a></p>");
        var attempts = await Sql.RowsAsync(c, null,
            @"SELECT started_at, queue, item_ref, environment, used_backup, http_status, result, duration_ms, detail FROM integration_attempts WHERE connection_code = @c ORDER BY started_at DESC LIMIT 100", ("c", code));
        sb.Append("<h3>Delivery attempts</h3>").Append(attempts.Count == 0 ? "<p class=\"empty\">None yet.</p>" : Table(attempts, (k, row) => k switch
        {
            "started_at" => When(row[k]),
            "used_backup" => (bool)row[k] ? "backup" : "",
            "result" => Status(row[k]),
            _ => E(row[k]),
        }, ("started_at", "When"), ("queue", "Queue"), ("item_ref", "Item"), ("result", "Result"), ("http_status", "HTTP"), ("duration_ms", "ms"), ("used_backup", "Route"), ("detail", "Detail")));
        if ((string)r["kind"] == "PERFORMANCE")
        {
            var deliveries = await Sql.RowsAsync(c, null,
                @"SELECT created_at, period_kind, period_start::text AS period_start, revision, employees, state, attempts, last_error, requested_by FROM performance_deliveries
                  WHERE connection_code = @c OR sent_to_code = @c ORDER BY created_at DESC LIMIT 50", ("c", code));
            sb.Append("<h3>Reports</h3>").Append(deliveries.Count == 0 ? "<p class=\"empty\">None yet.</p>" : Table(deliveries, (k, row) => k switch
            {
                "created_at" => When(row[k]),
                "state" => StatePill(Connections.QueueState("PERFORMANCE", (string)row[k])),
                _ => E(row[k]),
            }, ("created_at", "Queued"), ("period_kind", "Period"), ("period_start", "Starting"), ("revision", "Revision"), ("employees", "Employees"), ("state", "State"), ("attempts", "Attempts"), ("last_error", "Last error"), ("requested_by", "By")));
        }
        if ((string)r["kind"] == "ITMS")
        {
            var items = await Sql.RowsAsync(c, null,
                @"SELECT o.updated_at, o.inspection_id::text || '/' || o.revision AS item, i.serial_number, o.state, o.attempts, o.request_no, o.last_error FROM itms_outbox o JOIN inspections i USING (inspection_id, revision)
                  WHERE o.connection_code = @c ORDER BY o.updated_at DESC LIMIT 50", ("c", code));
            sb.Append("<h3>Laptops sent by the Hub relay</h3>").Append(items.Count == 0 ? "<p class=\"empty\">None yet.</p>" : Table(items, (k, row) => k switch
            {
                "updated_at" => When(row[k]),
                "state" => StatePill(Connections.QueueState("ITMS", (string)row[k])),
                _ => E(row[k]),
            }, ("updated_at", "Updated"), ("serial_number", "Serial"), ("state", "State"), ("attempts", "Attempts"), ("request_no", "ITMS request"), ("last_error", "Last error"), ("item", "Item")));
            var direct = await Sql.RowsAsync(c, null,
                "SELECT last_reported_at, registration_id, serial_number, outcome, error_category, attempts FROM itms_submissions WHERE integration_code = @c ORDER BY last_reported_at DESC LIMIT 50", ("c", code));
            sb.Append("<h3>Laptops sent directly by USBs</h3>").Append(direct.Count == 0 ? "<p class=\"empty\">None yet.</p>" : Table(direct, (k, row) => k switch
            {
                "last_reported_at" => When(row[k]),
                "outcome" => Status(row[k]),
                _ => E(row[k]),
            }, ("last_reported_at", "Reported"), ("registration_id", "USB"), ("serial_number", "Serial"), ("outcome", "Outcome"), ("error_category", "Error"), ("attempts", "Reports")));
        }
        var history = await Sql.RowsAsync(c, null,
            "SELECT occurred_at, actor_name, action, old_value, new_value, details FROM audit_logs WHERE target = @c ORDER BY occurred_at DESC LIMIT 100", ("c", code));
        sb.Append("<h3>Creation and changes</h3>").Append(history.Count == 0 ? "<p class=\"empty\">None recorded.</p>" : Table(history, (k, row) => k == "occurred_at" ? When(row[k]) : E(row[k]),
            ("occurred_at", "When"), ("actor_name", "Who"), ("action", "What"), ("old_value", "Before"), ("new_value", "After"), ("details", "Note")));
        return sb.ToString();
    }

    /// <summary>One delivery queue: counts by state and the latest items, with retry and cancel for a Super Admin.</summary>
    public static async Task<string> QueuePageAsync(NpgsqlConnection c, string queue, string state, string csrf, string message, bool good, bool mayManage)
    {
        bool itms = queue == "itms";
        string Q = itms ? "ITMS" : "PERFORMANCE";
        var sb = new StringBuilder("<h2>").Append(itms ? "ITMS delivery queue" : "Employee performance delivery queue").Append("</h2>").Append(Notice(message, good))
            .Append("<p class=\"lead\">").Append(itms
                ? "Laptops the Hub relay sends to ITMS. Each item keeps its request id and its connection, so a retry can never create a second record. Laptops that USBs send directly are listed on each connection's activity."
                : "Employee performance reports, one per connection and period. Each keeps its idempotency key, so a retry can never create a second record.")
            .Append("</p><p><a href=\"/dashboard/connect\">All connections</a></p>");
        var counts = await Sql.RowsAsync(c, null, itms ? "SELECT state, count(*) AS n FROM itms_outbox GROUP BY 1" : "SELECT state, count(*) AS n FROM performance_deliveries GROUP BY 1");
        var shown = new Dictionary<string, long>();
        foreach (var row in counts) { var (t, _) = Connections.QueueState(Q, (string)row["state"]); shown[t] = shown.GetValueOrDefault(t) + (long)row["n"]; }
        sb.Append("<p class=\"acts\">");
        foreach (var t in new[] { "Pending", "Processing", "Retry scheduled", "Failed", "Successful", "Cancelled" })
            sb.Append("<a class=\"btn").Append(state == t ? " primary" : "").Append("\" href=\"/dashboard/connect/queue/").Append(queue).Append("?state=").Append(U(t)).Append("\">").Append(E(t)).Append(": ").Append(shown.GetValueOrDefault(t)).Append("</a>");
        sb.Append("<a class=\"btn").Append(string.IsNullOrEmpty(state) ? " primary" : "").Append("\" href=\"/dashboard/connect/queue/").Append(queue).Append("\">All</a></p>");

        var rows = itms
            ? await Sql.RowsAsync(c, null,
                @"SELECT o.inspection_id::text AS id, o.revision, o.state, o.attempts, o.updated_at, o.next_attempt_at, o.last_error, o.cancel_reason, o.request_no, o.environment,
                         i.serial_number, coalesce(n.name, o.connection_code, '') AS connection, o.used_backup
                  FROM itms_outbox o JOIN inspections i USING (inspection_id, revision) LEFT JOIN integrations n ON n.code = o.connection_code
                  ORDER BY o.updated_at DESC LIMIT 300")
            : await Sql.RowsAsync(c, null,
                @"SELECT d.delivery_id::text AS id, d.revision, d.state, d.attempts, coalesce(d.last_attempt_at, d.created_at) AS updated_at, d.next_attempt_at, d.last_error, d.reason AS cancel_reason,
                         d.period_kind || ' ' || d.period_start::text AS period, d.employees, coalesce(n.environment, '') AS environment, coalesce(n.name, d.connection_code) AS connection, d.used_backup
                  FROM performance_deliveries d LEFT JOIN integrations n ON n.code = coalesce(d.sent_to_code, d.connection_code)
                  ORDER BY d.created_at DESC LIMIT 300");
        rows = rows.Where(r => string.IsNullOrEmpty(state) || Connections.QueueState(Q, (string)r["state"]).Text == state).Take(100).ToList();
        if (rows.Count == 0) return sb.Append("<p class=\"empty\">Nothing here.</p>").ToString();
        sb.Append(Table(rows, (k, r) => k switch
        {
            "state" => StatePill(Connections.QueueState(Q, (string)r["state"])),
            "updated_at" => When(r[k]),
            "connection" => E(r[k]) + " " + EnvBadge(r["environment"]) + ((bool)r["used_backup"] ? " <span class=\"tag\">backup</span>" : ""),
            "last_error" => E(((string)r["state"]) == "CANCELLED" ? r["cancel_reason"] : r[k]),
            "actions" => !mayManage ? "" : QueueActions(queue, r, csrf),
            _ => E(r[k]),
        }, itms
            ? new[] { ("updated_at", "Updated"), ("serial_number", "Serial"), ("state", "State"), ("connection", "Connection"), ("attempts", "Attempts"), ("request_no", "ITMS request"), ("last_error", "Last error"), ("actions", "") }
            : new[] { ("updated_at", "Updated"), ("period", "Period"), ("revision", "Revision"), ("employees", "Employees"), ("state", "State"), ("connection", "Connection"), ("attempts", "Attempts"), ("last_error", "Last error"), ("actions", "") }));
        return sb.ToString();
    }

    /// <summary>Cancelling a delivery: what it is, what cancelling means, and the reason, on a page of its own.</summary>
    public static string QueueCancel(string queue, Dictionary<string, object> r, string action, string csrf, string error)
    {
        bool itms = queue == "itms";
        var sb = new StringBuilder("<h2>Cancel a delivery</h2>").Append(Notice(error, false)).Append("<div class=\"tablewrap\"><table>");
        if (itms) sb.Append("<tr><th scope=\"row\">Laptop</th><td>").Append(E(r["serial_number"])).Append("</td></tr><tr><th scope=\"row\">Request id</th><td><code>").Append(E(r["request_id"])).Append("</code></td></tr>");
        else sb.Append("<tr><th scope=\"row\">Period</th><td>").Append(E(r["period_kind"])).Append(" from ").Append(E(r["period_start"])).Append(", revision ").Append(E(r["revision"])).Append("</td></tr>");
        sb.Append("<tr><th scope=\"row\">State</th><td>").Append(StatePill(Connections.QueueState(itms ? "ITMS" : "PERFORMANCE", (string)r["state"]))).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Attempts</th><td>").Append(E(r["attempts"])).Append("</td></tr></table></div>")
          .Append("<p>").Append(Convert.ToInt64(r["attempts"], CultureInfo.InvariantCulture) > 0
              ? "It was sent before. If an attempt reached the other system, the other system may already have it: cancelling here does not remove it there."
              : "It has not been sent yet. After cancelling, it is not sent.")
          .Append(" The item and its history are kept.</p>");
        sb.Append(Form(action, csrf, Field("reason", "Why it is cancelled", "", "required minlength=\"3\" maxlength=\"300\""), "Cancel this delivery", "block stack"));
        return sb.Append("<p><a href=\"/dashboard/connect/queue/").Append(queue).Append("\">Back to the queue</a></p>").ToString();
    }

    private static string QueueActions(string queue, Dictionary<string, object> r, string csrf)
    {
        string st = (string)r["state"], at = "/dashboard/connect/queue/" + queue + "/" + U((string)r["id"]) + (queue == "itms" ? "/" + r["revision"] : "");
        bool retry = queue == "itms" ? st is "FAILED" or "UNCONFIRMED" or "GAVE_UP" : st is "FAILED" or "RETRY_SCHEDULED";
        bool cancel = queue == "itms" ? st is "PENDING" or "HELD" or "FAILED" or "UNCONFIRMED" or "GAVE_UP" : st is "PENDING" or "RETRY_SCHEDULED" or "FAILED";
        return (retry ? Act(at + "/retry", csrf, "Retry now") : "") +
               (cancel ? "<a class=\"btn\" href=\"" + E(at + "/cancel") + "\">Cancel…</a>" : "");
    }
}
