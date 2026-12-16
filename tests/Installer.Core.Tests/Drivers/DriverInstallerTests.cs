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
            Events.Add("add");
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
            Events.Add("force");
            Forced.Add((Path.GetFileName(infPath), hardwareId));
            reboot = false;
            return Path.GetFileName(infPath) == "hp.inf" ? ForceResult : 259;   // the companion INF does not know the id
        }
        /// <summary>Who has the hardware id (null = unreadable) and the driver those devices run.</summary>
        public List<string>? Holders = new() { DeviceWorld.Parent };
        public (DateTime?, Version?) Installed = (new DateTime(2020, 1, 1), new Version(1, 0));
        public IReadOnlyList<string> DevicesWith(string hardwareId) => Holders ?? throw new InvalidOperationException("wmi");
        public (DateTime? Date, Version? Version) InstalledDriver(string deviceId) => Installed;
        /// <summary>trust/untrust around add/force, in order.</summary>
        public List<string> Events { get; } = new();
        public List<(string Folder, string Thumb)> Trusted { get; } = new();
        public bool CatCarriesIt = true;
        public IDisposable? Trust(string folder, string thumbprint)
        {
            Trusted.Add((folder, thumbprint));
            if (!CatCarriesIt) return null;
            Events.Add("trust");
            return new Undo(() => Events.Add("untrust"));
        }
        sealed class Undo(Action a) : IDisposable { public void Dispose() => a(); }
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
    Env NewVault(Func<string, CatSignature>? cat = null)
    {
        var root = Path.Combine(_tmp, "Kho Dự án " + _vaults++);
        VaultStore.Create(root, "admin", "pw-1");
        var store = VaultStore.Open(root);
        var s = store.Unlock("admin", "pw-1", T0);
        var dir = DriverFixture.Folder(_tmp, new()
        {
            ["hp.inf"] = DriverFixture.PrinterInf(),
            ["z-usb.inf"] = DriverFixture.PrinterInf(cls: "USB", cat: "usb.cat", file: "usbdrv.dll"),
            ["a-x86.inf"] = DriverFixture.PrinterInf(deco: "NTx86", cat: "x86.cat"),   // left out of the package
        }, "hp.cat", "hpdrv.dll", "usb.cat", "usbdrv.dll");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "deep.inf"), "[Version]");
        var d = new VaultAdmin(s).AddDriver(dir, cat ?? DriverFixture.MsCat);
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

    const string Thumb = "AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12";
    Env VendorVault() => NewVault(c => DriverFixture.MsCat(c) with { Microsoft = false, Signer = "CN=HP Inc.", Thumbprint = Thumb });

    [Fact]
    public async Task Install_trusts_vendor_cert_around_pnputil()
    {
        var e = VendorVault();
        Assert.Equal(Thumb, e.Drv.VendorThumbprint);
        var p = new FakePlatform();
        Assert.Equal(InstallStatus.Success, (await Run(e, p)).Status);
        Assert.Equal(new[] { "trust", "add", "add", "untrust" }, p.Events);
        var (folder, thumb) = Assert.Single(p.Trusted);
        Assert.Equal(Thumb, thumb);
        Assert.Equal("installer", Path.GetFileName(folder));

        p = new FakePlatform { Exit = inf => inf == "z-usb.inf" ? 5 : 0 };
        Assert.Equal(InstallStatus.Failed, (await Run(e, p)).Status);
        Assert.Equal(new[] { "trust", "add", "untrust" }, p.Events);

        p = new FakePlatform { Exit = _ => throw new OperationCanceledException() };
        Assert.Equal(InstallStatus.Failed, (await Run(e, p)).Status);
        Assert.Equal(new[] { "trust", "add", "untrust" }, p.Events);

        // a repair forces the driver over a working one: still inside the trust
        e.Drv = e.Drv with { DriverVer = "01/01/2021,1.0", HardwareIds = new() { @"USB\VID_03F0&PID_2B17" } };
        p = new FakePlatform { CodeBefore = 43, Holders = new() { Device.DeviceId } };
        var ins = e.Installer(p);
        var o = await ins.ReinstallAsync(new DriverReinstall(ins, e.Pkg, e.Drv, "u", Hw, null), Device, new[] { Device.DeviceId }, new Progress<InstallProgress>(), default);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal(new[] { "trust", "add", "add", "force", "force", "untrust" }, p.Events);   // the companion INF, then hp.inf
    }

    [Fact]
    public async Task Install_of_whql_driver_trusts_nothing()
    {
        var e = NewVault();
        Assert.Null(e.Drv.VendorThumbprint);
        var p = new FakePlatform();
        Assert.Equal(InstallStatus.Success, (await Run(e, p)).Status);
        Assert.Empty(p.Trusted);
    }

    [Fact]
    public async Task Install_fails_when_no_cat_carries_the_thumbprint()
    {
        var e = VendorVault();
        var p = new FakePlatform { CatCarriesIt = false };
        var r = await Run(e, p);
        Assert.Equal((InstallStatus.Failed, Strings.DriverSignerChanged), (r.Status, r.Message));
        Assert.Empty(p.Added);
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
        e.Drv = e.Drv with { DriverVer = "01/01/2021,1.0", HardwareIds = new() { @"usb\vid_04a9&pid_2676", @"USB\Class_07" } };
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
        e.Drv = e.Drv with { DriverVer = "01/01/2021,1.0", HardwareIds = new() { @"USB\VID_04A9&PID_2676" } };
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

    /// <summary>Repairs a printer with a driver-type print error (or the given device code) using a vault driver dated 01/01/2021,1.0.</summary>
    async Task<(RepairResult Res, FakePlatform P)> Reinstall(int code, FakePlatform p, string driverVer = "01/01/2021,1.0", string error = "126")
    {
        var e = NewVault();
        var (w, _, r, _) = Broken(code);
        w.Failed("Canon LBP2900", error, TimeSpan.FromHours(1));
        e.Drv = e.Drv with { DriverVer = driverVer, HardwareIds = new() { @"USB\VID_04A9&PID_2676" } };
        p.CodeBefore = p.CodeAfter = code;
        var res = await r.RepairAsync(Assert.Single(w.Health().Read()!), new DriverReinstall(e.Installer(p, r), e.Pkg, e.Drv, "u", Hw, null), null, null, default);
        File.Delete(w.File);
        return (res, p);
    }

    public static TheoryData<DateTime?, string?, string?> Versions => new()
    {
        { new DateTime(2020, 5, 1), "9.0", null },                       // older date wins over a higher version
        { new DateTime(2021, 1, 1), "0.9", null },
        { new DateTime(2021, 1, 1), "1.0", null },                       // the same one
        { new DateTime(2021, 1, 1), "1.1", Strings.DriverNewerKept },
        { new DateTime(2022, 1, 1), "0.1", Strings.DriverNewerKept },
        { null, "1.0", Strings.DriverVersionUnknown },
        { new DateTime(2021, 1, 1), null, Strings.DriverVersionUnknown },
    };

    [Theory, MemberData(nameof(Versions))]
    public async Task Working_device_never_gets_an_older_driver(DateTime? date, string? version, string? refused)
    {
        var (res, p) = await Reinstall(0, new FakePlatform { Installed = (date, version is null ? null : new Version(version)) });
        var step = Assert.Single(res.Steps, s => s.Text == Strings.RepairDriver);
        Assert.Equal((refused ?? Strings.RepairDriverDone, refused is null), (step.Outcome, step.Ok));
        Assert.Equal(refused is null, p.Forced.Count > 0);
        Assert.Equal(refused is null, p.Added.Count > 0);
        Assert.Equal(refused is null, res.Fixed);
    }

    [Fact]
    public async Task Vault_driver_without_a_readable_version_is_not_put_over_a_working_one()
    {
        var (res, p) = await Reinstall(0, new FakePlatform(), driverVer: "x");
        Assert.Empty(p.Forced);
        Assert.Contains(res.Steps, s => s.Outcome == Strings.DriverVersionUnknown);
    }

    [Fact]
    public async Task Device_in_error_43_may_go_back_to_the_vault_driver()
    {
        var (_, p) = await Reinstall(43, new FakePlatform { Installed = (new DateTime(2025, 1, 1), new Version(9, 0)) });
        Assert.NotEmpty(p.Forced);
    }

    [Fact]
    public async Task Unreadable_device_code_is_never_forced()
    {
        var e = NewVault();
        e.Drv = e.Drv with { DriverVer = "01/01/2021,1.0", HardwareIds = new() { @"USB\VID_03F0&PID_2B17" } };
        var p = new FakePlatform { CodeBefore = -1, CodeAfter = -1 };
        var ins = e.Installer(p);
        var o = await ins.ReinstallAsync(new DriverReinstall(ins, e.Pkg, e.Drv, "u", Hw, null), Device, new[] { Device.DeviceId }, new Progress<InstallProgress>(), default);
        Assert.Equal((InstallStatus.Failed, Strings.RepairUnreadable), (o.Status, o.Message));
        Assert.Empty(p.Forced);
        Assert.Empty(p.Added);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(43)]
    public async Task Nothing_is_forced_while_an_identical_printer_is_plugged_in_or_that_cannot_be_read(int code)
    {
        var (res, p) = await Reinstall(code, new FakePlatform { Holders = new() { DeviceWorld.Parent, @"USB\VID_04A9&PID_2676\SN2" } });
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.DriverSameModel, false), res.Steps);
        Assert.Empty(p.Forced);
        Assert.Empty(p.Added);
        Assert.False(res.Fixed);
        (res, p) = await Reinstall(code, new FakePlatform { Holders = null });
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.RepairUnreadable, false), res.Steps);
        Assert.Empty(p.Forced);
    }

    [Fact]
    public async Task Compatible_id_is_never_forced()
    {
        var e = NewVault();
        e.Drv = e.Drv with { DriverVer = "01/01/2021,1.0", HardwareIds = new() { "GENERIC_PCL" } };
        var p = new FakePlatform { CodeBefore = 0 };
        var ins = e.Installer(p);
        var d = Device with { ErrorCode = 0, CompatibleIds = new() { "GENERIC_PCL" } };
        var o = await ins.ReinstallAsync(new DriverReinstall(ins, e.Pkg, e.Drv, "u", Hw, null), d, new[] { d.DeviceId }, new Progress<InstallProgress>(), default);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Empty(p.Forced);
    }

    [Fact]
    public async Task No_driver_plus_an_old_print_error_still_installs_once()
    {
        var (res, p) = await Reinstall(28, new FakePlatform(), error: "5");   // an error the driver is not blamed for
        Assert.Equal(2, p.Added.Count);
        Assert.Empty(p.Forced);
        Assert.Single(res.Steps, s => s.Text == Strings.RepairDriver);
    }

    sealed class BlockedWmi : IWmi
    {
        public readonly ManualResetEventSlim Gate = new();
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string wql, string scope = @"root\cimv2") { Gate.Wait(); throw new InvalidOperationException(); }
    }

    [Fact]
    public async Task Noting_a_successful_install_can_neither_fail_it_nor_hold_it()
    {
        var e = NewVault();
        var w = new DeviceWorld();
        var wmi = new BlockedWmi();
        var r = new DeviceRepair(new FakeRepairPlatform(w), new DeviceHealth(wmi, w.Reg, w.Events, w.File)) { NoteTimeout = TimeSpan.FromMilliseconds(50) };
        var o = await Run(e, new FakePlatform(), r, Device).WaitAsync(TimeSpan.FromSeconds(30));
        wmi.Gate.Set();
        Assert.Equal(InstallStatus.Success, o.Status);
    }

    [Fact]
    public async Task A_print_queue_entry_with_the_same_id_is_not_called_another_device()
    {
        const string queue = @"SWD\PRINTENUM\{1D19395F-F6E5-42A8-95AC-31DFCC081719}";
        var (res, p) = await Reinstall(0, new FakePlatform { Holders = new() { DeviceWorld.Parent, queue } });
        Assert.Empty(p.Forced);
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.DriverInstallFailed, false), res.Steps);
        (res, p) = await Reinstall(0, new FakePlatform { Holders = new() { queue, @"USB\VID_04A9&PID_2676\SN2" } });
        Assert.Empty(p.Forced);
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.DriverSameModel, false), res.Steps);
    }
}
