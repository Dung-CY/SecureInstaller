using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using Installer.App.Converters;
using Installer.Core.Install;
using Installer.Core.Repository;
using Installer.App.ViewModels;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App;

/// <summary>Creates the real (non-test) objects and wires navigation between ViewModels.</summary>
public sealed class AppServices
{
    public MainViewModel Main { get; } = new();

    private readonly string _root = AppContext.BaseDirectory;
    private EncryptedLog? _log;
    private IRepositorySource? _repo;

    public AppServices()
    {
        Main.NavigateTo(new LoginViewModel(() => VaultStore.Open(_root), OnLoggedIn, TimeProvider.System, Admit));
    }

    // ---------- Session lock: one account open on one machine at a time ----------
    private SessionLocks? _locks;
    private string? _lockUser, _machineId;
    private System.Threading.Timer? _beat;

    /// <summary>After a correct password (background thread): refuse when the account is live on another machine, else take its lock.</summary>
    private string? Admit(VaultSession session)
    {
        if (session.IsGuest) return null;   // no account, nothing to lock
        var sys = new SystemInfo();
        string? serial = null;
        try { serial = new HardwareScanner(new Wmi(), sys).BiosSerial(); } catch (Exception) { }
        var machineId = string.IsNullOrWhiteSpace(serial) ? sys.Hostname : serial.Trim();
        var locks = new SessionLocks(session.Store.Root);
        if (locks.TryAcquire(session.Username, sys.Hostname, machineId, DateTimeOffset.UtcNow) is { } holder)
            return string.Format(Strings.SessionBusy, session.Username, holder.Machine, holder.Since.ToLocalTime());
        _locks = locks; _lockUser = session.Username; _machineId = machineId;
        _beat = new System.Threading.Timer(_ => _locks?.Beat(_lockUser!, _machineId!, DateTimeOffset.UtcNow), null, SessionLocks.BeatEvery, SessionLocks.BeatEvery);
        return null;
    }

    /// <summary>App exit: stop the heartbeat and free this machine's lock so the account can be used elsewhere at once.</summary>
    public void Shutdown()
    {
        _beat?.Dispose();
        if (_locks != null && _lockUser != null && _machineId != null) _locks.Release(_lockUser, _machineId);
    }

    private void OnLoggedIn(VaultSession session)
    {
        _log = new EncryptedLog(_root, session.Store.Meta.VaultId, session.VaultKey, session.Store.IsReadOnly);
        _log.SyncFallbackIntoVault();
        _repo = new PortableRepositorySource(session, _log);
        Main.SetVault(session.Catalog, session.Store.IsReadOnly);

        var sys = new SystemInfo();
        var cache = new LastScanCache(session.Store.Meta.VaultId, session.VaultKey);
        string? serial = null;
        try { serial = new HardwareScanner(new Wmi(), sys).BiosSerial(); } catch (Exception) { }
        var cached = cache.Load(serial, sys.Hostname);

        // The auto-fixes run on every login; their result is shown only when the setup screen is shown.
        var bitLocker = session.Catalog.DisableBitLocker ? new BitLockerControl().DisableAll() : null;
        var ipv6 = session.Catalog.DisableIpv6 ? new Ipv6Control().Disable() : null;
        var units = session.Catalog.Units;
        // "Thông tin máy cài đặt" is asked only the first time on this machine: afterwards the stored unit is reused,
        // unless it is no longer in the official unit list or Secure Boot still has to be turned off.
        var secureBootPending = session.Catalog.SecureBoot is { Require: true } && new SecureBootInfo().Enabled == true;
        var knownUnit = cached?.Unit is { Length: > 0 } u ? (units is { Count: > 0 } ? UnitList.Match(units, u) : u) : null;
        if (cached != null && knownUnit != null && !secureBootPending)
        {
            _info = new SessionInfo(knownUnit, ComputerName.PendingName());
            EnterInstall(session, cached with { Unit = knownUnit });
            return;
        }
        ShowSetup(session, cache, cached, serial, bitLocker, ipv6);
    }

