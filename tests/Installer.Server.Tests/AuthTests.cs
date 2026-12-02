using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public sealed class FakeClock : TimeProvider
{
    DateTimeOffset _now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan t) => _now += t;
}

public class AuthTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly FakeClock _clock = new();
    readonly WebApplicationFactory<Program> _f;
    readonly HttpClient _http;

    public AuthTests()
    {
        _f = TestServer.Create(_dir).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(_clock)));
        _http = _f.CreateClient();
        var accounts = _f.Services.GetRequiredService<Accounts>();
        accounts.Create("LamThao", AccountRole.Unit, "LamThao", "mat-khau-1", mustChange: true);
        accounts.Create("admin", AccountRole.Admin, null, "adm", mustChange: false);
    }

    public void Dispose() { _http.Dispose(); _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    Task<HttpResponseMessage> Login(string user, string pw, string machineId) =>
        _http.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC-" + machineId, machineId));

    [Fact]
    public async Task Logging_out_one_window_keeps_the_other_window_of_the_same_machine()
    {
        var one = await Token("admin", "adm", "M1");
        var two = await Token("admin", "adm", "M1");
        await _http.SendAsync(Post("/api/logout", two));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Post("/api/heartbeat", two))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Post("/api/heartbeat", one))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Login("admin", "adm", "M2")).StatusCode);

        await _http.SendAsync(Post("/api/logout", one));     // the last window frees the account
        Assert.Equal(HttpStatusCode.OK, (await Login("admin", "adm", "M2")).StatusCode);
    }

    [Fact]
    public async Task A_crashed_windows_token_does_not_keep_the_lock_on_logout()
    {
        await Token("admin", "adm", "M1");                   // crashed: no more heartbeats
        _clock.Advance(Sessions.LockExpiry);
        var t = await Token("admin", "adm", "M1");
        await _http.SendAsync(Post("/api/logout", t));
        Assert.Equal(HttpStatusCode.OK, (await Login("admin", "adm", "M2")).StatusCode);
    }

    HttpRequestMessage Post(string url, string token, object? body = null) =>
        new(HttpMethod.Post, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) }, Content = body is null ? null : JsonContent.Create(body) };

    async Task<string> Token(string user, string pw, string machineId) =>
        (await (await Login(user, pw, machineId)).Content.ReadFromJsonAsync<LoginResponse>())!.Token;

    [Fact]
    public async Task Right_password_gives_a_token_and_role()
    {
        var r = await Login("lamthao", "mat-khau-1", "M-A");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = (await r.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.False(string.IsNullOrEmpty(body.Token));
        Assert.Equal(AccountRole.Unit, body.Role);
        Assert.Equal("LamThao", body.Unit);
        Assert.True(body.MustChangePassword);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Post("/api/heartbeat", body.Token))).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_that_machine_for_15_minutes_only()
    {
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login("LamThao", "sai", "M-B")).StatusCode);
        var fifth = await Login("LamThao", "sai", "M-B");
        Assert.Equal((HttpStatusCode)423, fifth.StatusCode);
        Assert.Equal("locked", (await fifth.Content.ReadFromJsonAsync<LoginRefusal>())!.Code);
        Assert.Equal((HttpStatusCode)423, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
        _clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
    }

    [Fact]
    public async Task Second_machine_is_refused_while_the_first_holds_the_lock_and_gets_in_after_3_minutes_without_heartbeat()
    {
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
        var busy = await Login("LamThao", "mat-khau-1", "M-B");
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("busy", (await busy.Content.ReadFromJsonAsync<LoginRefusal>())!.Code);
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
    }

    [Fact]
    public async Task Heartbeat_keeps_the_lock_and_logout_frees_it()
    {
        var t = await Token("LamThao", "mat-khau-1", "M-A");
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _http.SendAsync(Post("/api/heartbeat", t));
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Conflict, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Post("/api/logout", t))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
    }

    [Fact]
    public async Task Same_machine_can_log_in_again()
    {
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
    }

    [Fact]
    public async Task Guest_is_refused_when_off_and_never_locked_when_on()
    {
        var req = new GuestLoginRequest("PC-1", "M-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsJsonAsync("/api/login/guest", req)).StatusCode);
        using (var c = _f.Services.GetRequiredService<ServerDb>().Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES('guest','1')";
            cmd.ExecuteNonQuery();
        }
        var a = await _http.PostAsJsonAsync("/api/login/guest", req);
        var b = await _http.PostAsJsonAsync("/api/login/guest", new GuestLoginRequest("PC-2", "M-2"));
        Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        Assert.Equal(HttpStatusCode.OK, b.StatusCode);
        Assert.Equal(AccountRole.Guest, (await a.Content.ReadFromJsonAsync<LoginResponse>())!.Role);
    }

    [Fact]
    public async Task Expired_or_unknown_token_is_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Post("/api/heartbeat", "nope"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync("/api/heartbeat", null)).StatusCode);
        var t = await Token("LamThao", "mat-khau-1", "M-A");
        _clock.Advance(TimeSpan.FromHours(7));   // each request refreshes last_seen
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Post("/api/heartbeat", t))).StatusCode);
        _clock.Advance(TimeSpan.FromHours(7));
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Post("/api/heartbeat", t))).StatusCode);
        _clock.Advance(TimeSpan.FromHours(8));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Post("/api/heartbeat", t))).StatusCode);
    }

    [Fact]
    public async Task Machine_that_lost_the_lock_loses_its_token()
    {
        var a = await Token("LamThao", "mat-khau-1", "M-A");
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Post("/api/heartbeat", a))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Post("/api/password", a, new ChangePasswordRequest("x", "y")))).StatusCode);
    }

    [Fact]
    public async Task Parallel_wrong_passwords_still_count_every_attempt()
    {
        var all = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Login("LamThao", "sai", "M-B")));
        Assert.All(all, r => Assert.True(r.StatusCode is HttpStatusCode.Unauthorized or (HttpStatusCode)423));
        Assert.Equal((HttpStatusCode)423, (await Login("LamThao", "mat-khau-1", "M-B")).StatusCode);
    }

    [Fact]
    public async Task Password_change_needs_the_current_password_and_clears_must_change()
    {
        var t = await Token("LamThao", "mat-khau-1", "M-A");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _http.SendAsync(Post("/api/password", t, new ChangePasswordRequest("sai", "moi")))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await _http.SendAsync(Post("/api/password", t, new ChangePasswordRequest("mat-khau-1", "moi-2")))).StatusCode);
        await _http.SendAsync(Post("/api/logout", t));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
        var again = await Login("LamThao", "moi-2", "M-A");
        Assert.False((await again.Content.ReadFromJsonAsync<LoginResponse>())!.MustChangePassword);
    }

    [Fact]
    public async Task Empty_new_password_is_refused()
    {
        var t = await Token("LamThao", "mat-khau-1", "M-A");
        foreach (var next in new[] { "", "   " })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await _http.SendAsync(Post("/api/password", t, new ChangePasswordRequest("mat-khau-1", next)))).StatusCode);
        await _http.SendAsync(Post("/api/logout", t));
        Assert.Equal(HttpStatusCode.OK, (await Login("LamThao", "mat-khau-1", "M-A")).StatusCode);
    }
}
