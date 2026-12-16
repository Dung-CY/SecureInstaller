using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Tests.Drivers;
using Installer.Core.Vault;

namespace Installer.App.Tests;

/// <summary>"Máy in, máy scan" as the app wires it: a real vault in a temp folder over the fake PC of DeviceWorld. No real device is touched.</summary>
public class DevicesWiringTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_dev_" + Guid.NewGuid().ToString("N"));
    readonly string _root;
    readonly DeviceWorld _pc = new();
    readonly FakeRepairPlatform _repair;
    readonly FakeDriverPlatform _driver;
    readonly FakePage _page = new();

    public DevicesWiringTests()
    {
        _root = Path.Combine(_tmp, "Dự án 1");
        VaultStore.Create(_root, "admin", "pw-1234");
        (_repair, _driver) = (new(_pc), new(_pc));
    }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } File.Delete(_pc.File); }

    sealed class FakePage : ITestPage { public List<string> Printed = new(); public void Print(string printer) => Printed.Add(printer); }

    /// <summary>pnputil fails until the device was restarted once.</summary>
    sealed class FakeDriverPlatform(DeviceWorld pc) : IDriverPlatform
    {
        public int Adds;
        public Func<int> Exit = () => 1;
        public Task<int> AddDriverAsync(string infPath, CancellationToken ct) { Adds++; return Task.FromResult(Exit()); }
        public int ErrorCode(string id) => Convert.ToInt32(pc.Device(id)["ConfigManagerErrorCode"]);
        public IReadOnlyList<(string Name, string Port)> Printers() => ErrorCode(DeviceWorld.Parent) == 0 ? new[] { ("HP", "USB001") } : Array.Empty<(string, string)>();
        public bool SetDefault(string printer, string port) => true;
        public int ForceDriver(string infPath, string hardwareId, out bool reboot) { reboot = false; return 0; }
        public IReadOnlyList<string> DevicesWith(string hardwareId) => Array.Empty<string>();
        public (DateTime? Date, Version? Version) InstalledDriver(string deviceId) => (null, null);
        public IDisposable? Trust(string folder, string thumbprint) => null;
    }

    AppServices App(string? root = null) => new(root ?? _root)
    {
        Tools = new(_pc.Wmi, _pc.Health(), _repair, _driver, _page, () => TempWorkspace.Create(Path.Combine(_tmp, "work")), Path.Combine(_tmp, "reports.json")),
    };

    VaultSession Unlock() => VaultStore.Open(_root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow);
    static EncryptedLog Log(string root, VaultSession s, string fallback) => new(root, s.Store.Meta.VaultId, s.VaultKey, false, fallback);
    ClientSession Session(VaultSession v) => ClientSession.FromVault(v, new PortableRepositorySource(v, Log(_root, v, Path.Combine(_tmp, "fallback"))));
    List<LogEntry> Logs(VaultSession v) => EncryptedLog.ReadAll(Path.Combine(_root, "logs"), v.Store.Meta.VaultId, v.VaultKey).ToList();

    static LicenseInfo Lic => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());
    static ScanReport Report => new(DateTimeOffset.Now, new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()),
        new NetworkHistory(new(), true), Lic, Lic, new KeywordScanResult(new(), false, false), Unit: "LamThao");

    static async Task Until(Func<bool> ok) { for (var i = 0; i < 500 && !ok(); i++) await Task.Delay(20); Assert.True(ok()); }

    [Fact]
    public async Task A_device_the_vault_has_no_driver_for_is_said_to_be_reported_once_it_is_in_the_vault_log()
    {
        _pc.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 28u;
        var (app, v) = (App(), Unlock());
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        Assert.Same(page, app.Main.Home!.DevicesPage);
        await Until(() => page.Devices is [{ StateText: "Kho chưa có driver, đã báo quản trị" }]);
        Assert.True(page.HasAttention);
        Assert.Contains(Logs(v), e => e.Action == DriverReports.MissingAction && e.BiosSerial == "SN1" && e.Detail!.Contains("LamThao"));
    }

    [Fact]
    public async Task A_log_that_stays_on_this_PC_is_not_called_reported()
    {
        _pc.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 28u;
        File.WriteAllText(Path.Combine(_root, "logs"), "a file, not a folder");
        var (app, v) = (App(), Unlock());
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        await Until(() => page.Devices.Count == 1 && Directory.Exists(Path.Combine(_tmp, "fallback")));
        await Task.Delay(100);
        Assert.Equal("Kho chưa có driver", page.Devices[0].StateText);
    }

    [Fact]
    public async Task A_repair_that_fails_reaches_the_admin_once_and_says_so()
    {
        _pc.Spooler["State"] = "Stopped";
        _repair.Fails["start"] = new InvalidOperationException("x");
        var (app, v) = (App(), Unlock());
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        var boxes = new List<RepairResultViewModel>();
        page.ShowDialog = d => { boxes.Add((RepairResultViewModel)d); return false; };
        await Until(() => page.Devices.Count == 1);
        Assert.Equal("Sửa lỗi", page.Devices[0].ActionText);
        for (var i = 0; i < 2; i++)
        {
            await page.Devices[0].ActCommand.ExecuteAsync(null);
            await Until(() => !page.IsReading);
        }
        Assert.Equal(new[] { "Chưa tự sửa được. Đã gửi lỗi cho quản trị.", "Chưa tự sửa được." }, boxes.Select(b => b.NoteHead));   // the same fault goes once a day
        var e = Assert.Single(Logs(v), x => x.Action == DriverReports.ProblemAction);
        Assert.Equal(("admin", "PC1", "SN1"), (e.Username, e.Hostname, e.BiosSerial));
    }

    [Fact]
    public async Task In_thu_goes_to_the_queue_of_the_repaired_printer()
    {
        var (app, v) = (App(), Unlock());
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        RepairResultViewModel? box = null;
        page.ShowDialog = d => { box = (RepairResultViewModel)d; return false; };
        await Until(() => page.Devices.Count == 1);
        await page.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal("Không thấy lỗi nào. Hãy in thử một trang.", box!.NoteHead);
        await box.PrimaryCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Canon LBP2900" }, _page.Printed);
        Assert.Empty(_repair.Calls);                                   // a check changes nothing
    }

    [Fact]
    public async Task A_failed_driver_install_repairs_the_device_and_tries_once_more()
    {
        var device = _pc.Device(DeviceWorld.Parent);
        device["HardwareID"] = new[] { @"USB\VID_03F0&PID_2B17" };
        _pc.Devices.RemoveAll(d => (string)d["DeviceID"]! == DeviceWorld.Child);
        device["ConfigManagerErrorCode"] = 28u;
        var v = Unlock();
        new VaultAdmin(v).AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        var app = App();
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        await Until(() => page.Devices is [{ ActionText: "Cài ngay" }]);
        app.Main.OpenDevicesCommand.Execute(null);
        await page.Devices[0].ActCommand.ExecuteAsync(null);
        var q = Assert.IsType<QueueInstallViewModel>(app.Main.Current);
        await q.Completion;
        Assert.Equal(1, _driver.Adds);                                 // the restart alone brought the driver in
        Assert.Contains("device " + DeviceWorld.Parent, _repair.Calls);
        var e = Assert.Single(Logs(v), x => x.Action == DriverReports.InstallAction);
        Assert.Equal("Success", e.Status);
        q.BackCommand.Execute(null);
        Assert.Same(page, app.Main.Current);                           // where it was started
    }

    /// <summary>A driver in the vault for a device without one, and the page opened on it.</summary>
    async Task<(AppServices, DevicesViewModel, VaultSession)> NeedsDriver()
    {
        var device = _pc.Device(DeviceWorld.Parent);
        device["HardwareID"] = new[] { @"USB\VID_03F0&PID_2B17" };
        _pc.Devices.RemoveAll(d => (string)d["DeviceID"]! == DeviceWorld.Child);
        device["ConfigManagerErrorCode"] = 28u;
        _repair.CodeAfterRestart = 28;
        var v = Unlock();
        new VaultAdmin(v).AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        var app = App();
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        await Until(() => page.Devices is [{ ActionText: "Cài ngay" }]);
        app.Main.Home!.ShowDialog = _ => true;
        app.Main.OpenDevicesCommand.Execute(null);
        return (app, page, v);
    }

    [Fact]
    public async Task A_driver_that_cannot_be_installed_reaches_the_admin_once_a_day_and_the_row_says_so()
    {
        var (app, page, v) = await NeedsDriver();
        var said = new List<string?>();
        for (var i = 0; i < 2; i++)
        {
            await Until(() => !page.IsReading);
            await page.Devices[0].ActCommand.ExecuteAsync(null);
            var q = Assert.IsType<QueueInstallViewModel>(app.Main.Current);
            await q.Completion;
            said.Add(q.Items[0].Message);
            q.BackCommand.Execute(null);
        }
        Assert.Equal(new[] { Strings.DriverInstallFailed + " Đã gửi lỗi cho quản trị.", Strings.DriverInstallFailed }, said);
        Assert.Single(Logs(v), x => x.Action == DriverReports.ProblemAction);
        var row = Assert.Single(DriverReports.Problems(Logs(v), DateTimeOffset.Now));
        Assert.Equal("Cài lỗi (mã 28)", row.State);
        Assert.Equal(new[] { "LamThao" }, row.Device.Units);

        // installed later: the admin's row goes by itself
        _driver.Exit = () =>
        {
            _pc.Device(DeviceWorld.Parent)["ConfigManagerErrorCode"] = 0u;
            _pc.AddDevice(DeviceWorld.Child, DeviceWorld.Box, "Printer", new[] { @"USBPRINT\CANONLBP2900" }, Array.Empty<string>(), name: "Canon LBP2900");
            return 0;
        };
        page = app.Main.Devices!;
        await Until(() => !page.IsReading && page.Devices is [{ ActionText: "Cài ngay" }]);
        await page.Devices[0].ActCommand.ExecuteAsync(null);
        var ok = Assert.IsType<QueueInstallViewModel>(app.Main.Current);
        await ok.Completion;
        Assert.Equal("Success", Logs(v).Last(x => x.Action == DriverReports.InstallAction).Status);
        ok.BackCommand.Execute(null);
        await Until(() => Logs(v).Any(x => x.Action == DriverReports.ProblemFixedAction));
        Assert.Empty(DriverReports.Problems(Logs(v), DateTimeOffset.Now));
    }

    [Fact]
    public async Task A_cancelled_driver_install_tells_the_admin_nothing()
    {
        var (app, page, v) = await NeedsDriver();
        _driver.Exit = () => { app.Main.Home!.Current!.CancelCommand.Execute(null); return 1; };
        await page.Devices[0].ActCommand.ExecuteAsync(null);
        var q = Assert.IsType<QueueInstallViewModel>(app.Main.Current);
        await q.Completion;
        Assert.Equal(QueueItem.Cancelled, q.Items[0].Status);
        Assert.DoesNotContain(Logs(v), x => x.Action == DriverReports.ProblemAction);
    }

    /// <summary>However a finished queue's screen is left, the app is free again: installs, Quản trị, a new queue.</summary>
    [Theory]
    [InlineData("Máy in, máy scan")]
    [InlineData("Báo cáo quét")]
    [InlineData("Tổng quan")]
    [InlineData("Cài phần mềm")]
    [InlineData("Quay lại / Esc")]
    [InlineData("thẻ nhỏ, mở lại")]
    [InlineData("thẻ nhỏ, Đóng")]
    [InlineData("mất phiên")]
    public async Task Leaving_a_finished_queue_by_any_route_unlocks_the_app(string route)
    {
        var (app, v) = (App(), Unlock());
        var s = Session(v);
        if (route == "Tổng quan") s = s with { Data = new FileMachineData(v, _root, Path.Combine(_root, "logs"), Path.Combine(_tmp, "fallback")) };
        app.ShowPackages(s, Report);
        var (main, list) = (app.Main, app.Main.Home!);
        var hold = new TaskCompletionSource<InstallOutcome>();
        var helped = 0;
        list.ShowDialog = _ => { helped++; return true; };             // the failed item's help box, closed
        list.CreateQueueVm = (t, items, _, back, running) => new QueueInstallViewModel(t, items, (_, _, _) => hold.Task, back, running);
        list.InstallDriver(DevicesPageTests.Pkg("drv-1", "Canon"), list);
        var q = list.Current!;
        if (route.StartsWith("thẻ")) q.MinimizeCommand.Execute(null);
        hold.SetResult(new(InstallStatus.Failed, 1, "x"));
        await q.Completion;
        Assert.Equal(1, helped);
        switch (route)
        {
            case "Máy in, máy scan": main.OpenDevicesCommand.Execute(null); Assert.Same(main.Devices, main.Current); break;
            case "Báo cáo quét": list.ViewScanCommand.Execute(null); Assert.IsType<ScanReportViewModel>(main.Current); break;
            case "Tổng quan": list.OpenDashboardCommand.Execute(null); await Until(() => main.Current is DashboardViewModel); break;
            case "Cài phần mềm": main.GoHomeCommand.Execute(null); Assert.Same(list, main.Current); break;
            case "Quay lại / Esc": q.BackCommand.Execute(null); Assert.Same(list, main.Current); break;
            case "thẻ nhỏ, mở lại": main.OpenQueueCommand.Execute(null); Assert.Same(q, main.Current); list.ViewScanCommand.Execute(null); break;
            case "thẻ nhỏ, Đóng": main.CloseQueueCommand.Execute(null); break;
            default: app.LoseSession(); Assert.Null(main.Home); app.ShowPackages(s, Report); list = main.Home!; break;
        }
        Assert.False(list.IsInstalling);
        Assert.Null(main.BackgroundQueue);
        Assert.True(list.OpenAdminCommand.CanExecute(null));
        app.ShowPackages(s, Report);                                   // a later return builds the list anew
        if (route != "mất phiên") Assert.NotSame(list, main.Home);
        main.Home!.CreateQueueVm = (t, items, _, back, running) => new QueueInstallViewModel(t, items, (_, _, _) => hold.Task, back, running);
        main.Home.ShowDialog = _ => true;
        main.Home.InstallDriver(DevicesPageTests.Pkg("drv-1", "Canon"), main.Home);
        Assert.NotSame(q, Assert.IsType<QueueInstallViewModel>(main.Current));   // a second queue
        await app.Ending;
    }

    /// <summary>ShellExecute would start "Driver may in.exe" beside the folder; Windows' own explorer.exe by full path only opens folders named to it.</summary>
    [Fact]
    public void Open_folder_starts_only_windows_explorer()
    {
        var p = AppServices.ExplorerFor(_tmp);
        Assert.Equal((Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), false), (p.FileName, p.UseShellExecute));
        Assert.Equal($"\"{_tmp}\"", p.Arguments);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => AppServices.ExplorerFor(Path.Combine(_tmp, "không có")));
    }

    [Fact]
    public async Task Coming_back_while_a_queue_is_open_keeps_the_list_it_belongs_to()
    {
        var (app, v) = (App(), Unlock());
        var s = Session(v);
        app.ShowPackages(s, Report);
        var list = app.Main.Home!;
        var hold = new TaskCompletionSource<InstallOutcome>();
        list.CreateQueueVm = (t, items, _, back, running) => new QueueInstallViewModel(t, items, (_, _, _) => hold.Task, back, running);
        list.InstallDriver(DevicesPageTests.Pkg("drv-1", "Canon"), list);
        app.ShowPackages(s, Report);                                   // "Quay lại" of Đổi mật khẩu, Sổ sửa chữa…
        Assert.Same(list, app.Main.Home);
        Assert.Same(list, app.Main.Current);
        Assert.True(app.Main.BackgroundQueue is { IsDone: false });
        hold.SetResult(new(InstallStatus.Success, 0, "ok"));
        await app.Main.BackgroundQueue!.Completion;
        app.Main.CloseQueueCommand.Execute(null);
        app.ShowPackages(s, Report);
        Assert.NotSame(list, app.Main.Home);
        Assert.Same(app.Main.Devices, app.Main.Home!.DevicesPage);     // one page for the whole session
    }

    [Fact]
    public async Task Logout_takes_the_page_away()
    {
        var (app, v) = (App(), Unlock());
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        await Until(() => page.Devices.Count == 1);
        app.Logout();
        Assert.Null(app.Main.Devices);
        Assert.False(page.Devices[0].ActCommand.CanExecute(null));
        await app.Ending;
    }

    [Fact]
    public async Task Drivers_go_out_through_the_log_and_never_into_the_program_or_the_vault()
    {
        var v = Unlock();
        new VaultAdmin(v).AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        var app = App();
        app.ShowPackages(Session(v), Report);
        var page = app.Main.Devices!;
        RepairResultViewModel? box = null;
        page.ShowDialog = d => { box = (RepairResultViewModel)d; return false; };
        page.Drivers.AllChecked = true;
        foreach (var inside in new[] { _root, Path.Combine(_root, "vault") })
        {
            page.PickFolder = () => inside;
            await page.DownloadCommand.ExecuteAsync(null);
            Assert.Equal(Strings.DriverExportInProgram, Assert.Single(box!.Rows).Sub);
        }
        var usb = Path.Combine(_tmp, "USB"); Directory.CreateDirectory(usb);
        page.PickFolder = () => usb;
        await page.DownloadCommand.ExecuteAsync(null);
        Assert.Equal("Đã tải xong 1 driver.", box!.NoteHead);
        Assert.True(File.Exists(Path.Combine(usb, DriverExport.FolderName, "HP LaserJet 1020", DriverExport.InstallerName)));
        Assert.Equal(3, Logs(v).Count(e => e.Action == DriverExport.Action));
        Assert.Equal("Tải driver ra ngoài", new LogRow(Logs(v).Last(e => e.Action == DriverExport.Action)).ActionText);
    }

    // ---------- server ----------

    sealed class Offline : IRepositorySource
    {
        public Catalog Catalog { get; init; } = Catalog.Empty();
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) => throw new SessionExpiredException();
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new SessionExpiredException();
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public void WriteLog(LogEntry entry) { }
        public Task<bool> DeliveredAsync(string action) => Task.FromResult(false);
    }

    /// <summary>The server no longer knows the session: every call is 401.</summary>
    sealed class Gone : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(r.RequestUri!.AbsolutePath == "/api/login/guest"
                ? new() { Content = System.Net.Http.Json.JsonContent.Create(new LoginResponse("t", AccountRole.Guest, null, false)) }
                : new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
    }

    string ServerRoot()
    {
        var root = Path.Combine(_tmp, "may chu"); Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ServerConfig.FileName),
            """{"addresses":["127.0.0.1"],"port":1,"pin_sha256_b64":"AA==","vault_id":"5f0c1d2e-3a4b-4c5d-8e9f-0a1b2c3d4e5f","signing_public_key_b64":"AA=="}""");
        return root;
    }

    /// <summary>Only the heartbeat and the log calls answer.</summary>
    sealed class Back : System.Net.Http.HttpMessageHandler
    {
        public int Logs;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct)
        {
            if (r.RequestUri!.AbsolutePath == "/api/logs") Interlocked.Increment(ref Logs);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = r.RequestUri.AbsolutePath == "/api/login/guest" ? System.Net.Http.Json.JsonContent.Create(new LoginResponse("t", AccountRole.Guest, null, false)) : new System.Net.Http.StringContent("") });
        }
    }

    [Fact]
    public async Task Waiting_logs_go_with_the_next_good_heartbeat()
    {
        var net = new Back();
        ServerClient New() => new(new System.Net.Http.HttpClient(net) { BaseAddress = new Uri("https://may-chu/") });
        var app = new AppServices(ServerRoot(), _ => New(), Path.Combine(_tmp, "state"));
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        Assert.ThrowsAny<Exception>(() => app.GuestSignIn(() => { }));   // connected, then the catalog is missing
        var state = ClientState.Load(new byte[32], Path.Combine(_tmp, "wait"), _ => true);
        Assert.True(state.AppendLog(new("1", new LogEntry(DateTimeOffset.Now, Strings.GuestName, "PC1", null, "install", null, null, "ok", null, null))));
        using var c = New();
        app.Repo = new ServerRepositorySource(c, Catalog.Empty(), _tmp, state);
        Assert.Equal(0, net.Logs);
        app.Beat(() => { });
        await Until(() => net.Logs == 1);
    }

    [Theory]
    [InlineData(AccountRole.Guest)]
    [InlineData(AccountRole.Unit)]
    [InlineData(AccountRole.Centre)]
    public async Task Every_server_account_gets_the_page_with_its_devices(AccountRole role)
    {
        var app = App(ServerRoot());
        app.ShowPackages(new("x", role, null, false, DevicesPageTests.Cat, Guid.NewGuid(), new Offline(), null), Report);
        var page = app.Main.Devices!;
        await Until(() => page.Devices is [{ StateText: "Đang dùng tốt", ActionText: "Kiểm tra" }]);
        Assert.Equal(4, page.Drivers.Rows.Count);
    }

    [Fact]
    public async Task A_server_admin_gets_guide_list_and_downloads_only()
    {
        var app = App(ServerRoot());
        app.ShowPackages(new("sadmin", AccountRole.Admin, null, false, DevicesPageTests.Cat, Guid.NewGuid(), new Offline(), null) { Admin = new FakeServerAdmin() }, Report);
        var page = app.Main.Devices!;
        await Task.Delay(100);
        Assert.False(page.ShowDevices);
        Assert.Empty(page.Devices);
        page.Drivers.AllChecked = true;
        Assert.True(page.DownloadCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_download_that_fails_because_the_session_is_gone_goes_back_to_the_login()
    {
        var root = ServerRoot();
        var app = new AppServices(root, _ => new ServerClient(new System.Net.Http.HttpClient(new Gone()) { BaseAddress = new Uri("https://may-chu/") }), Path.Combine(_tmp, "state"))
            { Tools = App(root).Tools };
        await Assert.IsType<LoginViewModel>(app.Main.Current).Connecting;
        Assert.ThrowsAny<Exception>(() => app.GuestSignIn(() => { }));  // let in, then the catalog is refused
        app.ShowPackages(new("x", AccountRole.Guest, null, false, DevicesPageTests.Cat, Guid.NewGuid(), new Offline { Catalog = DevicesPageTests.Cat }, null), Report);
        var page = app.Main.Devices!;
        var boxes = 0;
        page.ShowDialog = _ => { boxes++; return false; };
        page.PickFolder = () => _tmp;
        page.Drivers.AllChecked = true;
        await page.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(Strings.SessionLost, Assert.IsType<LoginViewModel>(app.Main.Current).Error);
        Assert.Equal(0, boxes);
        Assert.Null(app.Main.Devices);
    }
}
