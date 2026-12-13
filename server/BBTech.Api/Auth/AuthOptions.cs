using System.Net.Mail;

namespace BBTech.Api;

/// <summary>
/// Sign-in and email configuration, from the server's environment file. A provider that is missing or wrongly configured is
/// switched off and explained (start-up log, Sign-in &amp; email page, <c>check-auth-config</c>); it never stops the Hub,
/// because USBs depend on the Hub being up. Secret values are never part of a problem text.
/// </summary>
public sealed class AuthOptions
{
    /// <summary>Plain environment names accepted next to the .NET style ("Google__ClientId"), which wins when both are set.</summary>
    private static readonly (string Env, string Key)[] Aliases =
    {
        ("APP_URL", "Hub:PublicBaseUrl"),
        ("GOOGLE_AUTH_ENABLED", "Google:Enabled"), ("GOOGLE_CLIENT_ID", "Google:ClientId"), ("GOOGLE_CLIENT_SECRET", "Google:ClientSecret"),
        ("GOOGLE_REDIRECT_URI", "Google:RedirectUri"), ("GOOGLE_ALLOWED_DOMAIN", "Google:AllowedDomain"),
        ("SMTP_HOST", "Smtp:Host"), ("SMTP_PORT", "Smtp:Port"), ("SMTP_USERNAME", "Smtp:Username"), ("SMTP_PASSWORD", "Smtp:Password"),
        ("SMTP_SECURE", "Smtp:Secure"), ("SMTP_FROM_EMAIL", "Smtp:FromEmail"), ("SMTP_FROM_NAME", "Smtp:FromName"), ("SMTP_REPLY_TO", "Smtp:ReplyTo"),
        ("EMAIL_PASSWORD_AUTH_ENABLED", "Auth:PasswordEnabled"), ("SESSION_TTL", "Auth:SessionMinutes"),
        ("PASSWORD_RESET_TOKEN_TTL", "Auth:ResetMinutes"), ("EMAIL_VERIFICATION_TOKEN_TTL", "Auth:VerificationMinutes"), ("INVITATION_TOKEN_TTL", "Auth:InvitationMinutes"),
    };

    /// <summary>Maps the plain names onto configuration keys that are not already set by the environment. Call before reading options.</summary>
    public static void AddAliases(IConfigurationBuilder builder, Func<string, string> env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var map = new Dictionary<string, string>();
        foreach (var (name, key) in Aliases)
        {
            string v = env(name);
            if (name == "APP_URL" && !string.IsNullOrWhiteSpace(v) && string.IsNullOrWhiteSpace(env(key.Replace(":", "__"))) && new InspectionHubOptions { PublicBaseUrl = v.Trim() }.Problem() != null)
            {
                map["Auth:AppUrlProblem"] = "true";   // reported by Read; a typing mistake here must not stop the Hub
                continue;
            }
            if (!string.IsNullOrWhiteSpace(v) && string.IsNullOrWhiteSpace(env(key.Replace(":", "__")))) map[key] = v.Trim();
        }
        if (map.Count > 0) builder.AddInMemoryCollection(map);
    }

    public bool PasswordEnabled { get; private init; } = true;
    public TimeSpan Session { get; private init; } = TimeSpan.FromHours(8);
    public TimeSpan Reset { get; private init; } = TimeSpan.FromMinutes(30);
    public TimeSpan Verification { get; private init; } = TimeSpan.FromHours(24);
    public TimeSpan Invitation { get; private init; } = TimeSpan.FromHours(72);
    public string PublicBaseUrl { get; private init; } = "";
    public GoogleOptions Google { get; private init; } = new();
    public SmtpOptions Smtp { get; private init; } = new();
    /// <summary>Problems outside the two providers (for example a lifetime that is not a number); the default is used.</summary>
    public IReadOnlyList<string> Problems { get; private init; } = Array.Empty<string>();

