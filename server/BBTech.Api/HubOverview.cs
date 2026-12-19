using System.Globalization;
using System.Text;
using Npgsql;

namespace BBTech.Api;

/// <summary>What the Overview shows beside the period's figures. Everything is read from stored facts when the page opens.</summary>
public sealed record OverviewData(List<Dictionary<string, object>> Attention, List<Dictionary<string, object>> Recent, Dictionary<string, object> Counts, ReportPeriod ChartPeriod,
    List<Dictionary<string, object>> Chart, HubHistory.BackupFile LastBackup, string BackupProblem, bool ItmsConfigured, bool ItmsOn)
{
    public static async Task<OverviewData> LoadAsync(NpgsqlConnection c, ReportPeriod p, string tz, IConfiguration cfg, ItmsRelayOptions itms)
    {
        // One day alone is not a trend: show the two weeks that end with it.
        var chart = p.ToExclusive.DayNumber - p.From.DayNumber > 1 ? p : new ReportPeriod("custom", p.ToExclusive.AddDays(-14), p.ToExclusive);
        var (_, files, problem) = HubHistory.Backups(cfg);
        var counts = (await Sql.RowsAsync(c, null, @"
            SELECT (SELECT count(DISTINCT laptop_id) FROM hardware_changes WHERE reviewed_at IS NULL AND kind IN ('REPLACED', 'ADDED', 'REMOVED', 'DETERIORATED')) AS changed_laptops,
                   (SELECT count(*) FROM laptop_returns WHERE status = 'OPEN') AS open_returns,
                   (SELECT count(*) FROM itms_outbox WHERE state NOT IN ('SYSTEM_ACCEPTED', 'REVIEWER_APPROVED', 'REVIEWER_REJECTED')) AS itms_waiting,
                   (SELECT count(*) FROM usb_devices WHERE status = 'ACTIVE') AS active_usbs"))[0];
        return new OverviewData(await Dashboard.AttentionAsync(c), new List<Dictionary<string, object>>(), counts, chart, await Dashboard.DailyAsync(c, chart, tz),
            files.OrderByDescending(f => f.ModifiedUtc).FirstOrDefault(f => f.Name.EndsWith(".dump", StringComparison.Ordinal)), problem,
            !string.IsNullOrWhiteSpace(itms.BaseUrl), PlatformSettings.IsTrue(await PlatformSettings.AllAsync(c), PlatformSettings.RelayEnabled));
    }
}

public static partial class DashboardPages
{
    private static readonly string[] MainFigures = { "total_inspections", "unique_laptops", "passed", "failed", "incomplete" };
    private static string N(object v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    private static long L(object v) => v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
    private static string Count(long n, string one, string many) => n.ToString("#,0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);

    /// <summary>
    /// The Dashboard: the five figures that matter, what needs attention, and the trend. Every other figure is on
    /// Reports, the latest inspections on Inspection history, USB details on USB Management and server state on System health.
    /// </summary>
    public static string Overview(ReportPeriod p, Dictionary<string, object> summary, OverviewData x)
    {
        var f = (Dictionary<string, object>)summary["figures"];
        var sb = new StringBuilder("<div class=\"pagehead\"><div><h2>Dashboard</h2><p class=\"lead\">").Append(E(p.Label)).Append(" · last USB sync ").Append(E(summary["as_of"] ?? "never")).Append("</p></div>")
            .Append("<form class=\"inline\" method=\"get\" action=\"/dashboard/inspections\" role=\"search\"><label>Find a laptop or inspection <input type=\"search\" name=\"q\" placeholder=\"Serial number, employee or USB\" size=\"30\"></label><button>Search</button></form></div>")
            .Append(PeriodBar(p, "/dashboard"));

        sb.Append("<div class=\"grid\">");
        foreach (string key in MainFigures) sb.Append(Figure(p, key, f));
        sb.Append("</div>");
        if (L(f["total_inspections"]) == 0) sb.Append("<p class=\"muted\">No inspection in this period has reached the Hub").Append(L(summary["usbs_not_synced_today"]) > 0 ? ". Inspections on USBs that have not synced yet are not counted" : "").Append(".</p>");
        sb.Append("<p class=\"muted\">Latest revision of each inspection, by its completion time in ").Append(E(summary["timezone"])).Append(". <a href=\"/dashboard/reports?").Append(E(PeriodQuery(p))).Append("\">All figures for this period</a> · <a href=\"/dashboard/performance?").Append(E(PeriodQuery(p))).Append("\">Employee performance</a></p>");

        sb.Append("<h3>Needs attention</h3>").Append(Attention(p, f, summary, x));
        sb.Append("<h3>Inspections ").Append(x.ChartPeriod.ToExclusive.DayNumber - x.ChartPeriod.From.DayNumber > 62 ? "per month" : "per day").Append(" <span class=\"muted\">").Append(E(x.ChartPeriod.Label)).Append("</span></h3>").Append(Chart(x.ChartPeriod, x.Chart));
        return sb.ToString();
    }

    /// <summary>Every figure of the period (Reports page), each opening its list.</summary>
    public static string AllFigures(ReportPeriod p, Dictionary<string, object> summary)
    {
        var f = (Dictionary<string, object>)summary["figures"];
        var sb = new StringBuilder("<div class=\"grid\">");
        foreach (var (key, _) in FigureOrder) sb.Append(Figure(p, key, f));
        return sb.Append("</div><p class=\"muted\">Counted from the inspections' own completion times in ").Append(E(summary["timezone"]))
                 .Append(", latest revision of each inspection. Unique laptops are counted per period, so a month is not the sum of its days.</p>").ToString();
    }

    private static string Figure(ReportPeriod p, string key, Dictionary<string, object> f)
    {
        bool link = Dashboard.Figures.ContainsKey(key) || Dashboard.LaptopFigures.ContainsKey(key);
        return (link ? "<a class=\"fig\" href=\"/dashboard/list?figure=" + key + "&" + PeriodQuery(p) + "\">" : "<div class=\"fig\">") + "<div class=\"n\">" + E(f.GetValueOrDefault(key)) + "</div><div class=\"l\">" +
               E(FigureOrder.First(o => o.Key == key).Label) + "</div>" + (link ? "</a>" : "</div>");
    }

    private static string Attention(ReportPeriod p, Dictionary<string, object> f, Dictionary<string, object> summary, OverviewData x)
    {
        var items = new List<(bool Bad, string Text, string Detail, string Href)>();
        long failed = L(f["failed"]), changed = L(x.Counts["changed_laptops"]), returns = L(x.Counts["open_returns"]), late = L(summary["usbs_not_synced_today"]);
        if (failed > 0) items.Add((true, Count(failed, "failed inspection", "failed inspections"), p.Label, "/dashboard/list?figure=failed&" + PeriodQuery(p)));
        if (x.LastBackup == null) items.Add((true, "No server backup found", x.BackupProblem ?? "", "/dashboard/backups"));
        else if (x.LastBackup.ModifiedUtc < DateTime.UtcNow.AddHours(-30)) items.Add((true, "The last server backup is older than 30 hours", HubTime.Show(x.LastBackup.ModifiedUtc, HubText.Zone), "/dashboard/backups"));
        items.AddRange(x.Attention.Select(a => ((string)a["reason"] is "Uploads refused" or "Identity held", a["reason"] + ": " + a["registration_id"] + " " + a["label"], N(a["detail"]), "/dashboard/usbs/" + U((string)a["registration_id"]))));
        if (changed > 0) items.Add((false, Count(changed, "laptop with hardware changes to review", "laptops with hardware changes to review"), "", "/dashboard/hardware?changed=1"));
        if (returns > 0) items.Add((false, Count(returns, "open return", "open returns"), "", "/dashboard/returns"));
        if (late > 0) items.Add((false, Count(late, "active USB has not synced today", "active USBs have not synced today"), "", "/dashboard/sync"));
        if (items.Count == 0) return "<ul class=\"attn\"><li class=\"g\">" + HubIcons.Svg("ok", 16) + "<div><b>Nothing needs attention</b><span class=\"muted\">No failed inspections in this period, backups are current and every active USB synced today.</span></div></li></ul>";
        return "<ul class=\"attn\">" + string.Concat(items.OrderByDescending(i => i.Bad).Take(12).Select(i =>
            "<li class=\"" + (i.Bad ? "b" : "w") + "\">" + HubIcons.Svg(i.Bad ? "bad" : "warn", 16) + "<div><a href=\"" + E(i.Href) + "\"><b>" + E(i.Text) + "</b></a>" + (i.Detail.Length == 0 ? "" : "<span class=\"muted\">" + E(i.Detail) + "</span>") + "</div></li>")) +
            (items.Count > 12 ? "<li>And " + (items.Count - 12) + " more: see <a href=\"/dashboard/sync\">Sync &amp; backup</a>.</li>" : "") + "</ul>";
    }

    /// <summary>One series, so no legend. Each bar opens its inspections; the same numbers are in the table below it.</summary>
    internal static string Chart(ReportPeriod p, List<Dictionary<string, object>> daily)
    {
        var counts = daily.ToDictionary(d => DateOnly.ParseExact((string)d["day"], "yyyy-MM-dd", CultureInfo.InvariantCulture), d => L(d["total_inspections"]));
        if (counts.Count == 0) return "<div class=\"empty\">No inspections in this time.</div>";
        bool monthly = p.ToExclusive.DayNumber - p.From.DayNumber > 62;
        var bars = new List<(DateOnly From, DateOnly To, long N)>();
        for (var d = p.From; d < p.ToExclusive;)
        {
            var next = monthly ? new DateOnly(d.Year, d.Month, 1).AddMonths(1) : d.AddDays(1);
            if (next > p.ToExclusive) next = p.ToExclusive;
            bars.Add((d, next.AddDays(-1), counts.Where(c => c.Key >= d && c.Key < next).Sum(c => c.Value)));
            d = next;
        }
        string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        string Name((DateOnly From, DateOnly To, long N) b) => b.From.ToString(monthly ? "MMM yyyy" : "ddd d MMM", CultureInfo.InvariantCulture);
        const double left = 40, right = 980, top = 24, bottom = 160;
        long max = bars.Max(b => b.N); double step = (right - left) / bars.Count, width = Math.Min(28, step - 2);
        long tick = Math.Max(1, (long)Math.Ceiling(max / 2.0)); double scale = (bottom - top) / (double)(tick * 2);
        int every = Math.Max(1, (int)Math.Ceiling(bars.Count / 14.0));
        var sb = new StringBuilder("<div class=\"chart\"><svg viewBox=\"0 0 1000 184\" role=\"group\" aria-label=\"Inspections " + (monthly ? "per month" : "per day") + "\">");
        foreach (long t in new[] { 0, tick, tick * 2 }) sb.Append("<line x1=\"" + left + "\" x2=\"" + right + "\" y1=\"" + F(bottom - t * scale) + "\" y2=\"" + F(bottom - t * scale) + "\"/><text x=\"32\" y=\"" + F(bottom - t * scale + 4) + "\" text-anchor=\"end\">" + t + "</text>");
        bool labelled = false;
        for (int i = 0; i < bars.Count; i++)
        {
            var b = bars[i]; double x = left + step * i + step / 2, h = b.N * scale, r = Math.Min(4, Math.Min(h, width / 2)), y = bottom - h;
            bool top1 = !labelled && b.N == max; labelled |= top1;
            sb.Append("<g").Append(top1 ? " class=\"max\"" : "").Append(">");
            if (b.N > 0) sb.Append("<a href=\"/dashboard/list?figure=total_inspections&amp;period=custom&amp;from=").Append(b.From.ToString("yyyy-MM-dd")).Append("&amp;to=").Append(b.To.ToString("yyyy-MM-dd")).Append("\" aria-label=\"").Append(E(Name(b))).Append(": ").Append(b.N).Append("\">");
            sb.Append("<title>").Append(E(Name(b))).Append(": ").Append(Count(b.N, "inspection", "inspections")).Append("</title><rect class=\"hit\" x=\"").Append(F(left + step * i)).Append("\" y=\"4\" width=\"").Append(F(step)).Append("\" height=\"").Append(F(bottom - 4)).Append("\"/>");
            if (b.N > 0) sb.Append("<path class=\"bar\" d=\"M" + F(x - width / 2) + " " + F(bottom) + "V" + F(y + r) + "Q" + F(x - width / 2) + " " + F(y) + " " + F(x - width / 2 + r) + " " + F(y) + "H" + F(x + width / 2 - r) + "Q" + F(x + width / 2) + " " + F(y) + " " + F(x + width / 2) + " " + F(y + r) + "V" + F(bottom) + "Z\"/><text class=\"val\" x=\"" + F(x) + "\" y=\"" + F(y - 6) + "\" text-anchor=\"middle\">" + b.N + "</text></a>");
            if (i % every == 0) sb.Append("<text x=\"").Append(F(x)).Append("\" y=\"178\" text-anchor=\"middle\">").Append(E(b.From.ToString(monthly ? "MMM" : "d MMM", CultureInfo.InvariantCulture))).Append("</text>");
            sb.Append("</g>");
        }
        sb.Append("</svg><details><summary>Show as a table</summary><div class=\"tablewrap\"><table><tr><th scope=\"col\">Day</th><th scope=\"col\" class=\"num\">Inspections</th><th scope=\"col\" class=\"num\">Unique laptops</th><th scope=\"col\" class=\"num\">Identity unverified</th></tr>");
        foreach (var d in daily) sb.Append("<tr><td>").Append(E(d["day"])).Append("</td><td class=\"num\">").Append(E(d["total_inspections"])).Append("</td><td class=\"num\">").Append(E(d["unique_laptops"])).Append("</td><td class=\"num\">").Append(E(d["identity_unverified"])).Append("</td></tr>");
        return sb.Append("</table></div></details></div>").ToString();
    }
}
