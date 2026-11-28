using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>One bar: its length is <see cref="Ratio"/> of the longest bar of its chart.</summary>
public sealed record BarItem(string Label, int Value, double Ratio, string Tip)
{
    public GridLength Fill => new(Math.Max(Ratio, 0.0001), GridUnitType.Star);
    public GridLength Rest => new(Math.Max(1 - Ratio, 0.0001), GridUnitType.Star);
}

/// <summary>A repair still open, longest first.</summary>
public sealed record LongRepair(int Stt, string Host, string Unit, string Reason, string DaysText, bool Over);

/// <summary>"Tổng quan" (admins only): the whole vault at a glance — machines per unit, repairs per week, what waits for approval.
/// Everything here is cheap to read; the scanned-machine figures arrive later from the background count of the scan book.</summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    public const int MaxBars = 8, Weeks = 8, LongestShown = 4;
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public DashboardViewModel(IReadOnlyList<SystemMachine> master, IReadOnlyList<RepairRecord> repairs, DateTime today,
        int packageCount, int missingHere, int updatesHere)
    {
        MasterCount = master.Count;
        var units = master.GroupBy(m => string.IsNullOrWhiteSpace(m.Unit) ? null : m.Unit!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Label: g.Key ?? "(Chưa có đơn vị)", Count: g.Count(), Real: g.Key != null))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        UnitCountText = $"{units.Count(u => u.Real)} đơn vị";
        var shown = units.Count > MaxBars ? units.Take(MaxBars - 1).ToList() : units;
        var bars = shown.Select(u => (u.Label, u.Count)).ToList();
        if (units.Count > MaxBars)
        {
            var rest = units.Skip(MaxBars - 1).ToList();
            bars.Add(($"Khác ({rest.Count} đơn vị)", rest.Sum(u => u.Count)));
        }
        UnitBars = Bars(bars, n => $"{n:N0} máy");

        var open = repairs.Where(r => !r.Done).ToList();
        Ongoing = open.Count;
        Over = open.Count(r => r.IsOver(today));
        DoneThisMonth = repairs.Count(r => r.Returned is { } x && x.Year == today.Year && x.Month == today.Month);
        var monday = today.Date.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var weeks = Enumerable.Range(0, Weeks).Select(i => monday.AddDays(-7 * (Weeks - 1 - i))).ToList();
        WeekBars = Bars(weeks.Select(w => (w.ToString("dd/MM", Vi), repairs.Count(r => r.Received.Date >= w && r.Received.Date < w.AddDays(7)))).ToList(),
            n => $"{n} máy nhận sửa");
        LongRepairs = open.OrderByDescending(r => r.Days(today)).ThenBy(r => r.Received).Take(LongestShown)
            .Select((r, i) => new LongRepair(i + 1, string.IsNullOrWhiteSpace(r.Hostname) ? "(chưa có tên máy)" : r.Hostname!, r.Unit ?? "",
                r.Reason, $"{r.Days(today)} ngày", r.IsOver(today))).ToList();

        PackageCount = packageCount;
        PackageDetail = $"Máy này: {missingHere} chưa cài · {updatesHere} cần cập nhật";
    }

    private static List<BarItem> Bars(IReadOnlyList<(string Label, int Value)> data, Func<int, string> unit)
    {
        var max = Math.Max(1, data.Count == 0 ? 1 : data.Max(d => d.Value));
        return data.Select(d => new BarItem(d.Label, d.Value, (double)d.Value / max, $"{d.Label}: {unit(d.Value)}")).ToList();
    }

    public int MasterCount { get; }
    public string UnitCountText { get; }
    public IReadOnlyList<BarItem> UnitBars { get; }
    public int Ongoing { get; }
    public int Over { get; }
    public int DoneThisMonth { get; }
    public string RepairDetail => Over > 0 ? $"⚠ {Over} máy quá {RepairRecord.OverDays} ngày" : $"Xong tháng này: {DoneThisMonth}";
    public IReadOnlyList<BarItem> WeekBars { get; }
    public IReadOnlyList<LongRepair> LongRepairs { get; }
    public bool HasLongRepairs => LongRepairs.Count > 0;
    public int PackageCount { get; }
    public string PackageDetail { get; }

    // ---- filled once the scan book has been counted in the background ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PendingText), nameof(PendingDetail))] private bool _scanLoaded;
    [ObservableProperty] private IReadOnlyList<BarItem> _pendingBars = Array.Empty<BarItem>();
    [ObservableProperty] private IReadOnlyList<BarItem> _statusBars = Array.Empty<BarItem>();
    private int _pending, _scanned;
    public string PendingText => ScanLoaded ? _pending.ToString("N0", Vi) : "…";
    public string PendingDetail => ScanLoaded ? $"trong {_scanned:N0} máy đã quét" : "đang đếm…";
    public bool HasPending => PendingBars.Count > 0;

    public void SetScan(IEnumerable<string> pendingSources, int onSystem, int incomplete, int notOnSystem)
    {
        var bySource = pendingSources.GroupBy(s => s).OrderByDescending(g => g.Count()).Select(g => (g.Key, g.Count())).ToList();
        _pending = bySource.Sum(s => s.Item2);
        _scanned = onSystem + incomplete + notOnSystem;
        PendingBars = Bars(bySource, n => $"{n} máy chờ duyệt");
        // one share of the scanned machines each, so the three bars read as parts of a whole
        var total = Math.Max(1, _scanned);
        StatusBars = new[] { ("Có trên hệ thống", onSystem), ("Chưa đầy đủ thông tin", incomplete), ("Chưa có trong hệ thống", notOnSystem) }
            .Select(s => new BarItem(s.Item1, s.Item2, (double)s.Item2 / total, $"{s.Item1}: {s.Item2:N0} máy ({100.0 * s.Item2 / total:0}%)")).ToList();
        OnPropertyChanged(nameof(HasPending));
        ScanLoaded = true;
    }

    // ---- where each block leads ----
    public IRelayCommand OpenMachinesCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenApprovalCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenRepairCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenInstallCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenAdminCommand { get; init; } = new RelayCommand(() => { });
}
