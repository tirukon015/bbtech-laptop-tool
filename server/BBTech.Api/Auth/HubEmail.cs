using System.Net;
using BBTech.Api.Data;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using MimeKit;
using Npgsql;

namespace BBTech.Api;

/// <summary>A failed send: a plain explanation that never contains server replies, addresses or credentials.</summary>
public sealed class EmailSendException : Exception
{
    public bool Permanent { get; }
    public EmailSendException(string message, bool permanent) : base(message) => Permanent = permanent;
}

public interface IEmailTransport { Task SendAsync(string to, string subject, string text, string html, CancellationToken ct); }

/// <summary>SMTP with certificate checking on. STARTTLS is required when chosen: it never falls back to plain text.</summary>
public sealed class SmtpTransport : IEmailTransport
{
    private readonly SmtpOptions _o;
    public SmtpTransport(AuthOptions options) => _o = options.Smtp;

    public async Task SendAsync(string to, string subject, string text, string html, CancellationToken ct)
    {
        if (!_o.Available) throw new EmailSendException("Email is not configured on this server.", false);
        var m = new MimeMessage { Subject = subject, Body = new BodyBuilder { TextBody = text, HtmlBody = html }.ToMessageBody() };
        m.From.Add(new MailboxAddress(_o.FromName, _o.FromEmail));
        m.To.Add(MailboxAddress.Parse(to));
        if (_o.ReplyTo.Length > 0) m.ReplyTo.Add(MailboxAddress.Parse(_o.ReplyTo));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_o.Timeout);
        using var client = new SmtpClient { Timeout = (int)_o.Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(_o.Host, _o.Port, _o.Security switch
            {
                SmtpSecurity.Implicit => SecureSocketOptions.SslOnConnect, SmtpSecurity.StartTls => SecureSocketOptions.StartTls, _ => SecureSocketOptions.None,
            }, limit.Token);
            if (_o.Username.Length > 0) await client.AuthenticateAsync(_o.Username, _o.Password, limit.Token);
            await client.SendAsync(m, limit.Token);
        }
        catch (AuthenticationException) { throw new EmailSendException("The mail server refused the user name or password.", false); }
        catch (SslHandshakeException) { throw new EmailSendException("A secure connection to the mail server could not be made (certificate or TLS problem).", false); }
        catch (NotSupportedException) { throw new EmailSendException("The mail server does not support the chosen security setting.", false); }
        catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted) { throw new EmailSendException("The mail server refused the recipient address.", (int)ex.StatusCode >= 500); }
        catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.SenderNotAccepted) { throw new EmailSendException("The mail server refused the sender address.", (int)ex.StatusCode >= 500); }
        catch (SmtpCommandException ex) { throw new EmailSendException("The mail server refused the message (code " + (int)ex.StatusCode + ").", (int)ex.StatusCode >= 500); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new EmailSendException("The mail server did not answer in time.", false); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or SmtpProtocolException) { throw new EmailSendException("The mail server could not be reached.", false); }
        // Accepted: a problem while saying goodbye must not cause a second copy.
        try { await client.DisconnectAsync(true, limit.Token); } catch (Exception) when (!ct.IsCancellationRequested) { }
    }
}

/// <summary>The messages the Hub sends, each as plain text and simple HTML with the same content.</summary>
public static class EmailTemplates
{
    public static (string Subject, string Text, string Html) Build(string subject, string greeting, string[] paragraphs, string action = null, string url = null)
    {
        static string E(string v) => WebUtility.HtmlEncode(v);
        const string footer = "bbtech Inspection Hub. This is an automatic message.";
        string text = greeting + "\n\n" + string.Join("\n\n", paragraphs) + (url == null ? "" : "\n\n" + action + ":\n" + url) + "\n\n" + footer + "\n";
        string html = "<!doctype html><html><body style=\"margin:0;padding:24px;background:#f5f6f8;font:15px/1.55 Segoe UI,Arial,sans-serif;color:#111418\"><div style=\"max-width:520px;margin:auto;background:#fff;border:1px solid #e4e7ec;border-radius:6px;padding:24px\">"
            + "<p style=\"margin:0 0 16px;font-weight:600\">bbtech Inspection Hub</p><p>" + E(greeting) + "</p>" + string.Concat(paragraphs.Select(p => "<p>" + E(p) + "</p>"))
            + (url == null ? "" : "<p style=\"margin:24px 0\"><a href=\"" + E(url) + "\" style=\"background:#2563eb;color:#fff;padding:10px 16px;border-radius:4px;text-decoration:none\">" + E(action) + "</a></p><p style=\"font-size:13px;color:#5d6675\">If the button does not work, copy this address into your browser:<br>" + E(url) + "</p>")
            + "<p style=\"font-size:12px;color:#5d6675;margin:24px 0 0\">" + footer + "</p></div></body></html>";
        return (subject, text, html);
    }
}

