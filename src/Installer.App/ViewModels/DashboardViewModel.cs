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

/// <summary>One week of the repair book: machines received and returned, both on the scale of the busiest week.</summary>
public sealed record WeekPair(string Label, int Received, int Done, double ReceivedRatio, double DoneRatio)
{
    public string Tip => $"Tuần từ {Label}: nhận {Received}, trả {Done} máy";
    public GridLength ReceivedFill => new(Math.Max(ReceivedRatio, 0.0001), GridUnitType.Star);
    public GridLength ReceivedRest => new(Math.Max(1 - ReceivedRatio, 0.0001), GridUnitType.Star);
    public GridLength DoneFill => new(Math.Max(DoneRatio, 0.0001), GridUnitType.Star);
    public GridLength DoneRest => new(Math.Max(1 - DoneRatio, 0.0001), GridUnitType.Star);
}

/// <summary>One state of the scanned machines: its share of the ring (null when 0) and its legend line.</summary>
public sealed record DonutSlice(string Label, int Value, string Percent, System.Windows.Media.Geometry? Arc)
{
    public string Tip => $"{Label}: {Value:N0} máy ({Percent})";
}

/// <summary>A repair still open, longest first.</summary>
public sealed record LongRepair(int Stt, string Host, string Unit, string Reason, string DaysText, bool Over);

/// <summary>"Tổng quan" (admins only): the whole vault at a glance — machines per unit, repairs per week, what waits for approval.
/// Everything here is cheap to read; the scanned-machine figures arrive later from the background count of the scan book.</summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    public const int MaxBars = 8, WeekCount = 8, LongestShown = 4;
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
        var weeks = Enumerable.Range(0, WeekCount).Select(i => monday.AddDays(-7 * (WeekCount - 1 - i))).ToList();
        static bool In(DateTime? d, DateTime week) => d is { } x && x.Date >= week && x.Date < week.AddDays(7);
        var counts = weeks.Select(w => (Week: w, Received: repairs.Count(r => In(r.Received, w)), Done: repairs.Count(r => In(r.Returned, w)))).ToList();
        var top = Math.Max(1, counts.Max(c => Math.Max(c.Received, c.Done)));
        Weeks = counts.Select(c => new WeekPair(c.Week.ToString("dd/MM", Vi), c.Received, c.Done, (double)c.Received / top, (double)c.Done / top)).ToList();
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
    public IReadOnlyList<WeekPair> Weeks { get; }
    public IReadOnlyList<LongRepair> LongRepairs { get; }
    public bool HasLongRepairs => LongRepairs.Count > 0;
    public int PackageCount { get; }
    public string PackageDetail { get; }

    // ---- filled once the scan book has been counted in the background ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PendingText), nameof(PendingDetail))] private bool _scanLoaded;
    [ObservableProperty] private IReadOnlyList<DonutSlice> _statusSlices = Array.Empty<DonutSlice>();
    [ObservableProperty] private string _pendingLine = "";
    private int _pending, _scanned;
    public string PendingText => ScanLoaded ? _pending.ToString("N0", Vi) : "…";
    public string PendingDetail => ScanLoaded ? $"trong {_scanned:N0} máy đã quét" : "đang đếm…";
    public string ScannedText => _scanned.ToString("N0", Vi);
    public bool HasScans => _scanned > 0;

    public void SetScan(IEnumerable<string> pendingSources, int onSystem, int incomplete, int notOnSystem)
    {
        var bySource = pendingSources.GroupBy(s => s).OrderByDescending(g => g.Count()).Select(g => (g.Key, g.Count())).ToList();
        _pending = bySource.Sum(s => s.Item2);
        _scanned = onSystem + incomplete + notOnSystem;
        PendingLine = _pending == 0 ? "Không có máy chờ duyệt" : "Chờ duyệt: " + string.Join(" · ", bySource.Select(s => $"{s.Key} {s.Item2}"));
        var states = new[] { ("Có trên hệ thống", onSystem), ("Chưa đầy đủ thông tin", incomplete), ("Chưa có trong hệ thống", notOnSystem) };
        var total = Math.Max(1, _scanned);
        var drawn = states.Count(s => s.Item2 > 0);
        double start = -90;
        StatusSlices = states.Select(s =>
        {
            var sweep = 360.0 * s.Item2 / total;
            var arc = s.Item2 > 0 ? Ring(start, sweep, drawn > 1 ? 2.2 : 0) : null;
            start += sweep;
            return new DonutSlice(s.Item1, s.Item2, $"{100.0 * s.Item2 / total:0}%", arc);
        }).ToList();
        OnPropertyChanged(nameof(ScannedText)); OnPropertyChanged(nameof(HasScans));
        ScanLoaded = true;
    }

    public const double RingCenter = 85, RingRadius = 66;

    /// <summary>One stroke of the ring (drawn 22 px thick) from <paramref name="startDeg"/>, clockwise, with a small gap at each end;
    /// a full turn is two half circles because one arc cannot end where it starts.</summary>
    internal static System.Windows.Media.Geometry Ring(double startDeg, double sweepDeg, double gapDeg)
    {
        var inv = CultureInfo.InvariantCulture;
        string P(double deg) => string.Format(inv, "{0:0.##},{1:0.##}", RingCenter + RingRadius * Math.Cos(deg * Math.PI / 180), RingCenter + RingRadius * Math.Sin(deg * Math.PI / 180));
        var r = RingRadius.ToString(inv);
        var data = sweepDeg >= 359.9
            ? $"M {P(startDeg)} A {r},{r} 0 1 1 {P(startDeg + 180)} A {r},{r} 0 1 1 {P(startDeg + 360)}"
            : $"M {P(startDeg + gapDeg / 2)} A {r},{r} 0 {(sweepDeg - gapDeg > 180 ? 1 : 0)} 1 {P(startDeg + Math.Max(sweepDeg - gapDeg / 2, gapDeg / 2 + 0.5))}";
        var g = System.Windows.Media.Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    // ---- where each block leads ----
    public IRelayCommand OpenMachinesCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenApprovalCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenRepairCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenInstallCommand { get; init; } = new RelayCommand(() => { });
    public IRelayCommand OpenAdminCommand { get; init; } = new RelayCommand(() => { });
}
