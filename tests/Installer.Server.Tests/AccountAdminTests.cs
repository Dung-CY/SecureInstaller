using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class AccountAdminTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;

    public AccountAdminTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "cen", false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    Task<HttpResponseMessage> Login(string user, string pw, string machineId = "M-1") =>
        _f.CreateClient().PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC-" + machineId, machineId));

    async Task<HttpClient> As(string user, string pw)
    {
        var r = await Login(user, pw, "M-" + user);
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    void Units(params string[] units)
    {
        var key = CatalogSigner.NewKeyPair();
        var full = Catalog.Empty() with { Version = 1, Units = units.ToList() };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, Guid.NewGuid()), key.PrivatePkcs8);
        Assert.Equal(PushResult.Ok, _f.Services.GetRequiredService<ServerVault>().Push(new(json, sig, Convert.ToBase64String(key.PublicSpki), full)));
    }

    async Task<AccountInfo[]> List(HttpClient admin) => (await admin.GetFromJsonAsync<AccountInfo[]>("/api/admin/accounts"))!;

    [Fact]
    public async Task Admin_login_returns_its_wrapped_key_and_centre_gets_none()
    {
        var admin = await As("admin", "adm");
        Assert.Null((await (await Login("admin", "adm", "M-admin")).Content.ReadFromJsonAsync<LoginResponse>())!.WrappedSigningKeyB64);

        var key = new byte[] { 1, 2, 3, 4 };
        var salt = KeyDerivation.NewSalt();
        var wrapped = Convert.ToBase64String(KeyWrap.Wrap(key, KeyDerivation.DeriveKek("adm", salt)));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/admin/accounts/admin/signing-key", new SigningKeyPush(wrapped, Convert.ToBase64String(salt)))).StatusCode);
        // Only an Admin account holds a key; bad input is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/accounts/centre/signing-key", new SigningKeyPush(wrapped, Convert.ToBase64String(salt)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/admin/accounts/admin/signing-key", new SigningKeyPush("không phải base64", ""))).StatusCode);

        var r = (await (await Login("admin", "adm", "M-admin")).Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Equal(wrapped, r.WrappedSigningKeyB64);
        Assert.Equal(key, KeyWrap.Unwrap(Convert.FromBase64String(r.WrappedSigningKeyB64!), KeyDerivation.DeriveKek("adm", Convert.FromBase64String(r.SigningSaltB64!))));
        Assert.True((await List(admin)).Single(a => a.Username == "admin").HasSigningKey);

        var c = (await (await Login("centre", "cen")).Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Null(c.WrappedSigningKeyB64);
        Assert.Null(c.SigningSaltB64);
    }

    [Fact]
    public async Task Bulk_unit_accounts_get_the_shared_password_must_change_and_skip_existing_names()
    {
        Units("LamThao", "UBND", "Hạ Hòa");
        _f.Services.GetRequiredService<Accounts>().Create("ubnd", AccountRole.Centre, null, "old", false);
        var admin = await As("admin", "adm");

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts/units", new UnitAccountsRequest(""))).StatusCode);
        var r = await admin.PostAsJsonAsync("/api/admin/accounts/units", new UnitAccountsRequest("chung-1"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(new[] { "LamThao", "Hạ Hòa" }, (await r.Content.ReadFromJsonAsync<UnitAccountsResult>())!.Created);

        foreach (var u in new[] { "LamThao", "Hạ Hòa" })
        {
            var l = (await (await Login(u, "chung-1")).Content.ReadFromJsonAsync<LoginResponse>())!;
            Assert.Equal(AccountRole.Unit, l.Role);
            Assert.Equal(u, l.Unit);
            Assert.True(l.MustChangePassword);
        }
        Assert.Equal(HttpStatusCode.OK, (await Login("ubnd", "old")).StatusCode);   // untouched
        var again = await admin.PostAsJsonAsync("/api/admin/accounts/units", new UnitAccountsRequest("khac"));
        Assert.Empty((await again.Content.ReadFromJsonAsync<UnitAccountsResult>())!.Created);
    }

    [Fact]
    public async Task Unit_account_needs_a_listed_unit()
    {
        Units("LamThao");
        var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("x", AccountRole.Unit, "Khác", "p", true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("x", AccountRole.Unit, null, "p", true))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("x", AccountRole.Unit, "lamthao", "p", false))).StatusCode);
        var x = (await List(admin)).Single(a => a.Username == "x");
        Assert.Equal("LamThao", x.Unit);   // the list's spelling
        Assert.False(x.MustChange);
        // A reset password always has to be changed at the next login.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("x", AccountRole.Unit, "LamThao", "p2", false))).StatusCode);
        Assert.True((await List(admin)).Single(a => a.Username == "x").MustChange);
    }

    [Fact]
    public async Task A_second_admin_is_refused()
    {
        var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("admin2", AccountRole.Admin, null, "p", true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("centre", AccountRole.Admin, null, "p", true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/accounts", new AccountPush("g", AccountRole.Guest, null, "p", true))).StatusCode);
        var all = await List(admin);
        Assert.Single(all, a => a.Role == AccountRole.Admin);
        Assert.Equal(AccountRole.Centre, all.Single(a => a.Username == "centre").Role);
        Assert.DoesNotContain(all, a => a.Username == "admin2");
    }

    [Fact]
    public async Task Release_frees_a_live_session_lock()
    {
        Assert.Equal(HttpStatusCode.OK, (await Login("centre", "cen", "M-A")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Login("centre", "cen", "M-B")).StatusCode);
        var admin = await As("admin", "adm");
        var s = (await List(admin)).Single(a => a.Username == "centre").Session;
        Assert.NotNull(s);
        Assert.Equal("PC-M-A", s!.Machine);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/api/admin/sessions/centre/release", null)).StatusCode);
        Assert.Null((await List(admin)).Single(a => a.Username == "centre").Session);
        Assert.Equal(HttpStatusCode.OK, (await Login("centre", "cen", "M-B")).StatusCode);
    }

    [Fact]
    public async Task Delete_removes_an_account_but_never_the_admin()
    {
        var admin = await As("admin", "adm");
        var centre = await As("centre", "cen");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync("/api/admin/accounts/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/admin/accounts/nobody")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/admin/accounts/CENTRE")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await centre.PostAsync("/api/heartbeat", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("centre", "cen")).StatusCode);
        Assert.DoesNotContain(await List(admin), a => a.Username == "centre");
    }

    [Fact]
    public async Task Guest_switch_turns_guest_login_on_and_off()
    {
        var admin = await As("admin", "adm");
        var guest = new GuestLoginRequest("PC", "M-g");
        Assert.False((await admin.GetFromJsonAsync<GuestSetting>("/api/admin/settings/guest"))!.Enabled);
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.CreateClient().PostAsJsonAsync("/api/login/guest", guest)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/admin/settings/guest", new GuestSetting(true))).StatusCode);
        Assert.True((await admin.GetFromJsonAsync<GuestSetting>("/api/admin/settings/guest"))!.Enabled);
        var g = await _f.CreateClient().PostAsJsonAsync("/api/login/guest", guest);
        Assert.Equal(HttpStatusCode.OK, g.StatusCode);
        var gc = _f.CreateClient();
        gc.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await g.Content.ReadFromJsonAsync<LoginResponse>())!.Token);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/admin/settings/guest", new GuestSetting(false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _f.CreateClient().PostAsJsonAsync("/api/login/guest", guest)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await gc.PostAsync("/api/heartbeat", null)).StatusCode);   // open guest sessions end too
    }

    public static TheoryData<string, string> AdminRoutes => new()
    {
        { "GET", "/api/admin/accounts" },
        { "POST", "/api/admin/accounts" },
        { "DELETE", "/api/admin/accounts/x" },
        { "POST", "/api/admin/accounts/units" },
        { "PUT", "/api/admin/accounts/admin/signing-key" },
        { "POST", "/api/admin/sessions/admin/release" },
        { "GET", "/api/admin/settings/guest" },
        { "PUT", "/api/admin/settings/guest" },
        { "GET", "/api/admin/logs" },
        { "DELETE", "/api/admin/blobs/x.pkg.enc" },
    };

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    public async Task Non_admin_gets_403_on_every_admin_route(string method, string url)
    {
        _f.Services.GetRequiredService<Accounts>().Create("lt", AccountRole.Unit, "LamThao", "u", false);
        foreach (var (user, pw) in new[] { ("centre", "cen"), ("lt", "u") })
        {
            var c = await As(user, pw);
            var req = new HttpRequestMessage(new HttpMethod(method), url);
            if (method is "POST" or "PUT") req.Content = JsonContent.Create(new { });
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(req)).StatusCode);
        }
    }
}
