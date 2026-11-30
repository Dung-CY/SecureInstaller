using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Installer.Core.Logging;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class LogTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;

    public LogTests()
    {
        _f = TestServer.Create(_dir);
        _f.Services.GetRequiredService<Accounts>().Create("LamThao", AccountRole.Unit, "LamThao", "mat-khau-1", mustChange: false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> LoggedIn()
    {
        var anon = _f.CreateClient();
        var r = await anon.PostAsJsonAsync("/api/login", new LoginRequest("LamThao", "mat-khau-1", "PC", "M-1"));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    static LogEntry Entry(string user) =>
        new(DateTimeOffset.Parse("2026-11-30T08:00:00+07:00"), user, "PC", null, "install", "shared", "1.0", "ok", 0, null);

    int Rows()
    {
        using var db = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM logs";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Same_batch_twice_is_stored_once()
    {
        var c = await LoggedIn();
        var batch = new[] { new LogUpload("id-1", Entry("LamThao")), new LogUpload("id-2", Entry("LamThao")) };

        var first = await c.PostAsJsonAsync("/api/logs", batch);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accepted").GetInt32());

        var second = await c.PostAsJsonAsync("/api/logs", batch);
        Assert.Equal(0, (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accepted").GetInt32());
        Assert.Equal(2, Rows());
    }

    [Fact]
    public async Task Username_comes_from_the_session()
    {
        var c = await LoggedIn();
        var r = await c.PostAsJsonAsync("/api/logs", new[] { new LogUpload("id-1", Entry("x")) });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        using var db = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT username FROM logs WHERE id = 'id-1'";
        Assert.Equal("LamThao", cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Empty_id_refuses_the_whole_batch()
    {
        var c = await LoggedIn();
        var r = await c.PostAsJsonAsync("/api/logs", new[] { new LogUpload("id-1", Entry("LamThao")), new LogUpload("", Entry("LamThao")) });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, Rows());
    }
}
