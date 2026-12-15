using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Platform;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>"Duyệt máy › Theo đơn vị" (approved mockup 18, 15-12): what the machines reported compared with Dữ liệu tổng,
/// one row per unit; ticking units and pressing one button approves their waiting machines.</summary>
public sealed partial class MachinesViewModel
{
    /// <summary>The page shows one row per unit (true, the default) or the waiting machines one by one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMachineView), nameof(PageMode))] private bool _isUnitView = true;
    public bool IsMachineView => !IsUnitView;
    /// <summary>For the switch: "units" or "machines".</summary>
    public string PageMode => IsUnitView ? "units" : "machines";
    public string ApprovalSubtitle => HasAttendance ? "So máy điểm danh với Dữ liệu tổng, rồi đưa lên theo đơn vị."
        : "So máy đã quét với Dữ liệu tổng, rồi đưa lên theo đơn vị.";
    [RelayCommand] private void ShowUnits() => IsUnitView = true;
    [RelayCommand] private void ShowMachines() => IsUnitView = false;

    public string SeenHeader => HasAttendance ? "Có điểm danh" : "Đã quét";
    public string UnseenHeader => HasAttendance ? "Chưa điểm danh" : "Chưa quét";
    public string UnseenTileText => HasAttendance ? "có trong Dữ liệu tổng, 30 ngày chưa bật" : "có trong Dữ liệu tổng, chưa quét lần nào";
    public string MatchedTileText => HasAttendance ? "điểm danh đúng như Dữ liệu tổng" : "quét đúng như Dữ liệu tổng";

    /// <summary>A machine of Dữ liệu tổng reported: switched on in the last 30 days (server) or scanned once (folder).</summary>
    private Func<string?, bool> _seen = _ => false;

    private List<UnitSummaryRow> _unitRows = new();
    public List<UnitSummaryRow> VisibleUnits { get; private set; } = new();
    [ObservableProperty] private string _unitSearch = "";
    [ObservableProperty] private bool _onlyUnitsToApprove;
    partial void OnUnitSearchChanged(string value) => FilterUnits();
    partial void OnOnlyUnitsToApproveChanged(bool value) => FilterUnits();

    public string MatchedText => IsLoaded ? _unitRows.Sum(u => Math.Max(0, u.Seen - u.Changed)).ToString("N0", Vi) : "—";
    public string NewText => IsLoaded ? _unitRows.Sum(u => u.New).ToString("N0", Vi) : "—";
    public string ChangedText => IsLoaded ? _unitRows.Sum(u => u.Changed).ToString("N0", Vi) : "—";
    public string UnseenText => IsLoaded ? _unitRows.Sum(u => u.Unseen).ToString("N0", Vi) : "—";
    public bool NoUnitsShown => IsLoaded && VisibleUnits.Count == 0;
    public string UnitCountText => IsLoaded ? $"Đang thấy {VisibleUnits.Count:N0} / {_unitRows.Count:N0} dòng" : "";

    /// <summary>The unit a waiting row goes to: the list's spelling, else the app's.</summary>
    private string UnitKey(string? unit) => UnitList.Match(AllUnits, unit) ?? ComputerName.NormalizeUnit(unit);

