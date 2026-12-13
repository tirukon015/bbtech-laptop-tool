using System.Security.Cryptography;
using System.Text;
using BBTech.Api.Data;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace BBTech.Api;

public sealed record GoogleIdentity(string Subject, string Email);

/// <summary>A refused Google sign-in. Code goes to the log and audit; Message is safe to show.</summary>
public sealed class GoogleSignInException : Exception
{
    public string Code { get; }
    public GoogleSignInException(string code, string message) : base(message) => Code = code;
}

/// <summary>
/// Google sign-in: OpenID Connect authorization code flow with PKCE, state and nonce. The client secret and Google's tokens
/// stay in this class; tokens are used once to read who signed in and are then discarded.
/// </summary>
public sealed class GoogleSignIn
{
    public const string StateCookie = "bbtech_oauth";
    public static readonly TimeSpan StateLife = TimeSpan.FromMinutes(10);
    private const string Retry = "Google sign-in could not be completed. Please try again.";

    private readonly GoogleOptions _o;
    private readonly HttpClient _http;
    private readonly ConfigurationManager<OpenIdConnectConfiguration> _metadata;
    private readonly ILogger<GoogleSignIn> _log;

    public GoogleSignIn(AuthOptions options, HttpClient http, ILogger<GoogleSignIn> log)
    {
        _o = options.Google; _http = http; _log = log;
        _metadata = new ConfigurationManager<OpenIdConnectConfiguration>(GoogleOptions.GoogleAuthority + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(http) { RequireHttps = true });
    }

    public bool Available => _o.Available;

