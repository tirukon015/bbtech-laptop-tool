using System.Globalization;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Qr;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// 2.10.0: telling physical USBs apart. Every USB keeps the permanent id it got at registration (BBT-USB-0007); it is
/// never regenerated, not by renaming, re-enrolling or replacing the credential. The name is the administrators' own
/// and can change. A printable sticker carries the id and a QR code of the USB's page in the Hub: an identification
/// reference only, never a key, a code or anything that grants access.
/// </summary>
public static class UsbIdentity
{
    public const int MaxName = 60;

    public static string NameProblem(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return "Enter a name.";
        if (name.Length > MaxName) return "The name is at most " + MaxName + " characters.";
        if (name.Any(char.IsControl)) return "The name cannot contain control characters.";
        return null;
    }

    /// <summary>Renames a USB. Only the name changes: id, credential, activation and history stay as they are.</summary>
    public static async Task<ApiReply> RenameAsync(NpgsqlConnection conn, string registrationId, string name, ServerUser by)
    {
        if (NameProblem(name) is string bad) return ApiReply.Error(400, "INVALID_NAME", bad);
        name = name.Trim();
        await using var tx = await conn.BeginTransactionAsync();
        var rows = await Sql.RowsAsync(conn, tx, "SELECT label FROM usb_devices WHERE registration_id = @r FOR UPDATE", ("r", registrationId ?? ""));
        if (rows.Count == 0) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that id.");
        string old = rows[0]["label"] as string ?? "";
        if (old == name) return ApiReply.Error(409, "NO_CHANGE", "The USB already has this name.");
        await Sql.ExecAsync(conn, tx, "UPDATE usb_devices SET label = @l WHERE registration_id = @r", ("l", name), ("r", registrationId));
        await ServerAudit.WriteAsync(conn, tx, by.UserId, by.Name, "USB_RENAMED", registrationId, old, name, "", null);
        await tx.CommitAsync();
        return ApiReply.Ok(new Dictionary<string, object> { ["registration_id"] = registrationId, ["label"] = name });
    }

    /// <summary>What the QR code on a sticker holds: the address of the USB's page in the Hub (sign-in needed), or the id alone.</summary>
    public static string QrText(string registrationId)
    {
        string b = (DashboardPages.PublicBaseUrl ?? "").Trim().TrimEnd('/');
        return b.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || b.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? b + "/dashboard/usbs/" + Uri.EscapeDataString(registrationId) : registrationId;
    }

    /// <summary>A QR code as one SVG path (no images, no scripts), with the quiet zone the standard asks for.</summary>
    public static string QrSvg(string text, string label)
    {
        var qr = QrCodeEncoder.EncodeText(text, EccLevel.M);
        int n = qr.Size, q = 4, size = n + 2 * q;
        var d = new StringBuilder();
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
                if (qr.Modules[r, c])
                {
                    int run = 1;
                    while (c + run < n && qr.Modules[r, c + run]) run++;
                    d.Append('M').Append(c + q).Append(' ').Append(r + q).Append('h').Append(run).Append("v1h-").Append(run).Append('z');
                    c += run - 1;
                }
        return "<svg class=\"qr\" viewBox=\"0 0 " + size + " " + size + "\" role=\"img\" aria-label=\"" + HubPages.Attr(label) + "\" shape-rendering=\"crispEdges\">" +
               "<rect width=\"" + size + "\" height=\"" + size + "\" fill=\"#fff\"/><path fill=\"#000\" d=\"" + d + "\"/></svg>";
    }

