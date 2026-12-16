using Installer.Core.Platform;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.App.Converters;
using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

/// <summary>Visible: shown on the users' install list (unticking hides it there, it stays in the vault).
/// ForUnit / ForGuest (server only): Cán bộ đơn vị / Khách accounts see it too.</summary>
public sealed partial class AdminPackageRow(string name, string version, string id, string installerType, int docCount, bool visible = true,
    string orderText = "", byte[]? icon = null, bool forUnit = false, bool forGuest = false, bool broken = false) : ObservableObject, ITickRow
{
    public byte[]? Icon => icon;
    /// <summary>The badge: MSI, EXE, ZIP, SCRIPT.</summary>
    public string TypeText => installerType.ToUpperInvariant();
    /// <summary>The id under the name, and whether users see the package.</summary>
    public string Subtitle => broken ? $"{id} · {Installer.Core.Strings.PackageFileBroken}" : visible ? id : $"{id} · đang ẩn khỏi danh sách cài";
    public bool Broken => broken;
    public string Name => name;
    public string Version => version;
    public string Id => id;
    public string InstallerType => installerType;
    public int DocCount => docCount;
    public bool Visible => visible;
    public bool ForUnit => forUnit;
    public bool ForGuest => forGuest;
    public string OrderText => orderText;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>One software item in the bundle picker: ticked rows form the bundle, in the order they appear.</summary>
public sealed partial class BundlePickRow : ObservableObject
{
    public const string Latest = "Bản mới nhất";
    public const string MissingSuffix = " (không còn trong kho)";

    public BundlePickRow(string packageId, string name, IEnumerable<string> versions)
    {
        PackageId = packageId; Name = name;
        Versions = new[] { Latest }.Concat(versions).ToList();
        _selectedVersion = Latest;
    }

    public string PackageId { get; }
    public string Name { get; }
    public List<string> Versions { get; }
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _selectedVersion;
    /// <summary>1-based install position when ticked, else 0.</summary>
    [ObservableProperty] private int _order;
    internal Action<BundlePickRow>? SelectionChanged { get; set; }
    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this);

    internal BundleItem ToItem() => new(PackageId, SelectedVersion == Latest ? null
        : SelectedVersion.EndsWith(MissingSuffix, StringComparison.Ordinal) ? SelectedVersion[..^MissingSuffix.Length] : SelectedVersion);
}

public sealed record RoleOption(UserRole Role, string Label);
/// <summary>A role the server's Người dùng form offers (Cán bộ trung tâm / Cán bộ đơn vị; there is only one admin).</summary>
public sealed record AccountRoleOption(AccountRole Role, string Label);

/// <summary>Machine/Since: the account's live session ("—" when free); CanUnlock: open on another machine, so "Gỡ khóa" applies.</summary>
public sealed partial class AdminUserRow(string username, string roleText, string machine = "—", string since = "—", bool canUnlock = false)
    : ObservableObject, ITickRow
{
    public const string MustChangeText = "Đổi mật khẩu lần đầu";
    public const string UnitMissingText = "⚠ Đơn vị đã bị xóa khỏi danh sách";

    public string Username => username;
    public string RoleText => roleText;
    public string Machine => machine;
    public string Since => since;
    public bool CanUnlock => canUnlock;
    public AccountRole Role { get; init; }
    public string? Unit { get; init; }
    /// <summary>A password the admin set: the account must change it at its next login.</summary>
    public bool MustChange { get; init; }
    /// <summary>A Cán bộ đơn vị whose unit is no longer in Catalog.Units (it still logs in).</summary>
    public bool UnitMissing { get; init; }
    public string UnitText => Unit is { Length: > 0 } u ? u : "—";
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    public string Initial => Username.Length > 0 ? char.ToUpperInvariant(Username[0]).ToString() : "?";
    public bool IsAdmin => RoleText == "Quản trị";
    public bool IsOpen => Machine != "—";
    public string SessionText => IsOpen ? $"{Machine} · từ {Since}" : "Không mở";
}

/// <summary>One line of Nhật ký with its number and tick.</summary>
public sealed partial class LogRow(LogEntry entry) : ObservableObject, ITickRow
{
    public LogEntry Entry => entry;
    public string TimeText => entry.Ts.ToLocalTime().ToString("dd/MM HH:mm");
    public string ActionText => entry.Action switch { "install" => "Cài", "uninstall" => "Gỡ", "scan" => "Quét", "rename" => "Đổi tên máy",
        "driver-add" => "Thêm driver", "driver-remove" => "Xóa driver", "driver-scan-app" => "Đặt phần mềm scan", "driver-install" => "Cài driver", "driver-export" => Core.Strings.DriverExportLabel,
        "driver-missing" => "Thiết bị chưa có driver", "driver-seen" => "Kho chưa có driver",
        "driver-problem" => "Thiết bị có lỗi", "driver-problem-done" => "Đã xử lý thiết bị", "driver-problem-fixed" => "Thiết bị đã hết lỗi",
        "notice-send" => "Gửi thông báo", "notice-revoke" => "Thu hồi thông báo", "key" => "Lấy khóa gói", "app-error" => "Chương trình báo lỗi", "error-fixed" => "Đánh dấu đã sửa lỗi", var a => a };
    public string PackageText => entry.PackageId is { Length: > 0 } id ? $"{id} {entry.PackageVersion}".Trim() : "—";
    /// <summary>The result pill: ok (green), warn (amber), bad (red).</summary>
    public string StatusKind => KindOf(entry.Status);
    public static string KindOf(string? status) => status switch { "ok" or "Success" => "ok", "RebootRequired" or "Blocked" => "warn", _ => "bad" };
    /// <summary>The Nhật ký group of an action: sw, scan, dev, err, other (an action no group knows goes to "Khác").</summary>
    public static string GroupOf(string? action) => action switch
    {
        "install" or "uninstall" or "key" or "signer-change" => "sw",
        "scan" or "rename" => "scan",
        "app-error" or "error-fixed" => "err",
        { } a when a.StartsWith("driver-", StringComparison.Ordinal) => "dev",
        _ => "other",
    };
    public string StatusText => entry.Status switch
    {
        "ok" or "Success" => "✓ Thành công",
        "RebootRequired" => "Cần khởi động lại",
        "Blocked" => "Bị chặn",
        "Timeout" => "✕ Quá thời gian",
        "Failed" when Help is { Label: not "Lỗi" } h => "✕ " + h.Label,
        "Failed" => entry.ExitCode is { } c ? $"✕ Lỗi {c}" : "✕ Lỗi",
        var s => s,
    };
    /// <summary>How to fix a failed install/uninstall, from the same table as the queue's box (null otherwise).</summary>
    public Installer.Core.Errors.ErrorHelp? Help { get; } = HelpOf(entry);
    /// <summary>The detail column: the plain explanation of a failure (the full text stays in the tooltip).</summary>
    public string? DetailText => Help?.Explain ?? DetailTip;
    /// <summary>The tooltip: the whole detail; the devices of a "Đã xử lý thiết bị" mark instead of its JSON.</summary>
    public string? DetailTip { get; } = (entry.Action is Installer.Core.Drivers.DriverReports.ProblemDoneAction or Installer.Core.Drivers.DriverReports.ProblemFixedAction
        ? Installer.Core.Drivers.DriverReports.DoneText(entry.Detail) : Installer.Core.Errors.ErrorReports.DetailText(entry)) ?? entry.Detail;
    /// <summary>The blue "Cách khắc phục" line under a failed row.</summary>
    public string? FixText => Help is { } h ? string.Join("  ", h.Steps.Select((s, i) => $"{i + 1}. {s}")) : null;

    private static Installer.Core.Errors.ErrorHelp? HelpOf(LogEntry e)
    {
        if (e.Action is not ("install" or "uninstall") || !Enum.TryParse<Installer.Core.Install.InstallStatus>(e.Status, out var s)) return null;
        // the log keeps "message; details…": the message first, the details (exception text) searched for causes
        var d = e.Detail ?? "";
        var msg = d.Split("; ")[0];
        return Installer.Core.Errors.ErrorHelp.For(new(s, e.ExitCode, msg, d), e.PackageId ?? "phần mềm", e.Action == "uninstall");
    }
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

public sealed record AdminBundleRow(Bundle Bundle)
{
    public string Id => Bundle.Id;
    public string Name => Bundle.Name;
    public string Description => Bundle.Description ?? "";
    public int ItemCount => Bundle.Items?.Count ?? 0;
    public string ItemsText => string.Join(", ", (Bundle.Items ?? new()).Select(AdminViewModel.FormatItem));
}

/// <summary>One scan in the admin's history list; null-safe for reports written by older or damaged logs.</summary>
public sealed partial class ScanHistoryRow(ScanHistoryItem item) : ObservableObject, ITickRow
{
    public ScanHistoryItem Item => item;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    public string TimeText => Item.Ts.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    public string Hostname => Item.Hostname;
    public string Username => Item.Username;
    public string BiosSerial => string.IsNullOrEmpty(Item.BiosSerial) ? "—" : Item.BiosSerial;
    public string Unit => Item.Report.Unit ?? "—";
    public string Manufacturer => Item.Report.Hardware.Manufacturer ?? "—";
    public string Macs => string.Join("; ", ScanHistory.PhysicalMacs(Item.Report.Hardware));
    public string DiskSerials => string.Join("; ", ScanHistory.DiskSerials(Item.Report.Hardware));
    public string Line => ScanHistory.Line(Item);
    public string Summary => $"Người dùng: {Username}\nWindows: {WindowsText}\nOffice: {OfficeText}";
    public string WindowsText => Item.Report.Windows is { } w ? DisplayText.Of(w.Verdict) : "—";
    public string OfficeText => Item.Report.Office is { } o ? DisplayText.Of(o.Verdict) : "—";
    public bool WindowsWarn => Item.Report.Windows?.Verdict is Installer.Core.Licensing.LicenseVerdict.CrackSuspected;
    public bool OfficeWarn => Item.Report.Office?.Verdict is Installer.Core.Licensing.LicenseVerdict.CrackSuspected;
}

public partial class AdminViewModel : ObservableObject
{
    public const string ReadOnlyMessage = "Kho đang ở chế độ chỉ đọc";
    public const string CommitPendingMessage = ErrorText.CommitPending;
    static readonly string[] SignatureKinds = { "kms_host", "service", "file", "hosts_block" };