    /// <summary>Stores a new attempt and returns Google's address plus the state for the browser's cookie.</summary>
    public async Task<(string Url, string State)> StartAsync(NpgsqlConnection conn, string purpose, string userId, string proofHash, string returnTo, CancellationToken ct)
    {
        if (!_o.Available) throw new GoogleSignInException("not_configured", "Google sign-in is not set up on this server.");
        var meta = await MetadataAsync(ct);
        string state = AuthTokens.NewSecret(), nonce = AuthTokens.NewSecret(), verifier = AuthTokens.NewSecret();
        await Sql.ExecAsync(conn, null, "DELETE FROM oauth_states WHERE expires_at < now()");
        await Sql.ExecAsync(conn, null,
            "INSERT INTO oauth_states (state_hash, purpose, nonce, code_verifier, user_id, proof_hash, return_to, expires_at) VALUES (@s, @p, @n, @v, @u, @x, @r, now() + @l)",
            ("s", Database.Sha256Hex(state)), ("p", purpose), ("n", nonce), ("v", verifier), ("u", (object)userId ?? DBNull.Value), ("x", (object)proofHash ?? DBNull.Value),
            ("r", HubAccounts.SafeReturn(returnTo)), ("l", StateLife));
        string challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var q = new Dictionary<string, string>
        {
            ["client_id"] = _o.ClientId, ["redirect_uri"] = _o.RedirectUri, ["response_type"] = "code", ["scope"] = "openid email profile",
            ["state"] = state, ["nonce"] = nonce, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["prompt"] = "select_account",
        };
        if (_o.AllowedDomain.Length > 0) q["hd"] = _o.AllowedDomain;
        return (meta.AuthorizationEndpoint + "?" + string.Join("&", q.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value))), state);
    }

    /// <summary>Takes a stored attempt; it works once, and only in the browser that started it (state in the URL and in the cookie).</summary>
    public static async Task<Dictionary<string, object>> TakeStateAsync(NpgsqlConnection conn, string state, string cookie)
    {
        bool same = !string.IsNullOrEmpty(state) && state.Length <= 100 && cookie != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(cookie));
        if (!same) throw new GoogleSignInException("state_mismatch", "This Google sign-in was not started in this browser, or it was already used. Please start again.");
        var rows = await Sql.RowsAsync(conn, null, "DELETE FROM oauth_states WHERE state_hash = @s RETURNING purpose, nonce, code_verifier, user_id, proof_hash, return_to, expires_at > now() AS fresh",
            ("s", Database.Sha256Hex(state)));
        if (rows.Count == 0 || rows[0]["fresh"] is not true) throw new GoogleSignInException("state_expired", "This Google sign-in took too long or was already used. Please start again.");
        return rows[0];
    }

    /// <summary>Exchanges the code and validates the ID token: signature, issuer, audience, expiry, nonce and verified email.</summary>
    public async Task<GoogleIdentity> ExchangeAsync(string code, string verifier, string nonce, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 2048) throw new GoogleSignInException("no_code", Retry);
        var meta = await MetadataAsync(ct);
        string idToken;
        try
        {
            using var reply = await _http.PostAsync(meta.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = _o.RedirectUri, ["client_id"] = _o.ClientId, ["client_secret"] = _o.ClientSecret, ["code_verifier"] = verifier,
            }), ct);
            using var json = System.Text.Json.JsonDocument.Parse(await reply.Content.ReadAsStringAsync(ct));
            if (!reply.IsSuccessStatusCode)
            {
                // Only Google's short error name is logged ("invalid_client"), never the request or the reply body.
                string error = json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : "";
                if (error.Length > 40 || error.Any(c => !(char.IsAsciiLetter(c) || c == '_'))) error = "unknown";
                _log.LogWarning("Google refused the code exchange: {Status} {Error}", (int)reply.StatusCode, error);
                throw new GoogleSignInException("exchange_" + error, error == "invalid_client" ? "Google sign-in is not set up correctly on this server. Please tell an administrator." : Retry);
            }
            idToken = json.RootElement.TryGetProperty("id_token", out var t) ? t.GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new GoogleSignInException("google_unreachable", "Google could not be reached. Please try again, or use your password.");
        }
        if (string.IsNullOrEmpty(idToken)) throw new GoogleSignInException("no_id_token", Retry);

        var result = await ValidateAsync(idToken, meta);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            _metadata.RequestRefresh();   // Google rotated its signing keys
            result = await ValidateAsync(idToken, await MetadataAsync(ct));
        }
        if (!result.IsValid)
        {
            _log.LogWarning("Google ID token refused: {Reason}", result.Exception?.GetType().Name);
            throw new GoogleSignInException("id_token_invalid", Retry);
        }
        string Claim(string name) => result.Claims.TryGetValue(name, out var v) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Claim("nonce") ?? ""), Encoding.UTF8.GetBytes(nonce))) throw new GoogleSignInException("nonce_mismatch", Retry);
        if (Claim("azp") is { Length: > 0 } azp && azp != _o.ClientId) throw new GoogleSignInException("wrong_client", Retry);
        string sub = Claim("sub"), email = Claim("email");
        if (string.IsNullOrEmpty(sub) || sub.Length > 255) throw new GoogleSignInException("no_subject", Retry);
        if (!SmtpOptions.IsEmail(email) || !string.Equals(Claim("email_verified"), "true", StringComparison.OrdinalIgnoreCase))
            throw new GoogleSignInException("email_unverified", "Your Google account's email address is not verified by Google. Verify it with Google first, or use your password.");
        if (_o.AllowedDomain.Length > 0 && !string.Equals(Claim("hd"), _o.AllowedDomain, StringComparison.OrdinalIgnoreCase))
            throw new GoogleSignInException("wrong_domain", "Please choose your " + _o.AllowedDomain + " Google account.");
        return new GoogleIdentity(sub, email);
    }

    private Task<TokenValidationResult> ValidateAsync(string token, OpenIdConnectConfiguration meta) => new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
    {
        ValidIssuers = new[] { "https://accounts.google.com", "accounts.google.com" }, ValidAudience = _o.ClientId, IssuerSigningKeys = meta.SigningKeys,
        ValidAlgorithms = new[] { SecurityAlgorithms.RsaSha256 }, RequireSignedTokens = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromMinutes(2),
    });

    /// <summary>Whether Google's public configuration can be fetched from this server. Does not prove that the client ID or secret is right.</summary>
    public async Task<bool> ReachableAsync(CancellationToken ct) { try { await MetadataAsync(ct); return true; } catch (GoogleSignInException) { return false; } }

    private async Task<OpenIdConnectConfiguration> MetadataAsync(CancellationToken ct)
    {
        try { return await _metadata.GetConfigurationAsync(ct); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException)
        {
            _log.LogWarning("Google's sign-in configuration could not be fetched: {Type}", ex.GetType().Name);
            throw new GoogleSignInException("google_unreachable", "Google could not be reached. Please try again, or use your password.");
        }
    }
}
