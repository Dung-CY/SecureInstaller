using System.Text.Json;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Tests.Fakes;
using Installer.Core.Vault;
using Microsoft.Win32;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DriverInstallerTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drvinst_" + Guid.NewGuid().ToString("N"));
    int _vaults;
    static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    static readonly HardwareInfo Hw = new("HOST1", null, null, "BIOS1", new(), new(), new(), new());

    public DriverInstallerTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    sealed class FakePlatform : IDriverPlatform
    {
        public List<string> Added { get; } = new();
        public bool InfExisted = true;
        public Func<string, int> Exit = _ => 0;
        public int CodeBefore = 28;
        public int CodeAfter = 0;
        public List<(string Name, string Port)> Before = new() { ("Microsoft Print to PDF", "PORTPROMPT:") };
        public List<(string Name, string Port)> After = new() { ("Microsoft Print to PDF", "PORTPROMPT:") };
        public List<(string, string)> Defaults { get; } = new();

        public Task<int> AddDriverAsync(string infPath, CancellationToken ct)
        {
            InfExisted &= File.Exists(infPath);
            Added.Add(Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(infPath)!)!, infPath));
            return Task.FromResult(Exit(Path.GetFileName(infPath)));
        }
        public int ErrorCode(string deviceId) => Added.Count > 0 ? CodeAfter : CodeBefore;
        public IReadOnlyList<(string Name, string Port)> Printers() => Added.Count > 0 ? After : Before;
        public bool SetDefault(string printer, string port) { Defaults.Add((printer, port)); return true; }
        public List<(string Inf, string Id)> Forced { get; } = new();
        public int ForceResult;
        public int ForceDriver(string infPath, string hardwareId, out bool reboot)
        {
            Forced.Add((Path.GetFileName(infPath), hardwareId));
            reboot = false;
            return Path.GetFileName(infPath) == "hp.inf" ? ForceResult : 259;   // the companion INF does not know the id
        }
    }

    sealed class Env
    {
        public string Root = "";
        public VaultSession Session = null!;
        public EncryptedLog Log = null!;
        public PackageEntry Pkg = null!;
        public DriverInfo Drv = null!;
        public TempWorkspace? Ws;
        public List<TimeSpan> Waits = new();
        public DriverInstaller Installer(FakePlatform p, DeviceRepair? repair = null) =>
            new(new PortableRepositorySource(Session, Log), p, () => Ws = TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work")), repair)
            { Delay = (t, _) => { Waits.Add(t); return Task.CompletedTask; } };
        public List<LogEntry> Logs() => EncryptedLog.ReadAll(Path.Combine(Root, "logs"), Session.Store.Meta.VaultId, Session.VaultKey).ToList();
    }

    /// <summary>A vault holding one driver: hp.inf (Printer, main) beside z-usb.inf (USB class) and a sub\deep.inf never installed.</summary>
    Env NewVault()
    {
        var root = Path.Combine(_tmp, "Kho Dự án " + _vaults++);
        VaultStore.Create(root, "admin", "pw-1");
        var store = VaultStore.Open(root);
        var s = store.Unlock("admin", "pw-1", T0);
        var dir = DriverFixture.Folder(_tmp, new()
        {
            ["hp.inf"] = DriverFixture.PrinterInf(),
            ["z-usb.inf"] = DriverFixture.PrinterInf(cls: "USB", cat: "usb.cat", file: "usbdrv.dll"),
        }, "hp.cat", "hpdrv.dll", "usb.cat", "usbdrv.dll");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "deep.inf"), "[Version]");
        var d = new VaultAdmin(s).AddDriver(dir, DriverFixture.MsCat);
        return new Env
        {
            Root = root, Session = s, Drv = d, Pkg = s.Catalog.Packages.Single(p => p.Id == d.PackageId),
            Log = new EncryptedLog(root, store.Meta.VaultId, s.VaultKey, false, Path.Combine(_tmp, "fb")),
        };
    }

    static readonly UsbDevice Device = new(@"USB\VID_03F0&PID_2B17\SN1", "VID_03F0&PID_2B17", DeviceKind.Printer, "HP LaserJet 1020",
        new() { @"USB\VID_03F0&PID_2B17" }, new() { @"USB\Class_07" }, 28);

    Task<InstallOutcome> Run(Env e, FakePlatform p, UsbDevice? d = null) =>
        e.Installer(p).InstallAsync(e.Pkg, e.Drv, d ?? Device, "admin", Hw, "UBND", new Progress<InstallProgress>(), CancellationToken.None);

    static DriverReport Report(LogEntry l) => JsonSerializer.Deserialize<DriverReport>(l.Detail!, Json.Options)!;

    [Fact]
    public async Task Installs_every_inf_main_last_and_sets_default_printer_on_new_usb_queue()
    {
        var e = NewVault();
        var p = new FakePlatform();
        p.After.Add(("HP LaserJet 1020", "USB001"));
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Equal(new[] { Path.Combine("installer", "z-usb.inf"), Path.Combine("installer", "hp.inf") }, p.Added);
        Assert.True(p.InfExisted);
        Assert.Equal(("HP LaserJet 1020", "USB001"), Assert.Single(p.Defaults));
        var log = Assert.Single(e.Logs());
        Assert.Equal(DriverReports.InstallAction, log.Action);
        Assert.Equal(e.Pkg.Id, log.PackageId);
        Assert.Equal("Success", log.Status);
        Assert.Equal("BIOS1", log.BiosSerial);
        Assert.Equal("HOST1", log.Hostname);
        var rep = Report(log);
        Assert.Equal("UBND", rep.Unit);
        Assert.Equal(Device.Key, rep.Device.Key);
        Assert.Contains("HP LaserJet 1020", rep.Note);
        Assert.True(e.Ws!.Deleted);
    }

    [Fact]
    public async Task Pnputil_ok_but_code_28_stays_fails_without_default()
    {
        var e = NewVault();
        var p = new FakePlatform { CodeAfter = 28 };
        p.After.Add(("HP LaserJet 1020", "USB001"));
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.Equal(Strings.DriverNotTaken, r.Message);
        Assert.Empty(p.Defaults);
        Assert.Equal(30, e.Waits.Count);
        Assert.All(e.Waits, w => Assert.Equal(TimeSpan.FromSeconds(2), w));
        var log = Assert.Single(e.Logs());
        Assert.Equal("Failed", log.Status);
        Assert.Equal(DriverReports.InstallAction, log.Action);
    }

    [Fact]
    public async Task Pnputil_error_exit_fails_and_logs()
    {
        var e = NewVault();
        var p = new FakePlatform { Exit = inf => inf == "z-usb.inf" ? 5 : 0 };
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.Equal(5, r.ExitCode);
        Assert.Equal(Strings.DriverInstallFailed, r.Message);
        Assert.Single(p.Added);   // stops at the first failure: the main INF is never added
        var log = Assert.Single(e.Logs());
        Assert.Equal("Failed", log.Status);
        Assert.Equal(5, log.ExitCode);
        Assert.Contains("z-usb.inf", Report(log).Note);
    }

    [Fact]
    public async Task Exit_3010_gives_reboot_required()
    {
        var e = NewVault();
        var p = new FakePlatform { Exit = inf => inf == "z-usb.inf" ? 3010 : 0 };
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.RebootRequired, r.Status);
        Assert.Equal(2, p.Added.Count);
        Assert.Equal("RebootRequired", Assert.Single(e.Logs()).Status);
    }

    [Fact]
    public async Task Exit_259_on_companion_inf_is_ok_when_device_takes_driver()
    {
        var e = NewVault();
        var p = new FakePlatform { Exit = inf => inf == "z-usb.inf" ? 259 : 0 };
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Equal(2, p.Added.Count);
        Assert.Equal("Success", Assert.Single(e.Logs()).Status);
    }

    [Fact]
    public async Task Unreadable_device_after_wait_fails_without_default()
    {
        var e = NewVault();
        var p = new FakePlatform { CodeAfter = -1 };
        p.After.Add(("HP LaserJet 1020", "USB001"));
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.Equal(Strings.DriverNotTaken, r.Message);
        Assert.Empty(p.Defaults);
        Assert.Equal("Failed", Assert.Single(e.Logs()).Status);
    }

    [Fact]
    public async Task Working_device_is_refused_without_pnputil()
    {
        var e = NewVault();
        var p = new FakePlatform { CodeBefore = 0 };
        var r = await Run(e, p, Device with { ErrorCode = 0 });

        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.Equal(Strings.DriverNoDevice, r.Message);
        Assert.Empty(p.Added);
        Assert.Empty(p.Defaults);
    }

    [Fact]
    public async Task No_new_queue_no_default_logs_note()
    {
        var e = NewVault();
        var p = new FakePlatform();
        p.After.Add(("Fax", "SHRFAX:"));   // a new queue, but not on a USB port
        var r = await Run(e, p);

        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Empty(p.Defaults);
        Assert.Equal(DriverInstaller.NoNewQueue, Report(Assert.Single(e.Logs())).Note);
    }

    [Fact]
    public async Task Scanner_sets_no_default_printer()
    {
        var e = NewVault();
        var p = new FakePlatform();
        p.After.Add(("HP LaserJet 1020", "USB001"));
        var r = await Run(e, p, Device with { Kind = DeviceKind.Scanner });

        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Empty(p.Defaults);
    }

    [Fact]
    public async Task Workspace_deleted_after_failure()
    {
        var e = NewVault();
        var r = await Run(e, new FakePlatform { Exit = _ => 1 });

        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.True(e.Ws!.Deleted);
        Assert.False(Directory.Exists(e.Ws.Path));
    }

    const string Sid = "S-1-5-21-1-2-3-1001";
    const string Key = Sid + @"\Software\Microsoft\Windows NT\CurrentVersion\Windows";

    [Fact]
    public void DefaultPrinter_writes_device_and_legacy_mode_under_user_sid()
    {
        var reg = new FakeRegistry();
        var winspool = new List<string>();
        Assert.True(DefaultPrinter.Set("HP LaserJet 1020", "USB001", reg, () => Sid, () => Sid, n => { winspool.Add(n); return true; }));

        Assert.Equal("HP LaserJet 1020,winspool,USB001", reg.GetValue(RegistryHive.Users, RegistryView.Default, Key, "Device"));
        Assert.Equal(1, reg.GetValue(RegistryHive.Users, RegistryView.Default, Key, "LegacyDefaultPrinterMode"));
        Assert.Equal(new[] { "HP LaserJet 1020" }, winspool);
    }

    [Fact]
    public void DefaultPrinter_other_user_gets_registry_only_and_no_sid_sets_nothing()
    {
        var reg = new FakeRegistry();
        var winspool = new List<string>();
        Assert.True(DefaultPrinter.Set("P", "USB002", reg, () => Sid, () => "S-1-5-18", n => { winspool.Add(n); return true; }));
        Assert.Equal("P,winspool,USB002", reg.GetValue(RegistryHive.Users, RegistryView.Default, Key, "Device"));
        Assert.Empty(winspool);

        var none = new FakeRegistry();
        Assert.False(DefaultPrinter.Set("P", "USB002", none, () => null, () => Sid, n => { winspool.Add(n); return true; }));
        Assert.Null(none.GetValue(RegistryHive.Users, RegistryView.Default, Key, "Device"));
        Assert.Empty(winspool);
    }

    [Fact]
    public async Task Scan_app_this_account_cannot_see_is_noted_in_the_log()
    {
        var e = NewVault();
        e.Drv = e.Drv with { ScanAppId = "ijscan" };
        var r = await Run(e, new FakePlatform());
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.DoesNotContain("ijscan", r.Message);
        var note = Report(Assert.Single(e.Logs())).Note;
        Assert.Contains(string.Format(DriverInstaller.ScanAppUnseen, "ijscan"), note);

        e = NewVault();
        e.Drv = e.Drv with { ScanAppId = e.Pkg.Id };   // in the catalog this account sees: nothing to say
        await Run(e, new FakePlatform());
        Assert.DoesNotContain("scan", Report(Assert.Single(e.Logs())).Note);

        e = NewVault();
        e.Drv = e.Drv with { ScanAppId = "ijscan" };
        await Run(e, new FakePlatform { Exit = _ => 1 });   // a failed driver would not have brought it anyway
        Assert.DoesNotContain("ijscan", Report(Assert.Single(e.Logs())).Note);
    }

    // ---- one repair + one retry, reinstalling through DeviceRepair

    /// <summary>The same printer with an error code, seen by a DeviceHealth of fakes.</summary>
    static (DeviceWorld W, FakeRepairPlatform P, DeviceRepair R, UsbDevice D) Broken(int code = 28)
    {
        var w = new DeviceWorld();
        w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = (uint)code;
        var p = new FakeRepairPlatform(w) { CodeAfterRestart = code };
        var d = UsbDevices.Scan(w.Wmi).Single(x => x.DeviceId == DeviceWorld.Child);
        return (w, p, new DeviceRepair(p, w.Health()) { Delay = (_, _) => Task.CompletedTask }, d);
    }

    static Task<InstallOutcome> Run(Env e, FakePlatform p, DeviceRepair r, UsbDevice d) =>
        e.Installer(p, r).InstallAsync(e.Pkg, e.Drv, d, "admin", Hw, "UBND", new Progress<InstallProgress>(), CancellationToken.None);

    [Fact]
    public async Task Failed_install_repairs_once_and_retries_once()
    {
        var e = NewVault();
        var (w, rp, r, d) = Broken();
        w.AddJob("Canon LBP2900", 1, 0x2, TimeSpan.FromHours(1));
        var runs = 0;
        var p = new FakePlatform { Exit = inf => inf == "z-usb.inf" && runs++ == 0 ? 5 : 0 };
        var o = await Run(e, p, r, d);
        File.Delete(w.File);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains(Strings.DriverRetried, o.Detail);
        Assert.Contains(Strings.DriverRetried, Report(Assert.Single(e.Logs())).Note);
        Assert.Equal(new[] { "device " + DeviceWorld.Child, "restart Spooler" }, rp.Calls);
        Assert.Single(w.Jobs);      // never deletes jobs
    }

    [Fact]
    public async Task Second_failure_is_final_and_says_it_was_retried()
    {
        var e = NewVault();
        var (_, rp, r, d) = Broken();
        var p = new FakePlatform { Exit = _ => 5, CodeAfter = 28 };
        var o = await Run(e, p, r, d);
        Assert.Equal((InstallStatus.Failed, Strings.DriverInstallFailed, 5), (o.Status, o.Message, o.ExitCode));
        Assert.Contains(Strings.DriverRetried, o.Detail);
        Assert.Contains("mã thoát 5", o.Detail);
        Assert.Equal(2, p.Added.Count);
        Assert.Single(rp.Calls, c => c.StartsWith("device"));
    }

    [Fact]
    public async Task Device_that_took_the_driver_during_the_repair_is_not_installed_over()
    {
        var e = NewVault();
        var (w, rp, r, d) = Broken();
        var p = new FakePlatform { CodeAfter = 28 };
        rp.OnCall = _ => p.CodeAfter = 0;
        var o = await Run(e, p, r, d);
        File.Delete(w.File);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal(2, p.Added.Count);     // the two INFs of the first try only
    }

    [Fact]
    public async Task Unplugged_device_is_not_retried()
    {
        var e = NewVault();
        var (w, rp, r, d) = Broken();
        w.Devices.Clear();
        var p = new FakePlatform { CodeAfter = -1 };
        var o = await Run(e, p, r, d);
        Assert.Equal(Strings.DriverNotTaken, o.Message);
        Assert.Equal(2, p.Added.Count);
        Assert.Empty(rp.Calls);
    }

    [Fact]
    public async Task Successful_install_hides_the_print_errors_of_the_failed_tries()
    {
        var e = NewVault();
        var (w, _, r, d) = Broken();
        w.Failed("Canon LBP2900", "126", TimeSpan.FromMinutes(5));
        await Run(e, new FakePlatform(), r, d);
        w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 0u;
        var healthy = Assert.Single(w.Health().Read()!).Healthy;
        File.Delete(w.File);
        Assert.True(healthy);
    }

    [Fact]
    public async Task Repair_reinstalls_over_a_working_printer_and_leaves_the_default_printer()
    {
        var e = NewVault();
        var (w, rp, r, _) = Broken(0);
        w.Failed("Canon LBP2900", "126", TimeSpan.FromHours(1));
        e.Drv = e.Drv with { HardwareIds = new() { @"usb\vid_04a9&pid_2676", @"USB\Class_07" } };
        var p = new FakePlatform { CodeBefore = 0 };
        var res = await r.RepairAsync(Assert.Single(w.Health().Read()!), new DriverReinstall(e.Installer(p, r), e.Pkg, e.Drv, "u", Hw, "UBND"), null, null, default);
        File.Delete(w.File);
        Assert.True(res.Fixed, string.Join("; ", res.Steps));
        Assert.Equal(2, p.Added.Count);
        Assert.Equal(new[] { ("hp.inf", @"USB\VID_04A9&PID_2676"), ("z-usb.inf", @"USB\VID_04A9&PID_2676") }, p.Forced.Order());
        Assert.Empty(p.Defaults);
        Assert.Equal("restart Spooler", Assert.Single(rp.Calls));
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.RepairDriverDone, true), res.Steps);
        Assert.Equal(DriverReports.InstallAction, Assert.Single(e.Logs()).Action);
    }

    [Fact]
    public async Task Reinstall_windows_refuses_is_not_fixed()
    {
        var e = NewVault();
        var (w, _, r, _) = Broken(0);
        w.Failed("Canon LBP2900", "126", TimeSpan.FromHours(1));
        e.Drv = e.Drv with { HardwareIds = new() { @"USB\VID_04A9&PID_2676" } };
        var p = new FakePlatform { CodeBefore = 0, ForceResult = 5 };
        var res = await r.RepairAsync(Assert.Single(w.Health().Read()!), new DriverReinstall(e.Installer(p, r), e.Pkg, e.Drv, "u", Hw, null), null, null, default);
        Assert.False(res.Fixed);
        Assert.Contains(res.Steps, s => s.Text == Strings.RepairDriver && !s.Ok);
        Assert.Equal(ProblemKind.PrintError, Assert.Single(res.After!.Problems).Kind);
        Assert.Equal(2, p.Added.Count);     // no repair inside the repair
    }

    [Fact]
    public async Task Missing_driver_is_installed_from_the_vault()
    {
        var e = NewVault();
        var (w, rp, r, _) = Broken();
        var p = new FakePlatform();
        p.After.Add(("Canon LBP2900", "USB001"));
        var res = await r.RepairAsync(Assert.Single(w.Health().Read()!), new DriverReinstall(e.Installer(p, r), e.Pkg, e.Drv, "u", Hw, null), null, null, default);
        Assert.Empty(p.Forced);
        Assert.Single(p.Defaults);
        Assert.Contains(res.Steps, s => s.Outcome == Strings.RepairDriverDone);
        Assert.False(res.Fixed);    // Windows (the DeviceWorld) still says 28: pnputil's word is not enough
    }
}