    /// <summary>"Thông tin máy cài đặt": first login on a machine, Secure Boot still to turn off, or the unit left the list.</summary>
    private void ShowSetup(VaultSession session, LastScanCache cache, ScanReport? cached, string? serial, BitLockerResult? bitLocker = null, Ipv6Result? ipv6 = null)
    {
        var sys = new SystemInfo();
        Main.NavigateTo(new SessionSetupViewModel(sys.Hostname, ComputerName.PendingName(), sys.IsDomainJoined, cached?.Unit,
            name =>
            {
                ComputerName.Rename(name);
                _repo.WriteLog(new LogEntry(DateTimeOffset.Now, session.Username, sys.Hostname, serial, "rename", null, null, "ok", null,
                    $"Đổi tên máy {sys.Hostname} → {name} (có hiệu lực sau khi khởi động lại)"));
            },
            info =>
            {
                _info = info;
                if (cached == null) { Scan(session, cache); return; }
                // Same machine already scanned: reuse it; only a different unit is worth a new history line.
                var report = cached with { Unit = info.Unit };
                // A different unit or a rename just made is worth a new history line (the admin compares the newest scan).
                if (cached.Unit != info.Unit || Named(report).Hardware.Hostname != report.Hardware.Hostname) { LogScan(session, report); cache.Save(report); }
                EnterInstall(session, report);
            },
            bitLocker is { } b ? () => b : null,
            ipv6 is { } i ? () => i : null,
            session.Catalog.Units, session.IsAdmin, NameCheck(session, cached)));
    }

    /// <summary>For the rename box: machines of Dữ liệu tổng already named so (this machine excluded); read once.</summary>
    private static Func<string, IReadOnlyList<SystemMachine>> NameCheck(VaultSession session, ScanReport? cached)
    {
        List<SystemMachine>? master = null;
        var self = cached is null ? null : MachineSystemCompare.PositionalIds(cached.Hardware);
        return name =>
        {
            if (master is null) try { master = MasterDb.For(session).Read(); } catch (Exception) { master = new(); }
            return MachineSystemCompare.NameTakenBy(master, name, self);
        };
    }

    private SessionInfo? _info;

    private void Scan(VaultSession session, LastScanCache cache)
    {
        var wmi = new Wmi();
        var reg = new RegistryReader();
        var sys = new SystemInfo();
        var dates = new DeviceDates();
        var scanner = new MachineScanner(new HardwareScanner(wmi, sys, dates),
            new NetworkHistoryScanner(reg, new ConnectivityProbe()),
            new LicenseScanner(wmi, reg, sys), new KeywordFileScanner(),
            new UsbStorageHistoryScanner(reg, new EventLogReader(), new FileTextReader(), dates: dates),
            new InternetEvidenceScanner(new EventLogReader()));

        var vm = new ScanReportViewModel(
            async (progress, ct) =>
            {
                var report = await scanner.ScanAsync(session.Catalog, progress, ct) with { Unit = _info?.Unit };
                LogScan(session, report);
                cache.Save(report);
                return report;
            },
            report => EnterInstall(session, report));
        Main.NavigateTo(vm);
        _ = vm.ScanCommand.ExecuteAsync(null);
    }

