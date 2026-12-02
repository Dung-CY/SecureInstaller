using Installer.App.ViewModels;
using Installer.Core.Scanning;
using Xunit;

namespace Installer.App.Tests;

public class DashboardViewModelTests
{
    static readonly DateTime Today = new(2026, 11, 26);   // a Thursday

    static RepairRecord Rep(string id, string unit, DateTime received, DateTime? returned = null, string host = "PC") =>
        new(id, unit, host, "", received, "admin", "Hỏng", null, null, null, returned);

    static DashboardViewModel Make(IEnumerable<SystemMachine>? master = null, IEnumerable<RepairRecord>? repairs = null) =>
        new((master ?? Array.Empty<SystemMachine>()).ToList(), (repairs ?? Array.Empty<RepairRecord>()).ToList(), Today, 12, 5, 1);

    [Fact]
    public void Every_unit_is_listed_most_machines_first_and_the_search_narrows_them()
    {
        var master = new List<SystemMachine>();
        void Add(string? unit, int n) { for (int i = 0; i < n; i++) master.Add(new(unit, $"{unit}-{i}", "")); }
        Add("KeToan", 9); Add("VanThu", 4); Add(null, 2);
        for (int u = 0; u < 7; u++) Add($"DV{u}", 1);
        var vm = Make(master);

        Assert.Equal(22, vm.MasterCount);
        Assert.Equal("9 đơn vị", vm.UnitCountText);                 // the blank unit is not a unit
        Assert.Equal(10, vm.UnitBars.Count);                        // none folded away
        Assert.Equal(("KeToan", 9, 1.0), (vm.UnitBars[0].Label, vm.UnitBars[0].Value, vm.UnitBars[0].Ratio));
        Assert.Equal("VanThu", vm.UnitBars[1].Label);
        Assert.Equal("(Chưa có đơn vị)", vm.UnitBars[2].Label);
        Assert.Equal((1, "40,9%"), (vm.UnitBars[0].Stt, vm.UnitBars[0].Percent));
        vm.UnitSearch = "ke toan".Replace(" ", "");
        Assert.Equal("KeToan", Assert.Single(vm.ShownUnitBars).Label);
        vm.UnitSearch = "xyz";
        Assert.True(vm.NoUnitShown);
        Assert.Equal(22, vm.UnitBars.Sum(b => b.Value));
    }

    [Fact]
    public void Repairs_show_eight_weeks_ongoing_late_and_the_longest()
    {
        var vm = Make(repairs: new[]
        {
            Rep("a", "KeToan", Today.AddDays(-6), host: "PC-A"),         // ongoing, 6 days: late
            Rep("b", "VanThu", Today.AddDays(-1), host: "PC-B"),         // ongoing
            Rep("c", "KeToan", Today.AddDays(-2), Today),                // done
            Rep("d", "KeToan", Today.AddDays(-80), Today.AddDays(-70)),  // outside the 8 weeks
        });

        Assert.Equal((2, 1), (vm.Ongoing, vm.Over));
        Assert.Equal(8, vm.Weeks.Count);
        Assert.Equal("23/11", vm.Weeks[^1].Label);                     // this week starts on Monday 23/11
        Assert.Equal((2, 1), (vm.Weeks[^1].Received, vm.Weeks[^1].Done)); // b and c received, c returned this week
        Assert.Equal(1, vm.Weeks[^2].Received);                       // a, received Friday 20/11
        Assert.Equal((3, 1), (vm.Weeks.Sum(w => w.Received), vm.Weeks.Sum(w => w.Done)));
        Assert.Equal(1.0, vm.Weeks[^1].ReceivedRatio);                 // both series share one scale
        Assert.Equal(new[] { "PC-A", "PC-B" }, vm.LongRepairs.Select(r => r.Host));
        Assert.True(vm.LongRepairs[0].Over);
    }

    [Fact]
    public void Scan_figures_arrive_later_grouped_by_source_and_status()
    {
        var vm = Make();
        Assert.False(vm.ScanLoaded);
        Assert.Equal("…", vm.PendingText);

        vm.SetScan(new[] { "Quét", "Quét", "Đăng nhập", "Sổ sửa chữa" }, onSystem: 6, incomplete: 1, notOnSystem: 3);

        Assert.True(vm.ScanLoaded);
        Assert.Equal("4", vm.PendingText);
        Assert.Equal("Chờ duyệt: Quét 2 · Đăng nhập 1 · Sổ sửa chữa 1", vm.PendingLine);
        Assert.Equal("10", vm.ScannedText);
        Assert.Equal(new[] { (6, "60%"), (1, "10%"), (3, "30%") }, vm.StatusSlices.Select(s => (s.Value, s.Percent)));
        Assert.All(vm.StatusSlices, s => Assert.NotNull(s.Arc));

        vm.SetScan(Array.Empty<string>(), onSystem: 5, incomplete: 0, notOnSystem: 0);   // one state only: a full ring, nothing waiting
        Assert.Equal("Không có máy chờ duyệt", vm.PendingLine);
        Assert.NotNull(vm.StatusSlices[0].Arc);
        Assert.Null(vm.StatusSlices[1].Arc);                           // an empty state draws nothing but stays in the legend
    }

    [Fact]
    public void Software_counts_come_from_the_main_list()
    {
        var vm = Make();
        Assert.Equal((12, "Máy này: 5 chưa cài · 1 cần cập nhật"), (vm.PackageCount, vm.PackageDetail));
    }
}
