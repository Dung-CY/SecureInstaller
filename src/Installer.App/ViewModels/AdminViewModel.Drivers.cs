using Installer.Core.Platform;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;

namespace Installer.App.ViewModels;

/// <summary>One choice of the "Phần mềm scan" combo; Id null = "(không có)".</summary>
public sealed record ScanAppOption(string? Id, string Label);

/// <summary>One driver of the Driver tab. Picking another scan app saves it at once (through the admin screen).</summary>
public sealed partial class AdminDriverRow : ObservableObject, ITickRow
{
    private readonly Action<AdminDriverRow, ScanAppOption> _scanAppPicked;

    public AdminDriverRow(DriverInfo info, int installed, IReadOnlyList<ScanAppOption> scanApps, Action<AdminDriverRow, ScanAppOption> scanAppPicked, bool canEdit = true)
    {
        CanEdit = canEdit; Info = info; Installed = installed; ScanApps = scanApps; _scanAppPicked = scanAppPicked;
        _scanApp = scanApps.FirstOrDefault(a => a.Id is not null && string.Equals(a.Id, info.ScanAppId, StringComparison.OrdinalIgnoreCase)) ?? scanApps[0];
    }

    /// <summary>False in a read-only vault: the scan-app combo is disabled.</summary>
    public bool CanEdit { get; }
    public DriverInfo Info { get; }
    public string Name => Info.Name;
    public string KindText => Info.Multi ? "Đa năng" : Info.Class == "Image" ? "Máy scan" : "Máy in";
    public string Provider => Info.Provider ?? "—";
    public string Version => InfFile.SplitDriverVer(Info.DriverVer).Version?.ToString() ?? "—";
    public int IdCount => Info.HardwareIds.Count;
    /// <summary>Machines with a successful driver-install of this driver (one per machine).</summary>
    public int Installed { get; }
    public IReadOnlyList<ScanAppOption> ScanApps { get; }
    [ObservableProperty] private ScanAppOption _scanApp;
    partial void OnScanAppChanged(ScanAppOption value) { if (value is not null) _scanAppPicked(this, value); }   // null: the combo lost its items
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Quản trị › "Driver": the vault's USB printer/scanner drivers, added from a folder / .inf / .zip / .cab, removed when ticked.</summary>
public partial class AdminViewModel
{
    public const string NoScanApp = "(không có)";

    /// <summary>Picker for a driver (.inf / .zip / .cab; an .inf stands for its folder); the app sets it.</summary>
    public Func<string?>? PickDriverSource { get; set; }

    private TickSet<AdminDriverRow>? _driverTicks;
    public TickSet<AdminDriverRow> DriverTicks => _driverTicks ??= new(() => RemoveDriversCommand.NotifyCanExecuteChanged());
    public List<AdminDriverRow> Drivers => DriverTicks.Rows;

    /// <summary>Printers and scanners are two lists: "printer" | "scanner". A multifunction driver is in both.</summary>
    [ObservableProperty] private string _driverFilter = "printer";
    partial void OnDriverFilterChanged(string value) { RefreshDrivers(); OnPropertyChanged(nameof(ShowsScanners)); }
    [RelayCommand] private void SetDriverFilter(string filter) => DriverFilter = filter;
    public bool ShowsScanners => DriverFilter == "scanner";
    private List<DriverInfo> _allDrivers = new();
    private static bool InList(DriverInfo d, string filter) => filter == "scanner" ? DriverIds.Scans(d) : d.Class != "Image";
    public string PrinterDriversLabel => $"Máy in ({_allDrivers.Count(d => InList(d, "printer"))})";
    public string ScannerDriversLabel => $"Máy scan ({_allDrivers.Count(d => InList(d, "scanner"))})";
    public string DriversEmptyText => ShowsScanners ? "Kho chưa có driver máy scan nào." : "Kho chưa có driver máy in nào.";
    private Dictionary<string, List<(string Host, string? Unit)>> _driverMachines = new();

    /// <summary>Rebuilt from the catalog with the packages, and again once the logs (install counts) have loaded.</summary>
    private void RefreshDrivers()
    {
        if (!_ready) return;   // a server catalog is never read on the UI thread before the deferred load
        var c = _backend.Catalog;
        var stats = DriverReports.Installs(_allLogs, c);
        _driverMachines = stats.ByDriver;
        var apps = new[] { new ScanAppOption(null, NoScanApp) }.Concat(c.Packages.Where(p => !DriverIds.IsDriver(c, p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => new ScanAppOption(g.Key, g.First().Name))
            .OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase)).ToList();
        _allDrivers = c.Drivers ?? new();
        DriverTicks.Show(_allDrivers.Where(d => InList(d, DriverFilter)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => new AdminDriverRow(d, _driverMachines.GetValueOrDefault(d.PackageId)?.Count ?? 0, apps, ScanAppPicked, !IsReadOnly)));
        foreach (var n in new[] { nameof(Drivers), nameof(PrinterDriversLabel), nameof(ScannerDriversLabel), nameof(DriversEmptyText) }) OnPropertyChanged(n);
        ExportVaultDriversCommand.NotifyCanExecuteChanged();
    }

    private PackageEntry? DriverEntry(string packageId) => _backend.Catalog.Packages.FirstOrDefault(p => p.Id == packageId);

    private void LogDriverAdd(DriverInfo d)
    {
        if (DriverEntry(d.PackageId) is { } e) Log?.Invoke("driver-add", e, $"Thêm driver {d.Name}");
    }

