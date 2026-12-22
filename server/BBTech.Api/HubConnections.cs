using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// API Connections (2.12.0): the one place where the ITMS websites are entered, and the only API setting of the Hub.
/// One list, one form (name, environment, address, API key), a test against the real website on every save, and a
/// separate switch. Which USB sends to which connection is chosen on the USB's page and at activation. Everything is
/// stored encrypted and guarded by <see cref="IntegrationStore"/>; only a Super Admin can change anything, which the
/// server enforces for every form here (<see cref="DashboardAuth.SuperAdminOnly"/> and each store method).
/// </summary>
public static class Connections
{
    /// <summary>The address as shown to people. It never holds a user name or key (both are refused when saved).</summary>
    public static string ShownAddress(Dictionary<string, object> r) => (string)r["base_url"];

    public sealed record Health(string Code, string Text, string Tone, string Detail);

    /// <summary>One plain state per connection. "Connected" is only ever said after a real, successful answer from the ITMS website.</summary>
    public static Health HealthOf(Dictionary<string, object> r)
    {
        string error = r["last_error"] as string ?? "";
        if (((string)r["base_url"]).Length == 0) return new("NOT_CONFIGURED", "Not configured", "warn", "The website address is missing.");
        if ((string)r["credential"] != "SET")
            return new("NOT_CONFIGURED", "Not configured", "warn", (string)r["credential"] == "UNREADABLE" ? "The saved API key can no longer be read. Enter it again." : "The API key is missing.");
        if (r["last_test_ok"] is not bool ok) return new("NOT_TESTED", "Not tested", "warn", "Press Test to check it.");
        if (!ok) return error is "UNAUTHORIZED" or "FORBIDDEN"
            ? new("AUTH_FAILED", "API key refused", "bad", Explain(error, r).Title)
            : new("UNAVAILABLE", "Not reachable", "bad", Explain(error, r).Title);
        return (bool)r["enabled"] ? new("CONNECTED", "Connected", "ok", "The last test succeeded and the connection is switched on.")
                                  : new("DISABLED", "Switched off", "", "The last test succeeded. Nothing is sent to it until you enable it.");
    }

    /// <summary>What a test result means and what to do next, in plain words. Never contains the key or an internal detail.</summary>
    public static (string Title, string Next) Explain(string category, Dictionary<string, object> r)
    {
        string seconds = Convert.ToString(r["timeout_seconds"], CultureInfo.InvariantCulture);
        return category switch
        {
            "" or null => ("Connected successfully.", "The ITMS website answered and accepted the API key."),
            "UNAUTHORIZED" => ("Incorrect API key.", "The ITMS website answered but did not accept the key. Copy it again from that website's settings and save it here. Each ITMS website has its own key."),
            "FORBIDDEN" => ("API key not allowed.", "The ITMS website knows this key but does not allow it to send laptops."),
            "UNREACHABLE" => ("Website not reachable.", "Nothing answered at this address. Check the address for a typing mistake, and that the ITMS website is running."),
            "SERVER_ERROR" => ("Website error.", "The ITMS website answered with an error of its own. The address and key may be right: try again in a few minutes."),
            "TIMEOUT" => ("No answer in time.", "The ITMS website did not answer within " + seconds + " seconds. Try again."),
            "INVALID_ADDRESS" => ("Invalid address.", "The address must start with https:// and contain only the website, for example https://itms.yourcompany.com."),
            "NOT_FOUND" => ("Not an ITMS website.", "A website answered, but it has no ITMS laptop intake at this address. Check the address."),
            "NOT_CONFIGURED" => ("Not finished.", "Enter the API key, then save again."),
            "BLOCKED_ADDRESS" => ("Address is on the Hub's own network.", "This address leads to the Inspection Hub's own server or network. If that is right, tick \"This ITMS is on the same server or network as the Inspection Hub\" and save again."),
            _ => ("Unexpected answer.", "The website gave an answer the Hub did not expect. Check the address: it may belong to a different system."),
        };
    }

