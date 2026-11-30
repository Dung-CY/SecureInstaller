using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ServerRepositorySourceTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly string _dl;
    string Target => Path.Combine(_base, "target");
    readonly WebApplicationFactory<Program> _f;
    readonly ServerClient _bob;
    readonly ServerRepositorySource _src;
    readonly PackageEntry _pkg;

    sealed class Runner : IInstallerRunner
    {
        public string? Path; public bool Existed;
        public Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> p, CancellationToken ct)
        { Path = req.InstallerPath; Existed = File.Exists(Path); return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "OK")); }
    }

    public ServerRepositorySourceTests()
    {
        var old = Path.Combine(_base, "old"); _dl = Path.Combine(_base, "dl");
        VaultStore.Create(old, "boss", "pw-boss");
        var admin = new VaultAdmin(VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow));
        admin.AddUser("bob", "pw-bob", UserRole.User);
        var pkg = Path.Combine(_base, "pkg");
        Directory.CreateDirectory(Path.Combine(pkg, "installer"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"),
            "{ \"id\": \"demo\", \"name\": \"Demo\", \"version\": \"1.0\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\", \"silent_args\": \"/S\", " +
            "\"data\": { \"target_dir\": \"" + Target.Replace('\\', '/') + "\", \"files\": [\"*\"] } }");
        File.WriteAllBytes(Path.Combine(pkg, "installer", "setup.exe"), Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray());
        admin.AddPackage(pkg);
        Directory.CreateDirectory(Path.Combine(old, "DuLieu", "demo", "sub"));
        File.WriteAllText(Path.Combine(old, "DuLieu", "demo", "sub", "LamThao.xml"), "<x/>");
        var session = VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);

        _f = TestServer.Create(Path.Combine(_base, "srv"));
        _f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
        using var a = new ServerClient(_f.CreateDefaultClient());
        a.LoginAsync("sadmin", "sad", "PC", "M-a").Wait();
        var temp = VaultPush.RunAsync(session, a, null, default, null, "sad").Result.Accounts.Single().TempPassword;

        _bob = new ServerClient(_f.CreateDefaultClient());
        _bob.LoginAsync("bob", temp, "PC", "M-b").Wait();
        _bob.ChangePasswordAsync(temp, "bob-moi").Wait();
        var cat = CatalogHeader.Open(_bob.GetCatalogAsync().Result, Convert.FromBase64String(session.Store.Meta.SigningPublicKeyB64));
        _pkg = cat.Packages[0];
        _src = new ServerRepositorySource(_bob, cat, _dl);
    }

    public void Dispose() { _bob.Dispose(); _f.Dispose(); try { Directory.Delete(_base, true); } catch { } }

    [Fact]
    public async Task Install_through_ServerRepositorySource_decrypts_the_pushed_package()
    {
        var runner = new Runner();
        var svc = new InstallService(_src, new InstallerRunnerFactory(_ => runner),
            () => TempWorkspace.Create(Path.Combine(_base, "ws"))) { Unit = () => "LamThao" };
        var o = await svc.InstallAsync(_pkg, "bob", new HardwareInfo("H", null, null, "B", new(), new(), new(), new()),
            new Progress<InstallProgress>(), default);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.True(runner.Existed);
        Assert.EndsWith("setup.exe", runner.Path);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(Target, "sub", "LamThao.xml"))); // DuLieu came from the server
        Assert.Empty(Directory.GetDirectories(_dl)); // temp data folder removed
        Assert.Empty(Directory.GetFiles(_dl)); // the downloaded blob is deleted once read
    }

    [Fact]
    public async Task Key_is_fetched_once_per_package_and_never_written_to_disk()
    {
        var k1 = await _src.GetPackageKeyAsync(_pkg, default);
        Assert.Same(k1, await _src.GetPackageKeyAsync(_pkg, default));
        await using (var s = await _src.OpenPackageBlobAsync(_pkg, default))
        {
            var b64 = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(k1));
            foreach (var f in Directory.GetFiles(_dl, "*", SearchOption.AllDirectories))
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var bytes = new byte[fs.Length]; fs.ReadExactly(bytes);
                Assert.True(bytes.AsSpan().IndexOf(k1) < 0);
                Assert.True(bytes.AsSpan().IndexOf(b64) < 0);
            }
        }
    }

    [Fact]
    public async Task PrepareData_downloads_the_unit_files_into_a_temp_folder()
    {
        var dir = await _src.PrepareDataAsync(_pkg, "LamThao", default);
        Assert.NotNull(dir);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(dir!, "sub", "LamThao.xml")));
    }
}