    private async void ScanAppPicked(AdminDriverRow row, ScanAppOption app)
    {
        if (IsBusy) { RefreshDrivers(); return; }   // the combo is disabled then; a pick that slips through goes back
        var c = _backend.Catalog;
        if (string.Equals(c.Drivers?.FirstOrDefault(d => d.PackageId == row.Info.PackageId)?.ScanAppId, app.Id, StringComparison.OrdinalIgnoreCase)) return;
        var ok = $"Đã đặt phần mềm scan cho {row.Name}: {app.Label}";
        if (!await Run(() => Admin.SetScanApp(row.Info.PackageId, app.Id), ok)) RefreshDrivers();   // refused: the combo goes back to what the vault holds
        else if (DriverEntry(row.Info.PackageId) is { } e) Log?.Invoke("driver-scan-app", e, $"Phần mềm scan cho driver {row.Name}: {app.Label}");
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task AddDriver()
    {
        if (PickDriverSource?.Invoke() is not { Length: > 0 } picked) return;
        DriverInfo? added = null;
        // a .zip / .cab is unpacked into the ACL-protected workspace, deleted once the vault has its copy
        if (await Run(() => { using var ws = _workspaceFactory(); added = Admin.AddDriver(DriverSource.Prepare(picked, Path.Combine(ws.Path, "driver"))); }))
        {
            Status = $"Đã thêm driver {added!.Name}.";
            if (!InList(added, DriverFilter)) DriverFilter = ShowsScanners ? "printer" : "scanner";   // show the list it went to
            LogDriverAdd(added);
        }
        RefreshPackages();
    }

    private bool CanExportVaultDrivers() => !IsBusy && _allDrivers.Count > 0;

    /// <summary>"Kiểm tra bản mới…": the vault's drivers and their versions to kiem-tra-driver-yyyyMMdd-HHmm.json, for the Cập nhật app.</summary>
    [RelayCommand(CanExecute = nameof(CanExportVaultDrivers))]
    private async Task ExportVaultDrivers()
    {
        if ((PickDriverListFolder ?? _pickFolder)() is not { Length: > 0 } folder) return;
        var now = Clock.Now;
        var rows = DriverReports.VaultRows(_backend.Catalog, now);
        string? path = null;
        if (await Run(() => path = DriverReports.Export(rows, folder, now, DriverReports.VaultList)))
            Status = $"Đã xuất {rows.Count} driver vào {System.IO.Path.GetFileName(path)}. Mở tệp này trên máy Cập nhật.";
    }

    private bool CanRemoveDrivers() => CanMutate() && DriverTicks.TickedCount > 0;

    [RelayCommand(CanExecute = nameof(CanRemoveDrivers))]
    private async Task RemoveDrivers()
    {
        var picked = DriverTicks.Ticked.Select(r => r.Info).ToList();
        if (!_confirm(picked.Count == 1 ? $"Xóa driver {picked[0].Name} khỏi kho?" : $"Xóa {picked.Count} driver đã tích khỏi kho?")) return;
        var entries = picked.ToDictionary(d => d.PackageId, d => DriverEntry(d.PackageId));   // read before they leave the catalog
        var removed = new List<DriverInfo>();
        await Run(() => { foreach (var d in picked) { Admin.RemoveDriver(d.PackageId); removed.Add(d); } }, $"Đã xóa {picked.Count} driver");
        foreach (var d in removed)
            if (entries[d.PackageId] is { } e) Log?.Invoke("driver-remove", e, $"Xóa driver {d.Name}");
        RefreshPackages();
    }

    /// <summary>The number in "Số máy đã cài": the machines (host + unit) that installed this driver.</summary>
    [RelayCommand]
    private void OpenDriverMachines(AdminDriverRow? row)
    {
        if (row is null || ShowDialog is null) return;
        ShowDialog(new DriverMachinesViewModel(row.Name, _driverMachines.GetValueOrDefault(row.Info.PackageId) ?? new(), _pickSaveAs));
    }
}

public sealed partial class DriverMachineRow(string host, string? unit) : ObservableObject, ITickRow
{
    public string Host => host;
    public string Unit => string.IsNullOrWhiteSpace(unit) ? "—" : unit;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
    internal Action? Changed { get; set; }
}

/// <summary>"{driver} · {n} máy đã cài": the machines that installed one driver; view and export only.</summary>
public sealed partial class DriverMachinesViewModel : DialogViewModel
{
    private readonly Func<string, string?> _pickSaveAs;

    public DriverMachinesViewModel(string driver, IEnumerable<(string Host, string? Unit)> machines, Func<string, string?> pickSaveAs)
    {
        _pickSaveAs = pickSaveAs;
        Rows = machines.Select(m => new DriverMachineRow(m.Host, m.Unit)).ToList();
        foreach (var r in Rows) r.Changed = Ticked;
        Number(Rows);
        Title = $"{driver} · {Rows.Count} máy đã cài";
    }

    public string Title { get; }
    public List<DriverMachineRow> Rows { get; }
    protected override IEnumerable<ITickRow> Shown => Rows;

    /// <summary>"Xuất CSV…": the ticked machines, else all.</summary>
    [RelayCommand]
    private void Export()
    {
        if (_pickSaveAs("may-da-cai-driver.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        var rows = Rows.Any(r => r.IsChecked) ? Rows.Where(r => r.IsChecked).ToList() : Rows;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Tên máy", "Đơn vị" },
                rows.Select((r, i) => new string?[] { (i + 1).ToString(CultureInfo.InvariantCulture), r.Host, r.Unit }));
            Status = $"Đã xuất {rows.Count} máy";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }
}
