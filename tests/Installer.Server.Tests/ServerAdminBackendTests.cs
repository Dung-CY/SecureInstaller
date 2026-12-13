using System.IO.Compression;
using System.Net;
using Installer.Core;
using Installer.Core.Crypto;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ServerAdminBackendTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly string _srv;
    readonly WebApplicationFactory<Program> _f;
    readonly Guid _vaultId;
    readonly string _pubB64;
    readonly byte[] _setup = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();

    public ServerAdminBackendTests()
    {
        var old = Path.Combine(_base, "old");
        _srv = Path.Combine(_base, "srv");
        VaultStore.Create(old, "boss", "pw-boss");
        new VaultAdmin(VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow)).AddPackage(Source("demo", "1.0"));
        var session = VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);
        _vaultId = session.Store.Meta.VaultId;
        _pubB64 = session.Store.Meta.SigningPublicKeyB64;

        _f = TestServer.Create(_srv);
        _f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
        _f.Services.GetRequiredService<Accounts>().Create("centre", AccountRole.Centre, null, "cen", false);
        using var admin = new ServerClient(_f.CreateDefaultClient());
        admin.LoginAsync("sadmin", "sad", "PC", "M-a").GetAwaiter().GetResult();
        VaultPush.RunAsync(session, admin, null, default, null, "sad").GetAwaiter().GetResult();
        admin.LogoutAsync().GetAwaiter().GetResult();
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_base, true); } catch { } }

    byte[] Pub => Convert.FromBase64String(_pubB64);
    ServerVault Vault => _f.Services.GetRequiredService<ServerVault>();

    string Source(string id, string version)
    {
        var pkg = Path.Combine(_base, "src", id + "-" + version);
        Directory.CreateDirectory(Path.Combine(pkg, "installer")); Directory.CreateDirectory(Path.Combine(pkg, "docs"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"),
            $$"""{ "id": "{{id}}", "name": "Phần mềm {{id}}", "version": "{{version}}", "installer_type": "exe", "installer_file": "setup.exe", "silent_args": "/S", "docs": ["HuongDan.txt"] }""");
        File.WriteAllBytes(Path.Combine(pkg, "installer", "setup.exe"), _setup);
        File.WriteAllText(Path.Combine(pkg, "docs", "HuongDan.txt"), "huong dan " + version);
        return pkg;
    }

    async Task<(ServerAdminBackend B, ServerClient C)> Backend(params DelegatingHandler[] handlers)
    {
        var c = new ServerClient(_f.CreateDefaultClient(handlers));
        var login = await c.LoginAsync("sadmin", "sad", "PC", "M-a");
        var key = AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad", Pub);
        Assert.NotNull(key);
        return (new ServerAdminBackend(c, _vaultId, _pubB64, key!, null, () => TempWorkspace.Create(Path.Combine(_base, "work"), () => false)), c);
    }

    async Task<ServerClient> Centre()
    {
        var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync("centre", "cen", "PC-c", "M-c");
        return c;
    }

    Catalog Published(ServerClient c) => CatalogHeader.Open(c.GetCatalogAsync().GetAwaiter().GetResult(), Pub);

    /// <summary>Decrypts a published blob with the key the server hands out and returns the installer bytes. Never executed.</summary>
    static async Task<byte[]> InstallerOf(ServerClient c, PackageEntry e)
    {
        var key = Convert.FromBase64String(await c.GetKeyAsync(e.Id, e.Version));
        var blob = await c.Http.GetByteArrayAsync($"api/packages/{e.Id}/{e.Version}/blob");
        using var zip = new MemoryStream();
        PackageCrypto.Decrypt(new MemoryStream(blob), zip, key);
        using var za = new ZipArchive(new MemoryStream(zip.ToArray()));
        using var s = za.GetEntry("installer/setup.exe")!.Open();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    static async Task<string> DocOf(ServerClient c, PackageEntry e, string name)
    {
        var key = Convert.FromBase64String(await c.GetDocsKeyAsync(e.Id, e.Version));
        using var enc = new MemoryStream();
        await c.OpenDocAsync(e.Id, e.Version, name, enc);
        using var plain = new MemoryStream();
        PackageCrypto.Decrypt(new MemoryStream(enc.ToArray()), plain, key);
        return System.Text.Encoding.UTF8.GetString(plain.ToArray());
    }

    /// <summary>Records the page size of every log read and answers at most <paramref name="cap"/> lines.</summary>
    sealed class PageCap(int cap) : DelegatingHandler
    {
        public List<int> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (r.RequestUri!.AbsolutePath == "/api/admin/logs")
            {
                var u = r.RequestUri.ToString();
                var take = int.Parse(u[(u.IndexOf("take=") + 5)..]);
                Asked.Add(take);
                r.RequestUri = new Uri(u.Replace("take=" + take, "take=" + Math.Min(cap, take)));
            }
            return base.SendAsync(r, ct);
        }
    }

    enum Mode { Error500, DropBefore, DropAfter }

    /// <summary>Fails the requests <paramref name="match"/> picks, <paramref name="times"/> times (−1 = always): with 500, or by dropping
    /// the connection before the server sees the request or after it answered (reply lost).</summary>
    sealed class Fail(Func<HttpRequestMessage, bool> match, int times = -1, Mode mode = Mode.Error500) : DelegatingHandler
    {
        int _left = times;
        public int Hits;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (!match(r) || _left == 0) return await base.SendAsync(r, ct);
            if (_left > 0) _left--;
            Hits++;
            if (mode == Mode.Error500) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            if (mode == Mode.DropAfter) (await base.SendAsync(r, ct)).Dispose();
            throw new HttpRequestException("dropped");
        }
    }

    static bool PasswordPost(HttpRequestMessage r) => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/api/password");

    async Task<byte[]?> KeyAfterLogin(string password)
    {
        using var other = new ServerClient(_f.CreateDefaultClient());
        var login = await other.LoginAsync("sadmin", password, "PC", "M-a");
        return AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, password, Pub);
    }

    [Fact]
    public async Task Own_password_change_whose_reply_is_lost_still_rewraps_the_key()
    {
        var (b, c) = await Backend(new Fail(PasswordPost, times: 1, Mode.DropAfter));
        using var _ = c;
        b.ChangeOwnPassword("sad", "sad-moi");
        Assert.NotNull(await KeyAfterLogin("sad-moi"));
    }

    [Fact]
    public async Task Own_password_change_that_never_reached_the_server_changes_nothing()
    {
        var (b, c) = await Backend(new Fail(PasswordPost, times: 1, Mode.DropBefore));
        using var _ = c;
        Assert.Throws<ServerUnreachableException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.NotNull(await KeyAfterLogin("sad"));
    }

    [Fact]
    public async Task Same_version_repack_whose_push_fails_leaves_the_live_docs_readable()
    {
        var fail = new Fail(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/api/admin/catalog"), times: 1);
        var (b, c) = await Backend(fail);
        using var _ = c;
        var e = b.Catalog.Packages.Single();
        PackageDraft Draft(PackageEntry x) => new(x.Id, x.Name, x.Version, x.InstallerType, null, "/VERYSILENT", x.TargetDir, x.TimeoutSec, x.Detect,
            new(), new(), null, null, null, 600, new(), null, null, x.IconPngB64, x.Kind, null, null,
            new PackageEdit(x, new KeptFiles("setup.exe", null, ["HuongDan.txt"], null, null, null), true));
        TempWorkspace Ws() => TempWorkspace.Create(Path.Combine(_base, "work"), () => false);

        await Assert.ThrowsAnyAsync<Exception>(() => b.UpdatePackageFilesAsync(Draft(e), false, Ws));
        Assert.Equal(1, fail.Hits);
        using var centre = await Centre();
        var live = Assert.Single(Published(centre).Packages);
        Assert.Equal(e.BlobFile, live.BlobFile);
        Assert.Equal("huong dan 1.0", await DocOf(centre, live, "HuongDan.txt"));   // the old catalog's docs key still opens the live doc

        var u = await b.UpdatePackageFilesAsync(Draft(b.Catalog.Packages.Single()), false, Ws);
        Assert.Equal("huong dan 1.0", await DocOf(centre, Assert.Single(Published(centre).Packages), "HuongDan.txt"));
        Assert.False(Directory.Exists(Vault.DocsDir(e.BlobFile)));   // the old build's docs went with its blob
        Assert.True(Directory.Exists(Vault.DocsDir(u.BlobFile)));
    }

    [Fact]
    public async Task Set_signer_publishes_the_new_signer()
    {
        var (b, c) = await Backend();
        using var _ = c;
        Assert.Equal(1, b.SetSigner("demo", "CN=Hang Moi"));
        using var centre = await Centre();
        Assert.Equal("CN=Hang Moi", Assert.Single(Published(centre).Packages).Signer);
    }

    [Fact]
    public async Task Resetting_a_unit_account_password_keeps_it_a_unit_account()
    {
        var (b, c) = await Backend();
        using var _ = c;
        b.UpdateUnits(["LamThao"]);
        b.SaveUser("lt", AccountRole.Unit, "LamThao", "pw-1");
        b.SaveUser("lt", AccountRole.Unit, "LamThao", "pw-2");   // the users screen resends the role and unit with a reset
        var lt = b.Users().Single(u => u.Username == "lt");
        Assert.Equal((AccountRole.Unit, "LamThao"), (lt.Role, lt.Unit));
    }

    [Fact]
    public async Task Add_package_publishes_blob_and_signed_catalog_and_a_centre_client_can_install_it()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var v = b.Catalog.Version;
        var dir = b.DuLieuDir("demo2");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "LamThao.xml"), "<x/>");

        var added = b.AddPackage(Source("demo2", "1.0"));

        Assert.Equal(v + 1, b.Catalog.Version);
        Assert.True(File.Exists(Path.Combine(_srv, "DuLieu", "demo2", "sub", "LamThao.xml")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(dir)!));   // staged files go once published
        using var centre = await Centre();
        var cat = Published(centre);
        Assert.Equal(v + 1, cat.Version);
        var e = Assert.Single(cat.Packages, p => p.Id == "demo2");
        Assert.Equal(added.BlobFile, e.BlobFile);
        Assert.Equal(_setup, await InstallerOf(centre, e));
        Assert.Equal("huong dan 1.0", await DocOf(centre, e, "HuongDan.txt"));
        Assert.Contains(cat.Packages, p => p.Id == "demo");   // the other package keeps its key
        Assert.Equal(_setup, await InstallerOf(centre, cat.Packages.Single(p => p.Id == "demo")));
    }

    [Fact]
    public async Task Publishing_raises_the_catalog_floor_and_every_reread_is_checked_against_it()
    {
        var state = Path.Combine(_base, "state");
        Action? duringFetch = null;
        var (_, c) = await Backend(new Fail(r => { if (r.RequestUri!.AbsolutePath == "/api/catalog") duringFetch?.Invoke(); return false; }));
        using var _c = c;
        ClientState State() => ClientState.Load(Pub, state);
        var key = AdminKey.Unwrap((await c.LoginAsync("sadmin", "sad", "PC", "M-a")) is var l ? l.WrappedSigningKeyB64 : null, l.SigningSaltB64, "sad", Pub)!;
        ServerAdminBackend New() => new(c, _vaultId, _pubB64, (byte[])key.Clone(), null, () => TempWorkspace.Create(Path.Combine(_base, "work"), () => false),
            () => { var s = State(); return v => s.OpenCatalog(v); }, v => State().RaiseCatalog(v));

        var b = New();
        var v = b.Catalog.Version;
        Assert.Equal(v, State().CatalogVersion);
        b.UpdateUnits(["LamThao"]);
        b.UpdateUnits(["LamThao", "HoaBinh"]);                        // the admin's own publishes are no false alarm
        Assert.Equal(v + 2, State().CatalogVersion);
        Assert.Equal(v + 2, New().Catalog.Version);

        duringFetch = () => State().RaiseCatalog(v + 3);              // another window sees a newer catalog while this one is on its way
        Assert.Equal(v + 2, New().Catalog.Version);
        Assert.Equal(v + 3, State().CatalogVersion);
        duringFetch = null;

        State().RaiseCatalog(v + 10);                                 // the server's data was restored from an older backup
        Assert.Throws<VaultTamperedException>(() => New().Catalog);
        Assert.Throws<VaultTamperedException>(() => New().UpdateUnits(["LamThao"]));
    }

    [Fact]
    public async Task Removing_a_version_deletes_its_unreferenced_blob_but_keep_old_keeps_it()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var v1 = b.Catalog.Packages.Single().BlobFile;
        var v2 = b.UpdatePackage("demo", Source("demo", "2.0"), keepOld: true).BlobFile;
        Assert.True(File.Exists(Vault.BlobPath(v1)));
        Assert.Equal(["1.0", "2.0"], b.Catalog.Packages.Select(p => p.Version).Order());

        b.RemovePackage("demo", "1.0");
        Assert.False(File.Exists(Vault.BlobPath(v1)));
        Assert.True(File.Exists(Vault.BlobPath(v2)));

        var v3 = b.UpdatePackage("demo", Source("demo", "3.0"), keepOld: false).BlobFile;
        Assert.False(File.Exists(Vault.BlobPath(v2)));
        Assert.True(File.Exists(Vault.BlobPath(v3)));
        using var centre = await Centre();
        Assert.Equal("3.0", Assert.Single(Published(centre).Packages).Version);
    }

    [Fact]
    public async Task Repack_downloads_the_stored_blob_and_docs_and_publishes_the_new_package()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var e = b.Catalog.Packages.Single();
        var draft = new PackageDraft(e.Id, e.Name, e.Version, e.InstallerType, null, "/VERYSILENT", e.TargetDir, e.TimeoutSec, e.Detect,
            new(), new(), null, null, null, 600, new(), null, null, e.IconPngB64, e.Kind, null, null,
            new PackageEdit(e, new KeptFiles("setup.exe", null, ["HuongDan.txt"], null, null, null), true));

        var u = await b.UpdatePackageFilesAsync(draft, false, () => TempWorkspace.Create(Path.Combine(_base, "work"), () => false));

        Assert.NotEqual(e.BlobFile, u.BlobFile);
        Assert.False(File.Exists(Vault.BlobPath(e.BlobFile)));
        using var centre = await Centre();
        var p = Assert.Single(Published(centre).Packages);
        Assert.Equal("/VERYSILENT", p.SilentArgs);
        Assert.Equal(_setup, await InstallerOf(centre, p));
        Assert.Equal("huong dan 1.0", await DocOf(centre, p, "HuongDan.txt"));
    }

    [Fact]
    public async Task A_failed_catalog_push_leaves_the_old_catalog_and_can_be_repeated()
    {
        var fail = new Fail(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/api/admin/catalog"), times: 1);
        var (b, c) = await Backend(fail);
        using var _ = c;
        var v = b.Catalog.Version;
        Assert.ThrowsAny<Exception>(() => b.AddPackage(Source("demo2", "1.0")));
        Assert.Equal(1, fail.Hits);
        using var centre = await Centre();
        Assert.Equal(v, Published(centre).Version);
        Assert.DoesNotContain(b.Catalog.Packages, p => p.Id == "demo2");

        b.AddPackage(Source("demo2", "1.0"));
        Assert.Contains(Published(centre).Packages, p => p.Id == "demo2");
    }

    /// <summary>Counts the catalog reads (GET /api/catalog).</summary>
    sealed class CountCatalogReads : DelegatingHandler
    {
        public int Reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/api/catalog")) Interlocked.Increment(ref Reads);
            return base.SendAsync(r, ct);
        }
    }

    [Fact]
    public async Task After_a_failed_publish_reading_the_catalog_makes_no_server_call_and_the_next_change_reads_it_again()
    {
        var count = new CountCatalogReads();
        var fail = new Fail(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/api/admin/catalog"), times: 1, Mode.DropAfter);
        var (b, c) = await Backend(count, fail);
        using var _ = c;
        var v = b.Catalog.Version;
        Assert.ThrowsAny<Exception>(() => b.AddPackage(Source("demo2", "1.0")));   // landed, reply lost
        var reads = count.Reads;
        Assert.Equal(v, b.Catalog.Version);                                         // the last good copy, from memory
        Assert.Equal(reads, count.Reads);

        b.AddPackage(Source("demo3", "1.0"));                                       // the change reads the server's catalog first
        Assert.True(count.Reads > reads);
        using var centre = await Centre();
        Assert.Contains(Published(centre).Packages, p => p.Id == "demo2");          // the lost-reply change is not undone
        Assert.Contains(Published(centre).Packages, p => p.Id == "demo3");
    }

    [Fact]
    public async Task Set_visibility_no_op_pushes_nothing_and_a_failed_push_refetches_on_the_next_change()
    {
        var count = new CountCatalogReads();
        var fail = new Fail(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/api/admin/catalog"), times: 1, Mode.DropAfter);
        var (b, c) = await Backend(count, fail);
        using var _ = c;
        using var centre = await Centre();
        var v = Published(centre).Version;

        Assert.Equal(0, b.SetVisibility(new[] { ("demo", "1.0") }, false, false));   // already both off
        Assert.Equal(0, fail.Hits);                                                   // nothing pushed
        Assert.Equal(v, Published(centre).Version);

        Assert.ThrowsAny<Exception>(() => b.SetVisibility(new[] { ("demo", "1.0") }, true, null));   // landed, reply lost
        Assert.Equal(1, fail.Hits);
        var reads = count.Reads;
        Assert.False(Assert.Single(b.Catalog.Packages).ForUnit);                      // stale: the last good copy, no server call
        Assert.Equal(reads, count.Reads);

        Assert.Equal(1, b.SetVisibility(new[] { ("demo", "1.0") }, null, true));     // reads the server's catalog first
        Assert.True(count.Reads > reads);
        var live = Assert.Single(Published(centre).Packages);
        Assert.Equal((true, true), (live.ForUnit, live.ForGuest));                    // the lost-reply change is kept
    }

    [Fact]
    public async Task A_failed_blob_delete_does_not_fail_the_removal()
    {
        var (b, c) = await Backend(new Fail(r => r.Method == HttpMethod.Delete && r.RequestUri!.AbsolutePath.Contains("/api/admin/blobs/")));
        using var _ = c;
        var blob = b.Catalog.Packages.Single().BlobFile;
        b.RemovePackage("demo", null);
        Assert.Empty(b.Catalog.Packages);
        Assert.True(File.Exists(Vault.BlobPath(blob)));   // left on the server, unreferenced
    }

    [Fact]
    public async Task A_second_admin_is_refused_through_the_backend()
    {
        var (b, c) = await Backend();
        using var _ = c;
        Assert.Throws<UserMessageException>(() => b.SaveUser("admin2", AccountRole.Admin, null, "x"));
        Assert.Equal(AccountRefused(), Assert.Throws<UserMessageException>(() => b.SaveUser("sadmin", AccountRole.Centre, null, "x")).Message);
        Assert.Throws<UserMessageException>(() => b.RemoveUser("sadmin"));
        Assert.Equal("sadmin", Assert.Single(b.Users(), u => u.Role == AccountRole.Admin).Username);

        b.SaveUser("bob", AccountRole.Centre, null, "pw-bob");
        Assert.Equal(AccountRole.Centre, b.Users().Single(u => u.Username == "bob").Role);
        b.SaveUser("bob", AccountRole.Centre, null, "pw-moi");
        b.RemoveUser("bob");
        Assert.DoesNotContain(b.Users(), u => u.Username == "bob");
    }

    static string AccountRefused() => Installer.Core.Strings.AccountRefused;

    [Fact]
    public async Task Own_password_change_rewraps_the_key_old_password_no_longer_unwraps_it()
    {
        var (b, c) = await Backend();
        b.ChangeOwnPassword("sad", "sad-moi");
        await c.LogoutAsync();
        c.Dispose();

        using var other = new ServerClient(_f.CreateDefaultClient());
        await Assert.ThrowsAsync<BadCredentialsException>(() => other.LoginAsync("sadmin", "sad", "PC-2", "M-2"));
        var login = await other.LoginAsync("sadmin", "sad-moi", "PC-2", "M-2");
        Assert.NotNull(AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad-moi", Pub));
        Assert.Null(AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad", Pub));
    }

    [Fact]
    public async Task Own_password_change_whose_key_upload_fails_puts_the_old_password_back()
    {
        var fail = new Fail(r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/signing-key"));
        var (b, c) = await Backend(fail);
        var ex = Assert.Throws<UserMessageException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.Equal(Installer.Core.Strings.SigningKeyNotSaved, ex.Message);
        Assert.Equal(2, fail.Hits);   // retried once
        await c.LogoutAsync();
        c.Dispose();

        using var other = new ServerClient(_f.CreateDefaultClient());
        var login = await other.LoginAsync("sadmin", "sad", "PC-2", "M-2");
        Assert.NotNull(AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad", Pub));
    }

    static bool KeyPut(HttpRequestMessage r) => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/signing-key");

    [Fact]
    public async Task Own_password_change_whose_key_replies_are_lost_stores_the_key_for_the_old_password_again()
    {
        var (b, c) = await Backend(new Fail(KeyPut, times: 2, Mode.DropAfter));   // both uploads landed, wrapped with the new password
        using var _ = c;
        var ex = Assert.Throws<UserMessageException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.Equal(Installer.Core.Strings.SigningKeyNotSaved, ex.Message);
        Assert.NotNull(await KeyAfterLogin("sad"));
    }

    [Fact]
    public async Task Own_password_change_whose_revert_reply_is_lost_too_still_keeps_the_key()
    {
        var posts = 0;
        var (b, c) = await Backend(new Fail(KeyPut, times: 2, Mode.DropAfter), new Fail(r => PasswordPost(r) && ++posts == 2, mode: Mode.DropAfter));
        using var _ = c;
        var ex = Assert.Throws<UserMessageException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.Equal(Installer.Core.Strings.SigningKeyNotSaved, ex.Message);
        Assert.NotNull(await KeyAfterLogin("sad"));
    }

    [Fact]
    public async Task Own_password_change_that_cannot_be_reverted_reports_the_mismatch_even_when_the_server_answers_500()
    {
        var posts = 0;   // the change lands, the key never does, every later password call is answered 500
        var (b, c) = await Backend(new Fail(KeyPut), new Fail(r => PasswordPost(r) && ++posts > 1));
        using var _ = c;
        var ex = Assert.Throws<UserMessageException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.Equal(Installer.Core.Strings.SigningKeyMismatch, ex.Message);
        Assert.Null(await KeyAfterLogin("sad-moi"));
    }

    [Fact]
    public async Task Staged_files_held_by_a_running_save_survive_a_discard()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var dir = b.DuLieuDir("demo");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "LamThao.xml");
        File.WriteAllText(file, "x");
        b.HoldDuLieu(true);
        b.DiscardDuLieu();
        Assert.True(File.Exists(file));
        b.HoldDuLieu(false);
        b.DiscardDuLieu();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Own_password_change_whose_key_cannot_be_stored_again_says_so_and_a_retry_repairs_it()
    {
        var puts = 0;   // 1-2 land with lost replies, 3-4 (the old password's wrap) never arrive
        var (b, c) = await Backend(new Fail(r => KeyPut(r) && ++puts <= 2, mode: Mode.DropAfter), new Fail(r => KeyPut(r) && puts is 3 or 4, mode: Mode.DropBefore));
        using var _ = c;
        var ex = Assert.Throws<UserMessageException>(() => b.ChangeOwnPassword("sad", "sad-moi"));
        Assert.Equal(Installer.Core.Strings.SigningKeyUnsure, ex.Message);
        Assert.Null(await KeyAfterLogin("sad"));
        b.ChangeOwnPassword("sad", "sad-moi");
        Assert.NotNull(await KeyAfterLogin("sad-moi"));
    }

    [Fact]
    public async Task Files_staged_in_a_cancelled_editor_are_not_uploaded_with_the_next_change()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var dir = b.DuLieuDir("demo");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "LamThao.xml"), "<x/>");
        b.DiscardDuLieu();
        b.UpdateUnits(["LamThao"]);
        Assert.False(File.Exists(Path.Combine(_srv, "DuLieu", "demo", "LamThao.xml")));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task Own_password_change_with_a_wrong_current_password_changes_nothing()
    {
        var (b, c) = await Backend();
        using var _ = c;
        Assert.Throws<BadCredentialsException>(() => b.ChangeOwnPassword("sai", "sad-moi"));
        using var again = new ServerClient(_f.CreateDefaultClient());
        var login = await again.LoginAsync("sadmin", "sad", "PC", "M-a");
        Assert.NotNull(AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad", Pub));
    }

    [Fact]
    public async Task Bulk_unit_accounts_through_the_backend()
    {
        var (b, c) = await Backend();
        using var _ = c;
        b.UpdateUnits(["LamThao", "UBND"]);
        Assert.Equal(["lamthao", "ubnd"], b.CreateUnitAccounts("chung").Order());
        Assert.Empty(b.CreateUnitAccounts("chung"));
        var lt = b.Users().Single(u => u.Username == "lamthao");
        Assert.Equal((AccountRole.Unit, "LamThao", true), (lt.Role, lt.Unit, lt.MustChange));

        using var unit = new ServerClient(_f.CreateDefaultClient());
        var login = await unit.LoginAsync("LamThao", "chung", "PC-u", "M-u");
        Assert.True(login.MustChangePassword);
        Assert.Equal(AccountRole.Unit, login.Role);
    }

    [Fact]
    public async Task A_unit_added_later_gets_its_account_and_one_taken_off_the_list_locks_it()
    {
        var (b, c) = await Backend();
        using var _ = c;
        b.UpdateUnits(["LamThao"]);
        Assert.DoesNotContain(b.Users(), u => u.Role == AccountRole.Unit);   // no initial password set yet
        b.CreateUnitAccounts("cu");
        b.CreateUnitAccounts("chung");                                       // nothing to create: only the password for later units
        b.UpdateUnits(["DoanHung", "LamThao"]);
        var dh = b.Users().Single(u => u.Username == "doanhung");
        Assert.Equal((AccountRole.Unit, "DoanHung", true), (dh.Role, dh.Unit, dh.MustChange));
        b.RemoveUser("doanhung");
        b.UpdateUnits(["DoanHung", "LamThao", "UBND"]);
        Assert.DoesNotContain(b.Users(), u => u.Username == "doanhung");     // an account the admin deleted does not come back by itself

        async Task<LoginResponse> Login(string user, string pw)
        {
            using var u = new ServerClient(_f.CreateDefaultClient());
            return await u.LoginAsync(user, pw, "PC-u", "M-u");
        }
        Assert.True((await Login("ubnd", "chung")).MustChangePassword);
        Assert.True((await Login("lamthao", "cu")).MustChangePassword);      // an account already made keeps its password
        b.UpdateUnits(["DoanHung", "LamThao"]);
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => Login("ubnd", "chung"));
        Assert.Equal(string.Format(Strings.UnitLeftList, "UBND"), ex.Message);
        await Assert.ThrowsAsync<BadCredentialsException>(() => Login("ubnd", "sai"));   // a wrong password learns nothing
        b.UpdateUnits(["DoanHung", "LamThao", "UBND"]);
        Assert.True((await Login("ubnd", "chung")).MustChangePassword);
    }

    [Fact]
    public async Task Read_logs_pages_past_the_server_cap()
    {
        var (b, c) = await Backend();
        using var _ = c;
        var t0 = DateTimeOffset.UtcNow;
        var logs = Enumerable.Range(0, 1205).Select(i => new LogUpload("t" + i,
            new LogEntry(t0.AddSeconds(i), "", "PC", null, "test", null, null, "ok", null, null))).ToArray();
        await c.SendLogsAsync(logs);

        Assert.Equal(1205, b.ReadLogs(new LogQuery(Action: "test", Take: 5000)).Count);
        var page = b.ReadLogs(new LogQuery(Action: "test", Skip: 5, Take: 1100));
        Assert.Equal(1100, page.Count);
        Assert.Equal(t0.AddSeconds(1199), page[0].Ts);   // newest first, 5 skipped

        await c.SendLogsAsync(Enumerable.Range(0, 1205).Select(i => new LogUpload("d" + i,
            new LogEntry(t0.AddSeconds(i), "", "PC", null, "driver-missing", null, null, "ok", null, null))).ToArray());
        foreach (var cap in new[] { 1000, 200 })   // driver entries come in big pages; a server giving fewer than asked loses none
        {
            var pages = new PageCap(cap);
            var (b2, c2) = await Backend(pages);
            using var __ = c2;
            Assert.Equal(1205, b2.ReadLogs(new LogQuery(Action: "driver-missing", Take: int.MaxValue)).Select(e => e.Ts).Distinct().Count());
            Assert.Equal(cap == 1000 ? 3 : 7, pages.Asked.Count);   // 1000 + 205 + one empty to be sure
            Assert.All(pages.Asked, n => Assert.Equal(1000, n));
        }
    }

    [Fact]
    public async Task Device_problems_are_marked_done_for_every_admin_pc_and_only_by_the_admin()
    {
        var (b, c) = await Backend();
        using var _ = c;
        using var centre = await Centre();
        var now = DateTimeOffset.Now;
        var device = new Core.Drivers.UsbDevice(@"USB\X", "VID_04A9&PID_2676", Core.Drivers.DeviceKind.Printer, "Canon LBP2900", [@"USB\VID_04A9&PID_2676"], [], 43);
        var report = new LogEntry(now.AddHours(-1), "", "PC-c", null, "driver-problem", null, null, "Failed", null,
            System.Text.Json.JsonSerializer.Serialize(new Core.Drivers.DriverReport(device, "UBND", null, "lỗi thiết bị (mã 43)", null), Json.Options));
        await centre.SendLogsAsync([new LogUpload("p1", report)]);
        List<Core.Drivers.DeviceProblemRow> Rows(IAdminBackend a) => Core.Drivers.DriverReports.Problems(Core.Drivers.DriverReports.ReadAll(a, now), now);
        var mark = Core.Drivers.DriverReports.DoneLog(Rows(b), "", "PC-a", now);

        await centre.SendLogsAsync([new LogUpload("m1", mark with { Username = "sadmin" })]);   // the server stamps "centre"
        Assert.Single(Rows(b));

        b.WriteLog(mark);
        var asked = new List<string>();
        var (b2, c2) = await Backend(new Fail(r => { asked.Add(r.RequestUri!.Query); return false; }));
        using var __ = c2;
        Assert.Empty(Rows(b2));
        Assert.Contains("user=sadmin", Assert.Single(asked, q => q.Contains("driver-problem-done")));
        await centre.SendLogsAsync([new LogUpload("p2", report with { Ts = now.AddMinutes(-30) })]);
        Assert.Single(Rows(b2));

        var (off, c3) = await Backend(new Fail(r => r.RequestUri!.AbsolutePath == "/api/logs", times: 1, Mode.DropBefore));
        using var ___ = c3;
        Assert.Throws<ServerUnreachableException>(() => off.WriteLog(mark));
    }

    // ---- Máy chủ: app releases and the address list ----

    static readonly string[] Dlls = ["D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll"];

    /// <summary>Files with a real ProductVersion stand in for the exe; nothing is started. Core's own carries "+commit" when built in git.</summary>
    static readonly string Old = typeof(AppRelease).Assembly.Location, New = typeof(FactAttribute).Assembly.Location;

    static string VersionOf(string file) => System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion!.Split('+')[0];

    string ReleaseZip(string? exe, string top = "SecureInstaller/", string? without = null, string? extra = null)
    {
        var dir = Path.Combine(_base, "Gói cập nhật");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        if (exe is not null) z.CreateEntryFromFile(exe, top + "SecureInstaller.exe");
        foreach (var name in Dlls.Where(d => d != without).Select(d => top + d).Concat(extra is null ? [] : [extra]))
            using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write("x");
        return path;
    }

    /// <summary>The release's self-check as the backend would start it: recorded and answered, never run.</summary>
    readonly List<System.Diagnostics.ProcessStartInfo> _selfChecks = new();
    int? _selfCheckCode = 0;

    async Task<(ServerAdminBackend B, ServerClient C)> Backend(ServerList? installed, params DelegatingHandler[] handlers)
    {
        var c = new ServerClient(_f.CreateDefaultClient(handlers));
        var login = await c.LoginAsync("sadmin", "sad", "PC", "M-a");
        var key = AdminKey.Unwrap(login.WrappedSigningKeyB64, login.SigningSaltB64, "sad", Pub)!;
        return (new ServerAdminBackend(c, _vaultId, _pubB64, key, null, () => TempWorkspace.Create(Path.Combine(_base, "work"), () => false),
            installed: () => installed, runAndWait: (psi, wait) =>
            {
                Assert.Equal(TimeSpan.FromSeconds(60), wait);
                _selfChecks.Add(psi);
                return _selfCheckCode;
            }), c);
    }

    static bool AppPut(HttpRequestMessage r) => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath == "/api/admin/app";

    sealed class Progress(List<long> l) : IProgress<long> { public void Report(long v) => l.Add(v); }

    [Theory]
    [InlineData("SecureInstaller/")]
    [InlineData("")]
    public async Task Publishing_a_release_signs_and_uploads_it(string top)
    {
        var (b, c) = await Backend((ServerList?)null);
        using var _ = c;
        Assert.Null(b.ReadAppRelease());                                         // nothing published yet is a normal state
        var zip = ReleaseZip(New, top);
        var version = b.ReadReleaseVersion(zip);
        Assert.Equal(VersionOf(New), version);
        var sent = new List<long>();
        var published = b.PublishAppRelease(zip, version, new Progress(sent));
        Assert.Equal(new FileInfo(zip).Length, sent[^1]);
        Assert.Equal(published, b.ReadAppRelease());
        Assert.Equal(published.Version, version);
        var signed = (await c.GetAppLatestAsync(default))!;
        Assert.Equal(published, AppRelease.Open(signed.Json, signed.SigB64, Pub));
        using var anon = _f.CreateClient();
        Assert.Equal(File.ReadAllBytes(zip), await anon.GetByteArrayAsync("api/app/package/" + version));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_base, "work")));     // the unpacked copy is gone
        var check = Assert.Single(_selfChecks);                                  // the zip's own exe proved it opens, before the upload
        Assert.Equal(("SecureInstaller.exe", "--self-check", "1"), (Path.GetFileName(check.FileName), check.ArgumentList.Single(), check.Environment["DOTNET_DISABLE_GUI_ERRORS"]));
        Assert.Equal(Path.GetDirectoryName(check.FileName), check.WorkingDirectory);

        // what this screen lets through, the client takes
        var host = new Installer.Core.Platform.UpdateHost(Path.Combine(_base, "Cài đặt"), Path.Combine(_base, "update"), _ => Assert.Fail("started"), () => false, (_, _) => true);
        Assert.True(File.Exists(Path.Combine(Installer.Core.Platform.SelfUpdate.ProgramDir(
            await Installer.Core.Platform.SelfUpdate.StageAsync(anon, published, host, null, default)), "SecureInstaller.exe")));
    }

    [Fact]
    public async Task Typed_version_other_than_the_exe_version_is_refused_before_any_upload()
    {
        var puts = new Fail(AppPut);
        var (b, c) = await Backend((ServerList?)null, puts);
        using var _ = c;
        var zip = ReleaseZip(New);
        Assert.Equal(string.Format(Strings.ReleaseOtherVersion, VersionOf(New), "99.0"), Assert.Throws<UserMessageException>(() => b.PublishAppRelease(zip, "99.0")).Message);
        foreach (var bad in new[] { "", "moi", "1.2.3.4.5", "../1" })
            Assert.Equal(Strings.ReleaseBadVersion, Assert.Throws<UserMessageException>(() => b.PublishAppRelease(zip, bad)).Message);
        Assert.Equal(0, puts.Hits);
    }

    [Fact]
    public async Task Zip_without_the_exe_or_a_needed_dll_or_with_data_is_refused_before_any_upload()
    {
        var puts = new Fail(AppPut);
        var (b, c) = await Backend((ServerList?)null, puts);
        using var _ = c;
        void Refused(string zip, string message)
        {
            Assert.Equal(message, Assert.Throws<UserMessageException>(() => b.ReadReleaseVersion(zip)).Message);
            Assert.Equal(message, Assert.Throws<UserMessageException>(() => b.PublishAppRelease(zip, VersionOf(New))).Message);
        }
        Refused(ReleaseZip(null), Strings.ReleaseNoExe);
        Refused(ReleaseZip(New, "SecureInstaller-3.4.0/"), Strings.ReleaseNoExe);         // a folder the client would not look in
        Refused(ReleaseZip(New, without: Dlls[4]), string.Format(Strings.ReleaseMissingFile, Dlls[4]));
        // anyone on the network can download the zip: the vault and the machine books must never be in it
        Refused(ReleaseZip(New, extra: "SecureInstaller/vault/vault.meta"), string.Format(Strings.ReleaseHasData, "vault"));
        Refused(ReleaseZip(New, extra: "SecureInstaller/so-sua-chua.csv"), string.Format(Strings.ReleaseHasData, "so-sua-chua.csv"));
        Refused(ReleaseZip(New, extra: "logs/a.enc"), string.Format(Strings.ReleaseHasData, "logs"));
        Refused(ReleaseZip(New, extra: "SecureInstaller/vault.meta"), string.Format(Strings.ReleaseHasData, "vault.meta"));
        Refused(ReleaseZip(New, extra: "du-lieu-tong.enc"), string.Format(Strings.ReleaseHasData, "du-lieu-tong.enc"));
        Refused(ReleaseZip(typeof(ServerAdminBackendTests).Assembly.Location.Replace(".dll", ".runtimeconfig.json")), Strings.ReleaseBadVersion);   // an exe without a version
        Refused(ReleaseZip(New, extra: "../ngoai.txt"), Strings.ReleaseBadZip);
        var notZip = Path.Combine(_base, "không phải zip.zip");
        File.WriteAllText(notZip, "x");
        Refused(notZip, Strings.ReleaseBadZip);
        Assert.Equal(0, puts.Hits);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_base, "work")));
        Assert.Empty(_selfChecks);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]                                                           // did not end in 60 s (the runner stops it)
    public async Task A_release_whose_exe_fails_its_self_check_is_never_uploaded(int? code)
    {
        var puts = new Fail(AppPut);
        var (b, c) = await Backend((ServerList?)null, puts);
        using var _ = c;
        _selfCheckCode = code;
        Assert.Equal(Strings.ReleaseSelfCheckFailed, Assert.Throws<UserMessageException>(() => b.PublishAppRelease(ReleaseZip(New), VersionOf(New))).Message);
        Assert.Single(_selfChecks);
        Assert.Equal(0, puts.Hits);
        Assert.Null(b.ReadAppRelease());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_base, "work")));
    }

    [Fact]
    public async Task A_release_not_newer_than_the_servers_is_refused_before_any_upload()
    {
        var (b, c) = await Backend((ServerList?)null);
        using var _ = c;
        b.PublishAppRelease(ReleaseZip(New), VersionOf(New));
        var refusing = new Fail(AppPut);
        var (b2, c2) = await Backend((ServerList?)null, refusing);
        using var __ = c2;
        Assert.Equal(string.Format(Strings.ReleaseNotNewer, VersionOf(New), VersionOf(New)),
            Assert.Throws<UserMessageException>(() => b2.PublishAppRelease(ReleaseZip(New), VersionOf(New))).Message);
        Assert.Throws<UserMessageException>(() => b2.PublishAppRelease(ReleaseZip(Old), VersionOf(Old)));
        Assert.Equal(0, refusing.Hits);
    }

    sealed class Answer(HttpStatusCode code) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            r.Method == HttpMethod.Put ? Task.FromResult(new HttpResponseMessage(code)) : base.SendAsync(r, ct);
    }

    [Fact]
    public async Task A_refused_upload_names_the_reason()
    {
        async Task<string> Reason(DelegatingHandler h)
        {
            var (b, c) = await Backend((ServerList?)null, h);
            using var _ = c;
            return ErrorText.ForUser(Assert.ThrowsAny<Exception>(() => b.PublishAppRelease(ReleaseZip(New), VersionOf(New))));
        }
        Assert.Equal(Strings.AccessDenied, await Reason(new Answer(HttpStatusCode.Forbidden)));
        Assert.Equal(Strings.ReleaseConflict, await Reason(new Answer(HttpStatusCode.Conflict)));
        Assert.Equal(Strings.ReleaseTooBig, await Reason(new Answer(HttpStatusCode.RequestEntityTooLarge)));
        Assert.Equal(Strings.ReleaseRefused, await Reason(new Answer(HttpStatusCode.BadRequest)));
        Assert.Equal(Strings.ServerUnreachable, await Reason(new Fail(AppPut, mode: Mode.DropBefore)));

        // the reply is lost but the release is there: not a failure
        var (last, cl) = await Backend((ServerList?)null, new Fail(AppPut, mode: Mode.DropAfter));
        using var __ = cl;
        Assert.Equal(VersionOf(New), last.PublishAppRelease(ReleaseZip(New), VersionOf(New)).Version);
    }

    ServerList Installed(int version, params string[] addresses) =>
        new(new ServerConfig([.. addresses], 8443, Convert.ToBase64String(new byte[32]), _vaultId, _pubB64), version);

    [Fact]
    public async Task Saving_addresses_bumps_the_version_and_signs()
    {
        var installed = Installed(4, "may-cu");
        var (b, c) = await Backend(installed);
        using var _ = c;
        Assert.Equal("localhost", b.ServerAddress!.Host);
        Assert.Equal(["may-cu"], b.ReadServerConfig().Addresses);                // nothing on the server yet: the installed file
        async Task<ServerList> Stored() { var s = (await c.GetServerListAsync())!; return ServerList.Open(s.Json, s.SigB64, Pub)!; }

        b.SaveServerConfig(["maychu.trungtam", "4.44.10.5"], 9443);
        var first = await Stored();
        Assert.Equal((5, 9443, installed.Config.PinSha256B64, _vaultId, _pubB64),
            (first.Version, first.Config.Port, first.Config.PinSha256B64, first.Config.VaultId, first.Config.SigningPublicKeyB64));
        Assert.Equal(["maychu.trungtam", "4.44.10.5"], first.Config.Addresses);
        Assert.Equal(["maychu.trungtam", "4.44.10.5"], b.ReadServerConfig().Addresses);

        b.SaveServerConfig(["4.44.10.5"], 9443);                                 // the server's version is now the higher one
        Assert.Equal(6, (await Stored()).Version);
    }

    [Fact]
    public async Task A_list_that_could_cut_off_the_clients_is_never_sent_and_a_refusal_is_named()
    {
        var (b, c) = await Backend(Installed(1, "a"));
        using var _ = c;
        foreach (var (addresses, port) in new[] { (new List<string>(), 8443), (["http://x"], 8443), (["a", "A"], 8443), (["a"], 0), (["a"], 65536) })
            Assert.Equal(Strings.ServerListBad, Assert.Throws<UserMessageException>(() => b.SaveServerConfig(addresses, port)).Message);
        Assert.Null(await c.GetServerListAsync());

        var (broken, c2) = await Backend((ServerList?)null);
        using var __ = c2;
        Assert.Equal(Strings.ServerConfigBroken, Assert.Throws<UserMessageException>(() => broken.SaveServerConfig(["a"], 8443)).Message);

        foreach (var (code, message) in new[] { (HttpStatusCode.BadRequest, Strings.ServerListRefused), (HttpStatusCode.Conflict, Strings.ServerListConflict) })
        {
            var (r, c3) = await Backend(Installed(1, "a"), new Answer(code));
            using var ___ = c3;
            Assert.Equal(message, Assert.Throws<UserMessageException>(() => r.SaveServerConfig(["a"], 8443)).Message);
        }
    }
}
