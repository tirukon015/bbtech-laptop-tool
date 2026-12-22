using System.Security.Cryptography;
using BBTech.Api.Data;
using Npgsql;

namespace BBTech.Api;

/// <summary>Counts attempts in the database, so limits survive a restart. Buckets are stored as hashes.</summary>
public static class AuthThrottle
{
    /// <summary>Records one attempt; false when the bucket already holds <paramref name="max"/> attempts in the window.</summary>
    public static async Task<bool> AllowAsync(NpgsqlConnection conn, string kind, string value, int max, TimeSpan window)
    {
        string bucket = Bucket(kind, value);
        await using var tx = await conn.BeginTransactionAsync();
        // One attempt at a time per bucket, so parallel requests cannot all pass the same count.
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@b, 0))", ("b", bucket));
        await Sql.ExecAsync(conn, tx, "DELETE FROM auth_throttle WHERE at < now() - interval '1 day'");
        long n = Convert.ToInt64(await Sql.ScalarAsync(conn, tx, "SELECT count(*) FROM auth_throttle WHERE bucket = @b AND at > now() - @w", ("b", bucket), ("w", window)));
        if (n < max) await Sql.ExecAsync(conn, tx, "INSERT INTO auth_throttle (bucket) VALUES (@b)", ("b", bucket));
        await tx.CommitAsync();
        return n < max;
    }

    /// <summary>Takes back the newest attempt (a successful sign-in does not count).</summary>
    public static Task ReleaseAsync(NpgsqlConnection conn, string kind, string value) =>
        Sql.ExecAsync(conn, null, "DELETE FROM auth_throttle WHERE ctid = (SELECT ctid FROM auth_throttle WHERE bucket = @b ORDER BY at DESC LIMIT 1)", ("b", Bucket(kind, value)));

    /// <summary>The caller's address for limits. One IPv6 customer owns a whole /64, so that counts as one caller.</summary>
    public static string Address(HttpContext ctx)
    {
        string text = V2.ClientAddress(ctx);
        if (!System.Net.IPAddress.TryParse(text, out var ip)) return text;
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4().ToString();
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return text;
        byte[] b = ip.GetAddressBytes();
        Array.Clear(b, 8, 8);
        return new System.Net.IPAddress(b) + "/64";
    }

    private static string Bucket(string kind, string value) => Database.Sha256Hex("bbtech-throttle/1:" + kind + ":" + (value ?? "").Trim().ToLowerInvariant());
}

/// <summary>One-time links. The token is only ever in the email; the database holds its SHA-256.</summary>
public static class AuthTokens
{
    public const string Reset = "RESET_PASSWORD", Verify = "VERIFY_EMAIL", Invite = "INVITE";

    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>Creates a token and cancels earlier unused ones for the same purpose, so only the newest link works.</summary>
    public static async Task<string> CreateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string purpose, string userId, string email, TimeSpan life)
    {
        string token = NewSecret();
        await Sql.ExecAsync(conn, tx, "UPDATE auth_tokens SET used_at = now() WHERE user_id = @u AND purpose = @p AND used_at IS NULL", ("u", userId), ("p", purpose));
        await Sql.ExecAsync(conn, tx, "INSERT INTO auth_tokens (token_hash, purpose, user_id, email, expires_at) VALUES (@h, @p, @u, @e, now() + @l)",
            ("h", Database.Sha256Hex(token)), ("p", purpose), ("u", userId), ("e", email), ("l", life));
        return token;
    }

    /// <summary>Looks at a link without using it up (mail scanners open links, so a GET never consumes one).</summary>
    public static async Task<(string UserId, string Email)?> PeekAsync(NpgsqlConnection conn, string purpose, string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var r = await Sql.RowsAsync(conn, null, "SELECT user_id, email FROM auth_tokens WHERE token_hash = @h AND purpose = @p AND used_at IS NULL AND expires_at > now()",
            ("h", Database.Sha256Hex(token)), ("p", purpose));
        return r.Count == 0 ? null : ((string)r[0]["user_id"], (string)r[0]["email"]);
    }

    public static async Task<(string UserId, string Email)?> UseAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string purpose, string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var r = await Sql.RowsAsync(conn, tx, "UPDATE auth_tokens SET used_at = now() WHERE token_hash = @h AND purpose = @p AND used_at IS NULL AND expires_at > now() RETURNING user_id, email",
            ("h", Database.Sha256Hex(token)), ("p", purpose));
        return r.Count == 0 ? null : ((string)r[0]["user_id"], (string)r[0]["email"]);
    }
}

