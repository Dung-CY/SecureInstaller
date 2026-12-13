using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Platform;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>What the user entered right after login; kept for this session only.</summary>
public sealed record SessionInfo(string Unit, string? PendingComputerName);

/// <summary>After login: the unit (required) and an optional computer rename, before any scan or install.</summary>
public sealed partial class SessionSetupViewModel : ObservableObject
{
    private readonly Action<string> _rename;
    private readonly Action<SessionInfo> _onContinue;

    public SessionSetupViewModel(string currentName, string? pendingName, bool domainJoined, string? lastUnit,
        Action<string> rename, Action<SessionInfo> onContinue, Func<Installer.Core.Platform.BitLockerResult>? disableBitLocker = null,
        Func<Installer.Core.Platform.Ipv6Result>? disableIpv6 = null, IReadOnlyList<string>? units = null, bool isAdmin = false,
        Func<string, IReadOnlyList<SystemMachine>>? nameTakenBy = null, string? lockedUnit = null)
    {
        LockedUnit = string.IsNullOrWhiteSpace(lockedUnit) ? null : lockedUnit;
        _nameTakenBy = nameTakenBy;
        _units = units is { Count: > 0 } ? units : null;
        _isAdmin = isAdmin;
        CurrentName = currentName; PendingName = pendingName; DomainJoined = domainJoined;
        _rename = rename; _onContinue = onContinue;
        _unit = LockedUnit ?? lastUnit ?? "";
        if (disableBitLocker != null) BitLockerNotice = DescribeBitLocker(disableBitLocker());
        if (disableIpv6 != null) Ipv6Notice = DescribeIpv6(disableIpv6());
    }

    /// <summary>Result of the post-login IPv6 turn-off; null when the feature is off.</summary>
    public string? Ipv6Notice { get; }

    internal static string DescribeIpv6(Installer.Core.Platform.Ipv6Result r)
    {
        if (!r.AlreadyDisabled && !r.Disabled) return "IPv6: không tắt được.";
        var box = r.AdaptersUnchecked ? " và đã bỏ tích IPv6 trên card mạng vật lý" : "";
        return r.Disabled
            ? $"IPv6: đã tắt{box} (cần khởi động lại máy để có hiệu lực)."
            : $"IPv6: đã tắt sẵn{box}.";
    }

    /// <summary>Result of the post-login BitLocker turn-off, shown at the bottom; null when the feature is off.</summary>
    public string? BitLockerNotice { get; }

    internal static string DescribeBitLocker(Installer.Core.Platform.BitLockerResult r)
    {
        if (!r.Supported) return "BitLocker: bản Windows này không hỗ trợ quản lý BitLocker.";
        var parts = new List<string>();
        if (r.TurnedOff.Count > 0) parts.Add("đang tắt ổ " + string.Join(", ", r.TurnedOff) + " (đang giải mã)");
        if (r.AlreadyOff.Count > 0) parts.Add("ổ " + string.Join(", ", r.AlreadyOff) + " đã tắt sẵn");
        return "BitLocker: " + (parts.Count > 0 ? string.Join("; ", parts) + "." : "không có ổ nào bật BitLocker.");
    }

    /// <summary>A guest's first run on a machine: a way to the sign-in box from here (null = signed in already).</summary>
    public Action? SignIn { get; init; }
    public bool CanSignIn => SignIn != null;
    [RelayCommand] private void OpenSignIn() => SignIn?.Invoke();

    public string CurrentName { get; }
    public string? PendingName { get; }
    public bool DomainJoined { get; }
    public bool CanRename => !DomainJoined;
    public string NameHint => $"Ví dụ: PTH-KT-QLVBDH01. Nên dài tối đa {ComputerName.NetBiosLength} ký tự để không bị trùng tên khi chia sẻ qua mạng LAN.";

    /// <summary>A unit account's own unit (server mode): the unit box shows it read-only and Continue uses it.</summary>
    public string? LockedUnit { get; }
    public bool IsUnitLocked => LockedUnit != null;

