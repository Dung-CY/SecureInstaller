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
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

/// <summary>Visible: shown on the users' install list (unticking hides it there, it stays in the vault).</summary>
public sealed record AdminPackageRow(string Name, string Version, string Id, string InstallerType, int DocCount, bool Visible = true,
    string OrderText = "");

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

/// <summary>Machine/Since: the account's live session ("—" when free); CanUnlock: open on another machine, so "Gỡ khóa" applies.</summary>
public sealed record AdminUserRow(string Username, string RoleText, string Machine = "—", string Since = "—", bool CanUnlock = false);

public sealed record AdminBundleRow(Bundle Bundle)
{
    public string Id => Bundle.Id;
    public string Name => Bundle.Name;
    public string Description => Bundle.Description ?? "";
    public int ItemCount => Bundle.Items?.Count ?? 0;
    public string ItemsText => string.Join(", ", (Bundle.Items ?? new()).Select(AdminViewModel.FormatItem));
}

/// <summary>One scan in the admin's history list; null-safe for reports written by older or damaged logs.</summary>
public sealed record ScanHistoryRow(ScanHistoryItem Item)
{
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

    private readonly VaultSession _session;
    private readonly string _logsDir;
    private readonly string _fallbackDir;
    private readonly Func<string?> _pickFolder;
    private readonly Func<string?> _pickSavePath;
    /// <summary>Save dialog with a suggested file name; the extension picks the file type.</summary>
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private readonly Action _onBack;
    private VaultAdmin? _admin;
    private readonly Func<string, byte[]?>? _iconFromExe;
    private readonly Action<object>? _navigate;
    private readonly Func<string?>? _pickFile;
    private readonly Func<IReadOnlyList<string>>? _pickFiles;
    private readonly Func<Installer.Core.Install.TempWorkspace> _workspaceFactory;
    private readonly string? _masterDir;
    private readonly MasterDb _db;

    /// <summary>Tab order in AdminView: Phần mềm, Bộ cài đặt, Người dùng, Cấu hình quét, Log, Lịch sử quét.</summary>
    public const int HistoryTabIndex = 5;
    public const int HistoryPageSize = 200;

    public AdminViewModel(VaultSession session, string logsDir, string fallbackDir, Func<string?> pickFolder,
        Func<string?> pickSavePath, Func<string, bool> confirm, Action onBack,
        Func<string, byte[]?>? iconFromExe = null, Action<object>? navigate = null,
        Func<string?>? pickFile = null, Func<IReadOnlyList<string>>? pickFiles = null,
        Func<Installer.Core.Install.TempWorkspace>? workspaceFactory = null, Func<string, string?>? pickSaveAs = null,
        string? masterDir = null)
    {
        _masterDir = masterDir;
        _db = MasterDb.For(session);
        _pickSaveAs = pickSaveAs ?? (_ => pickSavePath());
        _navigate = navigate; _pickFile = pickFile; _pickFiles = pickFiles;
        _workspaceFactory = workspaceFactory ?? (() => Installer.Core.Install.TempWorkspace.Create());
        if (!session.IsAdmin) throw new NotAdminException("Chỉ quản trị viên mới được vào khu vực này.");
        _session = session; _logsDir = logsDir; _fallbackDir = fallbackDir;
        _pickFolder = pickFolder; _pickSavePath = pickSavePath; _confirm = confirm; _onBack = onBack; _iconFromExe = iconFromExe;
        IsReadOnly = session.Store.IsReadOnly;
        VaultFingerprint = $"Mã kho: {VaultStore.Fingerprint(session.Store.Meta.SigningPublicKeyB64)}";

        RefreshPackages();
        RefreshBundles();
        RefreshUsers();
        _loadingGuest = true; GuestEnabled = session.Store.GuestEnabled; _loadingGuest = false;
        LoadSettingsFromCatalog();
        InitialLoad = LoadLogsAsync();
    }

