using CommunityToolkit.Mvvm.ComponentModel;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Updates;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

/// <summary>The charts that follow the period switch (30 ngày / 90 ngày / 12 tháng). Every list and column of one period
/// starts on the same day, so their totals agree.</summary>
public sealed partial class DashboardViewModel
{
    public const int BarsShown = 6, MonthsRead = 12;
    readonly DateTime _today;
    readonly IReadOnlyList<RepairRecord> _repairs;
    IReadOnlyList<DateTime> _firstScans = Array.Empty<DateTime>();
    List<LogEntry> _installs = new();
    Catalog? _catalog;

    public IReadOnlyList<string> Periods { get; } = new[] { "30 ngày", "90 ngày", "12 tháng" };
    [ObservableProperty] private int _periodIndex = 1;
    partial void OnPeriodIndexChanged(int value) => BuildPeriod();

    /// <summary>Columns of the period: Monday to Sunday, the first one cut at the period's first day; 12 tháng uses whole months.</summary>
    internal static List<(DateTime Start, DateTime End, string Label)> Buckets(DateTime today, int period)
    {
        var all = new List<(DateTime, DateTime, string)>();
        if (period == 2)
        {
            var month = new DateTime(today.Year, today.Month, 1);
            for (var i = MonthsRead - 1; i >= 0; i--) all.Add((month.AddMonths(-i), month.AddMonths(1 - i), "T" + month.AddMonths(-i).Month));
            return all;
        }
        for (var d = today.Date.AddDays(period == 0 ? -29 : -89); d <= today.Date;)
        {
            var next = d.AddDays(7 - ((int)d.DayOfWeek + 6) % 7);
            all.Add((d, next, d.ToString("dd/MM", Vi)));
            d = next;
        }
        return all;
    }

    bool ByMonth => PeriodIndex == 2;
    string Tip(string label) => ByMonth ? "Tháng " + label[1..] : "Tuần từ " + label;
    string PeriodText => ByMonth ? "12 tháng gần nhất" : Periods[Math.Clamp(PeriodIndex, 0, 1)] + " gần nhất";

    public string InstallTitle => ByMonth ? "Lượt cài phần mềm theo tháng" : "Lượt cài phần mềm theo tuần";
    public string RepairTitle => ByMonth ? "Máy nhận và trả theo tháng" : "Máy nhận và trả theo tuần";
    public string RepairNote => PeriodText + (ByMonth ? "" : ", tính từ thứ Hai");
    public string RepairUnitNote => "Số máy nhận sửa trong " + PeriodText;
    public string TopPackageNote => "Số máy đã cài trong " + PeriodText;
    public IReadOnlyList<PeriodColumn> Repairs { get; private set; } = Array.Empty<PeriodColumn>();
    public IReadOnlyList<BarItem> RepairUnits { get; private set; } = Array.Empty<BarItem>();
    public IReadOnlyList<TrendPoint> Coverage { get; private set; } = Array.Empty<TrendPoint>();
    public IReadOnlyList<PeriodColumn> Installs { get; private set; } = Array.Empty<PeriodColumn>();
    public string InstallNote { get; private set; } = "";
    public IReadOnlyList<BarItem> TopPackages { get; private set; } = Array.Empty<BarItem>();
    /// <summary>Not tied to the period: the state of the machines now.</summary>
    public IReadOnlyList<BarItem> NeedUpdate { get; private set; } = Array.Empty<BarItem>();

    /// <summary>Only an admin may read the log, so the section stays hidden for the other accounts.</summary>
    [ObservableProperty] private bool _showInstalls;
    [ObservableProperty] private bool _installsLoaded;
    [ObservableProperty] private string _installState = "Đang đọc nhật ký…";

