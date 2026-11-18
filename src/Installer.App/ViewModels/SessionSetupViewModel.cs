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
        Func<Installer.Core.Platform.Ipv6Result>? disableIpv6 = null, IReadOnlyList<string>? units = null)
    {
        _units = units is { Count: > 0 } ? units : null;
        CurrentName = currentName; PendingName = pendingName; DomainJoined = domainJoined;
        _rename = rename; _onContinue = onContinue;
        _unit = lastUnit ?? "";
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

    public string CurrentName { get; }
    public string? PendingName { get; }
    public bool DomainJoined { get; }
    public bool CanRename => !DomainJoined;
    public string NameHint => $"Ví dụ: PTH-KT-QLVBDH01. Nên dài tối đa {ComputerName.NetBiosLength} ký tự để không bị trùng tên khi chia sẻ qua mạng LAN.";

    private readonly IReadOnlyList<string>? _units;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UnitPreview), nameof(UnitWarning), nameof(UnitSuggestions), nameof(HasSuggestions))]
    private string _unit;

    /// <summary>The name that will be stored: the list's spelling when the unit is in the official list.</summary>
    private string SavedUnit => UnitList.Match(_units, Unit) ?? ComputerName.NormalizeUnit(Unit);

    public string UnitPreview => SavedUnit is not { Length: > 0 } u ? ""
        : "Sẽ lưu là: " + u + (_units != null && UnitList.Match(_units, Unit) != null ? "  ✓ có trong danh sách đơn vị" : "");

    /// <summary>Warns (never blocks) when an official unit list exists and the typed unit is not in it.</summary>
    public string? UnitWarning => _units == null || SavedUnit.Length == 0 || UnitList.Match(_units, Unit) != null ? null
        : $"⚠ “{SavedUnit}” chưa có trong danh sách đơn vị. Kiểm tra lại chính tả, hoặc báo quản trị thêm đơn vị mới. Vẫn có thể tiếp tục.";
    public IReadOnlyList<string> UnitSuggestions => UnitWarning == null ? Array.Empty<string>() : UnitList.Suggest(_units, Unit);
    public bool HasSuggestions => UnitSuggestions.Count > 0;

    [RelayCommand] private void PickUnit(string unit) => Unit = unit;

    [ObservableProperty] private bool _wantRename;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NameLengthText), nameof(NameTooLong))] private string _newName = "";
    public string NameLengthText => $"{ComputerName.Normalize(NewName).Length}/{ComputerName.NetBiosLength} ký tự";
    public bool NameTooLong => ComputerName.Normalize(NewName).Length > ComputerName.NetBiosLength;

    [ObservableProperty] private string? _error;

    [RelayCommand]
    private void Continue()
    {
        Error = null;
        var unit = SavedUnit;
        if (unit.Length == 0) { Error = "Nhập tên đơn vị"; return; }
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
