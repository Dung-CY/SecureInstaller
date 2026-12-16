using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Model;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

/// <summary>Tab "Gỡ": every program of the PC (HKLM, visible), ticked and removed through the main list's uninstall queue.</summary>
public sealed partial class RemoveTabViewModel : ObservableObject
{
    private readonly Action<IReadOnlyList<RemoveRow>> _start;
    private readonly Func<bool> _locked;
    private bool _bulk;
    private readonly bool _readFailed;

    internal RemoveTabViewModel(IReadOnlyList<InstalledApp> apps, Func<InstalledApp, (PackageEntry? Package, IReadOnlyList<InstalledApp> Matches)> vault,
        Action<IReadOnlyList<RemoveRow>> start, Func<bool> locked, bool readFailed = false)
    {
        _start = start; _locked = locked; _readFailed = readFailed;
        Rows = apps.Select(a => { var (p, m) = vault(a); return new RemoveRow(a, p, m, this); }).ToList();
        ApplyFilter();
    }

    public List<RemoveRow> Rows { get; }
    public ObservableCollection<RemoveRow> VisibleRows { get; } = new();
    public string NameHeader => $"Phần mềm · {Rows.Count} trên máy";
    internal bool IsLocked => _locked();
    /// <summary>Shown when no row is visible: the search text only when a search hid every row.</summary>
    public string EmptyText => Rows.Count > 0 ? "Không có phần mềm nào khớp tìm kiếm."
        : _readFailed ? "Không đọc được danh sách phần mềm trên máy." : "Máy chưa có phần mềm nào để gỡ.";

    /// <summary>Name or publisher; case and Vietnamese marks do not matter.</summary>
    [ObservableProperty] private string _searchText = "";
    partial void OnSearchTextChanged(string value) => ApplyFilter();
    [RelayCommand] private void ClearSearch() => SearchText = "";

    private void ApplyFilter()
    {
        var q = (SearchText ?? "").Trim();
        VisibleRows.Clear();
        var n = 0;
        foreach (var r in Rows.Where(r => q.Length == 0 || MachinesViewModel.Has(r.Name, q) || MachinesViewModel.Has(r.Publisher, q)))
        {
            r.Stt = ++n;
            VisibleRows.Add(r);
        }
        OnPropertyChanged(nameof(AllSelected));
    }

    /// <summary>Header box: ticks every shown row (rows hidden by the search are cleared).</summary>
    public bool AllSelected
    {
        get => VisibleRows.Count > 0 && VisibleRows.All(r => r.IsSelected);
        set
        {
            _bulk = true;
            var shown = VisibleRows.ToHashSet();
            foreach (var r in Rows) r.IsSelected = value && shown.Contains(r);
            _bulk = false;
            OnTicked();
        }
    }

    private List<RemoveRow> Selected => Rows.Where(r => r.IsSelected).ToList();
    public int SelectedCount => Rows.Count(r => r.IsSelected);
    public string BatchLabel => SelectedCount > 0 ? $"Gỡ {SelectedCount} phần mềm đã chọn" : "Gỡ phần mềm đã chọn";
    public string SelectedSummary => SelectedCount == 0 ? "" : "Đã chọn: " + string.Join(", ", Selected.Select(r => r.Name));

    private bool CanRemoveSelected() => SelectedCount > 0 && !IsLocked;
    [RelayCommand(CanExecute = nameof(CanRemoveSelected))]
    private void RemoveSelected() => _start(Selected);

    private bool CanClear() => !IsLocked;
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void ClearSelection() => AllSelected = false;

    internal void Start(RemoveRow row) => _start(new[] { row });

    internal void OnTicked()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(BatchLabel));
        OnPropertyChanged(nameof(SelectedSummary));
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    internal void LockChanged()
    {
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        foreach (var r in Rows) r.RemoveCommand.NotifyCanExecuteChanged();
    }
}

public sealed partial class RemoveRow : ObservableObject
{
    private readonly RemoveTabViewModel _owner;

    internal RemoveRow(InstalledApp app, PackageEntry? package, IReadOnlyList<InstalledApp> matches, RemoveTabViewModel owner)
    {
        App = app; Package = package; Matches = matches; _owner = owner;
    }

    public InstalledApp App { get; }
    /// <summary>The newest vault package that found this exact Uninstall key: removed the package's way.</summary>
    public PackageEntry? Package { get; }
    /// <summary>That package's own matches, handed to the uninstaller.</summary>
    internal IReadOnlyList<InstalledApp> Matches { get; }
    public bool IsInVault => Package != null;
    /// <summary>Removed the package's own way: a marker row, an explicit uninstall spec, an uninstall script or a zip folder; otherwise BCU on this row.</summary>
    internal bool OwnRoute => Package is { } p && (App.IsMarker || !string.IsNullOrWhiteSpace(p.Uninstall?.Type)
        || !string.IsNullOrEmpty(p.UninstallScript) || p.InstallerType == InstallerType.Zip);
    /// <summary>The package route has nothing to run (e.g. a script package without uninstall script, known only by its marker).</summary>
    public bool NoRoute { get; internal set; }
    public string NoRouteText => Installer.Core.Strings.NoUninstall;
    public string Name => App.DisplayName;
    public string Publisher => App.Publisher ?? "";
    /// <summary>Publisher, and for a vault package also what it is for (the version has its own column).</summary>
    public string SubLine => string.Join(" · ", new[] { Publisher, Package?.Description ?? "" }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public string Version => App.DisplayVersion ?? "";
    public string SizeText => App.SizeKb is { } kb ? PackageRowViewModel.Size(kb * 1024) : "";
    public string DateText => App.InstallDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isSelected;
    partial void OnIsSelectedChanged(bool value) => _owner.OnTicked();

    private bool CanRemove() => !_owner.IsLocked && !NoRoute;
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove() => _owner.Start(this);
}
