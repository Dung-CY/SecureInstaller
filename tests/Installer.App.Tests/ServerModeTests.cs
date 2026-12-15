using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;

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
        var vm = new LoginViewModel((_, _, _) => { signedIn++; return Session(AccountRole.Centre); }, null, s => { entered = s; return Task.CompletedTask; },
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
        Assert.Equal("pw", vm.Password);                          // only the connection failed: not to be typed again

        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.False(vm.CanRetry);
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(1, signedIn);
        Assert.NotNull(entered);
        Assert.Equal("", vm.Password);
    }

    [Fact]
    public async Task Session_lost_message_stays_after_a_good_connection_check()
    {
        var vm = new LoginViewModel((_, _, _) => Session(AccountRole.Centre), null, _ => Task.CompletedTask, () => null) { Error = Strings.SessionLost };
        await vm.Connecting;
        Assert.Equal(Strings.SessionLost, vm.Error);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task Login_refusals_from_the_server_show_their_message()
    {
        var vm = new LoginViewModel((_, _, _) => throw new Installer.Core.Vault.SessionBusyException("Tài khoản \"nv1\" đang mở trên máy PC2"), _ => throw new Installer.Core.Vault.GuestDisabledException(),
            _ => Task.CompletedTask, () => null);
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
    public void Server_admin_without_key_gets_the_notice()
    {
        var app = new AppServices(_root);
        app.OnLoggedIn(Session(AccountRole.Admin));
        Assert.Equal(Strings.ServerAdminLater, Assert.IsType<NoticeViewModel>(app.Main.Current).Text);
    }

    [Fact]
    public async Task Server_admin_with_key_lands_on_dashboard_with_admin_items_and_no_install_item()
    {
        var app = new AppServices(_root);
        var s = Session(AccountRole.Admin) with { Data = new MemData(), Admin = new FakeServerAdmin() };
        Assert.True(s.IsAdmin);
        Assert.False(AppServices.WaitsForKey(s));                 // with the key: the normal login path, no notice
        Assert.True(AppServices.WaitsForKey(Session(AccountRole.Admin)));

        app.ShowPackages(s, Report());
        await Until(() => app.Main.Current is DashboardViewModel);
        Assert.IsType<DashboardViewModel>(app.Main.Current);
        var home = app.Main.Home!;
        Assert.True(home.CanOpenAdmin);
        Assert.True(home.CanOpenMachines);
        Assert.True(home.CanOpenRepair);
        Assert.True(home.CanOpenDashboard);
        Assert.False(home.CanInstall);

        home.OpenAdminCommand.Execute(null);
        var admin = Assert.IsType<AdminViewModel>(app.Main.Current);
        await admin.InitialLoad;
        Assert.True(admin.IsServer);
        Assert.Equal("sadmin", Assert.Single(admin.Users).Username);
        admin.NewUnit = "Viet Tri";                              // a save shows at once on the side panel
        await admin.AddUnitCommand.ExecuteAsync(null);
        Assert.Null(admin.Error);
        Assert.Contains("phiên bản 1", app.Main.VaultInfo);

        // the install list is not theirs: coming back lands on Tổng quan again
        admin.BackCommand.Execute(null);
        await Until(() => app.Main.Current is DashboardViewModel);
        Assert.IsType<DashboardViewModel>(app.Main.Current);

        // the "Driver" tile opens Quản trị on its Driver tab
        ((DashboardViewModel)app.Main.Current).OpenDriversCommand.Execute(null);
        Assert.Equal(AdminViewModel.DriverTabIndex, Assert.IsType<AdminViewModel>(app.Main.Current).SelectedTabIndex);
        app.Main.Home!.OpenDashboardCommand.Execute(null);
        await Until(() => app.Main.Current is DashboardViewModel);

        app.Main.Home!.OpenMachinesCommand.Execute(null);
        Assert.True(Assert.IsType<MachinesViewModel>(app.Main.Current).IsAdmin);
    }

    [Fact]
    public async Task Unit_account_whose_unit_left_the_list_is_flagged_and_still_logs_in()
    {
        var b = new FakeServerAdmin();
        b.Accounts.Add(new("cu", AccountRole.Unit, "ThanhCu", true, null));
        var vm = new AdminViewModel(b, () => null, () => null, _ => true, () => { }, deferLoad: true);
        await vm.InitialLoad;
        var cu = vm.Users.Single(u => u.Username == "cu");
        Assert.True(cu.UnitMissing);
        Assert.Equal("⚠ Đơn vị đã bị xóa khỏi danh sách", AdminUserRow.UnitMissingText);
        Assert.Equal(("ThanhCu", true), (cu.UnitText, cu.MustChange));
        Assert.False(vm.Users.Single(u => u.Username == "sadmin").UnitMissing);

        // login still works: the setup screen gets the account's own unit, locked, and continues with it although it left the list
        Assert.Equal("ThanhCu", Session(AccountRole.Unit, unit: "ThanhCu").LockedUnit);
        SessionInfo? done = null;
        var setup = new SessionSetupViewModel("PC1", null, false, null, _ => { }, i => done = i, units: new[] { "LamThao" }, lockedUnit: "ThanhCu");
        Assert.Equal(("ThanhCu", true), (setup.Unit, setup.IsUnitLocked));
        setup.ContinueCommand.Execute(null);
        Assert.Null(setup.Error);
        Assert.Equal("ThanhCu", done!.Unit);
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

    [Fact]
    public void Notice_logout_button_goes_back_to_login_and_forced_change_and_role_text_are_flagged()
    {
        var app = new AppServices(_root);
        app.OnLoggedIn(Session(AccountRole.Admin));
        var notice = Assert.IsType<NoticeViewModel>(app.Main.Current);
        notice.LogoutCommand.Execute(null);
        Assert.IsType<LoginViewModel>(app.Main.Current);

        app.OnLoggedIn(Session(AccountRole.Centre, mustChange: true));
        Assert.True(Assert.IsType<ChangePasswordViewModel>(app.Main.Current).IsForced);
        Assert.False(new ChangePasswordViewModel("a", (_, _) => null, () => { }).IsForced);

        foreach (var (role, text) in new[] { (AccountRole.Centre, "Cán bộ trung tâm"), (AccountRole.Unit, "Cán bộ đơn vị"),
                                             (AccountRole.Guest, "Chưa đăng nhập"), (AccountRole.Admin, "Quản trị") })
        {
            app.ShowPackages(Session(role, unit: role == AccountRole.Unit ? "LamThao" : null), Report());
            Assert.Equal(text, app.Main.Home!.RoleText);
        }
    }

    [Fact]
    public async Task A_unit_account_on_another_units_machine_is_asked_and_only_a_move_changes_the_machine()
    {
        var app = new AppServices(_root);
        var cache = new LastScanCache(Guid.NewGuid(), new byte[32], Path.Combine(_root, "cache"));
        cache.Save(Report() with { Unit = "LamThao" });
        app.Prepare = _ => new(cache, "SN1", cache.Load("SN1", "PC1"), null, null, false);
        string? asked = null;
        app.AskMoveMachine = (machine, own) => { asked = $"{machine} > {own}"; return false; };   // only helping
        await app.OnLoggedIn(Session(AccountRole.Unit, unit: "VietTri"));
        Assert.Equal("LamThao > VietTri", asked);
        Assert.Equal("LamThao", app.Main.Home!.UnitText);
        Assert.Equal("LamThao", cache.Load("SN1", "PC1")!.Unit);

        app.AskMoveMachine = (_, _) => true;                                                         // moved for good
        await app.OnLoggedIn(Session(AccountRole.Unit, unit: "VietTri"));
        Assert.Equal(("VietTri", "VietTri"), (app.Main.Home!.UnitText, cache.Load("SN1", "PC1")!.Unit));

        asked = null; app.AskMoveMachine = (m, o) => { asked = m; return true; };
        await app.OnLoggedIn(Session(AccountRole.Unit, unit: "VietTri"));                           // its own machine now: no question
        Assert.Null(asked);
    }

    [Fact]
    public async Task Doi_don_vi_moves_the_machine_at_once_and_keeps_it_in_the_cache()
    {
        var app = new AppServices(_root);
        var cache = new LastScanCache(Guid.NewGuid(), new byte[32], Path.Combine(_root, "cache2"));
        cache.Save(Report() with { Unit = "LamThao" });
        app.Prepare = _ => new(cache, "SN1", cache.Load("SN1", "PC1"), null, null, false);
        await app.OnLoggedIn(Session(AccountRole.Centre));
        Assert.True(app.Main.Home!.CanChangeUnit);
        ChangeUnitViewModel? shown = null;
        app.ShowDialog = d => { shown = (ChangeUnitViewModel)d; shown.Unit = "VietTri"; shown.SaveCommand.Execute(null); return shown.Result != null; };
        app.Main.Home.ChangeUnitCommand.Execute(null);
        Assert.Equal("LamThao", shown!.CurrentUnit);
        Assert.Equal(("VietTri", "VietTri"), (app.Main.Home!.UnitText, cache.Load("SN1", "PC1")!.Unit));
    }

    [Fact]
    public void Doi_don_vi_box_checks_the_unit_list_and_locks_a_unit_account()
    {
        var units = new List<string> { "LamThao", "VietTri" };
        var vm = new ChangeUnitViewModel("LamThao", "PC1", "Dell", units, false, null, false, _ => { });
        vm.Unit = "Khac"; vm.SaveCommand.Execute(null);
        Assert.Contains("không có trong danh sách", vm.Error);
        vm.Unit = "lamthao"; vm.SaveCommand.Execute(null);
        Assert.Equal("Máy đang thuộc LamThao.", vm.Error);                                          // nothing to change
        vm.Unit = "viettri"; vm.SaveCommand.Execute(null);
        Assert.Equal(("VietTri", (string?)null), vm.Result);

        var renamed = "";
        var own = new ChangeUnitViewModel("LamThao", "PC1", null, units, false, "VietTri", false, n => renamed = n) { WantRename = true, NewName = "vt-tt-01" };
        Assert.Equal(("VietTri", true), (own.Unit, own.IsUnitLocked));
        own.SaveCommand.Execute(null);
        Assert.Equal(("VietTri", "VT-TT-01"), (own.Result!.Value.Unit, own.Result.Value.NewName));
        Assert.Equal("VT-TT-01", renamed);
    }

    static PackageEntry Pkg() => new("id-a", "A", "1.0", InstallerType.Zip, "a.zip", "", null, 60,
        new DetectRule(null, "^A$"), new(), new(), new(), "b.enc", "00", "AA==");

    [Fact]
    public void Lost_session_stops_the_queue_and_stale_screens_cannot_resume_it()
    {
        var app = new AppServices(_root);
        app.ShowPackages(Session(AccountRole.Centre), Report());
        app.Main.Home!.ChangePasswordCommand.Execute(null);
        var stale = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        var never = new TaskCompletionSource<Installer.Core.Install.InstallOutcome>();
        var queue = new QueueInstallViewModel("Cài đặt", new[] { Pkg() }, (_, _, _) => never.Task, () => { });
        app.Main.BackgroundQueue = queue;                       // minimised into the corner card

        app.LoseSession();
        Assert.Null(app.Main.BackgroundQueue);
        Assert.Equal(QueueInstallViewModel.CancellingText, queue.Step);
        Assert.Equal(Strings.SessionLost, Assert.IsType<LoginViewModel>(app.Main.Current).Error);
        Assert.Null(app.Main.Home);

        stale.BackCommand.Execute(null);                        // the old session's Back rebuilds nothing
        Assert.IsType<LoginViewModel>(app.Main.Current);
        Assert.Null(app.Main.Home);
        never.SetResult(new(Installer.Core.Install.InstallStatus.Failed, null, "x"));
    }

    [Fact]
    public async Task A_server_call_that_never_answers_times_out_as_unreachable()
    {
        var ex = Assert.Throws<ServerUnreachableException>(() =>
            AppServices.Bounded<int>(async ct => { await Task.Delay(Timeout.Infinite, ct); return 0; }, TimeSpan.FromMilliseconds(50)));
        Assert.Equal(Strings.ServerUnreachable, ex.Message);
        Assert.Equal(TimeSpan.FromSeconds(30), AppServices.ServerCallTimeout);

        // the change screen stays usable: busy while the call runs, then the error and a free button
        var gate = new TaskCompletionSource();
        var vm = new ChangePasswordViewModel("nv1", (_, _) => { gate.Task.Wait(); return Strings.ServerUnreachable; }, () => { });
        vm.Current = "cu"; vm.Next = "moi"; vm.Confirm = "moi";
        var saving = vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        gate.SetResult();
        await saving;
        Assert.False(vm.IsBusy);
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
    }

    [Fact]
    public async Task Unreachable_sign_in_offers_retry()
    {
        var vm = new LoginViewModel((_, _, _) => throw new ServerUnreachableException(Strings.ServerUnreachable), null, _ => Task.CompletedTask, () => null);
        await vm.Connecting;
        Assert.False(vm.CanRetry);
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
        Assert.True(vm.CanRetry);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Retry_really_reconnects_after_a_lost_session_or_an_unreachable_sign_in()
    {
        var connects = 0;
        // a client whose every call is refused (loopback port 1)
        var app = new AppServices(_root, _ => { connects++; return new ServerClient(new System.Net.Http.HttpClient { BaseAddress = new Uri("https://127.0.0.1:1/") }); });
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        await login.Connecting;
        Assert.Equal(1, connects);

        app.LoseSession();
        login = Assert.IsType<LoginViewModel>(app.Main.Current);
        await login.Connecting;
        Assert.Equal(2, connects);

        login.Username = "nv1"; login.Password = "pw";
        await login.LoginCommand.ExecuteAsync(null);          // connected, but the sign-in itself cannot reach the server
        Assert.Equal(Strings.ServerUnreachable, login.Error);
        Assert.True(login.CanRetry);
        await login.RetryCommand.ExecuteAsync(null);
        Assert.Equal(3, connects);
    }

    /// <summary>Answers the guest login (403 while <see cref="On"/> is false) and the catalog.</summary>
    sealed class GuestServer(CatalogView catalog) : System.Net.Http.HttpMessageHandler
    {
        public bool On;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(r.RequestUri!.AbsolutePath switch
            {
                "/api/login/guest" when On => Json(new LoginResponse("t", AccountRole.Guest, null, false)),
                "/api/login/guest" => new(System.Net.HttpStatusCode.Forbidden),
                "/api/catalog" => Json(catalog),
                _ => new(System.Net.HttpStatusCode.NotFound),
            });
        static System.Net.Http.HttpResponseMessage Json<T>(T x) => new() { Content = System.Net.Http.Json.JsonContent.Create(x) };
    }

    [Fact]
    public async Task Server_login_offers_guest_and_the_server_switch_decides()
    {
        var (priv, pub) = Installer.Core.Crypto.CatalogSigner.NewKeyPair();
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(_root, ServerConfig.FileName),
            $$"""{"addresses":["127.0.0.1"],"port":1,"pin_sha256_b64":"AA==","vault_id":"{{id}}","signing_public_key_b64":"{{Convert.ToBase64String(pub)}}"}""");
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(Catalog.Empty(), id), priv);
        var server = new GuestServer(new CatalogView(json, sig, new()));
        var app = new AppServices(_root, _ => new ServerClient(new System.Net.Http.HttpClient(server) { BaseAddress = new Uri("https://may-chu/") }), StateDir);
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        await login.Connecting;
        Assert.True(login.GuestAvailable);

        await login.GuestLoginCommand.ExecuteAsync(null);
        Assert.Equal(Strings.GuestDisabled, login.Error);
        Assert.Same(login, app.Main.Current);

        // the button runs GuestSignIn; called directly because what follows a login scans the real machine
        server.On = true;
        var s = app.GuestSignIn(() => { });
        Assert.Equal((AccountRole.Guest, Strings.GuestName), (s.Role, s.Username));
        Assert.Null(s.Admin);
    }

    string StateDir => Path.Combine(_root, "state");

    /// <summary>Lets every account in and counts the sessions still open; serves the catalog and the server list it is given.</summary>
    sealed class AnyServer : System.Net.Http.HttpMessageHandler
    {
        public AccountRole Role = AccountRole.Centre;
        public bool MustChange;
        public CatalogView? View;
        public SignedJson? List;
        public int Open;
        /// <summary>When set, the catalog / logout answer waits for it (cancelling does not free it).</summary>
        public Task? CatalogGate, LogoutGate;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/api/catalog" && CatalogGate is { } c) await c;
            if (path == "/api/logout" && LogoutGate is { } l) await l;
            if (path.StartsWith("/api/login")) Open++;
            if (path == "/api/logout") Open--;
            return path switch
            {
                "/api/login" or "/api/login/guest" => Json(new LoginResponse("t", Role, null, MustChange)),
                "/api/catalog" when View != null => Json(View),
                "/api/server-config" when List != null => Json(List),
                "/api/logout" or "/api/password" => new(System.Net.HttpStatusCode.NoContent),
                _ => new(System.Net.HttpStatusCode.NotFound),
            };
        }
        static System.Net.Http.HttpResponseMessage Json<T>(T x) => new() { Content = System.Net.Http.Json.JsonContent.Create(x) };
    }

    /// <summary>An app over <paramref name="server"/>, pinned to a fresh key; the catalogs and lists it accepts are signed with Priv.</summary>
    (AppServices App, byte[] Priv, ServerConfig Cfg) Pinned(AnyServer server)
    {
        var (priv, pub) = Installer.Core.Crypto.CatalogSigner.NewKeyPair();
        var cfg = new ServerConfig(new() { "127.0.0.1" }, 8443, Convert.ToBase64String(new byte[32]), Guid.NewGuid(), Convert.ToBase64String(pub));
        File.WriteAllText(Path.Combine(_root, ServerConfig.FileName), System.Text.Json.JsonSerializer.Serialize(cfg, Json.Options));
        return (new AppServices(_root, _ => new ServerClient(new System.Net.Http.HttpClient(server) { BaseAddress = new Uri("https://may-chu/") }), StateDir), priv, cfg);
    }

    static CatalogView View(int version, Guid vault, byte[] priv)
    {
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(Catalog.Empty() with { Version = version }, vault), priv);
        return new CatalogView(json, sig, new());
    }

    [Theory]
    [InlineData(AccountRole.Guest)]
    [InlineData(AccountRole.Unit)]
    [InlineData(AccountRole.Centre)]
    [InlineData(AccountRole.Admin)]
    public async Task A_login_with_an_older_catalog_is_refused_and_leaves_no_session(AccountRole role)
    {
        var server = new AnyServer { Role = role };
        var (app, priv, cfg) = Pinned(server);
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        ClientSession In() => role == AccountRole.Guest ? app.GuestSignIn(() => { }) : app.SignIn("nv1", "pw", () => { });

        server.View = View(5, cfg.VaultId, priv);
        Assert.Equal(5, In().Catalog.Version);
        app.Logout();
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        await app.Ending;
        Assert.Equal(0, server.Open);

        server.View = View(4, cfg.VaultId, priv);
        Assert.Equal(string.Format(Strings.CatalogRolledBack, 4, 5), Assert.Throws<VaultTamperedException>(() => In()).Message);
        Assert.Equal(0, server.Open);

        server.View = View(6, cfg.VaultId, priv);                       // the same screen can log in again at once
        Assert.Equal(6, In().Catalog.Version);
        Assert.Equal(6, ClientState.Load(Convert.FromBase64String(cfg.SigningPublicKeyB64), StateDir).CatalogVersion);
    }

    [Fact]
    public async Task After_a_forced_password_change_an_older_catalog_goes_back_to_login_without_a_session()
    {
        var server = new AnyServer { MustChange = true };
        var (app, priv, cfg) = Pinned(server);
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        ClientState.Load(Convert.FromBase64String(cfg.SigningPublicKeyB64), StateDir).RaiseCatalog(5);
        server.View = View(4, cfg.VaultId, priv);

        await app.OnLoggedIn(app.SignIn("nv1", "pw", () => { }));                        // the catalog comes only after the change
        Assert.Equal(1, server.Open);
        var change = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        change.Current = "pw"; change.Next = "mat-khau-moi"; change.Confirm = "mat-khau-moi";
        await change.SaveCommand.ExecuteAsync(null);
        change.BackCommand.Execute(null);
        change.BackCommand.Execute(null);                               // a second click while the catalog is on its way changes nothing
        await Until(() => app.Main.Current is LoginViewModel);
        Assert.Equal(string.Format(Strings.CatalogRolledBack, 4, 5), Assert.IsType<LoginViewModel>(app.Main.Current).Error);
        Assert.Equal(0, server.Open);
    }

    [Fact]
    public async Task Leaving_the_forced_change_without_changing_ends_the_server_session_off_the_ui_thread()
    {
        var gate = new TaskCompletionSource();
        var server = new AnyServer { MustChange = true, LogoutGate = gate.Task };
        var (app, _, _) = Pinned(server);
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        await app.OnLoggedIn(app.SignIn("nv1", "pw", () => { }));
        Assert.Equal(1, server.Open);
        Assert.IsType<ChangePasswordViewModel>(app.Main.Current).BackCommand.Execute(null);
        Assert.IsType<LoginViewModel>(app.Main.Current);                // at once, while the server still has not answered
        Assert.Equal(1, server.Open);
        gate.SetResult();
        await Until(() => server.Open == 0);
        Assert.Equal(0, server.Open);
    }

    [Fact]
    public async Task Logout_shows_the_login_at_once_and_clears_the_old_session()
    {
        var gate = new TaskCompletionSource();
        var server = new AnyServer { LogoutGate = gate.Task };
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        app.ShowPackages(app.SignIn("nv1", "pw", () => { }), Report());
        var done = new QueueInstallViewModel("Cài đặt", Array.Empty<PackageEntry>(), (_, _, _) => throw new NotSupportedException(), () => { });
        await done.Completion;
        app.Main.BackgroundQueue = done;                                // a finished queue still on its corner card
        Assert.True(app.Main.ShowShell);

        app.Main.LogoutCommand.Execute(null);
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);    // at once, while the server still has not answered
        Assert.Equal(("", "", (string?)null), (login.Username, login.Password, login.Error));
        Assert.False(app.Main.ShowShell);
        Assert.Null(app.Main.Home);
        Assert.Null(app.Main.BackgroundQueue);
        Assert.Null(app.Main.VaultInfo);
        Assert.Equal(1, server.Open);
        gate.SetResult();
        await app.Ending;
        Assert.Equal(0, server.Open);
        Assert.Same(login, app.Main.Current);
    }

    [Fact]
    public async Task What_the_old_session_was_still_reading_never_reaches_the_next_one()
    {
        var old = new MemData { Gate = new(false), Repairs = { new RepairRecord("r1", "LamThao", "PC1", "SN1 |  | ", DateTime.Today, "nv1", "Hỏng nguồn", null, null, null, null) } };
        old.Book.Add(new ScanBookEntry(DateTimeOffset.Now, "nv1", "HoaBinh", "PC2", "HP", "Pro", "SN2", new(), new()));
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => old.Gate.Set());   // safety: a regression fails instead of hanging
        var app = new AppServices(_root);
        app.ShowPackages(Session(AccountRole.Centre) with { Data = old }, Report());   // both badges are being counted
        app.Main.Home!.OpenDashboardCommand.Execute(null);                             // and Tổng quan is being read

        app.Main.LogoutCommand.Execute(null);
        app.ShowPackages(Session(AccountRole.Centre) with { Data = new MemData() }, Report());
        var home = app.Main.Home!;
        old.Gate.Set();
        await Until(() => old.Calls >= 5);
        await Task.Delay(200);
        Assert.Same(home, app.Main.Current);
        Assert.Null(home.RepairBadge);
        Assert.Null(home.PendingBadge);
    }

    [Fact]
    public async Task A_rescan_still_running_at_logout_keeps_nothing()
    {
        var app = new AppServices(_root);
        var data = new MemData(); var repo = new LogRepo();
        var s = Session(AccountRole.Centre) with { Data = data, Repo = repo };
        var kept = new List<ScanReport>();
        await app.ScanAndKeep(s, () => Task.FromResult(Report()), kept.Add);
        await Until(() => data.Book.Count == 1 && repo.Logged.Count == 1);
        Assert.Equal((1, 1, 1), (kept.Count, data.Book.Count, repo.Logged.Count));

        var scan = new TaskCompletionSource<ScanReport>();
        var run = app.ScanAndKeep(s, () => scan.Task, kept.Add);
        app.Logout();
        scan.SetResult(Report());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Task.Delay(100);
        Assert.Equal((1, 1, 1), (kept.Count, data.Book.Count, repo.Logged.Count));
    }

    [Fact]
    public async Task Ending_waits_for_a_heartbeat_in_flight_only_to_free_a_folder_lock()
    {
        using var gate = new ManualResetEventSlim(false);
        using var beating = new SemaphoreSlim(0);
        System.Threading.Timer Beat() => new(_ => { beating.Release(); gate.Wait(TimeSpan.FromSeconds(20)); }, null, 0, Timeout.Infinite);

        var server = new AnyServer();
        var client = new ServerClient(new System.Net.Http.HttpClient(server) { BaseAddress = new Uri("https://may-chu/") });
        await client.LoginAsync("nv1", "pw", "PC1", "M1");
        var beat = Beat();
        await beating.WaitAsync();
        await AppServices.End(beat, null, client, null).WaitAsync(TimeSpan.FromSeconds(10));   // server: logs out at once
        Assert.Equal(0, server.Open);

        var released = false;
        beat = Beat();
        await beating.WaitAsync();
        var end = AppServices.End(beat, () => released = true, null, null);
        await Task.Delay(200);
        Assert.False(released);                                         // the beat would write the released lock back
        gate.Set();
        await end.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(released);
    }

    [Fact]
    public async Task A_lost_session_found_out_after_the_logout_does_not_disturb_the_next_login()
    {
        var app = new AppServices(_root);
        var lost = app.Live(app.LoseSession);           // what the heartbeat of this session would post to the window
        app.Logout();
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        lost();
        Assert.Same(login, app.Main.Current);
        await login.Connecting;
        Assert.NotEqual(Strings.SessionLost, login.Error);
    }

    [Fact]
    public async Task A_catalog_that_fails_after_the_session_was_lost_does_not_log_out_the_next_session()
    {
        var gate = new TaskCompletionSource();
        var server = new AnyServer { MustChange = true, CatalogGate = gate.Task };   // no View: the catalog ends in 404
        var (app, _, _) = Pinned(server);
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        await app.OnLoggedIn(app.SignIn("nv1", "pw", () => { }));
        var change = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        change.Current = "pw"; change.Next = "mat-khau-moi"; change.Confirm = "mat-khau-moi";
        await change.SaveCommand.ExecuteAsync(null);
        change.BackCommand.Execute(null);                               // the catalog is on its way
        await Task.Delay(50);
        app.LoseSession();
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        app.SignIn("nv2", "pw", () => { });
        Assert.Equal(2, server.Open);
        gate.SetResult();
        await Task.Delay(300);
        Assert.Equal(2, server.Open);                                   // nv2 is still logged in
    }

    sealed class Catching : SynchronizationContext
    {
        public int Thrown;
        public override void Post(SendOrPostCallback d, object? state) => Run(() => d(state));
        /// <summary>Like the window's dispatcher: what runs here goes on here, and an exception is reported instead of ending the process.</summary>
        public void Run(Action a)
        {
            var old = Current;
            SetSynchronizationContext(this);
            try { a(); } catch (Exception) { Thrown++; } finally { SetSynchronizationContext(old); }
        }
    }

    [Fact]
    public async Task Quay_lai_after_the_change_works_again_when_entering_failed()
    {
        var server = new AnyServer { MustChange = true };
        var (app, priv, cfg) = Pinned(server);
        app.Prepare = _ => Nothing();
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        server.View = View(5, cfg.VaultId, priv);
        await app.OnLoggedIn(app.SignIn("nv1", "pw", () => { }));
        var change = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        change.Current = "pw"; change.Next = "mat-khau-moi"; change.Confirm = "mat-khau-moi";
        app.Main.PropertyChanging += (_, e) => { if (e.PropertyName == "VaultInfo") throw new InvalidOperationException("OnLoggedIn"); };
        var ctx = new Catching();
        ctx.Run(() => change.SaveCommand.Execute(null));   // goes on by itself
        foreach (var n in new[] { 1, 2, 3 })
        {
            if (n > 1) ctx.Run(() => change.BackCommand.Execute(null));
            await Until(() => ctx.Thrown == n);
            Assert.Equal(n, ctx.Thrown);
            Assert.Same(change, app.Main.Current);
            Assert.True(change.Done);
        }
    }

    [Fact]
    public async Task After_login_a_newer_signed_server_list_replaces_server_json_and_the_session_goes_on()
    {
        var server = new AnyServer { MustChange = true };               // stops at the password screen: nothing scans this machine
        var (app, priv, cfg) = Pinned(server);
        var (json, sig) = ServerList.Sign(new(cfg with { Addresses = new() { "10.0.0.9" } }, 2), priv);
        server.List = new SignedJson(json, sig);
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        await login.Connecting;
        login.Username = "nv1"; login.Password = "pw";
        await login.LoginCommand.ExecuteAsync(null);
        Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        await app.ServerListUpdate;
        Assert.Equal("10.0.0.9", ServerConfig.TryLoad(_root)!.Addresses.Single());
        Assert.Equal(1, server.Open);

        server.List = null;                                             // 404: ignored
        await app.UpdateServerListAsync();
        Assert.Equal("10.0.0.9", ServerConfig.TryLoad(_root)!.Addresses.Single());
    }

    static string Steps(LoginViewModel vm) => LoginViewModelTests.Steps(vm);

    /// <summary>A machine never scanned: the login ends on "Thông tin máy cài đặt".</summary>
    static AppServices.Prepared Nothing() => new(new LastScanCache(Guid.NewGuid(), new byte[32]), "SN1", null, null, null, false);

    [Fact]
    public async Task The_password_is_sent_only_after_the_update_check_and_every_step_is_shown_when_it_happens()
    {
        var check = new TaskCompletionSource<bool>();
        using var account = new ManualResetEventSlim(false);
        using var catalog = new ManualResetEventSlim(false);
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => { check.TrySetResult(true); });   // safety: a regression fails instead of hanging
        var prepared = new TaskCompletionSource();
        var sent = new List<string>();
        var vm = new LoginViewModel((user, pw, accountOk) =>
        {
            sent.Add(user + "/" + pw);
            account.Wait(TimeSpan.FromSeconds(10));
            accountOk();
            catalog.Wait(TimeSpan.FromSeconds(10));
            return Session(AccountRole.Centre);
        }, null, _ => prepared.Task, () => null, () => check.Task);
        Assert.False(vm.IsBusy);                                        // the form is free from the first moment
        vm.Username = "nv1"; vm.Password = "pw";
        var login = vm.LoginCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.Equal("", vm.Password);
        await Task.Delay(50);
        Assert.Empty(sent);
        Assert.Equal("›Kết nối máy chủ ·Kiểm tra tài khoản ·Tải danh mục phần mềm ·Chuẩn bị thông tin máy", Steps(vm));

        check.SetResult(true);
        await Until(() => sent.Count == 1);
        Assert.Equal("nv1/pw", Assert.Single(sent));
        Assert.Equal("✓Kết nối máy chủ ›Kiểm tra tài khoản ·Tải danh mục phần mềm ·Chuẩn bị thông tin máy", Steps(vm));
        account.Set();
        await Until(() => Steps(vm).Contains("›Tải"));
        Assert.Equal("✓Kết nối máy chủ ✓Kiểm tra tài khoản ›Tải danh mục phần mềm ·Chuẩn bị thông tin máy", Steps(vm));
        Assert.Equal(62.5, vm.Card!.Percent);
        catalog.Set();
        await Until(() => Steps(vm).Contains("›Chuẩn"));
        Assert.Equal("✓Kết nối máy chủ ✓Kiểm tra tài khoản ✓Tải danh mục phần mềm ›Chuẩn bị thông tin máy", Steps(vm));
        Assert.True(vm.IsBusy);
        prepared.SetResult();
        await login;
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_newer_release_takes_over_before_any_login_call_and_the_form_keeps_the_name()
    {
        var sent = 0;
        var take = true;
        var vm = new LoginViewModel((_, _, _) => { sent++; return Session(AccountRole.Centre); }, _ => { sent++; return Session(AccountRole.Guest); },
            _ => Task.CompletedTask, () => null, () => Task.FromResult(!take));
        vm.Username = "nv1"; vm.Password = "pw";
        await vm.LoginCommand.ExecuteAsync(null);
        await vm.GuestLoginCommand.ExecuteAsync(null);
        Assert.Equal((0, "nv1", "", false, (string?)null), (sent, vm.Username, vm.Password, vm.IsBusy, vm.Error));
        take = false;                                                   // "Dùng bản hiện tại"
        vm.Password = "pw";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Pressing_twice_or_before_the_connection_is_there_logs_in_once_over_one_connection()
    {
        using var gate = new ManualResetEventSlim(false);
        var (connects, sent) = (0, 0);
        var vm = new LoginViewModel((_, _, _) => { Interlocked.Increment(ref sent); return Session(AccountRole.Centre); }, _ => { Interlocked.Increment(ref sent); return Session(AccountRole.Guest); },
            _ => Task.CompletedTask, () => { Interlocked.Increment(ref connects); gate.Wait(TimeSpan.FromSeconds(10)); return null; });
        vm.Username = "nv1"; vm.Password = "pw";
        var first = vm.LoginCommand.ExecuteAsync(null);
        var again = new[] { vm.LoginCommand.ExecuteAsync(null), vm.GuestLoginCommand.ExecuteAsync(null) };
        await Task.Delay(50);
        gate.Set();
        await Task.WhenAll(again.Append(first));
        Assert.Equal((1, 1), (connects, sent));
    }

    [Fact]
    public async Task The_machine_is_read_off_the_ui_thread_and_a_session_lost_meanwhile_opens_nothing()
    {
        var server = new AnyServer();
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        using var gate = new ManualResetEventSlim(false);
        using var reading = new SemaphoreSlim(0);
        app.Prepare = _ => { reading.Release(); gate.Wait(TimeSpan.FromSeconds(3)); return Nothing(); };
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        login.Username = "nv1"; login.Password = "pw";
        var entering = login.LoginCommand.ExecuteAsync(null);
        Assert.True(await reading.WaitAsync(TimeSpan.FromSeconds(10)));
        await Until(() => Steps(login).Contains("›Chuẩn"));
        Assert.False(gate.IsSet);
        Assert.Same(login, app.Main.Current);
        Assert.Equal(Strings.PreparingMachine, app.Main.CloseBlockedMessage);   // BitLocker may be half way
        app.Main.PrepareLimit = TimeSpan.Zero;                          // a step that hangs does not keep the window open for ever
        Assert.Null(app.Main.CloseBlockedMessage);
        app.Main.PrepareLimit = TimeSpan.FromMinutes(2);

        app.LoseSession();
        gate.Set();
        await entering;
        var next = Assert.IsType<LoginViewModel>(app.Main.Current);     // not the setup screen of the lost session
        Assert.NotSame(login, next);
        Assert.Null(app.Main.VaultInfo);
        Assert.Null(app.Main.CloseBlockedMessage);

        next.Username = "nv1"; next.Password = "pw";
        await next.LoginCommand.ExecuteAsync(null);
        Assert.IsType<SessionSetupViewModel>(app.Main.Current);
        app.Shutdown();
    }

    [Fact]
    public async Task A_login_that_fails_while_the_machine_is_prepared_leaves_no_session_behind()
    {
        var server = new AnyServer();
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        app.Prepare = _ => throw new InvalidOperationException("boom");
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        login.Username = "nv1"; login.Password = "pw";
        await login.LoginCommand.ExecuteAsync(null);
        await app.Ending;
        Assert.Same(login, app.Main.Current);
        Assert.Equal((Strings.Unexpected, "nv1", "", false), (login.Error, login.Username, login.Password, login.IsBusy));
        Assert.Equal(0, server.Open);

        app.Prepare = _ => Nothing();                                   // the same screen can log in again at once
        login.Password = "pw";
        await login.LoginCommand.ExecuteAsync(null);
        Assert.IsType<SessionSetupViewModel>(app.Main.Current);
        Assert.Equal(1, server.Open);
        app.Shutdown();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_login_that_fails_on_its_way_to_the_main_screen_goes_back_to_a_clean_login_screen(bool moved)
    {
        var server = new AnyServer();
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        app.Prepare = _ => Nothing() with { Cached = Report() with { Unit = "LamThao" } };
        System.ComponentModel.PropertyChangedEventHandler fail = (_, e) =>
        {
            if (moved ? e.PropertyName == "Current" && app.Main.Current is PackageListViewModel : e.PropertyName == "Home" && app.Main.Home != null) throw new InvalidOperationException("boom");
        };
        app.Main.PropertyChanged += fail;
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        login.Username = "nv1"; login.Password = "pw";
        await login.LoginCommand.ExecuteAsync(null);
        await app.Ending;
        var shown = Assert.IsType<LoginViewModel>(app.Main.Current);
        Assert.Equal(!moved, ReferenceEquals(login, shown));            // the name is kept when the form never went away
        await shown.Connecting;
        Assert.Equal(Strings.Unexpected, shown.Error);
        Assert.Null(app.Main.Home);
        Assert.Null(app.Main.VaultInfo);
        Assert.Equal(0, server.Open);

        app.Main.PropertyChanged -= fail;
        shown.Username = "nv1"; shown.Password = "pw";
        await shown.LoginCommand.ExecuteAsync(null);
        Assert.IsType<PackageListViewModel>(app.Main.Current);
        app.Shutdown();
    }

    [Fact]
    public async Task After_a_forced_change_the_card_shows_the_steps_that_are_left()
    {
        var gate = new TaskCompletionSource();
        var server = new AnyServer { MustChange = true, CatalogGate = gate.Task };
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        using var preparing = new ManualResetEventSlim(false);
        app.Prepare = _ => { preparing.Wait(TimeSpan.FromSeconds(10)); return Nothing(); };
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        await app.OnLoggedIn(app.SignIn("nv1", "pw", () => { }));
        var change = Assert.IsType<ChangePasswordViewModel>(app.Main.Current);
        change.Current = "pw"; change.Next = "mat-khau-moi"; change.Confirm = "mat-khau-moi";
        await change.SaveCommand.ExecuteAsync(null);
        change.BackCommand.Execute(null);
        var card = Assert.IsType<CardViewModel>(app.Main.Current);
        Assert.Equal("Đang vào hệ thống… Tải danh mục phần mềm: đang làm", card.Spoken);
        var told = new List<string?>();
        card.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        gate.SetResult();
        await Until(() => card.Steps![1].IsCurrent);
        Assert.Equal("Đang vào hệ thống… Chuẩn bị thông tin máy: đang làm", card.Spoken);
        Assert.Contains(nameof(card.Spoken), told);                     // what the screen reader announcement hangs on
        Assert.False(app.Main.ShowShell);
        preparing.Set();
        await Until(() => app.Main.Current is SessionSetupViewModel);
        Assert.IsType<SessionSetupViewModel>(app.Main.Current);
        app.Shutdown();
    }

    [Fact]
    public async Task The_account_step_is_done_when_the_server_let_it_in_not_when_the_catalog_is_there()
    {
        var gate = new TaskCompletionSource();
        var server = new AnyServer { CatalogGate = gate.Task };
        var (app, priv, cfg) = Pinned(server);
        server.View = View(5, cfg.VaultId, priv);
        app.Prepare = _ => Nothing();
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        var entering = login.GuestLoginCommand.ExecuteAsync(null);
        await Until(() => server.Open == 1 && login.Card is { Steps: not null } && Steps(login).Contains("›Tải"));
        Assert.Equal("✓Kết nối máy chủ ✓Kiểm tra tài khoản ›Tải danh mục phần mềm ·Chuẩn bị thông tin máy", Steps(login));
        gate.SetResult();
        await entering;
        app.Shutdown();
    }

    /// <summary>The server's machine data in memory; <see cref="Down"/> makes every call fail as "server unreachable".</summary>
    sealed class MemData : IMachineData
    {
        public bool Down, FailScanBook;
        /// <summary>When set, every call waits for it (a slow server); <see cref="Calls"/> counts the calls that got through.</summary>
        public ManualResetEventSlim? Gate;
        public int Calls;
        public List<SystemMachine> Master = new();
        public List<RepairRecord> Repairs = new();
        public List<ScanBookEntry> Book = new();
        T Up<T>(Func<T> f)
        {
            Gate?.Wait();
            Interlocked.Increment(ref Calls);
            return Down ? throw new ServerUnreachableException(Strings.ServerUnreachable) : f();
        }
        void Up(Action f) => Up(() => { f(); return 0; });
        public bool CanWriteMaster => false;
        public List<SystemMachine> ReadMaster() => Up(() => Master.ToList());
        public void SaveMaster(IEnumerable<SystemMachine> machines) => throw new UnauthorizedAccessException();
        public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() => Up<(DateTimeOffset, int)?>(() => null);
        public void RestoreMasterBackup() => throw new UnauthorizedAccessException();
        public bool MigrateMasterFromCsv(string csvPath) => false;
        public List<PendingEntry> ReadPending() => Up(() => new List<PendingEntry>());
        public void AddPending(IEnumerable<PendingEntry> add) => Up(() => { });
        public void RemovePending(IEnumerable<string> ids) => Up(() => { });
        public List<(string Ids, DateTimeOffset At)> ReadIgnored() => Up(() => new List<(string, DateTimeOffset)>());
        public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) => Up(() => { });
        public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() => Up(() => new List<(DateTimeOffset, SystemMachine)>());
        public void AppendRemoved(IEnumerable<SystemMachine> removed) => Up(() => { });
        public List<RepairRecord> ReadRepairs() => Up(() => Repairs.ToList());
        public void UpsertRepair(RepairRecord record) => Up(() => { });
        public void DeleteRepair(string id) => Up(() => { });
        public List<ScanBookEntry> ReadScanBook() => Up(() => Book.ToList());
        public void AppendScanBook(ScanBookEntry entry)
        {
            if (FailScanBook) throw new ServerUnreachableException(Strings.ServerUnreachable);
            Up(() => Book.Add(entry));
        }
    }

    sealed class LogRepo : IRepositorySource
    {
        public List<LogEntry> Logged = new();
        public Catalog Catalog => Catalog.Empty();
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public void WriteLog(LogEntry entry) => Logged.Add(entry);
    }

    [Fact]
    public async Task Centre_server_session_shows_the_machine_and_repair_items_with_admin_actions_disabled()
    {
        var app = new AppServices(_root);
        var data = new MemData();
        app.ShowPackages(Session(AccountRole.Centre) with { Data = data }, Report());
        var home = app.Main.Home!;
        Assert.True(home.CanOpenMachines);
        Assert.True(home.CanOpenRepair);
        Assert.True(home.CanOpenDashboard);
        Assert.False(home.CanOpenAdmin);
        Assert.True(home.CanRescan);
        Assert.True(home.CanChangePassword);
        Assert.Same(home, app.Main.Current);                  // reachable from the side panel, not landed on

        home.OpenDashboardCommand.Execute(null);
        await Until(() => app.Main.Current is DashboardViewModel);
        Assert.IsType<DashboardViewModel>(app.Main.Current);

        home.OpenMachinesCommand.Execute(null);
        var machines = Assert.IsType<MachinesViewModel>(app.Main.Current);
        await machines.LoadCommand.ExecuteAsync(null);
        Assert.False(machines.IsAdmin);
        Assert.False(machines.ApprovePendingCommand.CanExecute(null));
        Assert.False(machines.DiscardPendingCommand.CanExecute(null));
        Assert.False(machines.EditPendingCommand.CanExecute(null));
        Assert.False(machines.RestoreMasterBackupCommand.CanExecute(null));
        Assert.False(machines.AddPendingUnitsCommand.CanExecute(null));

        machines.BackCommand.Execute(null);
        home = app.Main.Home!;
        home.OpenRepairCommand.Execute(null);
        Assert.IsType<RepairViewModel>(app.Main.Current);
    }

    [Fact]
    public async Task Unit_and_guest_server_sessions_hide_them_but_their_scans_reach_the_scan_book()
    {
        var app = new AppServices(_root);
        foreach (var role in new[] { AccountRole.Unit, AccountRole.Guest })
        {
            var data = new MemData();
            var repo = new LogRepo();
            var s = Session(role, unit: role == AccountRole.Unit ? "LamThao" : null) with { Data = data, Repo = repo };
            app.ShowPackages(s, Report());
            var home = app.Main.Home!;
            Assert.False(home.CanOpenMachines);
            Assert.False(home.CanOpenRepair);
            Assert.False(home.CanOpenDashboard);
            Assert.False(home.CanOpenAdmin);

            await app.LogScan(s, Report());
            Assert.Equal(s.Username, Assert.Single(data.Book).User);

            // the server refusing it never fails the scan: the failure is logged and the scan line still written
            data.FailScanBook = true;
            await app.LogScan(s, Report());
            Assert.Single(data.Book);
            Assert.Contains(repo.Logged, e => e.Action == "scanbook" && e.Status == "failed" && e.Detail!.StartsWith("{"));   // the line itself, for the server
            Assert.Equal(2, repo.Logged.Count(e => e.Action == "scan"));
        }
    }

    [Fact]
    public void Setup_rename_check_reads_the_master_only_for_the_centre_in_server_mode()
    {
        foreach (var (role, reads) in new[] { (AccountRole.Unit, false), (AccountRole.Guest, false), (AccountRole.Centre, true) })
        {
            var data = new MemData();
            var check = AppServices.NameCheckFor(Session(role, unit: role == AccountRole.Unit ? "LamThao" : null) with { Data = data }, null);
            Assert.Equal(reads, check != null);
            check?.Invoke("ZZ-OTHER-PC");
            Assert.Equal(reads ? 1 : 0, data.Calls);
        }
    }

    [Fact]
    public async Task Machine_screen_keeps_its_rows_and_shows_the_message_when_the_server_is_unreachable()
    {
        var known = new SystemMachine("LamThao", "PC1", "SN1 |  | ");
        var data = new MemData { Master = { known } };
        data.Book.Add(new ScanBookEntry(DateTimeOffset.Now, "nv1", "LamThao", "PC1", "Dell", "Opti", "SN1", new(), new()));
        data.Book.Add(new ScanBookEntry(DateTimeOffset.Now, "nv1", "HoaBinh", "PC2", "HP", "Pro", "SN2", new(), new()));
        var vm = new MachinesViewModel(data, "nv1", false, new[] { "LamThao", "HoaBinh" }, null, () => null, _ => null, _ => true, () => { });
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal(2, vm.MachineRows.Count);
        var pending = vm.PendingImport.Count;
        Assert.True(pending > 0);

        data.Down = true;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
        Assert.Equal(2, vm.MachineRows.Count);
        Assert.Equal(2, vm.VisibleMachines.Count);
        Assert.Equal(pending, vm.PendingImport.Count);
        Assert.Equal(1, vm.MasterCount);
        Assert.False(vm.IsLoading);

        // Sổ sửa chữa: a failed save keeps the overview and says why
        data.Down = false;
        data.Repairs.Add(new RepairRecord("r1", "LamThao", "PC1", known.Ids, DateTime.Today, "nv1", "Hỏng nguồn", null, null, null, null));
        var repair = new RepairViewModel(data, "nv1", null, () => DateTime.Today, _ => null, _ => true, () => { });
        Assert.Single(repair.Rows);
        repair.Rows[0].IsChecked = true;
        data.Down = true;
        await repair.DeleteRowCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ServerUnreachable, repair.Error);
        Assert.Single(repair.Rows);
    }

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
    }

    [Fact]
    public async Task A_slow_or_unreachable_server_never_holds_up_the_window_and_a_failed_badge_count_is_not_retried()
    {
        var data = new MemData { Down = true, Gate = new(false) };
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => data.Gate.Set());   // safety: a regression fails instead of hanging
        var app = new AppServices(_root);
        var s = Session(AccountRole.Centre) with { Data = data };
        var clock = System.Diagnostics.Stopwatch.StartNew();

        app.ShowPackages(s, Report());                          // the Duyệt máy badge is counted in the background
        app.Main.Home!.OpenMachinesCommand.Execute(null);
        var machines = Assert.IsType<MachinesViewModel>(app.Main.Current);
        Assert.True(machines.IsLoading);
        machines.BackCommand.Execute(null);                     // home again while the server still has not answered
        Assert.Same(app.Main.Home, app.Main.Current);
        app.Main.Home!.OpenRepairCommand.Execute(null);
        Assert.IsType<RepairViewModel>(app.Main.Current);
        var scan = app.LogScan(s, Report());
        Assert.False(scan.IsCompleted);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());

        data.Gate.Set();                                        // the server answers: unreachable
        await scan;
        await Until(() => data.Calls >= 4 && !machines.IsLoading);
        Assert.Equal(Strings.ServerUnreachable, machines.Error);
        await Task.Delay(100);
        var calls = data.Calls;
        app.ShowPackages(s, Report());                          // the failed count is not tried again on every return home
        await Task.Delay(200);
        Assert.Equal(calls, data.Calls);
        Assert.Null(app.Main.Home!.PendingBadge);
    }

    /// <summary>A recording machine store whose SaveMaster / RemovePending can fail or wait, to check what the screens write and in which order.</summary>
    sealed class RecData : IMachineData
    {
        public List<SystemMachine> Master = new();
        public List<PendingEntry> Pending = new();
        public List<SystemMachine> Removed = new();
        public List<string> Calls = new();
        public bool FailSave, FailRemovePending;
        public List<RepairRecord> Repairs = new();
        public ManualResetEventSlim? UpsertGate;
        public ManualResetEventSlim? SaveGate;
        void Log(string s) { lock (Calls) Calls.Add(s); }
        static ServerUnreachableException Down() => new(Strings.ServerUnreachable);
        public bool CanWriteMaster => true;
        public List<SystemMachine> ReadMaster() => Master.ToList();
        public void SaveMaster(IEnumerable<SystemMachine> machines)
        {
            Log("SaveMaster"); SaveGate?.Wait();
            if (FailSave) throw Down();
            Master = machines.ToList();
        }
        public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() => null;
        public void RestoreMasterBackup() { }
        public bool MigrateMasterFromCsv(string csvPath) => false;
        public List<PendingEntry> ReadPending() => Pending.ToList();
        public void AddPending(IEnumerable<PendingEntry> add) { Log("AddPending"); Pending = MasterStore.MergePending(Pending.ToList(), add); }
        public void RemovePending(IEnumerable<string> ids)
        {
            Log("RemovePending");
            if (FailRemovePending) throw Down();
            MasterStore.RemoveCompatible(Pending, ids);
        }
        public List<(string Ids, DateTimeOffset At)> ReadIgnored() => new();
        public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) => Log("AppendIgnored");
        public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() => Removed.Select(m => (DateTimeOffset.Now, m)).ToList();
        public void AppendRemoved(IEnumerable<SystemMachine> removed) { Log("AppendRemoved"); Removed.AddRange(removed); }
        public List<RepairRecord> ReadRepairs() => Repairs.ToList();
        public void UpsertRepair(RepairRecord record) { Log("UpsertRepair"); UpsertGate?.Wait(); Repairs.Add(record); }
        public void DeleteRepair(string id) { }
        public List<ScanBookEntry> ReadScanBook() => new();
        public void AppendScanBook(ScanBookEntry entry) { }
    }

    const string Ids1 = "SN1 | 00:11:22:33:44:01 | D1", Ids2 = "SN2 | 00:11:22:33:44:02 | D2";

    static MachinesViewModel AdminScreen(RecData data, Func<object, bool>? dialog = null) =>
        new(data, "admin", true, new[] { "LamThao" }, null, () => null, _ => null, _ => true, () => { }, dialog);

    [Fact]
    public async Task Approve_on_a_blocked_server_returns_at_once_and_shows_unreachable_without_duplicates()
    {
        var data = new RecData();
        data.Pending.Add(new PendingEntry(DateTimeOffset.Now, "Nhập file", new SystemMachine("LamThao", "PC1", Ids1)));
        data.Pending.Add(new PendingEntry(DateTimeOffset.Now, "Nhập file", new SystemMachine("LamThao", "PC2", Ids2)));
        var vm = AdminScreen(data);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.PendingImport.Count);

        data.SaveGate = new ManualResetEventSlim(false); data.FailSave = true;
        vm.AllPendingChecked = true;   // nothing is ticked at first
        var run = vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.False(run.IsCompleted);                                  // the call returned while the server is still silent
        Assert.True(vm.IsBusy);
        Assert.False(vm.ApprovePendingCommand.CanExecute(null));
        Assert.False(vm.DiscardPendingCommand.CanExecute(null));
        data.SaveGate.Set();                                            // the server gives up
        await run;
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
        Assert.False(vm.IsBusy);
        Assert.Empty(data.Master);
        Assert.Equal(2, data.Pending.Count);                            // nothing was lost from the queue

        data.FailSave = false;                                          // the server is back: approve again
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal(new[] { Ids1, Ids2 }, data.Master.Select(m => m.Ids).OrderBy(x => x));
        Assert.Empty(data.Pending);
    }

    [Fact]
    public async Task Edit_pending_failing_remove_keeps_the_edited_entry()
    {
        var data = new RecData();
        data.Pending.Add(new PendingEntry(DateTimeOffset.Now, "Nhập file", new SystemMachine("LamThao", "PC1", Ids1)));
        var vm = AdminScreen(data, d =>
        {
            var e = Assert.IsType<EditPendingViewModel>(d);
            e.Serial = "SN9"; e.Mac = "00:11:22:33:44:09"; e.Disk = "D9";   // no identifier in common: the old entry must go
            e.SaveCommand.Execute(null);
            return e.Error is null;
        });
        await vm.LoadCommand.ExecuteAsync(null);
        data.FailRemovePending = true;
        await vm.EditPendingCommand.ExecuteAsync(Assert.Single(vm.PendingImport));
        Assert.Equal(Strings.ServerUnreachable, vm.Error);
        Assert.Equal(new[] { "AddPending", "RemovePending" }, data.Calls);
        Assert.Contains(data.Pending, p => p.Machine.Ids == "SN9 | 00:11:22:33:44:09 | D9" && p.Edited);   // a stale twin at worst, never a lost machine
    }

    [Fact]
    public async Task Delete_from_master_writes_removed_first()
    {
        var data = new RecData();
        data.Master.AddRange(new[] { new SystemMachine("LamThao", "PC1", Ids1), new SystemMachine("LamThao", "PC2", Ids2) });
        string? firstError = null; int rowsLeft = -1;
        var vm = AdminScreen(data, d =>
        {
            var m = Assert.IsType<MasterDataViewModel>(d);
            m.AllChecked = true;
            data.FailSave = true;
            Task.Run(() => m.DeleteCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            firstError = m.Error;
            data.FailSave = false;
            Task.Run(() => m.DeleteCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            rowsLeft = m.Rows.Count;
            return true;
        });
        await vm.OpenMasterCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ServerUnreachable, firstError);
        Assert.Equal(new[] { "AppendRemoved", "SaveMaster", "AppendRemoved", "SaveMaster" }, data.Calls);   // the log goes first, every time
        Assert.Empty(data.Master);
        Assert.Equal(0, rowsLeft);
        Assert.Equal(4, data.Removed.Count);                            // the failed attempt left stray entries: harmless, restorable
    }

    [Fact]
    public async Task Edit_pending_into_compatible_ids_only_adds_and_the_edited_entry_survives()
    {
        var data = new RecData();
        data.Pending.Add(new PendingEntry(DateTimeOffset.Now, "Nhập file", new SystemMachine("LamThao", "PC1", Ids1)));
        var vm = AdminScreen(data, d =>
        {
            var e = Assert.IsType<EditPendingViewModel>(d);
            e.Mac = ""; e.Disk = "";                                    // the serial stays: still the same machine
            e.SaveCommand.Execute(null);
            return e.Error is null;
        });
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.EditPendingCommand.ExecuteAsync(Assert.Single(vm.PendingImport));
        Assert.Null(vm.Error);
        Assert.Equal(new[] { "AddPending" }, data.Calls);               // a remove would drop the new entry too
        var p = Assert.Single(data.Pending);
        Assert.True(p.Edited);
        Assert.StartsWith("SN1", p.Machine.Ids);
        Assert.DoesNotContain("00:11", p.Machine.Ids);
    }

    [Fact]
    public async Task A_repair_save_blocks_logout_also_after_leaving_the_screen()
    {
        var data = new RecData { UpsertGate = new(false) };
        data.Repairs.Add(new RepairRecord("r1", "KeToan", "PC1", Ids1, DateTime.Today, "nv1", "Hỏng nguồn", null, null, null, null));
        var vm = new RepairViewModel(data, "nv1", null, () => DateTime.Today, _ => null, _ => true, () => { });
        var main = new MainViewModel();
        main.NavigateTo(vm);
        Assert.Null(main.CloseBlockedMessage);
        vm.Rows[0].IsChecked = true;
        vm.OpenCompleteCommand.Execute(null);
        var run = vm.CompleteCommand.ExecuteAsync(null);
        Assert.Equal("Đang lưu Sổ sửa chữa. Vui lòng đợi trước khi thoát.", main.CloseBlockedMessage);
        main.NavigateTo(new NoticeViewModel("trang khác"));
        Assert.False(main.LogoutCommand.CanExecute(null));
        data.UpsertGate.Set();
        await run;
        Assert.Null(main.CloseBlockedMessage);
        Assert.True(main.LogoutCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_dialog_closed_while_it_saves_keeps_the_machine_screen_busy_until_the_save_is_done()
    {
        var data = new RecData { SaveGate = new(false) };
        data.Removed.Add(new SystemMachine("LamThao", "PC1", Ids1));
        var vm = AdminScreen(data, d =>
        {
            var r = Assert.IsType<RemovedMachinesViewModel>(d);
            r.AllChecked = true;
            _ = r.RestoreCommand.ExecuteAsync(null);
            return false;                                               // closed while the restore runs
        });
        var main = new MainViewModel();
        main.NavigateTo(vm);
        var open = vm.OpenRemovedCommand.ExecuteAsync(null);
        await Until(() => data.Calls.Contains("SaveMaster"));
        Assert.Equal("Đang xử lý danh sách máy. Vui lòng đợi trước khi thoát.", main.CloseBlockedMessage);
        data.SaveGate.Set();
        await open;
        Assert.Null(main.CloseBlockedMessage);
        Assert.Equal("Đã khôi phục 1 máy vào Dữ liệu tổng", vm.Status);

        // "Chuyển sang sửa chữa…"
        data.UpsertGate = new(false);
        data.Pending.Add(new PendingEntry(DateTimeOffset.Now, "Nhập file", new SystemMachine("LamThao", "PC2", Ids2)));
        Task? save = null;
        vm = AdminScreen(data, d =>
        {
            var t = Assert.IsType<TransferToRepairViewModel>(d);
            t.Rows[0].Reason = "Hỏng nguồn";
            save = t.SaveCommand.ExecuteAsync(null);
            return false;
        });
        await vm.LoadCommand.ExecuteAsync(null);
        main.NavigateTo(vm);
        vm.AllPendingChecked = true;   // nothing is ticked at first
        vm.TransferToRepairCommand.Execute(null);
        Assert.NotNull(main.CloseBlockedMessage);
        data.UpsertGate.Set();
        await save!;
        Assert.Null(main.CloseBlockedMessage);
        Assert.Single(data.Repairs);
    }

    [Fact]
    public async Task May_da_xoa_stays_busy_from_the_click_to_the_rebuilt_list()
    {
        var data = new RecData();
        data.Removed.Add(new SystemMachine("LamThao", "PC1", Ids1));
        var inDialog = false;
        MachinesViewModel vm = null!;
        vm = AdminScreen(data, d =>
        {
            inDialog = vm.IsBusy;
            var r = (RemovedMachinesViewModel)d;
            r.AllChecked = true;
            _ = r.RestoreCommand.ExecuteAsync(null);
            return false;
        });
        var freed = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsBusy) && !vm.IsBusy) freed++; };
        await vm.OpenRemovedCommand.ExecuteAsync(null);
        Assert.Equal((true, 1), (inDialog, freed));                     // freed once, at the end: no other command slips in between
        Assert.Equal("Đã khôi phục 1 máy vào Dữ liệu tổng", vm.Status);
    }

    [Fact]
    public async Task Repair_form_cannot_be_changed_while_a_save_waits_for_the_server()
    {
        var data = new RecData();
        data.Repairs.Add(new RepairRecord("r1", "KeToan", "PC1", Ids1, DateTime.Today, "nv1", "Hỏng nguồn", null, null, null, null));
        var vm = new RepairViewModel(data, "nv1", null, () => DateTime.Today, _ => null, _ => true, () => { });
        vm.SearchText = "3C-52-82-11-AB-09"; vm.AcceptCommand.Execute(null);
        var card = Assert.Single(vm.Cards);
        vm.IntakeUnit = "TaiChinh"; card.ManualHost = "PTH-TC-05"; card.ManualSerial = "8CG1234XYZ"; card.Reason = "Thay ổ cứng";
        vm.Rows[0].IsChecked = true;
        Assert.True(vm.EditRowCommand.CanExecute(null));

        data.UpsertGate = new ManualResetEventSlim(false);
        var run = vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.False(run.IsCompleted);
        Assert.False(vm.EditRowCommand.CanExecute(null));
        Assert.False(vm.CancelEditCommand.CanExecute(null));
        vm.EditRowCommand.Execute(null);                                // refused: the form must not change under the save
        Assert.False(vm.IsEditing);
        data.UpsertGate.Set();
        await run;
        Assert.Null(vm.Error);
        Assert.Equal(new[] { "KeToan", "TaiChinh" }, data.Repairs.Select(r => r.Unit));
        Assert.Equal("PTH-TC-05", data.Repairs[1].Hostname);
    }
}
