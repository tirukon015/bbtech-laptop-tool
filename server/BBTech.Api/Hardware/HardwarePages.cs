using System.Globalization;
using System.Net;
using System.Text;
using BBTech.Core.Models;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>Hardware history, returns and connected systems: the staff pages over HardwareStore.</summary>
public static class HardwarePages
{
    private const string Root = "/dashboard/hardware", Returns = "/dashboard/returns", Connections = "/dashboard/connections";
    private const int PageSize = 50;

    private static string E(object v) => WebUtility.HtmlEncode(v switch { null => "", DateTime d => HubTime.Show(d, HubText.Zone), _ => HubText.Times(Convert.ToString(v, CultureInfo.InvariantCulture)) });
    private static string S(Dictionary<string, object> r, string k) => Convert.ToString(r.GetValueOrDefault(k), CultureInfo.InvariantCulture) ?? "";
    private static string Name(Dictionary<string, object> r) => (S(r, "manufacturer") + " " + S(r, "model")).Trim() is { Length: > 0 } n ? n : "Laptop";
    private static string Told(HttpContext ctx) => HubPages.Notice(V2.Q(ctx, "msg"), V2.Q(ctx, "ok") != "0");
    private static IResult Go(string path, ApiReply r, string ok) => Results.Redirect(path + (path.Contains('?') ? "&" : "?") + "ok=" + (r.Status < 300 ? "1" : "0") + "&msg=" + Uri.EscapeDataString(r.Status < 300 ? ok : Convert.ToString(r.Body.GetValueOrDefault("message")) ?? "It did not work."));
    private static string Area(string name, string label, int rows = 3) => "<label class=\"wide\"><span class=\"lt\">" + E(label) + " <span class=\"req\" aria-hidden=\"true\">*</span></span><textarea class=\"text\" name=\"" + name + "\" rows=\"" + rows + "\" required maxlength=\"" + (name == "findings" ? 4000 : 1000) + "\"></textarea></label>";
    private static string Input(string name, string label, string extra, bool required = false) => "<label><span class=\"lt\">" + E(label) + (required ? " <span class=\"req\" aria-hidden=\"true\">*</span>" : " <span class=\"opt\">(optional)</span>") + "</span><input name=\"" + name + "\" " + (required ? "required " : "") + extra + "></label>";

    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted)
    {
        web.MapGet("/hardware", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            string q = (V2.Q(ctx, "q") ?? "").Trim(); bool changed = V2.Q(ctx, "changed") == "1"; int page = PageNumber(ctx);
            return DashboardPages.Page("Hardware history", List(await HardwareStore.SearchAsync(c, q, changed, PageSize, (page - 1) * PageSize), q, changed, page), u);
        }));
        web.MapGet("/hardware/{id:guid}", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var l = await HardwareStore.LaptopAsync(c, id);
            if (l == null) return Results.NotFound();
            var (row, inventory) = await HardwareStore.SnapshotAsync(c, id, null);
            var scans = await Sql.RowsAsync(c, null, "SELECT request_id, status, reason, requested_by, created_at, finished_at, error FROM hardware_scan_requests WHERE laptop_id = @l ORDER BY created_at DESC LIMIT 20", ("l", id));
            return DashboardPages.Page(Name(l), Detail(ctx, l, row, inventory, await HardwareStore.SnapshotsAsync(c, id), await HardwareStore.ChangesAsync(c, id), scans, await HardwareStore.ReturnsAsync(c, id)), u);
        }));
        web.MapGet("/hardware/{id:guid}/snapshots/{snapshot:guid}", (HttpContext ctx, Guid id, Guid snapshot, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var l = await HardwareStore.LaptopAsync(c, id); var (row, inventory) = await HardwareStore.SnapshotAsync(c, id, snapshot);
            return l == null || row == null ? Results.NotFound() : DashboardPages.Page("Scan", "<h2>" + E(Name(l)) + ": scan of " + E(row["captured_at"]) + "</h2><p><a href=\"" + Root + "/" + id + "\">← " + E(Name(l)) + " " + E(l["serial_number"]) + "</a></p>" +
                Inventory(inventory) + "<p class=\"muted\">Received " + E(row["received_at"]) + " · collector " + E(row["collector_version"]) + " · SHA-256 <code>" + E(row["sha256"]) + "</code></p>", u);
        }));
        web.MapGet("/hardware/{id:guid}/compare", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var l = await HardwareStore.LaptopAsync(c, id);
            if (l == null || !Guid.TryParse(V2.Q(ctx, "from"), out var from) || !Guid.TryParse(V2.Q(ctx, "to"), out var to)) return Results.NotFound();
            var a = await HardwareStore.SnapshotAsync(c, id, from); var b = await HardwareStore.SnapshotAsync(c, id, to);
            if (a.Row == null || b.Row == null) return Results.NotFound();
            if (string.CompareOrdinal(S(a.Row, "captured_at"), S(b.Row, "captured_at")) > 0) { (a, b) = (b, a); (from, to) = (to, from); }
            return DashboardPages.Page("Compare scans", "<h2>" + E(Name(l)) + ": two scans compared</h2><p><a href=\"" + Root + "/" + id + "\">← " + E(Name(l)) + " " + E(l["serial_number"]) + "</a></p><p>From <b>" + E(a.Row["captured_at"]) + "</b> to <b>" + E(b.Row["captured_at"]) + "</b></p>" +
                Differences(await HardwareStore.CompareAsync(c, id, from, to)), u);
        }));
        web.MapPost("/hardware/{id:guid}/scan", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            bool fromReturn = Guid.TryParse(f["return"], out var back);
            var r = await HardwareStore.RequestScanAsync(c, id, u.Name, u.UserId, fromReturn ? "Customer return" : f["reason"]);
            return Go(fromReturn ? Returns + "/" + back : Root + "/" + id, r, r.Status == 201 ? "Scan requested. It runs the next time BBTech Laptop Tools is open on this laptop and online; the person there is told." : "A scan was already requested and is still waiting.");
        }));
        web.MapPost("/hardware/{id:guid}/scan/{request:guid}/cancel", (HttpContext ctx, Guid id, Guid request, Database db) => posted(ctx, db, async (u, c, f) => Go(Root + "/" + id, await HardwareStore.CancelScanAsync(c, request, u), "Scan request cancelled.")));
        web.MapPost("/hardware/{id:guid}/changes/{change:long}/review", (HttpContext ctx, Guid id, long change, Database db) => posted(ctx, db, async (u, c, f) => Go(Root + "/" + id, await HardwareStore.ReviewAsync(c, id, change, f["note"], u), "Marked as reviewed.")));
        web.MapPost("/hardware/{id:guid}/reference", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) => Go(Root + "/" + id, await HardwareStore.SetReferenceAsync(c, id, f["kind"], f["reference"], u.UserId, u.Name), "Reference saved.")));
        web.MapPost("/hardware/{id:guid}/return", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            var r = await HardwareStore.OpenReturnAsync(c, id, f["reference"], f["reason"], u.UserId, u.Name);
            return Go(r.Body.GetValueOrDefault("return") is Dictionary<string, object> made ? Returns + "/" + S(made, "return_id") : Root + "/" + id, r, r.Status == 201 ? "Return opened." : "This laptop already has an open return.");
        }));

        web.MapGet("/returns", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) => DashboardPages.Page("Returns", "<h2>Returns</h2>" + Told(ctx) + "<p>To open a return, find the laptop in <a href=\"" + Root + "\">Hardware history</a>.</p>" +
            ReturnTable(await HardwareStore.ReturnsAsync(c, null, 1000)), u)));
        web.MapGet("/returns/{id:guid}", (HttpContext ctx, Guid id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var r = await HardwareStore.ReturnAsync(c, id);
            if (r == null) return Results.NotFound();
            var laptop = Guid.Parse(S(r, "laptop_id"));
            var inspections = await Sql.RowsAsync(c, null, "SELECT inspection_id, completed_at, mode, outcome FROM inspections WHERE laptop_id = @l AND is_latest ORDER BY completed_at DESC LIMIT 200", ("l", laptop));
            return DashboardPages.Page("Return", Return(ctx, r, await HardwareStore.LaptopAsync(c, laptop), await HardwareStore.SnapshotsAsync(c, laptop), inspections), u);
        }));
        web.MapPost("/returns/{id:guid}/evidence", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) => Go(Returns + "/" + id, await HardwareStore.SetReturnEvidenceAsync(c, id, f["baseline"], f["current"], f["inspection"], u), "Comparison updated.")));
        web.MapPost("/returns/{id:guid}/review", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) => Go(Returns + "/" + id, await HardwareStore.ReviewReturnAsync(c, id, f["findings"], u), "Findings saved and return closed.")));

        web.MapGet("/connections", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) => DashboardPages.Page("Connected systems", await ConnectionsPage(ctx, c, Told(ctx)), u)));
        web.MapPost("/connections", (HttpContext ctx, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            string name = f["name"].ToString().Trim();
            if (name.Length is 0 or > 80) return Go(Connections, ApiReply.Error(400, "NAME", "Enter a name of 1 to 80 characters."), "");
            string key = await IntegrationAuth.CreateAsync(c, name, f["access"] == "write", u.UserId, u.Name);
            // Shown in this answer only: it is not stored, put in an address or logged.
            return DashboardPages.Page("Connected systems", await ConnectionsPage(ctx, c, "<div class=\"code\"><p>Key for <b>" + E(name) + "</b>, shown only now:</p><p class=\"mono\"><b>" + E(key) + "</b></p><p class=\"muted\">Put it in that system's server configuration. Never put it in a web page or send it by chat. If it is lost, revoke it and create a new one.</p></div>"), u);
        }));
        web.MapPost("/connections/{id:guid}/revoke", (HttpContext ctx, Guid id, Database db) => posted(ctx, db, async (u, c, f) =>
        {
            string name = await Sql.ScalarAsync(c, null, "UPDATE integration_keys SET active = false WHERE key_id = @i AND active RETURNING name", ("i", id)) as string;
            if (name == null) return Go(Connections, ApiReply.Error(409, "REVOKED", "This key was already revoked."), "");
            await ServerAudit.WriteAsync(c, null, u.UserId, u.Name, "INTEGRATION_KEY_REVOKED", name, "", "", "", null);
            return Go(Connections, ApiReply.Ok(new()), "The key for " + name + " no longer works.");
        }));
    }

    public static int PageNumber(HttpContext ctx) => int.TryParse(V2.Q(ctx, "page"), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 100000) : 1;

    /// <summary>"51–100 of 230" with previous and next links. <paramref name="path"/> already contains the filters.</summary>
    public static string Pager(string path, int page, int size, int shown, long total)
    {
        if (total <= size && page == 1) return "<p class=\"muted\">" + total.ToString("#,0", CultureInfo.InvariantCulture) + (total == 1 ? " result" : " results") + "</p>";
        string Link(int n, string label, bool on) => on ? "<a class=\"btn\" href=\"" + E(path + (path.Contains('?') ? "&" : "?") + "page=" + n) + "\">" + label + "</a>" : "";
        return "<nav class=\"pager\" aria-label=\"Pages\">" + Link(page - 1, "Newer", page > 1) + "<span>" + (shown == 0 ? "No results on this page" : ((page - 1) * (long)size + 1).ToString("#,0", CultureInfo.InvariantCulture) + "–" + ((page - 1) * (long)size + shown).ToString("#,0", CultureInfo.InvariantCulture) + " of " + total.ToString("#,0", CultureInfo.InvariantCulture)) + "</span>" + Link(page + 1, "Older", page * (long)size < total) + "</nav>";
    }

    // ------------------------------------------------------------------ laptops
    private static string List(List<Dictionary<string, object>> rows, string q, bool changed, int page)
    {
        string form = "<h2>Hardware history</h2><form class=\"inline\" method=\"get\" action=\"" + Root + "\" role=\"search\"><label>Find a laptop <input type=\"search\" name=\"q\" size=\"36\" value=\"" + HubText.Raw(q) + "\" placeholder=\"Serial, asset number, model or part serial\"></label>" +
            "<label class=\"check\"><input type=\"checkbox\" name=\"changed\" value=\"1\"" + (changed ? " checked" : "") + "> Only with changes to review</label><button>Show</button></form>";
        if (rows.Count == 0) return form + "<div class=\"empty\">" + (q.Length > 0 || changed ? "No laptop matches. Check the serial number, or <a href=\"" + Root + "\">show all laptops</a>." : "No laptop is known yet. Laptops appear here after their first inspection or hardware scan reaches the Hub.") + "</div>";
        string path = Root + "?q=" + Uri.EscapeDataString(q) + (changed ? "&changed=1" : "");
        return form + "<div class=\"served\">" + HubPages.Table(rows, (k, r) => k switch
        {
            "model" => "<a href=\"" + Root + "/" + E(r["laptop_id"]) + "\">" + E(Name(r)) + "</a>",
            "last_scan_at" => r[k] == null ? "<span class=\"muted\">not scanned yet</span>" : null,
            "open_changes" => S(r, k) == "0" ? "" : "<span class=\"pill warn\">" + HubIcons.Svg("warn", 13) + E(r[k]) + " to review</span>",
            _ => null,
        }, ("model", "Laptop"), ("serial_number", "Serial number"), ("asset_reference", "Asset"), ("last_scan_at", "Last scan"), ("snapshots", "Scans"), ("open_changes", "Changes"), ("last_seen_at", "Last seen")) + "</div>" +
            Pager(path, page, PageSize, rows.Count, Convert.ToInt64(rows[0]["total"], CultureInfo.InvariantCulture));
    }

    private static string Detail(HttpContext ctx, Dictionary<string, object> l, Dictionary<string, object> latest, TechnicalInventory inventory, List<Dictionary<string, object>> snapshots,
        List<Dictionary<string, object>> changes, List<Dictionary<string, object>> scans, List<Dictionary<string, object>> returns)
    {
        string id = S(l, "laptop_id"), here = Root + "/" + id, csrf = DashboardAuth.Csrf(ctx);
        var refs = (List<Dictionary<string, object>>)l["references"];
        var open = scans.FirstOrDefault(s => S(s, "status") is "PENDING" or "ASSIGNED" or "RUNNING");
        var sb = new StringBuilder("<h2>").Append(E(Name(l))).Append(" <span class=\"muted\">").Append(E(l["serial_number"])).Append("</span></h2>").Append(Told(ctx))
            .Append("<p><a href=\"/dashboard/laptops/").Append(id).Append("\">Inspections of this laptop</a> · first seen ").Append(E(l["first_seen_at"])).Append(" · last seen ").Append(E(l["last_seen_at"])).Append(" · identified by ").Append(E(HubText.Plain(S(l, "identity_method")).ToLowerInvariant())).Append("</p><p>").Append(Contact(l)).Append("</p>");

        var todo = changes.Where(c => c["reviewed_at"] == null && S(c, "kind") is "REPLACED" or "ADDED" or "REMOVED" or "DETERIORATED" && c["reviewed_at"] == null).ToList();
        if (todo.Count > 0)
        {
            sb.Append("<h3>Changes to review</h3><p class=\"muted\">A difference between two scans. It shows what changed, not who changed it or why; an approved repair looks the same.</p>");
            sb.Append(HubPages.Table(todo, (k, r) => ChangeCell(k, r, csrf, here), ("component", "Part"), ("kind", "Change"), ("old_value", "Before"), ("new_value", "Now"), ("confidence", "Certainty"), ("captured_at", "Scan"), ("actions", "")));
        }

        sb.Append("<h3>Scan this laptop</h3>");
        if (open != null)
            sb.Append("<p>").Append(HubPages.Status(open["status"])).Append(" Requested by ").Append(E(open["requested_by"])).Append(", ").Append(E(open["created_at"])).Append(". It runs when BBTech Laptop Tools is open on this laptop and online.</p>")
              .Append(HubPages.Form(here + "/scan/" + S(open, "request_id") + "/cancel", csrf, "", "Cancel the request"));
        else sb.Append("<p class=\"muted\">Reads the hardware again. Nothing else runs on the laptop, and the person using it is told.</p>").Append(HubPages.Form(here + "/scan", csrf, Input("reason", "Reason", "maxlength=\"300\" size=\"36\""), "Request a scan"));

        sb.Append("<h3>Hardware now</h3>");
        if (inventory == null) sb.Append("<div class=\"empty\">").Append(latest == null ? "Not scanned yet. The desktop app sends the first scan when it is used on this laptop." : "The latest scan could not be read.").Append("</div>");
        else sb.Append("<p class=\"muted\">From the scan of ").Append(E(latest["captured_at"])).Append(".</p>").Append(Inventory(inventory));

        sb.Append("<h3>Scans</h3>").Append(HubPages.Table(snapshots, (k, r) => k switch
        {
            "captured_at" => "<a href=\"" + here + "/snapshots/" + E(r["snapshot_id"]) + "\">" + E(r[k]) + "</a>",
            "inspection_id" => r[k] == null ? "" : "<a href=\"/dashboard/inspections/" + E(r[k]) + "\">Open</a>",
            _ => null,
        }, ("captured_at", "When"), ("stage", "Taken at"), ("source", "Sent by"), ("inspection_id", "Inspection"), ("collector_version", "App version")));
        if (snapshots.Count > 1)
            sb.Append("<form class=\"inline\" method=\"get\" action=\"").Append(here).Append("/compare\">").Append(Pick("from", "Compare", snapshots, S(snapshots[^1], "snapshot_id"), false)).Append(Pick("to", "with", snapshots, S(snapshots[0], "snapshot_id"), false)).Append("<button>Compare</button></form>");

        var past = changes.Where(c => !todo.Contains(c)).ToList();
        if (past.Count > 0) sb.Append("<h3>Earlier changes and notes</h3>").Append(HubPages.Table(past, (k, r) => ChangeCell(k, r, csrf, here), ("captured_at", "Scan"), ("component", "Part"), ("kind", "Change"), ("old_value", "Before"), ("new_value", "Now"), ("confidence", "Certainty"), ("reviewed_by", "Reviewed")));

        sb.Append("<h3>Returns</h3>").Append(returns.Count == 0 ? "" : ReturnTable(returns));
        if (!returns.Any(r => S(r, "status") == "OPEN")) sb.Append("<details><summary>This laptop was returned</summary>").Append(HubPages.Form(here + "/return", csrf, Input("reference", "Return or claim number", "maxlength=\"100\"") + Area("reason", "Why it came back"), "Open a return", "block")).Append("</details>");

        sb.Append("<h3>Reference numbers</h3><p class=\"muted\">Links this laptop to its records in ITMS. ITMS can fill these in itself.</p>").Append(refs.Count == 0 ? "" : HubPages.Table(refs, ("kind", "Type"), ("reference", "Number"), ("source", "Set by"), ("updated_at", "Changed")))
          .Append(HubPages.Form(here + "/reference", csrf, "<label>Type <select name=\"kind\"><option value=\"ASSET\">Asset</option><option value=\"SALE\">Sale</option><option value=\"WARRANTY\">Warranty</option></select></label>" + Input("reference", "Number", "maxlength=\"100\"", true), "Save"));
        if (scans.Count > 0) sb.Append("<h3>Scan requests</h3>").Append(HubPages.Table(scans, ("created_at", "Requested"), ("requested_by", "By"), ("reason", "Reason"), ("status", "Status"), ("finished_at", "Finished"), ("error", "Problem")));
        return sb.ToString();
    }

    /// <summary>Whether a requested scan can run now. The app asks the Hub for work every two minutes while it is open.</summary>
    private static string Contact(Dictionary<string, object> l) => l["online"] is true ? "<span class=\"pill ok\">" + HubIcons.Svg("ok", 13) + "Online now</span> BBTech Laptop Tools is open on this laptop."
        : "<span class=\"pill\">Offline</span> " + (l["last_contact_at"] == null ? "This laptop has not asked the Hub for work yet." : "Last online " + E(l["last_contact_at"]) + ".") + " A requested scan waits until the app is open there.";

    private static string ChangeCell(string k, Dictionary<string, object> r, string csrf, string here) => k switch
    {
        "kind" => Kind(r),
        "old_value" or "new_value" => S(r, k) is { Length: > 0 } v ? E(v) : "<span class=\"muted\">—</span>",
        "confidence" => HubText.PlainHtml(r[k]) + (S(r, "note").Length == 0 ? "" : "<br><span class=\"muted\">" + E(r["note"]) + "</span>"),
        "reviewed_by" => r["reviewed_at"] == null ? "<span class=\"muted\">for information</span>" : E(r[k]) + ", " + E(r["reviewed_at"]) + (S(r, "review_note").Length == 0 ? "" : "<br><span class=\"muted\">" + E(r["review_note"]) + "</span>"),
        "actions" => HubPages.Form(here + "/changes/" + S(r, "change_id") + "/review", csrf, "<input name=\"note\" maxlength=\"500\" aria-label=\"Note\" placeholder=\"Note, e.g. RAM upgraded by us\">", "Mark as reviewed"),
        _ => null,
    };

    private static string Kind(Dictionary<string, object> r)
    {
        string k = S(r, "kind");
        return "<span class=\"pill" + (k is "REPLACED" or "REMOVED" or "ADDED" or "DETERIORATED" ? " warn" : "") + "\" title=\"" + E(k) + "\">" + E(HubText.Plain(k)) + "</span>";
    }

    private static string Differences(List<Dictionary<string, object>> d) => d == null ? "<div class=\"empty\">One of these scans could not be read, so they cannot be compared.</div>"
        : d.Count == 0 ? "<p class=\"good notice\">" + HubIcons.Svg("ok") + "<span>No difference in the parts both scans could read.</span></p>"
        : HubPages.Table(d, (k, r) => k is "kind" or "old_value" or "new_value" or "confidence" ? ChangeCell(k, r, "", "") : null, ("component", "Part"), ("kind", "Change"), ("old_value", "Before"), ("new_value", "After"), ("confidence", "Certainty"));

    // ------------------------------------------------------------------ one scan
    private static readonly (string Category, string Title)[] Order =
    {
        ("identity", "System"), ("cpu", "Processor"), ("memory", "Memory"), ("ram_module", "Memory modules"), ("storage", "Drives"), ("partition", "Partitions"), ("volume", "Volumes"), ("battery", "Battery"), ("gpu", "Graphics"), ("display", "Display"),
        ("baseboard", "Mainboard"), ("bios", "BIOS"), ("firmware", "Firmware"), ("tpm", "TPM"), ("chassis", "Chassis"), ("network", "Network"), ("bluetooth", "Bluetooth"), ("camera", "Camera"), ("audio", "Audio"), ("keyboard", "Keyboard"),
        ("pointing_device", "Touchpad and pointing devices"), ("usb_controller", "USB controllers"), ("windows", "Windows"), ("office", "Office"), ("antivirus", "Antivirus"), ("driver", "Drivers"), ("software", "Installed software"),
    };

    private static string Inventory(TechnicalInventory inv)
    {
        if (inv == null) return "<div class=\"empty\">This scan could not be read.</div>";
        var sb = new StringBuilder();
        foreach (var g in inv.Items.GroupBy(i => i.Category ?? "").OrderBy(g => Array.FindIndex(Order, o => o.Category == g.Key) is var n && n < 0 ? 99 : n))
        {
            string title = Order.FirstOrDefault(o => o.Category == g.Key).Title ?? HubText.Plain(g.Key.ToUpperInvariant());
            bool main = g.Key is "cpu" or "ram_module" or "storage" or "battery";
            string names = string.Join(", ", g.Take(3).Select(i => i.Name == InventoryItem.UnknownValue ? "name not reported" : i.Name)) + (g.Count() > 3 ? " and " + (g.Count() - 3) + " more" : "");
            sb.Append("<details").Append(main ? " open" : "").Append("><summary>").Append(E(title)).Append(" <span class=\"muted\">").Append(E(names)).Append("</span></summary>");
            foreach (var i in g)
            {
                if (g.Count() > 1) sb.Append("<h4>").Append(E(i.Name == InventoryItem.UnknownValue ? title : i.Name)).Append("</h4>");
                if (i.Values == null || i.Values.Count == 0) { if (g.Count() == 1) sb.Append("<p>").Append(E(i.Name)).Append("</p>"); continue; }
                sb.Append("<div class=\"tablewrap\"><table>");
                foreach (var v in i.Values)
                    sb.Append("<tr><th scope=\"row\" title=\"").Append(E(v.Key)).Append("\">").Append(E(Label(v.Key))).Append("</th><td>").Append(Value(v)).Append("</td></tr>");
                sb.Append("</table></div>");
            }
            sb.Append("</details>");
        }
        return sb.ToString();
    }

    private static readonly string[] UnitTails = { "_bytes", "_mwh", "_mhz", "_mts", "_mv", "_hours", "_percent", "_c", "_hz", "_gb", "_kb", "_minutes", "_inches" };
    private static string Label(string key)
    {
        string k = (key ?? "").ToLowerInvariant();
        foreach (string t in UnitTails) if (k.EndsWith(t, StringComparison.Ordinal) && k.Length > t.Length) { k = k[..^t.Length]; break; }
        k = k.Replace('.', ' ').Replace('_', ' ').Trim();
        return k.Length == 0 ? key : char.ToUpperInvariant(k[0]) + k[1..];
    }

    /// <summary>A value with its unit, or the reason there is none. A value that could not be read is never shown as a fault.</summary>
    public static string Value(InventoryValue v)
    {
        if (string.IsNullOrEmpty(v.Value) || v.Value == InventoryItem.UnknownValue)
        {
            string r = v.Reason ?? "";
            return "<span class=\"muted\">" + (r.StartsWith("ADMIN_REQUIRED", StringComparison.Ordinal) ? "Not read: needs administrator rights" : r.StartsWith("READ_FAILED", StringComparison.Ordinal) ? "Could not be read"
                : r.StartsWith("NOT_PRESENT", StringComparison.Ordinal) ? "Not fitted" : r.StartsWith("NOT_CONNECTED", StringComparison.Ordinal) ? "Not connected at the time" : r.StartsWith("UNSUPPORTED", StringComparison.Ordinal) ? "Not offered by this Windows version" : "Not reported by this laptop") + "</span>";
        }
        bool number = double.TryParse(v.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n);
        string text = v.Unit switch
        {
            "bytes" when number => n >= 1e9 ? (n / 1073741824).ToString("0.#", CultureInfo.InvariantCulture) + " GB" : (n / 1048576).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
            "percent" => v.Value + "%", "count" or null or "" => v.Value is "True" or "true" ? "Yes" : v.Value is "False" or "false" ? "No" : v.Value,
            _ => (number ? n.ToString("#,0.##", CultureInfo.InvariantCulture) : v.Value) + " " + v.Unit,
        };
        return E(text) + (v.Confidence == DataConfidence.Calculated ? " <span class=\"muted\" title=\"" + E(v.Calculation) + "\">calculated</span>" : "")
             + (v.Status == CollectionStatus.Stale ? " <span class=\"muted\" title=\"Measured before this scan, not during it\">older measurement</span>" : "");
    }

    // ------------------------------------------------------------------ returns
    private static string ReturnTable(List<Dictionary<string, object>> rows) => HubPages.Table(rows, (k, r) => k switch
    {
        "opened_at" => "<a href=\"" + Returns + "/" + E(r["return_id"]) + "\">" + E(r[k]) + "</a>",
        "model" => E(Name(r)) + " <span class=\"muted\">" + E(r["serial_number"]) + "</span>",
        _ => null,
    }, ("opened_at", "Opened"), ("model", "Laptop"), ("reference", "Number"), ("reason", "Reason"), ("status", "Status"), ("reviewed_by", "Reviewed by"));

    private static string Pick(string name, string label, List<Dictionary<string, object>> rows, string selected, bool empty = true, string key = "snapshot_id", Func<Dictionary<string, object>, string> text = null) =>
        "<label>" + E(label) + " <select name=\"" + name + "\">" + (empty ? "<option value=\"\">None</option>" : "") + string.Concat(rows.Select(r => "<option value=\"" + E(r[key]) + "\"" + (S(r, key) == selected ? " selected" : "") + ">" +
            E(text?.Invoke(r) ?? HubTime.Show(r["captured_at"], HubText.Zone) + (S(r, "stage").Length == 0 ? "" : " · " + HubText.Plain(S(r, "stage")))) + "</option>")) + "</select></label>";

    private static string Return(HttpContext ctx, Dictionary<string, object> r, Dictionary<string, object> laptop, List<Dictionary<string, object>> snapshots, List<Dictionary<string, object>> inspections)
    {
        string id = S(r, "return_id"), csrf = DashboardAuth.Csrf(ctx); bool open = S(r, "status") == "OPEN";
        string When(string snapshot) => snapshots.FirstOrDefault(s => S(s, "snapshot_id") == snapshot) is { } s ? E(s["captured_at"]) : "<span class=\"muted\">not chosen</span>";
        var sb = new StringBuilder("<h2>Return: ").Append(E(Name(r))).Append(" <span class=\"muted\">").Append(E(r["serial_number"])).Append("</span></h2>").Append(Told(ctx))
            .Append("<p>").Append(HubPages.Status(r["status"])).Append(" <a href=\"").Append(Root).Append('/').Append(E(r["laptop_id"])).Append("\">Hardware history of this laptop</a></p>")
            .Append("<div class=\"tablewrap\"><table><tr><th scope=\"row\">Return or claim number</th><td>").Append(S(r, "reference").Length == 0 ? "<span class=\"muted\">none</span>" : E(r["reference"]))
            .Append("</td></tr><tr><th scope=\"row\">Why it came back</th><td>").Append(E(r["reason"])).Append("</td></tr><tr><th scope=\"row\">Opened</th><td>").Append(E(r["opened_at"])).Append(" by ").Append(E(r["opened_by"]))
            .Append(string.Concat(((List<Dictionary<string, object>>)r["references"]).Select(x => "</td></tr><tr><th scope=\"row\">" + E(HubText.Plain(S(x, "kind"))) + " in ITMS</th><td>" + E(x["reference"]))))
            .Append("</td></tr><tr><th scope=\"row\">Original inspection</th><td>").Append(S(r, "original_inspection_id").Length == 0 ? "<span class=\"muted\">none before the return</span>" : "<a href=\"/dashboard/inspections/" + E(r["original_inspection_id"]) + "\">Open the inspection</a>")
            .Append("</td></tr><tr><th scope=\"row\">Original hardware</th><td>").Append(When(S(r, "baseline_snapshot_id"))).Append("</td></tr><tr><th scope=\"row\">Hardware at return</th><td>").Append(When(S(r, "return_snapshot_id")))
            .Append("</td></tr><tr><th scope=\"row\">Inspection at return</th><td>").Append(S(r, "inspection_id").Length == 0 ? "<span class=\"muted\">not chosen</span>" : "<a href=\"/dashboard/inspections/" + E(r["inspection_id"]) + "\">Open the inspection</a>").Append("</td></tr></table></div>");
        if (open && S(r, "return_snapshot_id").Length == 0)
            sb.Append("<h3>Scan the returned laptop</h3><p>").Append(Contact(laptop)).Append("</p>").Append(HubPages.Form(Root + "/" + E(r["laptop_id"]) + "/scan", csrf, "<input type=\"hidden\" name=\"return\" value=\"" + id + "\">", "Request a scan"))
              .Append("<p class=\"muted\">The first scan made after this return was opened is used for the comparison.</p>");
        if (open)
            sb.Append("<h3>What to compare</h3>").Append(snapshots.Count == 0 ? "<p>This laptop has no hardware scan yet. <a href=\"" + Root + "/" + E(r["laptop_id"]) + "\">Request a scan</a> first.</p>"
                : "<p class=\"muted\">Choose the scan from before the sale and the one made when the laptop came back.</p>" + HubPages.Form(Returns + "/" + id + "/evidence", csrf,
                    Pick("baseline", "Original hardware", snapshots, S(r, "baseline_snapshot_id")) + Pick("current", "Hardware at return", snapshots, S(r, "return_snapshot_id")) +
                    Pick("inspection", "Inspection at return", inspections, S(r, "inspection_id"), true, "inspection_id", i => HubTime.Show(i["completed_at"], HubText.Zone) + " · " + HubText.Plain(S(i, "mode")) + " · " + HubText.Plain(S(i, "outcome"))), "Compare"));
        sb.Append("<h3>Differences</h3>").Append(r["differences"] is List<Dictionary<string, object>> d ? Differences(d) : "<div class=\"empty\">Choose two different scans to see what changed.</div>")
          .Append("<p class=\"muted\">Differences are evidence for a person to judge. They do not show who changed a part, and the Hub makes no warranty decision.</p><h3>Findings</h3>");
        if (open) sb.Append(HubPages.Form(Returns + "/" + id + "/review", csrf, Area("findings", "What was found", 5), "Save findings and close", "block", "Close this return? The findings cannot be changed afterwards."));
        else sb.Append("<p>").Append(E(r["findings"]).Replace("\n", "<br>")).Append("</p><p class=\"muted\">").Append(E(r["reviewed_by"])).Append(", ").Append(E(r["reviewed_at"])).Append("</p>");
        return sb.Append("<p class=\"muted\">For a paper or PDF report, print this page.</p>").ToString();
    }

    // ------------------------------------------------------------------ connected systems
    private static async Task<string> ConnectionsPage(HttpContext ctx, NpgsqlConnection c, string top)
    {
        string csrf = DashboardAuth.Csrf(ctx);
        var rows = await Sql.RowsAsync(c, null, "SELECT key_id, name, can_write, active, created_by, created_at, last_used_at FROM integration_keys ORDER BY active DESC, created_at DESC");
        return "<h2>Connected systems</h2>" + top + (rows.Count == 0 ? "<div class=\"empty\">No system is connected. Create a key for ITMS below.</div>" : HubPages.Table(rows, (k, r) => k switch
        {
            "can_write" => r[k] is true ? "Read, request scans, open returns" : "Read only",
            "active" => HubPages.Status(r[k] is true ? "ACTIVE" : "REVOKED"),
            "last_used_at" => r[k] == null ? "<span class=\"muted\">never</span>" : null,
            "actions" => r["active"] is true ? HubPages.Form(Connections + "/" + S(r, "key_id") + "/revoke", csrf, "", "Revoke", "danger", "Revoke the key for " + S(r, "name") + "? That system loses access at once.") : "",
            _ => null,
        }, ("name", "System"), ("can_write", "Access"), ("active", "Status"), ("last_used_at", "Last used"), ("created_by", "Created by"), ("created_at", "Created"), ("actions", ""))) +
            "<h3>Create a key</h3>" + HubPages.Form(Connections, csrf, Input("name", "System name", "maxlength=\"80\" placeholder=\"e.g. ITMS\"", true) + "<label>Access <select name=\"access\"><option value=\"read\">Read only</option><option value=\"write\">Read, request scans, open returns</option></select></label>", "Create key", "block");
    }
}