    /// <summary>The sentence shown after saving: what was saved, what the test found, and the next step.</summary>
    public static (bool Good, string Text) SavedMessage(ApiReply saved, Dictionary<string, object> row)
    {
        var b = saved.Body;
        string name = row?["name"] as string ?? "The connection";
        if (b["tested"] is not true) return (true, name + ": saved.");
        if (b["test_ok"] is true)
            return (true, name + ": saved and tested. The ITMS website accepted the API key. " + (b["enabled"] is true ? "It stays switched on." : "It is switched off: press Enable when USBs should start using it."));
        var (title, next) = Explain(b["problem"] as string, row);
        return (false, name + ": saved, but the test failed. " + title + " " + next + " The connection is switched off until a test succeeds.");
    }
}

public static class ConnectionRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";
        static string At(string code) => "/dashboard/connect/" + Uri.EscapeDataString(code);
        static string From(IFormCollection f, string code) => f.ContainsKey("from") && f["from"] == "list" ? "/dashboard/connect" : At(code);
        static IResult Gone(ServerUser u) => DashboardPages.Page("API Connections", HubPages.Notice("This connection does not exist or was removed.", false) + "<p><a href=\"/dashboard/connect\">Back to API Connections</a></p>", u);
        static IResult OnlyBoss(ServerUser u) => DashboardPages.Page("API Connections", HubPages.Notice("Only a Super Admin can add or change an API connection.", false) + "<p><a href=\"/dashboard/connect\">Back to API Connections</a></p>", u);
        static IResult Told(string path, bool good, string text) => Results.Redirect(path + "?ok=" + (good ? "1" : "0") + "&msg=" + Uri.EscapeDataString(text));

        // 2.15.2: only a Super Admin sees these pages at all. Anyone else is told the page does not exist.
        static IResult Hidden(ServerUser u) => DashboardPages.Page("Page not found", "<h2>Page not found</h2><p>This page does not exist.</p><p><a class=\"btn\" href=\"/dashboard\">Back to the overview</a></p>", u, 404);

        web.MapGet("/connect", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) => !IntegrationStore.MayManage(u) ? Hidden(u) :
            DashboardPages.Page("ITMS API Connections", HubPages.ConnectionList(await ItmsConnections.ListAsync(c), DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)), u)));

        web.MapGet("/connect/new", (HttpContext ctx, Database db) => signed(ctx, db, (u, c, p, tz) =>
            Task.FromResult(!IntegrationStore.MayManage(u) ? Hidden(u) : DashboardPages.Page("Add an API connection",
                HubPages.ConnectionForm(null, DashboardAuth.Csrf(ctx), Msg(ctx), ctx.Request.Query["name"].ToString(), ctx.Request.Query["env"].ToString(), ctx.Request.Query["url"].ToString(), ctx.Request.Query["same"] == "1"), u))));

        // One form, one step: the connection is saved and tested against the real ITMS website. The key is never put in an address.
        web.MapPost("/connect/new", (HttpContext ctx, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await ItmsConnections.SaveAsync(c, http.Client, null, f["name"], f["environment"], f["base_url"], f["secret"], f["same_network"] == "on", u);
            if (r.Status != 200)
                return back("/dashboard/connect/new?name=" + Uri.EscapeDataString(f["name"].ToString()) + "&env=" + Uri.EscapeDataString(f["environment"].ToString())
                    + "&url=" + Uri.EscapeDataString(f["base_url"].ToString()) + (f["same_network"] == "on" ? "&same=1" : ""), r, "");
            string code = (string)r.Body["code"];
            var (good, text) = Connections.SavedMessage(r, await ItmsConnections.FindAsync(c, code));
            return Told(At(code), good, text);
        }));

        web.MapGet("/connect/{code}", (HttpContext ctx, string code, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (!IntegrationStore.MayManage(u)) return Hidden(u);
            var r = await ItmsConnections.FindAsync(c, code);
            if (r == null) return Gone(u);
            var sent = await ItmsConnections.SubmissionsAsync(c, code, "", "", 10, 0);
            return DashboardPages.Page((string)r["name"], HubPages.ConnectionDetail(r, await ItmsConnections.UsbsAsync(c, code), sent.Rows, sent.Counts, await ItmsConnections.HistoryAsync(c, code),
                DashboardAuth.Csrf(ctx), Msg(ctx), Good(ctx), IntegrationStore.MayManage(u)) +
                // 2.15.0: the scheduled refresh of laptop history from this ITMS website (off unless a Super Admin switches it on).
                HubPages.HistoryRefreshSetting((await Sql.RowsAsync(c, null, "SELECT code, trace_refresh_enabled, trace_refresh_minutes, trace_refresh_last_at, trace_refresh_not_before FROM integrations WHERE code = @c", ("c", code))).First(),
                    DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u)), u);
        }));

        web.MapPost("/connect/{code}", (HttpContext ctx, string code, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await ItmsConnections.SaveAsync(c, http.Client, code, f["name"], f["environment"], f["base_url"], f["secret"], f["same_network"] == "on", u);
            if (r.Status != 200) return back(r.Status == 404 ? "/dashboard/connect" : At(code), r, "");
            var (good, text) = Connections.SavedMessage(r, await ItmsConnections.FindAsync(c, code));
            return Told(At(code), good, text);
        }));

        // A real request to the ITMS website. It records the result and changes nothing else: it never switches a connection on.
        web.MapPost("/connect/{code}/test", (HttpContext ctx, string code, Database db, IntegrationHttp http) => posted(ctx, db, async (u, c, f) =>
        {
            var row = await ItmsConnections.FindAsync(c, code);
            if (row == null) return back("/dashboard/connect", ApiReply.Error(404, "NOT_FOUND", "No such connection."), "");
            var r = await IntegrationStore.TestAsync(c, code, http.Client, u);
            if (r.Status == 403) return back("/dashboard/connect", r, "");
            var (title, next) = Connections.Explain(r.Status == 200 ? "" : r.Body.GetValueOrDefault("error") as string, row);
            return Told(From(f, code), r.Status == 200, row["name"] + ": " + title + " " + next + (r.Status == 200 && !(bool)row["enabled"] ? " It is switched off: press Enable when USBs should start using it." : ""));
        }));
        web.MapPost("/connect/{code}/enable", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(From(f, code), await ItmsConnections.FindAsync(c, code) == null ? ApiReply.Error(404, "NOT_FOUND", "No such connection.") : await IntegrationStore.SetEnabledAsync(c, code, true, u),
                "Enabled. USBs assigned to this connection can send to it from their next sync.")));
        web.MapPost("/connect/{code}/disable", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
            back(From(f, code), await ItmsConnections.FindAsync(c, code) == null ? ApiReply.Error(404, "NOT_FOUND", "No such connection.") : await IntegrationStore.SetEnabledAsync(c, code, false, u),
                "Switched off. No USB can send to this connection. Laptops waiting on USBs stay there and are never sent anywhere else.")));
        web.MapPost("/connect/{code}/remove", (HttpContext ctx, string code, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await ItmsConnections.FindAsync(c, code) == null ? ApiReply.Error(404, "NOT_FOUND", "No such connection.") : await IntegrationStore.ArchiveAsync(c, code, u);
            return back(r.Status == 200 ? "/dashboard/connect" : From(f, code), r, "Deleted. Its API key was erased; the record of what was sent to it is kept.");
        }));
    }
}

