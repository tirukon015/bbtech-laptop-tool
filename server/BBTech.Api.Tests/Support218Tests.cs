using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BBTech.Api.Tests;

/// <summary>
/// 2.18.0: Help &amp; Support. Every signed-in person reports and follows their own reports; the people who may
/// change the Hub read and handle all of them. A report that is not the caller's answers like one that does not
/// exist, internal notes never reach the reporter, and the timeline is only ever added to.
/// </summary>
public sealed class Support218Tests : IClassFixture<ApiFixture>
{
    private const string Password = "a long test password 1";
    private readonly ApiFixture _f;
    public Support218Tests(ApiFixture f) => _f = f;

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xD9 };

    private HttpClient Browser() => _f.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private async Task<(HttpClient Browser, string Csrf)> SignedIn(string user, string role, params string[] access)
    {
        if (access.Length > 0)
        {
            await _f.ExecAsync("DELETE FROM hub_role_access WHERE role_code = @r", ("r", role));
            foreach (string a in access) await _f.ExecAsync("INSERT INTO hub_role_access (role_code, access_code) VALUES (@r, @a)", ("r", role), ("a", a));
        }
        await using (var c = await _f.Db.OpenAsync())
        {
            if (user != "touhidul") Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = user, EmployeeNumber = user.ToUpperInvariant(), Name = "Person " + user, Role = role }, "test"));
            await DashboardAuth.SetPasswordAsync(c, user, Password, "test");
        }
        var b = Browser();
        b.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        await b.PostAsync("/dashboard/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = user, ["password"] = Password }));
        string page = await b.GetStringAsync("/dashboard/account");
        return (b, Regex.Match(page, "name=\"csrf\" value=\"([0-9a-f]+)\"").Groups[1].Value);
    }

    private static MultipartFormDataContent Form(string csrf, (string, string)[] fields, params (string Field, string Name, byte[] Bytes)[] files)
    {
        var m = new MultipartFormDataContent { { new StringContent(csrf), "csrf" } };
        foreach (var (k, v) in fields) m.Add(new StringContent(v), k);
        foreach (var (field, name, bytes) in files)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            m.Add(part, field, name);
        }
        return m;
    }

    private static Task<HttpResponseMessage> Post(HttpClient b, string csrf, string url, params (string, string)[] f) =>
        b.PostAsync(url, new FormUrlEncodedContent(f.Append(("csrf", csrf)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));

    /// <summary>Sends a report and returns its number.</summary>
    private static async Task<string> Report(HttpClient b, string csrf, string subject, string type = "BUG", params (string Field, string Name, byte[] Bytes)[] files)
    {
        var r = await b.PostAsync("/dashboard/support/new", Form(csrf, new[] { ("type", type), ("subject", subject), ("description", "The page showed an error when I saved."), ("urgency", "important"),
            ("at", "/dashboard/usbs?x=1"), ("request_id", Guid.NewGuid().ToString()) }, files));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var m = Regex.Match(r.Headers.Location!.OriginalString, "^/dashboard/support/(HUB-REP-[0-9]{6})\\?ok=1");
        Assert.True(m.Success, r.Headers.Location.OriginalString);
        return m.Groups[1].Value;
    }

    private static string Message(HttpResponseMessage r) => Uri.UnescapeDataString(Regex.Match(r.Headers.Location!.OriginalString, "msg=(.*)$").Groups[1].Value);

    [Fact]
    public async Task Migration_adds_three_tables_and_changes_nothing_else()
    {
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM schema_migrations WHERE name = '038_support_reports.sql'"));
        Assert.Equal(3L, await _f.ScalarAsync<long>("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name LIKE 'support\\_report%'"));
        var asm = typeof(Support).Assembly;
        using var reader = new StreamReader(asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n => n.EndsWith("038_support_reports.sql", StringComparison.Ordinal)))!);
        string code = Regex.Replace(await reader.ReadToEndAsync(), "--[^\n]*", "");
        // additive: nothing that exists is dropped, emptied, deleted, altered or updated
        foreach (string word in new[] { "DROP ", "TRUNCATE", "DELETE FROM", "ALTER ", "UPDATE support", "UPDATE users", "INSERT INTO", "CREATE OR REPLACE" })
            Assert.DoesNotContain(word, code, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, Regex.Matches(code, "CREATE TABLE ").Count);
    }

    [Fact]
    public void The_rules_are_decided_in_one_place()
    {
        Assert.Null(HubAccess.Needed("/dashboard/support", false));
        Assert.Null(HubAccess.Needed("/dashboard/support/new", true));
        Assert.Equal(HubAccess.View, HubAccess.Needed("/dashboard/supportX", false));
        Assert.True(Support.HandlerMaySet("new", "resolved"));
        Assert.True(Support.HandlerMaySet("resolved", "reopened"));
        Assert.True(Support.HandlerMaySet("closed", "reopened"));
        Assert.False(Support.HandlerMaySet("investigating", "reopened"));   // reopened only from a finished report
        Assert.False(Support.HandlerMaySet("new", "new"));
        Assert.False(Support.HandlerMaySet("new", "made up"));
        Assert.Equal("HUB-REP-000012", Support.Number(" hub-rep-000012 "));
        Assert.Null(Support.Number("HUB-REP-12"));
        Assert.Null(Support.Number("HUB-REP-000012' OR 1=1"));
        Assert.Equal("image/png", Support.Sniff(Png));
        Assert.Equal("image/jpeg", Support.Sniff(Jpeg));
        Assert.Null(Support.Sniff(System.Text.Encoding.ASCII.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")));
        // The context keeps the page path without its query, the browser's major version, the system and the device kind.
        var c = Support.Context("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/131.0.6778.39 Mobile Safari/537.36", "/dashboard/usbs?serial=SECRET#x", "2.18.0");
        Assert.Equal("/dashboard/usbs", c["page"]); Assert.Equal("Chrome 131", c["browser"]); Assert.Equal("Android", c["os"]); Assert.Equal("phone", c["device"]); Assert.Equal("2.18.0", c["hubVersion"]);
        Assert.Equal(5, c.Count);
        Assert.False(Support.Context("x", "https://evil.example/dashboard", "").ContainsKey("page"));
    }

    [Fact]
    public async Task A_person_reports_with_an_image_and_follows_it_in_their_own_list()
    {
        var (b, csrf) = await SignedIn("sup_a", "Admin");
        string form = await b.GetStringAsync("/dashboard/support/new?at=/dashboard/usbs");
        Assert.Contains("enctype=\"multipart/form-data\"", form);
        Assert.Contains("name=\"at\" value=\"/dashboard/usbs\"", form);
        string number = await Report(b, csrf, "Saving a USB fails", "USB", ("images", "shot.png", Png));

        string mine = await b.GetStringAsync("/dashboard/support");
        Assert.Contains(number, mine); Assert.Contains("Saving a USB fails", mine);
        string page = await b.GetStringAsync("/dashboard/support/" + number);
        Assert.Contains("The page showed an error when I saved.", page);
        Assert.Contains("sent the report", page); Assert.Contains("added an image: shot.png", page);
        var id = await _f.ScalarAsync<Guid>("SELECT a.id FROM support_report_attachments a JOIN support_reports r ON r.id = a.report_id WHERE r.report_number = @n", ("n", number));
        Assert.Contains("/dashboard/support/attachments/" + id, page);

        var img = await b.GetAsync("/dashboard/support/attachments/" + id);
        Assert.Equal(HttpStatusCode.OK, img.StatusCode);
        Assert.Equal("image/png", img.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Png, await img.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", img.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.StartsWith("sandbox", img.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("no-store", img.Headers.CacheControl!.ToString());

        // What is stored about the browser: the page without its query, nothing the form could add.
        string ctx = await _f.ScalarAsync<string>("SELECT context::text FROM support_reports WHERE report_number = @n", ("n", number));
        Assert.Contains("\"page\": \"/dashboard/usbs\"", ctx); Assert.Contains("Chrome 131", ctx); Assert.DoesNotContain("x=1", ctx);
        Assert.Equal("important|new|sup_a", await _f.ScalarAsync<string>("SELECT urgency || '|' || status || '|' || owner_user_id FROM support_reports WHERE report_number = @n", ("n", number)));
        // The audit entry names the report, never its text.
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'SUPPORT_REPORT_CREATED' AND target = @n AND actor_user_id = 'sup_a'", ("n", number)));
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action LIKE 'SUPPORT_%' AND (details ILIKE '%showed an error%' OR new_value ILIKE '%Saving a USB%')"));
    }

    [Fact]
    public async Task The_same_form_sent_twice_makes_one_report_and_a_bad_form_makes_none()
    {
        var (b, csrf) = await SignedIn("sup_twice", "Admin");
        string rid = Guid.NewGuid().ToString();
        var fields = new[] { ("type", "FEEDBACK"), ("subject", "Twice"), ("description", "Sent with a double click."), ("urgency", "normal"), ("request_id", rid) };
        var first = await b.PostAsync("/dashboard/support/new", Form(csrf, fields));
        var second = await b.PostAsync("/dashboard/support/new", Form(csrf, fields));
        Assert.Equal(first.Headers.Location!.OriginalString.Split('?')[0], second.Headers.Location!.OriginalString.Split('?')[0]);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM support_reports WHERE owner_user_id = 'sup_twice'"));

        var bad = await b.PostAsync("/dashboard/support/new", Form(csrf, new[] { ("type", "BUG"), ("subject", "ab"), ("description", "too short a subject, kept in the form"), ("request_id", Guid.NewGuid().ToString()) }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        string again = await bad.Content.ReadAsStringAsync();
        Assert.Contains("The subject needs 3 to 120 characters.", again); Assert.Contains("too short a subject, kept in the form", again);
        var noType = await b.PostAsync("/dashboard/support/new", Form(csrf, new[] { ("type", "NOPE"), ("subject", "A subject"), ("description", "A long enough description.") }));
        Assert.Equal(HttpStatusCode.BadRequest, noType.StatusCode);
        var noCsrf = await b.PostAsync("/dashboard/support/new", Form("wrong", new[] { ("type", "BUG"), ("subject", "A subject"), ("description", "A long enough description.") }));
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        Assert.Equal(1L, await _f.ScalarAsync<long>("SELECT count(*) FROM support_reports WHERE owner_user_id = 'sup_twice'"));
    }

    [Fact]
    public async Task Someone_elses_report_and_image_do_not_exist_for_a_person_who_cannot_handle()
    {
        var (owner, ocsrf) = await SignedIn("sup_owner", "Technician", "VIEW");
        string number = await Report(owner, ocsrf, "Only mine", "BUG", ("images", "a.jpg", Jpeg));
        var id = await _f.ScalarAsync<Guid>("SELECT a.id FROM support_report_attachments a JOIN support_reports r ON r.id = a.report_id WHERE r.report_number = @n", ("n", number));
        var (other, csrf) = await SignedIn("sup_other", "Technician");

        var theirs = await other.GetAsync("/dashboard/support/" + number);
        var none = await other.GetAsync("/dashboard/support/HUB-REP-999999");
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode); Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        // the same answer, to the letter, as a number that was never given out
        Assert.Equal(Regex.Replace(await none.Content.ReadAsStringAsync(), "HUB-REP-[0-9]+", ""), Regex.Replace(await theirs.Content.ReadAsStringAsync(), "HUB-REP-[0-9]+", ""));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/dashboard/support/attachments/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/dashboard/support/attachments/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/dashboard/support/attachments/not-an-id")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/dashboard/support/all")).StatusCode);
        Assert.DoesNotContain("/dashboard/support/all", await other.GetStringAsync("/dashboard/support"));
        Assert.DoesNotContain(number, await other.GetStringAsync("/dashboard/support"));
        foreach (var (url, f) in new[] { ("/message", ("body", "let me in")), ("/reopen", ("reason", "let me in")), ("/manage", ("status", "closed")) })
            Assert.Equal(HttpStatusCode.NotFound, (await Post(other, csrf, "/dashboard/support/" + number + url, f)).StatusCode);
        Assert.Equal("new", await _f.ScalarAsync<string>("SELECT status FROM support_reports WHERE report_number = @n", ("n", number)));
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM support_report_events e JOIN support_reports r ON r.id = e.report_id WHERE r.report_number = @n", ("n", number)));
        // the owner cannot handle their own report either
        Assert.Equal(HttpStatusCode.NotFound, (await Post(owner, ocsrf, "/dashboard/support/" + number + "/manage", ("status", "closed"))).StatusCode);
        // signed out: the sign-in page, for the page and the image alike
        var anon = Browser();
        Assert.Contains("/dashboard/login", (await anon.GetAsync("/dashboard/support/" + number)).Headers.Location!.ToString());
        Assert.Contains("/dashboard/login", (await anon.GetAsync("/dashboard/support/attachments/" + id)).Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_handler_answers_notes_assigns_and_closes_and_the_reporter_sees_only_what_is_for_them()
    {
        var (owner, ocsrf) = await SignedIn("sup_rep", "Technician", "VIEW");
        string number = await Report(owner, ocsrf, "Printer label is cut off");
        var (boss, csrf) = await SignedIn("sup_boss", "Super Admin");
        string url = "/dashboard/support/" + number;

        string all = await boss.GetStringAsync("/dashboard/support/all");
        Assert.Contains(number, all); Assert.Contains("Person sup_rep", all);
        Assert.Contains(number, await boss.GetStringAsync("/dashboard/support/all?q=label&status=all"));
        Assert.DoesNotContain(number, await boss.GetStringAsync("/dashboard/support/all?status=closed"));
        Assert.DoesNotContain(number, await boss.GetStringAsync("/dashboard/support"));   // "My reports" is the handler's own

        Assert.Equal("Your message was added.", Message(await Post(boss, csrf, url + "/message", ("body", "We are looking at it."), ("kind", "update"))));
        Assert.Equal("The internal note was added.", Message(await Post(boss, csrf, url + "/message", ("body", "SECRET-NOTE probably the driver"), ("kind", "note"))));
        Assert.Equal("Saved.", Message(await Post(boss, csrf, url + "/manage", ("status", "investigating"), ("priority", "high"), ("assignee", "sup_boss"))));
        // an assignee who cannot handle reports is refused whatever the form sent
        Assert.Equal("That person cannot handle reports.", Message(await Post(boss, csrf, url + "/manage", ("status", "investigating"), ("priority", "high"), ("assignee", "sup_rep"))));
        // an internal note cannot carry an image, because images are shown to the reporter
        Assert.Contains("cannot be part of an internal note", Message(await boss.PostAsync(url + "/message", Form(csrf, new[] { ("body", "x"), ("kind", "note") }, ("image", "n.png", Png)))));

        string handlerView = await boss.GetStringAsync(url);
        Assert.Contains("SECRET-NOTE", handlerView); Assert.Contains("set the priority to <b>High</b>", handlerView); Assert.Contains("assigned the report to <b>Person sup_boss</b>", handlerView);
        Assert.Contains("Chrome 131", handlerView);

        Assert.Contains("Updated", await owner.GetStringAsync("/dashboard/support"));
        string reporterView = await owner.GetStringAsync(url);
        Assert.Contains("We are looking at it.", reporterView); Assert.Contains("set the status to <b>Investigating</b>", reporterView);
        foreach (string hidden in new[] { "SECRET-NOTE", "internal note", "set the priority", "assigned the report", "name=\"assignee\"", "/manage", "Chrome 131" }) Assert.DoesNotContain(hidden, reporterView);
        Assert.DoesNotContain("<span class=\"pill warn\">Updated</span>", await owner.GetStringAsync("/dashboard/support"));   // opened: no longer new to them

        // the reporter comments; only a resolved report can be reopened by them, and only with a reason
        Assert.Equal("Your message was added.", Message(await Post(owner, ocsrf, url + "/message", ("body", "It is the Zebra printer."), ("kind", "note"))));
        Assert.Equal("comment|public", await _f.ScalarAsync<string>("SELECT kind || '|' || visibility FROM support_report_events WHERE body = 'It is the Zebra printer.'"));
        Assert.Equal("Only a resolved report can be reopened.", Message(await Post(owner, ocsrf, url + "/reopen", ("reason", "still there"))));
        // status rules for the handler
        Assert.Contains("cannot become Reopened", Message(await Post(boss, csrf, url + "/manage", ("status", "reopened"), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Contains("needs the number of the original", Message(await Post(boss, csrf, url + "/manage", ("status", "duplicate"), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Equal("There is no report HUB-REP-999999.", Message(await Post(boss, csrf, url + "/manage", ("status", "duplicate"), ("duplicate_of", "HUB-REP-999999"), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Equal("A report cannot be a duplicate of itself.", Message(await Post(boss, csrf, url + "/manage", ("status", "duplicate"), ("duplicate_of", number), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Equal("investigating", await _f.ScalarAsync<string>("SELECT status FROM support_reports WHERE report_number = @n", ("n", number)));

        Assert.Equal("Saved.", Message(await Post(boss, csrf, url + "/manage", ("status", "resolved"), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Contains("Still happening?", await owner.GetStringAsync(url));
        Assert.Contains("Say what is still happening", Message(await Post(owner, ocsrf, url + "/reopen", ("reason", " "))));
        Assert.Equal("The report was reopened.", Message(await Post(owner, ocsrf, url + "/reopen", ("reason", "Still cut off today."))));
        Assert.Equal("reopened", await _f.ScalarAsync<string>("SELECT status FROM support_reports WHERE report_number = @n", ("n", number)));

        // a duplicate of a real report; then closed: the reporter can no longer comment
        string original = await Report(owner, ocsrf, "The original");
        Assert.Equal("Saved.", Message(await Post(boss, csrf, url + "/manage", ("status", "duplicate"), ("duplicate_of", original), ("priority", "high"), ("assignee", "sup_boss"))));
        Assert.Equal(original, await _f.ScalarAsync<string>("SELECT duplicate_of FROM support_reports WHERE report_number = @n", ("n", number)));
        var refused = await Post(owner, ocsrf, url + "/message", ("body", "one more thing"));
        Assert.Contains("ok=0", refused.Headers.Location!.OriginalString); Assert.Contains("This report is finished", Message(refused));
        Assert.DoesNotContain("name=\"body\"", await owner.GetStringAsync(url));
        Assert.Equal("Saved.", Message(await Post(boss, csrf, url + "/manage", ("status", "reopened"), ("priority", ""), ("assignee", ""))));
        Assert.Equal("reopened||", await _f.ScalarAsync<string>("SELECT status || '|' || coalesce(duplicate_of, '') || '|' || coalesce(priority, '') FROM support_reports WHERE report_number = @n", ("n", number)));
        Assert.True(await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action = 'SUPPORT_REPORT_STATUS' AND target = @n", ("n", number)) >= 5);
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM audit_logs WHERE action LIKE 'SUPPORT_%' AND (details ILIKE '%SECRET-NOTE%' OR new_value ILIKE '%SECRET-NOTE%' OR old_value ILIKE '%SECRET-NOTE%')"));
    }

    [Fact]
    public async Task Only_real_images_of_the_allowed_size_and_number_are_kept()
    {
        var (b, csrf) = await SignedIn("sup_img", "Admin");
        (string, string)[] fields() => new[] { ("type", "BUG"), ("subject", "With files"), ("description", "A long enough description."), ("request_id", Guid.NewGuid().ToString()) };
        var svg = await b.PostAsync("/dashboard/support/new", Form(csrf, fields(), ("images", "x.png", System.Text.Encoding.ASCII.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"))));
        Assert.Equal(HttpStatusCode.BadRequest, svg.StatusCode); Assert.Contains("Only PNG, JPEG and WebP images", await svg.Content.ReadAsStringAsync());
        var big = new byte[Support.MaxAttachmentBytes + 1]; Array.Copy(Png, big, Png.Length);
        var tooBig = await b.PostAsync("/dashboard/support/new", Form(csrf, fields(), ("images", "big.png", big)));
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode); Assert.Contains("at most 4 MB", await tooBig.Content.ReadAsStringAsync());
        var six = await b.PostAsync("/dashboard/support/new", Form(csrf, fields(), Enumerable.Range(1, 6).Select(i => ("images", i + ".png", Png)).ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, six.StatusCode); Assert.Contains("at most 5 images", await six.Content.ReadAsStringAsync());
        Assert.Equal(0L, await _f.ScalarAsync<long>("SELECT count(*) FROM support_reports WHERE owner_user_id = 'sup_img'"));

        string number = await Report(b, csrf, "Five images", "BUG", Enumerable.Range(1, 5).Select(i => ("images", i + ".png", Png)).ToArray());
        Assert.Equal(5L, await _f.ScalarAsync<long>("SELECT count(*) FROM support_report_attachments a JOIN support_reports r ON r.id = a.report_id WHERE r.report_number = @n", ("n", number)));
        Assert.Contains("at most 5 images", Message(await b.PostAsync("/dashboard/support/" + number + "/message", Form(csrf, Array.Empty<(string, string)>(), ("image", "6.png", Png)))));
        string second = await Report(b, csrf, "Later image");
        Assert.Contains("Only PNG, JPEG and WebP", Message(await b.PostAsync("/dashboard/support/" + second + "/message", Form(csrf, Array.Empty<(string, string)>(), ("image", "x.jpg", new byte[64])))));
        Assert.Equal("The image was added.", Message(await b.PostAsync("/dashboard/support/" + second + "/message", Form(csrf, Array.Empty<(string, string)>(), ("image", "..\\..\\evil<name>.jpg", Jpeg)))));
        Assert.Equal("evilname.jpg|image/jpeg", await _f.ScalarAsync<string>("SELECT a.file_name || '|' || a.mime_type FROM support_report_attachments a JOIN support_reports r ON r.id = a.report_id WHERE r.report_number = @n", ("n", second)));
        Assert.Contains("Write a message or choose an image.", Message(await Post(b, csrf, "/dashboard/support/" + second + "/message", ("body", "  "))));
        // The database refuses what the checks would: a wrong type, a size that does not match.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync(
            "INSERT INTO support_report_attachments (report_id, mime_type, file_size, sha256, uploaded_by, uploaded_by_name, content) SELECT id, 'image/svg+xml', 3, repeat('a', 64), 'x', 'x', '\\x010203'::bytea FROM support_reports LIMIT 1"));
    }

    [Fact]
    public async Task A_role_with_only_downloads_can_report_and_still_opens_nothing_else()
    {
        var (b, csrf) = await SignedIn("sup_ecom", "E-Commerce Specialist", "DOWNLOADS");
        string page = await b.GetStringAsync("/dashboard/support");
        Assert.Contains("Help &amp; Support", page); Assert.Contains("href=\"/dashboard/support\"", page);   // already there: no page to name
        Assert.DoesNotContain("href=\"/dashboard/usbs\"", page); Assert.DoesNotContain("/dashboard/support/all", page); Assert.DoesNotContain("topsearch", page);
        string number = await Report(b, csrf, "The download does not start", "USB", ("images", "s.png", Png));
        Assert.Contains("The download does not start", await b.GetStringAsync("/dashboard/support/" + number));
        Assert.Equal("Your message was added.", Message(await Post(b, csrf, "/dashboard/support/" + number + "/message", ("body", "It says blocked."))));
        foreach (string url in new[] { "/dashboard/usbs", "/dashboard/employees", "/dashboard/audit", "/dashboard/support/all", "/dashboard/access" })
            Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(b, csrf, "/dashboard/employees", ("name", "x"))).StatusCode);
        // a view-only role keeps its send buttons on these pages
        var (v, _) = await SignedIn("sup_view", "QC Inspector", "VIEW");
        string viewer = await v.GetStringAsync("/dashboard/support/new");
        Assert.Contains("data-access=\"view\"", viewer); Assert.Contains("Send report", viewer);
        // the sidebar link says which page the person was on, for the report
        Assert.Contains("href=\"/dashboard/support?at=%2Fdashboard%2Fusbs\"", await v.GetStringAsync("/dashboard/usbs"));
    }

    [Fact]
    public async Task Sending_too_much_in_a_short_time_is_refused()
    {
        var (b, csrf) = await SignedIn("sup_fast", "Admin");
        string number = null;
        for (int i = 0; i < Support.ReportsPerWindow; i++) number = await Report(b, csrf, "Report " + i);
        var over = await b.PostAsync("/dashboard/support/new", Form(csrf, new[] { ("type", "BUG"), ("subject", "One too many"), ("description", "A long enough description."), ("request_id", Guid.NewGuid().ToString()) }));
        Assert.Equal((HttpStatusCode)429, over.StatusCode);
        Assert.Contains("many reports in a short time", await over.Content.ReadAsStringAsync());
        Assert.Equal((long)Support.ReportsPerWindow, await _f.ScalarAsync<long>("SELECT count(*) FROM support_reports WHERE owner_user_id = 'sup_fast'"));

        // messages: the 61st within ten minutes is refused (the earlier ones are written straight into the timeline here)
        await _f.ExecAsync(@"INSERT INTO support_report_events (report_id, actor_user_id, actor_name, kind, visibility, body)
                             SELECT id, 'sup_fast', 'Person sup_fast', 'update', 'public', 'm' FROM support_reports, generate_series(1, @n) WHERE report_number = @r", ("n", Support.MessagesPerWindow), ("r", number));
        var msg = await Post(b, csrf, "/dashboard/support/" + number + "/message", ("body", "one more"), ("kind", "update"));
        Assert.Contains("ok=0", msg.Headers.Location!.OriginalString); Assert.Contains("many messages in a short time", Message(msg));
        // another person is not affected
        var (c, ccsrf) = await SignedIn("sup_slow", "Admin");
        await Report(c, ccsrf, "Mine goes through");
    }

    [Fact]
    public async Task The_timeline_is_only_ever_added_to()
    {
        var (b, csrf) = await SignedIn("sup_hist", "Admin");
        string number = await Report(b, csrf, "History stays");
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync(
            "UPDATE support_report_events SET body = 'rewritten' WHERE report_id = (SELECT id FROM support_reports WHERE report_number = @n)", ("n", number)));
        Assert.Contains("append-only", ex.MessageText);
        // a note is internal by a rule of the table itself
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync(
            "INSERT INTO support_report_events (report_id, actor_user_id, actor_name, kind, visibility) SELECT id, 'x', 'x', 'note', 'public' FROM support_reports WHERE report_number = @n", ("n", number)));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => _f.ExecAsync("UPDATE support_reports SET status = 'duplicate' WHERE report_number = @n", ("n", number)));
    }

    /// <summary>A Hub mailer with SMTP set up (nothing is sent here: these tests look at the queue).</summary>
    private static HubEmail Mailer(bool smtp = true)
    {
        var settings = new Dictionary<string, string> { ["Hub:PublicBaseUrl"] = "https://hub.test" };
        if (smtp) { settings["Smtp:Host"] = "127.0.0.1"; settings["Smtp:Port"] = "2525"; settings["Smtp:Secure"] = "none"; settings["Smtp:FromEmail"] = "hub@example.com"; }
        return new HubEmail(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
            AuthOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(settings).Build(), true));
    }

    private async Task<ServerUser> Person(string id, string role, string email)
    {
        await using var c = await _f.Db.OpenAsync();
        Assert.Null(await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = id, EmployeeNumber = id.ToUpperInvariant(), Name = "Person " + id, Role = role }, "test"));
        await _f.ExecAsync("INSERT INTO hub_accounts (user_id) VALUES (@u) ON CONFLICT DO NOTHING", ("u", id));
        if (email == null) await _f.ExecAsync("UPDATE hub_accounts SET email = NULL, email_verified_at = NULL WHERE user_id = @u", ("u", id));
        else await _f.ExecAsync("UPDATE hub_accounts SET email = @e, email_verified_at = now() WHERE user_id = @u", ("u", id), ("e", email));
        return await ServerUser.LoadAsync(c, id);
    }

    [Fact]
    public async Task A_new_report_is_emailed_to_the_handlers_and_to_nobody_else()
    {
        await _f.ExecAsync("DELETE FROM hub_role_access WHERE role_code IN ('Admin', 'Technician')");
        await _f.ExecAsync("INSERT INTO hub_role_access (role_code, access_code) VALUES ('Admin', 'VIEW'), ('Admin', 'MANAGE'), ('Technician', 'VIEW'), ('Technician', 'MANAGE')");
        await _f.ExecAsync("UPDATE hub_accounts SET email = NULL, email_verified_at = NULL");
        var reporter = await Person("mail_rep", "Technician", "mail_rep@example.com");     // not an administrator role: MANAGE gives nothing
        var handler = await Person("mail_adm", "Admin", "mail_adm@example.com");
        await Person("mail_adm2", "Admin", "mail_adm2@example.com");
        await Person("mail_none", "Admin", null);                                           // no confirmed address
        await Person("mail_tech", "Technician", "mail_tech@example.com");                   // cannot handle reports
        await Person("mail_off", "Admin", "mail_off@example.com");
        await _f.ExecAsync("UPDATE users SET active = false WHERE user_id = 'mail_off'");
        var mail = Mailer();
        var request = Guid.NewGuid();

        Support.Outcome made;
        await using (var c = await _f.Db.OpenAsync())
            made = await Support.CreateAsync(c, reporter, "BUG", "Label prints <blank>", "First line.\n" + new string('x', 900), "blocking", null, request, Array.Empty<Support.Upload>(), mail);
        Assert.Equal(201, made.Status);
        var queued = await _f.RowsAsync("SELECT recipient, user_id, kind, subject, status, body_protected FROM email_messages WHERE kind = 'SUPPORT_REPORT' AND subject LIKE '%' || @n || '%' ORDER BY recipient", ("n", made.Number));
        Assert.Equal(new[] { "mail_adm2@example.com", "mail_adm@example.com" }, queued.Select(q => (string)q["recipient"]).ToArray());
        Assert.All(queued, q => { Assert.Equal("QUEUED", (string)q["status"]); Assert.Equal("[Blocking] " + made.Number + ": Label prints <blank>", (string)q["subject"]); });
        var (text, html) = mail.Open((string)queued.Single(q => (string)q["user_id"] == "mail_adm")["body_protected"]);
        Assert.Contains("Hello Person mail_adm,", text); Assert.Contains("Person mail_rep sent a new Help & Support report.", text);
        Assert.Contains("About: Bug report · Urgency: Blocking my work", text);
        Assert.Contains("https://hub.test/dashboard/support/" + made.Number, text);
        Assert.Contains("First line.", text); Assert.DoesNotContain(new string('x', 700), text);            // only the start of a long description
        Assert.Contains("Label prints &lt;blank&gt;", html); Assert.DoesNotContain("<blank>", html);

        // the same form sent again: the same report, no second email
        await using (var c = await _f.Db.OpenAsync())
            Assert.Equal(made.Number, (await Support.CreateAsync(c, reporter, "BUG", "Label prints <blank>", "First line again, long enough.", "blocking", null, request, Array.Empty<Support.Upload>(), mail)).Number);
        Assert.Equal(2L, await _f.ScalarAsync<long>("SELECT count(*) FROM email_messages WHERE kind = 'SUPPORT_REPORT' AND subject LIKE '%' || @n || '%'", ("n", made.Number)));

        // a handler's own report goes to the other handlers only
        await using (var c = await _f.Db.OpenAsync())
            made = await Support.CreateAsync(c, handler, "FEATURE_REQUEST", "An export button", "It would help to export the list.", "normal", null, null, Array.Empty<Support.Upload>(), mail);
        Assert.Equal(new[] { "mail_adm2@example.com" }, (await _f.RowsAsync("SELECT recipient, subject FROM email_messages WHERE subject = @s", ("s", made.Number + ": An export button"))).Select(q => (string)q["recipient"]).ToArray());

        // a report that is refused queues nothing; without SMTP nothing is queued and the report is still made
        long before = await _f.ScalarAsync<long>("SELECT count(*) FROM email_messages");
        await using (var c = await _f.Db.OpenAsync())
        {
            Assert.Equal(400, (await Support.CreateAsync(c, reporter, "BUG", "x", "too short", "normal", null, null, Array.Empty<Support.Upload>(), mail)).Status);
            Assert.Equal(201, (await Support.CreateAsync(c, reporter, "BUG", "Email is not set up", "The report is still saved.", "normal", null, null, Array.Empty<Support.Upload>(), Mailer(smtp: false))).Status);
            Assert.Equal(201, (await Support.CreateAsync(c, reporter, "BUG", "No mailer at all", "The report is still saved.", "normal", null, null, Array.Empty<Support.Upload>())).Status);
        }
        Assert.Equal(before, await _f.ScalarAsync<long>("SELECT count(*) FROM email_messages"));
    }
}
