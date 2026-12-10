using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>One unit of the chart: its bar is <see cref="Ratio"/> of the longest one, <see cref="Percent"/> its share of every machine.</summary>
public sealed record BarItem(int Stt, string Label, int Value, double Ratio, string Percent, string Tip)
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
    public const int WeekCount = 8, LongestShown = 4;
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public DashboardViewModel(IReadOnlyList<SystemMachine> master, IReadOnlyList<RepairRecord> repairs, DateTime today,
        int packageCount, int missingHere, int updatesHere)
    {
        MasterCount = master.Count;
        var units = master.GroupBy(m => string.IsNullOrWhiteSpace(m.Unit) ? null : m.Unit!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Label: g.Key ?? "(Chưa có đơn vị)", Count: g.Count(), Real: g.Key != null))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        UnitCountText = $"{units.Count(u => u.Real)} đơn vị";
        var max = units.Count == 0 ? 1 : units[0].Count;
        UnitBars = units.Select((u, i) =>
        {
            var percent = (100.0 * u.Count / master.Count).ToString("0.#", Vi) + "%";
            return new BarItem(i + 1, u.Label, u.Count, (double)u.Count / max, percent, string.Format(Vi, "{0}: {1:N0} máy ({2})", u.Label, u.Count, percent));
        }).ToList();
        UnitNote = string.Format(Vi, "{0:N0} máy trong Dữ liệu tổng · nhiều nhất xếp trước", master.Count);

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

    public int MasterCount { get; }
    public string UnitCountText { get; }
    /// <summary>Every unit, most machines first; the search box only narrows what is shown.</summary>
    public IReadOnlyList<BarItem> UnitBars { get; }
    public bool HasUnits => UnitBars.Count > 0;
    public string UnitNote { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShownUnitBars), nameof(NoUnitShown))] private string _unitSearch = "";
    public IReadOnlyList<BarItem> ShownUnitBars => UnitSearch.Trim() is { Length: > 0 } q ? UnitBars.Where(b => MachinesViewModel.Has(b.Label, q)).ToList() : UnitBars;
    public bool NoUnitShown => UnitBars.Count > 0 && ShownUnitBars.Count == 0;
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

    // ---- "Driver": counted in the background from the driver-install log entries (admins only) ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DriverCountText), nameof(DriverMachinesText))] private (int Drivers, int Machines)? _driverFigures;
    private bool _driversUnread;
    /// <summary>The figure is shown once its count has started (a login without an admin backend never shows it).</summary>
    [ObservableProperty] private bool _showDrivers;
    public string DriverCountText => DriverFigures is { } f ? f.Drivers.ToString("N0", Vi) : _driversUnread ? "—" : "…";
    public string DriverMachinesText => DriverFigures is { } f ? f.Machines.ToString("N0", Vi) : _driversUnread ? "—" : "…";

    /// <summary>Reads the driver-install entries off the UI thread; an unreadable log shows "—". Never throws.</summary>
    public async Task LoadDriversAsync(Installer.Core.Vault.IAdminBackend admin)
    {
        ShowDrivers = true;
        try
        {
            var s = await Task.Run(() => Installer.Core.Drivers.DriverReports.Installs(Installer.Core.Drivers.DriverReports.ReadInstalls(admin), admin.Catalog));
            DriverFigures = (s.Drivers, s.Machines);
        }
        catch (Exception) { _driversUnread = true; OnPropertyChanged(nameof(DriverCountText)); OnPropertyChanged(nameof(DriverMachinesText)); }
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
    /// <summary>The "Driver" tile: Quản trị on its Driver tab.</summary>
    public IRelayCommand OpenDriversCommand { get; init; } = new RelayCommand(() => { });
}