    private readonly IReadOnlyList<string>? _units;
    private readonly bool _isAdmin;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UnitPreview), nameof(UnitWarning), nameof(UnitSuggestions), nameof(HasSuggestions))]
    private string _unit;

    /// <summary>The name that will be stored: the list's spelling when the unit is in the official list.</summary>
    private string SavedUnit => LockedUnit ?? UnitList.Match(_units, Unit) ?? ComputerName.NormalizeUnit(Unit);

    public string UnitPreview => SavedUnit is not { Length: > 0 } u ? ""
        : "Sẽ lưu là: " + u + (_units != null && UnitList.Match(_units, Unit) != null ? "  ✓ có trong danh sách đơn vị" : "");

    /// <summary>When an official unit list exists and the typed unit is not in it: only an admin may continue.</summary>
    private bool OutsideList => LockedUnit == null && _units != null && SavedUnit.Length > 0 && UnitList.Match(_units, Unit) == null;
    public string? UnitWarning => !OutsideList ? null : _isAdmin
        ? $"⚠ “{SavedUnit}” chưa có trong danh sách đơn vị. Bạn là quản trị nên vẫn tiếp tục được; nên thêm đơn vị này ở Quản trị › Đơn vị."
        : $"⚠ “{SavedUnit}” chưa có trong danh sách đơn vị. Chọn đúng đơn vị trong danh sách — chỉ quản trị mới tiếp tục được với đơn vị ngoài danh sách.";
    public IReadOnlyList<string> UnitSuggestions => UnitWarning == null ? Array.Empty<string>() : UnitList.Suggest(_units, Unit);
    public bool HasSuggestions => UnitSuggestions.Count > 0;

    [RelayCommand] private void PickUnit(string unit) => Unit = unit;

    [ObservableProperty] private bool _wantRename;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NameLengthText), nameof(NameTooLong), nameof(NameClash))] private string _newName = "";
    private readonly Func<string, IReadOnlyList<SystemMachine>>? _nameTakenBy;
    /// <summary>Warning (not a block) when another machine of Dữ liệu tổng already has the new name.</summary>
    public string? NameClash
    {
        get
        {
            var name = ComputerName.Normalize(NewName);
            if (name.Length == 0 || _nameTakenBy is null || string.Equals(name, CurrentName, StringComparison.OrdinalIgnoreCase)) return null;
            IReadOnlyList<SystemMachine> taken;
            try { taken = _nameTakenBy(name); } catch { return null; }
            if (taken.Count == 0) return null;
            var who = string.Join("; ", taken.Take(3).Select(m => string.Join(" · ", new[] { m.Unit, m.Maker }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } d ? d : "chưa có đơn vị"));
            return $"⚠ Tên {name} đã có trong Dữ liệu tổng ({who}{(taken.Count > 3 ? "; …" : "")}).";
        }
    }
    public string NameLengthText => $"{ComputerName.Normalize(NewName).Length}/{ComputerName.NetBiosLength} ký tự";
    public bool NameTooLong => ComputerName.Normalize(NewName).Length > ComputerName.NetBiosLength;

    [ObservableProperty] private string? _error;

    [RelayCommand]
    private void Continue()
    {
        Error = null;
        var unit = SavedUnit;
        if (unit.Length == 0) { Error = "Nhập tên đơn vị"; return; }
        if (OutsideList && !_isAdmin) { Error = $"Đơn vị “{unit}” không có trong danh sách đơn vị. Liên hệ quản trị."; return; }
        string? renamed = PendingName;
        if (WantRename && CanRename)
        {
            var name = ComputerName.Normalize(NewName);
            if (ComputerName.Validate(name) is { } err) { Error = err; return; }
            try { _rename(name); renamed = name; }
            catch (Exception ex) { Error = "Không đổi được tên máy: " + ErrorText.ForUser(ex); return; }
        }
        _onContinue(new SessionInfo(unit, renamed));
    }
}
