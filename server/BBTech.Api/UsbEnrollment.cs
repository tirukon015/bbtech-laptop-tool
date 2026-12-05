using System.Security.Cryptography;
using System.Text;
using BBTech.Api.Data;
using BBTech.Core.Records;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// One-time enrollment codes. An administrator creates a code for a registered USB; the desktop app redeems
/// it once and receives a fresh credential for that USB (a new generation, so any earlier credential stops).
/// The app never holds administrator access, the administrator never sees the USB's key, and only the code's
/// hash is stored.
/// </summary>
public static class UsbEnrollment
{
    public const int DefaultMinutes = 15;
    public const int MaxMinutes = 60;
    public const int MaxFailuresPerWindow = 10;
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);

    // Crockford base32 without I, L, O, U: easy to read aloud and type.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>12 random characters (60 bits) in three groups: "7KQ2-M9XD-4TRB".</summary>
    public static string NewCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(12);
        var sb = new StringBuilder(14);
        for (int i = 0; i < 12; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append('-');
            sb.Append(Alphabet[bytes[i] & 31]);
        }
        return sb.ToString();
    }

    /// <summary>Upper case, separators removed, confusable letters mapped (O→0, I/L→1). Null when it cannot be a code.</summary>
    public static string Normalize(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40) return null;
        var sb = new StringBuilder();
        foreach (char raw in code.Trim().ToUpperInvariant())
        {
            char c = raw == 'O' ? '0' : raw == 'I' || raw == 'L' ? '1' : raw;
            if (c == '-' || c == ' ') continue;
            if (Alphabet.IndexOf(c) < 0) return null;
            sb.Append(c);
        }
        return sb.Length == 12 ? sb.ToString() : null;
    }

    private static string Hash(string normalized) => Database.Sha256Hex("bbtech-usb-enrollment/1:" + normalized);

    public static async Task<ApiReply> CreateAsync(NpgsqlConnection conn, string registrationId, int minutes, string by)
    {
        if (!UsbRegistrationId.TryParse(registrationId, out var id)) return ApiReply.Error(400, "INVALID_USB_ID", "Not a USB registration id.");
        if (minutes <= 0) minutes = DefaultMinutes;
        if (minutes > MaxMinutes) return ApiReply.Error(400, "INVALID_REQUEST", "A code can be valid for at most " + MaxMinutes + " minutes.");
        var status = (string)await Sql.ScalarAsync(conn, null, "SELECT status FROM usb_devices WHERE registration_id = @r", ("r", id.ToString()));
        if (status == null) return ApiReply.Error(404, "USB_NOT_FOUND", "No USB with that registration id.");
        if (status is "LOST" or "RETIRED") return ApiReply.Error(409, "USB_NOT_ENROLLABLE", "A " + status.ToLowerInvariant() + " USB cannot be enrolled.");
        string code = NewCode();
        await using var tx = await conn.BeginTransactionAsync();
        // Only the newest code for a USB is valid.
        await Sql.ExecAsync(conn, tx, "UPDATE usb_enrollments SET expires_at = now() WHERE registration_id = @r AND used_at IS NULL AND expires_at > now()", ("r", id.ToString()));
        await Sql.ExecAsync(conn, tx, "INSERT INTO usb_enrollments (code_hash, registration_id, created_by, expires_at) VALUES (@h, @r, @b, now() + @m)",
            ("h", Hash(Normalize(code))), ("r", id.ToString()), ("b", by), ("m", TimeSpan.FromMinutes(minutes)));
        await ServerAudit.WriteAsync(conn, tx, by, by, "USB_ENROLLMENT_CODE_CREATED", id.ToString(), "", "", minutes + " minutes", null);
        await tx.CommitAsync();
        var expires = await Sql.ScalarAsync(conn, null, "SELECT max(expires_at) FROM usb_enrollments WHERE registration_id = @r", ("r", id.ToString()));
        return ApiReply.Ok(new Dictionary<string, object>
        {
            ["registration_id"] = id.ToString(), ["code"] = code, ["expires_at"] = RecordTime.Utc(((DateTime)expires).ToUniversalTime()),
        });
    }

    /// <summary>Redeems a code. Every failure gives the same answer, so a guess reveals nothing.</summary>
    public static async Task<ApiReply> RedeemAsync(NpgsqlConnection conn, string code, string client, string appVersion,
        string computerId = null, string computerName = null, string computerModel = null)
    {
        client = string.IsNullOrEmpty(client) ? "unknown" : client.Length > 64 ? client.Substring(0, 64) : client;
        long recent = (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM usb_enrollment_failures WHERE client = @c AND at > now() - @w", ("c", client), ("w", FailureWindow));
        if (recent >= MaxFailuresPerWindow) return ApiReply.Error(429, "TOO_MANY_ATTEMPTS", "Too many wrong codes. Wait 15 minutes and try again.");

        var invalid = ApiReply.Error(400, "INVALID_CODE", "This code is not valid. It may be mistyped, already used or expired; ask an administrator for a new one.");
        string normalized = Normalize(code);
        await using var tx = await conn.BeginTransactionAsync();
        var rows = normalized == null ? new List<Dictionary<string, object>>() : await Sql.RowsAsync(conn, tx,
            "SELECT registration_id, created_by FROM usb_enrollments WHERE code_hash = @h AND used_at IS NULL AND expires_at > now() FOR UPDATE", ("h", Hash(normalized)));
        if (rows.Count == 0)
        {
            await tx.RollbackAsync();
            await Sql.ExecAsync(conn, null, "INSERT INTO usb_enrollment_failures (client) VALUES (@c)", ("c", client));
            await ServerAudit.WriteAsync(conn, null, "enrollment", client, "USB_ENROLLMENT_FAILED", "", "", "", "invalid or used code", null);
            return invalid;
        }
        string regId = (string)rows[0]["registration_id"];
        var status = (string)await Sql.ScalarAsync(conn, tx, "SELECT status FROM usb_devices WHERE registration_id = @r", ("r", regId));
        if (status is "LOST" or "RETIRED") { await tx.RollbackAsync(); return ApiReply.Error(409, "USB_NOT_ENROLLABLE", "This USB is marked " + status.ToLowerInvariant() + "."); }

        await Sql.ExecAsync(conn, tx, "UPDATE usb_enrollments SET used_at = now(), used_from = @c WHERE code_hash = @h", ("c", client), ("h", Hash(normalized)));
        var issued = await UsbRegistry.ReissueInTxAsync(conn, tx, regId, "enrolled with a one-time code from " + client + " (app " + (appVersion ?? "?") + ")", "enrollment");
        if (issued.Status >= 300) { await tx.RollbackAsync(); return issued; }
        var info = await Sql.RowsAsync(conn, tx, "SELECT label, department FROM usb_devices WHERE registration_id = @r", ("r", regId));
        await tx.CommitAsync();
        await Installations.ActivateForEnrollmentAsync(conn, regId, (computerId ?? "").Trim().ToLowerInvariant(), computerName, computerModel, appVersion, rows[0]["created_by"] as string);
        var body = new Dictionary<string, object>(issued.Body)
        {
            ["label"] = info[0]["label"] ?? "", ["department"] = info[0]["department"] ?? "",
        };
        body.Remove("workstation_id");
        return ApiReply.Ok(body);
    }
}
