using Installer.Core.Platform;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.App.ViewModels;

/// <summary>
/// The two machine screens opened from the main screen: "Danh sách máy" (Dữ liệu tổng against the scanned machines,
/// exports, removed rows) and "Duyệt máy" (the approval queue). Every account sees them; writing Dữ liệu tổng (approve,
/// import, restore, drop, new unit) needs the admin signing key. The scan history is decrypted only on demand
/// (<see cref="LoadCommand"/>), so opening the list screen is instant.
/// </summary>
public sealed partial class MachinesViewModel : ObservableObject
{
    public const string AllUnitsText = "Tất cả đơn vị";
    public static readonly string[] StatusFilters = { "Tất cả trạng thái", "Có trên hệ thống", "Chưa đầy đủ thông tin", "Chưa có trong hệ thống" };
    public static readonly string[] ActivityFilters = { "Mọi mức hoạt động", Attendance.Text(ActivityLevel.Regular), Attendance.Text(ActivityLevel.Occasional),
        Attendance.Text(ActivityLevel.Inactive), Attendance.Text(ActivityLevel.Never) };
    public static readonly string[] PendingSources = { "Tất cả nguồn", "Quét", "Đăng nhập", "Nhập file", "Sổ sửa chữa" };
    public static readonly string[] PendingStates = { "Tất cả trạng thái", "Máy mới", "Trùng", "Chuyển đơn vị", "Bổ sung" };
    public const string AdminOnly = "Chỉ quản trị thực hiện được";

    private readonly IMachineData _data;
    private readonly string _username;
    private IReadOnlyList<string> _units;
    private readonly Func<List<string>, string?>? _updateUnits;
    private readonly Func<string?> _pickFile;
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private readonly Action _onBack;
    private readonly Func<object, bool> _showDialog;
    private readonly Func<DateTime> _today;

