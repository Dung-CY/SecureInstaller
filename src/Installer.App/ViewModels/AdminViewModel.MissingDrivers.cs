using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Drivers;
using Installer.Core.Errors;

namespace Installer.App.ViewModels;

/// <summary>One device of "Thiết bị chưa có driver".</summary>
public sealed partial class MissingDriverRow(DriverWantRow row) : ObservableObject, ITickRow
{
    public DriverWantRow Row => row;
    public string Name => row.Name;
    public string KindText => row.Kind == DeviceKind.Scanner ? "Máy scan" : "Máy in";
    public bool Missing => row.Missing;
    public string StateText => row.Missing ? "Chưa có driver" : "Kho chưa có driver";
    /// <summary>"bản x" beside "Kho chưa có driver": the driver the device runs on now.</summary>
    public string? VersionHint => row.Missing || row.RunningVersion is null ? null
        : $"bản {InfFile.SplitDriverVer(row.RunningVersion).Version?.ToString() ?? row.RunningVersion}";
    public string FirstId => row.HardwareIds.FirstOrDefault() ?? row.Key;
    public string IdsTooltip => string.Join(Environment.NewLine, row.HardwareIds.Count > 0 ? row.HardwareIds : new() { row.Key });
    public int Machines => row.Machines;
    public string UnitsText => row.Units.Count == 0 ? "—" : string.Join(", ", row.Units);
    public string LastSeenText => row.LastSeen.ToLocalTime().ToString("dd/MM/yyyy");
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Quản trị › "Thiết bị chưa có driver": devices reported in the last 90 days that the vault has no driver for,
/// exported (ticked rows) for the Cập nhật app.</summary>
public partial class AdminViewModel
{
    public const int MissingDriversTabIndex = 9;

    /// <summary>Folder picker for the exported list; the app sets it (falls back to the package folder picker).</summary>
    public Func<string?>? PickDriverListFolder { get; set; }

    private TickSet<MissingDriverRow>? _missingTicks;
    public TickSet<MissingDriverRow> MissingDriverTicks => _missingTicks ??= new(() => ExportMissingDriversCommand.NotifyCanExecuteChanged());
    public List<MissingDriverRow> MissingDrivers => MissingDriverTicks.Rows;
    private List<MissingDriverRow> _allMissing = new();
    public List<UnitCount> MissingDriverUnits { get; private set; } = new();
    [ObservableProperty] private string _missingDriverUnitFilter = "";
    [ObservableProperty] private bool _isLoadingMissingDrivers;
    partial void OnMissingDriverUnitFilterChanged(string value) => FilterMissingDrivers();

    /// <summary>The last load started by opening the tab (tests await it).</summary>
    internal Task MissingDriversLoad { get; private set; } = Task.CompletedTask;

    private int _missingSeq;

    private async Task LoadMissingDriversAsync()
    {
        var seq = ++_missingSeq;
        IsLoadingMissingDrivers = true;
        try
        {
            var now = DateTimeOffset.Now;
            var rows = await Task.Run(() => DriverReports.Aggregate(DriverReports.ReadAll(_backend, now), _backend.Catalog, now));
            if (seq != _missingSeq) return;   // a newer load superseded this one
            _allMissing = rows.Select(r => new MissingDriverRow(r)).ToList();
            MissingDriverUnits = UnitPick.Count(rows.SelectMany(r => r.Units));
            OnPropertyChanged(nameof(MissingDriverUnits));
            FilterMissingDrivers();
        }
        catch (Exception ex) { if (seq == _missingSeq) Error = ErrorText.ForUser(ex); }
        finally { if (seq == _missingSeq) IsLoadingMissingDrivers = false; }
    }

    private void FilterMissingDrivers()
    {
        var f = MissingDriverUnitFilter;
        MissingDriverTicks.Show(_allMissing.Where(r => r.Row.Units.Count == 0
            ? UnitPick.Shown(f, null, MissingDriverUnits) : r.Row.Units.Any(u => UnitPick.Shown(f, u, MissingDriverUnits))));
        OnPropertyChanged(nameof(MissingDrivers));
    }

    private bool CanExportMissingDrivers() => !IsBusy && MissingDriverTicks.TickedCount > 0;

    /// <summary>"Xuất danh sách cho máy Cập nhật…": the ticked rows the unit filter shows, to thieu-driver-yyyyMMdd-HHmm.json.</summary>
    [RelayCommand(CanExecute = nameof(CanExportMissingDrivers))]
    private async Task ExportMissingDrivers()
    {
        if ((PickDriverListFolder ?? _pickFolder)() is not { Length: > 0 } folder) return;
        var rows = MissingDriverTicks.Ticked.Select(r => r.Row).ToList();
        string? path = null;
        if (await Run(() => path = DriverReports.Export(rows, folder, DateTimeOffset.Now)))
            Status = $"Đã xuất {rows.Count} thiết bị vào {Path.GetFileName(path)}";
    }
}
