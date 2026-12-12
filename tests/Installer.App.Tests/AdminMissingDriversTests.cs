using System.IO;
using System.Text.Json;
using Installer.App.ViewModels;
using Installer.Core.Drivers;
using Installer.Core.Logging;
using Xunit;

namespace Installer.App.Tests;

public class AdminMissingDriversTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drvmiss_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    readonly FakeServerAdmin _b = new();

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    void Report(string action, string key, string name, string host, string unit, int daysAgo = 1, string? ver = null)
    {
        var d = new UsbDevice("USB\\" + key, key, DeviceKind.Printer, name, new() { "USBPRINT\\" + key, "USB\\" + key }, new(),
            action == DriverReports.MissingAction ? 28 : 0, ver is null ? null : "HP", ver);
        _b.Logs.Add(new LogEntry(DateTimeOffset.Now.AddDays(-daysAgo), "u", host, null, action, null, null, "ok", null, DriverReports.Detail(d, unit)));
    }

    async Task<AdminViewModel> Open()
    {
        var vm = new AdminViewModel(_b, () => null, () => null, _ => true, () => { }) { PickDriverListFolder = () => _tmp };
        await vm.InitialLoad;
        vm.SelectedTabIndex = AdminViewModel.MissingDriversTabIndex;
        await vm.MissingDriversLoad;
        return vm;
    }

    [Fact]
    public async Task Rows_sorted_missing_first()
    {
        Report(DriverReports.SeenAction, "VID_04B8&PID_1143", "Epson L3150", "pc1", "UBND", ver: "01/02/2023,3.1.0.0");
        Report(DriverReports.SeenAction, "VID_04B8&PID_1143", "Epson L3150", "pc2", "UBND", ver: "01/02/2023,3.1.0.0");
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc3", "LamThao");

        var vm = await Open();

        Assert.Null(vm.Error);
        Assert.Equal(new[] { "HP LaserJet P1102", "Epson L3150" }, vm.MissingDrivers.Select(r => r.Name));
        Assert.Equal(new[] { 1, 2 }, vm.MissingDrivers.Select(r => r.Stt));
        var hp = vm.MissingDrivers[0];
        Assert.Equal(("Chưa có driver", null, "USBPRINT\\VID_03F0&PID_1102", "LamThao", 1), (hp.StateText, hp.VersionHint, hp.FirstId, hp.UnitsText, hp.Machines));
        Assert.Equal(DateTime.Today.AddDays(-1).ToString("dd/MM/yyyy"), hp.LastSeenText);
        var epson = vm.MissingDrivers[1];
        Assert.Equal(("Kho chưa có driver", "bản 3.1.0.0", 2), (epson.StateText, epson.VersionHint, epson.Machines));
        Assert.Contains("USB\\VID_04B8&PID_1143", epson.IdsTooltip);
    }

    [Fact]
    public async Task Export_uses_ticked_rows_only()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc1", "UBND");
        Report(DriverReports.MissingAction, "VID_04A9&PID_1909", "Canon", "pc2", "UBND");
        Directory.CreateDirectory(_tmp);
        var vm = await Open();

        vm.MissingDrivers.Single(r => r.Name == "Canon").IsChecked = true;
        Assert.True(vm.ExportMissingDriversCommand.CanExecute(null));
        await vm.ExportMissingDriversCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        var file = Assert.Single(Directory.GetFiles(_tmp, "thieu-driver-*.json"));
        Assert.Equal($"Đã xuất 1 thiết bị vào {Path.GetFileName(file)}", vm.Status);
        var list = JsonSerializer.Deserialize<DriverWantList>(File.ReadAllText(file), Installer.Core.Model.Json.Options)!;
        Assert.Equal("Canon", Assert.Single(list.Devices).Name);
    }

    [Fact]
    public async Task Export_with_nothing_ticked_disabled()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc1", "UBND");
        var vm = await Open();

        Assert.False(vm.ExportMissingDriversCommand.CanExecute(null));
        vm.MissingDriverTicks.AllChecked = true;
        Assert.True(vm.ExportMissingDriversCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unit_filter_limits_rows()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc1", "UBND");
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc2", "LamThao");
        Report(DriverReports.MissingAction, "VID_04A9&PID_1909", "Canon", "pc3", "LamThao");
        Report(DriverReports.MissingAction, "VID_04B8&PID_1143", "Epson", "pc4", "UBND");
        Directory.CreateDirectory(_tmp);
        var vm = await Open();
        Assert.Equal(new[] { ("LamThao", 2), ("UBND", 2) }, vm.MissingDriverUnits.Select(u => (u.Name, u.Count)));
        vm.MissingDriverTicks.AllChecked = true;

        vm.MissingDriverUnitFilter = "lamthao";

        Assert.Equal(new[] { "Canon", "HP LaserJet P1102" }, vm.MissingDrivers.Select(r => r.Name).Order());
        Assert.Equal("UBND, LamThao".Split(", ").Order(), vm.MissingDrivers.Single(r => r.Name.StartsWith("HP")).UnitsText.Split(", ").Order());
        await vm.ExportMissingDriversCommand.ExecuteAsync(null);   // the hidden, ticked Epson row stays out
        var list = JsonSerializer.Deserialize<DriverWantList>(File.ReadAllText(Directory.GetFiles(_tmp, "thieu-driver-*.json").Single()), Installer.Core.Model.Json.Options)!;
        Assert.Equal(2, list.Devices.Count);
        Assert.DoesNotContain(list.Devices, d => d.Name == "Epson");
    }

    [Fact]
    public async Task An_older_load_finishing_last_does_not_replace_a_newer_one()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "Cũ", "pc1", "UBND");
        var vm = await Open();
        vm.SelectedTabIndex = 0;
        using var held = new ManualResetEventSlim();
        using var reading = new ManualResetEventSlim();
        _b.OnReadLogs = () => { _b.OnReadLogs = null; reading.Set(); held.Wait(TimeSpan.FromSeconds(10)); };
        vm.SelectedTabIndex = AdminViewModel.MissingDriversTabIndex;
        var slow = vm.MissingDriversLoad;
        Assert.True(reading.Wait(TimeSpan.FromSeconds(10)));

        Report(DriverReports.MissingAction, "VID_04A9&PID_1909", "Mới", "pc2", "UBND");
        _b.Logs.RemoveAt(0);   // the slow read already holds the old list
        vm.SelectedTabIndex = 0;
        vm.SelectedTabIndex = AdminViewModel.MissingDriversTabIndex;
        await vm.MissingDriversLoad;
        Assert.Equal("Mới", Assert.Single(vm.MissingDrivers).Name);
        Assert.False(vm.IsLoadingMissingDrivers);

        _b.Logs.Clear();
        held.Set();
        await slow;
        Assert.Equal("Mới", Assert.Single(vm.MissingDrivers).Name);
    }
}
