using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.8.0: Connections. The guided way to connect the Hub to another system: choose what it is, enter the address and
/// the key once, test it for real, then switch it on as a separate, deliberate step. It is a simpler face on the same
/// encrypted store as API &amp; Environments (<see cref="IntegrationStore"/>): nothing is entered twice or kept twice.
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

    public sealed record Health(string Code, string Text, string Tone, string Detail);

    /// <summary>One plain state per connection. "Connected" is only ever said after a real, successful answer from the other system.</summary>
    public static Health HealthOf(Dictionary<string, object> r)
    {
        bool needsKey = (string)r["auth_type"] != "NONE";
        string error = r["last_error"] as string ?? "";
        if (((string)r["base_url"]).Length == 0 || needsKey && (string)r["credential"] != "SET")
            return new("NOT_CONFIGURED", "Not configured", "warn", ((string)r["base_url"]).Length == 0 ? "The server address is missing." : (string)r["credential"] == "UNREADABLE" ? "The saved key can no longer be read. Enter it again." : "The key is missing.");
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
            "NOT_CONFIGURED" => ("Service configuration incomplete.", "Enter the key first, then test again."),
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

        web.MapGet("/connect", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
            DashboardPages.Page("Connections", HubPages.ConnectionList(await IntegrationStore.ListAsync(c), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u),
                await IntegrationStore.PathAsync(c)), u)));

        web.MapGet("/connect/new", (HttpContext ctx, Database db) => signed(ctx, db, (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return Task.FromResult(DashboardPages.Page("Connections", HubPages.Notice("Only a Super Admin can add a connection.", false) + "<p><a href=\"/dashboard/connect\">Back to Connections</a></p>", u));
            var preset = Connections.PresetOf(ctx.Request.Query["service"].ToString());
            return Task.FromResult(DashboardPages.Page("Add a connection", preset == null ? HubPages.ConnectionChoose() :
                HubPages.ConnectionNew(preset, DashboardAuth.Csrf(ctx), Msg(ctx), ctx.Request.Query["name"].ToString(), ctx.Request.Query["url"].ToString(), ctx.Request.Query["user"].ToString(), ctx.Request.Query["auth"].ToString()), u));
        }));

        web.MapPost("/connect/new", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var preset = Connections.PresetOf(f["service"]);
            var r = await Connections.CreateAsync(c, preset, f["name"], f["base_url"], f["secret"], f["auth_type"], f["auth_user"], u);
            if (r.Status == 200) return back(At((string)r.Body["code"]), r, "Saved. The key is stored encrypted and will not be shown again. Now test the connection.");
            // Back to the form with what was typed, except the key, which is never put in an address.
            return back("/dashboard/connect/new?service=" + Uri.EscapeDataString(preset?.Id ?? "") + "&name=" + Uri.EscapeDataString(f["name"].ToString()) + "&url=" + Uri.EscapeDataString(f["base_url"].ToString())
                + "&user=" + Uri.EscapeDataString(f["auth_user"].ToString()) + "&auth=" + Uri.EscapeDataString(f["auth_type"].ToString()), r, "");
        }));

        web.MapGet("/connect/{code}", (HttpContext ctx, string code, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var r = await IntegrationStore.FindAsync(c, code);
            if (r == null || r["archived_at"] != null) return DashboardPages.Page("Connections", HubPages.Notice("This connection does not exist or was archived.", false) + "<p><a href=\"/dashboard/connect\">Back to Connections</a></p>", u);
            return DashboardPages.Page((string)r["name"], HubPages.ConnectionDetail(r, DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)), u);
        }));

        // Edit: the address, the name and, only when a new one is typed, the key. Changing where it points makes it "not tested" again.
        web.MapPost("/connect/{code}", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var old = await IntegrationStore.FindAsync(c, code);
            if (old == null) return back("/dashboard/connect", ApiReply.Error(404, "NOT_FOUND", "No such connection."), "");
            string secret = f["secret"].ToString().Trim();
            if (secret.Length > 0 && IntegrationStore.CredentialProblem(secret) is string bad) return back(At(code), ApiReply.Error(400, "INVALID_CREDENTIAL", bad), "");
            var r = await IntegrationStore.SaveAsync(c, code, f["base_url"], (string)old["environment"], (bool)old["enabled"], u,
                new IntegrationStore.ProfileEdit(f["name"], null, null, f.ContainsKey("auth_header") ? f["auth_header"].ToString() : null, f.ContainsKey("auth_user") ? f["auth_user"].ToString() : null,
                    f.ContainsKey("timeout_seconds") ? f["timeout_seconds"].ToString() : null, f.ContainsKey("test_path") ? f["test_path"].ToString() : null));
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
            string to = f.ContainsKey("from") && f["from"] == "list" ? "/dashboard/connect" : At(code);
            return r.Status == 200
                ? back(to, r, row["name"] + ": " + title + " " + next + ((bool)row["enabled"] ? "" : " It is still switched off: activate it when you are ready."))
                : back(to, ApiReply.Error(409, "TEST_FAILED", row["name"] + ": " + title + " " + next), "");
        }));

        web.MapPost("/connect/{code}/activate", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(f.ContainsKey("from") && f["from"] == "list" ? "/dashboard/connect" : At(code), await IntegrationStore.SetEnabledAsync(c, code, true, u), "Activated. The connection is switched on.")));
        web.MapPost("/connect/{code}/disable", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(f.ContainsKey("from") && f["from"] == "list" ? "/dashboard/connect" : At(code), await IntegrationStore.SetEnabledAsync(c, code, false, u), "Switched off. Nothing is sent to this connection.")));
    }
}