    private string MachineText(ScanReport r)
    {
        var parts = new List<string>();
        if (r.Unit is { Length: > 0 } u) parts.Add("Đơn vị: " + u);
        var host = "Máy: " + r.Hardware.Hostname;
        if (_info?.PendingComputerName is { } next) host += $" (→ {next} sau khi khởi động lại)";
        parts.Add(host);
        parts.Add("Quét lúc " + r.ScannedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
        return string.Join(" · ", parts);
    }

    /// <summary>Secure Boot gate before the install list; passes straight through when the check is off or Secure Boot is off/legacy.</summary>
    private void EnterInstall(VaultSession session, ScanReport report)
    {
        // Anything this login knows that the machine's Dữ liệu tổng row lacks waits in Chờ duyệt for the admin.
        if ((_info?.Unit ?? report.Unit) is { Length: > 0 } unit)
        {
            List<SystemMachine> master;
            try { master = MasterDb.For(session).Read(); } catch (Exception) { master = new(); }
            MasterStore.ProposeFromLogin(master, Path.Combine(_root, MasterStore.PendingFileName),
                new SystemMachine(unit, Named(report).Hardware.Hostname, MachineSystemCompare.PositionalIds(report.Hardware), MachineSystemCompare.Maker(report.Hardware.Manufacturer, report.Hardware.Model)));
        }
        if (session.Catalog.SecureBoot is { Require: true } p && new SecureBootInfo().Enabled == true)
        {
            Main.NavigateTo(new SecureBootBlockViewModel(
                string.IsNullOrWhiteSpace(p.Message) ? Strings.SecureBootDefaultMessage : p.Message!,
                SecureBootGuide.For(report.Hardware.Manufacturer),
                () => new SecureBootInfo().Enabled,
                Restart, () => System.Windows.Application.Current.Shutdown(),
                () => ShowPackages(session, report)));
            return;
        }
        ShowPackages(session, report);
    }

    private void Restart()
    {
        if (!ConfirmYesNo("Khởi động lại máy ngay bây giờ?")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"), "/r /t 0")
            { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { Views.Dim.While(() => System.Windows.MessageBox.Show("Không khởi động lại được: " + ex.Message, "SecureInstaller")); }
    }

    private void ShowPackages(VaultSession session, ScanReport report)
    {
        Main.SetVault(session.Catalog, session.Store.IsReadOnly);
        // One marker over the real HKLM registry: InstallService writes it, the scanner reads it as a fallback,
        // UninstallService removes it.
        var marker = new InstallMarker(new RegistryReader(), new RegistryWriter());
        var apps = new InstalledAppsScanner(new RegistryReader(), marker);
        var installService = new InstallService(_repo!, new InstallerRunnerFactory(), marker: marker, scanner: apps)
        {
            DataRoot = Path.Combine(_root, DataCopier.FolderName),
            Unit = () => _info?.Unit,
        };
        var uninstallService = new UninstallService(_repo!, marker, new InstallerRunnerFactory().For, apps.KeyExists);
        var list = new PackageListViewModel(session.Catalog, report,
            pkg => apps.FindForPackage(pkg),
            (pkg, progress, ct) => installService.InstallAsync(pkg, session.Username, report.Hardware, progress, ct),
            (pkg, doc, ct) => installService.ExtractDocAsync(pkg, doc, ct),
            ConfirmYesNo,
            path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }),
            Main.NavigateTo,
            // `matches` is FindForPackage(pkg) for this package only (captured by the row).
            (pkg, matches, progress, ct) => uninstallService.UninstallAsync(pkg, matches, session.Username, report.Hardware, progress, ct),
            uninstallService.CanUninstall,
            session.IsAdmin ? () => ShowAdmin(session, report) : null,
            MachineText(report),
            () => Scan(session, new LastScanCache(session.Store.Meta.VaultId, session.VaultKey)),
            session.IsGuest ? null : () => ShowRepair(session, report),
            session.IsGuest ? null : session.Username,
            session.IsGuest ? null : () => Main.NavigateTo(new ChangePasswordViewModel(session.Username,
                (current, next) =>
                {
                    try { session.Store.ChangeOwnPassword(session, current, next, DateTimeOffset.UtcNow); return null; }
                    catch (BadCredentialsException) { return "Mật khẩu hiện tại không đúng"; }
                    catch (AccountLockedException ex) { return string.Format(Strings.AccountLocked, ex.Until.ToLocalTime()); }
                    catch (Exception ex) { return Installer.Core.Errors.ErrorText.ForUser(ex); }
                },
                () => ShowPackages(session, report))),
            session.IsGuest ? null : () => ShowMachines(session, report, false),
            session.IsGuest ? null : () => ShowMachines(session, report, true));
        list.PendingName = _info?.PendingComputerName;
        if (session.IsAdmin) list.OpenDashboard = () => ShowDashboard(session, list);
        Main.Home = list;                                        // the side panel follows this session's list
        list.ShowInBackground = q => Main.BackgroundQueue = q;   // "Thu nhỏ": the corner card
        list.ShowDialog = Views.DialogWindow.Show;               // "Thêm phần mềm…" while installing
        Main.NavigateTo(list);
        // an admin opens on "Tổng quan" once per login; every later return lands on the software list
        if (session.IsAdmin && !ReferenceEquals(_dashboardShownFor, session)) { _dashboardShownFor = session; ShowDashboard(session, list); }
        if (session.IsGuest) return;
        list.PendingBadge = Badge(_pendingCount);
        CountRepairs();
        _ = CountPendingAsync(session);
    }

    private VaultSession? _dashboardShownFor;
    /// <summary>Figures of the last loaded machine list (pending sources, scanned machines by status) for "Tổng quan".</summary>
    private (List<string> Sources, int On, int Incomplete, int Not)? _scanFigures;

    private void Remember(MachinesViewModel vm)
    {
        if (!vm.IsLoaded) return;
        _pendingCount = vm.PendingImport.Count;
        if (Main.Home is { } home) home.PendingBadge = Badge(_pendingCount);
        _scanFigures = (vm.PendingImport.Select(r => r.Source).ToList(), vm.MachineRows.Count(r => r.Status == SystemStatus.OnSystem),
            vm.MachineRows.Count(r => r.Status == SystemStatus.IncompleteInfo), vm.MachineRows.Count(r => r.Status == SystemStatus.NotOnSystem));
        if (Main.Current is DashboardViewModel d) d.SetScan(_scanFigures.Value.Sources, _scanFigures.Value.On, _scanFigures.Value.Incomplete, _scanFigures.Value.Not);
    }

    /// <summary>"Tổng quan" (admins): Dữ liệu tổng, the repair book and the software list are read at once; the scan-book
    /// figures come from the background count.</summary>
    private void ShowDashboard(VaultSession session, PackageListViewModel list)
    {
        List<SystemMachine> master; try { master = MasterDb.For(session).Read(); } catch (Exception) { master = new(); }
        List<RepairRecord> repairs; try { repairs = RepairStore.Read(Path.Combine(_root, RepairStore.FileName)); } catch (Exception) { repairs = new(); }
        var d = new DashboardViewModel(master, repairs, DateTime.Today, list.Rows.Count, list.CountNotInstalled, list.CountOlder)
        {
            OpenMachinesCommand = list.OpenMachinesCommand, OpenApprovalCommand = list.OpenApprovalCommand, OpenRepairCommand = list.OpenRepairCommand,
            OpenInstallCommand = Main.GoHomeCommand, OpenAdminCommand = list.OpenAdminCommand,
        };
        if (_scanFigures is { } s) d.SetScan(s.Sources, s.On, s.Incomplete, s.Not);
        Main.NavigateTo(d);
    }

    private int? _pendingCount;

    /// <summary>The "Duyệt máy" badge: counted once per session in the background (the scan history must be decrypted),
    /// then kept up to date by the machine screens.</summary>
    private async Task CountPendingAsync(VaultSession session)
    {
        if (_pendingCount is not null) return;
        var vm = NewMachines(session, () => { });
        try { await vm.LoadCommand.ExecuteAsync(null); } catch (Exception) { return; }
        if (_pendingCount is null) Remember(vm);   // a machine screen loaded meanwhile knows better
    }

    private static string? Badge(int? n) => n > 0 ? n.ToString() : null;

    /// <summary>The "Sửa chữa, cài đặt" badge: machines still being repaired (the book is a small plain file).</summary>
    private void CountRepairs()
    {
        if (Main.Home is not { } home) return;
        try { home.RepairBadge = Badge(RepairStore.Read(Path.Combine(_root, RepairStore.FileName)).Count(r => !r.Done)); }
        catch (Exception) { }   // unreadable now: keep the last figure
    }

    private MachinesViewModel NewMachines(VaultSession session, Action onBack, bool approval = false) =>
        new(session, _root, Path.Combine(_root, "logs"), EncryptedLog.DefaultFallbackDir(), PickFile, PickSaveAs, ConfirmYesNo, onBack,
            Views.DialogWindow.Show) { IsApprovalPage = approval };

    /// <summary>"Danh sách máy" (the list loads on demand) or "Duyệt máy" (loads at once).</summary>
    private void ShowMachines(VaultSession session, ScanReport report, bool approval)
    {
        MachinesViewModel? vm = null;
        vm = NewMachines(session, () => ShowPackages(session, report), approval);
        // every load, approval, import or drop rebuilds the list: the badge follows at once
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MachinesViewModel.PendingCountText)) Remember(vm); };
        vm.RepairsAdded = CountRepairs;
        Main.NavigateTo(vm);
        _ = vm.LoadCommand.ExecuteAsync(null);   // both screens load at once (the scan book makes it quick)
    }

    /// <summary>Sổ sửa chữa máy: files next to the exe (central when run from the server share); this machine is offered first.</summary>
    private void ShowRepair(VaultSession session, ScanReport report)
    {
        var hw = Named(report).Hardware;
        var me = new SystemMachine(_info?.Unit ?? report.Unit, hw.Hostname, MachineSystemCompare.PositionalIds(hw), MachineSystemCompare.Maker(hw.Manufacturer, hw.Model));
        var vm = new RepairViewModel(Path.Combine(_root, MasterStore.FileName), Path.Combine(_root, RepairStore.FileName),
            session.Username, me, () => DateTime.Today, PickSaveAs, ConfirmYesNo, () => ShowPackages(session, report),
            session.Catalog.Units, MasterDb.For(session).Read);
        void Show() { if (Main.Home is { } home) home.RepairBadge = Badge(vm.Ongoing); }
        vm.Reloaded = Show;
        vm.MachinesQueued = () => { _pendingCount = null; _ = CountPendingAsync(session); };
        Show();
        Main.NavigateTo(vm);
    }

    private void ShowAdmin(VaultSession session, ScanReport report)
    {
        // Back rebuilds the package list from the current catalog, which the admin may have changed.
        Main.NavigateTo(new AdminViewModel(session, Path.Combine(_root, "logs"), EncryptedLog.DefaultFallbackDir(),
            PickFolder, PickSavePath, ConfirmYesNo, () => ShowPackages(session, report),
            p => Installer.Core.Platform.IconExtractor.FromInstaller(p), Main.NavigateTo, PickFile, PickFiles, pickSaveAs: PickSaveAs,
            masterDir: _root) { ShowDialog = Views.DialogWindow.Show });
    }

    private static string? PickFile()
    {
        var dlg = new OpenFileDialog { Title = "Chọn file", Filter = "Tất cả các file (*.*)|*.*" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static IReadOnlyList<string> PickFiles()
    {
        var dlg = new OpenFileDialog { Title = "Chọn file", Filter = "Tất cả các file (*.*)|*.*", Multiselect = true };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileNames : Array.Empty<string>();
    }

    private static string? PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Chọn thư mục phần mềm" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FolderName : null;
    }

    private static string? PickSaveAs(string fileName)
    {
        var filter = Path.GetExtension(fileName).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? "Văn bản (*.txt)|*.txt" : "CSV (*.csv)|*.csv";
        var dlg = new SaveFileDialog { Filter = filter, FileName = fileName };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static string? PickSavePath()
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "log.csv" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static bool ConfirmYesNo(string msg) =>
        Views.Dim.While(() => MessageBox.Show(msg, "Xác nhận", MessageBoxButton.YesNo, MessageBoxImage.Question)) == MessageBoxResult.Yes;

    /// <summary>
    /// The report under the name the machine will have after the pending rename (done on the setup screen, effective
    /// after a restart), else its current name: Dữ liệu tổng and the scan history keep the new name.
    /// The scan cache keeps the real name (it is matched against the current name).
    /// </summary>
    private static ScanReport Named(ScanReport r) =>
        ComputerName.PendingName() is { Length: > 0 } n ? r with { Hardware = r.Hardware with { Hostname = n } } : r;

    private void LogScan(VaultSession session, ScanReport r)
    {
        r = Named(r);
        // The short line the machine screens read (sổ máy quét); the full report goes to the log below.
        var line = new[] { ScanBookEntry.From(DateTimeOffset.Now, session.Username, r) };
        if (!ScanBook.Append(Path.Combine(_root, "logs"), session.Store.Meta.VaultId, session.VaultKey, line))
            ScanBook.Append(EncryptedLog.DefaultFallbackDir(), session.Store.Meta.VaultId, session.VaultKey, line);
        _repo?.WriteLog(new LogEntry(DateTimeOffset.Now, session.Username, r.Hardware.Hostname, r.Hardware.BiosSerial,
            "scan", null, null, "ok", null,
            $"Windows: {DisplayText.Of(r.Windows.Verdict)}; Office: {DisplayText.Of(r.Office.Verdict)}; File từ khóa: {r.Keywords.MatchedFiles.Count}",
            System.Text.Json.JsonSerializer.Serialize(r, Installer.Core.Model.Json.Options)));
    }
}
