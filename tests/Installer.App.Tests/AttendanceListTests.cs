using System.IO;
using Installer.App.ViewModels;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Xunit;

namespace Installer.App.Tests;

/// <summary>Danh sách máy in server mode: how often each machine is on, also for machines of Dữ liệu tổng never scanned.</summary>
public class AttendanceListTests
{
    static readonly DateTime Today = new(2026, 12, 14);

    /// <summary>The members this screen reads; the other ones are never called.</summary>
    sealed class Data : IMachineData
    {
        public List<SystemMachine> Master = new();
        public List<ScanBookEntry> Book = new();
        public List<PresenceRow> Presence = new();
        public bool HasAttendance => true;
        public IReadOnlyList<PresenceRow> ReadPresence() => Presence;
        public bool CanWriteMaster => false;
        public List<SystemMachine> ReadMaster() => Master.ToList();
        public List<PendingEntry> ReadPending() => new();
        public List<(string Ids, DateTimeOffset At)> ReadIgnored() => new();
        public List<ScanBookEntry> ReadScanBook() => Book.ToList();
        public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() => null;
        public bool MigrateMasterFromCsv(string csvPath) => false;
        public void SaveMaster(IEnumerable<SystemMachine> machines) => throw new NotSupportedException();
        public void RestoreMasterBackup() => throw new NotSupportedException();
        public void AddPending(IEnumerable<PendingEntry> add) => throw new NotSupportedException();
        public void RemovePending(IEnumerable<string> ids) => throw new NotSupportedException();
        public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) => throw new NotSupportedException();
        public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() => throw new NotSupportedException();
        public void AppendRemoved(IEnumerable<SystemMachine> removed) => throw new NotSupportedException();
        public List<RepairRecord> ReadRepairs() => new();
        public void UpsertRepair(RepairRecord record) => throw new NotSupportedException();
        public void DeleteRepair(string id) => throw new NotSupportedException();
        public void AppendScanBook(ScanBookEntry entry) => throw new NotSupportedException();
    }

    static PresenceRow Days(string ids, int firstAgo, int count) => new(ids, "PC", null, DateOnly.FromDateTime(Today).AddDays(-firstAgo),
        Enumerable.Range(firstAgo, count).Select(i => DateOnly.FromDateTime(Today).AddDays(-i)).ToList());

    [Fact]
    public async Task Tiles_filter_columns_and_export_follow_the_attendance()
    {
        var data = new Data
        {
            Master =
            {
                new("LamThao", "PC1", "S1 | AA-AA-AA-AA-AA-01 | D1", "Dell"), new("VietTri", "PC2", "S2 | AA-AA-AA-AA-AA-02 | D2"),
                new("HoaBinh", "PC3", "S3 | AA-AA-AA-AA-AA-03 | D3"), new("PhuNinh", "PC4", "S4 | AA-AA-AA-AA-AA-04 | D4"),
                new("PhuNinh", "PC5", "S5 |  | "),
            },
            Book = { new(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.FromHours(7)), "Tự động", "LamThao", "PC1", "Dell", "3080", "S1", new() { "AA:AA:AA:AA:AA:01" }, new() { "D1" }) },
            Presence =
            {
                Days("S1 | AA-AA-AA-AA-AA-01 | D1", 0, 10), Days("S1 |  | D1", 5, 10),    // one PC under two keys: 15 different days
                Days("S2 | AA-AA-AA-AA-AA-02 | D2", 9, 14),
                new("S3 | AA-AA-AA-AA-AA-03 | D3", "PC3", null, new(2026, 10, 28), new()),
                Days("S4 | AA-AA-AA-AA-AA-99 | D9", 0, 20),                                // cloned board: not PC4
            },
        };
        var csv = Path.Combine(Path.GetTempPath(), $"si-{Guid.NewGuid():N}.csv");
        var vm = new MachinesViewModel(data, "admin", true, Array.Empty<string>(), null, () => null, _ => csv, _ => true, () => { }, today: () => Today, deferMasterRead: true);
        Assert.Equal("—", vm.ActivityTiles[0].CountText);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);

        Assert.Equal("1", vm.ScannedText);                                                 // never-scanned machines are not "scanned"
        Assert.Equal("Đang thấy 5 / 5 máy", vm.MachineCountText);
        Assert.Equal(new[] { 1, 1, 1, 2 }, vm.ActivityCounts);
        var r = vm.VisibleMachines.ToDictionary(i => i.Row.Hostname!);
        Assert.Equal(("Thường xuyên", "15 ngày", "Hôm nay", "12/12/2026"), (r["PC1"].ActivityText, r["PC1"].DaysText, r["PC1"].LastText, r["PC1"].ScannedText));
        Assert.Equal(("Không thường xuyên", "14 ngày", "05/12/2026", "–"), (r["PC2"].ActivityText, r["PC2"].DaysText, r["PC2"].LastText, r["PC2"].ScannedText));
        Assert.Equal(("Không hoạt động", "0 ngày", "28/10/2026"), (r["PC3"].ActivityText, r["PC3"].DaysText, r["PC3"].LastText));
        Assert.Equal(("Chưa từng điểm danh", "–", "–"), (r["PC4"].ActivityText, r["PC4"].DaysText, r["PC4"].LastText));
        Assert.Equal(SystemStatus.IncompleteInfo, r["PC5"].Row.Status);

        vm.ActivityTiles[2].ToggleCommand.Execute(null);
        Assert.Equal(("Không hoạt động", true, "PC3"), (vm.MachineActivityFilter, vm.ActivityTiles[2].IsSelected, Assert.Single(vm.VisibleMachines).Row.Hostname));
        vm.ExportMachineReportCommand.Execute(null);
        var lines = File.ReadAllLines(csv); File.Delete(csv);
        Assert.Equal("1,HoaBinh,PC3,,S3 | AA-AA-AA-AA-AA-03 | D3,Có trên hệ thống,Không hoạt động,0,28/10/2026,,", lines[1]);
        vm.ActivityTiles[2].ToggleCommand.Execute(null);
        Assert.Equal((5, false), (vm.VisibleMachines.Count, vm.ActivityTiles[2].IsSelected));
    }

    [Fact]
    public void The_overview_bar_shows_every_level_with_its_share()
    {
        var d = new DashboardViewModel(new List<SystemMachine>(), new List<RepairRecord>(), Today, 0, 0, 0) { ShowActivity = true };
        d.SetActivity(new[] { 812, 196, 74, 166 });
        Assert.Equal("Số ngày có bật trong 30 ngày gần nhất · 1.248 máy trong Danh sách máy", d.ActivityNote);
        Assert.Equal(new[] { "65%", "16%", "6%", "13%" }, d.ActivitySlices.Select(s => s.Percent));
        Assert.Equal("Không hoạt động (0 ngày): 74 máy (6%)", d.ActivitySlices[2].Tip);
        d.SetActivity(new[] { 0, 0, 0, 0 });
        Assert.All(d.ActivitySlices, s => Assert.Equal("0%", s.Percent));
    }
}
