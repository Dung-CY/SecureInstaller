using Installer.Core.Platform;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Drivers;
using Installer.Core.Errors;

namespace Installer.App.ViewModels;

/// <summary>One row of "Thiết bị cần xử lý": a device without a vault driver, or (Problem) one the self-repair could not fix.</summary>
public sealed partial class MissingDriverRow(DriverWantRow row, DeviceProblemRow? problem = null) : ObservableObject, ITickRow
{
    public DriverWantRow Row => row;
    /// <summary>The same row in two loads of the list.</summary>
    internal (string, DeviceKind, string) Id => (row.Key, row.Kind, StateText);
    public string Name => row.Name;
    public string KindText => row.Kind == DeviceKind.Scanner ? "Máy scan" : "Máy in";
    public DeviceProblemRow? Problem => problem;
    /// <summary>The state filter's choice this row belongs to; it also picks the pill's colour.</summary>
    public string State => problem is not null ? AdminViewModel.ProblemState : row.Missing ? AdminViewModel.MissingState : AdminViewModel.SeenState;
    public string StateText => problem?.State ?? State;
    /// <summary>On "Kho chưa có driver": the driver the device runs on now.</summary>
    public string? VersionHint => problem is not null || row.Missing || row.RunningVersion is null ? null
        : $"Driver đang chạy: bản {InfFile.SplitDriverVer(row.RunningVersion).Version?.ToString() ?? row.RunningVersion}";
    public string StateTip => VersionHint is null ? StateText : $"{StateText}{Environment.NewLine}{VersionHint}";
    public string IdsTooltip => string.Join(Environment.NewLine, (row.HardwareIds.Count > 0 ? row.HardwareIds : new() { row.Key }).Prepend(row.Name));
    public int Machines => row.Machines;
    public string UnitsText => row.Units.Count == 0 ? "—" : string.Join(", ", row.Units);
    public string LastSeenText => row.LastSeen.ToLocalTime().ToString("dd/MM/yyyy");
    public string TriedText => problem?.Tried ?? "—";
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Quản trị › "Thiết bị cần xử lý": devices reported in the last 90 days with an error the self-repair could not fix (an admin marks them
/// done), or that the vault has no driver for (exported for the Cập nhật app).</summary>
public partial class AdminViewModel
{
    public const int MissingDriversTabIndex = 9;

    /// <summary>Folder picker for the exported list; the app sets it (falls back to the package folder picker).</summary>
    public Func<string?>? PickDriverListFolder { get; set; }

    private TickSet<MissingDriverRow>? _missingTicks;
    public TickSet<MissingDriverRow> MissingDriverTicks => _missingTicks ??= new(() =>
    {
        ExportMissingDriversCommand.NotifyCanExecuteChanged(); MarkProblemsDoneCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(MarkDoneTip));
    });
    public List<MissingDriverRow> MissingDrivers => MissingDriverTicks.Rows;
    private List<MissingDriverRow>? _allMissing;
    /// <summary>The tab's header: the count of every row (not of the filters) once they are loaded.</summary>
    public int MissingDriversCount => _allMissing?.Count ?? 0;
    public string MissingDriversTitle => _allMissing is null ? "Thiết bị cần xử lý" : $"Thiết bị cần xử lý ({MissingDriversCount})";
    /// <summary>Shown in place of the rows; null while there are rows or nothing has been loaded yet.</summary>
    public string? MissingDriversEmptyText => _allMissing is null || MissingDrivers.Count > 0 ? null
        : _allMissing.Count == 0 ? "Không có thiết bị nào cần xử lý." : "Không có thiết bị nào khớp bộ lọc.";
    public List<UnitCount> MissingDriverUnits { get; private set; } = new();
    [ObservableProperty] private string _missingDriverUnitFilter = "";
    [ObservableProperty] private bool _isLoadingMissingDrivers;
    partial void OnMissingDriverUnitFilterChanged(string value) => FilterMissingDrivers();

    public const string AllStates = "Tất cả trạng thái", ProblemState = "Có lỗi", MissingState = "Chưa có driver", SeenState = "Kho chưa có driver";
    public string[] MissingDriverStates { get; } = { AllStates, ProblemState, MissingState, SeenState };
    [ObservableProperty] private string _missingDriverStateFilter = AllStates;
    partial void OnMissingDriverStateFilterChanged(string value) => FilterMissingDrivers();

    /// <summary>The last load started by opening the tab (tests await it).</summary>
    internal Task MissingDriversLoad { get; private set; } = Task.CompletedTask;

    private int _missingSeq;

    private async Task LoadMissingDriversAsync()
    {
        var seq = ++_missingSeq;
        IsLoadingMissingDrivers = true;
        try
        {
            var now = Clock.Now;
            var rows = await Task.Run(() =>
            {
                var log = DriverReports.ReadAll(_backend, now);
                return DriverReports.Problems(log, now).Select(p => new MissingDriverRow(p.Device, p))
                    .Concat(DriverReports.Aggregate(log, _backend.Catalog, now).Select(r => new MissingDriverRow(r))).ToList();
            });
            if (seq != _missingSeq) return;   // a newer load superseded this one
            var ticked = (_allMissing ?? new()).Where(r => r.IsChecked).Select(r => r.Id).ToHashSet();
            foreach (var r in rows) r.IsChecked = ticked.Contains(r.Id);
            _allMissing = rows;
            MissingDriverUnits = UnitPick.Count(rows.SelectMany(r => r.Row.Units));
            OnPropertyChanged(nameof(MissingDriverUnits));
            OnPropertyChanged(nameof(MissingDriversTitle)); OnPropertyChanged(nameof(Groups));
            FilterMissingDrivers();
        }
        catch (Exception ex) { if (seq == _missingSeq) Error = ErrorText.ForUser(ex); }
        finally { if (seq == _missingSeq) IsLoadingMissingDrivers = false; }
    }

    private void FilterMissingDrivers()
    {
        var f = MissingDriverUnitFilter;
        MissingDriverTicks.Show((_allMissing ?? new()).Where(r => MissingDriverStateFilter == AllStates || r.State == MissingDriverStateFilter)
            .Where(r => r.Row.Units.Count == 0
                ? UnitPick.Shown(f, null, MissingDriverUnits) : r.Row.Units.Any(u => UnitPick.Shown(f, u, MissingDriverUnits))));
        OnPropertyChanged(nameof(MissingDrivers));
        OnPropertyChanged(nameof(MissingDriversEmptyText));
    }

    private List<DeviceProblemRow> TickedProblems => MissingDriverTicks.Ticked.Select(r => r.Problem).OfType<DeviceProblemRow>().ToList();
    private bool CanMarkProblemsDone() => !IsBusy && TickedProblems.Count > 0;
    public string MarkDoneTip => TickedProblems.Count > 0 ? "Ẩn các dòng lỗi đã tích. Dòng hiện lại khi có máy báo lỗi mới."
        : "Tích ít nhất một dòng có lỗi. Dòng chưa có driver tự ẩn khi kho có driver.";

    /// <summary>"Đánh dấu đã xử lý": one log entry every admin PC reads; the ticked problem rows go once it is stored.</summary>
    [RelayCommand(CanExecute = nameof(CanMarkProblemsDone))]
    private async Task MarkProblemsDone()
    {
        var rows = TickedProblems;
        var marked = MissingDriverTicks.Ticked.Where(r => r.Problem is not null).Select(r => r.Id).ToHashSet();
        if (!await Run(() => _backend.WriteLog(DriverReports.DoneLog(rows, _backend.Username, Environment.MachineName, Clock.Now))))
        {
            Error = $"Chưa đánh dấu được: {Error}";
            return;
        }
        Status = $"Đã đánh dấu xử lý {rows.Count} dòng lỗi";
        foreach (var r in _allMissing!.Where(r => marked.Contains(r.Id))) r.IsChecked = false;   // a row that comes back is a new report
        await (MissingDriversLoad = LoadMissingDriversAsync());
    }

    private bool CanExportMissingDrivers() => !IsBusy && MissingDriverTicks.Ticked.Any(r => r.Problem is null);

    /// <summary>"Xuất danh sách cho máy Cập nhật…": the ticked rows without a vault driver that the filters show, to thieu-driver-yyyyMMdd-HHmm.json.</summary>
    [RelayCommand(CanExecute = nameof(CanExportMissingDrivers))]
    private async Task ExportMissingDrivers()
    {
        if ((PickDriverListFolder ?? _pickFolder)() is not { Length: > 0 } folder) return;
        var rows = DriverReports.OnePerDevice(MissingDriverTicks.Ticked.Where(r => r.Problem is null).Select(r => r.Row));
        string? path = null;
        if (await Run(() => path = DriverReports.Export(rows, folder, Clock.Now)))
            Status = $"Đã xuất {rows.Count} thiết bị vào {Path.GetFileName(path)}";
    }
}
