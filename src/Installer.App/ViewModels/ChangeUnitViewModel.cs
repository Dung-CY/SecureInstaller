using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Platform;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>"Đổi đơn vị…" beside "Quét lại" (approved mockup 22, 15-12): the machine takes the new unit at once,
/// Dữ liệu tổng only when an admin approves the move; the computer can be renamed in the same step.</summary>
public sealed partial class ChangeUnitViewModel : DialogViewModel
{
    private readonly IReadOnlyList<string>? _units;
    private readonly bool _isAdmin;
    private readonly Action<string> _rename;
    private readonly Func<string, IReadOnlyList<SystemMachine>>? _nameTakenBy;

    /// <param name="lockedUnit">A unit account: the machine can only move to this unit.</param>
    public ChangeUnitViewModel(string currentUnit, string hostname, string? maker, IReadOnlyList<string>? units, bool isAdmin,
        string? lockedUnit, bool domainJoined, Action<string> rename, Func<string, IReadOnlyList<SystemMachine>>? nameTakenBy = null)
    {
        CurrentUnit = currentUnit; _units = units is { Count: > 0 } ? units : null; _isAdmin = isAdmin; _rename = rename; _nameTakenBy = nameTakenBy;
        MachineText = "Máy " + hostname + (string.IsNullOrWhiteSpace(maker) ? "" : " · " + maker);
        LockedUnit = string.IsNullOrWhiteSpace(lockedUnit) ? null : lockedUnit;
        CanRename = !domainJoined;
        _unit = LockedUnit ?? "";
        Units = units ?? Array.Empty<string>();
    }

    public string CurrentUnit { get; }
    public string MachineText { get; }
    public string? LockedUnit { get; }
    public bool IsUnitLocked => LockedUnit != null;
    public bool CanRename { get; }
    public IReadOnlyList<string> Units { get; }
    public bool HasUnitList => Units.Count > 0;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UnitCheck), nameof(UnitOk), nameof(Note))] private string _unit;
    [ObservableProperty] private bool _wantRename;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NameLengthText), nameof(NameClash))] private string _newName = "";

    private string SavedUnit => LockedUnit ?? UnitList.Match(_units, Unit) ?? ComputerName.NormalizeUnit(Unit);
    private bool OutsideList => LockedUnit == null && _units != null && SavedUnit.Length > 0 && UnitList.Match(_units, Unit) == null;

    /// <summary>Beside the box: in the list or not.</summary>
    public string? UnitCheck => SavedUnit.Length == 0 ? null : OutsideList ? "⚠ chưa có trong danh sách đơn vị" : _units != null ? "✓ có trong danh sách đơn vị" : null;
    public bool UnitOk => !OutsideList;

    public string Note => $"Máy dùng đơn vị mới ngay (cài phần mềm, chép file theo đơn vị). Dữ liệu tổng chỉ đổi khi quản trị duyệt: máy hiện trong Duyệt máy là “Chuyển đơn vị: {CurrentUnit} → {(SavedUnit.Length > 0 ? SavedUnit : "…")}”. Tên máy mới có hiệu lực sau khi khởi động lại.";
    public string NameLengthText => $"{ComputerName.Normalize(NewName).Length}/{ComputerName.NetBiosLength} ký tự";

    /// <summary>A warning, not a block: another machine of Dữ liệu tổng already has this name.</summary>
    public string? NameClash
    {
        get
        {
            var name = ComputerName.Normalize(NewName);
            if (name.Length == 0 || _nameTakenBy is null) return null;
            try { return _nameTakenBy(name).Count > 0 ? $"⚠ Tên {name} đã có trong Dữ liệu tổng." : null; } catch { return null; }
        }
    }

    /// <summary>After "Đổi đơn vị": the unit and the new computer name (null = not renamed).</summary>
    public (string Unit, string? NewName)? Result { get; private set; }

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [RelayCommand]
    private void Save()
    {
        Error = null;
        var unit = SavedUnit;
        var rename = WantRename && CanRename;
        if (unit.Length == 0) { Error = "Nhập đơn vị mới"; return; }
        if (OutsideList && !_isAdmin) { Error = $"Đơn vị “{unit}” không có trong danh sách đơn vị. Liên hệ quản trị."; return; }
        if (string.Equals(unit, CurrentUnit, StringComparison.OrdinalIgnoreCase) && !rename) { Error = $"Máy đang thuộc {CurrentUnit}."; return; }
        string? renamed = null;
        if (rename)
        {
            var name = ComputerName.Normalize(NewName);
            if (ComputerName.Validate(name) is { } err) { Error = err; return; }
            try { _rename(name); renamed = name; }
            catch (Exception ex) { Error = "Không đổi được tên máy: " + ErrorText.ForUser(ex); return; }
        }
        Result = (unit, renamed);
        Close?.Invoke(true);
    }
}