    /// <summary>The first log/history load started by the constructor (runs off the UI thread; never faults).</summary>
    internal Task InitialLoad { get; }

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
        nameof(OpenScanCommand), nameof(ToggleVisibleCommand), nameof(ImportMachineListCommand))]
    [NotifyPropertyChangedFor(nameof(BusyMessage))]
    private bool _isBusy;

    public string? BusyMessage => IsBusy ? BusyText : null;

    private bool CanMutate() => !IsReadOnly && !IsBusy;
    private bool CanMutatePackage() => CanMutate() && SelectedPackage != null;
    private bool CanMutateUser() => CanMutate() && SelectedUser != null;
    private bool CanMutateBundle() => CanMutate() && SelectedBundle != null;

    private VaultAdmin Admin => _admin ??= new VaultAdmin(_session, _iconFromExe);

    /// <summary>Single funnel for every VaultAdmin call: maps exceptions to Error, success to Status.</summary>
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
    public List<AdminPackageRow> Packages { get; private set; } = new();
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(UpdatePackageCommand), nameof(RemovePackageCommand), nameof(EditPackageCommand))]
    private AdminPackageRow? _selectedPackage;
    [ObservableProperty] private bool _keepOld;

    private List<AdminPackageRow> _allPackages = new();
    /// <summary>Tab Phần mềm search: name or id containing the text, case and Vietnamese marks ignored.</summary>
    [ObservableProperty] private string _packageSearch = "";
    partial void OnPackageSearchChanged(string value) => FilterPackages();
    [RelayCommand] private void ClearPackageSearch() => PackageSearch = "";
    public string PackageCountText => Packages.Count == _allPackages.Count ? $"{_allPackages.Count} phần mềm" : $"{Packages.Count} / {_allPackages.Count} phần mềm";

    private void RefreshPackages()
    {
        _allPackages = _session.Catalog.Packages
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Version, StringComparer.Ordinal)
            .Select(p => new AdminPackageRow(p.Name, p.Version, p.Id, p.InstallerType.ToString().ToLowerInvariant(), p.Docs.Count, !p.Hidden,
                p.Order == InstallOrder.Normal ? "" : InstallQueue.Label(p.Order)))
            .ToList();
        FilterPackages();
        LoadPick(PickedItems());
    }

    private void FilterPackages()
    {
        static string Plain(string s) => s.Replace('đ', 'd').Replace('Đ', 'D');
        var q = Plain(PackageSearch.Trim());
        bool Has(string s) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(Plain(s), q,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
        Packages = q.Length == 0 ? _allPackages : _allPackages.Where(p => Has(p.Name) || Has(p.Id)).ToList();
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

    [RelayCommand(CanExecute = nameof(CanMutatePackage))]
    private async Task UpdatePackage()
    {
        if (SelectedPackage is not { } sel) return;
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

    /// <summary>The "Hiện" box: saves at once; the row is rebuilt from the catalog so a failed save shows the old state.</summary>
    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task ToggleVisible(AdminPackageRow? row)
    {
        if (row is null) return;
        var e = _session.Catalog.Packages.FirstOrDefault(p => p.Id == row.Id && p.Version == row.Version);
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
        OpenEditor(_session.Catalog.Packages.FirstOrDefault(p => p.Id == sel.Id && p.Version == sel.Version));
    }

    /// <summary>Navigates to the form; Cancel or a successful save returns to this instance on the Phần mềm tab.</summary>
    private void OpenEditor(PackageEntry? existing)
    {
        if (_navigate is null || _pickFile is null || _pickFiles is null) return;
        Error = null; Status = null;
        SelectedTabIndex = 0;
        PackageEditorViewModel? editor = null;
        editor = new PackageEditorViewModel(existing, _pickFile, _pickFiles,
            draft => SaveDraft(draft, existing?.Id, editor!.KeepOld), () => _navigate(this), pickFolder: _pickFolder,
            dataRoot: _masterDir is null ? null : Path.Combine(_masterDir, Installer.Core.Install.DataCopier.FolderName));
        _navigate(editor);
    }

    /// <summary>Builds a temporary source folder from the form and feeds it to the same VaultAdmin calls as the folder flow.
    /// Throws on failure so the editor stays open and shows the error.</summary>
    private async Task SaveDraft(PackageDraft draft, string? updateId, bool keepOld)
    {
        PackageEntry entry;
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
        finally { RefreshPackages(); }
        Error = null;
        Status = updateId is null ? $"Đã thêm phần mềm {entry.Name} {entry.Version}" : $"Đã cập nhật phần mềm {entry.Name} {entry.Version}";
        _navigate!(this);
    }

    // ---------- Bundles ----------
    public List<AdminBundleRow> Bundles { get; private set; } = new();
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveBundleCommand))]
    private AdminBundleRow? _selectedBundle;
    [ObservableProperty] private string _editId = "";
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editDescription = "";
    public ObservableCollection<BundlePickRow> PickRows { get; } = new();
    [ObservableProperty] private BundlePickRow? _selectedPickRow;

    internal static string FormatItem(BundleItem i) => i.Version is null ? i.PackageId : $"{i.PackageId}@{i.Version}";

    private void RefreshBundles()
    {
        Bundles = (_session.Catalog.Bundles ?? new())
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

    [RelayCommand]
    private void NewBundle()
    {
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
        var byId = _session.Catalog.Packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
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

    private void Renumber() { var n = 0; foreach (var r in PickRows) r.Order = r.IsSelected ? ++n : 0; }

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
    public List<AdminUserRow> Users { get; private set; } = new();
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveUserCommand), nameof(ResetPasswordCommand))]
    private AdminUserRow? _selectedUser;
    [ObservableProperty] private string _newUsername = "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private string _newPasswordConfirm = "";
    [ObservableProperty] private UserRole _newRole = UserRole.User;

    /// <summary>A selected row fills the form (name locked) so only the new password has to be typed.</summary>
    public bool IsEditingUser => SelectedUser is not null;
    public bool IsAddingUser => SelectedUser is null;
    public string UserFormTitle => SelectedUser is { } u ? "Đang sửa: " + u.Username : "Thêm người dùng mới";

    partial void OnSelectedUserChanged(AdminUserRow? value)
    {
        if (value is not null) { NewUsername = value.Username; NewRole = value.RoleText == "Quản trị" ? UserRole.Admin : UserRole.User; }
        NewPassword = ""; NewPasswordConfirm = "";
        OnPropertyChanged(nameof(IsEditingUser)); OnPropertyChanged(nameof(IsAddingUser)); OnPropertyChanged(nameof(UserFormTitle));
    }

    [RelayCommand]
    private void NewUserForm()
    {
        SelectedUser = null;
        NewUsername = ""; NewRole = UserRole.User; NewPassword = ""; NewPasswordConfirm = "";
    }

    private bool PasswordsMatch()
    {
        if (string.IsNullOrEmpty(NewPassword)) { Error = "Mật khẩu mới không được để trống"; return false; }
        if (NewPassword != NewPasswordConfirm) { Error = "Mật khẩu nhập lại không khớp"; return false; }
        return true;
    }

    public IReadOnlyList<RoleOption> Roles { get; } =
        new[] { new RoleOption(UserRole.User, "Người dùng"), new RoleOption(UserRole.Admin, "Quản trị") };

    private void RefreshUsers()
    {
        var now = DateTimeOffset.UtcNow;
        var live = new SessionLocks(_session.Store.Root).Active(now)
            .GroupBy(s => s.User, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // Admin status = holds a wrapped signing key; the Role field is never trusted.
        Users = _session.Store.Meta.Users.Select(u =>
        {
            var role = u.WrappedSigningKeyB64 != null ? "Quản trị" : "Người dùng";
            if (!live.TryGetValue(u.Username, out var s)) return new AdminUserRow(u.Username, role);
            var me = string.Equals(u.Username, _session.Username, StringComparison.OrdinalIgnoreCase);
            var since = s.Since.ToLocalTime();
            return new AdminUserRow(u.Username, role, me ? s.Machine + " (máy này)" : s.Machine,
                since.ToString(since.Date == DateTime.Today ? "HH:mm" : "dd/MM HH:mm"), CanUnlock: !me);
        }).ToList();
        SelectedUser = null;
        OnPropertyChanged(nameof(Users));
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == UsersTabIndex) RefreshUsers();   // sessions change while the admin screen is open
    }

    public const int UsersTabIndex = 2;

    [RelayCommand]
    private void UnlockSession(AdminUserRow? row)
    {
        if (row is not { CanUnlock: true }) return;
        if (!_confirm($"Gỡ khóa phiên của {row.Username} trên máy {row.Machine}? Máy đó sẽ không còn giữ tài khoản này.")) return;
        new SessionLocks(_session.Store.Root).ForceRelease(row.Username);
        RefreshUsers();
        Error = null; Status = $"Đã gỡ khóa phiên của {row.Username}";
    }

    // Guest mode switch. The flag guards the initial load so it does not write vault.meta.
    private bool _loadingGuest;
    [ObservableProperty] private bool _guestEnabled;

    partial void OnGuestEnabledChanged(bool value)
    {
        if (_loadingGuest) return;
        _ = SetGuestAsync(value);
    }

    private async Task SetGuestAsync(bool value)
    {
        if (await Run(() => Admin.SetGuest(value), value ? "Đã bật chế độ khách" : "Đã tắt chế độ khách")) return;
        _loadingGuest = true; GuestEnabled = !value; _loadingGuest = false;   // write failed: put the switch back
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task AddUser()
    {
        var name = NewUsername.Trim();
        Error = null; Status = null;
        if (!PasswordsMatch()) return;
        if (await Run(() => Admin.AddUser(name, NewPassword, NewRole), $"Đã thêm người dùng {name}"))
            NewUsername = "";
        NewPassword = ""; NewPasswordConfirm = "";
        RefreshUsers();
    }

    [RelayCommand(CanExecute = nameof(CanMutateUser))]
    private async Task RemoveUser()
    {
        if (SelectedUser is not { } sel) return;
        if (!_confirm($"Xóa người dùng {sel.Username}?")) return;
        await Run(() => Admin.RemoveUser(sel.Username), $"Đã xóa người dùng {sel.Username}");
        RefreshUsers();
    }

    [RelayCommand(CanExecute = nameof(CanMutateUser))]
    private async Task ResetPassword()
    {
        if (SelectedUser is not { } sel) return;
        Error = null; Status = null;
        if (!PasswordsMatch()) return;
        var role = NewRole;
        var roleChanged = (sel.RoleText == "Quản trị") != (role == UserRole.Admin);
        if (await Run(() => Admin.SetPassword(sel.Username, NewPassword, role),
                roleChanged ? $"Đã đặt lại mật khẩu và đổi vai trò cho {sel.Username}" : $"Đã đặt lại mật khẩu cho {sel.Username}"))
            RefreshUsers();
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
        var c = _session.Catalog;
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
            var id = _session.Store.Meta.VaultId;
            var vk = _session.VaultKey;
            (logs, history) = await Task.Run(() =>
            {
                var all = EncryptedLog.ReadAll(_logsDir, id, vk)
                    .Concat(EncryptedLog.ReadAll(_fallbackDir, id, vk))
                    .OrderByDescending(e => e.Ts).ToList();
                return (all, ScanHistory.From(all));
            });
        }
        catch (Exception ex) { error = ErrorText.ForUser(ex); logs = new(); history = new(); }
        if (seq != _loadSeq) return; // a newer load superseded this one
        _allLogs = logs;
        _history = history;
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
        BuildMachineReport();
    }

    // ---------- Danh sách máy: so sánh máy đã quét với "Dữ liệu tổng" ----------
    public const int MachineTabIndex = 6;
    public static readonly string[] StatusFilters = { "Tất cả trạng thái", "Có trên hệ thống", "Chưa đầy đủ thông tin", "Chưa có trong hệ thống" };
    public IReadOnlyList<string> StatusFilterOptions => StatusFilters;

    public List<CompareRow> MachineRows { get; private set; } = new();
    public int MachineTotal => MachineRows.Count;
    public int MasterCount { get; private set; }
    public string MachineCountText => $"Dữ liệu tổng: {MasterCount} máy · Đã quét: {MachineTotal}";
    public IReadOnlyList<string> UnitFilters { get; private set; } = new[] { "Tất cả đơn vị" };
    [ObservableProperty] private string _machineStatusFilter = StatusFilters[0];
    [ObservableProperty] private string _machineUnitFilter = "Tất cả đơn vị";

    string MasterPath => Path.Combine(_masterDir!, MasterStore.FileName);

    /// <summary>Set when Dữ liệu tổng failed its signature check (edited or swapped outside the program).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BackupText))]
    [NotifyCanExecuteChangedFor(nameof(RestoreMasterBackupCommand), nameof(ApprovePendingCommand))]
    private string? _masterError;
    public string? BackupText => MasterError is null ? null
        : _db.BackupInfo() is { } b ? $"Bản sao lưu gần nhất: {b.SavedAt.ToLocalTime():dd/MM/yyyy HH:mm} ({b.Count} máy)" : "Không có bản sao lưu hợp lệ.";
    private bool CanRestoreMaster() => MasterError != null && _db.BackupInfo() != null;

    [RelayCommand(CanExecute = nameof(CanRestoreMaster))]
    private void RestoreMasterBackup()
    {
        if (!_confirm("Khôi phục Dữ liệu tổng từ bản sao lưu gần nhất? Bản đang hỏng sẽ bị thay.")) return;
        try { _db.RestoreBackup(); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        BuildMachineReport();
        Status = "Đã khôi phục Dữ liệu tổng từ bản sao lưu";
    }
    string IgnoredPath => Path.Combine(_masterDir!, MasterStore.IgnoredFileName);
    string PendingPath => Path.Combine(_masterDir!, MasterStore.PendingFileName);
    private List<SystemMachine> _master = new();
    private List<PendingScan> _pendingScans = new();
    string RemovedPath => Path.Combine(_masterDir!, "danh-sach-bi-xoa.csv");

    private void BuildMachineReport()
    {
        if (_masterDir is null) return;
        List<SystemMachine> master;
        try
        {
            if (_db.MigrateFromCsv(MasterPath))
                Status = "Đã chuyển du-lieu-tong.csv vào Dữ liệu tổng mã hóa; file cũ đổi tên thành du-lieu-tong.csv.da-chuyen (xóa đi khi đã kiểm tra)";
            master = _db.Read();
            MasterError = null;
        }
        catch (MasterTamperedException ex) { MasterError = ex.Message; master = new(); }
        catch (Exception ex) { MasterError = ErrorText.ForUser(ex); master = new(); }
        // Dữ liệu tổng is only read here: new machines, unit moves and anything a scan adds wait in Chờ duyệt.
        var res = MachineSystemCompare.Run(master, _history);
        MasterCount = res.Master.Count;
        _master = res.Master.ToList();
        var ignored = MasterStore.ReadIgnored(IgnoredPath);
        _pendingScans = res.New.Where(n => !MasterStore.IsIgnored(ignored, n.Machine.Ids, n.Ts)).ToList();
        RebuildPending();
        OnPropertyChanged(nameof(UnitRows)); OnPropertyChanged(nameof(UnitCountText));
        MachineRows = res.Report.ToList();
        UnitFilters = new[] { "Tất cả đơn vị" }.Concat(
            MachineRows.Select(r => r.Unit).OfType<string>().Where(u => u.Length > 0).Distinct().OrderBy(u => u)).ToList();
        OnPropertyChanged(nameof(MachineRows));
        OnPropertyChanged(nameof(MachineTotal));
        OnPropertyChanged(nameof(MachineCountText));
        OnPropertyChanged(nameof(UnitFilters));
    }

    /// <summary>Rows kept by the export filters (status + unit).</summary>
    private IEnumerable<CompareRow> FilteredMachineRows()
    {
        var status = Array.IndexOf(StatusFilters, MachineStatusFilter) switch
        {
            1 => (SystemStatus?)SystemStatus.OnSystem, 2 => SystemStatus.IncompleteInfo, 3 => SystemStatus.NotOnSystem, _ => null,
        };
        return MachineRows.Where(r => (status is null || r.Status == status)
            && (MachineUnitFilter == "Tất cả đơn vị" || string.Equals(r.Unit, MachineUnitFilter, StringComparison.OrdinalIgnoreCase)));
    }

    [RelayCommand]
    private void ImportMachineList()
    {
        if (_masterDir is null || _pickFile?.Invoke() is not { Length: > 0 } path) return;
        Error = null; Status = null;
        try
        {
            MasterStore.RequireReadable(path);
            // Units follow the app's spelling and, when an official list exists, the list's spelling ("ketoan" -> "KeToan").
            var read = MasterStore.Read(path, out var blank).Select(m => string.IsNullOrWhiteSpace(m.Unit) ? m
                : m with { Unit = UnitList.Match(AllUnits, m.Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(m.Unit) }).ToList();
            // The same machine twice in the file: keep the row with more identifiers, filling its blanks from the other.
            static int Filled(SystemMachine m) { var p = MachineIds.Parse(m.Ids); return new[] { p.Serial, p.Mac, p.Disk }.Count(x => x.Length > 0); }
            var imported = new List<SystemMachine>();
            var dupes = 0;
            foreach (var m in read)
            {
                var i = imported.FindIndex(x => MachineSystemCompare.Compatible(x.Ids, m.Ids));
                if (i < 0) { imported.Add(m); continue; }
                dupes++;
                var (keep, other) = Filled(m) > Filled(imported[i]) ? (m, imported[i]) : (imported[i], m);
                imported[i] = keep with { Unit = string.IsNullOrWhiteSpace(keep.Unit) ? other.Unit : keep.Unit, Hostname = keep.Hostname ?? other.Hostname };
            }
            var master = _db.Read();
            // A unit outside the list holds the machine back for review; the rest goes straight into Dữ liệu tổng.
            bool Held(SystemMachine m) => AllUnits.Count > 0 && !string.IsNullOrWhiteSpace(m.Unit) && UnitList.Match(AllUnits, m.Unit) is null;
            int added = 0, existing = 0;
            var held = new List<SystemMachine>();
            foreach (var im in imported)
            {
                // Already in Dữ liệu tổng (often from a scan, with more detail): keep what is there.
                if (master.Any(m => MachineSystemCompare.Compatible(m.Ids, im.Ids))) { existing++; continue; }
                if (Held(im)) { if (!held.Any(h => MachineSystemCompare.Compatible(h.Ids, im.Ids))) held.Add(im); continue; }
                master.Add(im); added++;
            }
            _db.Save(master);
            if (held.Count > 0) MasterStore.AddPending(PendingPath, held.Select(h => new PendingEntry(DateTimeOffset.Now, "Nhập file", h)));
            BuildMachineReport();
            Status = $"Đọc {read.Count + blank} dòng: {added} máy mới vào Dữ liệu tổng"
                + (existing > 0 ? $"; {existing} máy đã có trong Dữ liệu tổng nên giữ dữ liệu cũ" : "")
                + (held.Count > 0 ? $"; {held.Count} máy chờ duyệt đơn vị" : "")
                + (dupes > 0 ? $"; {dupes} dòng trùng máy trong file (giữ dòng đầy đủ hơn)" : "")
                + (blank > 0 ? $"; {blank} dòng trống Thông tin máy tính (bỏ qua)" : "");
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    // ---------- Chờ duyệt: machines not in Dữ liệu tổng yet (new scans + imported rows with an unknown unit) ----------
    public ObservableCollection<PendingMachineRow> PendingImport { get; } = new();
    public bool HasPending => PendingImport.Count > 0;
    public string PendingHeader => $"⚠ Chờ duyệt: {PendingImport.Count} máy (máy mới, chuyển đơn vị hoặc bổ sung thông tin) — kiểm tra, sửa đơn vị rồi duyệt";
    private List<PendingMachineRow> Ticked => PendingImport.Where(r => r.IsChecked).ToList();
    private bool _bulkTick;
    /// <summary>Header box of Chờ duyệt: ticks or clears every row (null = some ticked).</summary>
    public bool? AllPendingChecked
    {
        get => PendingImport.Count == 0 || PendingImport.All(r => !r.IsChecked) ? false : PendingImport.All(r => r.IsChecked) ? true : null;
        set
        {
            _bulkTick = true;
            foreach (var r in PendingImport) r.IsChecked = value == true;
            _bulkTick = false;
            RefreshPending();
        }
    }
    public string PendingRemainingText
    {
        get
        {
            var ticked = Ticked;
            if (ticked.Count == 0) return "Tích chọn máy cần duyệt";
            var bad = ticked.Where(r => !r.IsOk).ToList();
            if (bad.Count == 0) return "✓ Các máy đã tích đều có đơn vị trong danh sách";
            var names = bad.Select(r => Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit) is { Length: > 0 } u ? u : "(trống)")
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u);
            return $"Còn {bad.Count} máy đã tích chưa có đơn vị hợp lệ: {string.Join(", ", names)}";
        }
    }
    public string ApprovePendingLabel => $"Đưa {Ticked.Count} máy đã tích vào Dữ liệu tổng";

    private List<string> PendingUnknownUnits() => PendingImport.Where(r => !r.IsOk)
        .Select(r => Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit)).Where(u => u.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u).ToList();

    /// <summary>New scans first, then held imports; a row the admin already edited keeps its unit and tick.</summary>
    private void RebuildPending()
    {
        var old = PendingImport.ToList();
        PendingImport.Clear();
        void Add(SystemMachine m, string source, DateTimeOffset? ts, bool fromScan)
        {
            var prev = old.FirstOrDefault(o => MachineSystemCompare.Compatible(o.Ids, m.Ids));
            var row = new PendingMachineRow(PendingImport.Count + 1, source, prev?.Unit ?? m.Unit ?? "", m.Hostname, m.Maker, m.Ids, ts, fromScan, this);
            if (prev != null) row.IsChecked = prev.IsChecked;
            PendingImport.Add(row);
        }
        static string Source(string head, string? change) => change is null ? head : head + ": " + change;
        foreach (var p in _pendingScans)
            Add(p.Machine, p.FromUnit is { } from ? Source("Chuyển từ " + from, p.Change) : p.Change is { } c ? "Bổ sung từ quét: " + c
                : p.Note is { } n ? "Quét (" + n + ")" : "Quét", p.Ts, true);
        var queued = new List<PendingEntry>();
        try { queued = MasterStore.ReadPending(PendingPath); } catch (Exception) { }
        foreach (var e in queued)
        {
            if (_pendingScans.Any(p => MachineSystemCompare.Compatible(p.Machine.Ids, e.Machine.Ids))) continue;
            // A machine already in Dữ liệu tổng stays only while it still adds something (e.g. a login's proposal).
            var row = _master.FirstOrDefault(m => MachineSystemCompare.Compatible(m.Ids, e.Machine.Ids));
            DateTimeOffset? at = e.At == default ? null : e.At;
            if (row is null) Add(e.Machine, e.Source, at, false);
            else if (MachineSystemCompare.Merge(row, e.Machine).Change is { } change) Add(e.Machine, Source(e.Source, change), at, false);
        }
        RefreshPending();
    }

    internal void RefreshPending()
    {
        if (_bulkTick) return;
        OnPropertyChanged(nameof(AllPendingChecked));
        foreach (var r in PendingImport) r.Recheck();
        OnPropertyChanged(nameof(HasPending)); OnPropertyChanged(nameof(PendingHeader));
        OnPropertyChanged(nameof(PendingRemainingText)); OnPropertyChanged(nameof(ApprovePendingLabel));
        ApprovePendingCommand.NotifyCanExecuteChanged(); AddPendingUnitsCommand.NotifyCanExecuteChanged();
        DiscardPendingCommand.NotifyCanExecuteChanged();
    }

    private bool CanApprovePending() => MasterError is null && Ticked is { Count: > 0 } t && t.All(r => r.IsOk);
    private bool CanDiscardPending() => Ticked.Count > 0;
    private bool CanAddPendingUnits() => PendingImport.Any(r => !r.IsOk && Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit).Length > 0);

    [RelayCommand(CanExecute = nameof(CanAddPendingUnits))]
    private void AddPendingUnits()
    {
        if (!CanMutate()) return;
        var add = PendingUnknownUnits();
        SaveUnits(UnitList.Merge(AllUnits, add), $"Đã thêm {add.Count} đơn vị vào danh sách đơn vị");
        RefreshPending();
    }

    /// <summary>Drops the ticked rows: a scanned machine stays hidden until it is scanned again; an imported row is forgotten.</summary>
    [RelayCommand(CanExecute = nameof(CanDiscardPending))]
    private void DiscardPending()
    {
        if (_masterDir is null) return;
        var ticked = Ticked;
        if (!_confirm($"Bỏ {ticked.Count} máy khỏi danh sách chờ duyệt? Máy quét sẽ hiện lại khi được quét lần sau.")) return;
        MasterStore.AppendIgnored(IgnoredPath, ticked.Where(r => r.FromScan).Select(r => r.Ids), DateTimeOffset.Now);
        try { MasterStore.RemovePending(PendingPath, ticked.Where(r => !r.FromScan).Select(r => r.Ids)); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        BuildMachineReport();
        Status = $"Đã bỏ {ticked.Count} máy khỏi danh sách chờ";
    }

    /// <summary>Every ticked row has a listed unit: write them into Dữ liệu tổng with the list's spelling.</summary>
    [RelayCommand(CanExecute = nameof(CanApprovePending))]
    private void ApprovePending()
    {
        if (_masterDir is null) return;
        Error = null; Status = null;
        var ticked = Ticked;
        List<SystemMachine> master;
        try { master = _db.Read(); } catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        var removed = new List<SystemMachine>();
        int added = 0, moved = 0, updated = 0;
        foreach (var r in ticked)
        {
            var unit = UnitList.Match(AllUnits, r.Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit);
            var i = master.FindIndex(m => MachineSystemCompare.Compatible(m.Ids, r.Ids));
            if (i < 0) { master.Add(new SystemMachine(unit.Length > 0 ? unit : null, r.Hostname, r.Ids, r.Maker)); added++; continue; }
            // A unit move and/or what a scan or login adds (the pending row already holds the merged identifiers).
            var old = master[i];
            var now = new SystemMachine(unit.Length > 0 ? unit : old.Unit, r.Hostname ?? old.Hostname, r.Ids, r.Maker ?? old.Maker);
            if (now == old) continue;
            removed.Add(old);                                     // the old row goes to danh-sach-bi-xoa.csv
            master[i] = now;
            if (!string.Equals(old.Unit, now.Unit, StringComparison.OrdinalIgnoreCase)) moved++; else updated++;
        }
        try { _db.Save(master); } catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        MasterStore.AppendRemoved(RemovedPath, removed);
        try { MasterStore.RemovePending(PendingPath, ticked.Where(r => !r.FromScan).Select(r => r.Ids)); } catch (Exception) { }
        BuildMachineReport();
        Status = $"Đã đưa {added} máy vào Dữ liệu tổng" + (moved > 0 ? $", chuyển đơn vị {moved} máy" : "") + (updated > 0 ? $", bổ sung thông tin {updated} máy" : "");
    }

    /// <summary>The Chờ duyệt list as it stands (every row, ticked or not), for checking outside the app.</summary>
    [RelayCommand]
    private void ExportPending()
    {
        var path = _pickSaveAs("danh-sach-cho-duyet.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Nguồn", "Đơn vị", "Kiểm tra", "Tên máy", "Hãng", "Thông tin máy tính", "Thời gian" },
                PendingImport.Select(r => new string?[] { r.Stt.ToString(), r.Source, r.Unit, r.CheckText, r.Hostname, r.Maker, r.Ids, r.ScannedText }));
            Status = $"Đã xuất {PendingImport.Count} máy chờ duyệt";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand]
    private void ExportMachineReport()
    {
        var path = _pickSaveAs("bao-cao-so-sanh.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try { var rows = FilteredMachineRows().ToList(); CsvExporter.ExportMachineReport(rows, path); Status = $"Đã xuất {rows.Count} dòng"; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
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
        FilteredLogs = _allLogs.Where(e => InDateRange(e.Ts, FromDate, ToDate) && Matches(e.Username, u) && Matches(e.Hostname, m)).ToList();
        OnPropertyChanged(nameof(FilteredLogs));
    }

    // ---------- Scan history ----------
    private List<ScanHistoryItem> _history = new();
    private List<ScanHistoryItem> _filteredHistory = new();
    public List<ScanHistoryRow> HistoryPage { get; private set; } = new();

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
        HistoryPage = _filteredHistory.Skip(HistoryPageIndex * HistoryPageSize).Take(HistoryPageSize)
            .Select(h => new ScanHistoryRow(h)).ToList();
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
            CsvExporter.ExportScans(_filteredHistory, path);
            Status = $"Đã xuất {_filteredHistory.Count} lần quét";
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
            ScanHistory.ExportText(_filteredHistory, path);
            Status = $"Đã xuất {_filteredHistory.Count} lần quét theo mẫu";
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
            CsvExporter.Export(FilteredLogs, path);
            Status = $"Đã xuất {FilteredLogs.Count} dòng log";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    // ---------- Đơn vị: the official unit list (Catalog.Units) ----------
    public IReadOnlyList<string> AllUnits => _session.Catalog.Units ?? new List<string>();
    public IReadOnlyList<UnitRow> UnitRows => AllUnits
        .Where(u => UnitSearch.Trim().Length == 0 || u.Contains(UnitSearch.Trim(), StringComparison.OrdinalIgnoreCase))
        .Select((u, i) => new UnitRow(i + 1, u, _master.Count(m => string.Equals(m.Unit, u, StringComparison.OrdinalIgnoreCase)))).ToList();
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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UnitRows))] private string _unitSearch = "";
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

    private void SaveUnits(List<string> units, string status)
    {
        Error = null; Status = null;
        try { Admin.UpdateUnits(units); Status = status; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
        OnPropertyChanged(nameof(AllUnits)); OnPropertyChanged(nameof(UnitRows));
        OnPropertyChanged(nameof(UnitCountText)); OnPropertyChanged(nameof(UnitsMissingText));
    }

    [RelayCommand]
    private void AddUnit()
    {
        if (!CanMutate()) return;
        var u = Installer.Core.Platform.ComputerName.NormalizeUnit(NewUnit);
        if (u.Length == 0) { Error = "Nhập tên đơn vị"; return; }
        if (UnitList.Match(AllUnits, u) is { } have) { Error = $"Đơn vị {have} đã có trong danh sách"; return; }
        SaveUnits(UnitList.Merge(AllUnits, new[] { u }), $"Đã thêm đơn vị {u}");
        if (Error is null) NewUnit = "";
    }

    [RelayCommand]
    private void ImportUnits()
    {
        if (!CanMutate() || _pickFile?.Invoke() is not { Length: > 0 } path) return;
        List<string> read;
        try { read = UnitList.ReadCsv(path); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        var merged = UnitList.Merge(AllUnits, read);
        SaveUnits(merged, $"Đã nhập {read.Count} đơn vị ({merged.Count - AllUnits.Count} đơn vị mới)");
    }

    [RelayCommand]
    private void ExportUnits()
    {
        var path = _pickSaveAs("danh-sach-don-vi.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try { UnitList.ExportCsv(path, AllUnits); Status = $"Đã xuất {AllUnits.Count} đơn vị"; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand]
    private void DeleteUnit(UnitRow? row)
    {
        if (row is null || !CanMutate()) return;
        if (!_confirm($"Xóa đơn vị {row.Name} khỏi danh sách?\nMáy và dữ liệu cũ của đơn vị này không bị xóa; lần đăng nhập sau máy thuộc đơn vị này sẽ phải chọn lại đơn vị.")) return;
        SaveUnits(AllUnits.Where(u => u != row.Name).ToList(), $"Đã xóa đơn vị {row.Name}");
    }
}

public sealed record UnitRow(int Stt, string Name, int Count);

/// <summary>An imported machine held back because its unit is not in the list; the unit is edited in place.</summary>
public sealed partial class PendingMachineRow : ObservableObject
{
    private readonly AdminViewModel _owner;
    public PendingMachineRow(int stt, string source, string unit, string? hostname, string? maker, string ids, DateTimeOffset? scannedAt,
        bool fromScan, AdminViewModel owner)
    {
        Stt = stt; Source = source; _unit = unit; Hostname = hostname; Maker = maker; Ids = ids; FromScan = fromScan; _owner = owner;
        ScannedText = scannedAt?.ToLocalTime().ToString("dd/MM HH:mm");
    }
    public int Stt { get; }
    /// <summary>"Quét" (new scanned machine), "Chuyển từ X" (scanned under another unit), "Nhập file" or "Sổ sửa chữa".</summary>
    public string Source { get; }
    /// <summary>Comes from the scan history (dropping hides it until the next scan) rather than from may-cho-duyet.csv.</summary>
    public bool FromScan { get; }
    public string? Hostname { get; }
    public string? Maker { get; }
    public string Ids { get; }
    public string? ScannedText { get; }
    [ObservableProperty] private bool _isChecked = true;
    partial void OnIsCheckedChanged(bool value) => _owner.RefreshPending();
    [ObservableProperty] private string _unit;
    partial void OnUnitChanged(string value) => _owner.RefreshPending();
    /// <summary>Unit in the list; with no list at all, any non-empty unit (an empty list disables the check).</summary>
    public bool IsOk => _owner.AllUnits.Count == 0 ? Installer.Core.Platform.ComputerName.NormalizeUnit(Unit).Length > 0
        : UnitList.Match(_owner.AllUnits, Unit) is not null;
    public string CheckText => !IsOk ? (Installer.Core.Platform.ComputerName.NormalizeUnit(Unit).Length == 0 ? "⚠ trống" : "⚠ chưa có")
        : "✓ " + (UnitList.Match(_owner.AllUnits, Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(Unit));
    internal void Recheck() { OnPropertyChanged(nameof(IsOk)); OnPropertyChanged(nameof(CheckText)); }
}