    public static AuthOptions Read(IConfiguration cfg, bool development)
    {
        var problems = new List<string>();
        TimeSpan Minutes(string key, string env, int fallback, int min, int max)
        {
            string v = cfg[key];
            if (string.IsNullOrWhiteSpace(v)) return TimeSpan.FromMinutes(fallback);
            if (int.TryParse(v, out int n) && n >= min && n <= max) return TimeSpan.FromMinutes(n);
            problems.Add($"{env} must be a whole number of minutes from {min} to {max}; using {fallback}.");
            return TimeSpan.FromMinutes(fallback);
        }
        if (cfg["Auth:AppUrlProblem"] == "true") problems.Add("APP_URL is ignored; it must be a bare address such as https://hub.example.com.");
        string baseUrl = (cfg["Hub:PublicBaseUrl"] ?? "").Trim().TrimEnd('/');
        var google = GoogleOptions.Read(cfg, baseUrl, development);
        var smtp = SmtpOptions.Read(cfg, baseUrl, development);
        bool password = !IsFalse(cfg["Auth:PasswordEnabled"]);
        if (!password && !google.Available)
        {
            password = true;   // never lock everybody out because of a configuration mistake
            problems.Add("EMAIL_PASSWORD_AUTH_ENABLED is false but Google sign-in is not available, so nobody could sign in; password sign-in stays on.");
        }
        return new AuthOptions
        {
            PasswordEnabled = password, PublicBaseUrl = baseUrl, Google = google, Smtp = smtp, Problems = problems,
            Session = Minutes("Auth:SessionMinutes", "SESSION_TTL", 480, 15, 1440),
            Reset = Minutes("Auth:ResetMinutes", "PASSWORD_RESET_TOKEN_TTL", 30, 5, 120),
            Verification = Minutes("Auth:VerificationMinutes", "EMAIL_VERIFICATION_TOKEN_TTL", 1440, 15, 4320),
            Invitation = Minutes("Auth:InvitationMinutes", "INVITATION_TOKEN_TTL", 4320, 60, 10080),
        };
    }

    internal static bool IsFalse(string v) => v != null && v.Trim().ToLowerInvariant() is "false" or "0" or "no" or "off";

    /// <summary>One line per finding, safe to print: names of settings, never their values.</summary>
    public IEnumerable<(bool Ok, string Text)> Report()
    {
        yield return (true, "Password sign-in: " + (PasswordEnabled ? "on" : "off"));
        yield return (Google.Available || !Google.Configured, "Google sign-in: " + Google.StateText);
        foreach (string p in Google.Problems) yield return (false, "  " + p);
        yield return (Smtp.Available || !Smtp.Configured, "Email (SMTP): " + Smtp.StateText);
        foreach (string p in Smtp.Problems) yield return (false, "  " + p);
        foreach (string p in Problems) yield return (false, p);
    }
}

public sealed class GoogleOptions
{
    public const string CallbackPath = "/dashboard/auth/google/callback";
    public const string GoogleAuthority = "https://accounts.google.com";

    public bool Enabled { get; private init; }
    public string ClientId { get; private init; } = "";
    public string ClientSecret { get; private init; } = "";
    public string RedirectUri { get; private init; } = "";
    /// <summary>Optional Google Workspace domain; other accounts are refused.</summary>
    public string AllowedDomain { get; private init; } = "";
    public IReadOnlyList<string> Problems { get; private init; } = Array.Empty<string>();

    /// <summary>Somebody started configuring it (either value is present).</summary>
    public bool Configured => ClientId.Length > 0 || ClientSecret.Length > 0;
    public bool Available => Enabled && Configured && Problems.Count == 0;
    public string StateText => !Enabled ? "switched off" : !Configured ? "not configured" : Problems.Count > 0 ? "configuration incomplete" : "configured";

    public static GoogleOptions Read(IConfiguration cfg, string baseUrl, bool development)
    {
        string id = (cfg["Google:ClientId"] ?? "").Trim(), secret = (cfg["Google:ClientSecret"] ?? "").Trim(), redirect = (cfg["Google:RedirectUri"] ?? "").Trim();
        var problems = new List<string>();
        if (id.Length > 0 || secret.Length > 0)
        {
            if (id.Length == 0) problems.Add("GOOGLE_CLIENT_ID is missing.");
            if (secret.Length == 0) problems.Add("GOOGLE_CLIENT_SECRET is missing.");
            if (redirect.Length == 0)
            {
                if (baseUrl.Length == 0) problems.Add("Set GOOGLE_REDIRECT_URI or the Hub's public address (Hub__PublicBaseUrl).");
                else redirect = baseUrl + CallbackPath;
            }
            if (redirect.Length > 0)
            {
                if (!Uri.TryCreate(redirect, UriKind.Absolute, out var u) || u.AbsolutePath != CallbackPath || u.Query.Length > 0 || u.Fragment.Length > 0)
                    problems.Add("GOOGLE_REDIRECT_URI must be the Hub's address followed by " + CallbackPath + ".");
                else if (u.Scheme != Uri.UriSchemeHttps && !(development && u.IsLoopback))
                    problems.Add("GOOGLE_REDIRECT_URI must use https.");
            }
        }
        return new GoogleOptions
        {
            Enabled = !AuthOptions.IsFalse(cfg["Google:Enabled"]), ClientId = id, ClientSecret = secret, RedirectUri = redirect,
            AllowedDomain = (cfg["Google:AllowedDomain"] ?? "").Trim().TrimStart('@').ToLowerInvariant(), Problems = problems,
        };
    }
}

