using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Logging;
using Installer.Core.Server;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class LogReadTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.FromHours(7));

    public LogReadTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("LamThao", AccountRole.Unit, "LamThao", "u", false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> As(string user, string pw)
    {
        var r = await _f.CreateClient().PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    static LogEntry Entry(int minutes, string action, string host, TimeSpan? offset = null) =>
        new(T0.AddMinutes(minutes).ToOffset(offset ?? T0.Offset), "", host, null, action, null, null, "ok", null, null,
            action == "scan" ? "{\"report\":" + minutes + "}" : null);

    static string Q(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("o"));

    [Fact]
    public async Task Logs_filter_page_and_scan_entries()
    {
        var unit = await As("LamThao", "u");
        var admin = await As("admin", "adm");
        // Minute 2 is sent in UTC: the order and the time range must still hold across offsets.
        await unit.PostAsJsonAsync("/api/logs", new[]
        {
            new LogUpload("1", Entry(0, "scan", "PC-A")),
            new LogUpload("2", Entry(1, "install", "PC-A")),
            new LogUpload("3", Entry(2, "scan", "PC-B", TimeSpan.Zero)),
            new LogUpload("4", Entry(3, "scan", "PC-A")),
        });
        await admin.PostAsJsonAsync("/api/logs", new[] { new LogUpload("5", Entry(4, "login", "PC-Z")) });

        var all = (await admin.GetFromJsonAsync<LogEntry[]>("/api/admin/logs"))!;
        Assert.Equal(new[] { "login", "scan", "scan", "install", "scan" }, all.Select(e => e.Action));

        var scans = (await admin.GetFromJsonAsync<LogEntry[]>("/api/admin/logs?action=scan"))!;
        Assert.Equal(new[] { "{\"report\":3}", "{\"report\":2}", "{\"report\":0}" }, scans.Select(e => e.ScanReportJson));
        Assert.All(scans, e => Assert.Equal("LamThao", e.Username));

        var page = (await admin.GetFromJsonAsync<LogEntry[]>("/api/admin/logs?action=scan&skip=1&take=1"))!;
        Assert.Equal("PC-B", Assert.Single(page).Hostname);

        var range = (await admin.GetFromJsonAsync<LogEntry[]>($"/api/admin/logs?from={Q(T0.AddMinutes(1))}&to={Q(T0.AddMinutes(2))}"))!;
        Assert.Equal(new[] { "scan", "install" }, range.Select(e => e.Action));

        Assert.Equal(new[] { "login" }, (await admin.GetFromJsonAsync<LogEntry[]>("/api/admin/logs?user=ADMIN"))!.Select(e => e.Action));
        Assert.Equal(3, (await admin.GetFromJsonAsync<LogEntry[]>("/api/admin/logs?host=pc-a"))!.Length);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/logs?take=1001")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/logs?take=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/logs?skip=-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await unit.GetAsync("/api/admin/logs")).StatusCode);
    }
}
