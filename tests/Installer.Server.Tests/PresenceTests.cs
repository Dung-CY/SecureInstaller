using System.Net;
using System.Net.Http.Json;
using Installer.Core;
using Installer.Core.Logging;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Machines;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public sealed class PresenceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly HttpClient _anon;

    public PresenceTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        _anon = _f.CreateClient();
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<ServerClient> As(string user, string pw)
    {
        var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync(user, pw, "PC", "M-" + user);
        return c;
    }

    static PresenceReport R(string ids, string host = "PC-1", params LogUpload[] logs) => new(host, "LamThao", ids, logs);
    static LogUpload Log(string action, string detail = "x") =>
        new(Guid.NewGuid().ToString("N"), new LogEntry(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero), "gia mao", "PC-1", "S1", action, null, null, "ok", null, detail));
    Task<HttpResponseMessage> Post(PresenceReport r) => _anon.PostAsJsonAsync("/api/presence", r);

    void Sql(string sql)
    {
        using var c = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task A_machine_counts_once_a_day_and_cloned_boards_stay_apart()
    {
        await Post(R("S1 | AA-BB-CC-00-00-01 | D1", "CU"));
        Assert.Equal(HttpStatusCode.NoContent, (await Post(R("S1 | AA-BB-CC-00-00-01 | D1", "MOI"))).StatusCode);
        await Post(R("S1 | AA-BB-CC-00-00-02 | D2"));   // same board serial, another machine
        Sql("INSERT INTO presence SELECT machine, date(day, '-1 day'), json FROM presence");
        Sql("INSERT INTO presence SELECT machine, date(max(day), '-40 day'), json FROM presence GROUP BY machine");
        using var admin = await As("admin", "adm");
        var rows = await admin.GetPresenceAsync();
        Assert.Equal(2, rows.Length);
        var one = rows.Single(r => r.Ids.Contains("00-01"));
        Assert.Equal(("MOI", "LamThao", 2), (one.Host, one.Unit, one.Days.Count));   // 40 days ago is outside the 30
        Assert.Equal(DateOnly.FromDateTime(DateTime.Today), one.Last);
    }

    [Fact]
    public async Task Only_the_centre_and_the_admin_read_it()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anon.GetAsync("/api/machines/presence")).StatusCode);
        using var unit = await As("lt", "lt");
        await Assert.ThrowsAnyAsync<Exception>(() => unit.GetPresenceAsync());
    }

    [Fact]
    public async Task Reports_are_written_as_the_background_user_and_other_actions_are_refused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(R("S1", "PC-1", Log("install")))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(R("S1", "PC-1", Log("driver-missing")))).StatusCode);
        using var admin = await As("admin", "adm");
        var e = Assert.Single(await admin.ReadLogsAsync(new LogQuery(Action: "driver-missing")));
        Assert.Equal(Strings.BackgroundUser, e.Username);
        Assert.Empty(await admin.ReadLogsAsync(new LogQuery(Action: "install")));
    }

    [Theory]
    [InlineData("", "S1")]
    [InlineData("PC", "")]
    [InlineData("PC", " |  | ")]
    public async Task A_report_without_a_name_or_an_identifier_is_refused(string host, string ids) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(R(ids, host))).StatusCode);

    [Fact]
    public async Task A_flood_of_invented_machines_stops_at_the_daily_limit()
    {
        var max = PresenceEndpoints.MaxPerDay;
        PresenceEndpoints.MaxPerDay = 2;
        try
        {
            await Post(R("S1")); await Post(R("S2"));
            Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(R("S3"))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Post(R("S1"))).StatusCode);   // one already counted today still gets through
        }
        finally { PresenceEndpoints.MaxPerDay = max; }
    }
}
