using System.Globalization;
using System.Text;
using System.Text.Json;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.15.0: how many laptops are in each stage of the inspection workflow, and which ones. ITMS is the source of
/// truth: the Hub asks each enabled ITMS website (<see cref="ItmsLifecycleApi"/>, the connection's own key), keeps
/// the last answer with the time it was given, and shows exactly that. Nothing is counted in the Hub and nothing is
/// assumed when ITMS cannot be asked: the last successful answer is shown with its time, and the reason the latest
/// try failed. The list of laptops in a stage is fetched live when its page is opened and is not stored.
/// </summary>
public static class ItmsLifecycle
{
    public const string Path = ItmsLifecycleApi.Path;

    /// <summary>The seven stages, in the order work moves. Keys and order are fixed by the contract with ITMS.</summary>
    public static readonly (string Key, string Label)[] Stages =
    {
        ("hardware", "Hardware Inspection"), ("software", "Software Testing"), ("initial_qc", "Initial QC"), ("inventory", "Inventory"),
        ("ecommerce", "E-commerce"), ("final_testing", "Final Testing"), ("final_qc", "Final QC"),
    };

    public static readonly (string Key, string Label)[] Sorts =
    {
        ("updated_desc", "Last updated, newest first"), ("updated_asc", "Last updated, oldest first"), ("entered_desc", "Entered the stage, newest first"),
        ("entered_asc", "Entered the stage, oldest first"), ("stock_asc", "Stock ID, A to Z"), ("stock_desc", "Stock ID, Z to A"),
    };

    public const int PageSize = 50;

    public static string LabelOf(string key) => Stages.FirstOrDefault(s => s.Key == key).Label;

    /// <summary>One stage as ITMS reported it. Null counts mean ITMS reported nothing of that kind for the stage.</summary>
    public sealed record StageCount(string Key, string Label, string Definition, long? Count, long? Pending, string PendingLabel, long? Blocked, string BlockedLabel);

    /// <summary>What the Hub holds for one ITMS website: the last successful answer and the state of the latest try.</summary>
    public sealed record SiteCounts(string Code, string Name, string Environment, bool Enabled, DateTime? LastAttempt, string LastError, DateTime? LastOk, DateTime? GeneratedAt, List<StageCount> Stages);

    /// <summary>Why ITMS could not be asked, in words. Never an address or a key.</summary>
    public static string ErrorText(string error) => error switch
    {
        "NOT_SUPPORTED" => "This ITMS does not report lifecycle counts yet (it needs the lifecycle update).",
        "INVALID_REQUEST" => "ITMS did not accept the filter. Change the search or the status and try again.",
        _ => ItmsApi.ErrorText(error),
    };

    /// <summary>
    /// Asks every enabled ITMS website for its counts and stores the answer. A website that fails keeps its last
    /// successful answer; only the time and reason of the failed try are noted. Returns (asked, succeeded).
    /// </summary>
    public static async Task<(int Asked, int Ok)> RunAsync(NpgsqlConnection conn, HttpClient http, ILogger log, string requestedBy, CancellationToken ct)
    {
        int asked = 0, ok = 0;
        foreach (var site in await ItmsApi.EnabledSitesAsync(conn))
        {
            if (ct.IsCancellationRequested) break;
            string code = (string)site["code"];
            asked++;
            var answer = await ItmsLifecycleApi.CountsAsync(http, site, ct);
            DateTime? generated = null;
            var stages = answer.Ok ? ParseCounts(answer.Json, out generated) : null;
            if (stages == null)
            {
                string error = answer.Ok ? "UNEXPECTED" : answer.Error;
                await Sql.ExecAsync(conn, null,
                    @"INSERT INTO itms_lifecycle (integration_code, last_attempt_at, last_error, requested_by) VALUES (@c, now(), @e, @b)
                      ON CONFLICT (integration_code) DO UPDATE SET last_attempt_at = now(), last_error = EXCLUDED.last_error, requested_by = EXCLUDED.requested_by",
                    ("c", code), ("e", error), ("b", requestedBy ?? ""));
                log.LogWarning("ITMS lifecycle counts for {Connection} did not succeed: {Category}", code, error);
                continue;
            }
            await Sql.ExecAsync(conn, null,
                @"INSERT INTO itms_lifecycle (integration_code, last_attempt_at, last_error, last_ok_at, generated_at, stages, requested_by) VALUES (@c, now(), '', now(), @g, @s::jsonb, @b)
                  ON CONFLICT (integration_code) DO UPDATE SET last_attempt_at = now(), last_error = '', last_ok_at = now(), generated_at = EXCLUDED.generated_at, stages = EXCLUDED.stages, requested_by = EXCLUDED.requested_by",
                ("c", code), ("g", (object)generated ?? DBNull.Value), ("s", ToJson(stages)), ("b", requestedBy ?? ""));
            // The connection answered with its own key: that is also its latest successful contact.
            await Sql.ExecAsync(conn, null, "UPDATE integrations SET last_ok_at = now() WHERE code = @c", ("c", code));
            ok++;
        }
        return (asked, ok);
    }