    private void BuildUnits()
    {
        var old = _unitRows.Where(u => u.IsChecked).Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new Dictionary<string, UnitSummaryRow>(StringComparer.OrdinalIgnoreCase);
        UnitSummaryRow Row(string? unit)
        {
            var key = UnitKey(unit);
            if (!rows.TryGetValue(key, out var r))
                rows[key] = r = new UnitSummaryRow(this, key.Length == 0 ? MasterDataViewModel.NoUnitText : key, key.Length == 0,
                    key.Length > 0 && (AllUnits.Count == 0 || UnitList.Match(AllUnits, key) != null));
            return r;
        }
        foreach (var m in _master)
        {
            var r = Row(m.Unit);
            r.Master++;
            if (_seen(m.Ids)) r.Seen++;
        }
        foreach (var p in PendingImport)
        {
            var r = Row(p.Unit);
            if (p.IsChange) r.Changed++; else r.New++;
        }
        // units without a unit first, then by name
        _unitRows = rows.Values.OrderBy(r => r.Blank ? 0 : 1).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var r in _unitRows) r.IsChecked = old.Contains(r.Name) && r.CanTick;
        OnPropertyChanged(nameof(MatchedText)); OnPropertyChanged(nameof(NewText)); OnPropertyChanged(nameof(ChangedText)); OnPropertyChanged(nameof(UnseenText));
        FilterUnits();
    }

    private void FilterUnits()
    {
        var q = UnitSearch.Trim();
        VisibleUnits = _unitRows.Where(r => (!OnlyUnitsToApprove || r.New + r.Changed > 0) && (q.Length == 0 || Has(r.Name, q))).ToList();
        var n = 0; foreach (var r in VisibleUnits) r.Stt = ++n;
        OnPropertyChanged(nameof(VisibleUnits)); OnPropertyChanged(nameof(UnitCountText)); OnPropertyChanged(nameof(NoUnitsShown));
        UnitTicked();
    }

    private bool _bulkUnits;
    /// <summary>Header box: ticks or clears every shown unit that has machines to approve (null = some ticked).</summary>
    public bool? AllUnitsChecked
    {
        get => VisibleUnits.Where(r => r.CanTick).ToList() is var t && (t.Count == 0 || t.All(r => !r.IsChecked)) ? false : t.All(r => r.IsChecked) ? true : null;
        set { _bulkUnits = true; foreach (var r in VisibleUnits.Where(r => r.CanTick)) r.IsChecked = value == true; _bulkUnits = false; UnitTicked(); }
    }

    internal void UnitTicked()
    {
        if (_bulkUnits) return;
        OnPropertyChanged(nameof(AllUnitsChecked)); OnPropertyChanged(nameof(ApproveUnitsLabel));
        ApproveUnitsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The waiting machines of the ticked units that can go in (their unit is in the list).</summary>
    private List<PendingMachineRow> UnitPicks()
    {
        var units = VisibleUnits.Where(r => r.IsChecked).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return units.Count == 0 ? new() : PendingImport.Where(p => p.IsOk && units.Contains(UnitKey(p.Unit))).ToList();
    }

    public string ApproveUnitsLabel => VisibleUnits.Count(r => r.IsChecked) is var u and > 0
        ? $"Đưa {UnitPicks().Count:N0} máy của {u} đơn vị lên Dữ liệu tổng" : "Tích đơn vị cần đưa lên Dữ liệu tổng";

    private bool CanApproveUnits() => IsAdmin && !IsBusy && MasterError is null && UnitPicks().Count > 0;

    [RelayCommand(CanExecute = nameof(CanApproveUnits))]
    private Task ApproveUnits() => ApproveRows(UnitPicks());

    /// <summary>"Xem máy ›" / "Đặt đơn vị…": the machines of that unit, one by one.</summary>
    [RelayCommand]
    private void ShowUnit(UnitSummaryRow? row)
    {
        if (row is null) return;
        (PendingSearch, PendingSourceFilter, PendingStateFilter) = ("", PendingSources[0], PendingStates[0]);
        PendingUnitFilter = row.Name;
        IsUnitView = false;
    }

    [RelayCommand]
    private void ExportUnits()
    {
        if (_pickSaveAs("doi-chieu-theo-don-vi.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Đơn vị", "Trong Dữ liệu tổng", SeenHeader, UnseenHeader, "Máy mới", "Khác thông tin" },
                VisibleUnits.Select(r => new string?[] { r.Stt.ToString(), r.Name, r.Master.ToString(), r.Seen.ToString(), r.Unseen.ToString(), r.New.ToString(), r.Changed.ToString() }));
            Status = $"Đã xuất {VisibleUnits.Count} đơn vị";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    private bool CanSetUnit() => IsAdmin && !IsBusy && Ticked.Count > 0;

    /// <summary>"Đặt đơn vị cho máy đã tích…": one unit for every ticked waiting machine; written when they are approved.</summary>
    [RelayCommand(CanExecute = nameof(CanSetUnit))]
    private void SetUnit()
    {
        var ticked = Ticked;
        var dlg = new SetUnitViewModel(AllUnits, ticked.Count);
        if (!_showDialog(dlg) || dlg.Result is not { } unit) return;
        foreach (var r in ticked) r.Unit = unit;
        Status = $"Đã đặt đơn vị {unit} cho {ticked.Count} máy — bấm Đưa lên Dữ liệu tổng để lưu";
        RebuildPendingUnits();
    }
}

/// <summary>One unit of "Theo đơn vị".</summary>
public sealed partial class UnitSummaryRow : ObservableObject, ITickRow
{
    private readonly MachinesViewModel _owner;
    public UnitSummaryRow(MachinesViewModel owner, string name, bool blank, bool listed) { _owner = owner; Name = name; Blank = blank; Listed = listed; }
    public string Name { get; }
    /// <summary>The machines without a unit: they need one before anything else.</summary>
    public bool Blank { get; }
    /// <summary>The unit is in the official list (always true when there is no list).</summary>
    public bool Listed { get; }
    public int Master { get; set; }
    public int Seen { get; set; }
    public int Unseen => Master - Seen;
    public int New { get; set; }
    public int Changed { get; set; }
    public bool CanTick => Listed && New + Changed > 0;
    public string LinkText => Blank ? "Đặt đơn vị…" : !Listed ? "Chưa có trong danh sách ›" : "Xem máy ›";
    static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    public string MasterText => Master.ToString("N0", Vi);
    public string SeenText => Seen.ToString("N0", Vi);
    public string UnseenText => Unseen.ToString("N0", Vi);
    public string NewText => New.ToString("N0", Vi);
    public string ChangedText => Changed.ToString("N0", Vi);
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _owner.UnitTicked();
}

/// <summary>"Đặt đơn vị cho máy đã tích…": picks one unit, preferably from the list.</summary>
public sealed partial class SetUnitViewModel : DialogViewModel
{
    private readonly IReadOnlyList<string> _units;
    public SetUnitViewModel(IReadOnlyList<string> units, int count) { _units = units; Units = units; Title = $"Đặt đơn vị cho {count} máy đã tích"; }
    public string Title { get; }
    public IReadOnlyList<string> Units { get; }
    public bool HasUnitList => Units.Count > 0;
    [ObservableProperty] private string _unit = "";
    public string? Result { get; private set; }
    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [RelayCommand]
    private void Save()
    {
        var unit = UnitList.Match(_units, Unit) ?? ComputerName.NormalizeUnit(Unit);
        if (unit.Length == 0) { Error = "Chọn đơn vị"; return; }

        Result = unit;
        Close?.Invoke(true);
    }
}