    private readonly IAdminBackend _backend;
    private readonly Func<string?> _pickFolder;
    private readonly Func<string?> _pickSavePath;
    /// <summary>Save dialog with a suggested file name; the extension picks the file type.</summary>
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private readonly Action _onBack;
    private readonly Action<object>? _navigate;
    private readonly Func<string?>? _pickFile;
    private readonly Func<IReadOnlyList<string>>? _pickFiles;
    private readonly Func<Installer.Core.Install.TempWorkspace> _workspaceFactory;
    private readonly string? _masterDir;

    /// <summary>Tab order in AdminView: Phần mềm, Bộ cài đặt, Người dùng, Đơn vị, Cấu hình quét, Nhật ký, Lịch sử quét, Máy chủ (server only).</summary>
    public const int HistoryTabIndex = 6;
    /// <summary>The Driver tab (after Máy chủ, which is hidden in folder mode but keeps its index).</summary>
    public const int DriverTabIndex = 8;
    public const int HistoryPageSize = 200;

    public AdminViewModel(IAdminBackend backend, Func<string?> pickFolder,
        Func<string?> pickSavePath, Func<string, bool> confirm, Action onBack,
        Action<object>? navigate = null,
        Func<string?>? pickFile = null, Func<IReadOnlyList<string>>? pickFiles = null,
        Func<Installer.Core.Install.TempWorkspace>? workspaceFactory = null, Func<string, string?>? pickSaveAs = null,
        string? masterDir = null, bool deferLoad = false, bool noticesOnly = false)
    {
        _masterDir = masterDir;
        _pickSaveAs = pickSaveAs ?? (_ => pickSavePath());
        _navigate = navigate; _pickFile = pickFile; _pickFiles = pickFiles;
        _workspaceFactory = workspaceFactory ?? (() => Installer.Core.Install.TempWorkspace.Create());
        _backend = backend;
        if (!noticesOnly) backend.DiscardDuLieu();   // an editor left through the side panel never ran its Cancel
        _pickFolder = pickFolder; _pickSavePath = pickSavePath; _confirm = confirm; _onBack = onBack;
        IsReadOnly = backend.IsReadOnly;
        VaultFingerprint = $"Mã kho: {backend.Fingerprint}";
        PackageTicks = new(PackagesTicked);
        LogTicks = new(() => OnPropertyChanged(nameof(ExportLogsLabel)));
        HistoryTicks = new(() => { OnPropertyChanged(nameof(ExportHistoryCsvLabel)); OnPropertyChanged(nameof(ExportHistoryTextLabel)); });
        UnitTicks = new(UnitsTicked);
        UserTicks = new();
        if (noticesOnly) { _ready = false; InitialLoad = LoadNoticesOnlyAsync(); return; }
        if (deferLoad) { _ready = false; InitialLoad = LoadDeferredAsync(); return; }
        RefreshUnitRows();

        RefreshPackages();
        RefreshBundles();
        ShowUsers(backend.Users());
        _loadingGuest = true; GuestEnabled = backend.GuestEnabled; _loadingGuest = false;
        LoadSettingsFromCatalog();
        InitialLoad = LoadLogsAsync();
    }

    /// <summary>The first load started by the constructor (runs off the UI thread; never faults).</summary>
    internal Task InitialLoad { get; }

    /// <summary>Server: the catalog, accounts and guest switch are read off the UI thread (a call may wait up to 30 s); the screen
    /// fills once they arrive.</summary>
    private async Task LoadDeferredAsync()
    {
        IsBusy = true;
        try
        {
            var (users, guest) = await Task.Run(() => { _ = _backend.Catalog; return (_backend.Users(), _backend.GuestEnabled); });
            _ready = true;
            RefreshUnitRows();
            RefreshPackages();
            RefreshBundles();
            ShowUsers(users);
            _loadingGuest = true; GuestEnabled = guest; _loadingGuest = false;
            LoadSettingsFromCatalog();
        }
        catch (Exception ex) { Error = string.Format(LoadFailed, ErrorText.ForUser(ex)); }   // _ready stays false: nothing can be changed
        finally { IsBusy = false; }
        if (_ready) await Task.WhenAll(_backend.IsServer ? LoadServerTabAsync() : Task.CompletedTask, LoadLogsAsync());   // a failed load keeps its message (the log load would clear it)
    }

    /// <summary>A server call runs off the UI thread; folder mode stays synchronous (a completed task), so its behaviour is unchanged.</summary>
    private Task<T> Off<T>(Func<T> call) => _backend.IsServer ? Task.Run(call) : Task.FromResult(call());

    public bool IsServer => _backend.IsServer;
    /// <summary>False until a deferred load has read the catalog: bound getters must not call the server on the UI thread.</summary>
    private bool _ready = true;
    /// <summary>False until the screen has its data (a failed server load leaves it read-only); Back and re-opening retry.</summary>
    internal bool IsLoaded => _ready;
    public const string LoadFailed = "Không tải được dữ liệu quản trị từ máy chủ: {0} Bấm Quay lại rồi mở lại Quản trị để thử lại.";

    /// <summary>Selected tab; kept on the instance so returning from a history report lands on the same tab.</summary>
    [ObservableProperty] private int _selectedTabIndex;

    public bool IsReadOnly { get; }
    public string ReadOnlyBanner => ReadOnlyMessage;
    public string VaultFingerprint { get; }

    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;