public static partial class HubPages
{
    private static string Pill(Connections.Health h) => StatePill((h.Text, h.Tone));

    private static string StatePill((string Text, string Tone) s) =>
        "<span class=\"pill " + s.Tone + "\">" + (s.Tone.Length == 0 ? "" : HubIcons.Svg(s.Tone == "ok" ? "ok" : s.Tone == "bad" ? "bad" : "warn", 13)) + E(s.Text) + "</span>";

    private static string Act(string action, string csrf, string label, string cls = "", string confirm = null, string busy = "Working…", string extra = "") =>
        "<form method=\"post\" action=\"" + E(action) + "\" class=\"inline\"" + (confirm == null ? "" : " data-confirm=\"" + HubText.Raw(confirm) + "\"") + "><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" + extra +
        "<button type=\"submit\"" + (cls.Length == 0 ? "" : " class=\"" + cls + "\"") + " data-busy=\"" + E(busy) + "\">" + E(label) + "</button></form>";

    private static string DeleteConfirm(string name) => "Delete \"" + name + "\"? Its API key is erased and it leaves this list. This cannot be undone. The record of laptops already sent to it is kept.";

    private static string EnableConfirm(Dictionary<string, object> r) => (string)r["environment"] == "production"
        ? "Enable \"" + r["name"] + "\"? This is a PRODUCTION connection: USBs assigned to it will send real laptops to " + r["base_url"] + "."
        : "Enable \"" + r["name"] + "\" (" + r["environment"] + ")?";

