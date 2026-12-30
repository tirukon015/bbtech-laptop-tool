using System.Net;
using BBTech.Api;
using BBTech.Api.Data;

/// <summary>Starts the real Hub on an empty test database, registers "BBTECH DIAG" and gives it a made-up ITMS connection, as an administrator would.</summary>
public static class HubCheck
{
    private sealed class Answer422 : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)422) { Content = new StringContent("{}"), RequestMessage = r });
    }

    public static async Task Main(string[] a)
    {
        string pg = a[0], url = a[1], itms = a[2], key = a[3];
        var hub = typeof(IntegrationStore).Assembly.EntryPoint!;
        _ = Task.Run(() => hub.Invoke(null, new object[] { new[] { "--urls", url, "--environment", "Development", "--ConnectionStrings:Postgres", pg, "--Itms:RelayWorker", "false", "--Integrations:Worker", "false", "--Itms:StatusWorker", "false" } }));
        using var http = new HttpClient();
        for (int n = 0; ; n++) { try { await http.GetAsync(url); break; } catch when (n < 60) { await Task.Delay(500); } }
        var db = new Database(pg);
        await using var c = await db.OpenAsync();
        async Task Exec(string sql) { await using var cmd = new Npgsql.NpgsqlCommand(sql, c); await cmd.ExecuteNonQueryAsync(); }
        await Exec("UPDATE platform_settings SET value = 'false' WHERE key = 'activation.require_computer_approval'");
        await AdminOps.UpsertUserAsync(c, new UserUpsertRequest { UserId = "boss", Name = "Boss", Role = "Super Admin" }, "test");
        var (_, admin) = await db.CreateWorkstationAsync("Admin console", isAdmin: true);
        var boss = new ServerUser { UserId = "boss", Name = "Boss", Role = "Super Admin", RoleIsAdmin = true, Active = true };
        void Ok(ApiReply r) { if (r.Status != 200) throw new Exception(BBTech.Core.Records.CanonicalJson.Write(r.Body)); }
        Ok(await IntegrationStore.RotateAsync(c, "itms", key, boss)); Ok(await IntegrationStore.SaveAsync(c, "itms", "https://itms.example.test", "test", false, boss));
        Ok(await IntegrationStore.TestAsync(c, "itms", new HttpClient(new Answer422()), boss)); Ok(await IntegrationStore.SetEnabledAsync(c, "itms", true, boss));
        await Exec("UPDATE integrations SET base_url = '" + itms + "' WHERE code = 'itms'"); // the mock has no certificate
        http.DefaultRequestHeaders.Add("X-BBTech-Api-Key", admin); http.DefaultRequestHeaders.Add("X-BBTech-Actor", "boss"); http.DefaultRequestHeaders.Add("X-BBTech-Computer", new string('a', 64));
        async Task<Dictionary<string, object>> Post(string path, string body)
        {
            var r = await http.PostAsync(url + path, new StringContent(body, System.Text.Encoding.UTF8, "application/json")); string t = await r.Content.ReadAsStringAsync();
            return r.IsSuccessStatusCode ? (Dictionary<string, object>)BBTech.Core.Records.CanonicalJson.Parse(t) : throw new Exception(path + " " + t);
        }
        string id = (string)(await Post("/v2/admin/usb", "{\"label\":\"BBTECH DIAG\",\"department\":\"Hardware\"}"))["registration_id"];
        Ok(await IntegrationStore.AssignAsync(c, id, "itms", boss));
        Console.WriteLine("CODE=" + (string)(await Post("/v2/admin/usb/" + id + "/enrollment", "{}"))["code"]);
        await Task.Delay(TimeSpan.FromMinutes(4));
    }
}
