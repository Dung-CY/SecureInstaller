using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Updates;
using Xunit;

namespace Installer.App.Tests;

public class AdminDriversTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drvadm_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    readonly FakeServerAdmin _b = new();
    readonly List<(string Action, string Id, string Detail)> _logged = new();

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    static DriverInfo Info(string id, string name, string cls = "Printer", int ids = 2, string? scanApp = null) =>
        new(id, name, cls, "Canon", "07/01/2020,3.30.0.0", Enumerable.Range(0, ids).Select(i => $"USBPRINT\\X{i}").ToList(), new() { name },
            id + "sha", "Microsoft Windows Hardware Compatibility Publisher", scanApp);

    void Store(params DriverInfo[] drivers) =>
        _b.Catalog = _b.Catalog with { Drivers = drivers.ToList(), Packages = _b.Catalog.Packages.Concat(drivers.Select(FakeServerAdmin.DriverPackage)).ToList() };

    AdminViewModel Make(Func<string, bool>? confirm = null, Func<string?>? pick = null)
    {
        var vm = new AdminViewModel(_b, () => null, () => null, confirm ?? (_ => true), () => { },
            workspaceFactory: () => TempWorkspace.Create(Path.Combine(_tmp, "work"), () => false))
        {
            PickDriverSource = pick,
            Log = (action, pkg, detail) => _logged.Add((action, pkg.Id, detail)),
        };
        return vm;
    }

    string Inf()
    {
        var dir = Path.Combine(_tmp, "Canon LBP2900");
        Directory.CreateDirectory(dir);
        var inf = Path.Combine(dir, "CNAB4STK.INF");
        File.WriteAllText(inf, "[Version]");
        return inf;
    }

    [Fact]
    public async Task Add_driver_appends_row_and_reports_status()
    {
        var inf = Inf();
        _b.OnAddDriver = _ => Info("drv-aaa", "Canon LBP2900");
        var vm = Make(pick: () => inf);
        await vm.InitialLoad;

        await vm.AddDriverCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Contains("AddDriver " + Path.GetDirectoryName(inf), _b.Calls);   // an .inf brings its folder
        var row = Assert.Single(vm.Drivers);
        Assert.Equal(("Canon LBP2900", "Máy in", "Canon", "3.30.0.0", 2, 1), (row.Name, row.KindText, row.Provider, row.Version, row.IdCount, row.Stt));
        Assert.Equal("Đã thêm driver Canon LBP2900.", vm.Status);
        Assert.Equal(("driver-add", "drv-aaa"), (_logged.Single().Action, _logged.Single().Id));
        Assert.Contains("Canon LBP2900", _logged.Single().Detail);
    }

    [Fact]
    public async Task Drivers_of_an_update_zip_are_logged_like_Them_driver()
    {
        Inf();
        var drv = Path.Combine(_tmp, "d.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(_tmp, "Canon LBP2900"), drv);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(drv)));
        UpdateItem Item(string n) => new("driver:" + n, "driver:" + n, n, "Canon", "3.30.0.0", n + ".zip", sha, "MS", false, "Driver", null, null, null);
        var zip = UpdateBundle.Write(Path.Combine(_tmp, "zips"), DateTimeOffset.Now, [(Item("a"), drv), (Item("b"), drv)]);
        var n = 0;
        _b.OnAddDriver = _ => n++ == 0 ? Info("drv-aaa", "Canon LBP2900") : throw new UserMessageException(Strings.DriverExists);
        var vm = Make();
        vm.PickUpdateFiles = () => new[] { zip };
        await vm.InitialLoad;

        await vm.ImportUpdatesCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(("driver-add", "drv-aaa", "Thêm driver Canon LBP2900"), Assert.Single(_logged));
    }

    [Fact]
    public async Task Add_exists_shows_message()
    {
        var inf = Inf();
        _b.OnAddDriver = _ => throw new UserMessageException(Strings.DriverExists);
        var vm = Make(pick: () => inf);
        await vm.InitialLoad;

        await vm.AddDriverCommand.ExecuteAsync(null);
        Assert.Equal(Strings.DriverExists, vm.Error);
        Assert.Empty(vm.Drivers);
        Assert.Empty(_logged);

        var exe = Path.Combine(_tmp, "setup.exe");
        File.WriteAllText(exe, "MZ");
        vm.PickDriverSource = () => exe;
        await vm.AddDriverCommand.ExecuteAsync(null);
        Assert.Equal(Strings.DriverExeRefused, vm.Error);           // refused before the backend is asked
        Assert.Single(_b.Calls, c => c.StartsWith("AddDriver"));
    }

    [Fact]
    public async Task Remove_asks_then_removes_ticked()
    {
        Store(Info("drv-aaa", "Canon LBP2900"), Info("drv-bbb", "HP LaserJet P1102"));
        var answer = false;
        var asked = new List<string>();
        var vm = Make(confirm: q => { asked.Add(q); return answer; });
        await vm.InitialLoad;
        Assert.False(vm.RemoveDriversCommand.CanExecute(null));      // nothing ticked

        vm.Drivers.Single(r => r.Name == "HP LaserJet P1102").IsChecked = true;
        await vm.RemoveDriversCommand.ExecuteAsync(null);
        Assert.Equal("Xóa driver HP LaserJet P1102 khỏi kho?", Assert.Single(asked));
        Assert.DoesNotContain(_b.Calls, c => c.StartsWith("RemoveDriver"));

        answer = true;
        await vm.RemoveDriversCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "RemoveDriver drv-bbb" }, _b.Calls.Where(c => c.StartsWith("RemoveDriver")));
        Assert.Equal("Canon LBP2900", Assert.Single(vm.Drivers).Name);
        Assert.Equal("Đã xóa 1 driver", vm.Status);
        Assert.Equal(("driver-remove", "drv-bbb"), (_logged.Single().Action, _logged.Single().Id));
        Assert.Contains("HP LaserJet P1102", _logged.Single().Detail);
    }

    [Fact]
    public async Task Package_list_excludes_driver_packages()
    {
        _b.Catalog = _b.Catalog with { Packages = new() { FakeServerAdmin.Package("ijscan", "IJ Scan Utility") with { Hidden = true }, FakeServerAdmin.Package("7zip", "7-Zip") } };
        Store(Info("drv-aaa", "Canon CanoScan LiDE 300", "Image", scanApp: "ijscan"));
        var vm = Make();
        await vm.InitialLoad;
        vm.DriverFilter = "scanner";

        Assert.Equal(new[] { "7zip", "ijscan" }, vm.Packages.Select(p => p.Id).OrderBy(i => i));
        Assert.DoesNotContain(vm.PickRows, r => r.PackageId == "drv-aaa");                     // bundles never offer a driver
        var row = Assert.Single(vm.Drivers);
        Assert.Equal("Máy scan", row.KindText);
        Assert.Equal(new[] { "(không có)", "7-Zip", "IJ Scan Utility" }, row.ScanApps.Select(a => a.Label));   // hidden ones included
        Assert.Equal("ijscan", row.ScanApp.Id);

        row.ScanApp = row.ScanApps[0];                                                         // "(không có)"
        await Until(() => _b.Calls.Contains("SetScanApp drv-aaa -"));
        Assert.Null(Assert.Single(_b.Catalog.Drivers!).ScanAppId);
    }

    [Fact]
    public async Task Printers_and_scanners_are_two_lists_and_a_multifunction_driver_is_in_both()
    {
        Store(Info("drv-a", "LBP2900"), Info("drv-b", "LiDE 300", "Image"), Info("drv-c", "MFC-L2700") with { Multi = true });
        var inf = Inf();
        _b.OnAddDriver = _ => Info("drv-d", "LiDE 400", "Image");
        var folder = Directory.CreateDirectory(Path.Combine(_tmp, "xuat")).FullName;
        var vm = Make(pick: () => inf);
        vm.PickDriverListFolder = () => folder;
        await vm.InitialLoad;
        Assert.Equal(("Máy in (2)", "Máy scan (2)", false), (vm.PrinterDriversLabel, vm.ScannerDriversLabel, vm.ShowsScanners));
        Assert.Equal(new[] { "LBP2900", "MFC-L2700" }, vm.Drivers.Select(d => d.Name));
        vm.SetDriverFilterCommand.Execute("scanner");
        Assert.Equal(new[] { (1, "LiDE 300", "Máy scan"), (2, "MFC-L2700", "Đa năng") }, vm.Drivers.Select(d => (d.Stt, d.Name, d.KindText)));

        vm.SetDriverFilterCommand.Execute("printer");
        await vm.AddDriverCommand.ExecuteAsync(null);
        Assert.True(vm.ShowsScanners);                              // the list the new driver went to
        Assert.Contains(vm.Drivers, d => d.Name == "LiDE 400");

        await vm.ExportVaultDriversCommand.ExecuteAsync(null);
        Assert.StartsWith("kiem-tra-driver-", Path.GetFileName(Assert.Single(Directory.GetFiles(folder))));
        Assert.Contains("máy Cập nhật", vm.Status);
    }

    [Fact]
    public async Task Select_all_ticks_every_row()
    {
        Store(Info("drv-aaa", "A"), Info("drv-bbb", "B"), Info("drv-ccc", "C"));
        var vm = Make();
        await vm.InitialLoad;

        vm.DriverTicks.AllChecked = true;
        Assert.All(vm.Drivers, r => Assert.True(r.IsChecked));
        Assert.Equal(new[] { 1, 2, 3 }, vm.Drivers.Select(r => r.Stt));
        Assert.True(vm.RemoveDriversCommand.CanExecute(null));
        vm.DriverTicks.AllChecked = false;
        Assert.DoesNotContain(vm.Drivers, r => r.IsChecked);
    }

    [Fact]
    public async Task Scan_app_choice_is_saved_once_and_logged()
    {
        _b.Catalog = _b.Catalog with { Packages = new()
        {
            FakeServerAdmin.Package("open", "Open") with { ForUnit = true },
            FakeServerAdmin.Package("hidden", "Hidden") with { ForUnit = true, Hidden = true },
            FakeServerAdmin.Package("centre", "Centre"),
        } };
        Store(Info("drv-aaa", "LiDE 300", "Image"));
        var vm = Make();
        await vm.InitialLoad;
        vm.DriverFilter = "scanner";
        var row = Assert.Single(vm.Drivers);
        async Task Pick(string? id, int logged)
        {
            vm.Status = null;
            row.ScanApp = row.ScanApps.Single(a => a.Id == id);
            await Until(() => !vm.IsBusy && vm.Status != null);
            Assert.Equal(logged, _logged.Count);
        }

        await Pick("open", 1);
        Assert.Equal("Đã đặt phần mềm scan cho LiDE 300: Open", vm.Status);
        Assert.Equal(("driver-scan-app", "drv-aaa", "Phần mềm scan cho driver LiDE 300: Open"), _logged[0]);
        foreach (var (id, name, n) in new[] { ("hidden", "Hidden", 2), ("centre", "Centre", 3) })
        {
            await Pick(id, n);
            Assert.Equal($"Đã đặt phần mềm scan cho LiDE 300: {name}", vm.Status);
        }
        await Pick(null, 4);
        Assert.Equal("Đã đặt phần mềm scan cho LiDE 300: (không có)", vm.Status);

        // a reload leaves the vault's own choice in a new row: picking what is stored already publishes nothing
        _b.Catalog = _b.Catalog with { Drivers = _b.Catalog.Drivers!.Select(d => d with { ScanAppId = "open" }).ToList() };
        row.ScanApp = row.ScanApps.Single(a => a.Id == "open");
        Assert.Equal(4, _b.Calls.Count(c => c.StartsWith("SetScanApp")));
        Assert.Equal(4, _logged.Count);
    }

    [Fact]
    public async Task Scan_app_is_not_saved_while_something_else_is_being_saved()
    {
        Store(Info("drv-aaa", "LiDE 300", "Image"));
        _b.Catalog = _b.Catalog with { Packages = _b.Catalog.Packages.Append(FakeServerAdmin.Package("ijscan", "IJ Scan")).ToList() };
        var vm = Make();
        await vm.InitialLoad;
        vm.DriverFilter = "scanner";
        vm.IsBusy = true;
        vm.Drivers[0].ScanApp = vm.Drivers[0].ScanApps[1];
        Assert.DoesNotContain(_b.Calls, c => c.StartsWith("SetScanApp"));
        Assert.Null(vm.Drivers[0].ScanApp.Id);   // the combo shows what the vault holds
    }

    static LogEntry Install(string driver, string host, string? serial, string unit, string status = "Success") =>
        new(DateTimeOffset.Now, "u", host, serial, DriverReports.InstallAction, driver, "1.0", status, null,
            DriverReports.Detail(new UsbDevice("USB\\X", "VID_04A9&PID_2676", DeviceKind.Printer, "LBP2900", new(), new(), 0), unit));

    [Fact]
    public async Task Installed_count_column_from_logs()
    {
        Store(Info("drv-aaa", "Canon LBP2900"), Info("drv-bbb", "HP LaserJet P1102"));
        _b.Logs.AddRange(new[]
        {
            Install("drv-aaa", "UBND-PC01", "S1", "UBND"),
            Install("drv-aaa", "LAMTHAO-PC07", "S2", "LamThao"),
            Install("drv-aaa", "UBND-PC01", "S1", "UBND"),                 // the same machine again
            Install("drv-aaa", "X-PC", "S3", "X", status: "Failed"),       // a failure is not an install
        });
        var vm = Make();
        object? shown = null;
        vm.ShowDialog = d => { shown = d; return false; };
        await vm.InitialLoad;

        Assert.Equal(new[] { 2, 0 }, vm.Drivers.Select(r => r.Installed));
        vm.OpenDriverMachinesCommand.Execute(vm.Drivers[0]);
        var dlg = Assert.IsType<DriverMachinesViewModel>(shown);
        Assert.Equal("Canon LBP2900 · 2 máy đã cài", dlg.Title);
        Assert.Equal(new[] { (1, "UBND-PC01", "UBND"), (2, "LAMTHAO-PC07", "LamThao") }, dlg.Rows.Select(r => (r.Stt, r.Host, r.Unit)));
        dlg.AllChecked = true;
        Assert.All(dlg.Rows, r => Assert.True(r.IsChecked));
    }

    [Fact]
    public async Task Dashboard_shows_driver_and_machine_totals()
    {
        Store(Info("drv-aaa", "Canon LBP2900"), Info("drv-bbb", "HP LaserJet P1102"));
        _b.Logs.AddRange(new[] { Install("drv-aaa", "PC1", "S1", "UBND"), Install("drv-bbb", "PC1", "S1", "UBND"), Install("drv-bbb", "PC2", "S2", "UBND") });
        var d = new DashboardViewModel(new List<Installer.Core.Scanning.SystemMachine>(), new List<Installer.Core.Scanning.RepairRecord>(), DateTime.Today, 0, 0, 0);
        Assert.Equal(("…", "…"), (d.DriverCountText, d.DriverMachinesText));

        await d.LoadDriversAsync(_b);

        Assert.Equal(("2", "2"), (d.DriverCountText, d.DriverMachinesText));   // 2 drivers, 2 machines (PC1 counted once)
    }

    [Fact]
    public async Task Read_only_vault_disables_the_scan_app_combo()
    {
        Store(Info("drv-aaa", "Canon LBP2900"));
        var vm = Make();
        await vm.InitialLoad;
        Assert.True(Assert.Single(vm.Drivers).CanEdit);

        _b.IsReadOnly = true;
        vm = Make();
        await vm.InitialLoad;
        Assert.False(Assert.Single(vm.Drivers).CanEdit);
        Assert.False(vm.AddDriverCommand.CanExecute(null));
    }

    [Fact]
    public void Driver_actions_have_vietnamese_labels_in_the_log()
    {
        string Label(string action) => new LogRow(new LogEntry(DateTimeOffset.Now, "u", "PC", null, action, "drv-aaa", "1", "ok", null, null)).ActionText;
        Assert.Equal(new[] { "Thêm driver", "Xóa driver", "Đặt phần mềm scan", "Cài driver", "Thiết bị chưa có driver", "Kho chưa có driver", "Thiết bị có lỗi", "Đã xử lý thiết bị", "Thiết bị đã hết lỗi" },
            new[] { "driver-add", "driver-remove", "driver-scan-app", DriverReports.InstallAction, DriverReports.MissingAction, DriverReports.SeenAction, DriverReports.ProblemAction, DriverReports.ProblemDoneAction, DriverReports.ProblemFixedAction }.Select(Label));
    }

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }
}
