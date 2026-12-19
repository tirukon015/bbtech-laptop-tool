using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BBTech.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace BBTech.Api;

/// <summary>
/// Two-step sign-in: after the password, a six-digit code from an authenticator app (TOTP, RFC 6238: HMAC-SHA1,
/// 30 seconds), or a one-time recovery code. Optional per account. The key is encrypted at rest; a code is accepted
/// once; wrong codes are limited like wrong passwords.
/// </summary>
public static class TwoStep
{
    public static IDataProtector Protector { get; set; }
    public const int Period = 30, RecoveryCodes = 8;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Base32(byte[] data)
    {
        var sb = new StringBuilder(); int buffer = 0, bits = 0;
        foreach (byte b in data) { buffer = (buffer << 8) | b; bits += 8; while (bits >= 5) { sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; } }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>(); int buffer = 0, bits = 0;
        foreach (char ch in (text ?? "").ToUpperInvariant())
        {
            int v = Alphabet.IndexOf(ch); if (v < 0) continue;
            buffer = (buffer << 5) | v; bits += 5;
            if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
        }
        return bytes.ToArray();
    }

    /// <summary>The code for one 30-second step (RFC 4226 truncation).</summary>
    public static string CodeAt(byte[] key, long step)
    {
        byte[] counter = BitConverter.GetBytes(step); if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        byte[] h = HMACSHA1.HashData(key, counter);
        int o = h[^1] & 0x0F;
        int n = ((h[o] & 0x7F) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
        return (n % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    public static long StepOf(DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds() / Period;

    /// <summary>The step a code belongs to, allowing the one before and after for clocks that are slightly off; null when it fits none.</summary>
    public static long? Match(byte[] key, string code, DateTime utc)
    {
        code = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (code.Length != 6) return null;
        long now = StepOf(utc); long? found = null;
        foreach (long step in new[] { now, now - 1, now + 1 })
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(CodeAt(key, step)), Encoding.ASCII.GetBytes(code))) found ??= step;
        return found;
    }

    private static string Hash(string recovery) => Database.Sha256Hex("bbtech-recovery/1:" + new string((recovery ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray()));

    /// <summary>"ON", "PENDING" (key issued, not confirmed yet) or "OFF".</summary>
    public static async Task<string> StateAsync(NpgsqlConnection conn, string userId) =>
        await Sql.ScalarAsync(conn, null, "SELECT confirmed_at IS NOT NULL FROM dashboard_two_step WHERE user_id = @u", ("u", userId)) is bool on ? (on ? "ON" : "PENDING") : "OFF";

    /// <summary>The key being set up, for the account's own page. Null once confirmed: it is never shown again.</summary>
    public static async Task<string> PendingKeyAsync(NpgsqlConnection conn, string userId)
    {
        string stored = await Sql.ScalarAsync(conn, null, "SELECT secret FROM dashboard_two_step WHERE user_id = @u AND confirmed_at IS NULL", ("u", userId)) as string;
        try { return stored == null ? null : Protector.Unprotect(stored); } catch (CryptographicException) { return null; }
    }

    /// <summary>Starts the setup with a new key. Sign-in is unchanged until a code from the app has confirmed it.</summary>
    public static async Task<string> BeginAsync(NpgsqlConnection conn, ServerUser user)
    {
        if (await StateAsync(conn, user.UserId) == "ON") return "Two-step sign-in is already on.";
        string key = Base32(RandomNumberGenerator.GetBytes(20));
        await Sql.ExecAsync(conn, null,
            "INSERT INTO dashboard_two_step (user_id, secret) VALUES (@u, @s) ON CONFLICT (user_id) DO UPDATE SET secret = EXCLUDED.secret, confirmed_at = NULL, last_step = 0, created_at = now()",
            ("u", user.UserId), ("s", Protector.Protect(key)));
        return null;
    }

    /// <summary>Confirms the setup with a code from the app and returns the recovery codes, which exist in readable form only in this answer.</summary>
    public static async Task<(string Problem, string[] Recovery)> ConfirmAsync(NpgsqlConnection conn, ServerUser user, string code, DateTime? nowUtc = null)
    {
        string key = await PendingKeyAsync(conn, user.UserId);
        if (key == null) return ("Start the setup again.", null);
        if (Match(FromBase32(key), code, nowUtc ?? DateTime.UtcNow) is not long step) return ("That code is not right. Enter the six digits the app shows now.", null);
        var codes = Enumerable.Range(0, RecoveryCodes).Select(_ => { string c = Base32(RandomNumberGenerator.GetBytes(7)).Substring(0, 10); return c.Substring(0, 5) + "-" + c.Substring(5); }).ToArray();
        await using var tx = await conn.BeginTransactionAsync();
        if (await Sql.ExecAsync(conn, tx, "UPDATE dashboard_two_step SET confirmed_at = now(), last_step = @s WHERE user_id = @u AND confirmed_at IS NULL", ("s", step), ("u", user.UserId)) == 0) return ("Start the setup again.", null);
        await Sql.ExecAsync(conn, tx, "DELETE FROM dashboard_recovery_codes WHERE user_id = @u", ("u", user.UserId));
        foreach (string c in codes) await Sql.ExecAsync(conn, tx, "INSERT INTO dashboard_recovery_codes (user_id, code_hash) VALUES (@u, @h)", ("u", user.UserId), ("h", Hash(c)));
        await ServerAudit.WriteAsync(conn, tx, user.UserId, user.Name, "TWO_STEP_ENABLED", user.UserId, "off", "on", "", null);
        await tx.CommitAsync();
        return (null, codes);
    }

    /// <summary>
    /// Whether this is a valid second step for the account: the app's current code, not used before, or an unused
    /// recovery code (which is then spent). "RECOVERY" tells the caller that a recovery code was used.
    /// </summary>
    public static async Task<string> VerifyAsync(NpgsqlConnection conn, string userId, string code, DateTime? nowUtc = null)
    {
        string stored = await Sql.ScalarAsync(conn, null, "SELECT secret FROM dashboard_two_step WHERE user_id = @u AND confirmed_at IS NOT NULL", ("u", userId)) as string;
        if (stored == null) return null;
        string key; try { key = Protector.Unprotect(stored); } catch (CryptographicException) { key = null; }
        if (key != null && Match(FromBase32(key), code, nowUtc ?? DateTime.UtcNow) is long step)
            // Accepted only if it is newer than the last accepted code, decided by the database in one statement: a code seen over a shoulder cannot be used again.
            return await Sql.ExecAsync(conn, null, "UPDATE dashboard_two_step SET last_step = @s WHERE user_id = @u AND last_step < @s", ("s", step), ("u", userId)) == 1 ? "CODE" : null;
        if ((code ?? "").Count(char.IsLetterOrDigit) == 10 &&
            await Sql.ExecAsync(conn, null, "UPDATE dashboard_recovery_codes SET used_at = now() WHERE user_id = @u AND code_hash = @h AND used_at IS NULL", ("u", userId), ("h", Hash(code))) == 1)
            return "RECOVERY";
        return null;
    }

    public static async Task<long> RecoveryLeftAsync(NpgsqlConnection conn, string userId) =>
        (long)await Sql.ScalarAsync(conn, null, "SELECT count(*) FROM dashboard_recovery_codes WHERE user_id = @u AND used_at IS NULL", ("u", userId));

    /// <summary>Switches it off and forgets the key and the recovery codes. By the person (with their password), or by the server administrator for a lost phone.</summary>
    public static async Task<bool> DisableAsync(NpgsqlConnection conn, string userId, string actorId, string actorName, string reason)
    {
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, tx, "DELETE FROM dashboard_recovery_codes WHERE user_id = @u", ("u", userId));
        bool was = await Sql.ExecAsync(conn, tx, "DELETE FROM dashboard_two_step WHERE user_id = @u", ("u", userId)) > 0;
        if (was) await ServerAudit.WriteAsync(conn, tx, actorId, actorName, "TWO_STEP_DISABLED", userId, "on", "off", reason ?? "", null);
        await tx.CommitAsync();
        return was;
    }
}