public enum SmtpSecurity { StartTls, Implicit, None }

public sealed class SmtpOptions
{
    public string Host { get; private init; } = "";
    public int Port { get; private init; } = 587;
    public string Username { get; private init; } = "";
    public string Password { get; private init; } = "";
    public SmtpSecurity Security { get; private init; } = SmtpSecurity.StartTls;
    public string FromEmail { get; private init; } = "";
    public string FromName { get; private init; } = "BBTech Inspection Hub";
    public string ReplyTo { get; private init; } = "";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);
    public IReadOnlyList<string> Problems { get; private init; } = Array.Empty<string>();

    public bool Configured => Host.Length > 0 || Username.Length > 0 || Password.Length > 0 || FromEmail.Length > 0;
    public bool Available => Configured && Problems.Count == 0;
    public string StateText => !Configured ? "not configured" : Problems.Count > 0 ? "configuration incomplete" : "configured";
    public string SecurityText => Security switch { SmtpSecurity.Implicit => "TLS from the start", SmtpSecurity.StartTls => "STARTTLS (required)", _ => "none (local testing only)" };

    public static bool IsEmail(string v) =>
        !string.IsNullOrWhiteSpace(v) && v.Length <= 254 && !v.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>' or '"' or ',' or ';')
        && MailAddress.TryCreate(v, out var a) && a.Address == v && a.Host.Contains('.') && !a.Host.StartsWith('.') && !a.Host.EndsWith('.');

    public static SmtpOptions Read(IConfiguration cfg, string baseUrl, bool development)
    {
        string S(string k) => (cfg["Smtp:" + k] ?? "").Trim();
        var problems = new List<string>();
        string host = S("Host"), user = S("Username"), password = cfg["Smtp:Password"] ?? "", from = S("FromEmail"), reply = S("ReplyTo"), secure = S("Secure").ToLowerInvariant();
        int port = 0;
        var security = SmtpSecurity.StartTls;
        if (host.Length > 0 || user.Length > 0 || password.Length > 0 || from.Length > 0)
        {
            if (host.Length == 0) problems.Add("SMTP_HOST is missing.");
            else if (Uri.CheckHostName(host) == UriHostNameType.Unknown) problems.Add("SMTP_HOST must be a server name such as smtp.example.com, without https:// or a port.");
            if (S("Port").Length > 0 && (!int.TryParse(S("Port"), out port) || port is < 1 or > 65535)) { problems.Add("SMTP_PORT must be a number from 1 to 65535."); port = 0; }
            switch (secure)
            {
                case "": security = port == 465 ? SmtpSecurity.Implicit : SmtpSecurity.StartTls; break;
                case "starttls": case "tls": case "false": security = SmtpSecurity.StartTls; break;
                case "ssl": case "implicit": case "true": security = SmtpSecurity.Implicit; break;
                case "none":
                    security = SmtpSecurity.None;
                    if (!(development || host is "localhost" or "127.0.0.1" or "::1")) problems.Add("SMTP_SECURE=none would send passwords and links unencrypted; use starttls or implicit.");
                    break;
                default: problems.Add("SMTP_SECURE must be starttls, implicit or none."); break;
            }
            if (port == 0) port = security == SmtpSecurity.Implicit ? 465 : 587;
            if (user.Length > 0 && password.Length == 0) problems.Add("SMTP_PASSWORD is missing (SMTP_USERNAME is set).");
            if (user.Length == 0 && password.Length > 0) problems.Add("SMTP_USERNAME is missing (SMTP_PASSWORD is set).");
            if (from.Length == 0) problems.Add("SMTP_FROM_EMAIL is missing.");
            else if (!IsEmail(from)) problems.Add("SMTP_FROM_EMAIL is not a valid email address.");
            if (reply.Length > 0 && !IsEmail(reply)) problems.Add("SMTP_REPLY_TO is not a valid email address.");
            if (baseUrl.Length == 0) problems.Add("Set the Hub's public address (Hub__PublicBaseUrl); links in emails need it.");
        }
        return new SmtpOptions
        {
            Host = host, Port = port == 0 ? 587 : port, Username = user, Password = password, Security = security, FromEmail = from, ReplyTo = reply,
            FromName = S("FromName") is { Length: > 0 } n ? n : "BBTech Inspection Hub", Problems = problems,
        };
    }
}
