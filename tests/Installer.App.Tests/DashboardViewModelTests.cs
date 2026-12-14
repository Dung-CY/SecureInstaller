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
    public void The_period_decides_the_columns_and_the_units_of_the_repairs()
    {
        var vm = Make(repairs: new[]
        {
            Rep("a", "KeToan", Today.AddDays(-6), host: "PC-A"),         // ongoing, 6 days: late
            Rep("b", "VanThu", Today.AddDays(-1), host: "PC-B"),         // ongoing
            Rep("c", "ketoan", Today.AddDays(-2), Today),                // done
            Rep("d", "KeToan", Today.AddDays(-89), Today.AddDays(-70)),  // the first day of the 90
            Rep("e", "UBND", new(2025, 12, 1)), Rep("f", "UBND", new(2025, 11, 30)),   // inside and just outside the 12 months
        });

        Assert.Equal((4, 3), (vm.Ongoing, vm.Over));
        Assert.Equal("90 ngày", vm.Periods[vm.PeriodIndex]);
        Assert.Equal(("29/08", "31/08", "23/11"), (vm.Repairs[0].Label, vm.Repairs[1].Label, vm.Repairs[^1].Label));   // cut at day one, then Mondays
        Assert.Equal((2, 1, 1.0, 0.5), (vm.Repairs[^1].First, vm.Repairs[^1].Second, vm.Repairs[^1].FirstRatio, vm.Repairs[^1].SecondRatio));
        Assert.Equal("Tuần từ 23/11: nhận 2, trả 1 máy", vm.Repairs[^1].Tip);
        Assert.Equal(4, vm.Repairs.Sum(w => w.First));
        Assert.Equal(new[] { ("KeToan", 3), ("VanThu", 1) }, vm.RepairUnits.Select(r => (r.Label, r.Value)));

        vm.PeriodIndex = 0;
        Assert.Equal(3, vm.Repairs.Sum(w => w.First));
        Assert.Equal(("28/10", 5), (vm.Repairs[0].Label, vm.Repairs.Count));
        vm.PeriodIndex = 2;
        Assert.Equal((12, "T12", "T11", "Máy nhận và trả theo tháng"), (vm.Repairs.Count, vm.Repairs[0].Label, vm.Repairs[^1].Label, vm.RepairTitle));
        Assert.Equal(5, vm.Repairs.Sum(w => w.First));
        Assert.Equal(vm.Repairs.Sum(w => w.First), vm.RepairUnits.Sum(u => u.Value));
    }

    [Fact]
    public void The_coverage_adds_up_each_machines_first_scan()
    {
        var vm = Make();
        vm.SetFirstScans(new[] { Today.AddDays(-200), Today.AddDays(-89), Today.AddHours(9) });
        Assert.Equal((2, 3), (vm.Coverage[0].Value, vm.Coverage[^1].Value));
        Assert.Equal("Đến hết tuần từ 23/11: 3 máy đã quét", vm.Coverage[^1].Tip);
    }

    [Theory]
    [InlineData(10, 12, "12/25", "11/26", "Máy nhận và trả theo tháng", "Tháng 11/26: nhận 1, trả 0 máy")]
    [InlineData(700, 9, "Q4/24", "Q4/26", "Máy nhận và trả theo quý", "Quý 4/26: nhận 1, trả 0 máy")]
    [InlineData(365 * 5, 6, "2021", "2026", "Máy nhận và trả theo năm", "Năm 2026: nhận 1, trả 0 máy")]
    [InlineData(700000, 14, "2013", "2026", "Máy nhận và trả theo năm", "Năm 2026: nhận 1, trả 0 máy")]   // a mistyped year
    public void Everything_uses_months_quarters_or_years(int oldest, int columns, string first, string last, string title, string tip)
    {
        var vm = Make(repairs: new[] { Rep("a", "KeToan", Today.AddDays(-oldest), Today.AddDays(-oldest)), Rep("b", "KeToan", Today) });
        vm.PeriodIndex = 3;
        Assert.Equal((columns, first, last, title), (vm.Repairs.Count, vm.Repairs[0].Label, vm.Repairs[^1].Label, vm.RepairTitle));
        if (oldest > 300) Assert.Equal(tip, vm.Repairs[^1].Tip);
        Assert.Equal("Toàn bộ thời gian", vm.RepairNote);
    }

    static Installer.Core.Logging.LogEntry Log(string action, string? id, string? version, string status, double daysAgo, string pc, string? serial = null) =>
        new(new DateTimeOffset(Today.AddHours(8).AddDays(-daysAgo)), "u", pc, serial, action, id, version, status, 0, null);

    [Fact]
    public async Task Installs_are_counted_from_the_log_of_twelve_months()
    {
        var b = new FakeServerAdmin();
        b.Catalog.Packages.AddRange(new[]
        {
            FakeServerAdmin.Package("chrome", "Chrome", "9.0"), FakeServerAdmin.Package("chrome", "Chrome", "10.0"),
            FakeServerAdmin.Package("chrome", "Chrome", "11.0") with { Hidden = true },
            FakeServerAdmin.Package("acad", "AutoCAD", "2.0") with { UpdateSource = Installer.Core.Updates.UpdateSources.Pinned },
        });
        b.Logs.AddRange(new[]
        {
            Log("install", "chrome", "9.0", "Success", 1, "PC-1", "S1"), Log("install", "chrome", "9.0", "RebootRequired", 2, "PC-1-cu", "s1"),   // one machine, renamed
            Log("install", "chrome", "10.0", "Success", 3, "PC-2"), Log("install", "chrome", "9.0", "Success", 40, "PC-2"),   // brought up to date
            Log("install", "chrome", "9.0", "Success", 50, "PC-3"), Log("uninstall", "chrome", "9.0", "Success", 45, "PC-3"),
            Log("install", "chrome", "10.0", "Failed", 1, "PC-4"), Log("install", "chrome", "9.0", "Success", 60, "PC-4"),    // the failed update changed nothing
            Log("install", "acad", "1.0", "Success", 1, "PC-1"), Log("install", "cu", "1", "Timeout", 100, "PC-1"),
            Log("install", "chrome", "9.0", "Success", 400, "PC-9"), Log("scan", null, null, "", 1, "PC-1"),
        });
        var vm = Make();
        Assert.False(vm.ShowInstalls);
        await vm.LoadInstallsAsync(b);

        Assert.True(vm.ShowInstalls && vm.InstallsLoaded);
        Assert.Equal("1 lượt lỗi trong 8 lượt", vm.InstallNote);
        Assert.Equal((7, 1), (vm.Installs.Sum(c => c.First), vm.Installs.Sum(c => c.Second)));
        Assert.Equal(new[] { ("Chrome", 4), ("AutoCAD", 1) }, vm.TopPackages.Select(t => (t.Label, t.Value)));
        Assert.Equal(("Chrome", 2), Assert.Single(vm.NeedUpdate.Select(t => (t.Label, t.Value))));   // S1 and PC-4; a pinned package never
        vm.PeriodIndex = 2;
        Assert.Equal("2 lượt lỗi trong 9 lượt", vm.InstallNote);
        Assert.Equal("Lượt cài phần mềm theo tháng", vm.InstallTitle);
        vm.PeriodIndex = 3;                                                              // everything, the install of 400 days ago included
        Assert.Equal("2 lượt lỗi trong 10 lượt", vm.InstallNote);
        Assert.Equal(("Chrome", 5), (vm.TopPackages[0].Label, vm.TopPackages[0].Value));
        Assert.Equal(("Chrome", 2), Assert.Single(vm.NeedUpdate.Select(t => (t.Label, t.Value))));
    }

    [Fact]
    public async Task An_unreadable_log_is_said_so()
    {
        var vm = Make();
        await vm.LoadInstallsAsync(new FakeServerAdmin { OnReadLogs = () => throw new InvalidOperationException() });
        Assert.False(vm.InstallsLoaded);
        Assert.Equal("Không đọc được nhật ký.", vm.InstallState);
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