    private static string Text(JsonElement o, string name, int max = 200)
    {
        if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return "";
        string s = v.GetString() ?? "";
        return s.Length > max ? s.Substring(0, max) : s;
    }

    private static long? Number(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n >= 0 ? n : null;

    private static DateTime? Time(JsonElement o, string name) =>
        DateTime.TryParse(Text(o, name, 40), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static StageCount ReadStage(JsonElement s, string key) =>
        new(key, LabelOf(key), Text(s, "itms_definition", 300), Number(s, "count"), Number(s, "pending"), Text(s, "pending_label", 80), Number(s, "blocked"), Text(s, "blocked_label", 80));

    private static StageCount NotReported(string key) => new(key, LabelOf(key), "", null, null, "", null, "");

    /// <summary>
    /// Reads a counts answer. Null when it is not the expected shape (another system, an HTML page, success false).
    /// The seven stages come back in the fixed order with the Hub's own labels; a stage ITMS left out has a null count
    /// ("not reported"), and anything ITMS sent beyond the seven is ignored.
    /// </summary>
    internal static List<StageCount> ParseCounts(string json, out DateTime? generatedAt)
    {
        generatedAt = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True) return null;
            if (!root.TryGetProperty("stages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            generatedAt = Time(root, "generated_at");
            var found = new Dictionary<string, StageCount>(StringComparer.Ordinal);
            foreach (var s in list.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object) continue;
                string key = Text(s, "key", 40);
                if (LabelOf(key) != null && !found.ContainsKey(key)) found[key] = ReadStage(s, key);
            }
            if (found.Count == 0) return null;
            return Stages.Select(st => found.TryGetValue(st.Key, out var c) ? c : NotReported(st.Key)).ToList();
        }
        catch (JsonException) { return null; }
    }

    private static string ToJson(List<StageCount> stages) => CanonicalJson.Write(stages.Select(s => (object)new Dictionary<string, object>
    {
        ["key"] = s.Key, ["itms_definition"] = s.Definition, ["count"] = (object)s.Count, ["pending"] = (object)s.Pending, ["pending_label"] = s.PendingLabel,
        ["blocked"] = (object)s.Blocked, ["blocked_label"] = s.BlockedLabel,
    }).ToList());

    private static List<StageCount> FromJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var found = new Dictionary<string, StageCount>(StringComparer.Ordinal);
            foreach (var s in doc.RootElement.EnumerateArray())
                if (s.ValueKind == JsonValueKind.Object && LabelOf(Text(s, "key", 40)) != null) found[Text(s, "key", 40)] = ReadStage(s, Text(s, "key", 40));
            return Stages.Select(st => found.TryGetValue(st.Key, out var c) ? c : NotReported(st.Key)).ToList();
        }
        catch (JsonException) { return null; }
    }

    private static DateTime? Utc(object v) => DateTime.TryParse(v as string, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>Every ITMS connection that is switched on, or that has stored counts, with what the Hub holds for it.</summary>
    public static async Task<List<SiteCounts>> LoadAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, null,
            @"SELECT i.code, i.name, i.environment, i.enabled, l.last_attempt_at, coalesce(l.last_error, '') AS last_error, l.last_ok_at, l.generated_at, l.stages::text AS stages
              FROM integrations i LEFT JOIN itms_lifecycle l ON l.integration_code = i.code
              WHERE i.kind = 'ITMS' AND i.archived_at IS NULL AND i.saved_at IS NOT NULL AND (i.enabled OR l.last_ok_at IS NOT NULL)
              ORDER BY (i.environment = 'production') DESC, i.name");
        return rows.Select(r => new SiteCounts((string)r["code"], (string)r["name"], (string)r["environment"], (bool)r["enabled"], Utc(r["last_attempt_at"]), (string)r["last_error"],
            Utc(r["last_ok_at"]), Utc(r["generated_at"]), FromJson(r["stages"] as string))).ToList();
    }

    public sealed record Laptop(string DeviceId, string StockId, string Serial, string Name, string ItmsStage, string Status, string StatusLabel, string Channel, DateTime? EnteredAt, DateTime? UpdatedAt);

    public sealed record StageList(StageCount Stage, List<(string Key, string Label)> Statuses, long Total, int Page, int PageSize, List<Laptop> Laptops, DateTime? GeneratedAt);

    /// <summary>
    /// The laptops now in one stage at one ITMS website, asked live. Search, status, sorting and paging are passed to
    /// ITMS as they are; ITMS does the filtering. Null with a category when ITMS could not be asked.
    /// </summary>
    public static async Task<(StageList List, string Error)> LaptopsAsync(NpgsqlConnection conn, HttpClient http, string connection, string stage, string search, string status, string sort, int page, CancellationToken ct)
    {
        var site = await ItmsApi.SiteAsync(conn, connection);
        if (site == null) return (null, "NO_CONNECTION");
        if (!(bool)site["enabled"]) return (null, "DISABLED");
        var answer = await ItmsLifecycleApi.LaptopsAsync(http, site, stage, search, status, Sorts.Any(s => s.Key == sort) ? sort : "updated_desc", page, PageSize, ct);
        if (!answer.Ok) return (null, answer.Error);
        var list = ParseLaptops(answer.Json, stage);
        return list == null ? (null, "UNEXPECTED") : (list, "");
    }

    internal static StageList ParseLaptops(string json, string stage)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True) return null;
            if (!root.TryGetProperty("laptops", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var st = root.TryGetProperty("stage", out var so) && so.ValueKind == JsonValueKind.Object && Text(so, "key", 40) == stage ? ReadStage(so, stage) : NotReported(stage);
            var statuses = new List<(string, string)>();
            if (root.TryGetProperty("statuses", out var sl) && sl.ValueKind == JsonValueKind.Array)
                foreach (var s in sl.EnumerateArray())
                    if (s.ValueKind == JsonValueKind.Object && Text(s, "key", 60).Length > 0) statuses.Add((Text(s, "key", 60), Text(s, "label", 80) is { Length: > 0 } l ? l : Text(s, "key", 60)));
            var laptops = new List<Laptop>();
            foreach (var l in list.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.Object) continue;
                string channel = Text(l, "channel", 10).ToUpperInvariant();
                laptops.Add(new Laptop(Text(l, "device_id", 60), Text(l, "stock_id", 60), Text(l, "hw_serial", 80), Text(l, "device_name", 160), Text(l, "itms_stage", 80), Text(l, "status", 60),
                    Text(l, "status_label", 80), channel is "FC" or "SHP" ? channel : "", Time(l, "entered_stage_at"), Time(l, "updated_at")));
                if (laptops.Count >= 200) break;
            }
            return new StageList(st, statuses, Number(root, "total") ?? laptops.Count, (int)Math.Clamp(Number(root, "page") ?? 1, 1, 1000000), (int)Math.Clamp(Number(root, "page_size") ?? PageSize, 1, 200), laptops, Time(root, "generated_at"));
        }
        catch (JsonException) { return null; }
    }
}