    /// <summary>How the Hub and the USBs prove who they are to this ITMS website. Never the key itself.</summary>
    private static string AuthText(Dictionary<string, object> r) => (r.GetValueOrDefault("auth_type") as string ?? "API_KEY") switch
    {
        "BEARER" => "Bearer token in the Authorization header",
        "BASIC" => "User name and password (Basic)",
        "NONE" => "None",
        _ => "API key in the " + (string.IsNullOrEmpty(r.GetValueOrDefault("auth_header") as string) ? "x-itms-api-key" : (string)r["auth_header"]) + " header",
    };

    /// <summary>The last problem recorded for a connection, with its time, in words. Empty when none was ever recorded.</summary>
    private static string LastErrorText(Dictionary<string, object> r) =>
        r.GetValueOrDefault("last_error_at") == null || string.IsNullOrEmpty(r.GetValueOrDefault("last_error") as string) ? ""
            : E(Connections.Explain((string)r["last_error"], r).Title is "Unexpected answer." ? HubText.Plain((string)r["last_error"]) : Connections.Explain((string)r["last_error"], r).Title) + " <span class=\"muted\">" + When(r["last_error_at"]) + "</span>";

    private static string When(object t) => t == null || t.ToString().Length == 0 ? "never" : E(t);   // stored times arrive as UTC text; the page shows them in the Hub's time zone

    private static string UsbCount(object n) => Convert.ToInt64(n, CultureInfo.InvariantCulture) is var c && c == 1 ? "1 USB" : c + " USBs";

    /// <summary>System Settings, API Connections: every ITMS website this Hub knows, one card each.</summary>
    public static string ConnectionList(List<Dictionary<string, object>> rows, string csrf, string message, bool good, bool mayManage)
    {
        var sb = new StringBuilder("<h2>ITMS API Connections</h2><p class=\"lead\">The ITMS websites that laptops are sent to, side by side. Each has its own address and its own API key. Each USB sends to exactly one of them, chosen when the USB is activated; nothing is ever moved from one to another.</p>").Append(Notice(message, good));
        if (mayManage) sb.Append("<p><a class=\"btn primary\" href=\"/dashboard/connect/new\">").Append(HubIcons.Svg("plus", 16)).Append("Add connection</a></p>");
        else sb.Append("<div class=\"callout\" role=\"status\">").Append(HubIcons.Svg("warn")).Append("<span>You can view this page. Only a Super Admin can change an API connection.</span></div>");
        if (rows.Count == 0)
            return sb.Append("<div class=\"empty\">No ITMS website is connected yet.").Append(mayManage ? " Add one for each ITMS website: for example House Test, Own Server Production and Vercel Production." : "").Append("</div>").ToString();
        sb.Append("<div class=\"conns\">").Append(string.Concat(rows.Select(r => Card(r, csrf, mayManage)))).Append("</div>");
        sb.Append("<p class=\"muted\">Laptops go straight from the Laptop Tool to the ITMS website of their USB. The Inspection Hub keeps the address and API key, hands them only to the USBs assigned to that connection, and records how each sending ended. ")
          .Append("A laptop is never sent to another ITMS website when its own is not reachable: it waits on the USB. <a href=\"/dashboard/itms\">ITMS submissions</a></p>");
        return sb.ToString();
    }