/// <summary>
/// Hub sign-in accounts. An account decides HOW a person signs in; their role stays in users and is never set here.
/// A user without a hub_accounts row is an account from before 2.3.0 and keeps working.
/// </summary>
public static class HubAccounts
{
    /// <summary>
    /// Takes an account out of use for good, without deleting anything its history refers to: it can no longer sign in
    /// (sign-in off, sessions ended, links cancelled, password erased) and is marked inactive. Refused when it would
    /// leave the Hub without a Super Admin who can still sign in. Returns null when done, otherwise why not.
    /// </summary>
    public static async Task<string> RetireAsync(NpgsqlConnection conn, string userId, string actorId, string actorName, string reason)
    {
        await using var tx = await conn.BeginTransactionAsync();
        var who = await Sql.RowsAsync(conn, tx, "SELECT u.user_id, u.name, u.active FROM users u WHERE u.user_id = @u AND u.deleted_at IS NULL FOR UPDATE", ("u", userId));
        if (who.Count == 0) return "There is no such account.";
        long others = (long)await Sql.ScalarAsync(conn, tx,
            @"SELECT count(*) FROM users u JOIN roles r ON r.code = u.role_code LEFT JOIN hub_accounts a ON a.user_id = u.user_id
              WHERE u.user_id <> @u AND u.active AND u.deleted_at IS NULL AND r.name = 'Super Admin' AND coalesce(a.sign_in_enabled, true)
                AND (EXISTS (SELECT 1 FROM dashboard_credentials c WHERE c.user_id = u.user_id) OR EXISTS (SELECT 1 FROM auth_identities i WHERE i.user_id = u.user_id))", ("u", userId));
        if (others == 0) return "Refused: no other Super Admin could sign in afterwards. Nothing was changed.";
        await EnsureAsync(conn, tx, userId);
        await Sql.ExecAsync(conn, tx, "UPDATE hub_accounts SET sign_in_enabled = false, updated_at = now() WHERE user_id = @u", ("u", userId));
        int sessions = await Sql.ExecAsync(conn, tx, "UPDATE dashboard_sessions SET revoked = true WHERE user_id = @u AND NOT revoked", ("u", userId));
        await Sql.ExecAsync(conn, tx, "UPDATE auth_tokens SET used_at = now() WHERE user_id = @u AND used_at IS NULL", ("u", userId));
        await Sql.ExecAsync(conn, tx, "DELETE FROM dashboard_credentials WHERE user_id = @u", ("u", userId));
        await Sql.ExecAsync(conn, tx, "UPDATE users SET active = false, updated_at = now(), updated_by = @b WHERE user_id = @u", ("u", userId), ("b", actorId));
        await ServerAudit.WriteAsync(conn, tx, actorId, actorName, "ACCOUNT_RETIRED", userId, "active", "inactive, sign-in removed", (reason ?? "") + (sessions > 0 ? " (" + sessions + " session(s) ended)" : ""), null);
        await tx.CommitAsync();
        return null;
    }

    /// <summary>The active administrator behind an id, or null. Every way of signing in goes through this check.</summary>
    public static async Task<ServerUser> AllowedAsync(NpgsqlConnection conn, string userId)
    {
        var user = userId == null ? null : await ServerUser.LoadAsync(conn, userId);
        if (user == null || !user.Active || !user.MaySignIn) return null;
        return await Sql.ScalarAsync(conn, null, "SELECT sign_in_enabled FROM hub_accounts WHERE user_id = @u", ("u", user.UserId)) is false ? null : user;
    }

    /// <summary>
    /// Connects a Google account that is not connected yet to the one active administrator whose confirmed email address is
    /// the address Google has verified. Returns that account's id, or null when there is none, when it may not sign in, or
    /// when it already has another Google account. Never creates an account and never gives a role.
    /// </summary>
    public static async Task<string> ConnectGoogleByEmailAsync(NpgsqlConnection conn, string subject, string email)
    {
        if (await Sql.ScalarAsync(conn, null, "SELECT user_id FROM hub_accounts WHERE lower(email) = lower(@e) AND email_verified_at IS NOT NULL", ("e", email)) is not string id) return null;
        if (await AllowedAsync(conn, id) is not { } user) return null;
        await using var tx = await conn.BeginTransactionAsync();
        if (await Sql.ScalarAsync(conn, tx, "INSERT INTO auth_identities (provider, subject, user_id, email, last_used_at) VALUES ('google', @s, @u, @e, now()) ON CONFLICT DO NOTHING RETURNING user_id", ("s", subject), ("u", id), ("e", email)) == null) return null;
        await ServerAudit.WriteAsync(conn, tx, user.UserId, user.Name, "GOOGLE_LINKED", user.UserId, "", email, "EMAIL_MATCH", null);
        await tx.CommitAsync();
        return id;
    }

    /// <summary>Whether the person already has a password or a connected Google account. Invitations are only for people who have neither.</summary>
    public static async Task<bool> HasSignInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string userId) =>
        await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM dashboard_credentials WHERE user_id = @u UNION ALL SELECT 1 FROM auth_identities WHERE user_id = @u LIMIT 1", ("u", userId)) != null;

    /// <summary>A user ID as typed, or the owner of a verified email address.</summary>
    public static async Task<string> ResolveAsync(NpgsqlConnection conn, string typed)
    {
        typed = (typed ?? "").Trim();
        if (typed.Length is 0 or > 254) return null;
        if (await Sql.ScalarAsync(conn, null, "SELECT user_id FROM users WHERE user_id = @u", ("u", typed)) is string id) return id;
        return typed.Contains('@') ? await Sql.ScalarAsync(conn, null, "SELECT user_id FROM hub_accounts WHERE lower(email) = lower(@e)", ("e", typed)) as string : null;
    }