public static class LifecycleRoutes
{
    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted)
    {
        static string Msg(HttpContext c) => c.Request.Query["msg"].ToString(); static bool Good(HttpContext c) => c.Request.Query["ok"] != "0";

        web.MapGet("/lifecycle", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
            DashboardPages.Page("Laptop Lifecycle", HubPages.Notice(Msg(ctx), Good(ctx)) + DashboardPages.LifecycleBoard(await ItmsLifecycle.LoadAsync(c), DashboardAuth.Csrf(ctx), IntegrationStore.MayManage(u), true), u)));

        // Super Admin: ask every enabled ITMS website now, instead of waiting for the next round of the worker.
        web.MapPost("/lifecycle/refresh", (HttpContext ctx, Database db, IntegrationHttp http, ILogger<Program> log) => posted(ctx, db, async (u, c, f) =>
        {
            if (!IntegrationStore.MayManage(u)) return DashboardPages.Error(403, "Super Admin only", "Only a Super Admin can ask ITMS for the counts now.");
            var (asked, ok) = await ItmsLifecycle.RunAsync(c, http.Client, log, u.UserId, ctx.RequestAborted);
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "ITMS_LIFECYCLE_REFRESHED", "", "", ok + " of " + asked + " answered", "", null);
            string back = f["back"] == "dashboard" ? "/dashboard" : "/dashboard/lifecycle";
            string text = asked == 0 ? "No ITMS connection is switched on, so nothing was asked." : ok == asked ? "ITMS answered. The counts are up to date." :
                ok == 0 ? "ITMS could not be asked. The reason is shown below, with the last successful counts when there are any." : ok + " of " + asked + " ITMS websites answered. For each of the others the reason is shown below, with its last successful counts when it has any.";
            return Results.Redirect(back + "?ok=" + (asked > 0 && ok == asked ? "1" : "0") + "&msg=" + Uri.EscapeDataString(text));
        }));

        web.MapGet("/lifecycle/{stage}", (HttpContext ctx, string stage, Database db, IntegrationHttp http) => signed(ctx, db, async (u, c, p, tz) =>
        {
            if (ItmsLifecycle.LabelOf(stage) == null) return Results.NotFound();
            var sites = await ItmsLifecycle.LoadAsync(c);
            string connection = V2.Q(ctx, "connection") ?? "", q = (V2.Q(ctx, "q") ?? "").Trim(), status = V2.Q(ctx, "status") ?? "", sort = V2.Q(ctx, "sort") ?? "";
            if (connection.Length == 0 && sites.Count(s => s.Enabled) == 1) connection = sites.First(s => s.Enabled).Code;
            var site = sites.FirstOrDefault(s => s.Code == connection);
            int page = HardwarePages.PageNumber(ctx);
            ItmsLifecycle.StageList list = null; string error = "";
            if (site != null) (list, error) = await ItmsLifecycle.LaptopsAsync(c, http.Client, connection, stage, q, status, sort, page, ctx.RequestAborted);
            return DashboardPages.Page(ItmsLifecycle.LabelOf(stage), DashboardPages.LifecycleStage(stage, sites, site, list, error, q, status, sort, page), u);
        }));
    }
}