    private static string Card(Dictionary<string, object> r, string csrf, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/connect/" + U(code), name = (string)r["name"];
        var h = Connections.HealthOf(r);
        bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true;
        const string FromList = "<input type=\"hidden\" name=\"from\" value=\"list\">";
        var sb = new StringBuilder("<div class=\"conn").Append((string)r["environment"] == "production" ? " prod" : "").Append("\"><span class=\"top\"><span class=\"mono-badge\" aria-hidden=\"true\">").Append(E(DashboardPages.Initials(name))).Append("</span><span><b title=\"").Append(E(name)).Append("\">")
          .Append(E(name)).Append("</b><span>").Append(UsbCount(r["usbs"])).Append(" assigned</span></span></span>")
          .Append("<span>").Append(EnvBadge(r["environment"])).Append("</span>")
          .Append("<span class=\"addr\">").Append(((string)r["base_url"]).Length == 0 ? "Address not entered" : E(r["base_url"])).Append("</span>")
          .Append("<span class=\"foot\">").Append(Pill(h)).Append("<span>").Append(on ? "Enabled" : "Disabled").Append("</span></span>")
          .Append("<span class=\"addr wrap\">").Append(E(h.Detail)).Append("</span>")
          .Append("<span class=\"addr wrap\">Last successful synchronization: ").Append(When(r["last_ok_at"])).Append("</span>")
          .Append(LastErrorText(r) is { Length: > 0 } le ? "<span class=\"addr wrap\">Last error: " + le + "</span>" : "")
          .Append("<span class=\"acts\">");
        if (mayManage)
        {
            if (h.Code != "NOT_CONFIGURED") sb.Append(Act(at + "/test", csrf, "Test", "", null, "Testing…", FromList));
            if (on) sb.Append(Act(at + "/disable", csrf, "Disable", "", "Switch off \"" + name + "\"? " + UsbCount(r["usbs"]) + " will not be able to send to ITMS until it is enabled again.", "Working…", FromList));
            else if (tested) sb.Append(Act(at + "/enable", csrf, "Enable", "primary", EnableConfirm(r), "Working…", FromList));
        }
        sb.Append("<a class=\"btn\" href=\"").Append(at).Append("\">").Append(mayManage ? "Edit" : "View").Append("</a>");
        if (mayManage) sb.Append(Act(at + "/remove", csrf, "Delete", "danger", DeleteConfirm(name), "Deleting…", FromList));
        sb.Append("</span></div>");
        return sb.ToString();
    }

