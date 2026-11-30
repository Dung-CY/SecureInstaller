using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class AdminClientTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;

    public AdminClientTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "cen", false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<ServerClient> As(string user, string pw)
    {
        var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync(user, pw, "PC-" + user, "M-" + user);
        return c;
    }

    [Fact]
    public void Wrong_password_unwraps_nothing()
    {
        var (priv, pub) = Installer.Core.Crypto.CatalogSigner.NewKeyPair();
        var (w, salt) = AdminKey.Wrap(priv, "dung");
        Assert.Equal(priv, AdminKey.Unwrap(w, salt, "dung", pub));
        Assert.Null(AdminKey.Unwrap(w, salt, "sai", pub));
        Assert.Null(AdminKey.Unwrap(w, salt, "dung", Installer.Core.Crypto.CatalogSigner.NewKeyPair().PublicSpki));   // another vault's key
        Assert.Null(AdminKey.Unwrap(null, null, "dung", pub));
        Assert.Null(AdminKey.Unwrap("không phải base64", salt, "dung", pub));
    }

    [Fact]
    public async Task Admin_calls_round_trip()
    {
        using var admin = await As("admin", "adm");
        await admin.SaveAccountAsync(new AccountPush("bob", AccountRole.Centre, null, "pw", true));
        Assert.Contains(await admin.ListAccountsAsync(), a => a.Username == "bob" && a.Role == AccountRole.Centre);
        await admin.DeleteAccountAsync("bob");
        Assert.DoesNotContain(await admin.ListAccountsAsync(), a => a.Username == "bob");

        Assert.False(await admin.GetGuestAsync());
        await admin.SetGuestAsync(true);
        Assert.True(await admin.GetGuestAsync());

        var (priv, pub) = Installer.Core.Crypto.CatalogSigner.NewKeyPair();
        var (w, salt) = AdminKey.Wrap(priv, "adm");
        await admin.PutSigningKeyAsync("admin", w, salt);
        using (var again = await As("admin", "adm"))
            Assert.Equal(priv, AdminKey.Unwrap((await again.LoginAsync("admin", "adm", "PC-admin", "M-admin")).WrappedSigningKeyB64, salt, "adm", pub));

        Assert.Empty(await admin.CreateUnitAccountsAsync("pw"));   // no units listed yet

        using var centre = await As("centre", "cen");
        await admin.ReleaseSessionAsync("centre");
        Assert.Empty(await admin.ReadLogsAsync(new LogQuery(Action: "khong-co")));
        Assert.False(await admin.DeleteBlobAsync("khong-co.pkg.enc"));
    }

    [Fact]
    public async Task A_second_admin_is_refused()
    {
        using var admin = await As("admin", "adm");
        await Assert.ThrowsAsync<HttpRequestException>(() => admin.SaveAccountAsync(new AccountPush("boss2", AccountRole.Admin, null, "pw", true)));
    }

    [Fact]
    public async Task Every_admin_call_maps_403_to_UnauthorizedAccess()
    {
        using var c = await As("centre", "cen");
        var calls = new Func<Task>[]
        {
            () => c.ListAccountsAsync(),
            () => c.SaveAccountAsync(new AccountPush("x", AccountRole.Centre, null, "pw", true)),
            () => c.DeleteAccountAsync("x"),
            () => c.CreateUnitAccountsAsync("pw"),
            () => c.PutSigningKeyAsync("admin", "AA==", "AA=="),
            () => c.ReleaseSessionAsync("admin"),
            () => c.GetGuestAsync(),
            () => c.SetGuestAsync(true),
            () => c.ReadLogsAsync(new LogQuery()),
            () => c.DeleteBlobAsync("x.pkg.enc"),
        };
        foreach (var call in calls) await Assert.ThrowsAsync<UnauthorizedAccessException>(call);
    }
}
