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

    void Problem(string key, string name, string host, string unit, int hoursAgo = 1, string problem = "lỗi thiết bị (mã 43)")
    {
        var d = new UsbDevice("USB\\" + key, key, DeviceKind.Printer, name, new() { "USB\\" + key }, new(), 43);
        _b.Logs.Add(new LogEntry(DateTimeOffset.Now.AddHours(-hoursAgo), "u", host, null, DriverReports.ProblemAction, null, null, "Failed", null,
            JsonSerializer.Serialize(new DriverReport(d, unit, null, problem, "Cài lại driver từ kho: Đã cài lại"), Installer.Core.Model.Json.Options)));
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
        Assert.Equal(("Chưa có driver", null, "LamThao", 1), (hp.StateText, hp.VersionHint, hp.UnitsText, hp.Machines));
        Assert.Equal(DateTime.Today.AddDays(-1).ToString("dd/MM/yyyy"), hp.LastSeenText);
        var epson = vm.MissingDrivers[1];
        Assert.Equal(("Kho chưa có driver", "Driver đang chạy: bản 3.1.0.0", 2), (epson.StateText, epson.VersionHint, epson.Machines));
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
    public async Task Problems_first_state_filter_and_count_in_the_title()
    {
        Report(DriverReports.SeenAction, "VID_04B8&PID_1143", "Epson L3150", "pc1", "UBND");
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc2", "LamThao");
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        Problem("VID_04A9&PID_1909", "CanoScan", "pc3", "LamThao", hoursAgo: 2, problem: "đang tạm dừng");
        var vm = new AdminViewModel(_b, () => null, () => null, _ => true, () => { });
        Assert.Equal("Thiết bị cần xử lý", vm.MissingDriversTitle);

        vm = await Open();

        Assert.Equal("Thiết bị cần xử lý (4)", vm.MissingDriversTitle);
        Assert.Equal(new[] { "Cài lỗi (mã 43)", "Có lỗi: đang tạm dừng", "Chưa có driver", "Kho chưa có driver" }, vm.MissingDrivers.Select(r => r.StateText));
        Assert.Equal(new[] { "Cài lại driver từ kho: Đã cài lại", "—" }, new[] { vm.MissingDrivers[0].TriedText, vm.MissingDrivers[2].TriedText });

        Assert.Equal(new[] { "Tất cả trạng thái", "Có lỗi", "Chưa có driver", "Kho chưa có driver" }, vm.MissingDriverStates);
        Assert.Equal("Tất cả trạng thái", vm.MissingDriverStateFilter);
        foreach (var (state, n) in new[] { ("Có lỗi", 2), ("Chưa có driver", 1), ("Kho chưa có driver", 1), ("Tất cả trạng thái", 4) })
        {
            vm.MissingDriverStateFilter = state;
            Assert.Equal(n, vm.MissingDrivers.Count);
        }
        vm.MissingDriverStateFilter = "Có lỗi";
        vm.MissingDriverUnitFilter = "lamthao";
        Assert.Equal("CanoScan", Assert.Single(vm.MissingDrivers).Name);
        Assert.Equal("Thiết bị cần xử lý (4)", vm.MissingDriversTitle);   // the filters do not change what is waiting
    }

    [Fact]
    public async Task Mark_done_hides_the_ticked_problem_rows_until_a_newer_report()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc2", "LamThao");
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        Problem("VID_04A9&PID_1909", "CanoScan", "pc3", "UBND");
        var vm = await Open();
        var tip = vm.MarkDoneTip;
        vm.MissingDrivers.Single(r => r.Name.StartsWith("HP")).IsChecked = true;
        Assert.False(vm.MarkProblemsDoneCommand.CanExecute(null));   // not a problem row
        Assert.Equal(tip, vm.MarkDoneTip);
        vm.MissingDrivers.Single(r => r.Name == "Canon LBP2900").IsChecked = true;
        Assert.True(vm.MarkProblemsDoneCommand.CanExecute(null));
        Assert.NotEqual(tip, vm.MarkDoneTip);

        var busy = false;
        _b.OnWriteLog = () => busy = vm.IsBusy && !vm.BackCommand.CanExecute(null);
        await vm.MarkProblemsDoneCommand.ExecuteAsync(null);

        Assert.True(busy);
        Assert.False(vm.IsBusy);
        Assert.Equal("Đã đánh dấu xử lý 1 dòng lỗi", vm.Status);
        Assert.Equal(new[] { "CanoScan", "HP LaserJet P1102" }, vm.MissingDrivers.Select(r => r.Name));
        Assert.True(vm.MissingDrivers[1].IsChecked);   // the other ticks stay for the export
        Assert.Equal("sadmin", Assert.Single(_b.Logs, e => e.Action == DriverReports.ProblemDoneAction).Username);
        Assert.Equal(2, (await Open()).MissingDrivers.Count);

        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND", hoursAgo: 0);
        Assert.Contains((await Open()).MissingDrivers, r => r.Name == "Canon LBP2900");
    }

    [Fact]
    public async Task A_marked_row_that_comes_back_at_once_is_not_ticked()
    {
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        var vm = await Open();
        vm.MissingDrivers[0].IsChecked = true;
        _b.OnWriteLog = () => Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND", hoursAgo: 0);   // reported while the mark is written

        await vm.MarkProblemsDoneCommand.ExecuteAsync(null);

        Assert.False(Assert.Single(vm.MissingDrivers).IsChecked);
    }

    [Fact]
    public async Task A_ticked_problem_row_hidden_by_the_filter_is_not_marked()
    {
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        Problem("VID_04A9&PID_1909", "CanoScan", "pc4", "LamThao");
        var vm = await Open();
        vm.MissingDriverTicks.AllChecked = true;
        vm.MissingDriverUnitFilter = "UBND";

        await vm.MarkProblemsDoneCommand.ExecuteAsync(null);

        Assert.Equal("Đã đánh dấu xử lý 1 dòng lỗi", vm.Status);
        Assert.Empty(vm.MissingDrivers);
        vm.MissingDriverUnitFilter = "";
        Assert.Equal("CanoScan", Assert.Single(vm.MissingDrivers).Name);
    }

    [Fact]
    public async Task Empty_text_tells_an_empty_list_from_a_filter_without_matches()
    {
        var vm = new AdminViewModel(_b, () => null, () => null, _ => true, () => { });
        await vm.InitialLoad;
        using var held = new ManualResetEventSlim();
        _b.OnReadLogs = () => { _b.OnReadLogs = null; held.Wait(TimeSpan.FromSeconds(10)); };
        vm.SelectedTabIndex = AdminViewModel.MissingDriversTabIndex;
        vm.MissingDriverUnitFilter = "x";
        Assert.Null(vm.MissingDriversEmptyText);   // nothing is known yet
        held.Set();
        await vm.MissingDriversLoad;
        Assert.Equal("Không có thiết bị nào cần xử lý.", vm.MissingDriversEmptyText);

        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        vm = await Open();
        Assert.Null(vm.MissingDriversEmptyText);
        vm.MissingDriverStateFilter = "Chưa có driver";
        Assert.Equal("Không có thiết bị nào khớp bộ lọc.", vm.MissingDriversEmptyText);
    }

    [Fact]
    public async Task Log_shows_a_mark_as_device_names()
    {
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        var vm = await Open();
        vm.MissingDriverTicks.AllChecked = true;
        await vm.MarkProblemsDoneCommand.ExecuteAsync(null);
        var row = new LogRow(_b.Logs[^1]);
        Assert.Equal(("Canon LBP2900", "Canon LBP2900"), (row.DetailText, row.DetailTip));
        Assert.Equal("{\"a\"", new LogRow(_b.Logs[^1] with { Action = "driver-missing", Detail = "{\"a\"" }).DetailTip);
    }

    [Fact]
    public async Task A_mark_that_is_not_saved_keeps_the_row_and_says_so()
    {
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        var vm = await Open();
        vm.MissingDriverTicks.AllChecked = true;
        _b.OnWriteLog = () => throw new IOException("x");

        await vm.MarkProblemsDoneCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(vm.MissingDrivers).IsChecked);
        Assert.StartsWith("Chưa đánh dấu được: ", vm.Error);
        Assert.Null(vm.Status);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Export_leaves_problem_rows_out_and_lists_a_device_once()
    {
        Report(DriverReports.MissingAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc1", "UBND");
        Report(DriverReports.SeenAction, "VID_03F0&PID_1102", "HP LaserJet P1102", "pc2", "UBND", ver: "01/02/2023,3.1.0.0");
        Problem("VID_04A9&PID_2676", "Canon LBP2900", "pc3", "UBND");
        Directory.CreateDirectory(_tmp);
        var vm = await Open();
        Assert.Equal(3, vm.MissingDrivers.Count);
        vm.MissingDrivers[0].IsChecked = true;
        Assert.False(vm.ExportMissingDriversCommand.CanExecute(null));

        vm.MissingDriverTicks.AllChecked = true;
        await vm.ExportMissingDriversCommand.ExecuteAsync(null);

        var file = Assert.Single(Directory.GetFiles(_tmp, "thieu-driver-*.json"));
        Assert.Equal($"Đã xuất 1 thiết bị vào {Path.GetFileName(file)}", vm.Status);
        var d = Assert.Single(JsonSerializer.Deserialize<DriverWantList>(File.ReadAllText(file), Installer.Core.Model.Json.Options)!.Devices);
        Assert.Equal(("HP LaserJet P1102", true, 2, "01/02/2023,3.1.0.0"), (d.Name, d.Missing, d.Machines, d.RunningVersion));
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