    void BuildPeriod()
    {
        var buckets = Buckets(_today, PeriodIndex);
        var from = buckets[0].Start;
        static bool In(DateTime? d, DateTime start, DateTime end) => d is { } x && x >= start && x < end;

        Repairs = Columns(buckets.Select(b => (b.Label, _repairs.Count(r => In(r.Received, b.Start, b.End)), _repairs.Count(r => In(r.Returned, b.Start, b.End)))),
            stacked: false, (l, a, b) => $"{Tip(l)}: nhận {a}, trả {b} máy");
        RepairUnits = Bars(_repairs.Where(r => In(r.Received, from, DateTime.MaxValue))
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Unit) ? "(Chưa có đơn vị)" : r.Unit.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count())), "máy");

        Coverage = buckets.Select(b => (b.Label, N: _firstScans.Count(d => d < b.End)))
            .Select(p => new TrendPoint(p.Label, p.N, string.Format(Vi, "{0}: {1:N0} máy đã quét", ByMonth ? "Đến hết tháng " + p.Label[1..] : "Đến hết tuần từ " + p.Label, p.N))).ToList();

        var runs = _installs.Where(e => e.Action == "install" && e.Ts.LocalDateTime >= from).ToList();
        Installs = Columns(buckets.Select(b =>
        {
            var here = runs.Where(e => In(e.Ts.LocalDateTime, b.Start, b.End)).ToList();
            return (b.Label, here.Count(Ok), here.Count(Bad));
        }), stacked: true, (l, a, b) => string.Format(Vi, "{0}: {1:N0} lượt thành công, {2:N0} lượt lỗi", Tip(l), a, b));
        InstallNote = string.Format(Vi, "{0:N0} lượt lỗi trong {1:N0} lượt", runs.Count(Bad), runs.Count(Ok) + runs.Count(Bad));
        TopPackages = Bars(runs.Where(Ok).GroupBy(e => e.PackageId!).Select(g => (Name(g.Key), g.Select(Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count())), "máy");
        OnPropertyChanged("");
    }

    static bool Ok(LogEntry e) => e.Status is nameof(InstallStatus.Success) or nameof(InstallStatus.RebootRequired);
    static bool Bad(LogEntry e) => e.Status is nameof(InstallStatus.Failed) or nameof(InstallStatus.Timeout) or nameof(InstallStatus.Blocked);
    static string Machine(LogEntry e) => string.IsNullOrWhiteSpace(e.BiosSerial) ? e.Hostname : e.BiosSerial;
    string Name(string id) => _catalog?.Packages.LastOrDefault(p => p.Id == id)?.Name ?? id;

    static List<PeriodColumn> Columns(IEnumerable<(string Label, int A, int B)> counts, bool stacked, Func<string, int, int, string> tip)
    {
        var all = counts.ToList();
        double top = Math.Max(1, all.Max(c => stacked ? c.A + c.B : Math.Max(c.A, c.B)));
        return all.Select(c => new PeriodColumn(c.Label, c.A, c.B, c.A / top, c.B / top, tip(c.Label, c.A, c.B))).ToList();
    }

    static List<BarItem> Bars(IEnumerable<(string Label, int Value)> counts, string noun)
    {
        var all = counts.Where(c => c.Value > 0).OrderByDescending(c => c.Value).ThenBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase).Take(BarsShown).ToList();
        return all.Select((c, i) => new BarItem(i + 1, c.Label, c.Value, (double)c.Value / all[0].Value, "", string.Format(Vi, "{0}: {1:N0} {2}", c.Label, c.Value, noun))).ToList();
    }

    /// <summary>The day each machine was scanned for the first time.</summary>
    public void SetFirstScans(IReadOnlyList<DateTime> days) { _firstScans = days; BuildPeriod(); }

    /// <summary>Reads 12 months of install and uninstall entries off the UI thread. Never throws.</summary>
    public async Task LoadInstallsAsync(IAdminBackend admin)
    {
        ShowInstalls = true;
        var from = Buckets(_today, 2)[0].Start;
        try
        {
            var (log, catalog, need) = await Task.Run(() =>
            {
                List<LogEntry> Read(string action) => admin.ReadLogs(new LogQuery(From: new DateTimeOffset(from), Action: action, Take: int.MaxValue))
                    .Where(e => e.Action == action && e.PackageId != null && e.Ts.LocalDateTime >= from).ToList();
                var all = Read("install").Concat(Read("uninstall")).ToList();
                var c = admin.Catalog;
                return (all, c, Outdated(all, c));
            });
            _installs = log; _catalog = catalog;
            NeedUpdate = Bars(need, "máy");
            InstallsLoaded = true;
            BuildPeriod();
        }
        catch (Exception) { InstallState = "Không đọc được nhật ký."; }
    }

    /// <summary>Per package, the machines whose last successful install (not uninstalled since) is older than the newest version shown to users.</summary>
    internal static List<(string Name, int Machines)> Outdated(IEnumerable<LogEntry> log, Catalog c)
    {
        var newest = c.Packages.Where(p => !p.Hidden).GroupBy(p => p.Id)
            .Select(g => g.Aggregate((x, y) => (VersionComparer.Compare(y.Version, x.Version) ?? 0) > 0 ? y : x))
            .Where(UpdateSources.Updatable).ToDictionary(p => p.Id);
        return log.Where(e => Ok(e) && newest.ContainsKey(e.PackageId!))
            .GroupBy(e => (Id: e.PackageId!, Pc: Machine(e).ToUpperInvariant())).Select(g => g.MaxBy(e => e.Ts)!)
            .Where(e => e.Action == "install" && e.PackageVersion is { } v && VersionComparer.Compare(v, newest[e.PackageId!].Version) < 0)
            .GroupBy(e => e.PackageId!).Select(g => (newest[g.Key].Name, g.Count())).ToList();
    }
}
