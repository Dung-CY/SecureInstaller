using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Installer.Core;
using Installer.Core.Logging;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ImportTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    public ImportTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "c", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        using var c = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES('guest','1')";
        cmd.ExecuteNonQuery();
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> As(string user, string pw = "")
    {
        var anon = _f.CreateClient();
        var r = user == "guest"
            ? await anon.PostAsJsonAsync("/api/login/guest", new GuestLoginRequest("PC", "M-guest"))
            : await anon.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    static LogUpload Log(string id, string user) =>
        new(id, new LogEntry(T0, user, "PC", "S1", "Install", "p", "1", "Success", 0, null));

    static ScanBookEntry Scan(string user, string host = "PC") => new(T0, user, "LamThao", host, "Dell", "X", "S1", new() { "M1" }, new() { "D1" });

    static async Task<int> Accepted(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accepted").GetInt32();

    int Count(string sql)
    {
        using var c = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Only_the_admin_may_import()
    {
        foreach (var who in new[] { "centre", "lt", "guest" })
        {
            var c = await As(who, who == "centre" ? "c" : "lt");
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/admin/import/live")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/admin/import/logs", new[] { Log("1", "x") })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/admin/import/scanbook", new[] { Scan("x") })).StatusCode);
        }
    }

    [Fact]
    public async Task Imported_logs_keep_their_user_names_and_a_resend_adds_nothing()
    {
        var admin = await As("admin", "adm");
        var batch = new[] { Log("a", "old.user"), Log("b", "other") };
        Assert.Equal(2, await Accepted(await admin.PostAsJsonAsync("/api/admin/import/logs", batch)));
        Assert.Equal(0, await Accepted(await admin.PostAsJsonAsync("/api/admin/import/logs", batch)));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM logs WHERE username='old.user' AND json LIKE '%old.user%'"));
        // the ordinary route still stamps the session's user
        Assert.Equal(1, await Accepted(await admin.PostAsJsonAsync("/api/logs", new[] { Log("c", "forged") })));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM logs WHERE id='c' AND username='admin'"));
    }

    [Fact]
    public async Task Imported_scanbook_lines_keep_their_user()
    {
        var admin = await As("admin", "adm");
        Assert.Equal(2, await Accepted(await admin.PostAsJsonAsync("/api/admin/import/scanbook", new[] { Scan("old.user"), Scan("other", "PC2") })));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM scanbook WHERE username='old.user' AND json LIKE '%old.user%'"));
        var c = await As("centre", "c");
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/scanbook", Scan("forged"))).StatusCode);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM scanbook WHERE username='centre'"));
    }

    [Fact]
    public async Task Duplicate_rows_are_ignored()
    {
        var admin = await As("admin", "adm");
        await admin.PostAsJsonAsync("/api/scanbook", Scan("admin"));
        Assert.Equal(0, await Accepted(await admin.PostAsJsonAsync("/api/admin/import/scanbook", new[] { Scan("admin") })));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM scanbook"));

        var ign = new[] { new IgnoredDto("S1", T0) };
        await admin.PostAsJsonAsync("/api/machines/ignored", ign);
        await admin.PostAsJsonAsync("/api/machines/ignored", ign);
        var rem = new[] { new RemovedDto(T0, new SystemMachine("LamThao", "PC", "S1", "Dell")) };
        await admin.PostAsJsonAsync("/api/machines/removed", rem);
        await admin.PostAsJsonAsync("/api/machines/removed", rem);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM ignored"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM removed"));
        // a different row is still added
        await admin.PostAsJsonAsync("/api/machines/ignored", new[] { new IgnoredDto("S1", T0.AddDays(1)) });
        Assert.Equal(2, Count("SELECT COUNT(*) FROM ignored"));
    }

    [Fact]
    public async Task Live_counts_master_and_repairs_only()
    {
        var admin = await As("admin", "adm");
        await admin.PostAsJsonAsync("/api/admin/import/logs", new[] { Log("a", "u") });
        await admin.PostAsJsonAsync("/api/admin/import/scanbook", new[] { Scan("u") });
        var live = await admin.GetFromJsonAsync<JsonElement>("/api/admin/import/live");
        Assert.Equal(0, live.GetProperty("master").GetInt32());
        Assert.Equal(0, live.GetProperty("repairs").GetInt32());
        await admin.PutAsJsonAsync("/api/repairs/R1", new RepairRecord("R1", "LamThao", "PC", "S1", new DateTime(2026, 11, 1), "admin", "Hỏng", null, null, null, null));
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>("/api/admin/import/live")).GetProperty("repairs").GetInt32());
    }

    [Fact]
    public async Task Oversized_or_malformed_batches_are_refused()
    {
        var admin = await As("admin", "adm");
        var big = Enumerable.Range(0, 501).Select(i => Log("i" + i, "u")).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/import/logs", big)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/import/scanbook", Enumerable.Range(0, 501).Select(i => Scan("u", "H" + i)).ToArray())).StatusCode);
        var nul = new StringContent("[null]", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/import/logs", nul)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/import/logs", new[] { Log("z", " ") })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/import/logs", new[] { Log("z", new string('u', 129)) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/import/scanbook", new[] { Scan("") })).StatusCode);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM logs") + Count("SELECT COUNT(*) FROM scanbook"));
    }
}