    public const string BusyText = "Đang xử lý…";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(AddPackageCommand), nameof(UpdatePackageCommand),
        nameof(NewPackageCommand), nameof(EditPackageCommand),
        nameof(RemovePackageCommand), nameof(AddUserCommand), nameof(RemoveUserCommand),
        nameof(ResetPasswordCommand), nameof(SaveSettingsCommand), nameof(SaveBundleCommand), nameof(RemoveBundleCommand),
        nameof(OpenScanCommand), nameof(ToggleVisibleCommand), nameof(SaveUserCommand), nameof(CreateUnitAccountsCommand), nameof(UnlockSessionCommand), nameof(ExportVaultDriversCommand), nameof(AddUnitCommand), nameof(ImportUnitsCommand),
        nameof(NewBundleCommand), nameof(FillIconsCommand), nameof(OpenAddToBundleCommand), nameof(EditRowCommand), nameof(AddToBundleCommand),
        nameof(DropFromBundleCommand), nameof(MoveRowUpCommand), nameof(MoveRowDownCommand), nameof(RemoveTickedCommand), nameof(HideTickedCommand),
        nameof(ShowTickedCommand), nameof(ToggleForUnitCommand), nameof(ToggleForGuestCommand), nameof(ShowTickedToUnitCommand),
        nameof(ShowTickedToGuestCommand), nameof(ClearUnitAndGuestCommand),
        nameof(PickReleaseCommand), nameof(PublishReleaseCommand), nameof(SaveAddressesCommand), nameof(ImportUpdatesCommand),
        nameof(AddDriverCommand), nameof(RemoveDriversCommand), nameof(ExportMissingDriversCommand), nameof(MarkProblemsDoneCommand),
        nameof(MarkErrorsFixedCommand), nameof(PackErrorsCommand), nameof(SendNoticeCommand), nameof(RevokeNoticesCommand))]
    [NotifyPropertyChangedFor(nameof(BusyMessage))]
    private bool _isBusy;

    public string? BusyMessage => IsBusy ? UploadText ?? BusyText : null;

    private bool CanMutate() => _ready && !IsReadOnly && !IsBusy;
    private bool CanMutatePackage() => CanMutate() && SelectedPackage != null;
    private bool CanMutateUser() => CanMutate() && SelectedUser != null;
    /// <summary>The server has exactly one admin: its row is never deleted, demoted or reset from here (own password: Đổi mật khẩu).</summary>
    private bool CanRemoveUser() => CanMutateUser() && !(IsServer && SelectedUser!.IsAdmin);
    private bool CanMutateBundle() => CanMutate() && SelectedBundle != null;

    private IAdminBackend Admin => _backend;

    /// <summary>Single funnel for every backend call: maps exceptions to Error, success to Status.</summary>
    private async Task<bool> Run(Action action, string? okStatus = null)
    {
        Error = null; Status = null;
        IsBusy = true;
        try
        {
            await Task.Run(action);
            Status = okStatus;
            return true;
        }
        catch (CatalogCommitPendingException)
        {
            Error = CommitPendingMessage;
            return false;
        }
        catch (Exception ex)
        {
            Error = ErrorText.ForUser(ex);
            return false;
        }
        finally { IsBusy = false; }
    }

    private bool CanBack() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanBack))]
    private void Back() => _onBack();

    // ---------- Packages ----------
    public List<AdminPackageRow> Packages => PackageTicks.Rows;
    public TickSet<AdminPackageRow> PackageTicks { get; }
    private void PackagesTicked()
    {
        OnPropertyChanged(nameof(HideTickedLabel)); OnPropertyChanged(nameof(ShowTickedLabel));
        OnPropertyChanged(nameof(HasTickedPackages)); OnPropertyChanged(nameof(TickedPackagesText)); OnPropertyChanged(nameof(RemoveTickedLabel));
        OnPropertyChanged(nameof(OneTickedPackage));
        HideTickedCommand.NotifyCanExecuteChanged(); ShowTickedCommand.NotifyCanExecuteChanged(); RemoveTickedCommand.NotifyCanExecuteChanged();
        ShowTickedToUnitCommand.NotifyCanExecuteChanged(); ShowTickedToGuestCommand.NotifyCanExecuteChanged(); ClearUnitAndGuestCommand.NotifyCanExecuteChanged();
        UpdatePackageCommand.NotifyCanExecuteChanged();
    }
    /// <summary>The bar under the list that appears once packages are ticked.</summary>
    public bool HasTickedPackages => PackageTicks.TickedCount > 0;
    /// <summary>"Cập nhật từ thư mục" works on one package: shown in the ticked bar when exactly one is ticked.</summary>
    public bool OneTickedPackage => PackageTicks.TickedCount == 1;
    private AdminPackageRow? UpdateTarget => SelectedPackage ?? (PackageTicks.TickedCount == 1 ? PackageTicks.Ticked[0] : null);
    private bool CanUpdatePackage() => CanMutate() && UpdateTarget != null;
    /// <summary>"Lấy biểu tượng…" only while some stored package has no icon.</summary>
    public int MissingIconCount => !_ready ? 0 : SoftwarePackages.Count(p => p.IconPngB64 is null && p.InstallerType is InstallerType.Exe or InstallerType.Msi or InstallerType.Zip);
    /// <summary>The vault's packages without the driver ones (those live in the Driver tab only).</summary>
    private IEnumerable<PackageEntry> SoftwarePackages { get { var c = _backend.Catalog; return c.Packages.Where(p => !Installer.Core.Drivers.DriverIds.IsDriver(c, p.Id)); } }
    public bool HasMissingIcons => MissingIconCount > 0;
    public string FillIconsLabel => $"Lấy biểu tượng cho {MissingIconCount} phần mềm";
    public string TickedPackagesText => $"Đã chọn {PackageTicks.TickedCount} phần mềm: {string.Join(", ", PackageTicks.Ticked.Select(r => r.Name))}";
    public string RemoveTickedLabel => $"Xóa {PackageTicks.TickedCount} gói";

    [RelayCommand(CanExecute = nameof(CanSetTickedVisible))]
    private async Task RemoveTicked()
    {
        var picked = PackageTicks.Ticked.Select(r => (r.Id, r.Version, r.Name)).ToList();
        if (!_confirm(picked.Count == 1 ? $"Xóa phần mềm {picked[0].Name} {picked[0].Version}?" : $"Xóa {picked.Count} phần mềm đã tích khỏi kho?")) return;
        await Run(() => { foreach (var (id, version, _) in picked) Admin.RemovePackage(id, version); }, $"Đã xóa {picked.Count} phần mềm");
        RefreshPackages();
    }

    /// <summary>"Sửa" on a row: that package in the form.</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void EditRow(AdminPackageRow? row)
    {
        if (row is null) return;
        SelectedPackage = row;
        EditPackage();
    }
    public string HideTickedLabel => PackageTicks.TickedCount > 0 ? $"Ẩn {PackageTicks.TickedCount} gói đã tích" : "Ẩn gói đã tích";
    public string ShowTickedLabel => PackageTicks.TickedCount > 0 ? $"Hiện {PackageTicks.TickedCount} gói đã tích" : "Hiện gói đã tích";
    private bool CanSetTickedVisible() => CanMutate() && PackageTicks.TickedCount > 0;
    [RelayCommand(CanExecute = nameof(CanSetTickedVisible))] private Task HideTicked() => SetTickedVisible(false);
    [RelayCommand(CanExecute = nameof(CanSetTickedVisible))] private Task ShowTicked() => SetTickedVisible(true);

    /// <summary>Hides or shows every ticked package (each one saved like the "Hiện" box).</summary>
    private async Task SetTickedVisible(bool visible)
    {
        var picked = PackageTicks.Ticked.Select(r => (r.Id, r.Version)).ToList();
        var n = 0;
        await Run(() =>
        {
            foreach (var (id, version) in picked)
                if (_backend.Catalog.Packages.FirstOrDefault(p => p.Id == id && p.Version == version) is { } e && e.Hidden == visible)
                { Admin.UpdatePackageInfo(e.Id, e.Version, e with { Hidden = !visible }); n++; }
        });
        if (Error is null) Status = visible ? $"Đã hiện {n} gói trong danh sách cài" : $"Đã ẩn {n} gói khỏi danh sách cài";
        RefreshPackages();
    }
    // Who may see a package (server only: roles do not exist in a folder vault). Each change is published at once, off the UI thread.
    private bool CanSetWho() => IsServer && CanMutate();
    private bool CanSetTickedWho() => CanSetWho() && PackageTicks.TickedCount > 0;
    [RelayCommand(CanExecute = nameof(CanSetWho))]
    private Task ToggleForUnit(AdminPackageRow? row) => row is null ? Task.CompletedTask
        : SetWho(new[] { row }, !row.ForUnit, null, _ => $"{row.Name} {row.Version}: " + (row.ForUnit ? "cán bộ đơn vị không còn thấy" : "cán bộ đơn vị đã thấy"));
    [RelayCommand(CanExecute = nameof(CanSetWho))]
    private Task ToggleForGuest(AdminPackageRow? row) => row is null ? Task.CompletedTask
        : SetWho(new[] { row }, null, !row.ForGuest, _ => $"{row.Name} {row.Version}: " + (row.ForGuest ? "khách không còn thấy" : "khách đã thấy"));
    [RelayCommand(CanExecute = nameof(CanSetTickedWho))]
    private Task ShowTickedToUnit() => SetWho(PackageTicks.Ticked, true, null, n => $"Đã cho cán bộ đơn vị thấy {n} gói");
    [RelayCommand(CanExecute = nameof(CanSetTickedWho))]
    private Task ShowTickedToGuest() => SetWho(PackageTicks.Ticked, null, true, n => $"Đã cho khách thấy {n} gói");
    [RelayCommand(CanExecute = nameof(CanSetTickedWho))]
    private Task ClearUnitAndGuest() => SetWho(PackageTicks.Ticked, false, false, n => $"Đã bỏ đơn vị và khách khỏi {n} gói");

    private async Task SetWho(IEnumerable<AdminPackageRow> rows, bool? forUnit, bool? forGuest, Func<int, string> ok)
    {
        var picked = rows.Select(r => (r.Id, r.Version)).ToList();
        var n = 0;
        if (await Run(() => n = Admin.SetVisibility(picked, forUnit, forGuest)) && n > 0) Status = ok(n);   // nothing changed: no success line
        RefreshPackages();
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(UpdatePackageCommand), nameof(RemovePackageCommand), nameof(EditPackageCommand))]
    private AdminPackageRow? _selectedPackage;
    [ObservableProperty] private bool _keepOld;

    private List<AdminPackageRow> _allPackages = new();
    /// <summary>Tab Phần mềm search: name or id containing the text, case and Vietnamese marks ignored.</summary>
    [ObservableProperty] private string _packageSearch = "";
    partial void OnPackageSearchChanged(string value) => FilterPackages();
    [RelayCommand] private void ClearPackageSearch() => PackageSearch = "";
    public string PackageCountText => (Packages.Count == _allPackages.Count ? $"{_allPackages.Count} phần mềm" : $"{Packages.Count} / {_allPackages.Count} phần mềm")
        + (_allPackages.Count(p => !p.Visible) is var hidden and > 0 ? $" · {hidden} đang ẩn" : "");

    private void RefreshPackages()
    {
        _allPackages = SoftwarePackages
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Version, StringComparer.Ordinal)
            .Select(p => new AdminPackageRow(p.Name, p.Version, p.Id, p.InstallerType.ToString().ToLowerInvariant(), p.Docs.Count, !p.Hidden,
                p.Order == InstallOrder.Normal ? "—" : InstallQueue.Label(p.Order), PackageRowViewModel.DecodeIcon(p.IconPngB64), p.ForUnit, p.ForGuest,
                !_backend.BlobOk(p)))
            .ToList();
        FilterPackages();
        LoadPick(PickedItems());
        OnPropertyChanged(nameof(HasMissingIcons)); OnPropertyChanged(nameof(FillIconsLabel));
        RefreshDrivers();
    }

    private void FilterPackages()
    {
        static string Plain(string s) => s.Replace('đ', 'd').Replace('Đ', 'D');
        var q = Plain(PackageSearch.Trim());
        bool Has(string s) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(Plain(s), q,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
        foreach (var p in _allPackages) p.IsChecked = false;
        PackageTicks.Show(q.Length == 0 ? _allPackages : _allPackages.Where(p => Has(p.Name) || Has(p.Id)));
        SelectedPackage = null;
        OnPropertyChanged(nameof(Packages)); OnPropertyChanged(nameof(PackageCountText));
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task AddPackage()
    {
        var folder = _pickFolder();
        if (string.IsNullOrEmpty(folder)) return;
        PackageEntry? added = null;
        if (await Run(() => added = Admin.AddPackage(folder)))
            Status = $"Đã thêm phần mềm {added!.Name} {added.Version}";
        RefreshPackages();
    }

    [RelayCommand(CanExecute = nameof(CanUpdatePackage))]
    private async Task UpdatePackage()
    {
        if (UpdateTarget is not { } sel) return;
        var folder = _pickFolder();
        if (string.IsNullOrEmpty(folder)) return;
        PackageEntry? updated = null;
        if (await Run(() => updated = Admin.UpdatePackage(sel.Id, folder, KeepOld)))
            Status = $"Đã cập nhật phần mềm {updated!.Name} {updated.Version}";
        RefreshPackages();
    }

    [RelayCommand(CanExecute = nameof(CanMutatePackage))]
    private async Task RemovePackage()
    {
        if (SelectedPackage is not { } sel) return;
        if (!_confirm($"Xóa phần mềm {sel.Name} {sel.Version}?")) return;
        await Run(() => Admin.RemovePackage(sel.Id, sel.Version), $"Đã xóa phần mềm {sel.Name} {sel.Version}");
        RefreshPackages();
    }

    /// <summary>"Lấy biểu tượng còn thiếu": reads the icon of every stored package that has none (older .msi / .zip packages).</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task FillIcons()
    {
        var n = 0;
        if (await Run(() => n = Admin.FillMissingIcons(_workspaceFactory)))
            Status = n > 0 ? $"Đã lấy biểu tượng cho {n} phần mềm" : "Không có phần mềm nào lấy thêm được biểu tượng";
        RefreshPackages();
    }

    /// <summary>The "Hiện" box: saves at once; the row is rebuilt from the catalog so a failed save shows the old state.</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task ToggleVisible(AdminPackageRow? row)
    {
        if (row is null) return;
        var e = _backend.Catalog.Packages.FirstOrDefault(p => p.Id == row.Id && p.Version == row.Version);
        if (e is null) return;
        var hide = !e.Hidden;
        await Run(() => Admin.UpdatePackageInfo(e.Id, e.Version, e with { Hidden = hide }),
            hide ? $"Đã ẩn {e.Name} {e.Version} khỏi danh sách cài" : $"Đã hiện {e.Name} {e.Version} trong danh sách cài");
        RefreshPackages();
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void NewPackage() => OpenEditor(null);

    [RelayCommand(CanExecute = nameof(CanMutatePackage))]
    private void EditPackage()
    {
        if (SelectedPackage is not { } sel) return;
        OpenEditor(_backend.Catalog.Packages.FirstOrDefault(p => p.Id == sel.Id && p.Version == sel.Version));
    }

    /// <summary>Navigates to the form; Cancel or a successful save returns to this instance on the Phần mềm tab.</summary>
    private void OpenEditor(PackageEntry? existing)
    {
        if (_navigate is null || _pickFile is null || _pickFiles is null) return;
        Error = null; Status = null;
        SelectedTabIndex = 0;
        PackageEditorViewModel? editor = null;
        editor = new PackageEditorViewModel(existing, _pickFile, _pickFiles,
            draft => SaveDraft(draft, existing?.Id, editor!.KeepOld), () => { _backend.DiscardDuLieu(); _navigate(this); }, pickFolder: _pickFolder,
            dataDirFor: _masterDir is null ? null : _backend.DuLieuDir, changeSigner: existing is null ? null : ChangeSigner);
        _navigate(editor);
    }

    /// <summary>File picker for "Đổi hãng ký…" (*.exe;*.msi, dims behind).</summary>
    public Func<string?>? PickInstallerFile { get; set; }
    /// <summary>Writes a log line: action, package, detail (the app adds user, machine and time).</summary>
    public Action<string, PackageEntry, string>? Log { get; set; }

    /// <summary>"Đổi hãng ký…": the dialog, then the save that gives every version of the package the new signer, logged.
    /// Null when cancelled. The current signer is the enforced one: the newest version's, which the importer checks.</summary>
    private Func<Task<string>>? ChangeSigner(PackageEntry e)
    {
        if (ShowDialog is null || PickInstallerFile is null) return null;
        var current = _backend.Catalog.Packages.Where(p => string.Equals(p.Id, e.Id, StringComparison.OrdinalIgnoreCase))
            .Aggregate((x, y) => (VersionComparer.Compare(y.Version, x.Version) ?? 0) > 0 ? y : x).Signer;
        var dlg = new ChangeSignerViewModel(current, PickInstallerFile, Installer.Core.Platform.Authenticode.Read);
        if (!ShowDialog(dlg) || dlg.NewSigner is not { } signer) return null;
        return async () =>
        {
            await Task.Run(() => Admin.SetSigner(e.Id, signer));
            Log?.Invoke("signer-change", e, $"Đổi hãng ký: {current ?? Strings.ImportUnverified} → {signer}");
            return signer;
        };
    }

    /// <summary>Builds a temporary source folder from the form and feeds it to the same backend calls as the folder flow.
    /// Throws on failure so the editor stays open and shows the error.</summary>
    private async Task SaveDraft(PackageDraft draft, string? updateId, bool keepOld)
    {
        PackageEntry entry;
        _backend.HoldDuLieu(true);
        try
        {
            entry = await Task.Run(async () =>
            {
                if (draft.Edit is { } edit)
                    return edit.FilesChanged ? await Admin.UpdatePackageFilesAsync(draft, keepOld, _workspaceFactory)
                        : Admin.UpdatePackageInfo(edit.Existing.Id, edit.Existing.Version, PackageSource.ApplyMeta(edit.Existing, draft));
                // Plain installer copies live only in the ACL-protected workspace, never in %TEMP%.
                using var ws = _workspaceFactory();
                var dir = PackageSource.Create(draft, Path.Combine(ws.Path, "src"));
                return updateId is null ? Admin.AddPackage(dir) : Admin.UpdatePackage(updateId, dir, keepOld);
            });
        }
        finally { _backend.HoldDuLieu(false); RefreshPackages(); }
        Error = null;
        Status = updateId is null ? $"Đã thêm phần mềm {entry.Name} {entry.Version}" : $"Đã cập nhật phần mềm {entry.Name} {entry.Version}";
        _navigate!(this);
    }

    // ---------- Bundles ----------
    public List<AdminBundleRow> Bundles { get; private set; } = new();
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveBundleCommand)), NotifyPropertyChangedFor(nameof(BundleFormTitle))]
    private AdminBundleRow? _selectedBundle;
    public string BundleFormTitle => SelectedBundle?.Name ?? "Bộ mới";
    /// <summary>The bundle's software in install order (numbered, ▲ ▼ ✕) and what can still be added.</summary>
    public List<BundlePickRow> InBundle => PickRows.Where(r => r.IsSelected).ToList();
    public List<BundlePickRow> NotInBundle => PickRows.Where(r => !r.IsSelected).ToList();
    [RelayCommand(CanExecute = nameof(CanMutate))] private void AddToBundle(BundlePickRow? row) { if (row != null) row.IsSelected = true; }

    /// <summary>Shows a dialog view model; true when confirmed (the app passes DialogWindow.Show).</summary>
    public Func<object, bool>? ShowDialog { get; set; }

    /// <summary>"+ Thêm phần mềm vào bộ": a dialog of the software not yet in the bundle, with icon, version, kind and size.</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void OpenAddToBundle()
    {
        if (ShowDialog is null) return;
        var rows = NotInBundle.Select(pick =>
        {
            var latest = _backend.Catalog.Packages.Where(p => string.Equals(p.Id, pick.PackageId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Version, Comparer<string>.Create((x, y) => VersionComparer.Compare(x, y) ?? string.CompareOrdinal(x, y))).FirstOrDefault();
            return new AddToBundleRow(pick, PackageRowViewModel.DecodeIcon(latest?.IconPngB64), latest?.Version ?? "—",
                latest?.InstallerType.ToString().ToUpperInvariant() ?? "—", latest is { BlobSize: > 0 } ? PackageRowViewModel.Size(latest.BlobSize) : "—", latest?.Hidden == true);
        }).ToList();
        var dlg = new AddToBundleViewModel(EditName, rows);
        if (!ShowDialog(dlg)) return;
        foreach (var r in dlg.Picked) r.Pick.IsSelected = true;
    }
    [RelayCommand(CanExecute = nameof(CanMutate))] private void DropFromBundle(BundlePickRow? row) { if (row != null) row.IsSelected = false; }
    [RelayCommand(CanExecute = nameof(CanMutate))] private void MoveRowUp(BundlePickRow? row) => MoveRow(row, -1);
    [RelayCommand(CanExecute = nameof(CanMutate))] private void MoveRowDown(BundlePickRow? row) => MoveRow(row, 1);
    private void MoveRow(BundlePickRow? row, int d)
    {
        if (row is null) return;
        SelectedPickRow = row;
        if (CanMovePick(d)) MovePick(d);
    }
    [ObservableProperty] private string _editId = "";
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editDescription = "";
    public ObservableCollection<BundlePickRow> PickRows { get; } = new();
    [ObservableProperty] private BundlePickRow? _selectedPickRow;

    internal static string FormatItem(BundleItem i) => i.Version is null ? i.PackageId : $"{i.PackageId}@{i.Version}";

    private void RefreshBundles()
    {
        Bundles = (_backend.Catalog.Bundles ?? new())
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(b => new AdminBundleRow(b)).ToList();
        SelectedBundle = null;
        OnPropertyChanged(nameof(Bundles));
    }

    partial void OnSelectedBundleChanged(AdminBundleRow? value)
    {
        if (value is null) return; // deselecting keeps whatever is in the editor
        EditId = value.Id;
        EditName = value.Name;
        EditDescription = value.Description;
        LoadPick(value.Bundle.Items);
    }

    [RelayCommand(CanExecute = nameof(IsLoaded))]
    private void NewBundle()
    {
        if (!_ready) return;   // LoadPick reads the catalog: never before the screen has loaded (folder mode: always loaded, read-only too)
        SelectedBundle = null;
        EditId = EditName = EditDescription = "";
        LoadPick(null);
        Error = null; Status = null;
    }

    private List<BundleItem> PickedItems() => PickRows.Where(r => r.IsSelected).Select(r => r.ToItem()).ToList();

    /// <summary>Rebuilds one row per package id in the vault, ticking and pinning the given items (selected rows first, in order).</summary>
    private void LoadPick(IReadOnlyList<BundleItem>? items)
    {
        items ??= new List<BundleItem>();
        PickRows.Clear();
        var byId = SoftwarePackages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.First().Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var rows = byId.Select(g => new BundlePickRow(g.Key, g.First().Name,
            g.Select(p => p.Version).Distinct().OrderByDescending(v => v, Comparer<string>.Create(
                (x, y) => VersionComparer.Compare(x, y) ?? string.CompareOrdinal(x, y))))).ToList();
        var picked = new List<BundlePickRow>();
        foreach (var it in items)
        {
            var row = rows.FirstOrDefault(r => string.Equals(r.PackageId, it.PackageId, StringComparison.OrdinalIgnoreCase));
            if (row is null) { row = new BundlePickRow(it.PackageId, it.PackageId, Array.Empty<string>()); } // not in vault: keep so validation reports it
            else rows.Remove(row);
            if (it.Version is { } v)
            {
                if (!row.Versions.Contains(v)) { v += BundlePickRow.MissingSuffix; row.Versions.Add(v); }
                row.SelectedVersion = v;
            }
            row.IsSelected = true;
            picked.Add(row);
        }
        foreach (var r in picked.Concat(rows)) { r.SelectionChanged = OnPickToggled; PickRows.Add(r); }
        Renumber();
    }

    private void Renumber()
    {
        var n = 0; foreach (var r in PickRows) r.Order = r.IsSelected ? ++n : 0;
        OnPropertyChanged(nameof(InBundle)); OnPropertyChanged(nameof(NotInBundle));
    }

    /// <summary>A newly ticked row joins the end of the ticked block; an unticked one drops below it.</summary>
    private void OnPickToggled(BundlePickRow row)
    {
        PickRows.Remove(row);
        PickRows.Insert(PickRows.Count(r => r.IsSelected), row);
        Renumber();
    }

    private bool CanMovePick(int d) => CanMutate() && SelectedPickRow is { IsSelected: true } r
        && PickRows.IndexOf(r) + d is var i && i >= 0 && i < PickRows.Count && PickRows[i].IsSelected;
    private void MovePick(int d)
    {
        var r = SelectedPickRow!; var i = PickRows.IndexOf(r);
        PickRows.Move(i, i + d); Renumber();
        SelectedPickRow = r;
        MovePickUpCommand.NotifyCanExecuteChanged(); MovePickDownCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanMovePickUp))] private void MovePickUp() => MovePick(-1);
    [RelayCommand(CanExecute = nameof(CanMovePickDown))] private void MovePickDown() => MovePick(1);
    private bool CanMovePickUp() => CanMovePick(-1);
    private bool CanMovePickDown() => CanMovePick(1);
    partial void OnSelectedPickRowChanged(BundlePickRow? value)
    {
        MovePickUpCommand.NotifyCanExecuteChanged(); MovePickDownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task SaveBundle()
    {
        Error = null; Status = null;
        var items = PickedItems();
        var bundle = new Bundle((EditId ?? "").Trim(), (EditName ?? "").Trim(), (EditDescription ?? "").Trim(), items);
        var ok = await Run(() =>
        {
            if (Admin.HasBundle(bundle.Id)) Admin.UpdateBundle(bundle);
            else Admin.AddBundle(bundle);
        }, $"Đã lưu bộ cài đặt {bundle.Name}");
        if (!ok) return;
        RefreshBundles();
        // Keep the saved bundle selected so further edits update it.
        var saved = Bundles.FirstOrDefault(b => string.Equals(b.Id, bundle.Id, StringComparison.OrdinalIgnoreCase));
        if (saved != null) SelectedBundle = saved;
    }

    [RelayCommand(CanExecute = nameof(CanMutateBundle))]
    private async Task RemoveBundle()
    {
        if (SelectedBundle is not { } sel) return;
        if (!_confirm($"Xóa bộ cài đặt {sel.Name}?")) return;
        if (await Run(() => Admin.RemoveBundle(sel.Id), $"Đã xóa bộ cài đặt {sel.Name}"))
        {
            RefreshBundles();
            EditId = EditName = EditDescription = "";
            LoadPick(null);
        }
    }

    // ---------- Users ----------
    public List<AdminUserRow> Users => UserTicks.Rows;
    public TickSet<AdminUserRow> UserTicks { get; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveUserCommand), nameof(ResetPasswordCommand), nameof(SaveUserCommand))]
    private AdminUserRow? _selectedUser;
    [ObservableProperty] private string _newUsername = "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private string _newPasswordConfirm = "";
    [ObservableProperty] private UserRole _newRole = UserRole.User;
    /// <summary>Server form: the role (Cán bộ trung tâm / Cán bộ đơn vị) and, for Cán bộ đơn vị, its unit.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsUnitRole), nameof(UserUnitSuggestions), nameof(HasUserUnitSuggestions))] private AccountRole _newAccountRole = AccountRole.Centre;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UserUnitSuggestions), nameof(HasUserUnitSuggestions))] private string _userUnit = "";
    public bool IsUnitRole => NewAccountRole == AccountRole.Unit;
    /// <summary>"Có phải là:" under the unit box while the typed unit is not in the list.</summary>
    public IReadOnlyList<string> UserUnitSuggestions => IsUnitRole && UserUnit.Trim().Length > 0 && UnitList.Match(AllUnits, UserUnit.Trim()) is null
        ? UnitList.Suggest(AllUnits, UserUnit) : Array.Empty<string>();
    public bool HasUserUnitSuggestions => UserUnitSuggestions.Count > 0;
    [RelayCommand] private void PickUserUnit(string unit) => UserUnit = unit;
    /// <summary>The line under the server form's fields.</summary>
    public string UserFormHint => (IsEditingUser ? "Để trống mật khẩu nếu không đổi; đổi mật khẩu thì tài khoản phải đổi lại ở lần đăng nhập đầu."
        : "Tài khoản mới phải đổi mật khẩu ở lần đăng nhập đầu.") + " Cán bộ đơn vị chỉ cài được phần mềm tích “Cán bộ đơn vị”.";

    public const string UnitRequired = "Chọn đơn vị trong danh sách cho Cán bộ đơn vị";
    public const string PasswordForRoleChange = "Đổi vai trò hoặc đơn vị cần nhập mật khẩu mới (máy chủ đặt lại mật khẩu cùng lúc)";
    public const string UnitPasswordSaved = "Đã lưu mật khẩu ban đầu cho các đơn vị thêm sau này.";
    public const string NoUnitPassword = " · chưa có tài khoản: bấm “Tạo tài khoản cho các đơn vị” ở tab Người dùng để đặt mật khẩu ban đầu";
    public const string UnitAccountsCreated = "Đã tạo {0} tài khoản đơn vị (mật khẩu ban đầu chung, phải đổi ở lần đăng nhập đầu).";

    /// <summary>A selected row fills the form (name locked) so only the new password has to be typed.</summary>
    public bool IsEditingUser => SelectedUser is not null;
    public bool IsAddingUser => SelectedUser is null;
    /// <summary>Server: the admin row shows "Quản trị", locked.</summary>
    public bool IsRoleLocked => IsServer && SelectedUser is { IsAdmin: true };
    public string UserFormTitle => IsServer
        ? SelectedUser is { } s ? "Sửa tài khoản " + s.Username : "Thêm tài khoản"
        : SelectedUser is { } u ? "Đang sửa: " + u.Username : "Thêm người dùng mới";

    partial void OnSelectedUserChanged(AdminUserRow? value)
    {
        if (value is not null)
        {
            NewUsername = value.Username; NewRole = value.RoleText == "Quản trị" ? UserRole.Admin : UserRole.User;
            NewAccountRole = value.Role; UserUnit = value.Unit ?? "";
        }
        NewPassword = ""; NewPasswordConfirm = "";
        OnPropertyChanged(nameof(IsEditingUser)); OnPropertyChanged(nameof(IsAddingUser)); OnPropertyChanged(nameof(UserFormTitle));
        OnPropertyChanged(nameof(IsRoleLocked)); OnPropertyChanged(nameof(UserFormHint));
    }

    /// <summary>"+ Thêm tài khoản" and "Hủy": an empty form.</summary>
    [RelayCommand]
    private void NewUserForm()
    {
        SelectedUser = null;
        NewUsername = ""; NewRole = UserRole.User; NewPassword = ""; NewPasswordConfirm = "";
        NewAccountRole = AccountRole.Centre; UserUnit = "";
    }

    private bool PasswordsMatch()
    {
        if (string.IsNullOrEmpty(NewPassword)) { Error = "Mật khẩu mới không được để trống"; return false; }
        if (NewPassword != NewPasswordConfirm) { Error = "Mật khẩu nhập lại không khớp"; return false; }
        return true;
    }

    public IReadOnlyList<RoleOption> Roles { get; } =
        new[] { new RoleOption(UserRole.User, "Người dùng"), new RoleOption(UserRole.Admin, "Quản trị") };

    /// <summary>Server: the roles an account can be given; the one admin is never created here.</summary>
    public IReadOnlyList<AccountRoleOption> AccountRoles { get; } =
        new[] { new AccountRoleOption(AccountRole.Centre, "Cán bộ trung tâm"), new AccountRoleOption(AccountRole.Unit, "Cán bộ đơn vị") };

    private static string RoleLabel(AccountRole r, bool server) => r switch
    {
        AccountRole.Admin => "Quản trị",
        _ when !server => "Người dùng",
        AccountRole.Unit => "Cán bộ đơn vị",
        AccountRole.Guest => "Khách",
        _ => "Cán bộ trung tâm",
    };

    private void ShowUsers(IReadOnlyList<AdminUser> users)
    {
        var server = IsServer;
        UserTicks.Show(users.Select(u =>
        {
            var role = RoleLabel(u.Role, server);
            var missing = u.Role == AccountRole.Unit && AllUnits.Count > 0 && UnitList.Match(AllUnits, u.Unit ?? "") is null;
            if (u.Session is not { } s) return new AdminUserRow(u.Username, role) { Role = u.Role, Unit = u.Unit, MustChange = u.MustChange, UnitMissing = missing };
            var me = string.Equals(u.Username, _backend.Username, StringComparison.OrdinalIgnoreCase);
            var since = s.Since.ToLocalTime();
            // own session: folder "PC (máy này) · từ 08:12", server "PC · từ 08:12 (bạn)" (shot 190)
            return new AdminUserRow(u.Username, role, me && !server ? s.Machine + " (máy này)" : s.Machine,
                since.ToString(since.Date == Clock.Today ? "HH:mm" : "dd/MM HH:mm") + (me && server ? " (bạn)" : ""), canUnlock: !me)
                { Role = u.Role, Unit = u.Unit, MustChange = u.MustChange, UnitMissing = missing };
        }));
        SelectedUser = null;
        OnPropertyChanged(nameof(Users));
    }

    private int _usersSeq;
    /// <summary>Reads the accounts again (off the UI thread on a server); a failed read keeps the list and shows the error.</summary>
    private async Task RefreshUsersAsync()
    {
        var seq = ++_usersSeq;
        try
        {
            var users = await Off(() => _backend.Users());
            if (seq == _usersSeq) ShowUsers(users);   // an older read finishing after a newer one (e.g. after a save) is dropped
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedGroup)); OnPropertyChanged(nameof(Groups)); OnPropertyChanged(nameof(ShowServerTab));
        if (value == UsersTabIndex && !IsBusy) _ = RefreshUsersAsync();   // sessions change while the admin screen is open
        if (value == MissingDriversTabIndex) MissingDriversLoad = LoadMissingDriversAsync();   // new reports arrive while the screen is open
    }

    public const int UsersTabIndex = 2;

    /// <summary>A group of the tab bar: its tab indexes in AdminView order (Máy chủ drops out in folder mode); <see cref="Label"/> carries the summed red counts.</summary>
    public sealed record AdminGroup(int Index, string Name, string Label, int[] Tabs, bool Active)
    {
        public string? Tag => Active ? "active" : null;
    }

    private static readonly (string Name, int[] Tabs)[] GroupDefs =
    {
        ("Kho phần mềm", new[] { 0, 1, DriverTabIndex }), ("Người dùng", new[] { UsersTabIndex, 3 }),
        ("Theo dõi", new[] { 5, HistoryTabIndex, MissingDriversTabIndex, ErrorsTabIndex }), ("Cài đặt", new[] { 4, 7 }),
    };

    public IReadOnlyList<AdminGroup> Groups => GroupDefs.Select((g, i) =>
    {
        var tabs = IsServer ? g.Tabs : g.Tabs.Where(t => t != 7).ToArray();
        var red = g.Tabs.Sum(t => t == MissingDriversTabIndex ? RedCount(MissingDriversTitle) : t == ErrorsTabIndex ? RedCount(ErrorsTitle) : 0);
        return new AdminGroup(i, g.Name, red > 0 ? $"{g.Name} {red}" : g.Name, tabs, i == SelectedGroup);
    }).ToList();

    private static int RedCount(string title) => int.TryParse(title[(title.IndexOf('(') + 1)..].TrimEnd(')'), out var n) && title.Contains('(') ? n : 0;

    /// <summary>The group of the open tab: every jump to a tab selects its group through this.</summary>
    public int SelectedGroup => Math.Max(0, Array.FindIndex(GroupDefs, g => g.Tabs.Contains(SelectedTabIndex)));
    public bool ShowServerTab => IsServer && SelectedGroup == 3;

    [RelayCommand] private void SelectGroup(int group) { if (SelectedGroup != group) SelectedTabIndex = Groups[group].Tabs[0]; }

    [RelayCommand(CanExecute = nameof(CanBack))]
    private async Task UnlockSession(AdminUserRow? row)
    {
        if (row is not { CanUnlock: true }) return;
        if (!_confirm($"Gỡ khóa phiên của {row.Username} trên máy {row.Machine}? Máy đó sẽ không còn giữ tài khoản này.")) return;
        if (!await RunOff(() => _backend.ReleaseSession(row.Username))) return;
        await RefreshUsersAsync();
        Error = null; Status = $"Đã gỡ khóa phiên của {row.Username}";
    }

    /// <summary>As <see cref="Run"/>, but folder mode runs on the calling thread (the server still runs off the UI thread).</summary>
    private async Task<bool> RunOff(Action action, string? okStatus = null)
    {
        Error = null; Status = null;
        IsBusy = true;
        try { await Off(() => { action(); return true; }); Status = okStatus; return true; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return false; }
        finally { IsBusy = false; }
    }

    // Guest mode switch. The flag guards the initial load so it does not write vault.meta.
    private bool _loadingGuest;
    [ObservableProperty] private bool _guestEnabled;

    partial void OnGuestEnabledChanged(bool value)
    {
        if (_loadingGuest) return;
        // not loaded (or the load failed): the switch shows nothing real yet, so it goes back and nothing is written;
        // nor beside another command: the first to end would clear IsBusy under the other
        if (!_ready || IsBusy) { _loadingGuest = true; GuestEnabled = !value; _loadingGuest = false; return; }
        _ = SetGuestAsync(value);
    }

    private async Task SetGuestAsync(bool value)
    {
        if (await Run(() => Admin.SetGuest(value), value ? "Đã bật chế độ khách" : "Đã tắt chế độ khách")) return;
        _loadingGuest = true; GuestEnabled = !value; _loadingGuest = false;   // write failed: put the switch back
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Folder mode "Thêm": an ordinary user or an admin.</summary>
    [RelayCommand(CanExecute = nameof(CanFolderUser))]
    private async Task AddUser()
    {
        var name = NewUsername.Trim();
        Error = null; Status = null;
        if (IsServer) return;   // the server form saves through SaveUser (roles and units)
        if (!PasswordsMatch()) return;
        // SaveUser adds or updates: an existing name must not reset that account's password
        if (Users.Any(u => SameName(u.Username, name))) { Error = "Tên đăng nhập đã tồn tại"; return; }
        var (pw, role) = (NewPassword, NewRole == UserRole.Admin ? AccountRole.Admin : AccountRole.Centre);
        if (await Run(() => Admin.SaveUser(name, role, null, pw), $"Đã thêm người dùng {name}"))
            NewUsername = "";
        NewPassword = ""; NewPasswordConfirm = "";
        await RefreshUsersAsync();
    }

    /// <summary>Server form "Lưu": a new account needs a password; an edit keeps it when both boxes are blank, but the server
    /// resets the password with every account change, so a role or unit change asks for one.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveUser))]
    private async Task SaveUser()
    {
        Error = null; Status = null;
        var editing = SelectedUser;
        var name = editing?.Username ?? NewUsername.Trim();
        if (name.Length == 0) { Error = "Nhập tên đăng nhập"; return; }
        if (editing is null && Users.Any(u => SameName(u.Username, name))) { Error = "Tên đăng nhập đã tồn tại"; return; }   // never overwrite an account
        var role = NewAccountRole;
        string? unit = null;
        if (role == AccountRole.Unit && (unit = UnitList.Match(AllUnits, UserUnit.Trim())) is null) { Error = UnitRequired; return; }
        var pw = NewPassword;
        if (editing is null || pw.Length > 0 || NewPasswordConfirm.Length > 0) { if (!PasswordsMatch()) return; }
        else if (role != editing.Role || !string.Equals(unit, editing.Unit, StringComparison.OrdinalIgnoreCase)) { Error = PasswordForRoleChange; return; }
        else { Status = "Không có thay đổi"; return; }
        if (!await Run(() => Admin.SaveUser(name, role, unit, pw), editing is null ? $"Đã thêm tài khoản {name}" : $"Đã lưu tài khoản {name}")) return;
        await RefreshUsersAsync();
        NewUserForm();
    }

    private bool CanSaveUser() => CanMutate() && !IsRoleLocked;
    /// <summary>The folder form's "Thêm" and "Đặt lại mật khẩu" (admin / user); a server account goes through SaveUser.</summary>
    private bool CanFolderUser() => CanMutate() && !IsServer;
    private bool CanFolderReset() => CanMutateUser() && !IsServer;

    /// <summary>"Tạo tài khoản cho các đơn vị": one Cán bộ đơn vị account per listed unit that has none, all with the one
    /// typed password, to be changed at first login.</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task CreateUnitAccounts()
    {
        if (ShowDialog is null) return;
        var units = AllUnits.ToList();
        var have = units.Count(u => Users.Any(a => SameName(a.Username, UnitList.AccountName(u))));
        var dlg = new CreateUnitAccountsViewModel(units.Count - have, have);
        if (!ShowDialog(dlg)) return;
        var pw = dlg.Password;
        IReadOnlyList<string> made = Array.Empty<string>();
        if (!await Run(() => made = Admin.CreateUnitAccounts(pw))) return;
        await RefreshUsersAsync();
        Status = made.Count == 0 ? UnitPasswordSaved : string.Format(UnitAccountsCreated, made.Count);
    }

    [RelayCommand(CanExecute = nameof(CanRemoveUser))]
    private async Task RemoveUser()
    {
        if (SelectedUser is not { } sel) return;
        var noun = IsServer ? "tài khoản" : "người dùng";
        if (!_confirm($"Xóa {noun} {sel.Username}?")) return;
        await Run(() => Admin.RemoveUser(sel.Username), $"Đã xóa {noun} {sel.Username}");
        await RefreshUsersAsync();
    }

    /// <summary>Folder mode: a new password, with the role change (admin / user) it carries.</summary>
    [RelayCommand(CanExecute = nameof(CanFolderReset))]
    private async Task ResetPassword()
    {
        if (IsServer || SelectedUser is not { } sel) return;   // server: SaveUser keeps a Cán bộ đơn vị's role and unit
        Error = null; Status = null;
        if (!PasswordsMatch()) return;
        var role = NewRole;
        var pw = NewPassword;
        var roleChanged = (sel.RoleText == "Quản trị") != (role == UserRole.Admin);
        if (await Run(() => Admin.SaveUser(sel.Username, role == UserRole.Admin ? AccountRole.Admin : AccountRole.Centre, null, pw),
                roleChanged ? $"Đã đặt lại mật khẩu và đổi vai trò cho {sel.Username}" : $"Đã đặt lại mật khẩu cho {sel.Username}"))
            await RefreshUsersAsync();
        NewPassword = ""; NewPasswordConfirm = "";
    }

    // ---------- Settings ----------
    [ObservableProperty] private string _keywordsText = "";
    [ObservableProperty] private string _pathsText = "";
    [ObservableProperty] private bool _scanDesktops;
    [ObservableProperty] private bool _scanDownloads;
    [ObservableProperty] private bool _scanDataDrives;
    [ObservableProperty] private string _maxSecondsText = "60";
    [ObservableProperty] private string _signaturesText = "";

    private static string[] SplitLines(string text) =>
        text.Split('\n').Select(l => l.Trim()).ToArray();

    private static List<string> NonEmptyLines(string text) =>
        SplitLines(text).Where(l => l.Length > 0).ToList();

    private void LoadSettingsFromCatalog()
    {
        var c = _backend.Catalog;
        KeywordsText = string.Join("\n", c.KeywordScan.Keywords);
        var tokens = new[] { KeywordFileScanner.DesktopToken, KeywordFileScanner.DownloadsToken, KeywordFileScanner.DataDrivesToken };
        bool IsToken(string p) => tokens.Any(t => p.Trim().Equals(t, StringComparison.OrdinalIgnoreCase));
        ScanDesktops = c.KeywordScan.Paths.Any(p => p.Trim().Equals(tokens[0], StringComparison.OrdinalIgnoreCase));
        ScanDownloads = c.KeywordScan.Paths.Any(p => p.Trim().Equals(tokens[1], StringComparison.OrdinalIgnoreCase));
        ScanDataDrives = c.KeywordScan.Paths.Any(p => p.Trim().Equals(tokens[2], StringComparison.OrdinalIgnoreCase));
        PathsText = string.Join("\n", c.KeywordScan.Paths.Where(p => !IsToken(p)));
        MaxSecondsText = c.KeywordScan.MaxSeconds.ToString();
        SignaturesText = string.Join("\n", c.CrackSignatures.Select(s => $"{s.Kind}|{s.Pattern}"));
        DisableBitLocker = c.DisableBitLocker;
        DisableIpv6 = c.DisableIpv6;
        RequireSecureBoot = c.SecureBoot?.Require ?? false;
        SecureBootMessage = c.SecureBoot?.Message ?? Strings.SecureBootDefaultMessage;
    }

    [ObservableProperty] private bool _disableBitLocker;
    [ObservableProperty] private bool _disableIpv6;
    [ObservableProperty] private bool _requireSecureBoot;
    [ObservableProperty] private string _secureBootMessage = Strings.SecureBootDefaultMessage;

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task SaveSettings()
    {
        Error = null; Status = null;
        if (!int.TryParse(MaxSecondsText.Trim(), out var max) || max < 1 || max > 3600)
        {
            Error = "Số giây phải từ 1 đến 3600";
            return;
        }
        var sigs = new List<CrackSignature>();
        var lines = SplitLines(SignaturesText);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            var bar = lines[i].IndexOf('|');
            var kind = bar < 0 ? "" : lines[i][..bar].Trim();
            var pattern = bar < 0 ? "" : lines[i][(bar + 1)..].Trim();
            // "file" patterns are paths (e.g. %ProgramFiles%\KMSpico), not regexes.
            if (!SignatureKinds.Contains(kind) || pattern.Length == 0 || (kind != "file" && !IsValidRegex(pattern)))
            {
                Error = $"Dấu hiệu crack: dòng {i + 1} không hợp lệ";
                return;
            }
            sigs.Add(new CrackSignature(kind, pattern));
        }
        var paths = NonEmptyLines(PathsText);
        if (ScanDesktops) paths.Add(KeywordFileScanner.DesktopToken);
        if (ScanDownloads) paths.Add(KeywordFileScanner.DownloadsToken);
        if (ScanDataDrives) paths.Add(KeywordFileScanner.DataDrivesToken);
        var kw = new KeywordScanConfig(NonEmptyLines(KeywordsText), paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), max);
        var msg = SecureBootMessage?.Trim() is { Length: > 0 } t ? t : null;
        var sb = new SecureBootPolicy(RequireSecureBoot, msg);
        await Run(() => Admin.UpdateSettings(kw, sigs, DisableBitLocker, sb, DisableIpv6), "Đã lưu cấu hình");
    }

    private static bool IsValidRegex(string p)
    {
        try { _ = new Regex(p); return true; }
        catch (ArgumentException) { return false; }
    }

    // ---------- Logs ----------
    private List<LogEntry> _allLogs = new();
    public List<LogEntry> FilteredLogs { get; private set; } = new();
    public TickSet<LogRow> LogTicks { get; }
    public string ExportLogsLabel => LogTicks.TickedCount > 0 ? $"Xuất {LogTicks.TickedCount} dòng đã tích (CSV)…" : $"Xuất CSV ({LogGroupNames[LogGroup].ToLowerInvariant()})…";
    /// <summary>The group buttons of Nhật ký, in their order.</summary>
    private static readonly Dictionary<string, string> LogGroupNames = new()
    {
        ["all"] = "Tất cả", ["sw"] = "Phần mềm", ["scan"] = "Quét máy", ["dev"] = "Máy in, máy scan", ["err"] = "Lỗi chương trình", ["other"] = "Khác",
    };
    /// <summary>"Phần mềm 4": each group's line count under the other filters and "Chỉ dòng lỗi".</summary>
    public IReadOnlyDictionary<string, string> LogGroupLabels { get; private set; } = LogGroupNames.ToDictionary(g => g.Key, g => g.Value + " 0");
    [ObservableProperty] private string _logGroup = "all";
    [ObservableProperty] private bool _onlyFailedLogs;
    partial void OnLogGroupChanged(string value) => ApplyLogFilter();
    partial void OnOnlyFailedLogsChanged(bool value) => ApplyLogFilter();
    [RelayCommand] private void SetLogGroup(string group) => LogGroup = group;
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private string _userFilter = "";
    [ObservableProperty] private string _machineFilter = "";

    [ObservableProperty] private bool _isLoadingLogs;

    partial void OnFromDateChanged(DateTime? value) => ApplyLogFilter();
    partial void OnToDateChanged(DateTime? value) => ApplyLogFilter();
    partial void OnUserFilterChanged(string value) => ApplyLogFilter();
    partial void OnMachineFilterChanged(string value) => ApplyLogFilter();

    private int _loadSeq;

    /// <summary>
    /// Reads and decrypts the logs (vault + fallback) and rebuilds the scan history on a worker thread, so a large
    /// log folder never freezes the window. Feeds both the Log and the Lịch sử quét tab; a successful load clears Error.
    /// </summary>
    [RelayCommand]
    private async Task LoadLogsAsync()
    {
        var seq = ++_loadSeq;
        IsLoadingLogs = true;
        var errorAtStart = Error;
        List<LogEntry> logs;
        List<ScanHistoryItem> history;
        string? error = null;
        try
        {
            (logs, history) = await Task.Run(() =>
            {
                var all = _backend.ReadLogs(new LogQuery(Take: int.MaxValue)).ToList();
                return (all, ScanHistory.From(all));
            });
        }
        catch (Exception ex) { error = ErrorText.ForUser(ex); logs = new(); history = new(); }
        // Dữ liệu tổng, for the Đơn vị tab's machine counts (a server read, so off the UI thread too)
        var master = await Task.Run(() => { try { return _backend.ReadMaster(); } catch (Exception) { return new List<SystemMachine>(); } });
        if (seq != _loadSeq) return; // a newer load superseded this one
        _allLogs = logs;
        _history = history;
        _master = master;
        // Only touch Error if nothing else (e.g. an admin operation that ran meanwhile) changed it during the load.
        if (Error == errorAtStart) Error = error;
        IsLoadingLogs = false;
        ApplyFilters();
    }

    /// <summary>Re-applies both tabs' filters after a load; the history goes back to page 1.</summary>
    private void ApplyFilters()
    {
        ApplyLogFilter();
        ApplyHistoryFilterFromStart();
        ShowUnitCounts();
        RefreshDrivers();   // the install counts come from the same logs
        RefreshErrors();
    }

    // ---------- Dữ liệu tổng: read here only for the Đơn vị tab's machine counts ----------
    private List<SystemMachine> _master = new();
    private void ShowUnitCounts()
    {
        RefreshUnitRows(); OnPropertyChanged(nameof(UnitCountText)); OnPropertyChanged(nameof(UnitsMissingText));
    }

    private static bool InDateRange(DateTimeOffset ts, DateTime? from, DateTime? to)
    {
        var d = ts.ToLocalTime().Date;
        if (from is { } f && d < f.Date) return false;
        if (to is { } t && d > t.Date) return false;
        return true;
    }

    private static bool Matches(string? value, string filter) =>
        filter.Length == 0 || (value ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void ApplyLogFilter()
    {
        var u = UserFilter?.Trim() ?? "";
        var m = MachineFilter?.Trim() ?? "";
        var kept = _allLogs.Where(e => InDateRange(e.Ts, FromDate, ToDate) && Matches(e.Username, u) && Matches(e.Hostname, m)
                                       && (!OnlyFailedLogs || LogRow.KindOf(e.Status) == "bad")).ToList();
        var counts = kept.GroupBy(e => LogRow.GroupOf(e.Action)).ToDictionary(g => g.Key, g => g.Count());
        LogGroupLabels = LogGroupNames.ToDictionary(g => g.Key, g => $"{g.Value} {(g.Key == "all" ? kept.Count : counts.GetValueOrDefault(g.Key))}");
        OnPropertyChanged(nameof(LogGroupLabels));
        FilteredLogs = LogGroup == "all" ? kept : kept.Where(e => LogRow.GroupOf(e.Action) == LogGroup).ToList();
        OnPropertyChanged(nameof(FilteredLogs));
        LogTicks.Show(FilteredLogs.Select(e => new LogRow(e)));
        OnPropertyChanged(nameof(ExportLogsLabel));
    }

    // ---------- Scan history ----------
    private List<ScanHistoryItem> _history = new();
    private List<ScanHistoryItem> _filteredHistory = new();
    public List<ScanHistoryRow> HistoryPage => HistoryTicks.Rows;
    public TickSet<ScanHistoryRow> HistoryTicks { get; }
    public string ExportHistoryCsvLabel => HistoryTicks.TickedCount > 0 ? $"Xuất CSV {HistoryTicks.TickedCount} dòng đã tích" : "Xuất CSV";
    public string ExportHistoryTextLabel => HistoryTicks.TickedCount > 0 ? $"Xuất theo mẫu {HistoryTicks.TickedCount} dòng đã tích" : "Xuất theo mẫu";
    /// <summary>The ticked scans of this page, else every scan the filters keep (all pages).</summary>
    private List<ScanHistoryItem> HistoryToExport => HistoryTicks.TickedCount > 0 ? HistoryTicks.Ticked.Select(r => r.Item).ToList() : _filteredHistory;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NextPageCommand), nameof(PrevPageCommand))]
    private int _historyPageIndex;

    public int HistoryCount => _filteredHistory.Count;
    public int HistoryPageCount => Math.Max(1, (_filteredHistory.Count + HistoryPageSize - 1) / HistoryPageSize);
    public string PageText => $"Trang {HistoryPageIndex + 1}/{HistoryPageCount}";

    // The history tab has its own filters, independent of the Log tab's.
    [ObservableProperty] private string _historyMachineFilter = "";
    [ObservableProperty] private DateTime? _historyFrom;
    [ObservableProperty] private DateTime? _historyTo;

    partial void OnHistoryMachineFilterChanged(string value) => ApplyHistoryFilterFromStart();
    partial void OnHistoryFromChanged(DateTime? value) => ApplyHistoryFilterFromStart();
    partial void OnHistoryToChanged(DateTime? value) => ApplyHistoryFilterFromStart();

    /// <summary>Any filter change shows page 1 of the new result.</summary>
    private void ApplyHistoryFilterFromStart()
    {
        HistoryPageIndex = 0;
        var m = HistoryMachineFilter?.Trim() ?? "";
        _filteredHistory = _history.Where(h => InDateRange(h.Ts, HistoryFrom, HistoryTo) && (Matches(h.Hostname, m) || Matches(h.Report.Unit, m))).ToList();
        ShowHistoryPage();
    }

    private void ShowHistoryPage()
    {
        if (HistoryPageIndex >= HistoryPageCount) HistoryPageIndex = HistoryPageCount - 1;
        HistoryTicks.Show(_filteredHistory.Skip(HistoryPageIndex * HistoryPageSize).Take(HistoryPageSize).Select(h => new ScanHistoryRow(h)));
        foreach (var r in HistoryTicks.Rows) r.Stt += HistoryPageIndex * HistoryPageSize;   // numbered across pages
        OnPropertyChanged(nameof(HistoryPage));
        OnPropertyChanged(nameof(HistoryCount));
        OnPropertyChanged(nameof(HistoryPageCount));
        OnPropertyChanged(nameof(PageText));
        NextPageCommand.NotifyCanExecuteChanged();
        PrevPageCommand.NotifyCanExecuteChanged();
    }

    private bool CanNextPage() => HistoryPageIndex + 1 < HistoryPageCount;
    private bool CanPrevPage() => HistoryPageIndex > 0;

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    private void NextPage()
    {
        if (!CanNextPage()) return;
        HistoryPageIndex++;
        ShowHistoryPage();
    }

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    private void PrevPage()
    {
        if (!CanPrevPage()) return;
        HistoryPageIndex--;
        ShowHistoryPage();
    }

    private bool CanOpenScan(ScanHistoryItem? item) => _navigate != null && !IsBusy;

    /// <summary>Opens a past scan read-only in the normal report view; Back returns to this instance on the history tab.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenScan))]
    private void OpenScan(ScanHistoryItem? item)
    {
        if (item is null || _navigate is null) return;
        Error = null;
        var title = string.Create(CultureInfo.InvariantCulture,
            $"Lịch sử quét — {item.Hostname} — {item.Ts.ToLocalTime():dd/MM/yyyy HH:mm}");
        ScanReportViewModel report;
        try { report = ScanReportViewModel.ForReport(item.Report, title, () => _navigate(this)); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        SelectedTabIndex = HistoryTabIndex;
        _navigate(report);
    }

    [RelayCommand]
    private void ExportHistoryCsv()
    {
        var path = _pickSaveAs("lich-su-quet.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try
        {
            var rows = HistoryToExport;
            CsvExporter.ExportScans(rows, path);
            Status = $"Đã xuất {rows.Count} lần quét";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    /// <summary>The " | " template as a .txt file.</summary>
    [RelayCommand]
    private void ExportHistoryText()
    {
        var path = _pickSaveAs("lich-su-quet.txt");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try
        {
            var rows = HistoryToExport;
            ScanHistory.ExportText(rows, path);
            Status = $"Đã xuất {rows.Count} lần quét theo mẫu";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var path = _pickSavePath();
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try
        {
            // The ticked lines, else every line the filters show.
            var rows = LogTicks.TickedCount > 0 ? LogTicks.Ticked.Select(r => r.Entry).ToList() : FilteredLogs;
            CsvExporter.Export(rows, path);
            Status = $"Đã xuất {rows.Count} dòng log";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    // ---------- Đơn vị: the official unit list (Catalog.Units) ----------
    public IReadOnlyList<string> AllUnits => !_ready ? new List<string>() : _backend.Catalog.Units ?? new List<string>();
    public IReadOnlyList<UnitRow> UnitRows => UnitTicks.Rows;
    public TickSet<UnitRow> UnitTicks { get; }
    private void RefreshUnitRows()
    {
        var counts = _master.Where(m => !string.IsNullOrWhiteSpace(m.Unit)).GroupBy(m => m.Unit!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var most = Math.Max(1, AllUnits.Select(u => counts.GetValueOrDefault(u.Trim())).DefaultIfEmpty(0).Max());
        UnitTicks.Show(AllUnits
            .Where(u => UnitSearch.Trim().Length == 0 || u.Contains(UnitSearch.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select((u, i) => new UnitRow(i + 1, u, counts.GetValueOrDefault(u.Trim()), (double)counts.GetValueOrDefault(u.Trim()) / most)));
        OnPropertyChanged(nameof(UnitRows));   // the grid binds UnitRows, not UnitTicks.Rows
    }
    private void UnitsTicked()
    {
        OnPropertyChanged(nameof(ExportUnitsLabel)); OnPropertyChanged(nameof(DeleteUnitsLabel));
        OnPropertyChanged(nameof(HasTickedUnits)); OnPropertyChanged(nameof(TickedUnitsText));
        DeleteTickedUnitsCommand.NotifyCanExecuteChanged();
    }
    public bool HasTickedUnits => UnitTicks.TickedCount > 0;
    public string TickedUnitsText => $"Đã chọn {UnitTicks.TickedCount} đơn vị: {string.Join(", ", UnitTicks.Ticked.Select(r => r.Name))}";
    public string ExportUnitsLabel => UnitTicks.TickedCount > 0 ? $"Xuất {UnitTicks.TickedCount} đơn vị đã tích (CSV)…" : "Xuất danh sách (CSV)…";
    public string DeleteUnitsLabel => UnitTicks.TickedCount > 0 ? $"Xóa {UnitTicks.TickedCount} đơn vị đã tích" : "Xóa đơn vị đã tích";
    public string UnitCountText
    {
        get
        {
            var vi = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
            var noUnit = _master.Count(m => string.IsNullOrWhiteSpace(m.Unit));
            return string.Format(vi, "{0:N0} đơn vị · {1:N0} máy trong Dữ liệu tổng", AllUnits.Count, _master.Count)
                + (noUnit > 0 ? string.Format(vi, " · {0:N0} máy chưa có đơn vị", noUnit) : "");
        }
    }

    [ObservableProperty] private string _unitSearch = "";
    partial void OnUnitSearchChanged(string value) => RefreshUnitRows();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NewUnitPreview))] private string _newUnit = "";
    public string NewUnitPreview => Installer.Core.Platform.ComputerName.NormalizeUnit(NewUnit) is { Length: > 0 } u ? "Sẽ lưu là: " + u : "";

    /// <summary>Units used in Dữ liệu tổng that are not in the list (only when a list exists).</summary>
    public string? UnitsMissingText
    {
        get
        {
            if (AllUnits.Count == 0 || _masterDir is null) return null;
            var missing = _master.Select(m => m.Unit).Where(u => !string.IsNullOrWhiteSpace(u))
                .Where(u => UnitList.Match(AllUnits, u) is null).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u).ToList();
            return missing.Count == 0 ? null : $"⚠ Có trong Dữ liệu tổng nhưng chưa có trong danh sách: {string.Join(", ", missing)}";
        }
    }

    private async Task SaveUnits(List<string> units, string status)
    {
        var before = AllUnits.ToList();
        var ok = await RunOff(() => Admin.UpdateUnits(units), status);
        OnPropertyChanged(nameof(AllUnits)); RefreshUnitRows();
        OnPropertyChanged(nameof(UnitCountText)); OnPropertyChanged(nameof(UnitsMissingText));
        if (!ok || !IsServer) return;
        await RefreshUsersAsync();   // the "unit left the list" flags and the new units' accounts follow the new list
        var added = units.Except(before, StringComparer.OrdinalIgnoreCase).Select(UnitList.AccountName).ToList();
        var made = added.Where(a => Users.Any(u => SameName(u.Username, a))).ToList();
        if (added.Count == 0) return;
        Status += made.Count < added.Count ? NoUnitPassword : made.Count == 1 ? $" · tài khoản {made[0]}" : $" · {made.Count} tài khoản đơn vị";
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task AddUnit()
    {
        if (!CanMutate()) return;
        var u = Installer.Core.Platform.ComputerName.NormalizeUnit(NewUnit);
        if (u.Length == 0) { Error = "Nhập tên đơn vị"; return; }
        if (UnitList.Match(AllUnits, u) is { } have) { Error = $"Đơn vị {have} đã có trong danh sách"; return; }
        await SaveUnits(UnitList.Merge(AllUnits, new[] { u }), $"Đã thêm đơn vị {u}");
        if (Error is null) NewUnit = "";
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task ImportUnits()
    {
        if (!CanMutate() || _pickFile?.Invoke() is not { Length: > 0 } path) return;
        List<string> read;
        try { read = UnitList.ReadCsv(path); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        var merged = UnitList.Merge(AllUnits, read);
        await SaveUnits(merged, $"Đã nhập {read.Count} đơn vị ({merged.Count - AllUnits.Count} đơn vị mới)");
    }

    [RelayCommand]
    private void ExportUnits()
    {
        var path = _pickSaveAs("danh-sach-don-vi.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        var units = UnitTicks.TickedCount > 0 ? UnitTicks.Ticked.Select(r => r.Name).ToList() : AllUnits.ToList();
        try { UnitList.ExportCsv(path, units); Status = $"Đã xuất {units.Count} đơn vị"; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand]
    private async Task DeleteUnit(UnitRow? row)
    {
        if (row is null || !CanMutate()) return;
        if (!_confirm($"Xóa đơn vị {row.Name} khỏi danh sách?\nMáy và dữ liệu cũ của đơn vị này không bị xóa; lần đăng nhập sau máy thuộc đơn vị này sẽ phải chọn lại đơn vị.")) return;
        await SaveUnits(AllUnits.Where(u => u != row.Name).ToList(), $"Đã xóa đơn vị {row.Name}");
    }

    private bool CanDeleteTickedUnits() => UnitTicks.TickedCount > 0;
    [RelayCommand(CanExecute = nameof(CanDeleteTickedUnits))]
    private async Task DeleteTickedUnits()
    {
        if (!CanMutate()) return;
        var names = UnitTicks.Ticked.Select(r => r.Name).ToList();
        if (!_confirm($"Xóa {names.Count} đơn vị khỏi danh sách: {string.Join(", ", names)}?\nMáy và dữ liệu cũ của các đơn vị này không bị xóa; lần đăng nhập sau máy thuộc các đơn vị này sẽ phải chọn lại đơn vị.")) return;
        await SaveUnits(AllUnits.Except(names).ToList(), $"Đã xóa {names.Count} đơn vị");
    }
}

public sealed partial class UnitRow(int stt, string name, int count, double ratio = 0) : ObservableObject, ITickRow
{
    public string Name => name;
    public int Count => count;
    public string CountText => $"{count} máy";
    /// <summary>The small bar: this unit's machines against the unit with the most.</summary>
    public System.Windows.GridLength Fill => new(Math.Max(ratio, 0.0001), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength Rest => new(Math.Max(1 - ratio, 0.0001), System.Windows.GridUnitType.Star);
    [ObservableProperty] private int _stt = stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>"Tạo tài khoản cho các đơn vị": the shared initial password typed twice; the admin screen creates the accounts
/// once the dialog closes confirmed.</summary>
public sealed partial class CreateUnitAccountsViewModel(int toCreate, int kept) : DialogViewModel
{
    public string Title => "Tạo tài khoản cho các đơn vị";
    public string Summary { get; } = $"Sẽ tạo {toCreate} tài khoản · {kept} đơn vị đã có tài khoản được giữ nguyên.";
    /// <summary>The info band: the bold count, then the rest (Summary = both).</summary>
    public string SummaryCount { get; } = $"Sẽ tạo {toCreate} tài khoản";
    public string SummaryRest { get; } = $" · {kept} đơn vị đã có tài khoản được giữ nguyên.";
    /// <summary>With no account to create, the button only saves the password for the units added later.</summary>
    public string ConfirmText => toCreate > 0 ? "Tạo tài khoản" : "Lưu mật khẩu";
    // Set from the PasswordBoxes by the view (they cannot be bound).
    public string Password { get; set; } = "";
    public string PasswordAgain { get; set; } = "";
    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    /// <summary>"Tạo tài khoản".</summary>
    [RelayCommand]
    private void Confirm()
    {
        Error = Password.Length == 0 ? "Nhập mật khẩu ban đầu"
            : PasswordAgain.Length == 0 ? "Nhập lại mật khẩu"
            : Password != PasswordAgain ? "Mật khẩu nhập lại không khớp" : null;
        if (Error is null) Close?.Invoke(true);
    }
}