/// <summary>Puts messages in the queue. The body is encrypted because links in it are secrets.</summary>
public sealed class HubEmail
{
    private readonly IDataProtector _protector;
    private readonly AuthOptions _options;
    public HubEmail(IDataProtectionProvider protection, AuthOptions options) { _protector = protection.CreateProtector("bbtech.email-body.v1"); _options = options; }

    public bool Available => _options.Smtp.Available;
    /// <summary>The token stands behind "#". Browsers never send that part, so it cannot reach an access log, a proxy or a referrer.</summary>
    public string Link(string path, string token) => _options.PublicBaseUrl + path + "#" + token;
    /// <summary>An ordinary page of the Hub, for a message that carries no secret.</summary>
    public string Url(string path) => _options.PublicBaseUrl + path;

    /// <summary>Returns the message id, or null when email is not configured (nothing is queued then).</summary>
    public async Task<Guid?> QueueAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string kind, string userId, string to, (string Subject, string Text, string Html) m)
    {
        if (!Available || !SmtpOptions.IsEmail(to)) return null;
        var id = Guid.NewGuid();
        string body = _protector.Protect(System.Text.Json.JsonSerializer.Serialize(new[] { m.Text, m.Html }));
        await Sql.ExecAsync(conn, tx, "INSERT INTO email_messages (message_id, kind, user_id, recipient, subject, body_protected) VALUES (@i, @k, @u, @t, @s, @b)",
            ("i", id), ("k", kind), ("u", (object)userId ?? DBNull.Value), ("t", to), ("s", m.Subject), ("b", body));
        return id;
    }

    internal (string Text, string Html) Open(string body)
    {
        var parts = System.Text.Json.JsonSerializer.Deserialize<string[]>(_protector.Unprotect(body));
        return (parts[0], parts[1]);
    }

    /// <summary>What an administrator may conclude from a status; SMTP never proves arrival in an inbox.</summary>
    public static string StatusText(string status) => status switch
    {
        "QUEUED" => "Queued", "ACCEPTED" => "Accepted by SMTP server (delivery confirmation unavailable)", "FAILED" => "Failed", _ => status,
    };
}

/// <summary>Sends queued messages. Temporary failures are retried after 1, 5, 15 and 60 minutes, then marked failed.</summary>
public sealed class EmailWorker : BackgroundService
{
    private static readonly int[] RetryMinutes = { 1, 5, 15, 60 };
    private readonly Database _db; private readonly HubEmail _email; private readonly IEmailTransport _transport; private readonly ILogger<EmailWorker> _log;
    public EmailWorker(Database db, HubEmail email, IEmailTransport transport, ILogger<EmailWorker> log) { _db = db; _email = email; _transport = transport; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { while (_email.Available && await SendNextAsync(ct)) { } }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { _log.LogError("Email queue pass failed: {Type}", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sends the next message that is due; false when there is none.</summary>
    public async Task<bool> SendNextAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync();
        // Claiming moves the next attempt forward, so a crash mid-send retries later and two workers never take the same message.
        var rows = await Sql.RowsAsync(conn, null,
            @"UPDATE email_messages SET attempts = attempts + 1, next_attempt_at = now() + interval '5 minutes'
              WHERE message_id = (SELECT message_id FROM email_messages WHERE status = 'QUEUED' AND next_attempt_at <= now() ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED)
              RETURNING message_id::text AS id, kind, recipient, subject, body_protected, attempts");
        if (rows.Count == 0) return false;
        var r = rows[0];
        var id = Guid.Parse((string)r["id"]);
        int attempts = Convert.ToInt32(r["attempts"]);
        string problem; bool permanent;
        try
        {
            var (text, html) = _email.Open((string)r["body_protected"]);
            await _transport.SendAsync((string)r["recipient"], (string)r["subject"], text, html, ct);
            await Sql.ExecAsync(conn, null, "UPDATE email_messages SET status = 'ACCEPTED', finished_at = now(), last_error = '', body_protected = NULL WHERE message_id = @i", ("i", id));
            _log.LogInformation("Email {Id} ({Kind}) accepted by the SMTP server", id, r["kind"]);
            return true;
        }
        catch (EmailSendException ex) { problem = ex.Message; permanent = ex.Permanent; }
        catch (System.Security.Cryptography.CryptographicException) { problem = "The stored message could not be read (encryption key changed)."; permanent = true; }
        bool giveUp = permanent || attempts > RetryMinutes.Length;
        await Sql.ExecAsync(conn, null,
            @"UPDATE email_messages SET last_error = @e, status = CASE WHEN @g THEN 'FAILED' ELSE 'QUEUED' END, finished_at = CASE WHEN @g THEN now() END,
                     body_protected = CASE WHEN @g THEN NULL ELSE body_protected END, next_attempt_at = now() + @w WHERE message_id = @i",
            ("e", problem), ("g", giveUp), ("w", TimeSpan.FromMinutes(giveUp ? 0 : RetryMinutes[attempts - 1])), ("i", id));
        _log.LogWarning("Email {Id} ({Kind}) not sent, attempt {Attempt}: {Problem}", id, r["kind"], attempts, problem);
        return true;
    }
}