    public static void Map(RouteGroupBuilder web, AccountRoutes.SignedPage signed, AccountRoutes.PostedForm posted, Func<string, ApiReply, string, IResult> back)
    {
        web.MapPost("/usbs/{id}/rename", (HttpContext ctx, string id, Database db) => posted(ctx, db, async (u, c, f) =>
            back("/dashboard/usbs/" + Uri.EscapeDataString(id), await RenameAsync(c, id, f["name"], u), "Renamed. The USB's id stays " + id + "; the Laptop Tool shows the new name at its next sync.")));

        // One sticker, or a sheet: chosen USBs (?ids=a,b) or every active one.
        web.MapGet("/usbs/{id}/label", (HttpContext ctx, string id, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            var rows = await Sql.RowsAsync(c, null, "SELECT registration_id, label, status FROM usb_devices WHERE registration_id = @r", ("r", id));
            return rows.Count == 0 ? Results.NotFound() : DashboardPages.Page(id + " label", HubPages.UsbLabels(rows, "/dashboard/usbs/" + Uri.EscapeDataString(id)), u);
        }));
        web.MapGet("/usb-labels", (HttpContext ctx, Database db) => signed(ctx, db, async (u, c, p, tz) =>
        {
            string[] ids = (V2.Q(ctx, "ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var rows = ids.Length > 0
                ? await Sql.RowsAsync(c, null, "SELECT registration_id, label, status FROM usb_devices WHERE registration_id = ANY(@ids) ORDER BY number", ("ids", ids))
                : await Sql.RowsAsync(c, null, "SELECT registration_id, label, status FROM usb_devices WHERE status = 'ACTIVE' ORDER BY number");
            return DashboardPages.Page("USB labels", HubPages.UsbLabels(rows, "/dashboard/usbs"), u);
        }));
    }
}

public static partial class HubPages
{
    public static string Attr(object v) => E(v);

    /// <summary>The id as people should read it: large, fixed-width, with a copy button.</summary>
    public static string UsbIdChip(string id, bool big = false) =>
        "<span class=\"usbid" + (big ? " big" : "") + "\"><span class=\"mono\">" + E(id) + "</span><button type=\"button\" class=\"copy\" data-copy=\"" + E(id) + "\" aria-label=\"Copy " + E(id) + "\" title=\"Copy the id\">" +
        HubIcons.Svg("copy", 13) + "</button></span>";

    /// <summary>The top of a USB's page: permanent id, name (renamable), and the sticker.</summary>
    public static string UsbIdentityBlock(Dictionary<string, object> u, string csrf)
    {
        string id = (string)u["registration_id"];
        var sb = new StringBuilder("<div class=\"usbhead\"><div>").Append(UsbIdChip(id, true))
            .Append("<p class=\"usbname\">").Append(string.IsNullOrEmpty(u["label"] as string) ? "<span class=\"muted\">No name</span>" : E(u["label"])).Append("</p>")
            .Append("<p class=\"muted\">Permanent id: it never changes, not when the USB is renamed, re-activated or its credential is replaced. Shared company equipment: each inspection records the employee who did it.</p></div>")
            .Append("<a class=\"btn\" href=\"/dashboard/usbs/").Append(U(id)).Append("/label\">").Append(HubIcons.Svg("print", 15)).Append("Print label</a></div>");
        sb.Append("<details class=\"adv\"><summary>Rename</summary>")
          .Append(Form("/dashboard/usbs/" + U(id) + "/rename", csrf, Field("name", "Name", (string)u["label"] ?? "", "required maxlength=\"60\""), "Save name", "row"))
          .Append("</details>");
        return sb.ToString();
    }