public static partial class DashboardPages
{
    private static string Num(long? n) => n.HasValue ? n.Value.ToString("#,0", CultureInfo.InvariantCulture) : "";
    private static string LocalTime(DateTime? t) => t.HasValue ? HubTime.Show(t.Value, HubText.Zone) : "";

    /// <summary>
    /// The seven stages for every ITMS website the Hub asks: count, pending and blocked where ITMS reports them, ITMS's
    /// own definition, and when ITMS last answered. A stage opens its list of laptops. Numbers are only ever what ITMS
    /// answered; when the latest try failed that is said, with the last successful answer still shown.
    /// </summary>
    public static string LifecycleBoard(List<ItmsLifecycle.SiteCounts> sites, string csrf, bool mayManage, bool full)
    {
        var sb = new StringBuilder();
        if (full) sb.Append("<h2>Laptop Lifecycle</h2><p class=\"lead\">Laptops in each stage of the inspection workflow, counted by ITMS. The Hub asks each ITMS website every few minutes and shows its answer with the time it was given.</p>");
        if (mayManage && sites.Any(s => s.Enabled))
            sb.Append("<form method=\"post\" action=\"/dashboard/lifecycle/refresh\" class=\"inline\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(csrf)).Append("\">").Append(full ? "" : "<input type=\"hidden\" name=\"back\" value=\"dashboard\">")
              .Append("<button type=\"submit\" data-busy=\"Asking ITMS…\">Refresh now</button></form>");
        if (sites.Count == 0)
            return sb.Append("<div class=\"empty\">No ITMS connection is switched on, so there are no counts to show. <a href=\"/dashboard/connect\">ITMS API Connections</a></div>").ToString();
        foreach (var s in sites)
        {
            sb.Append("<div class=\"lifesite\" data-connection=\"").Append(E(s.Code)).Append("\"><h4>").Append(E(s.Name)).Append(' ').Append(HubPages.EnvBadge(s.Environment)).Append(s.Enabled ? "" : " <span class=\"pill warn\">Switched off</span>").Append("</h4>");
            string error = s.Enabled ? s.LastError : "DISABLED";
            if (s.Stages == null)
            {
                sb.Append("<p class=\"").Append(s.LastAttempt == null ? "muted" : "warn").Append("\">").Append(s.LastAttempt == null ? "ITMS has not been asked yet. The Hub asks every few minutes." + (mayManage ? " Press Refresh now to ask at once." : "")
                    : E(ItmsLifecycle.ErrorText(error)) + " Last tried " + E(LocalTime(s.LastAttempt)) + ". No counts have ever been received from this ITMS, so none are shown.").Append("</p></div>");
                continue;
            }
            sb.Append("<p class=\"muted\">Last successful synchronization: <b>").Append(E(LocalTime(s.LastOk))).Append("</b>")
              .Append(s.GeneratedAt.HasValue ? " (counted by ITMS at " + E(LocalTime(s.GeneratedAt)) + ")" : "").Append(".</p>");
            if (error.Length > 0)
                sb.Append("<p class=\"warn\" role=\"status\">").Append(E(ItmsLifecycle.ErrorText(error))).Append(s.Enabled && s.LastAttempt.HasValue ? " Last tried " + E(LocalTime(s.LastAttempt)) + "." : "")
                  .Append(" The numbers below are the last answer ITMS gave, from ").Append(E(LocalTime(s.LastOk))).Append(". They may be out of date.</p>");
            sb.Append("<div class=\"stages\">");
            int order = 0;
            foreach (var st in s.Stages)
            {
                order++;
                sb.Append("<a class=\"stage\" href=\"/dashboard/lifecycle/").Append(st.Key).Append("?connection=").Append(U(s.Code)).Append("\" data-stage=\"").Append(st.Key).Append("\"><span class=\"o\">STAGE ").Append(order).Append("</span><span class=\"l\">").Append(E(st.Label))
                  .Append("</span><span class=\"n\">").Append(st.Count.HasValue ? Num(st.Count) : "<span class=\"muted\">Not reported</span>").Append("</span>");
                if (st.Pending.HasValue) sb.Append("<span class=\"x").Append(st.Pending > 0 ? " w" : "").Append("\">").Append(Num(st.Pending)).Append(' ').Append(E(st.PendingLabel.Length > 0 ? st.PendingLabel : "pending")).Append("</span>");
                if (st.Blocked.HasValue) sb.Append("<span class=\"x").Append(st.Blocked > 0 ? " b" : "").Append("\">").Append(Num(st.Blocked)).Append(' ').Append(E(st.BlockedLabel.Length > 0 ? st.BlockedLabel : "blocked")).Append("</span>");
                if (full && st.Definition.Length > 0) sb.Append("<span class=\"d\">").Append(E(st.Definition)).Append("</span>");
                sb.Append("</a>");
            }
            sb.Append("</div></div>");
        }
        sb.Append("<p class=\"muted\">Counted by ITMS, not by the Hub. A laptop is in exactly one stage; sold laptops are counted only while they are in Final Testing or Final QC. Open a stage to see its laptops.")
          .Append(full ? "" : " <a href=\"/dashboard/lifecycle\">What each stage counts</a>").Append("</p>");
        return sb.ToString();
    }