    /// <param name="units">The official unit list (Catalog.Units).</param>
    /// <param name="updateUnits">Saves a new unit list and returns null or an error; null disables "Thêm đơn vị".</param>
    /// <param name="showDialog">Opens a dialog view model modally; true when it was confirmed.</param>
    /// <param name="deferMasterRead">Server data: read nothing here, Dữ liệu tổng comes with LoadCommand.</param>
    public MachinesViewModel(IMachineData data, string username, bool isAdmin, IReadOnlyList<string> units,
        Func<List<string>, string?>? updateUnits, Func<string?> pickFile, Func<string, string?> pickSaveAs, Func<string, bool> confirm,
        Action onBack, Func<object, bool>? showDialog = null, Func<DateTime>? today = null, bool deferMasterRead = false)
    {
        _data = data; _username = username; IsAdmin = isAdmin; _units = units; _updateUnits = updateUnits;
        _pickFile = pickFile; _pickSaveAs = pickSaveAs; _confirm = confirm; _onBack = onBack;
        _showDialog = showDialog ?? (_ => false); _today = today ?? (() => Clock.Today);
        HasAttendance = data.HasAttendance;
        ActivityTiles = Enum.GetValues<ActivityLevel>().Select(l => new ActivityTile(l, this)).ToList();
        // local files: Dữ liệu tổng at once (its count shows before the list loads); a server's comes with LoadCommand, off the UI thread
        if (!deferMasterRead)
            try { ApplyMaster(FetchMaster()); } catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    public bool IsAdmin { get; }
    /// <summary>Which of the two screens shows this view model: "Duyệt máy" (true) or "Danh sách máy".</summary>
    public bool IsApprovalPage { get; init; }
    /// <summary>Tooltip of the admin-only buttons for an ordinary account.</summary>
    public string? AdminOnlyTip => IsAdmin ? null : AdminOnly;
    public string AddUnitsTip => IsAdmin ? "Thêm các đơn vị của máy chờ duyệt chưa có trong danh sách đơn vị" : AdminOnly;
    public IReadOnlyList<string> AllUnits => _units;
    public IReadOnlyList<string> StatusFilterOptions => StatusFilters;
    public IReadOnlyList<string> ActivityFilterOptions => ActivityFilters;
    public IReadOnlyList<string> PendingSourceOptions => PendingSources;
    public IReadOnlyList<string> PendingStateOptions => PendingStates;

    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;
    [RelayCommand] private void Back() => _onBack();

    /// <summary>A command that talks to the data (a server may take 30 s to answer) is running: the other commands wait.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreMasterBackupCommand), nameof(ApprovePendingCommand), nameof(DiscardPendingCommand),
        nameof(EditPendingCommand), nameof(ImportMachineListCommand), nameof(OpenMasterCommand), nameof(OpenRemovedCommand),
        nameof(LoadCommand), nameof(TransferToRepairCommand), nameof(AddPendingUnitsCommand), nameof(ApproveUnitsCommand), nameof(SetUnitCommand))]
    private bool _isBusy;
    private bool NotBusy() => !IsBusy;

    /// <summary>A dialog's write: this screen is busy until it is done, even when the dialog is closed meanwhile.</summary>
    private async Task SaveAsync(Action write)
    {
        IsBusy = true;
        try { await Task.Run(write); }
        finally { IsBusy = false; }
    }

    // ---------- Dữ liệu tổng ----------
    private List<SystemMachine> _master = new();
    public int MasterCount => _master.Count;
    public string MasterCountText => _master.Count.ToString("N0", Vi);

    /// <summary>Set when Dữ liệu tổng failed its signature check (edited or swapped outside the program).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BackupText))]
    [NotifyCanExecuteChangedFor(nameof(RestoreMasterBackupCommand), nameof(ApprovePendingCommand), nameof(ApproveUnitsCommand))]
    private string? _masterError;
    public string? BackupText => MasterError is null ? null
        : _backup is { } b ? $"Bản sao lưu gần nhất: {b.SavedAt.ToLocalTime():dd/MM/yyyy HH:mm} ({b.Count} máy)" : "Không có bản sao lưu hợp lệ.";
    /// <summary>Read with a failed Dữ liệu tổng only, together with it (never from a getter).</summary>
    private (DateTimeOffset SavedAt, int Count)? _backup;

    /// <summary>Dữ liệu tổng as read (safe on a worker thread, touches nothing on screen): a failed check gives an empty list
    /// and the reason; only ServerUnreachableException is thrown, so the caller keeps what is on screen.</summary>
    private sealed record MasterRead(List<SystemMachine> Machines, string? Error, (DateTimeOffset SavedAt, int Count)? Backup, string? Migrated);

    private MasterRead FetchMaster()
    {
        string? migrated = null, error;
        try
        {
            if (IsAdmin && _data.MigrateMasterFromCsv(MasterStore.FileName))
                migrated = "Đã chuyển du-lieu-tong.csv vào Dữ liệu tổng mã hóa; file cũ đổi tên thành du-lieu-tong.csv.da-chuyen (xóa đi khi đã kiểm tra)";
            return new(_data.ReadMaster(), null, null, migrated);
        }
        catch (MasterTamperedException ex) { error = ex.Message; }
        catch (Exception ex) when (ex is not ServerUnreachableException) { error = ErrorText.ForUser(ex); }
        (DateTimeOffset, int)? backup;
        try { backup = _data.MasterBackupInfo(); } catch (Exception) { backup = null; }
        return new(new(), error, backup, migrated);
    }

    private void ApplyMaster(MasterRead m)
    {
        _master = m.Machines; _backup = m.Backup;
        if (m.Migrated != null) Status = m.Migrated;
        MasterError = m.Error;
        OnPropertyChanged(nameof(MasterCount)); OnPropertyChanged(nameof(MasterCountText)); OnPropertyChanged(nameof(BackupText)); RestoreMasterBackupCommand.NotifyCanExecuteChanged();
    }

    private bool CanRestoreMaster() => IsAdmin && MasterError != null && _backup != null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRestoreMaster))]
    private async Task RestoreMasterBackup()
    {
        if (!_confirm("Khôi phục Dữ liệu tổng từ bản sao lưu gần nhất? Bản đang hỏng sẽ bị thay.")) return;
        IsBusy = true;
        try
        {
            try { await Task.Run(_data.RestoreMasterBackup); }
            catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
            await RebuildAsync();
            Status = "Đã khôi phục Dữ liệu tổng từ bản sao lưu";
        }
        finally { IsBusy = false; }
    }

    /// <summary>"Dữ liệu tổng…": the approved machines straight from the vault file (no scan history needed), exportable.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task OpenMaster()
    {
        IsBusy = true;
        try
        {
            try { ApplyMaster(await Task.Run(FetchMaster)); } catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        }
        finally { IsBusy = false; }
        _showDialog(new MasterDataViewModel(_master, _pickSaveAs, _confirm, IsAdmin ? DeleteFromMaster : null));
    }

    /// <summary>Admin: removes these machines from Dữ liệu tổng; the rows go to danh-sach-bi-xoa.csv (Máy đã xóa…).
    /// The removed log is written first: a stray entry is harmless (restorable), a lost one is not.</summary>
    private async Task<string?> DeleteFromMaster(List<SystemMachine> machines)
    {
        IsBusy = true;
        try
        {
            try
            {
                await Task.Run(() =>
                {
                    var master = _data.ReadMaster();
                    var removed = machines.Where(master.Remove).ToList();   // value equality: the first equal row each time
                    if (removed.Count > 0) _data.AppendRemoved(removed);
                    _data.SaveMaster(master);
                });
            }
            catch (Exception ex) { return ErrorText.ForUser(ex); }
            await RebuildAsync();
            return null;
        }
        finally { IsBusy = false; }
    }

    // ---------- Scan history (loaded on demand) ----------
    private List<ScanHistoryItem> _history = new();
    /// <summary>When each machine was first scanned (the "Độ phủ quét" line of Tổng quan).</summary>
    public IReadOnlyList<DateTime> FirstScans { get; private set; } = Array.Empty<DateTime>();
    private int _loadSeq;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScannedText), nameof(NotOnSystemText), nameof(PendingCountText), nameof(MatchedText), nameof(NewText), nameof(ChangedText), nameof(UnseenText), nameof(UnitCountText))]
    private bool _isLoaded;
    partial void OnIsLoadedChanged(bool value) { foreach (var t in ActivityTiles) t.Refresh(); }
    [ObservableProperty] private bool _isLoading;

    /// <summary>
    /// Reads the sổ máy quét (one short line per scan, vault + fallback folders) on a worker thread and compares every
    /// scanned machine. The first time, the scans logged before the book existed are copied in from the full logs.
    /// </summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task LoadAsync()
    {
        var seq = ++_loadSeq;
        IsLoading = true;
        List<ScanHistoryItem> history;
        List<DateTime> first;
        Snapshot snap;
        try
        {
            // every read on a worker thread; only the comparison below runs on the UI thread
            (history, first, snap) = await Task.Run(() =>
            {
                var book = _data.ReadScanBook().Select(e => e.ToItem()).OrderByDescending(h => h.Ts).ToList();
                return (book, MachineSystemCompare.FirstScans(book).Select(t => t.LocalDateTime).ToList(), Fetch());
            });
        }
        catch (Exception ex)
        {
            if (seq != _loadSeq) return;
            Error = ErrorText.ForUser(ex);   // the rows already on screen stay
            IsLoading = false;
            return;
        }
        if (seq != _loadSeq) return;
        _history = history;
        FirstScans = first;
        Error = null;
        Apply(snap);
        IsLoaded = true;
        IsLoading = false;
    }

    // ---------- Danh sách máy ----------
    public List<CompareRow> MachineRows { get; private set; } = new();
    private List<MachineRowItem> _machineItems = new();
    /// <summary>The rows on screen after the filters, numbered from 1, each with a tick.</summary>
    public List<MachineRowItem> VisibleMachines { get; private set; } = new();
    private bool _bulkMachines;
    /// <summary>Header box of Danh sách máy: ticks or clears every shown row (null = some ticked).</summary>
    public bool? AllMachinesChecked
    {
        get => VisibleMachines.Count == 0 || VisibleMachines.All(r => !r.IsChecked) ? false : VisibleMachines.All(r => r.IsChecked) ? true : null;
        set { _bulkMachines = true; foreach (var r in VisibleMachines) r.IsChecked = value == true; _bulkMachines = false; MachineTicked(); }
    }
    internal void MachineTicked() { if (!_bulkMachines) { OnPropertyChanged(nameof(AllMachinesChecked)); OnPropertyChanged(nameof(ExportReportLabel)); } }
    public string ExportReportLabel => VisibleMachines.Any(r => r.IsChecked)
        ? $"Xuất {VisibleMachines.Count(r => r.IsChecked)} máy đã tích (CSV)…" : HasAttendance ? "Xuất danh sách (CSV)…" : "Xuất báo cáo so sánh (CSV)…";
    /// <summary>Server mode: the list also holds the machines of Dữ liệu tổng never scanned, each with how often it is on.</summary>
    public bool HasAttendance { get; }
    public IReadOnlyList<ActivityTile> ActivityTiles { get; }
    /// <summary>Machines of the list per activity level; null in folder mode.</summary>
    public IReadOnlyList<int>? ActivityCounts => HasAttendance ? ActivityTiles.Select(t => t.Count).ToList() : null;
    /// <summary>Units of the machines listed here (not the official unit list).</summary>
    public IReadOnlyList<UnitCount> MachineUnits { get; private set; } = Array.Empty<UnitCount>();
    [ObservableProperty] private string _machineSearch = "";
    [ObservableProperty] private string _machineStatusFilter = StatusFilters[0];
    [ObservableProperty] private string _machineUnitFilter = AllUnitsText;
    [ObservableProperty] private string _machineActivityFilter = ActivityFilters[0];
    partial void OnMachineActivityFilterChanged(string value)
    {
        foreach (var t in ActivityTiles) t.IsSelected = t.Label == value;
        FilterMachines();
    }
    partial void OnMachineSearchChanged(string value) => FilterMachines();
    partial void OnMachineStatusFilterChanged(string value) => FilterMachines();
    partial void OnMachineUnitFilterChanged(string value) => FilterMachines();
    public string? ScannedText => IsLoaded ? MachineRows.Count.ToString("N0", Vi) : "—";
    public string? NotOnSystemText => IsLoaded ? MachineRows.Count(r => r.Status == SystemStatus.NotOnSystem).ToString("N0", Vi) : "—";
    /// <summary>Loaded and nothing to show: one line instead of an empty list.</summary>
    public bool NoMachinesShown => IsLoaded && VisibleMachines.Count == 0;
    public bool NoPendingShown => IsLoaded && VisiblePending.Count == 0;
    public string MachineCountText => IsLoaded ? $"Đang thấy {VisibleMachines.Count:N0} / {_machineItems.Count:N0} máy" : "";
    static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Case and Vietnamese marks ignored ("lam thao" finds "LâmThao"); ids match with or without ":"/"-".</summary>
    internal static bool Has(string? s, string q) => !string.IsNullOrEmpty(s) && CultureInfo.InvariantCulture.CompareInfo.IndexOf(
        s.Replace('đ', 'd').Replace('Đ', 'D'), q.Replace('đ', 'd').Replace('Đ', 'D'), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
    static bool IdHas(string? ids, string q) => MachineSystemCompare.Canon(q) is { Length: >= 2 } c && MachineSystemCompare.Canon(ids ?? "").Contains(c, StringComparison.Ordinal);

    private void FilterMachines()
    {
        var status = Array.IndexOf(StatusFilters, MachineStatusFilter) switch
        {
            1 => (SystemStatus?)SystemStatus.OnSystem, 2 => SystemStatus.IncompleteInfo, 3 => SystemStatus.NotOnSystem, _ => null,
        };
        var q = MachineSearch.Trim();
        VisibleMachines = _machineItems.Where(i => i.Row is var r && (status is null || r.Status == status)
            && (MachineActivityFilter == ActivityFilters[0] || i.ActivityText == MachineActivityFilter)
            && UnitPick.Shown(MachineUnitFilter, r.Unit, MachineUnits)
            && (q.Length == 0 || Has(r.Hostname, q) || Has(r.Unit, q) || Has(r.Maker, q) || IdHas(r.Ids, q))).ToList();
        var n = 0; foreach (var i in VisibleMachines) i.Stt = ++n;
        OnPropertyChanged(nameof(VisibleMachines)); OnPropertyChanged(nameof(MachineCountText)); OnPropertyChanged(nameof(NoMachinesShown));
        MachineTicked();
    }

    /// <summary>Re-reads Dữ liệu tổng and compares it with the loaded history; nothing is written here. When the data
    /// cannot be read, the rows on screen stay, the reason goes to Error and false is returned.</summary>
    private async Task<bool> RebuildAsync()
    {
        Snapshot snap;
        try { snap = await Task.Run(Fetch); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return false; }
        Apply(snap);
        return true;
    }

    /// <summary>What a rebuild reads; throws (ServerUnreachableException) with nothing changed.</summary>
    private sealed record Snapshot(List<(string Ids, DateTimeOffset At)> Ignored, List<PendingEntry> Queued, MasterRead Master, IReadOnlyList<Installer.Core.Server.PresenceRow> Presence);

    private Snapshot Fetch() => new(_data.ReadIgnored(), ReadQueued(), FetchMaster(), HasAttendance ? _data.ReadPresence() : Array.Empty<Installer.Core.Server.PresenceRow>());

    private void Apply(Snapshot snap)
    {
        var ignored = snap.Ignored;
        ApplyMaster(snap.Master);
        var res = MachineSystemCompare.Run(_master, _history);
        _pendingScans = res.New.Where(n => !MasterStore.IsIgnored(ignored, n.Machine.Ids, n.Ts)).ToList();
        MachineRows = res.Report.ToList();
        if (HasAttendance)
        {
            var find = Attendance.Lookup(snap.Presence);
            _seen = ids => find(ids).Days > 0;
            var today = DateOnly.FromDateTime(_today());
            _machineItems = MachineRows.Concat(res.Unscanned).Select(r => new MachineRowItem(r, this, find(r.Ids), today)).ToList();
            foreach (var t in ActivityTiles) t.Count = _machineItems.Count(i => i.Attendance!.Level == t.Level);
        }
        else
        {
            _machineItems = MachineRows.Select(r => new MachineRowItem(r, this)).ToList();
            var scanned = new MachineIndex(_history.Select(h => new SystemMachine(null, null, MachineSystemCompare.PositionalIds(h.Report.Hardware))).ToList());
            _seen = ids => scanned.FindCompatible(ids) >= 0;
        }
        MachineUnits = UnitPick.Count(_machineItems.Select(i => i.Row.Unit));
        OnPropertyChanged(nameof(MachineRows)); OnPropertyChanged(nameof(MachineUnits));
        OnPropertyChanged(nameof(ScannedText)); OnPropertyChanged(nameof(NotOnSystemText));
        FilterMachines();
        RebuildPending(snap.Queued);
    }

    /// <summary>The queued entries; a folder file that cannot be read counts as none, as before.</summary>
    private List<PendingEntry> ReadQueued()
    {
        try { return _data.ReadPending(); } catch (Exception ex) when (ex is not ServerUnreachableException) { return new(); }
    }

    [RelayCommand]
    private void ExportMachineReport()
    {
        if (_pickSaveAs(HasAttendance ? "danh-sach-may.csv" : "bao-cao-so-sanh.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        // The ticked rows, else every shown row; numbered as on screen.
        var rows = (VisibleMachines.Any(r => r.IsChecked) ? VisibleMachines.Where(r => r.IsChecked) : VisibleMachines).ToList();
        try
        {
            if (HasAttendance)
                CsvExporter.ExportTable(path, new[] { "STT", "Đơn vị", "Tên máy", "Hãng", "Thông tin máy", "Trạng thái", "Hoạt động", "Số ngày bật trong 30 ngày", "Bật lần cuối", "Quét lần cuối", "Ghi chú" },
                    rows.Select(i => new[] { i.Stt.ToString(), i.Row.Unit, i.Row.Hostname, i.Row.Maker, i.Row.Ids, MachineSystemCompare.StatusText(i.Row.Status),
                        i.ActivityText, i.Attendance!.Days.ToString(), i.Attendance.Last?.ToString("dd/MM/yyyy"), i.Row.Scanned?.ToLocalTime().ToString("dd/MM/yyyy"), i.Row.Note }));
            else CsvExporter.ExportMachineReport(rows.Select(i => i.Row with { Stt = i.Stt }), path);
            Status = $"Đã xuất {rows.Count} dòng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task ImportMachineList()
    {
        if (!IsAdmin || _pickFile() is not { Length: > 0 } path) return;
        Error = null; Status = null;
        IsBusy = true;
        try
        {
            MasterStore.RequireReadable(path);
            // Units follow the app's spelling and, when an official list exists, the list's spelling ("ketoan" -> "KeToan").
            var read = MasterStore.ReadImport(path, out var blank).Select(m => string.IsNullOrWhiteSpace(m.Unit) ? m
                : m with { Unit = UnitList.Match(AllUnits, m.Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(m.Unit) }).ToList();
            // The same machine twice in the file: keep the row with more identifiers, filling its blanks from the other.
            static int Filled(SystemMachine m) { var p = MachineIds.Parse(m.Ids); return new[] { p.Serial, p.Mac, p.Disk }.Count(x => x.Length > 0); }
            var imported = new List<SystemMachine>();
            var importedIx = new MachineIndex(imported);
            var dupes = 0;
            foreach (var m in read)
            {
                var i = importedIx.FindCompatible(m.Ids);
                if (i < 0) { importedIx.Add(m); continue; }
                dupes++;
                var (keep, other) = Filled(m) > Filled(imported[i]) ? (m, imported[i]) : (imported[i], m);
                importedIx.Replace(i, keep with { Unit = string.IsNullOrWhiteSpace(keep.Unit) ? other.Unit : keep.Unit, Hostname = keep.Hostname ?? other.Hostname });
            }
            // Machines already in Dữ liệu tổng are not imported (listed in "Máy trùng"); every other machine waits in Chờ duyệt
            // (source "Nhập file") until an admin approves it — an import never writes Dữ liệu tổng directly.
            var master = await Task.Run(_data.ReadMaster);
            var masterIx = new MachineIndex(master);
            var dup = new List<DuplicateRow>();
            var fresh = new List<SystemMachine>();
            foreach (var im in imported)
            {
                var i = masterIx.FindCompatible(im.Ids);
                if (i >= 0) dup.Add(new DuplicateRow(im, $"{master[i].Unit ?? "—"} · {master[i].Hostname ?? "—"}"));
                else fresh.Add(im);
            }
            if (fresh.Count > 0) await Task.Run(() => _data.AddPending(fresh.Select(h => new PendingEntry(Clock.Now, "Nhập file", h))));
            await RebuildAsync();
            Status = $"Đọc {read.Count + blank} dòng: {fresh.Count} máy mới vào Chờ duyệt (Duyệt máy)"
                + (dup.Count > 0 ? $"; {dup.Count} máy đã có trong Dữ liệu tổng nên không nhập" : "")
                + (dupes > 0 ? $"; {dupes} dòng trùng máy trong file (giữ dòng đầy đủ hơn)" : "")
                + (blank > 0 ? $"; {blank} dòng trống Thông tin máy tính (bỏ qua)" : "");
            IsBusy = false;
            if (dup.Count > 0) _showDialog(new DuplicateMachinesViewModel(dup, _pickSaveAs));
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
        finally { IsBusy = false; }
    }

    /// <summary>"Máy đã xóa…": rows replaced by approvals or imports, restorable by an admin.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task OpenRemoved()
    {
        var dlg = new RemovedMachinesViewModel(_data, IsAdmin, _pickSaveAs, _confirm, deferLoad: true);
        IsBusy = true;   // until the list is rebuilt: a command started in between would lose its own busy state
        try
        {
            dlg.Apply(await Task.Run(dlg.Fetch));   // the two reads of the dialog, off the UI thread
            _showDialog(dlg);
            await (dlg.RestoreCommand.ExecutionTask ?? Task.CompletedTask);   // closed while a restore runs
            if (dlg.Restored == 0) return;
            await RebuildAsync();
            Status = dlg.Status;
        }
        finally { IsBusy = false; }
    }

    // ---------- Duyệt máy ----------
    private List<PendingScan> _pendingScans = new();
    public ObservableCollection<PendingMachineRow> PendingImport { get; } = new();
    public List<PendingMachineRow> VisiblePending { get; private set; } = new();
    public bool HasPending => PendingImport.Count > 0;
    public string PendingCountText => IsLoaded ? PendingImport.Count.ToString("N0", Vi) : "—";
    public string PendingHeader => $"{PendingImport.Count} máy chờ duyệt — kiểm tra, sửa đơn vị rồi đưa vào Dữ liệu tổng";
    [ObservableProperty] private string _pendingSearch = "";
    [ObservableProperty] private string _pendingSourceFilter = PendingSources[0];
    [ObservableProperty] private string _pendingStateFilter = PendingStates[0];
    [ObservableProperty] private string _pendingUnitFilter = AllUnitsText;
    partial void OnPendingSearchChanged(string value) => FilterPending();
    partial void OnPendingSourceFilterChanged(string value) => FilterPending();
    partial void OnPendingStateFilterChanged(string value) => FilterPending();
    partial void OnPendingUnitFilterChanged(string value) => FilterPending();
    public IReadOnlyList<UnitCount> PendingUnits { get; private set; } = Array.Empty<UnitCount>();

    private List<PendingMachineRow> Ticked => VisiblePending.Where(r => r.IsChecked).ToList();
    private bool _bulkTick;
    /// <summary>Header box: ticks or clears every shown row (null = some ticked).</summary>
    public bool? AllPendingChecked
    {
        get => VisiblePending.Count == 0 || VisiblePending.All(r => !r.IsChecked) ? false : VisiblePending.All(r => r.IsChecked) ? true : null;
        set
        {
            _bulkTick = true;
            foreach (var r in VisiblePending) r.IsChecked = value == true;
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

    /// <summary>Scans first, then queued entries; a row the user already edited keeps its unit and tick.</summary>
    private void RebuildPending(List<PendingEntry> queued)
    {
        var old = PendingImport.ToList();
        var oldIx = new MachineIndex(old.Select(o => new SystemMachine(null, null, o.Ids)).ToList());
        PendingImport.Clear();
        var masterIx = new MachineIndex(_master.ToList());
        void Add(SystemMachine m, string source, string state, DateTimeOffset? ts, bool fromScan, bool edited = false)
        {
            var prev = oldIx.FindCompatible(m.Ids) is var pi and >= 0 ? old[pi] : null;
            var row = new PendingMachineRow(PendingImport.Count + 1, source, state, prev?.Unit ?? m.Unit ?? "", m.Hostname, m.Maker, m.Ids, ts, fromScan, this, edited)
            {
                Current = masterIx.FindCompatible(m.Ids) is var ci and >= 0 ? $"{_master[ci].Unit ?? "—"} · {_master[ci].Hostname ?? "—"}" : "—",
            };
            if (prev != null) row.IsChecked = prev.IsChecked;
            PendingImport.Add(row);
        }
        foreach (var p in _pendingScans)
            Add(p.Machine, "Quét", StateOf(p.FromUnit, p.Change, p.Note, p.Machine.Unit), p.Ts, true);
        var scanIx = new MachineIndex(_pendingScans.Select(p => p.Machine).ToList());
        foreach (var e in queued)
        {
            if (scanIx.FindCompatible(e.Machine.Ids) >= 0) continue;
            // A machine already in Dữ liệu tổng stays only while it still adds something (e.g. a login's proposal).
            var row = masterIx.FindCompatible(e.Machine.Ids) is var mi and >= 0 ? _master[mi] : null;
            DateTimeOffset? at = e.At == default ? null : e.At;
            if (row is null) Add(e.Machine, e.Source, "Máy mới", at, false, e.Edited);
            else if (MachineSystemCompare.Merge(row, e.Machine).Change is { } change) Add(e.Machine, e.Source, "Bổ sung: " + change, at, false, e.Edited);
        }
        OnPropertyChanged(nameof(PendingCountText));
        RebuildPendingUnits();
    }

    /// <summary>After the rows' units changed: the unit filter's choices, the shown rows and "Theo đơn vị".</summary>
    private void RebuildPendingUnits()
    {
        PendingUnits = UnitPick.Count(PendingImport.Select(r => Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit)), MasterDataViewModel.NoUnitText);
        OnPropertyChanged(nameof(PendingUnits));
        FilterPending();
        BuildUnits();
    }

    /// <summary>What the row is: a new machine, a look-alike (which ids match which machine), a unit move or an addition.</summary>
    internal static string StateOf(string? fromUnit, string? change, string? note, string? unit)
    {
        if (fromUnit is not null) return $"Chuyển đơn vị: {fromUnit} → {unit}" + (change is null ? "" : "; bổ sung: " + change);
        if (change is not null) return "Bổ sung: " + change;
        return note ?? "Máy mới";
    }

    private void FilterPending()
    {
        var q = PendingSearch.Trim();
        var state = PendingStateFilter;
        VisiblePending = PendingImport.Where(r =>
            (PendingSourceFilter == PendingSources[0] || r.Source == PendingSourceFilter)
            && (state == PendingStates[0] || r.State.StartsWith(state, StringComparison.Ordinal))
            && UnitPick.Shown(PendingUnitFilter, Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit), PendingUnits)
            && (q.Length == 0 || Has(r.Hostname, q) || Has(r.Unit, q) || Has(r.Maker, q) || Has(r.State, q) || IdHas(r.Ids, q))).ToList();
        var n = 0; foreach (var r in VisiblePending) r.Stt = ++n;
        OnPropertyChanged(nameof(VisiblePending)); OnPropertyChanged(nameof(NoPendingShown));
        RefreshPending();
    }

    internal void RefreshPending()
    {
        if (_bulkTick) return;
        OnPropertyChanged(nameof(AllPendingChecked));
        foreach (var r in PendingImport) r.Recheck();
        OnPropertyChanged(nameof(HasPending)); OnPropertyChanged(nameof(PendingHeader));
        OnPropertyChanged(nameof(PendingRemainingText)); OnPropertyChanged(nameof(ApprovePendingLabel));
        ApprovePendingCommand.NotifyCanExecuteChanged(); AddPendingUnitsCommand.NotifyCanExecuteChanged(); SetUnitCommand.NotifyCanExecuteChanged();
        DiscardPendingCommand.NotifyCanExecuteChanged(); TransferToRepairCommand.NotifyCanExecuteChanged();
    }

    private bool CanApprovePending() => IsAdmin && !IsBusy && MasterError is null && Ticked is { Count: > 0 } t && t.All(r => r.IsOk);
    private bool CanDiscardPending() => IsAdmin && !IsBusy && Ticked.Count > 0;
    private bool CanAddPendingUnits() => !IsBusy && _updateUnits != null && PendingImport.Any(r => !r.IsOk && Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit).Length > 0);
    private bool CanTransfer() => !IsBusy && VisiblePending.Count > 0;

    [RelayCommand(CanExecute = nameof(CanAddPendingUnits))]
    private void AddPendingUnits()
    {
        var add = PendingImport.Where(r => !r.IsOk).Select(r => Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit)).Where(u => u.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u).ToList();
        Error = null; Status = null;
        var merged = UnitList.Merge(AllUnits, add);
        if (_updateUnits!(merged) is { } err) Error = err;
        else { _units = merged; Status = $"Đã thêm {add.Count} đơn vị vào danh sách đơn vị"; }
        OnPropertyChanged(nameof(AllUnits));
        RefreshPending();
    }

    /// <summary>Drops the ticked rows: a scanned machine stays hidden until it is scanned again; a queued row is forgotten.</summary>
    [RelayCommand(CanExecute = nameof(CanDiscardPending))]
    private async Task DiscardPending()
    {
        var ticked = Ticked;
        if (!_confirm($"Bỏ {ticked.Count} máy khỏi danh sách chờ duyệt? Máy quét sẽ hiện lại khi được quét lần sau.")) return;
        var scanIds = ticked.Where(r => r.FromScan).Select(r => r.Ids).ToList();
        var queuedIds = ticked.Where(r => !r.FromScan).Select(r => r.Ids).ToList();
        IsBusy = true;
        try
        {
            try
            {
                await Task.Run(() =>
                {
                    _data.AppendIgnored(scanIds, Clock.Now);
                    _data.RemovePending(queuedIds);
                });
            }
            catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
            await RebuildAsync();
            Status = $"Đã bỏ {ticked.Count} máy khỏi danh sách chờ";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Every ticked row has a listed unit: new machines are added, matched ones replaced (old row to the removed log).</summary>
    [RelayCommand(CanExecute = nameof(CanApprovePending))]
    private Task ApprovePending() => ApproveRows(Ticked);

    private async Task ApproveRows(List<PendingMachineRow> ticked)
    {
        Error = null; Status = null;
        // what the rows say now, read on the UI thread; the data calls below run on a worker
        var picks = ticked.Select(r => (Unit: UnitList.Match(AllUnits, r.Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(r.Unit),
            r.Hostname, r.Maker, r.Ids)).ToList();
        var queuedIds = ticked.Where(r => !r.FromScan).Select(r => r.Ids).ToList();
        IsBusy = true;
        try
        {
            var (err, added, moved, updated) = await Task.Run(() =>
            {
                List<SystemMachine> master;
                try { master = _data.ReadMaster(); } catch (Exception ex) { return (ErrorText.ForUser(ex), 0, 0, 0); }
                var removed = new List<SystemMachine>();
                int added = 0, moved = 0, updated = 0;
                var ix = new MachineIndex(master);
                foreach (var r in picks)
                {
                    var unit = r.Unit;
                    var i = ix.FindCompatible(r.Ids);
                    if (i < 0) { ix.Add(new SystemMachine(unit.Length > 0 ? unit : null, r.Hostname, r.Ids, r.Maker)); added++; continue; }
                    var old = master[i];
                    var now = new SystemMachine(unit.Length > 0 ? unit : old.Unit, r.Hostname ?? old.Hostname, r.Ids, r.Maker ?? old.Maker);
                    if (now == old) continue;
                    removed.Add(old);
                    ix.Replace(i, now);
                    if (!string.Equals(old.Unit, now.Unit, StringComparison.OrdinalIgnoreCase)) moved++; else updated++;
                }
                // removed log first: if the save then fails, a stray entry is harmless and restorable; a lost one is not
                try
                {
                    if (removed.Count > 0) _data.AppendRemoved(removed);
                    _data.SaveMaster(master);
                }
                catch (Exception ex) { return (ErrorText.ForUser(ex), 0, 0, 0); }
                try { _data.RemovePending(queuedIds); } catch (Exception) { }
                return ((string?)null, added, moved, updated);
            });
            if (err != null) { Error = err; return; }
            await RebuildAsync();
            Status = $"Đã đưa {added} máy vào Dữ liệu tổng" + (moved > 0 ? $", chuyển đơn vị {moved} máy" : "") + (updated > 0 ? $", bổ sung thông tin {updated} máy" : "");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void ExportPending()
    {
        if (_pickSaveAs("danh-sach-cho-duyet.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Nguồn", "Trạng thái", "Đơn vị", "Kiểm tra", "Tên máy", "Hãng/Model", "Thông tin máy", "Thời gian" },
                VisiblePending.Select(r => new string?[] { r.Stt.ToString(), r.Source, r.State, r.Unit, r.CheckText, r.Hostname, r.Maker, r.Ids, r.ScannedText }));
            Status = $"Đã xuất {VisiblePending.Count} máy chờ duyệt";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    /// <summary>The pencil of a pending row (admin only): corrected details are saved in the queue, marked "đã sửa",
    /// and are what approving writes. A scanned row is hidden until its next scan and replaced by the corrected one.</summary>
    [RelayCommand(CanExecute = nameof(CanEditPending))]
    private async Task EditPending(PendingMachineRow? row)
    {
        if (row is null || !IsAdmin) return;
        var dlg = new EditPendingViewModel(row);
        if (!_showDialog(dlg) || dlg.Result is not { } m) return;
        Error = null; Status = null;
        var (fromScan, oldIds, source) = (row.FromScan, row.Ids, row.Source);
        IsBusy = true;
        try
        {
            try
            {
                await Task.Run(() =>
                {
                    // the corrected entry is written first: a failure afterwards leaves a duplicate, never a lost machine
                    _data.AddPending(new[] { new PendingEntry(Clock.Now, source, m, Edited: true) });
                    if (fromScan) _data.AppendIgnored(new[] { oldIds }, Clock.Now);
                    // a compatible old entry was replaced by AddPending itself (removing it again would drop the new one too)
                    else if (!MachineSystemCompare.Compatible(oldIds, m.Ids)) _data.RemovePending(new[] { oldIds });
                });
            }
            catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
            await RebuildAsync();
            Status = $"Đã sửa thông tin máy {m.Hostname ?? m.Ids}";
        }
        finally { IsBusy = false; }
    }
    private bool CanEditPending(PendingMachineRow? row) => IsAdmin && !IsBusy;

    /// <summary>Machines were handed over to the repair book.</summary>
    public Action? RepairsAdded { get; set; }

    /// <summary>"Chuyển sang sửa chữa…": a repair intake for the chosen machines, the ticked ones pre-selected.</summary>
    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private void TransferToRepair()
    {
        var dlg = new TransferToRepairViewModel(VisiblePending, AllUnits, _username, _data, _today, SaveAsync);
        if (_showDialog(dlg) && dlg.Saved > 0) { Status = dlg.Status; RepairsAdded?.Invoke(); }
    }
}

/// <summary>One machine waiting for approval.</summary>
public sealed partial class PendingMachineRow : ObservableObject
{
    private readonly MachinesViewModel _owner;
    public PendingMachineRow(int stt, string source, string state, string unit, string? hostname, string? maker, string ids,
        DateTimeOffset? scannedAt, bool fromScan, MachinesViewModel owner, bool edited = false)
    {
        _stt = stt; Source = source; State = state; _unit = unit; Hostname = hostname; Maker = maker; Ids = ids; FromScan = fromScan; _owner = owner; Edited = edited;
        ScannedText = scannedAt?.ToLocalTime().ToString("dd/MM HH:mm");
    }
    [ObservableProperty] private int _stt;
    /// <summary>Where it came from: "Quét", "Đăng nhập", "Nhập file" or "Sổ sửa chữa".</summary>
    public string Source { get; }
    /// <summary>"Máy mới", "Trùng seri máy với …", "Chuyển đơn vị: A → B" or "Bổ sung: + MAC…".</summary>
    public string State { get; }
    /// <summary>Comes from the scan history (dropping hides it until the next scan) rather than from may-cho-duyet.csv.</summary>
    public bool FromScan { get; }
    public string? Hostname { get; }
    public string? Maker { get; }
    public string Ids { get; }
    /// <summary>An admin corrected the details ("đã sửa" pill).</summary>
    public bool Edited { get; }
    public string? ScannedText { get; }
    /// <summary>Unticked at first: one press must never approve thousands of machines by accident (user, 15-12).</summary>
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _owner.RefreshPending();
    /// <summary>The Dữ liệu tổng row it matches ("Unit · Host"), or "—".</summary>
    public string Current { get; init; } = "—";
    /// <summary>A unit move or an addition to a machine already in Dữ liệu tổng (else a new machine).</summary>
    public bool IsChange => State.StartsWith("Chuyển", StringComparison.Ordinal) || State.StartsWith("Bổ sung", StringComparison.Ordinal);
    /// <summary>The short state of the pill.</summary>
    public string Pill => State.StartsWith("Chuyển", StringComparison.Ordinal) ? "Chuyển đơn vị" : State.StartsWith("Bổ sung", StringComparison.Ordinal) ? "Bổ sung"
        : State.StartsWith("Trùng", StringComparison.Ordinal) ? "Trùng" : "Máy mới";
    /// <summary>"Nếu đưa lên thì": what approving this row does.</summary>
    public string Action => Pill switch
    {
        "Chuyển đơn vị" => "Chuyển " + State["Chuyển đơn vị: ".Length..],
        "Bổ sung" => State,
        "Trùng" => State + " — thêm máy mới",
        _ => Installer.Core.Platform.ComputerName.NormalizeUnit(Unit) is { Length: > 0 } u ? "Thêm vào " + u : "Thêm (chưa có đơn vị)",
    };
    [ObservableProperty] private string _unit;
    partial void OnUnitChanged(string value) => _owner.RefreshPending();
    /// <summary>Unit in the list; with no list at all, any non-empty unit (an empty list disables the check).</summary>
    public bool IsOk => _owner.AllUnits.Count == 0 ? Installer.Core.Platform.ComputerName.NormalizeUnit(Unit).Length > 0
        : UnitList.Match(_owner.AllUnits, Unit) is not null;
    public string CheckText => !IsOk ? (Installer.Core.Platform.ComputerName.NormalizeUnit(Unit).Length == 0 ? "⚠ trống" : "⚠ chưa có")
        : "✓ " + (UnitList.Match(_owner.AllUnits, Unit) ?? Installer.Core.Platform.ComputerName.NormalizeUnit(Unit));
    internal void Recheck() { OnPropertyChanged(nameof(IsOk)); OnPropertyChanged(nameof(CheckText)); OnPropertyChanged(nameof(Action)); }
}

/// <summary>One row of Danh sách máy: the comparison plus its number on screen and a tick.</summary>
public sealed partial class MachineRowItem : ObservableObject
{
    private readonly MachinesViewModel _owner;
    private readonly DateOnly _today;
    public MachineRowItem(CompareRow row, MachinesViewModel owner, Attendance? attendance = null, DateOnly today = default)
    { Row = row; _owner = owner; Attendance = attendance; _today = today; }
    public CompareRow Row { get; }
    /// <summary>null in folder mode.</summary>
    public Attendance? Attendance { get; }
    public bool HasAttendance => Attendance != null;
    public string? ActivityText => Attendance is { } a ? Attendance.Text(a.Level) : null;
    public string DaysText => Attendance?.Last is null ? "–" : $"{Attendance.Days} ngày";
    public string LastText => Attendance?.Last is not { } d ? "–" : d == _today ? "Hôm nay" : d.ToString("dd/MM/yyyy");
    public string ScannedText => Row.Scanned?.ToLocalTime().ToString("dd/MM/yyyy") ?? "–";
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _owner.MachineTicked();
}

/// <summary>One figure above Danh sách máy: how many machines are on this often. Clicking filters the list, clicking again shows all.</summary>
public sealed partial class ActivityTile : ObservableObject
{
    private readonly MachinesViewModel _owner;
    public ActivityTile(ActivityLevel level, MachinesViewModel owner) { Level = level; _owner = owner; }
    public ActivityLevel Level { get; }
    public string Label => Attendance.Text(Level);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText))] private int _count;
    public string CountText => _owner.IsLoaded || Count > 0 ? Count.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) : "—";
    internal void Refresh() => OnPropertyChanged(nameof(CountText));
    [ObservableProperty] private bool _isSelected;
    [RelayCommand] private void Toggle() => _owner.MachineActivityFilter = IsSelected ? MachinesViewModel.ActivityFilters[0] : Label;
}