    /// <summary>The account waiting to confirm this address, when exactly one is. Only used to explain, after a correct password, why the address does not work yet.</summary>
    public static async Task<string> PendingOwnerAsync(NpgsqlConnection conn, string email)
    {
        var r = await Sql.RowsAsync(conn, null, "SELECT user_id FROM hub_accounts WHERE lower(pending_email) = lower(@e) LIMIT 2", ("e", email));
        return r.Count == 1 ? (string)r[0]["user_id"] : null;
    }

    public static Task EnsureAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string userId) =>
        Sql.ExecAsync(conn, tx, "INSERT INTO hub_accounts (user_id) VALUES (@u) ON CONFLICT (user_id) DO NOTHING", ("u", userId));

    /// <summary>Makes an address the account's verified email. False when another account already has it.</summary>
    public static async Task<bool> ConfirmEmailAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string userId, string email)
    {
        await EnsureAsync(conn, tx, userId);
        if (await Sql.ScalarAsync(conn, tx, "SELECT 1 FROM hub_accounts WHERE lower(email) = lower(@e) AND user_id <> @u", ("e", email), ("u", userId)) != null) return false;
        await Sql.ExecAsync(conn, tx, "UPDATE hub_accounts SET email = @e, email_verified_at = now(), pending_email = NULL, updated_at = now() WHERE user_id = @u", ("e", email), ("u", userId));
        return true;
    }

    public static async Task<string> VerifiedEmailAsync(NpgsqlConnection conn, string userId) =>
        await Sql.ScalarAsync(conn, null, "SELECT email FROM hub_accounts WHERE user_id = @u", ("u", userId)) as string;

    /// <summary>Opens a session. <paramref name="userAgent"/> is kept only as a short description such as "Chrome on Windows".</summary>
    public static async Task<(string Token, bool NewDevice)> OpenSessionAsync(NpgsqlConnection conn, ServerUser user, string method, string userAgent, TimeSpan life, string replaces)
    {
        string device = Device(userAgent), token = AuthTokens.NewSecret();
        bool any = await Sql.ScalarAsync(conn, null, "SELECT 1 FROM dashboard_sessions WHERE user_id = @u AND device <> '' LIMIT 1", ("u", user.UserId)) != null;
        bool known = await Sql.ScalarAsync(conn, null, "SELECT 1 FROM dashboard_sessions WHERE user_id = @u AND device = @d LIMIT 1", ("u", user.UserId), ("d", device)) != null;
        if (!string.IsNullOrEmpty(replaces) && replaces.Length <= 100)
            await Sql.ExecAsync(conn, null, "UPDATE dashboard_sessions SET revoked = true WHERE token_hash = @h", ("h", Database.Sha256Hex(replaces)));
        await Sql.ExecAsync(conn, null, "INSERT INTO dashboard_sessions (token_hash, user_id, expires_at, method, device) VALUES (@h, @u, now() + @l, @m, @d)",
            ("h", Database.Sha256Hex(token)), ("u", user.UserId), ("l", life), ("m", method), ("d", device));
        await EnsureAsync(conn, null, user.UserId);
        await Sql.ExecAsync(conn, null, "UPDATE hub_accounts SET last_sign_in_at = now() WHERE user_id = @u", ("u", user.UserId));
        await ServerAudit.WriteAsync(conn, null, user.UserId, user.Name, "DASHBOARD_SIGNIN", "dashboard", "", "", method, null);
        return (token, any && !known);
    }

    public static string Device(string ua)
    {
        ua ??= "";
        string browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("OPR/") ? "Opera" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("Chrome/") ? "Chrome" : ua.Contains("Safari/") ? "Safari" : "Unknown browser";
        string os = ua.Contains("Android") ? "Android" : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" : ua.Contains("Windows") ? "Windows" : ua.Contains("Mac OS X") ? "macOS" : ua.Contains("Linux") ? "Linux" : "unknown system";
        return browser + " on " + os;
    }

    /// <summary>A path inside the dashboard to return to after signing in; anything else becomes the overview.</summary>
    public static string SafeReturn(string path) =>
        !string.IsNullOrEmpty(path) && path.Length <= 500 && (path == "/dashboard" || path.StartsWith("/dashboard/", StringComparison.Ordinal) || path.StartsWith("/dashboard?", StringComparison.Ordinal))
        && !path.Contains('\\') && !path.Contains("//") && !path.Contains("..") && !path.Any(char.IsControl)
        && !path.StartsWith("/dashboard/login", StringComparison.Ordinal) && !path.StartsWith("/dashboard/logout", StringComparison.Ordinal) && !path.StartsWith("/dashboard/auth/", StringComparison.Ordinal)
            ? path : "/dashboard";
}
