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

    Dictionary<string, string> Hashes() => Directory.GetFiles(_old, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public async Task Push_copies_packages_docs_data_and_accounts_and_a_centre_user_can_then_read_the_catalog()
    {
        using var admin = await AdminClient();
        var rep = await VaultPush.RunAsync(_session, admin, "tmp-pass", null, default);
        Assert.Equal(new PushReport(1, 1, 1, 1, 1), rep);
        Assert.True(File.Exists(Path.Combine(_srv, "DuLieu", "demo", "sub", "LamThao.xml")));

        using var bob = Client();
        var login = await bob.LoginAsync("bob", "tmp-pass", "PC", "M-b");
        Assert.True(login.MustChangePassword);
        Assert.Equal(AccountRole.Centre, login.Role);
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
        await VaultPush.RunAsync(_session, admin, "tmp-pass", null, default);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => VaultPush.RunAsync(_session, admin, "tmp-pass", null, default));
        Assert.Equal(VaultPush.ServerNotEmpty, ex.Message);
    }

    [Fact]
    public async Task Old_vault_files_are_unchanged()
    {
        var before = Hashes();
        using var admin = await AdminClient();
        await VaultPush.RunAsync(_session, admin, "tmp-pass", null, default);
        Assert.Equal(before, Hashes());
    }
}
