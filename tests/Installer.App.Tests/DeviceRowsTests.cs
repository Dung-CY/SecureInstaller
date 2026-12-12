using Installer.App.ViewModels;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Licensing;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Versioning;

namespace Installer.App.Tests;

public class DeviceRowsTests
{
    static LicenseInfo Lic => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());

    static ScanReport Report => new(DateTimeOffset.Now, new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()),
        new NetworkHistory(new(), true), Lic, Lic, new KeywordScanResult(new(), false, false));

    static readonly PackageEntry DrvPkg = new("drv-abc", "Canon LBP2900", "1.0", InstallerType.Zip, "a.zip", "", null, 60,
        new DetectRule(null, "^x$"), new(), new(), new(), "b.enc", "00", "AA==", Hidden: true);

    static Catalog Cat => Catalog.Empty() with
    {
        Packages = new() { DrvPkg },
        Drivers = new() { new DriverInfo("drv-abc", "Canon LBP2900", "Printer", "Canon", "01/01/2024,1.0", new() { @"USBPRINT\CANONLBP2900287A" }, new(), "00", "MS") },
    };

    static UsbDevice Canon => new(@"USB\VID_04A9&PID_2676\1", @"USBPRINT\CANONLBP2900287A", DeviceKind.Printer, "Canon LBP2900",
        new() { @"USBPRINT\CANONLBP2900287A" }, new(), 28);
    static UsbDevice Unknown => new(@"USB\VID_04A9&PID_1909\2", "VID_04A9&PID_1909", DeviceKind.Scanner, UsbDevices.UnnamedScanner,
        new() { @"USB\VID_04A9&PID_1909" }, new(), 28);
    static UsbDevice Working => Canon with { DeviceId = "USB\\other", ErrorCode = 0 };

    static (PackageListViewModel Vm, List<object> Nav, List<string> Installs) Create(string? user = "u1")
    {
        var nav = new List<object>();
        var installs = new List<string>();
        var vm = new PackageListViewModel(Cat, Report, _ => new List<InstalledApp>(),
            (p, pr, ct) => { installs.Add(p.Id); return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "ok")); },
            (p, d, ct) => Task.FromResult(""), _ => true, _ => { }, nav.Add,
            (p, m, pr, ct) => Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "ok")), (p, m) => true, username: user);
        vm.CreateQueueVm = (t, items, run, back, running) =>
            new QueueInstallViewModel(t, items, run, back, a => new QueueInstallViewModelTests.SyncProgress(a), running);
        return (vm, nav, installs);
    }

    [Fact]
    public async Task Device_with_match_shows_install()
    {
        var (vm, _, _) = Create();
        vm.ScanDevices = () => new List<UsbDevice> { Canon, Working };
        await vm.LoadDevicesAsync();
        var row = Assert.Single(vm.Devices);
        Assert.True(vm.HasDevices);
        Assert.Equal("Canon LBP2900 chưa có driver", row.Text);
        Assert.Equal("Máy in", row.KindText);
        Assert.Null(row.VidPid);
        Assert.True(row.CanInstall);
        Assert.Null(row.Note);
        Assert.True(row.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Device_without_match_shows_reported_note()
    {
        var (vm, _, _) = Create();
        vm.ScanDevices = () => new List<UsbDevice> { Unknown };
        await vm.LoadDevicesAsync();
        var row = Assert.Single(vm.Devices);
        Assert.Equal("Máy scan (chưa rõ tên) chưa có driver", row.Text);
        Assert.Equal("Máy scan", row.KindText);
        Assert.Equal("VID_04A9&PID_1909", row.VidPid);
        Assert.False(row.CanInstall);
        Assert.Equal("đã báo quản trị", row.Note);
        Assert.False(row.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task No_devices_hides_group()
    {
        var (vm, _, _) = Create();
        Assert.False(vm.HasDevices);
        vm.ScanDevices = () => new List<UsbDevice> { Working };
        await vm.LoadDevicesAsync();
        Assert.Empty(vm.Devices);
        Assert.False(vm.HasDevices);
    }

    [Fact]
    public async Task Install_queues_driver_package()
    {
        var (vm, nav, installs) = Create();
        var scans = 0;
        vm.ScanDevices = () => { scans++; return new List<UsbDevice> { Canon }; };
        await vm.LoadDevicesAsync();
        vm.Devices[0].InstallCommand.Execute(null);
        var q = Assert.IsType<QueueInstallViewModel>(Assert.Single(nav));
        await q.Completion;
        Assert.Equal(new[] { "drv-abc" }, installs);
        Assert.False(vm.Devices[0].InstallCommand.CanExecute(null));   // one queue at a time
        q.BackCommand.Execute(null);
        for (var i = 0; i < 100 && scans < 2; i++) await Task.Delay(20);   // the rescan after the queue runs off the UI thread
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task Guest_session_still_sees_group()
    {
        var (vm, _, _) = Create(user: null);
        vm.ScanDevices = () => new List<UsbDevice> { Canon };
        await vm.LoadDevicesAsync();
        Assert.True(vm.HasDevices);
        Assert.True(vm.Devices[0].CanInstall);
    }

    [Fact]
    public async Task Every_scan_is_handed_over_for_reporting()
    {
        var (vm, _, _) = Create();
        var reported = new List<IReadOnlyList<UsbDevice>>();
        vm.ReportDevices = reported.Add;
        vm.ScanDevices = () => new List<UsbDevice>();
        await vm.LoadDevicesAsync();
        vm.ScanDevices = () => new List<UsbDevice> { Unknown, Working };   // plugged in after the login
        await vm.LoadDevicesAsync();
        Assert.Equal(new[] { 0, 2 }, reported.Select(r => r.Count));
        Assert.Equal("đã báo quản trị", Assert.Single(vm.Devices).Note);
    }
}
