using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

public enum ListTab { All, Bundles, Remove }

public partial class PackageListViewModel : ObservableObject
{
    public const string InstallQueueTitle = "Cài đặt";
    public const string UninstallQueueTitle = "Gỡ cài đặt";

    private readonly Catalog _catalog;
    internal Catalog Catalog => _catalog;
    private readonly ScanReport _scan;
    private readonly Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> _install;
    private readonly Func<PackageEntry, IReadOnlyList<InstalledApp>, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> _uninstall;
    private readonly Func<PackageEntry, IReadOnlyList<InstalledApp>> _findInstalled;
    private readonly Func<IReadOnlyList<InstalledApp>> _listPrograms;
    private readonly Func<InstalledApp, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> _removeProgram;
    private readonly Func<PackageEntry, string, CancellationToken, Task<string>> _extractDoc;
    private readonly Func<string, bool> _confirm;
    private readonly Action<string> _openFile;
    private readonly Action<object> _navigate;

    public PackageListViewModel(Catalog catalog, ScanReport scan,
        Func<PackageEntry, IReadOnlyList<InstalledApp>> findInstalled,
        Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> install,
        Func<PackageEntry, string, CancellationToken, Task<string>> extractDoc,
        Func<string, bool> confirm, Action<string> openFile, Action<object> navigate,
        Func<PackageEntry, IReadOnlyList<InstalledApp>, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> uninstall,
        Func<IReadOnlyList<InstalledApp>> listPrograms,
        Func<InstalledApp, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> removeProgram,
        Action? openAdmin = null, string? machineText = null, Action? rescan = null, Action? openRepair = null, string? username = null, Action? changePassword = null,
        Action? openMachines = null, Action? openApproval = null)
    {
        CanOpenMachines = openMachines != null;
        OpenMachinesCommand = new RelayCommand(() => openMachines?.Invoke());
        OpenApprovalCommand = new RelayCommand(() => openApproval?.Invoke());
        MachineText = machineText;
        CanRescan = rescan != null;
        RescanCommand = new RelayCommand(() => rescan?.Invoke(), () => !IsLocked);
        CanOpenAdmin = openAdmin != null;
        OpenAdminCommand = new RelayCommand(() => openAdmin?.Invoke(), () => !IsLocked);   // never edit packages mid-install
        CanOpenRepair = openRepair != null;
        AccountText = username is null ? null : "Tài khoản: " + username;
        Username = username;
        CanChangePassword = changePassword != null;
        ChangePasswordCommand = new RelayCommand(() => changePassword?.Invoke());
        OpenRepairCommand = new RelayCommand(() => openRepair?.Invoke());
        _catalog = catalog; _scan = scan; _install = install; _uninstall = uninstall; _extractDoc = extractDoc; _confirm = confirm;
        _findInstalled = findInstalled; _listPrograms = listPrograms; _removeProgram = removeProgram;
        _openFile = openFile; _navigate = navigate;
        // Packages the admin hid never reach the main screen.
        var sorted = catalog.Packages.Where(p => !p.Hidden)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Version, ByVersionDesc);
        foreach (var p in sorted) Rows.Add(new PackageRowViewModel(p, scan, findInstalled, this));
        Bundles = catalog.Bundles ?? new();
        BundleCards = Bundles.Select(b => new BundleCardViewModel(b, this)).ToList();
        ApplyFilter();
    }

    private static readonly Comparer<string> ByVersionDesc = Comparer<string>.Create((a, b) => VersionComparer.Compare(b, a) ?? string.CompareOrdinal(b, a));

    // ---------- Filter, counts and sort ----------

    /// <summary>0 = Chưa cài, 1 = Cần cập nhật, 2 = Đã cài (Equal, Newer, Incomparable).</summary>
    private static int Group(PackageRowViewModel r) => r.Status switch
    {
        VersionStatus.NotInstalled => 0,
        VersionStatus.Older => 1,
        _ => 2,
    };

    /// <summary>What the list shows: filtered, with not-installed and outdated software first.</summary>
    public ObservableCollection<PackageRowViewModel> VisibleRows { get; } = new();

    [ObservableProperty] private bool _filterAll = true;
    [ObservableProperty] private bool _filterNotInstalled;
    [ObservableProperty] private bool _filterOlder;
    [ObservableProperty] private bool _filterInstalled;
    private bool _syncingFilter;
    /// <summary>Name search on the list; case and Vietnamese marks do not matter ("phan mem" finds "Phần mềm").</summary>
    [ObservableProperty] private string _searchText = "";
    partial void OnSearchTextChanged(string value) => ApplyFilter();
    [RelayCommand] private void ClearSearch() => SearchText = "";

    public int CountAll => Rows.Count;
    public int CountNotInstalled => Rows.Count(r => Group(r) == 0);
    public int CountOlder => Rows.Count(r => Group(r) == 1);
    public int CountInstalled => Rows.Count(r => Group(r) == 2);

    partial void OnFilterAllChanged(bool value) => SyncFilter(all: true);
    partial void OnFilterNotInstalledChanged(bool value) => SyncFilter(all: false);
    partial void OnFilterOlderChanged(bool value) => SyncFilter(all: false);
    partial void OnFilterInstalledChanged(bool value) => SyncFilter(all: false);

    /// <summary>"Toàn bộ" clears the specific boxes; a specific box clears "Toàn bộ"; no box at all means "Toàn bộ".</summary>
    private void SyncFilter(bool all)
    {
        if (_syncingFilter) return;
        _syncingFilter = true;
        try
        {
            if (all && FilterAll) FilterNotInstalled = FilterOlder = FilterInstalled = false;
            else FilterAll = !(FilterNotInstalled || FilterOlder || FilterInstalled);
        }
        finally { _syncingFilter = false; }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = (SearchText ?? "").Trim();
        bool Found(PackageRowViewModel r) => q.Length == 0 || System.Globalization.CultureInfo.InvariantCulture.CompareInfo
            .IndexOf(r.Name.Replace('đ', 'd').Replace('Đ', 'D'), q.Replace('đ', 'd').Replace('Đ', 'D'),
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;
        bool Shown(PackageRowViewModel r) => Found(r) && (FilterAll || Group(r) switch
        {
            0 => FilterNotInstalled,
            1 => FilterOlder,
            _ => FilterInstalled,
        });
        // OrderBy is stable, so the name/version order of Rows is kept inside each group.
        var list = Rows.Where(Shown).OrderBy(r => Group(r) <= 1 ? 0 : 1).ToList();
        VisibleRows.Clear();
        var n = 0;
        foreach (var r in list) { r.Stt = ++n; VisibleRows.Add(r); }
        OnPropertyChanged(nameof(CountAll));
        OnPropertyChanged(nameof(CountNotInstalled));
        OnPropertyChanged(nameof(CountOlder));
        OnPropertyChanged(nameof(CountInstalled));
        OnPropertyChanged(nameof(AllInstallableSelected));
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(HasUpdates));
        OnPropertyChanged(nameof(UpdateAllLabel));
        OnPropertyChanged(nameof(DocsWidth));
        UpdateAllCommand.NotifyCanExecuteChanged();
    }

    // ---------- Side panel and header ----------
    public string? Username { get; }
    public bool IsGuest => Username is null;
    public string AccountName => Username ?? "Khách";
    public string AccountInitial => AccountName[..1].ToUpperInvariant();
    /// <summary>Server mode: the account's role name, set by the app; folder mode leaves it null.</summary>
    public string? ServerRoleText { get; set; }
    public string RoleText => Username is null ? "Chưa đăng nhập" : ServerRoleText ?? (CanOpenAdmin ? "Quản trị" : "Tài khoản thường");
    public string HostName => _scan.Hardware.Hostname;
    /// <summary>The name after a rename that waits for a restart, shown under the host name; set by the app.</summary>
    public string? PendingName { get; set; }
    public string UnitText => _scan.Unit is { Length: > 0 } u ? u : "Chưa chọn đơn vị";
    public string MachineDetail => MachineSystemCompare.Maker(_scan.Hardware.Manufacturer, _scan.Hardware.Model) is { } m ? $"{UnitText}, {m}" : UnitText;
    public string Greeting => (Username is null ? "Máy" : $"Chào {Username}, máy") + (CountNotInstalled + CountOlder > 0
        ? $" này còn thiếu {CountNotInstalled} phần mềm" + (CountOlder > 0 ? $" và {CountOlder} cần cập nhật" : "")
        : " này đã có đủ phần mềm");
    // ---------- "Cập nhật tất cả": every allowed package that has a newer version in the vault ----------
    private IEnumerable<PackageRowViewModel> Updatable => Rows.Where(r => r.Allowed && r.Status == VersionStatus.Older);
    public bool HasUpdates => Updatable.Any();

    /// <summary>The "Tài liệu" column only takes room when some package has a guide.</summary>
    public System.Windows.GridLength DocsWidth => new(Rows.Any(r => r.HasDocs) ? 140 : 0);
    public string UpdateAllLabel => $"Cập nhật tất cả ({Updatable.Count()})";
    private bool CanUpdateAll() => HasUpdates && !IsLocked;
    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private void UpdateAll() => StartInstall(Updatable.ToList());

    /// <summary>Tabs "Tất cả phần mềm", "Bộ cài đặt", "Gỡ".</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAll), nameof(ShowBundles), nameof(ShowRemove))] private ListTab _tab;
    public bool ShowAll => Tab == ListTab.All;
    public bool ShowBundles => Tab == ListTab.Bundles;
    public bool ShowRemove => Tab == ListTab.Remove;
    [RelayCommand] private void ShowAllTab() => Tab = ListTab.All;
    [RelayCommand] private void ShowBundlesTab() => Tab = ListTab.Bundles;
    [RelayCommand] private void ShowRemoveTab() { RemoveTab ??= BuildRemoveTab(); Tab = ListTab.Remove; }

    /// <summary>Tab "Gỡ": built on first open and again after every queue (the PC's programs changed).</summary>
    [ObservableProperty] private RemoveTabViewModel? _removeTab;

    private RemoveTabViewModel BuildRemoveTab()
    {
        IReadOnlyList<InstalledApp> apps;
        var readFailed = false;
        try { apps = _listPrograms() ?? Array.Empty<InstalledApp>(); }
        catch (Exception) { apps = Array.Empty<InstalledApp>(); readFailed = true; }
        IReadOnlyList<InstalledApp> MatchesOf(PackageEntry p)
        {
            if (Rows.FirstOrDefault(r => ReferenceEquals(r.Package, p)) is { } row) return row.Matches;
            try { return _findInstalled(p) ?? Array.Empty<InstalledApp>(); } catch (Exception) { return Array.Empty<InstalledApp>(); }
        }
        // drivers never sit in the Uninstall list, and ~33 lookups on the UI thread are not free
        var drivers = (_catalog.Drivers ?? new()).Select(d => d.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // newest first, so a key found by several versions of a package goes to the newest one
        var vault = _catalog.Packages.Where(p => !drivers.Contains(p.Id)).OrderBy(p => p.Version, ByVersionDesc)
            .Select(p => (Package: p, Matches: MatchesOf(p))).Where(x => x.Matches.Count > 0).ToList();
        // A zip or script package known only by its install marker has no Uninstall row: it gets a row of its own.
        var markers = vault.Where(x => x.Matches.All(m => m.IsMarker)).Select(x => x.Matches[0]).DistinctBy(m => m.KeyName).ToList();
        if (markers.Count > 0)
            apps = apps.Concat(markers).OrderBy(a => a.DisplayName, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), true)).ToList();
        (PackageEntry?, IReadOnlyList<InstalledApp>) Hit(InstalledApp a) => vault.FirstOrDefault(x => x.Matches.Any(m => !m.PerUser && m.IsMarker == a.IsMarker
                && m.Is64Bit == a.Is64Bit && string.Equals(m.KeyName, a.KeyName, StringComparison.OrdinalIgnoreCase))) is { Package: { } p } hit
            ? (p, hit.Matches) : (null, Array.Empty<InstalledApp>());
        // User decision 2026-12-16: the admin removes only vault programs; every other account may remove any program.
        if (CanOpenAdmin) apps = apps.Where(a => Hit(a).Item1 != null).ToList();
        var tab = new RemoveTabViewModel(apps, Hit, StartRemove, () => IsLocked, readFailed);
        foreach (var r in tab.Rows) r.NoRoute = r.OwnRoute && CanUninstall?.Invoke(r.Package!, r.Matches) == false;
        return tab;
    }

    /// <summary>Set by the app (UninstallService.CanUninstall): false greys out the Gỡ of a package-route row that has no way to remove it.</summary>
    public Func<PackageEntry, IReadOnlyList<InstalledApp>, bool>? CanUninstall { get; set; }

    /// <summary>"Đã chọn: A, B, C và 2 phần mềm khác, khoảng 222 MB" beside the install button.</summary>
    public string SelectedSummary
    {
        get
        {
            var sel = Rows.Where(r => r.IsSelected).ToList();
            if (sel.Count == 0) return "Tích chọn phần mềm cần cài";
            var names = string.Join(", ", sel.Take(3).Select(r => r.Name)) + (sel.Count > 3 ? $" và {sel.Count - 3} phần mềm khác" : "");
            var bytes = sel.Sum(r => r.Package.BlobSize);
            return bytes > 0 ? $"{names}, khoảng {PackageRowViewModel.Size(bytes)}" : names;
        }
    }

    /// <summary>"Đơn vị: … · Máy: … · Quét lúc …" under the title.</summary>
    public string? MachineText { get; }
    public bool CanRescan { get; }
    public IRelayCommand RescanCommand { get; }
    /// <summary>"Đổi đơn vị…" beside "Quét lại" (mockup 22); null hides it.</summary>
    public Action? ChangeUnit { get; set; }
    public bool CanChangeUnit => ChangeUnit != null;
    private IRelayCommand? _changeUnitCommand;
    public IRelayCommand ChangeUnitCommand => _changeUnitCommand ??= new RelayCommand(() => ChangeUnit?.Invoke(), () => !IsLocked);

    /// <summary>"Cài phần mềm" in the side panel; false for a server admin, which never installs.</summary>
    public bool CanInstall { get; set; } = true;
    public bool CanOpenAdmin { get; }
    public IRelayCommand OpenAdminCommand { get; }

    /// <summary>"Tổng quan" in the side panel (admins only); the app sets it before the panel shows.</summary>
    public Action? OpenDashboard { get; set; }
    public bool CanOpenDashboard => OpenDashboard != null;
    private IRelayCommand? _openDashboard;
    public IRelayCommand OpenDashboardCommand => _openDashboard ??= new RelayCommand(() => OpenDashboard?.Invoke());
    /// <summary>"Sửa chữa": any account except a guest.</summary>
    public bool CanOpenRepair { get; }
    public string? AccountText { get; }
    public bool CanChangePassword { get; }
    public IRelayCommand ChangePasswordCommand { get; }
    public IRelayCommand OpenRepairCommand { get; }
    /// <summary>"Danh sách máy" and "Duyệt máy": any account except a guest.</summary>
    public bool CanOpenMachines { get; }
    public IRelayCommand OpenMachinesCommand { get; }
    public IRelayCommand OpenApprovalCommand { get; }
    /// <summary>Machines waiting for approval, on the "Duyệt máy" tile; null hides the badge (none, or not counted yet).</summary>
    [ObservableProperty] private string? _pendingBadge;
    /// <summary>Machines still being repaired, beside "Sửa chữa, cài đặt"; null = none.</summary>
    [ObservableProperty] private string? _repairBadge;

    public List<PackageRowViewModel> Rows { get; } = new();

    [ObservableProperty] private string? _error;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand)), NotifyCanExecuteChangedFor(nameof(ViewScanCommand))]
    private bool _isInstalling;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(InstallSelectedLabel), nameof(HasSelection), nameof(SelectedCountText)),
     NotifyCanExecuteChangedFor(nameof(InstallSelectedCommand))]
    private int _selectedCount;

    public string InstallSelectedLabel => SelectedCount > 0 ? $"Cài {SelectedCount} phần mềm đã chọn" : "Cài phần mềm đã chọn";
    public string SelectedCountText => $"Đã chọn {SelectedCount} phần mềm";
    /// <summary>The bottom action bar is shown only while at least one row is ticked.</summary>
    public bool HasSelection => SelectedCount > 0;

    private static bool IsInstallable(PackageRowViewModel r) => r.Allowed && r.Status is VersionStatus.NotInstalled or VersionStatus.Older;

    /// <summary>Header checkbox: true when every installable row is ticked. Setting true ticks them all; false clears every tick.</summary>
    public bool AllInstallableSelected
    {
        get { var inst = VisibleRows.Where(IsInstallable).ToList(); return inst.Count > 0 && inst.All(r => r.IsSelected); }
        set
        {
            if (IsLocked) { OnPropertyChanged(); return; }
            // Only what the filter shows gets ticked; rows hidden by the filter are cleared too.
            foreach (var r in Rows) r.IsSelected = value && IsInstallable(r) && VisibleRows.Contains(r);
            OnPropertyChanged();
        }
    }

    /// <summary>"Máy in, máy scan" (set by the app): its rows also head the main screen; a repair or a download there locks the installs here.</summary>
    public DevicesViewModel? DevicesPage { get; set; }
    /// <summary>Unread notices of the administrator, shown under the heading (server mode; filled and emptied by <see cref="NoticesViewModel"/>).</summary>
    public System.Collections.ObjectModel.ObservableCollection<NoticeBannerViewModel> Notices { get; set; } = new();
    /// <summary>One thing at a time changes this PC: an install queue, or a job of <see cref="DevicesPage"/>.</summary>
    public bool IsLocked => IsInstalling || DevicesPage?.IsBusy == true;

    /// <summary>Why the buttons are grey (tooltip); null when nothing runs.</summary>
    public string? LockReason => IsInstalling ? DevicesViewModel.QueueReason : IsLocked ? DevicesViewModel.JobReason : null;

    /// <summary>The folded side panel shows only icons: its tooltips begin with the item's name.</summary>
    public string AdminTip => LockReason is { } why ? "Quản trị: " + why : "Quản trị kho: phần mềm, tài khoản, đơn vị, nhật ký";

    partial void OnIsInstallingChanged(bool value)
    {
        DevicesPage?.LockChanged();
        LockChanged();
    }

    internal void LockChanged()
    {
        InstallSelectedCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        RescanCommand.NotifyCanExecuteChanged(); _changeUnitCommand?.NotifyCanExecuteChanged();
        OpenAdminCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(LockReason));
        OnPropertyChanged(nameof(AdminTip));
        foreach (var r in Rows) r.NotifyInstallingChanged();
        foreach (var c in BundleCards) c.Refresh();
        RemoveTab?.LockChanged();
    }

    internal void OnSelectionChanged()
    {
        // A tick changed by hand drops the bundle's install order; the queue falls back to display order.
        if (!_applyingBundle) _bundleOrder = null;
        SelectedCount = Rows.Count(r => r.IsSelected);
        OnPropertyChanged(nameof(AllInstallableSelected));
        OnPropertyChanged(nameof(SelectedSummary));
    }

    // ---------- Bundles ----------

    /// <summary>The catalog's bundles; the picker is hidden when there are none.</summary>
    public IReadOnlyList<Bundle> Bundles { get; }
    public bool HasBundles => Bundles.Count > 0;
    public IReadOnlyList<BundleCardViewModel> BundleCards { get; }

    /// <summary>Why a bundle item would not be ticked (null when it is installable), plus its row when it is in the vault.</summary>
    internal (PackageRowViewModel? Row, string? Skip) Classify(PackageEntry? pkg)
    {
        var row = pkg is null ? null : Rows.FirstOrDefault(r => ReferenceEquals(r.Package, pkg));
        if (row is null) return (null, pkg?.Hidden == true ? Strings.PackageHidden : Strings.NotInVault);
        if (!row.Allowed) return (row, row.ReasonsText);
        if (row.Status is not (VersionStatus.NotInstalled or VersionStatus.Older)) return (row, "đã cài trên máy");
        return (row, null);
    }

    /// <summary>"Cài bộ này": applies the bundle (ticks + install order), then queues what was ticked.</summary>
    internal void InstallBundle(Bundle bundle)
    {
        if (IsLocked) return;
        SelectedBundle = null; // re-applies even when the same bundle was applied before
        SelectedBundle = bundle;
        InstallSelected();
    }

    [ObservableProperty]
    private Bundle? _selectedBundle;

    /// <summary>One line per bundle item that was not ticked: "{name}: {reason}" when blocked, "{id}: Không có trong kho" when missing.</summary>
    public ObservableCollection<string> BundleNotices { get; } = new();
    public bool HasBundleNotices => BundleNotices.Count > 0;

    private List<PackageRowViewModel>? _bundleOrder;
    private bool _applyingBundle;

    partial void OnSelectedBundleChanged(Bundle? value)
    {
        if (value is null) { _bundleOrder = null; SetNotices(Array.Empty<string>()); return; }
        ApplyBundle(value);
    }

    /// <summary>Clears the ticks, then ticks the bundle's allowed packages that are not yet installed or are older, remembering the bundle's order.</summary>
    private void ApplyBundle(Bundle bundle)
    {
        var order = new List<PackageRowViewModel>();
        var notices = new List<string>();
        _applyingBundle = true;
        try
        {
            foreach (var r in Rows) r.IsSelected = false;
            foreach (var (item, pkg) in BundleResolver.Resolve(_catalog, bundle))
            {
                var (row, skip) = Classify(pkg);
                if (skip is not null) { notices.Add($"{row?.Name ?? item.PackageId}: {skip}"); continue; }
                if (order.Contains(row!)) continue; // "id" and "id@ver" can resolve to the same package
                row!.IsSelected = true;
                order.Add(row);
            }
        }
        finally { _applyingBundle = false; }
        _bundleOrder = order;
        SetNotices(notices);
    }

    private bool CanClearSelection() => !IsLocked;

    [RelayCommand(CanExecute = nameof(CanClearSelection))]
    private void ClearSelection()
    {
        foreach (var r in Rows) r.IsSelected = false;
        SelectedBundle = null; // also clears bundle order and notices
    }

    private void SetNotices(IEnumerable<string> notices)
    {
        BundleNotices.Clear();
        foreach (var n in notices) BundleNotices.Add(n);
        OnPropertyChanged(nameof(HasBundleNotices));
    }

    internal QueueInstallViewModel? Current { get; private set; }

    /// <summary>Tests replace this to inject a synchronous progress factory. Args: title, items, run, onBack, runningText.</summary>
    internal Func<string, IReadOnlyList<PackageEntry>, Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>>,
        Action, string, QueueInstallViewModel> CreateQueueVm { get; set; } =
        (t, items, run, back, running) => new QueueInstallViewModel(t, items, run, back, running);

    private bool CanInstallSelected() => SelectedCount > 0 && !IsLocked;

    /// <summary>Installs the ticked rows: in bundle order right after a bundle was applied, otherwise in display order.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    private void InstallSelected() =>
        StartInstall((_bundleOrder ?? Rows).Where(r => r.IsSelected && r.Allowed).ToList());

    internal void StartInstall(IReadOnlyList<PackageRowViewModel> rows)
    {
        if (IsLocked || rows.Count == 0) return;

        // Downgrades are confirmed once, up front; a "no" drops those rows from the queue.
        var downgrades = rows.Where(r => r.NeedsDowngradeConfirm).ToList();
        if (downgrades.Count > 0 && !_confirm(DowngradeText(downgrades)))
            rows = rows.Except(downgrades).ToList();
        if (rows.Count == 0) return;

        // "Cài đầu tiên" packages go first and "Cài cuối cùng" last; equal levels keep the list/bundle order.
        RunQueue(InstallQueueTitle, InstallQueue.Sort(rows.Select(r => r.Package), p => p), (pkg, pr, ct) => _install(pkg, pr, ct), "Đang cài");
    }

    private static string DowngradeText(IReadOnlyList<PackageRowViewModel> rows)
    {
        if (rows.Count == 1)
        {
            var r = rows[0];
            return $"Máy đang có phiên bản mới hơn ({r.InstalledVersionRaw}). Vẫn cài {r.Name} {r.PackageVersion}?";
        }
        var lines = rows.Select(r => $"• {r.Name} {r.PackageVersion} (trên máy: {r.InstalledVersionRaw})");
        return "Máy đang có phiên bản mới hơn của các phần mềm sau:\n" + string.Join("\n", lines) +
               "\n\nVẫn cài các phần mềm này? Nếu không đồng ý, các phần mềm trên sẽ được bỏ khỏi hàng đợi.";
    }

    /// <summary>Tab "Gỡ": asks once (mockup 27b), then removes the rows one by one: a vault package with a route of its own (an explicit
    /// uninstall spec, an uninstall script, a zip folder, or a row known only by its marker) its own way; every other row, exactly the
    /// ticked Uninstall entry, through <c>removeProgram</c> (BCU).</summary>
    internal void StartRemove(IReadOnlyList<RemoveRow> rows)
    {
        if (IsLocked || rows.Count == 0) return;
        if (ShowDialog?.Invoke(new ConfirmRemoveViewModel(rows)) != true) return;
        var routes = new Dictionary<PackageEntry, Func<IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>>>(ReferenceEqualityComparer.Instance);
        var items = new List<PackageEntry>();
        foreach (var r in rows)
        {
            PackageEntry item;
            if (r.OwnRoute && r.Package is { } pkg)
            {
                if (routes.ContainsKey(pkg)) continue;   // its x64 and x86 rows: one uninstall handles every match
                var matches = r.Matches;
                routes[item = pkg] = (pr, ct) => _uninstall(pkg, matches, pr, ct);
            }
            else
            {
                var app = r.App;
                item = new PackageEntry("khac:" + (app.Is64Bit ? "64|" : "32|") + app.KeyName, app.DisplayName, app.DisplayVersion ?? "",
                    default, "", "", null, 0, new DetectRule(null, null), new(), new(), new(), "", "", "");
                routes[item] = (pr, ct) => _removeProgram(app, pr, ct);
            }
            items.Add(item);
        }
        RunQueue(UninstallQueueTitle, items, (p, pr, ct) => routes[p](pr, ct), QueueInstallViewModel.UninstallRunningText);
    }

    /// <summary>Set by the app: shows a minimised queue in the corner card.</summary>
    public Action<QueueInstallViewModel>? ShowInBackground { get; set; }
    /// <summary>Set by the app: opens a dialog (DialogWindow.Show), true = confirmed.</summary>
    public Func<object, bool>? ShowDialog { get; set; }

    /// <summary>"Thêm phần mềm…" in a running install queue: packages that can be installed and are not waiting already.</summary>
    private IReadOnlyList<PackageEntry> PickMore(QueueInstallViewModel q)
    {
        if (ShowDialog is null) return Array.Empty<PackageEntry>();
        var queued = q.Items.Where(i => i.Status == QueueItem.Waiting || i == q.CurrentItem).Select(i => i.Package.Id).ToHashSet();
        // shortcut: downgrades are left out (they need the up-front confirm); install them from the list afterwards.
        var rows = Rows.Where(r => r.Allowed && r.NeedsInstall && !r.NeedsDowngradeConfirm)
            .Select(r => new AddToQueueRow(r.Package, r.StatusText, queued.Contains(r.Package.Id))).ToList();
        var dlg = new AddToQueueViewModel(rows);
        return ShowDialog(dlg) ? dlg.Picked : Array.Empty<PackageEntry>();
    }

    /// <summary>"Cài ngay" of a device; the queue goes back to the screen it was started from.</summary>
    internal void InstallDriver(PackageEntry driver, object from)
    {
        if (!IsLocked) RunQueue(InstallQueueTitle, new[] { driver }, (p, pr, ct) => _install(p, pr, ct), "Đang cài", from);
    }

    private void RunQueue(string title, IReadOnlyList<PackageEntry> items,
        Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run, string runningText, object? from = null)
    {
        Error = null;
        IsInstalling = true;
        QueueInstallViewModel? vm = null;
        vm = CreateQueueVm(title, items, run, () =>
        {
            foreach (var r in Rows) { r.IsSelected = false; r.Refresh(); }
            ApplyFilter(); // states changed: re-count and re-sort
            SelectedBundle = null; // clears bundle order and notices too
            OnPropertyChanged(nameof(AllInstallableSelected));
            IsInstalling = false;
            Current = null;
            RemoveTab = ShowRemove ? BuildRemoveTab() : null;   // programs came and went: list them again
            _ = DevicesPage?.RefreshAsync(true);   // a driver may have just been installed
            // Closed from the corner card: the user stays on whatever screen they are on.
            if (vm?.IsMinimized != true) _navigate(from ?? this);
        }, runningText);
        if (ShowInBackground != null) vm.OnMinimize = () => { ShowInBackground(vm); _navigate(from ?? this); };
        if (runningText == "Đang cài" && ShowDialog != null) vm.PickMore = () => PickMore(vm);
        vm.ShowDialog = ShowDialog;
        Current = vm;
        _navigate(vm);
    }

    // The scan report is read-only, so it stays open to the user while a queue runs behind the corner card.
    private bool CanViewScan() => true;

    /// <summary>Re-opens this session's scan read-only; Back returns to this same instance, so ticks are kept.</summary>
    [RelayCommand(CanExecute = nameof(CanViewScan))]
    private void ViewScan() =>
        _navigate(ScanReportViewModel.ForReport(_scan, ScanReportViewModel.DefaultTitle, () => _navigate(this)));

    internal async Task OpenDocAsync(PackageRowViewModel row, string doc)
    {
        try
        {
            Error = null;
            var path = await _extractDoc(row.Package, doc, CancellationToken.None);
            _openFile(path);
        }
        catch (Exception ex)
        {
            Error = $"Không mở được tài liệu: {ErrorText.ForUser(ex)}";
        }
    }
}