public static partial class HubPages
{
    private static string Pill(Connections.Health h) =>
        "<span class=\"pill " + h.Tone + "\">" + (h.Tone.Length == 0 ? "" : HubIcons.Svg(h.Tone == "ok" ? "ok" : h.Tone == "bad" ? "bad" : "warn", 13)) + E(h.Text) + "</span>";

    private static string Act(string action, string csrf, string label, string cls = "", string confirm = null, string busy = "Working…", string extra = "") =>
        "<form method=\"post\" action=\"" + E(action) + "\" class=\"inline\"" + (confirm == null ? "" : " data-confirm=\"" + HubText.Raw(confirm) + "\"") + "><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" + extra +
        "<button type=\"submit\"" + (cls.Length == 0 ? "" : " class=\"" + cls + "\"") + " data-busy=\"" + E(busy) + "\">" + E(label) + "</button></form>";

    private static string ActivateConfirm(Dictionary<string, object> r) => (string)r["environment"] == "production"
        ? "Activate \"" + r["name"] + "\"? This is a PRODUCTION connection: live data can be sent to " + r["base_url"] + " from now on."
        : "Activate \"" + r["name"] + "\" (" + r["environment"] + ")?";

    /// <summary>System Settings, Connections: one card per connection, with its state and the three things one does with it.</summary>
    public static string ConnectionList(List<Dictionary<string, object>> rows, string csrf, string message, bool good, bool mayManage, string path)
    {
        var sb = new StringBuilder("<h2>Connections</h2><p class=\"lead\">The other systems this Hub talks to. Each is entered once, tested, and switched on separately.</p>").Append(Notice(message, good));
        if (mayManage) sb.Append("<p><a class=\"btn primary\" href=\"/dashboard/connect/new\">").Append(HubIcons.Svg("plus", 16)).Append("Add a connection</a></p>");
        else sb.Append("<p class=\"warn notice\" role=\"status\"><span>You can view this page. Only a Super Admin can change a connection.</span></p>");

        // Where laptops go right now, said once and unmistakably.
        var dest = rows.FirstOrDefault(r => (string)r["kind"] == "ITMS" && (bool)r["is_default"]);
        bool live = dest != null && (bool)dest["enabled"] && ((string)dest["base_url"]).Length > 0;
        sb.Append("<div class=\"dest ").Append(live ? "env-" + E(dest["environment"]) : "off").Append("\"><span class=\"k\">Laptops are sent to</span>");
        if (live) sb.Append("<b>").Append(E(dest["name"])).Append("</b>").Append(EnvBadge(dest["environment"])).Append("<span class=\"addr\">").Append(E(dest["base_url"])).Append("</span>")
                    .Append("<span class=\"muted\">").Append(path == IntegrationStore.Direct ? "by each USB that has permission" : "by the Hub relay").Append("</span>");
        else sb.Append("<b>Nowhere yet</b><span class=\"muted\">").Append(dest == null ? "No ITMS connection exists." : "The default ITMS connection \"" + E(dest["name"]) + "\" is switched off.").Append("</span>");
        sb.Append("</div>");

        if (rows.Count == 0) sb.Append("<p class=\"empty\">No connections yet.</p>");
        sb.Append("<div class=\"conns\">");
        foreach (var r in rows)
        {
            string code = (string)r["code"], at = "/dashboard/connect/" + U(code), name = (string)r["name"];
            var h = Connections.HealthOf(r);
            bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true;
            const string FromList = "<input type=\"hidden\" name=\"from\" value=\"list\">";
            sb.Append("<div class=\"conn").Append((string)r["environment"] == "production" ? " prod" : "").Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(name))).Append("</span><span><b>")
              .Append(E(name)).Append("</b><span>").Append(E(IntegrationStore.KindText((string)r["kind"]))).Append("</span></span></span>")
              .Append("<span>").Append(EnvBadge(r["environment"])).Append((bool)r["is_default"] && (string)r["kind"] == "ITMS" ? " <span class=\"tag\">laptops go here</span>" : "").Append("</span>")
              .Append("<span class=\"addr\">").Append(((string)r["base_url"]).Length == 0 ? "Address not entered" : E(r["base_url"])).Append("</span>")
              .Append("<span class=\"foot\">").Append(Pill(h)).Append("<span>").Append(on ? "Switched on" : "Switched off").Append("</span></span>")
              .Append("<span class=\"addr\">").Append(E(h.Detail)).Append("</span>")
              .Append("<span class=\"addr\">Last successful test: ").Append(r["last_ok_at"] == null ? "never" : E(r["last_ok_at"])).Append("</span>");
            sb.Append("<span class=\"acts\">");
            if (mayManage)
            {
                sb.Append(Act(at + "/test", csrf, "Test connection", "", null, "Testing…", FromList));
                if (on) sb.Append(Act(at + "/disable", csrf, "Disable", "", "Switch off \"" + name + "\"? Nothing will be sent to it until it is activated again.", "Working…", FromList));
                else if (tested) sb.Append(Act(at + "/activate", csrf, "Enable", "", ActivateConfirm(r), "Working…", FromList));
            }
            sb.Append("<a class=\"btn\" href=\"").Append(at).Append("\">").Append(mayManage ? "Edit connection" : "View").Append("</a></span></div>");
        }
        sb.Append("</div>");
        sb.Append("<details class=\"adv\"><summary>Advanced</summary><p class=\"muted\">Which USBs may send, the choice between sending from the laptop and the Hub relay, the default profile, archived profiles and the full change history are under ")
          .Append("<a href=\"/dashboard/api\">API &amp; Environments</a>. Keys that let other systems read from this Hub are under <a href=\"/dashboard/connections\">Connected systems</a>.</p></details>");
        return sb.ToString();
    }

    private static string WizardSteps(int current) =>
        "<ol class=\"wiz\" aria-label=\"Steps\">" + string.Concat(new[] { "Choose service", "Enter details", "Test connection", "Activate" }.Select((s, i) =>
            "<li class=\"" + (i + 1 < current ? "done" : i + 1 == current ? "now" : "") + "\"" + (i + 1 == current ? " aria-current=\"step\"" : "") + "><span>" + (i + 1) + "</span>" + E(s) + "</li>")) + "</ol>";

    /// <summary>Step 1: what are you connecting to.</summary>
    public static string ConnectionChoose()
    {
        var sb = new StringBuilder("<h2>Add a connection</h2>").Append(WizardSteps(1)).Append("<p class=\"lead\">What do you want to connect to?</p><div class=\"conns\">");
        foreach (var p in Connections.Presets)
            sb.Append("<a class=\"conn\" href=\"/dashboard/connect/new?service=").Append(U(p.Id)).Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(p.Title))).Append("</span><span><b>")
              .Append(E(p.Title)).Append("</b><span>").Append(EnvBadge(p.Environment)).Append("</span></span></span><span class=\"addr wrap\">").Append(E(p.About)).Append("</span></a>");
        return sb.Append("</div><p><a href=\"/dashboard/connect\">Cancel</a></p>").ToString();
    }

    /// <summary>Step 2: only what is needed. The technical fields have working defaults and stay folded away.</summary>
    public static string ConnectionNew(Connections.Preset p, string csrf, string error, string name, string url, string user, string auth)
    {
        bool custom = p.Id == "custom";
        var sb = new StringBuilder("<h2>Add a connection: ").Append(E(p.Title)).Append(" ").Append(EnvBadge(p.Environment)).Append("</h2>").Append(WizardSteps(2)).Append(Notice(error, false));
        if (p.Environment == "production") sb.Append("<p class=\"callout\">").Append(HubIcons.Svg("warn", 16)).Append("<span>This will be a <b>production</b> connection. It is created switched off, and stays off until you have tested it and chosen to activate it.</span></p>");
        string inner = "<input type=\"hidden\" name=\"service\" value=\"" + E(p.Id) + "\">" +
            Field("name", "Connection name", string.IsNullOrEmpty(name) ? p.DefaultName : name, "required minlength=\"2\" maxlength=\"60\"") +
            "<p class=\"hint\">Your own name for it. It is shown on cards and in lists.</p>" +
            Field("base_url", "Server URL", url, "type=\"url\" required maxlength=\"300\" placeholder=\"" + E(p.Example) + "\"") +
            "<p class=\"hint\">The web address of the other system, starting with https://. Example: " + E(p.Example) + ". Leave out anything after the server name.</p>" +
            (custom ? Choice("auth_type", "How it signs in", AuthChoices, string.IsNullOrEmpty(auth) ? "BEARER" : auth) +
                      Optional("auth_user", "User name", user, "maxlength=\"100\" autocomplete=\"off\"") + "<p class=\"hint\">Only for \"User name and password\".</p>" : "") +
            (custom ? Optional("secret", p.KeyLabel, "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"")
                    : Field("secret", p.KeyLabel, "", "type=\"password\" autocomplete=\"new-password\" required minlength=\"16\" maxlength=\"500\"")) +
            "<p class=\"hint\">The other system's administrator issues this. Paste it exactly. It is stored encrypted and can never be shown again, only replaced.</p>";
        sb.Append(Form("/dashboard/connect/new", csrf, inner, "Save and continue to the test", "block stack"));
        sb.Append("<p class=\"muted\">Nothing is sent to the other system yet, and the connection is created switched off.</p><p><a href=\"/dashboard/connect/new\">Back</a></p>");
        return sb.ToString();
    }

    /// <summary>Steps 3 and 4, and later the place to edit: the state, one obvious next action, then the details.</summary>
    public static string ConnectionDetail(Dictionary<string, object> r, string csrf, string message, bool good, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/connect/" + U(code), kind = (string)r["kind"], name = (string)r["name"];
        var h = Connections.HealthOf(r);
        bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true, none = (string)r["auth_type"] == "NONE";
        var sb = new StringBuilder("<h2>").Append(E(name)).Append(" ").Append(EnvBadge(r["environment"])).Append("</h2>");
        if (!on) sb.Append(WizardSteps(h.Code == "NOT_CONFIGURED" ? 2 : tested ? 4 : 3));
        sb.Append(Notice(message, good)).Append("<p><a href=\"/dashboard/connect\">All connections</a></p>");

        sb.Append("<div class=\"tablewrap\"><table>")
          .Append("<tr><th scope=\"row\">Status</th><td>").Append(Pill(h)).Append(" <span class=\"muted\">").Append(E(h.Detail)).Append("</span></td></tr>")
          .Append("<tr><th scope=\"row\">Switched on</th><td>").Append(on ? "<b>Yes</b>" : "No").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Service</th><td>").Append(E(IntegrationStore.KindText(kind))).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Server URL</th><td>").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Not entered</span>" : E(r["base_url"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Key</th><td>").Append(none ? "None needed" : CredentialText(r)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last test</th><td>").Append(r["last_test_at"] == null ? "Never" : E(r["last_test_at"]) + (r["last_test_ok"] is true ? ", succeeded" : ", failed")).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last successful test</th><td>").Append(r["last_ok_at"] == null ? "Never" : E(r["last_ok_at"])).Append("</td></tr>");
        if (r["last_test_ok"] is false)
        {
            var (title, next) = Connections.Explain(r["last_error"] as string, r);
            sb.Append("<tr><th scope=\"row\">What went wrong</th><td><b>").Append(E(title)).Append("</b> ").Append(E(next)).Append("</td></tr>");
        }
        sb.Append("</table></div>");
        if (!mayManage) return sb.Append("<p class=\"muted\">Only a Super Admin can change a connection.</p>").ToString();

        // One obvious next action.
        sb.Append("<div class=\"actions\">");
        if (h.Code == "NOT_CONFIGURED") sb.Append("<p class=\"muted\">Complete the details below, then test.</p>");
        else if (!tested) sb.Append(Act(at + "/test", csrf, "TEST CONNECTION", "primary", null, "Testing…"));
        else if (!on) sb.Append(Act(at + "/activate", csrf, "Save and activate", "primary", ActivateConfirm(r))).Append(Act(at + "/test", csrf, "Test again", "", null, "Testing…"));
        else sb.Append(Act(at + "/test", csrf, "Test connection", "primary", null, "Testing…"))
               .Append(Act(at + "/disable", csrf, "Disable", "", "Switch off \"" + name + "\"? Nothing will be sent to it until it is activated again."));
        sb.Append("</div><p class=\"muted\">").Append(kind == "ITMS"
            ? "The test asks ITMS whether it accepts the key by sending an empty request, which ITMS refuses. Nothing is created there."
            : "The test reads one page from the server. Nothing is written there.")
          .Append(" Testing never switches a connection on.</p>");

        sb.Append("<h3>Details</h3>").Append(Form(at, csrf,
            Field("name", "Connection name", name, "required minlength=\"2\" maxlength=\"60\"") +
            Field("base_url", "Server URL", (string)r["base_url"], "type=\"url\" required maxlength=\"300\" placeholder=\"https://\"") +
            ((string)r["auth_type"] == "BASIC" ? Field("auth_user", "User name", (string)r["auth_user"], "required maxlength=\"100\" autocomplete=\"off\"") : "") +
            (none ? "" : Optional("secret", (string)r["credential"] == "SET" ? "New key" : "Key", "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"") +
                "<p class=\"hint\">" + ((string)r["credential"] == "SET" ? "Leave empty to keep the saved key (ends in ••••" + E(r["secret_hint"]) + "). Type a new one only to replace it." : "Paste the key the other system issued.") + "</p>") +
            "<details class=\"adv\"><summary>Advanced settings</summary>" +
                ((string)r["auth_type"] == "API_KEY" ? Field("auth_header", "Header that carries the key", (string)r["auth_header"], "required maxlength=\"60\"") : "") +
                (kind == "ITMS" ? "" : Optional("test_path", "Page read by the test", (string)r["test_path"], "maxlength=\"200\" placeholder=\"/health\"")) +
                Field("timeout_seconds", "Seconds to wait for an answer", Convert.ToString(r["timeout_seconds"], CultureInfo.InvariantCulture), "type=\"number\" min=\"3\" max=\"120\" required") +
                "<p class=\"hint\">These have working defaults. Change them only if the other system's administrator tells you to.</p></details>",
            "Save changes", "block stack"));
        sb.Append("<p class=\"muted\">Changing the address or the key marks the connection as not tested. More options (default profile, archive, change history): <a href=\"/dashboard/api/").Append(U(code)).Append("\">all settings</a>.</p>");
        return sb.ToString();
    }
}
