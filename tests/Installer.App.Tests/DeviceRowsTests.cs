using Installer.App.ViewModels;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Licensing;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Versioning;
using static Installer.App.Tests.DevicesPageTests;

namespace Installer.App.Tests;

/// <summary>The main list and the page "Máy in, máy scan" share one lock: only one of them changes the PC at a time.</summary>
public class DeviceRowsTests
{
    static LicenseInfo Lic => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());

    static ScanReport Report => new(DateTimeOffset.Now, new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()),
        new NetworkHistory(new(), true), Lic, Lic, new KeywordScanResult(new(), false, false));

    sealed class World
    {
        public List<object> Nav = new();
        public List<string> Installs = new();
        public int Reads;
        public TaskCompletionSource<RepairResult> Repair = new();
        public DevicesViewModel Page;
        public PackageListViewModel List;

        public World()
        {
            var cat = Cat with { Packages = Cat.Packages.Append(Pkg("app", "7-Zip") with { Hidden = false }).ToList() };
            List = new PackageListViewModel(cat, Report, _ => new List<InstalledApp>(),
                (p, _, _) => { Installs.Add(p.Id); return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "ok")); },
                (_, _, _) => Task.FromResult(""), _ => true, _ => { }, Nav.Add,
                (_, _, _, _) => Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "ok")), () => Array.Empty<InstalledApp>(),
                (_, _, _) => Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "ok")), () => { }, rescan: () => { });
            List.CreateQueueVm = (t, items, run, back, running) =>
                new QueueInstallViewModel(t, items, run, back, a => new QueueInstallViewModelTests.SyncProgress(a), running);
            Page = new DevicesViewModel
            {
                Read = () => { Interlocked.Increment(ref Reads); return new() { Dev("Canon LBP2900", hw: @"USBPRINT\CANONLBP2900", problems: P(ProblemKind.NoDriver)), Dev("HP", problems: P(ProblemKind.Paused)) }; },
                Repair = (_, _, _, _) => Repair.Task,
                Locked = () => List.IsInstalling,
                BusyChanged = () => List.LockChanged(),
            };
            Page.Install = p => List.InstallDriver(p, Page);
            List.DevicesPage = Page;
            Page.Use(cat);
        }
    }

    static async Task Until(Func<bool> ok) { for (var i = 0; i < 250 && !ok(); i++) await Task.Delay(20); Assert.True(ok()); }

    [Fact]
    public async Task Cai_ngay_runs_the_queue_comes_back_to_the_page_and_reads_again()
    {
        var w = new World();
        await w.Page.RefreshAsync();
        Assert.Equal(new[] { "Canon LBP2900", "HP" }, w.Page.Attention.Select(d => d.Name));
        await w.Page.Devices[0].ActCommand.ExecuteAsync(null);
        var q = Assert.IsType<QueueInstallViewModel>(Assert.Single(w.Nav));
        await q.Completion;
        Assert.Equal(new[] { "drv-1" }, w.Installs);
        Assert.All(w.Page.Devices, d => Assert.False(d.ActCommand.CanExecute(null)));   // one queue at a time
        w.Page.Drivers.Rows[0].IsChecked = true;
        Assert.False(w.Page.DownloadCommand.CanExecute(null));
        q.BackCommand.Execute(null);
        Assert.Same(w.Page, w.Nav[^1]);
        await Until(() => w.Reads == 2);
        await Until(() => w.Page.Devices[0].ActCommand.CanExecute(null));
        Assert.True(w.Page.DownloadCommand.CanExecute(null));
    }

    [Fact]
    public async Task Nothing_installs_while_a_repair_runs()
    {
        var w = new World();
        await w.Page.RefreshAsync();
        var row = Assert.Single(w.List.Rows);
        row.IsSelected = true;
        bool[] Can() => new[] { row.InstallCommand.CanExecute(null), w.List.InstallSelectedCommand.CanExecute(null), w.List.RescanCommand.CanExecute(null), w.List.OpenAdminCommand.CanExecute(null) };
        Assert.All(Can(), Assert.True);
        var changed = 0;
        row.InstallCommand.CanExecuteChanged += (_, _) => changed++;
        var run = w.Page.Devices[1].ActCommand.ExecuteAsync(null);
        Assert.All(Can(), Assert.False);
        w.List.StartInstall(new[] { row });
        w.List.InstallDriver(w.Page.Devices[0].Driver!, w.List);
        Assert.Empty(w.Nav);
        Assert.Equal(1, changed);
        w.Repair.SetResult(new(Array.Empty<RepairStep>(), true, null));
        await run;
        Assert.All(Can(), Assert.True);
        Assert.Equal(2, changed);
    }

    [Fact]
    public async Task The_page_keeps_its_job_while_the_user_is_elsewhere_and_holds_the_window_open()
    {
        var w = new World();
        var main = new MainViewModel { Home = w.List, Devices = w.Page };
        await w.Page.RefreshAsync();
        main.NavigateTo(w.List);
        main.OpenDevicesCommand.Execute(null);
        Assert.Same(w.Page, main.Current);
        Assert.Equal("devices", main.ActivePage);
        Assert.True(main.ShowShell);
        Assert.Null(main.CloseBlockedMessage);
        await Until(() => w.Reads == 2 && !w.Page.IsReading);

        var told = 0; main.LogoutCommand.CanExecuteChanged += (_, _) => told++;
        var run = w.Page.Devices[1].ActCommand.ExecuteAsync(null);
        main.NavigateTo(w.List);
        Assert.Equal(w.Page.BusyMessage, main.CloseBlockedMessage);
        Assert.Contains("máy in", main.CloseBlockedMessage);
        Assert.False(main.LogoutCommand.CanExecute(null));
        Assert.True(told > 0);
        w.Repair.SetResult(new(Array.Empty<RepairStep>(), true, null));
        await run;
        Assert.Null(main.CloseBlockedMessage);
        Assert.True(main.LogoutCommand.CanExecute(null));
    }
}
