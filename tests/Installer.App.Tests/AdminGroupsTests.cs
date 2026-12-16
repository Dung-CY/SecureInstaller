using System.Text.Json;
using Installer.App.ViewModels;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Xunit;

namespace Installer.App.Tests;

public class AdminGroupsTests
{
    static AdminViewModel New(FakeServerAdmin b) => new(b, () => null, () => null, _ => true, () => { });

    [Fact]
    public void Each_tab_belongs_to_one_group()
    {
        var vm = New(new FakeServerAdmin());
        Assert.Equal(new[] { "Kho phần mềm", "Người dùng", "Theo dõi", "Cài đặt" }, vm.Groups.Select(g => g.Name));
        Assert.Equal(Enumerable.Range(0, 11), vm.Groups.SelectMany(g => g.Tabs).Order());
        foreach (var g in vm.Groups) foreach (var t in g.Tabs) { vm.SelectedTabIndex = t; Assert.Equal(g.Index, vm.SelectedGroup); }
        vm.SelectGroupCommand.Execute(2);
        Assert.Equal(AdminViewModel.HistoryTabIndex - 1, vm.SelectedTabIndex);   // Nhật ký, the group's first tab
    }

    [Fact]
    public void Jump_to_history_selects_theo_doi()
    {
        var vm = New(new FakeServerAdmin());
        vm.SelectedTabIndex = AdminViewModel.HistoryTabIndex;
        Assert.Equal("Theo dõi", vm.Groups[vm.SelectedGroup].Name);
        vm.SelectedTabIndex = AdminViewModel.DriverTabIndex;
        Assert.Equal("Kho phần mềm", vm.Groups[vm.SelectedGroup].Name);
    }

    [Fact]
    public async Task Group_label_sums_red_counts()
    {
        var b = new FakeServerAdmin();
        Assert.Equal(("Theo dõi", 0), (New(b).Groups[2].Name, New(b).Groups[2].Count));
        b.Logs.Add(ErrorReports.ToLog(new("app", "x", "IOException", "System.IOException: a\n   at A.B()"), DateTimeOffset.Now.AddHours(-1), "u", "pc1"));
        b.Logs.Add(ErrorReports.ToLog(new("app", "x", "NullReferenceException", "System.NullReferenceException: b\n   at A.C()"), DateTimeOffset.Now.AddHours(-1), "u", "pc1"));
        var d = new UsbDevice("USB\\VID_1&PID_2", "VID_1&PID_2", DeviceKind.Printer, "HP", new() { "USB\\VID_1&PID_2" }, new(), 28);
        b.Logs.Add(new LogEntry(DateTimeOffset.Now.AddDays(-1), "u", "pc2", null, DriverReports.MissingAction, null, null, "ok", null, DriverReports.Detail(d, "UBND")));
        var vm = New(b);
        await vm.InitialLoad;
        vm.SelectedTabIndex = AdminViewModel.MissingDriversTabIndex;
        await vm.MissingDriversLoad;
        await vm.ErrorsLoad;
        Assert.Equal("Lỗi (2)", vm.ErrorsTitle);
        Assert.Equal("Thiết bị cần xử lý (1)", vm.MissingDriversTitle);
        Assert.Equal(("Theo dõi", 3), (vm.Groups[2].Name, vm.Groups[2].Count));
        Assert.Equal((2, 1, 0), (vm.ErrorsCount, vm.MissingDriversCount, vm.Groups[0].Count));
    }

    [Fact]
    public void Folder_mode_cai_dat_has_only_cau_hinh_quet()
    {
        var vm = New(new FakeServerAdmin { IsServer = false });
        Assert.Equal(new[] { 4 }, vm.Groups[3].Tabs);
        Assert.Equal(new[] { 4, 7 }, New(new FakeServerAdmin()).Groups[3].Tabs);
    }
}