    /// <summary>The laptops now in one stage at one ITMS website, as ITMS listed them a moment ago.</summary>
    public static string LifecycleStage(string stage, List<ItmsLifecycle.SiteCounts> sites, ItmsLifecycle.SiteCounts site, ItmsLifecycle.StageList list, string error, string q, string status, string sort, int page)
    {
        string label = ItmsLifecycle.LabelOf(stage);
        var sb = new StringBuilder("<h2>").Append(E(label)).Append("</h2><p><a href=\"/dashboard/lifecycle\">All stages</a></p>");
        sb.Append("<p class=\"periods\">");
        foreach (var st in ItmsLifecycle.Stages)
            sb.Append("<a class=\"").Append(st.Key == stage ? "on" : "").Append("\" href=\"/dashboard/lifecycle/").Append(st.Key).Append(site == null ? "" : "?connection=" + U(site.Code)).Append("\">").Append(E(st.Label)).Append("</a>");
        sb.Append("</p>");
        if (sites.Count == 0) return sb.Append("<div class=\"empty\">No ITMS connection is switched on. <a href=\"/dashboard/connect\">ITMS API Connections</a></div>").ToString();
        if (site == null)
        {
            sb.Append("<p class=\"lead\">Choose the ITMS website whose laptops you want to see.</p><ul>");
            foreach (var s in sites) sb.Append("<li><a href=\"/dashboard/lifecycle/").Append(stage).Append("?connection=").Append(U(s.Code)).Append("\">").Append(E(s.Name)).Append("</a> ").Append(HubPages.EnvBadge(s.Environment)).Append("</li>");
            return sb.Append("</ul>").ToString();
        }
        string path = "/dashboard/lifecycle/" + stage;
        var stored = site.Stages?.FirstOrDefault(s => s.Key == stage);
        sb.Append("<p class=\"lead\">ITMS destination: <b>").Append(E(site.Name)).Append("</b> ").Append(HubPages.EnvBadge(site.Environment)).Append("</p>");
        var statuses = new List<(string Key, string Label)> { ("", "Any status") };
        if (list != null) statuses.AddRange(list.Statuses);
        if (status.Length > 0 && statuses.All(s => s.Key != status)) statuses.Add((status, status));
        sb.Append("<form class=\"filters\" method=\"get\" action=\"").Append(path).Append("\" role=\"search\"><input type=\"hidden\" name=\"connection\" value=\"").Append(E(site.Code)).Append("\">")
          .Append("<label>Search <input type=\"search\" name=\"q\" value=\"").Append(HubText.Raw(q)).Append("\" maxlength=\"100\" size=\"26\" placeholder=\"Stock ID, serial number, name\"></label> ")
          .Append("<label>Status <select name=\"status\">").Append(string.Concat(statuses.Select(s => "<option value=\"" + E(s.Key) + "\"" + (s.Key == status ? " selected" : "") + ">" + E(s.Label) + "</option>"))).Append("</select></label> ")
          .Append("<label>Sort <select name=\"sort\">").Append(string.Concat(ItmsLifecycle.Sorts.Select(s => "<option value=\"" + s.Key + "\"" + (s.Key == (sort.Length == 0 ? "updated_desc" : sort) ? " selected" : "") + ">" + E(s.Label) + "</option>"))).Append("</select></label> ")
          .Append("<button>Show</button>").Append(q.Length + status.Length + sort.Length > 0 ? "<a class=\"btn\" href=\"" + path + "?connection=" + U(site.Code) + "\">Clear</a>" : "");
        if (sites.Count > 1)
            sb.Append(string.Concat(sites.Where(s => s.Code != site.Code).Select(s => "<a class=\"btn\" href=\"" + path + "?connection=" + U(s.Code) + "\">" + E(s.Name) + "</a>")));
        sb.Append("</form>");
        if (list == null)
        {
            sb.Append("<p class=\"bad notice\" role=\"alert\">").Append(HubIcons.Svg("bad")).Append("<span>The list could not be fetched from ITMS. ").Append(E(ItmsLifecycle.ErrorText(error)))
              .Append(" No laptops are shown, because the Hub does not keep a copy of this list.</span></p>");
            if (stored?.Count != null)
                sb.Append("<p class=\"muted\">The last count ITMS gave for this stage was <b>").Append(Num(stored.Count)).Append("</b>, on ").Append(E(LocalTime(site.LastOk))).Append(".</p>");
            return sb.ToString();
        }
        var head = list.Stage;
        sb.Append("<div class=\"statline\"><div><b>").Append(Num(head.Count ?? list.Total)).Append("</b>in this stage</div>");
        if (head.Pending.HasValue) sb.Append("<div class=\"").Append(head.Pending > 0 ? "w" : "").Append("\"><b>").Append(Num(head.Pending)).Append("</b>").Append(E(head.PendingLabel.Length > 0 ? head.PendingLabel : "pending")).Append("</div>");
        if (head.Blocked.HasValue) sb.Append("<div class=\"").Append(head.Blocked > 0 ? "w" : "").Append("\"><b>").Append(Num(head.Blocked)).Append("</b>").Append(E(head.BlockedLabel.Length > 0 ? head.BlockedLabel : "blocked")).Append("</div>");
        sb.Append("<div><b>").Append(Num(list.Total)).Append("</b>").Append(q.Length + status.Length > 0 ? "match the filter" : "listed").Append("</div></div>");
        if (head.Definition.Length > 0) sb.Append("<p class=\"muted\">What ITMS counts here: ").Append(E(head.Definition)).Append("</p>");
        if (list.Laptops.Count == 0) sb.Append("<div class=\"empty\">").Append(q.Length + status.Length > 0 ? "No laptop in this stage matches the filter." : "ITMS has no laptop in this stage right now.").Append("</div>");
        else
        {
            sb.Append("<div class=\"tablewrap\"><table><tr><th scope=\"col\">Stock ID</th><th scope=\"col\">Serial number</th><th scope=\"col\">Laptop</th><th scope=\"col\">Stage in ITMS</th><th scope=\"col\">Status</th><th scope=\"col\">Channel</th><th scope=\"col\" class=\"nw\">Entered the stage</th><th scope=\"col\" class=\"nw\">Last updated</th><th scope=\"col\">ITMS destination</th></tr>");
            foreach (var l in list.Laptops)
                sb.Append("<tr><td class=\"nw\"><b>").Append(E(l.StockId.Length > 0 ? l.StockId : "No stock ID")).Append("</b></td><td class=\"nw\">").Append(l.Serial.Length > 0 ? E(l.Serial) : "<span class=\"muted\">Not recorded in ITMS</span>")
                  .Append("</td><td>").Append(E(l.Name)).Append("</td><td>").Append(E(l.ItmsStage)).Append("</td><td>").Append(E(l.StatusLabel.Length > 0 ? l.StatusLabel : l.Status)).Append("</td><td>").Append(E(l.Channel))
                  .Append("</td><td class=\"nw\">").Append(l.EnteredAt.HasValue ? E(LocalTime(l.EnteredAt)) : "<span class=\"muted\">Not recorded</span>").Append("</td><td class=\"nw\">").Append(l.UpdatedAt.HasValue ? E(LocalTime(l.UpdatedAt)) : "<span class=\"muted\">Not recorded</span>")
                  .Append("</td><td>").Append(E(site.Name)).Append(' ').Append(HubPages.EnvBadge(site.Environment)).Append("</td></tr>");
            sb.Append("</table></div>");
        }
        // Pages: ITMS did the paging; the links only ask it for another page with the same filter.
        string query = "?connection=" + U(site.Code) + (q.Length > 0 ? "&q=" + U(q) : "") + (status.Length > 0 ? "&status=" + U(status) : "") + (sort.Length > 0 ? "&sort=" + U(sort) : "");
        long first = list.Laptops.Count == 0 ? 0 : (long)(list.Page - 1) * list.PageSize + 1, last = first == 0 ? 0 : first + list.Laptops.Count - 1;
        sb.Append("<nav class=\"pager\" aria-label=\"Pages\">").Append(list.Page > 1 ? "<a class=\"btn\" href=\"" + E(path + query + "&page=" + (list.Page - 1)) + "\">Previous</a>" : "")
          .Append("<span>").Append(first == 0 ? "No laptops on this page" : Num(first) + " to " + Num(last) + " of " + Num(list.Total)).Append("</span>")
          .Append(last < list.Total ? "<a class=\"btn\" href=\"" + E(path + query + "&page=" + (list.Page + 1)) + "\">Next</a>" : "").Append("</nav>");
        sb.Append("<p class=\"muted\">Fetched from ITMS just now").Append(list.GeneratedAt.HasValue ? " (" + E(LocalTime(list.GeneratedAt)) + ")" : "").Append(". The Hub does not store this list and shows no price, customer or inspection content.</p>");
        return sb.ToString();
    }
}