    public static string UsbLabels(List<Dictionary<string, object>> rows, string back)
    {
        var sb = new StringBuilder("<div class=\"noprint\"><h2>USB labels</h2><p class=\"lead\">Print on sticker paper and attach to each USB. The QR code opens the USB's page in the Inspection Hub after sign-in; it holds no key or code.</p>")
            .Append("<p class=\"acts\"><button type=\"button\" class=\"primary\" data-print>").Append(HubIcons.Svg("print", 15)).Append("Print</button> <a class=\"btn\" href=\"").Append(E(back)).Append("\">Back</a></p></div>");
        if (rows.Count == 0) return sb.Append("<p class=\"empty\">No USB to print.</p>").ToString();
        sb.Append("<div class=\"labelsheet\">");
        foreach (var r in rows)
        {
            string id = (string)r["registration_id"];
            sb.Append("<div class=\"usblabel\">").Append(UsbIdentity.QrSvg(UsbIdentity.QrText(id), "QR code for " + id))
              .Append("<div><span class=\"brand\">BBTECH USB</span><span class=\"lid\">").Append(E(id)).Append("</span><span class=\"lname\">").Append(E(r["label"]))
              .Append("</span><span class=\"lnote\">Company equipment. If found, return to BBTECH.</span></div></div>");
        }
        return sb.Append("</div>").ToString();
    }

    /// <summary>The permission and, separately, whether the USB can send right now: the one thing to fix first, with where to fix it.</summary>
    public static string ItmsReadinessBlock(string reason, Dictionary<string, object> connection, Dictionary<string, object> usb)
    {
        string permission = ItmsReadiness.PermissionOf(reason), status = ItmsReadiness.StatusOf(reason);
        string pTone = permission == "AUTHORISED" ? "ok" : permission == ItmsReadiness.Suspended ? "bad" : "", sTone = status == ItmsReadiness.Ready ? "ok" : status is ItmsReadiness.Suspended ? "bad" : status == ItmsReadiness.NotAuthorised ? "" : "warn";
        var sb = new StringBuilder("<div class=\"tablewrap\"><table>")
            .Append("<tr><th scope=\"row\">ITMS permission</th><td>").Append(StatePill((ItmsReadiness.PermissionText(permission), pTone)));
        if (usb["itms_submit"] is true) sb.Append(" <span class=\"muted\">granted by ").Append(E(usb["itms_granted_by"])).Append(" on ").Append(E(usb["itms_granted_at"])).Append(": ").Append(E(usb["itms_reason"])).Append("</span>");
        else if (usb["itms_revoked_at"] != null) sb.Append(" <span class=\"muted\">withdrawn by ").Append(E(usb["itms_revoked_by"])).Append(" on ").Append(E(usb["itms_revoked_at"])).Append(": ").Append(E(usb["itms_reason"])).Append("</span>");
        else if (permission == ItmsReadiness.NotAuthorised) sb.Append(" <span class=\"muted\">Never granted. Activation alone does not allow sending.</span>");
        sb.Append("</td></tr><tr><th scope=\"row\">Sending now</th><td>").Append(StatePill((ItmsReadiness.StatusText(status), sTone))).Append(' ').Append(E(ItmsReadiness.Message(reason)));
        string fix = status switch
        {
            ItmsReadiness.ConnectionNotConfigured or ItmsReadiness.ConnectionTestRequired or ItmsReadiness.ConnectionInactive =>
                connection == null ? "/dashboard/connect" : "/dashboard/connect/" + U((string)connection["code"]),
            ItmsReadiness.SendingDisabled => "/dashboard/api",
            _ => null,
        };
        string action = status switch
        {
            ItmsReadiness.ConnectionNotConfigured => "Enter the ITMS address and key",
            ItmsReadiness.ConnectionTestRequired => "Test the connection",
            ItmsReadiness.ConnectionInactive => "Switch the connection on",
            ItmsReadiness.SendingDisabled => "How laptops are sent",
            _ => null,
        };
        if (fix != null) sb.Append(" <a href=\"").Append(fix).Append("\">").Append(action).Append("</a>");
        if (status == ItmsReadiness.ConnectionNotConfigured)
            sb.Append("<br><span class=\"muted\">Why this worked in version 1.x: those versions kept the ITMS key on every USB, where any laptop could read it. "
                    + "Since 2.4.0 the key is kept only in the Inspection Hub, so it is entered once there and every authorised USB uses it.</span>");
        sb.Append("</td></tr>");
        return sb.Append("</table></div>").ToString();
    }
}
