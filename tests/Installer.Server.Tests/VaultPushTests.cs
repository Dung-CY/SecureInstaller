using System.Security.Cryptography;
using System.Text;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class VaultPushTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly string _old, _srv;
    readonly WebApplicationFactory<Program> _f;
    readonly VaultSession _session;

    public VaultPushTests()
    {
        _old = Path.Combine(_base, "old"); _srv = Path.Combine(_base, "srv");
        VaultStore.Create(_old, "boss", "pw-boss");
        var admin = new VaultAdmin(VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow));
        admin.AddUser("bob", "pw-bob", UserRole.User);
        admin.AddUser("ann", "pw-ann", UserRole.User);
        var pkg = Path.Combine(_base, "pkg");
        Directory.CreateDirectory(Path.Combine(pkg, "installer")); Directory.CreateDirectory(Path.Combine(pkg, "docs"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"),
            """{ "id": "demo", "name": "Demo", "version": "1.0", "installer_type": "exe", "installer_file": "setup.exe", "silent_args": "/S" }""");
        File.WriteAllBytes(Path.Combine(pkg, "installer", "setup.exe"), Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray());
        File.WriteAllText(Path.Combine(pkg, "docs", "HuongDan.txt"), "huong dan");
        admin.AddPackage(pkg);
        Directory.CreateDirectory(Path.Combine(_old, "DuLieu", "demo", "sub"));
        File.WriteAllText(Path.Combine(_old, "DuLieu", "demo", "sub", "LamThao.xml"), "<x/>");
        _session = VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);

        _f = TestServer.Create(_srv);
        _f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_base, true); } catch { } }

    ServerClient Client() => new(_f.CreateDefaultClient());

    async Task<ServerClient> AdminClient()
    {
        var c = Client();
        await c.LoginAsync("sadmin", "sad", "PC", "M-a");
        return c;
    }

    static string Temp(PushReport rep, string user) => rep.Accounts.Single(a => a.User == user).TempPassword;

    Dictionary<string, string> Hashes() => Directory.GetFiles(_old, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public async Task Push_copies_packages_docs_data_and_accounts_and_a_centre_user_can_then_read_the_catalog()
    {
        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        Assert.Equal((1, 1, 1, 1), (rep.Packages, rep.Blobs, rep.Docs, rep.DataFiles));
        Assert.Equal(["ann", "bob"], rep.Accounts.Select(a => a.User).Order());
        Assert.True(File.Exists(Path.Combine(_srv, "DuLieu", "demo", "sub", "LamThao.xml")));

        using var bob = Client();
        var login = await bob.LoginAsync("bob", Temp(rep, "bob"), "PC", "M-b");
        Assert.True(login.MustChangePassword);
        Assert.Equal(AccountRole.Centre, login.Role);
        await bob.ChangePasswordAsync(Temp(rep, "bob"), "bob-moi");
        var cat = CatalogHeader.Open(await bob.GetCatalogAsync(), Convert.FromBase64String(_session.Store.Meta.SigningPublicKeyB64));
        Assert.Equal("demo", Assert.Single(cat.Packages).Id);
        Assert.Equal(_session.Catalog.Version, cat.Version);

        var e = cat.Packages[0];
        var name = Assert.Single(e.Docs);
        using var got = new MemoryStream();
        await bob.OpenDocAsync(e.Id, e.Version, name, got);
        var stored = _session.Catalog.Packages[0];
        Assert.Equal(File.ReadAllBytes(PackageBuilder.DocFileFor(stored, _old, name)), got.ToArray());
        var key = Convert.FromBase64String(await bob.GetDocsKeyAsync(e.Id, e.Version));
        Assert.Equal("huong dan", Encoding.UTF8.GetString(Installer.Core.Crypto.PackageCrypto.DecryptBytes(got.ToArray(), key)));
    }

    [Fact]
    public async Task Second_push_is_refused()
    {
        using var admin = await AdminClient();
        await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => VaultPush.RunAsync(_session, admin, null, default, null, "sad"));
        Assert.Equal(VaultPush.ServerNotEmpty, ex.Message);
    }

    [Fact]
    public async Task Old_vault_files_are_unchanged()
    {
        var before = Hashes();
        using var admin = await AdminClient();
        await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        Assert.Equal(before, Hashes());
    }

    [Fact]
    public async Task Each_migrated_account_gets_its_own_temporary_password()
    {
        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        Assert.Equal(2, rep.Accounts.Count);
        Assert.NotEqual(Temp(rep, "ann"), Temp(rep, "bob"));
        Assert.All(rep.Accounts, a => Assert.Equal(10, a.TempPassword.Length));
        using var ann = Client();
        await Assert.ThrowsAsync<BadCredentialsException>(() => ann.LoginAsync("ann", Temp(rep, "bob"), "PC", "M-x"));
    }

    [Fact]
    public async Task Passwords_are_handed_out_before_anything_is_uploaded_and_a_failed_save_stops_the_push()
    {
        using var admin = await AdminClient();
        IReadOnlyList<MigratedAccount>? saved = null;
        var rep = await VaultPush.RunAsync(_session, admin, null, default, serverAdminPassword: "sad", saveAccounts: a =>
        {
            Assert.False(admin.GetAdminStateAsync().Result.HasCatalog);   // nothing pushed yet
            saved = a;
        });
        Assert.Equal(rep.Accounts, saved);                                  // the saved passwords are the ones pushed
        using var ann = Client();
        Assert.True((await ann.LoginAsync("ann", Temp(rep, "ann"), "PC", "M-a")).MustChangePassword);
    }

    [Fact]
    public async Task A_failed_password_save_leaves_the_server_empty()
    {
        using var admin = await AdminClient();
        await Assert.ThrowsAsync<IOException>(() => VaultPush.RunAsync(_session, admin, null, default, _ => throw new IOException("đầy ổ"), "sad"));
        Assert.False((await admin.GetAdminStateAsync()).HasCatalog);
    }

    [Fact]
    public async Task A_must_change_session_is_refused_everywhere_but_password_until_it_changes_it()
    {
        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        using var bob = Client();
        await bob.LoginAsync("bob", Temp(rep, "bob"), "PC", "M-b");
        foreach (var url in new[] { "api/catalog", "api/packages/demo/1.0/key" })
        {
            var r = await bob.Http.GetAsync(url);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("\"must_change\"", await r.Content.ReadAsStringAsync());
        }
        var ex = await Assert.ThrowsAsync<Installer.Core.Errors.MustChangePasswordException>(() => bob.GetCatalogAsync());
        Assert.Equal(Installer.Core.Strings.MustChangePassword, ex.Message);
        await bob.HeartbeatAsync();
        await bob.ChangePasswordAsync(Temp(rep, "bob"), "bob-moi");
        Assert.Equal(System.Net.HttpStatusCode.OK, (await bob.Http.GetAsync("api/catalog")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await bob.Http.GetAsync("api/packages/demo/1.0/key")).StatusCode);
    }

    [Fact]
    public async Task Pushed_server_admin_can_unwrap_the_vault_signing_key_after_login()
    {
        using var admin = await AdminClient();
        await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        using var again = Client();
        var r = await again.LoginAsync("sadmin", "sad", "PC", "M-a");
        var pub = Convert.FromBase64String(_session.Store.Meta.SigningPublicKeyB64);
        Assert.Equal(_session.SigningPrivateKey, AdminKey.Unwrap(r.WrappedSigningKeyB64, r.SigningSaltB64, "sad", pub));
        Assert.Null(AdminKey.Unwrap(r.WrappedSigningKeyB64, r.SigningSaltB64, "sai", pub));
    }

    sealed class FailOnce(HttpMessageHandler inner, Func<HttpRequestMessage, bool> fails) : DelegatingHandler(inner)
    {
        bool _done;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (!_done && fails(r)) { _done = true; throw new HttpRequestException("mạng đứt"); }
            return base.SendAsync(r, ct);
        }
    }

    async Task<ServerClient> FailingAdmin(Func<HttpRequestMessage, bool> fails)
    {
        var c = new ServerClient(new HttpClient(new FailOnce(_f.Server.CreateHandler(), fails)) { BaseAddress = _f.Server.BaseAddress });
        await c.LoginAsync("sadmin", "sad", "PC", "M-a");
        return c;
    }

    [Fact]
    public async Task A_failed_key_upload_leaves_the_server_without_a_catalog_and_the_push_can_be_repeated()
    {
        using var broken = await FailingAdmin(r => r.RequestUri!.AbsolutePath.EndsWith("/signing-key"));
        await Assert.ThrowsAsync<ServerUnreachableException>(() => VaultPush.RunAsync(_session, broken, null, default, null, "sad"));
        Assert.False((await broken.GetAdminStateAsync()).HasCatalog);

        using var admin = await AdminClient();   // same sadmin, new session on the same machine
        var rep = await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        Assert.Equal(1, rep.Packages);
        Assert.True((await admin.GetAdminStateAsync()).HasCatalog);
    }

    [Fact]
    public async Task A_push_that_stops_after_the_accounts_can_be_repeated_and_the_new_passwords_win()
    {
        using var broken = await FailingAdmin(r => r.RequestUri!.AbsolutePath.Contains("/blobs/"));
        var first = new List<MigratedAccount>();
        await Assert.ThrowsAsync<ServerUnreachableException>(() => VaultPush.RunAsync(_session, broken, null, default, first.AddRange, "sad"));
        Assert.False((await broken.GetAdminStateAsync()).HasCatalog);
        Assert.Equal(2, (await broken.ListAccountsAsync()).Count(a => a.Role == AccountRole.Centre));

        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(_session, admin, null, default, null, "sad");
        using var bob = Client();
        await bob.LoginAsync("bob", Temp(rep, "bob"), "PC", "M-b");
        await Assert.ThrowsAsync<BadCredentialsException>(() => Client().LoginAsync("ann", first.Single(a => a.User == "ann").TempPassword, "PC", "M-x"));
    }

    [Fact]
    public async Task A_push_without_the_server_admin_password_is_refused_before_anything_happens()
    {
        using var admin = await AdminClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => VaultPush.RunAsync(_session, admin, null, default));
        Assert.Empty((await admin.ListAccountsAsync()).Where(a => a.Role == AccountRole.Centre));
    }

    [Fact]
    public async Task A_second_portable_admin_is_pushed_as_Centre()
    {
        new VaultAdmin(VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow)).AddUser("vice", "pw-vice", UserRole.Admin);
        var session = VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);
        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(session, admin, null, default, null, "sad");
        Assert.Equal(AccountRole.Centre, rep.Accounts.Single(a => a.User == "vice").Role);
        Assert.Equal(AccountRole.Centre, (await admin.ListAccountsAsync()).Single(a => a.Username == "vice").Role);
    }

    [Fact]
    public async Task An_old_account_named_like_the_server_admin_stops_the_push_before_anything_is_uploaded()
    {
        new VaultAdmin(VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow)).AddUser("SAdmin", "pw-x", UserRole.User);
        var session = VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);
        using var admin = await AdminClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => VaultPush.RunAsync(session, admin, null, default, null, "sad"));
        Assert.False((await admin.GetAdminStateAsync()).HasCatalog);
    }
}
