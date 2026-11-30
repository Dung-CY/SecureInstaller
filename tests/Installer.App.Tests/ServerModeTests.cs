using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Server;

namespace Installer.App.Tests;

public class ServerModeTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_server_" + Guid.NewGuid().ToString("N"), "Dự án 1");

    public ServerModeTests()
    {
        Directory.CreateDirectory(_root);
        // port 1 on loopback refuses at once: the connection check fails fast and never reaches a real server
        File.WriteAllText(Path.Combine(_root, ServerConfig.FileName),
            """{"addresses":["127.0.0.1"],"port":1,"pin_sha256_b64":"AA==","vault_id":"5f0c1d2e-3a4b-4c5d-8e9f-0a1b2c3d4e5f","signing_public_key_b64":"AA=="}""");
    }

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_root)!, true); } catch { } }

    sealed class NoRepo : IRepositorySource
    {
        public Catalog Catalog => Catalog.Empty();
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public void WriteLog(LogEntry entry) { }
    }

    static ClientSession Session(AccountRole role, bool mustChange = false, string? unit = null) =>
        new(role == AccountRole.Guest ? Strings.GuestName : "nv1", role, unit, mustChange, Catalog.Empty(), Guid.NewGuid(), new NoRepo(), null);

    static LicenseInfo Lic() => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());

    static ScanReport Report() => new(DateTimeOffset.Now, new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()),
        new NetworkHistory(new(), true), Lic(), Lic(), new KeywordScanResult(new(), false, false));

    [Fact]
    public async Task Unreachable_server_shows_the_message_and_retry_reconnects()
    {
        var answers = new Queue<string?>(new[] { Strings.ServerUnreachable, Strings.ServerUnreachable, null, null });
        var signedIn = 0;
        ClientSession? entered = null;
        var vm = new LoginViewModel((_, _) => { signedIn++; return Session(AccountRole.Centre); }, null, s => entered = s,
            () => answers.Dequeue());
        await vm.Connecting;
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
        Assert.True(vm.CanRetry);
        Assert.False(vm.GuestAvailable);

        // logging in while unreachable checks again and stops: no sign-in, no stale data
        vm.Username = "nv1"; vm.Password = "pw";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(0, signedIn);
        Assert.Equal(Strings.ServerUnreachable, vm.Error);

        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.False(vm.CanRetry);
        vm.Password = "pw";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(1, signedIn);
        Assert.NotNull(entered);
    }

    [Fact]
    public async Task Session_lost_message_stays_after_a_good_connection_check()
    {
        var vm = new LoginViewModel((_, _) => Session(AccountRole.Centre), null, _ => { }, () => null) { Error = Strings.SessionLost };
        await vm.Connecting;
        Assert.Equal(Strings.SessionLost, vm.Error);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task Login_refusals_from_the_server_show_their_message()
    {
        var vm = new LoginViewModel((_, _) => throw new Installer.Core.Vault.SessionBusyException("Tài khoản \"nv1\" đang mở trên máy PC2"), () => throw new Installer.Core.Vault.GuestDisabledException(),
            _ => { }, () => null);
        await vm.Connecting;
        Assert.True(vm.GuestAvailable);
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal("Tài khoản \"nv1\" đang mở trên máy PC2", vm.Error);
        await vm.GuestLoginCommand.ExecuteAsync(null);
        Assert.Equal(Strings.GuestDisabled, vm.Error);
    }

    [Fact]
    public async Task Broken_server_json_is_an_error_not_portable_mode()
    {
        File.WriteAllText(Path.Combine(_root, ServerConfig.FileName), "{ hỏng");
        var app = new AppServices(_root);
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        await login.Connecting;
        Assert.Equal(Strings.ServerConfigBroken, login.Error);
        Assert.True(login.CanRetry);
    }

    [Fact]
    public void Must_change_password_opens_the_change_screen_first()
    {
        var app = new AppServices(_root);
        app.OnLoggedIn(Session(AccountRole.Centre, mustChange: true));
        var change = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        Assert.Equal("nv1", change.Username);
        change.BackCommand.Execute(null);               // leaving without changing it goes back to the login screen
        Assert.IsType<LoginViewModel>(app.Main.Current);
    }

    [Fact]
    public void Server_admin_lands_on_the_later_notice()
    {
        var app = new AppServices(_root);
        app.OnLoggedIn(Session(AccountRole.Admin));
        Assert.Equal(Strings.ServerAdminLater, Assert.IsType<NoticeViewModel>(app.Main.Current).Text);
    }

    [Fact]
    public void Unit_role_setup_locks_the_unit_to_the_account()
    {
        Assert.Equal("LamThao", Session(AccountRole.Unit, unit: "LamThao").LockedUnit);
        Assert.Null(Session(AccountRole.Centre, unit: "LamThao").LockedUnit);

        SessionInfo? done = null;
        var vm = new SessionSetupViewModel("PC1", null, false, "HoaBinh", _ => { }, s => done = s,
            units: new[] { "HoaBinh" }, lockedUnit: "LamThao");
        Assert.True(vm.IsUnitLocked);
        Assert.Equal("LamThao", vm.LockedUnit);
        Assert.Equal("LamThao", vm.Unit);
        vm.Unit = "HoaBinh";                            // the box is read-only; even a changed value is ignored
        vm.ContinueCommand.Execute(null);
        Assert.Null(vm.Error);
        Assert.Equal("LamThao", done!.Unit);

        Assert.False(new SessionSetupViewModel("PC1", null, false, null, _ => { }, _ => { }).IsUnitLocked);
    }

    [Fact]
    public void Server_mode_nav_hides_admin_machines_repair_and_dashboard()
    {
        var app = new AppServices(_root);
        app.ShowPackages(Session(AccountRole.Centre), Report());
        var home = app.Main.Home!;
        Assert.False(home.CanOpenAdmin);
        Assert.False(home.CanOpenMachines);
        Assert.False(home.CanOpenRepair);
        Assert.False(home.CanOpenDashboard);
        Assert.True(home.CanRescan);
        Assert.True(home.CanChangePassword);
        Assert.Same(home, app.Main.Current);

        app.ShowPackages(Session(AccountRole.Guest), Report());
        Assert.False(app.Main.Home!.CanChangePassword);
    }
}
