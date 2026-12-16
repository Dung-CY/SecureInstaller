using System.Net;
using System.Net.Http.Json;
using Installer.Core.Notices;
using Installer.Core.Server;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public sealed class NoticeEndpointsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly FakeClock _clock = new();
    readonly WebApplicationFactory<Program> _f;
    readonly HttpClient _anon;
    readonly DateOnly _today;

    public NoticeEndpointsTests()
    {
        _f = TestServer.Create(_dir).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(_clock)));
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        _anon = _f.CreateClient();
        _today = DateOnly.FromDateTime(_clock.GetLocalNow().Date);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<ServerClient> As(string user, string pw)
    {
        var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync(user, pw, "PC", "M-" + user);
        return c;
    }

    NoticeDraft D(int from = 0, int to = 0, params string[] units) =>
        new("Tiêu đề", "Nội dung", false, _today.AddDays(from), _today.AddDays(to), units.Length == 0 ? null : units.ToList());

    async Task<Notice> Send(ServerClient admin, NoticeDraft d) =>
        (await (await admin.Http.PostAsJsonAsync("/api/admin/notices", d)).Content.ReadFromJsonAsync<Notice>())!;

    async Task<Notice[]> Get(string unit, string ids = "S1", int days = 0) =>
        (await _anon.GetFromJsonAsync<Notice[]>($"/api/notices?unit={unit}&ids={ids}&days={days}"))!;

    [Fact]
    public async Task Unit_match_ignores_case()
    {
        using var admin = await As("admin", "adm");
        await Send(admin, D(0, 0, "LamThao"));
        Assert.Single(await Get("lamthao"));
        Assert.Empty(await Get("HoaBinh"));
        Assert.Empty(await Get(""));
    }

    [Fact]
    public async Task Only_active_dates_by_server_clock()
    {
        using var admin = await As("admin", "adm");
        await Send(admin, D(0, 0)); await Send(admin, D(-3, 0)); await Send(admin, D(0, 2));   // inclusive ends
        await Send(admin, D(1, 2)); await Send(admin, D(-5, -1));
        Assert.Equal(3, (await Get("x")).Length);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, (await Get("x")).Length);   // (0,0) and (-3,0) ended, (1,2) arrived
    }

    [Fact]
    public async Task Days_30_adds_recently_ended()
    {
        using var admin = await As("admin", "adm");
        await Send(admin, D(-20, -10)); await Send(admin, D(-60, -40)); await Send(admin, D(0, 1));
        Assert.Single(await Get("x"));
        Assert.Equal(2, (await Get("x", days: 30)).Length);
    }

    [Fact]
    public async Task All_units_when_units_empty()
    {
        using var admin = await As("admin", "adm");
        await Send(admin, D());
        var n = Assert.Single(await Get("Bat-ky"));
        Assert.Single(await Get(""));
        Assert.Equal("", n.SentBy);
    }

    [Fact]
    public async Task Received_and_read_count_machines_once()
    {
        using var admin = await As("admin", "adm");
        var n = await Send(admin, D());
        await Get("a", "S1"); await Get("a", "S1"); await Get("a", "S2");
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await _anon.PostAsJsonAsync("/api/notices/read", new NoticeRead("S1", [n.Id, "khong-co"]))).StatusCode);
        var row = Assert.Single((await admin.Http.GetFromJsonAsync<NoticeAdminRow[]>("/api/admin/notices"))!);
        Assert.Equal((2, 1, "admin"), (row.Received, row.Read, row.Notice.SentBy));
    }

    [Fact]
    public async Task Non_admin_cannot_send()
    {
        using var unit = await As("lt", "lt");
        Assert.Equal(HttpStatusCode.Forbidden, (await unit.Http.PostAsJsonAsync("/api/admin/notices", D())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anon.PostAsJsonAsync("/api/admin/notices", D())).StatusCode);
    }

    [Fact]
    public async Task Revoke_removes_notice_and_counts()
    {
        using var admin = await As("admin", "adm");
        var n = await Send(admin, D());
        await Get("a");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Http.DeleteAsync("/api/admin/notices/" + n.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Http.DeleteAsync("/api/admin/notices/" + n.Id)).StatusCode);
        Assert.Empty(await Get("a"));
        Assert.Empty((await admin.Http.GetFromJsonAsync<NoticeAdminRow[]>("/api/admin/notices"))!);
    }

    [Fact]
    public async Task Sending_drops_notices_ended_over_90_days_ago()
    {
        using var admin = await As("admin", "adm");
        await Send(admin, D(-200, -95)); await Send(admin, D());
        Assert.Single((await admin.Http.GetFromJsonAsync<NoticeAdminRow[]>("/api/admin/notices"))!);
    }

    [Fact]
    public async Task Bad_draft_is_400()
    {
        using var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Http.PostAsJsonAsync("/api/admin/notices", D() with { Title = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Http.PostAsJsonAsync("/api/admin/notices", D(2, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Http.PostAsJsonAsync("/api/admin/notices", D() with { Units = [new string('u', 501)] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _anon.GetAsync("/api/notices?unit=" + new string('u', 501) + "&ids=S1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _anon.GetAsync("/api/notices?unit=a&ids=")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _anon.PostAsJsonAsync("/api/notices/read", new NoticeRead("S1", Enumerable.Range(0, 51).Select(i => "N" + i).ToList()))).StatusCode);
    }
}