    /// <summary>The one form of a connection: name, environment, address and API key. The same for adding and for editing.</summary>
    public static string ConnectionForm(Dictionary<string, object> r, string csrf, string error, string name = "", string env = "", string url = "", bool same = false)
    {
        bool adding = r == null, hasKey = !adding && (string)r["credential"] == "SET";
        if (!adding) { name = (string)r["name"]; env = (string)r["environment"]; url = (string)r["base_url"]; same = (bool)r["allow_internal"]; }
        string chosen = ItmsConnections.Environments.Any(e => e.Code == env) ? env : "";
        string inner =
            Field("name", "Name", name, "required minlength=\"2\" maxlength=\"60\" placeholder=\"e.g. House Test, Own Server Production, Vercel Production\"") +
            "<label><span class=\"lt\">Environment <span class=\"req\" aria-hidden=\"true\">*</span></span> <select name=\"environment\" required>" + (chosen.Length == 0 ? "<option value=\"\">Choose…</option>" : "") +
                string.Concat(ItmsConnections.Environments.Select(e => "<option value=\"" + e.Code + "\"" + (e.Code == chosen ? " selected" : "") + ">" + E(e.Text) + "</option>")) + "</select></label>" +
            "<p class=\"hint\">Test and Staging are for trying things; Production is a live ITMS with real stock. The environment is shown beside the connection everywhere, in the Hub and in the Laptop Tool.</p>" +
            Field("base_url", "ITMS website address", url, "type=\"url\" required maxlength=\"300\" placeholder=\"https://itms.yourcompany.com\"") +
            "<p class=\"hint\">Only the website, starting with https://, with nothing after it.</p>" +
            (hasKey ? Optional("secret", "New API key", "", "type=\"password\" autocomplete=\"new-password\" minlength=\"16\" maxlength=\"500\"") +
                        "<p class=\"hint\">A key is saved (ends in ••••" + E(r["secret_hint"]) + "). Leave this empty to keep it. Type a new one only to replace it.</p>"
                    : Field("secret", "API key", "", "type=\"password\" autocomplete=\"new-password\" required minlength=\"16\" maxlength=\"500\"") +
                        "<p class=\"hint\">The Laptop Tool API key of this ITMS website. Every ITMS website has its own key. It is stored encrypted and never shown again.</p>") +
            "<label class=\"check\"><input type=\"checkbox\" name=\"same_network\"" + (same ? " checked" : "") + "> This ITMS is on the same server or network as the Inspection Hub</label>" +
            "<p class=\"hint\">Tick this only when the test says the address is on the Hub's own network. Laptops always reach ITMS through its public address.</p>" + RequiredNote;
        var sb = new StringBuilder();
        if (adding) sb.Append("<h2>Add an API connection</h2>").Append(Notice(error, false)).Append("<p class=\"lead\">One connection for each ITMS website. Saving tests it straight away; nothing is created in ITMS.</p>");
        sb.Append(Form(adding ? "/dashboard/connect/new" : "/dashboard/connect/" + U((string)r["code"]), csrf, inner, adding ? "Save and test" : "Save and test", "block stack"));
        if (adding) sb.Append("<p><a href=\"/dashboard/connect\">Cancel</a></p>");
        return sb.ToString();
    }

    /// <summary>One connection: its state, the three actions, the form, the USBs that use it, and what was sent to it.</summary>
    public static string ConnectionDetail(Dictionary<string, object> r, List<Dictionary<string, object>> usbs, List<Dictionary<string, object>> sent, Dictionary<string, long> counts,
        List<Dictionary<string, object>> history, string csrf, string message, bool good, bool mayManage)
    {
        string code = (string)r["code"], at = "/dashboard/connect/" + U(code), name = (string)r["name"];
        var h = Connections.HealthOf(r);
        bool on = (bool)r["enabled"], tested = r["last_test_ok"] is true;
        var sb = new StringBuilder("<h2>").Append(E(name)).Append(" ").Append(EnvBadge(r["environment"])).Append("</h2>").Append(Notice(message, good))
            .Append("<p><a href=\"/dashboard/connect\">All ITMS API connections</a></p>");
        if (mayManage)
        {
            sb.Append("<div class=\"actions\">");
            if (h.Code != "NOT_CONFIGURED") sb.Append(Act(at + "/test", csrf, "Test connection", on || !tested ? "primary" : "", null, "Testing…"));
            if (on) sb.Append(Act(at + "/disable", csrf, "Disable", "", "Switch off \"" + name + "\"? " + UsbCount(usbs.Count) + " will not be able to send to ITMS until it is enabled again."));
            else if (tested) sb.Append(Act(at + "/enable", csrf, "Enable", "primary", EnableConfirm(r)));
            sb.Append(Act(at + "/remove", csrf, "Delete", "danger", DeleteConfirm(name), "Deleting…"));
            sb.Append("</div>");
        }
        sb.Append("<div class=\"tablewrap\"><table>")
          .Append("<tr><th scope=\"row\">Status</th><td>").Append(Pill(h)).Append(" <span class=\"muted\">").Append(E(h.Detail)).Append("</span></td></tr>")
          .Append("<tr><th scope=\"row\">Enabled</th><td>").Append(on ? "<b>Yes</b>" : "No").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Environment</th><td>").Append(EnvBadge(r["environment"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Website</th><td>").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Not entered</span>" : E(r["base_url"])).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">API base URL</th><td>").Append(((string)r["base_url"]).Length == 0 ? "<span class=\"warn\">Not entered</span>" : "<span class=\"mono\">" + E(((string)r["base_url"]).TrimEnd('/')) + "/api</span>").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Authentication method</th><td>").Append(E(AuthText(r))).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">API key</th><td>").Append(CredentialText(r)).Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last successful synchronization</th><td>").Append(When(r["last_ok_at"])).Append(" <span class=\"muted\">the last time this ITMS website accepted this connection's key: a test, a laptop received, or an answer to the Hub</span></td></tr>")
          .Append("<tr><th scope=\"row\">Last error</th><td>").Append(LastErrorText(r) is { Length: > 0 } lastError ? lastError : "<span class=\"muted\">None recorded</span>").Append("</td></tr>")
          .Append("<tr><th scope=\"row\">Last test</th><td>").Append(When(r["last_test_at"])).Append(r["last_test_ok"] is true ? ", succeeded" : r["last_test_ok"] is false ? ", failed" : "").Append("</td></tr>");
        if (r["last_test_ok"] is false)
        {
            var (title, next) = Connections.Explain(r["last_error"] as string, r);
            sb.Append("<tr><th scope=\"row\">Problem</th><td><b>").Append(E(title)).Append("</b> ").Append(E(next)).Append("</td></tr>");
        }
        sb.Append("<tr><th scope=\"row\">Laptops sent</th><td>").Append(counts["received"]).Append(" received by ITMS, ").Append(counts["waiting"]).Append(" waiting, ").Append(counts["rejected"]).Append(" rejected")
          .Append(counts.Values.Sum() > 0 ? " · <a href=\"/dashboard/itms?connection=" + U(code) + "\">Show all</a>" : "").Append("</td></tr>")
          .Append("</table></div>");

        if (mayManage) sb.Append("<h3>Settings</h3>").Append(ConnectionForm(r, csrf, null))
            .Append("<p class=\"muted\">Saving a new address or API key tests it at once. If the test fails the connection is switched off, so no USB receives a key for an address that does not work.</p>");
        else sb.Append("<p class=\"muted\">Only a Super Admin can change an API connection.</p>");

        sb.Append("<h3>USBs that send here</h3>");
        if (usbs.Count == 0) sb.Append("<p class=\"empty\">No USB is assigned to this connection. Choose it when you activate a USB, or on a USB's page.</p>");
        else sb.Append(Table(usbs, (k, u) => k == "registration_id" ? "<a href=\"/dashboard/usbs/" + U((string)u[k]) + "\">" + E(u[k]) + "</a>" : k == "status" ? Status(u[k]) : null,
            ("registration_id", "USB"), ("label", "Name"), ("status", "Status"), ("last_seen_at", "Last connected")));
        if (usbs.Any(u => (string)u["status"] != "RETIRED") && mayManage) sb.Append("<p class=\"muted\">A connection cannot be deleted while a USB that is in use sends to it. Give those USBs another ITMS website (or no permission) on their own page first. Retired USBs do not prevent it.</p>");

        if (sent.Count > 0) sb.Append("<h3>Latest laptops sent here</h3>").Append(SubmissionTable(sent, true, false));
        if (history.Count > 0)
            sb.Append("<details class=\"adv\"><summary>Change history</summary>").Append(Table(history, (k, row) => k == "occurred_at" ? When(row[k]) : k == "action" ? E(HubText.Plain(((string)row[k]).Replace("API_", ""))) : null,
                ("occurred_at", "When"), ("actor_name", "Who"), ("action", "What"), ("old_value", "Before"), ("new_value", "After"))).Append("</details>");
        return sb.ToString();
    }
}
