using Installer.Core.Platform;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>A dialog hosted by the app's dialog window: <see cref="Close"/> is set by the window (true = confirmed).</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public Action<bool>? Close { get; set; }
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;
    [RelayCommand] private void Cancel() => Close?.Invoke(false);

    /// <summary>The rows on screen (after filters), numbered from 1, each with a tick.</summary>
    protected abstract IEnumerable<ITickRow> Shown { get; }
    private bool _bulk;
    /// <summary>Header box: ticks or clears every shown row (null = some ticked).</summary>
    public bool? AllChecked
    {
        get => !Shown.Any() || Shown.All(r => !r.IsChecked) ? false : Shown.All(r => r.IsChecked) ? true : null;
        set { _bulk = true; foreach (var r in Shown) r.IsChecked = value == true; _bulk = false; Ticked(); }
    }
    /// <summary>A tick changed (row or header): refresh labels and commands.</summary>
    protected void Ticked() { if (_bulk) return; OnPropertyChanged(nameof(AllChecked)); OnTicked(); }
    protected virtual void OnTicked() { }
    protected static void Number(IEnumerable<ITickRow> rows) { var n = 0; foreach (var r in rows) r.Stt = ++n; }
}

public interface ITickRow
{
    bool IsChecked { get; set; }
    int Stt { get; set; }
}

/// <summary>The shown rows of a list: numbers them from 1, drives the select-all header box, and gives the rows to act on.
/// Showing new rows (a filter or reload) clears the ticks.</summary>
public sealed class TickSet<T> : ObservableObject where T : ObservableObject, ITickRow
{
    private readonly Action? _changed;
    private bool _bulk;
    public TickSet(Action? changed = null) => _changed = changed;
    public List<T> Rows { get; private set; } = new();
    public void Show(IEnumerable<T> rows)
    {
        foreach (var r in Rows) r.PropertyChanged -= OnRow;
        Rows = rows.ToList();
        var n = 0;
        foreach (var r in Rows) { r.Stt = ++n; r.PropertyChanged += OnRow; }
        OnPropertyChanged(nameof(Rows));
        Changed();
    }
    public bool? AllChecked
    {
        get => Rows.Count == 0 || Rows.All(r => !r.IsChecked) ? false : Rows.All(r => r.IsChecked) ? true : null;
        set { _bulk = true; foreach (var r in Rows) r.IsChecked = value == true; _bulk = false; Changed(); }
    }
    public int TickedCount => Rows.Count(r => r.IsChecked);
    public List<T> Ticked => Rows.Where(r => r.IsChecked).ToList();
    private void OnRow(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(ITickRow.IsChecked)) Changed(); }
    private void Changed()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(AllChecked)); OnPropertyChanged(nameof(TickedCount));
        _changed?.Invoke();
    }
}

public sealed partial class RemovedRow : ObservableObject, ITickRow
{
    [ObservableProperty] private int _stt;
    public RemovedRow(DateTimeOffset at, SystemMachine machine, string now) { At = at; Machine = machine; NowText = now; }
    public DateTimeOffset At { get; }
    public SystemMachine Machine { get; }
    public string AtText => At == default ? "" : At.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    /// <summary>What Dữ liệu tổng holds for this machine now, so the admin sees what a restore replaces.</summary>
    public string NowText { get; }
    [ObservableProperty] private bool _isChecked;
}

/// <summary>
/// "Máy đã xóa khỏi Dữ liệu tổng": the rows approvals and imports replaced (danh-sach-bi-xoa.csv). An admin restores
/// ticked rows; the row they replace goes to the log in turn, so a restore can itself be undone.
/// </summary>
public sealed partial class RemovedMachinesViewModel : DialogViewModel
{
    private readonly IMachineData _data;
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private List<RemovedRow> _all = new();

    /// <param name="deferLoad">The caller reads with <see cref="Fetch"/> off the UI thread and shows it with <see cref="Apply"/>.</param>
    public RemovedMachinesViewModel(IMachineData data, bool isAdmin, Func<string, string?> pickSaveAs, Func<string, bool> confirm, bool deferLoad = false)
    {
        _data = data; IsAdmin = isAdmin; _pickSaveAs = pickSaveAs; _confirm = confirm;
        _to = Clock.Today; _from = Clock.Today.AddMonths(-3);
        if (!deferLoad) Reload();
    }

    public bool IsAdmin { get; }
    public string? AdminOnlyTip => IsAdmin ? null : MachinesViewModel.AdminOnly;
    public int Restored { get; private set; }
    public List<RemovedRow> Rows { get; private set; } = new();
    public IReadOnlyList<UnitCount> Units { get; private set; } = Array.Empty<UnitCount>();
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _unitFilter = MachinesViewModel.AllUnitsText;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    partial void OnSearchChanged(string value) => Filter();
    partial void OnUnitFilterChanged(string value) => Filter();
    partial void OnFromChanged(DateTime? value) => Filter();
    partial void OnToChanged(DateTime? value) => Filter();
    public string RestoreLabel => $"Khôi phục {Rows.Count(r => r.IsChecked)} máy đã tích";

    /// <summary>What a reload reads (safe on a worker thread, touches nothing on screen).</summary>
    internal sealed record Read(List<SystemMachine> Master, string? MasterError, List<(DateTimeOffset At, SystemMachine Machine)>? Removed, string? RemovedError);

    internal Read Fetch()
    {
        List<SystemMachine> master; string? masterError = null;
        try { master = _data.ReadMaster(); } catch (Exception ex) { masterError = ErrorText.ForUser(ex); master = new(); }
        try { return new(master, masterError, _data.ReadRemoved(), null); }
        catch (Exception ex) { return new(master, masterError, null, ErrorText.ForUser(ex)); }
    }

    private void Reload() => Apply(Fetch());
    private async Task ReloadAsync() => Apply(await Task.Run(Fetch));

    internal void Apply(Read read)
    {
        var master = read.Master;
        if (read.MasterError != null) Error = read.MasterError;
        var ix = new MachineIndex(master);
        string Now(SystemMachine m) => ix.FindCompatible(m.Ids) is var i and >= 0 && master[i] is var cur
            ? (cur == m ? "Đang dùng đúng dòng này" : $"{cur.Unit} · {cur.Hostname ?? "(chưa có tên máy)"}")
            : "Không còn — khôi phục sẽ thêm lại máy";
        if (read.Removed is not { } removed) { Error = read.RemovedError; return; }   // the rows on screen stay
        _all = removed.OrderByDescending(r => r.At).Select(r => new RemovedRow(r.At, r.Machine, Now(r.Machine))).ToList();
        foreach (var r in _all) r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RemovedRow.IsChecked)) Ticked(); };
        Units = UnitPick.Count(_all.Select(r => r.Machine.Unit));
        OnPropertyChanged(nameof(Units));
        Filter();
    }

    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => UnitPick.Shown(UnitFilter, r.Machine.Unit, Units)
            && (From is not { } f || r.At == default || r.At.ToLocalTime().Date >= f.Date)
            && (To is not { } t || r.At == default || r.At.ToLocalTime().Date <= t.Date)
            && (q.Length == 0 || MachinesViewModel.Has(r.Machine.Hostname, q) || MachinesViewModel.Has(r.Machine.Unit, q)
                || MachineSystemCompare.Canon(r.Machine.Ids).Contains(MachineSystemCompare.Canon(q), StringComparison.Ordinal))).ToList();
        Number(Rows);
        OnPropertyChanged(nameof(Rows));
        Ticked();
    }

    protected override IEnumerable<ITickRow> Shown => Rows;
    protected override void OnTicked() { OnPropertyChanged(nameof(RestoreLabel)); RestoreCommand.NotifyCanExecuteChanged(); }
    private bool CanRestore() => IsAdmin && Rows.Any(r => r.IsChecked);

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task Restore()
    {
        var picked = Rows.Where(r => r.IsChecked).ToList();
        if (!_confirm($"Khôi phục {picked.Count} máy vào Dữ liệu tổng? Dòng đang có của các máy đó sẽ chuyển sang danh sách đã xóa.")) return;
        Error = null; Status = null;
        var machines = picked.Select(r => r.Machine).ToList();
        try
        {
            await Task.Run(() =>
            {
                var master = _data.ReadMaster();
                var displaced = machines.Select(m => MasterStore.Restore(master, m)).OfType<SystemMachine>().ToList();
                // removed log first: a failed save then leaves a harmless stray entry, never a lost row
                if (displaced.Count > 0) _data.AppendRemoved(displaced);
                _data.SaveMaster(master);
            });
            Restored += picked.Count;
            Status = $"Đã khôi phục {picked.Count} máy vào Dữ liệu tổng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        await ReloadAsync();
    }

    [RelayCommand]
    private void Export()
    {
        if (_pickSaveAs("may-da-xoa.csv") is not { Length: > 0 } path) return;
        try
        {
            CsvExporter.ExportTable(path, new[] { "Thời gian xóa", "Đơn vị", "Tên máy", "Hãng/Model", "Thông tin máy", "Hiện trong Dữ liệu tổng" },
                Rows.Select(r => new string?[] { r.AtText, r.Machine.Unit, r.Machine.Hostname, r.Machine.Maker, r.Machine.Ids, r.NowText }));
            Status = $"Đã xuất {Rows.Count} dòng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }
}

public sealed partial class TransferRow : ObservableObject, ITickRow
{
    [ObservableProperty] private int _stt;
    public TransferRow(PendingMachineRow p, Action changed)
    {
        Hostname = p.Hostname; Maker = p.Maker; Ids = p.Ids; Unit = Installer.Core.Platform.ComputerName.NormalizeUnit(p.Unit);
        _isChecked = p.IsChecked; _changed = changed;
    }
    private readonly Action _changed;
    public string? Hostname { get; }
    public string? Maker { get; }
    public string Ids { get; }
    public string Unit { get; }
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _changed();
    [ObservableProperty] private string _reason = "";
}

/// <summary>
/// "Chuyển máy sang Sửa chữa, cài đặt": one intake for one unit, like the repair screen — shared date, repairer, phone and
/// note, one reason per machine, the logged-in account as receiver. The machines stay in Chờ duyệt.
/// </summary>
public sealed partial class TransferToRepairViewModel : DialogViewModel
{
    private readonly List<TransferRow> _all;
    private readonly string _receiver;
    private readonly IMachineData _data;
    private readonly Func<Action, Task> _save;

    public TransferToRepairViewModel(IReadOnlyList<PendingMachineRow> pending, IReadOnlyList<string> units, string receiver, IMachineData data,
        Func<DateTime> today, Func<Action, Task>? save = null)
    {
        _save = save ?? (a => Task.Run(a));
        _receiver = receiver; _data = data;
        _all = pending.Select(p => new TransferRow(p, Ticked)).ToList();
        Units = _all.Select(r => r.Unit).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u).ToList();
        _receivedDate = today().Date;
        _unit = _all.FirstOrDefault(r => r.IsChecked && r.Unit.Length > 0)?.Unit ?? Units.FirstOrDefault() ?? "";
        Filter();
    }

    public List<string> Units { get; }
    public string ReceiverText => $"Người tiếp nhận: {_receiver} (tài khoản đang đăng nhập)";
    public int Saved { get; private set; }
    public List<TransferRow> Rows { get; private set; } = new();
    [ObservableProperty] private string _unit;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private DateTime? _receivedDate;
    [ObservableProperty] private string _repairer = "";
    [ObservableProperty] private string _phone = "";
    [ObservableProperty] private string _note = "";
    partial void OnUnitChanged(string value) => Filter();
    partial void OnSearchChanged(string value) => Filter();
    public string SaveLabel => $"Tiếp nhận {Picked.Count} máy";
    public string TickedText => $"Đã tích {Picked.Count:N0} / {Rows.Count:N0} máy";
    private List<TransferRow> Picked => Rows.Where(r => r.IsChecked).ToList();

    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => string.Equals(r.Unit, Unit, StringComparison.OrdinalIgnoreCase)
            && (q.Length == 0 || MachinesViewModel.Has(r.Hostname, q) || MachinesViewModel.Has(r.Maker, q)
                || MachineSystemCompare.Canon(r.Ids).Contains(MachineSystemCompare.Canon(q), StringComparison.Ordinal))).ToList();
        Number(Rows);
        OnPropertyChanged(nameof(Rows));
        Ticked();
    }

    protected override IEnumerable<ITickRow> Shown => Rows;
    protected override void OnTicked() { OnPropertyChanged(nameof(SaveLabel)); OnPropertyChanged(nameof(TickedText)); SaveCommand.NotifyCanExecuteChanged(); }
    private bool CanSave() => Picked.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        Error = null;
        var picked = Picked;
        if (ReceivedDate is not { } date) { Error = "Chọn ngày nhận"; return; }
        if (date.Date > Clock.Today) { Error = "Ngày nhận không được sau hôm nay"; return; }
        if (picked.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Reason)) is { } miss)
        { Error = $"Nhập lý do sửa chữa cho máy {miss.Hostname ?? miss.Ids}"; return; }
        static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var records = picked.Select(r => new RepairRecord(Guid.NewGuid().ToString("N"), Unit, r.Hostname, r.Ids, date.Date, _receiver,
            r.Reason.Trim(), Opt(Repairer), Opt(Phone), Opt(Note), null, null, r.Maker)).ToList();
        try { await _save(() => { foreach (var rec in records) _data.UpsertRepair(rec); }); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Saved = picked.Count;
        Status = $"Đã tiếp nhận {picked.Count} máy của {Unit} vào Sửa chữa, cài đặt";
        Close?.Invoke(true);
    }
}

public sealed partial class MasterRow : ObservableObject, ITickRow
{
    public MasterRow(SystemMachine machine, Action changed) { Machine = machine; _changed = changed; }
    private readonly Action _changed;
    public SystemMachine Machine { get; }
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _changed();
}

/// <summary>
/// "Dữ liệu tổng": every approved machine, read straight from the vault file (no scan history needed), with search,
/// unit filter, ticks and CSV export of the ticked rows (or of every shown row when none is ticked).
/// </summary>
public sealed partial class MasterDataViewModel : DialogViewModel
{
    public const string NoUnitText = "(Chưa có đơn vị)";
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool>? _confirm;
    private readonly Func<List<SystemMachine>, Task<string?>>? _delete;
    private readonly List<MasterRow> _all;

    /// <param name="delete">Admin only (null hides the button): removes the machines from Dữ liệu tổng, returns an error or null.</param>
    public MasterDataViewModel(IEnumerable<SystemMachine> master, Func<string, string?> pickSaveAs,
        Func<string, bool>? confirm = null, Func<List<SystemMachine>, Task<string?>>? delete = null)
    {
        _pickSaveAs = pickSaveAs; _confirm = confirm; _delete = delete;
        _all = master.Select(m => new MasterRow(m, Ticked)).ToList();
        Filter();
    }

    public bool CanDelete => _delete != null;
    public string DeleteLabel => Rows.Any(r => r.IsChecked) ? $"Xóa {Rows.Count(r => r.IsChecked)} máy đã tích" : "Xóa máy đã tích";

    /// <summary>Admin: the ticked machines leave Dữ liệu tổng (kept in "Máy đã xóa…", restorable) after a confirm.</summary>
    [RelayCommand]
    private async Task Delete()
    {
        var ticked = Rows.Where(r => r.IsChecked).ToList();
        if (_delete is null || ticked.Count == 0) return;
        if (_confirm?.Invoke($"Xóa {ticked.Count} máy khỏi Dữ liệu tổng?\nCác máy này chuyển sang \"Máy đã xóa…\" và khôi phục lại được.") == false) return;
        Error = null; Status = null;
        if (await _delete(ticked.Select(r => r.Machine).ToList()) is { } err) { Error = err; return; }
        foreach (var r in ticked) _all.Remove(r);
        OnPropertyChanged(nameof(Units));
        Filter();
        Status = $"Đã xóa {ticked.Count} máy khỏi Dữ liệu tổng";
    }

    public List<MasterRow> Rows { get; private set; } = new();
    public IReadOnlyList<UnitCount> Units => UnitPick.Count(_all.Select(r => r.Machine.Unit), NoUnitText);
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _unitFilter = MachinesViewModel.AllUnitsText;
    partial void OnSearchChanged(string value) => Filter();
    partial void OnUnitFilterChanged(string value) => Filter();
    public string CountText => $"Đang thấy {Rows.Count:N0} / {_all.Count:N0} máy";
    public string ExportLabel => Rows.Any(r => r.IsChecked) ? $"Xuất {Rows.Count(r => r.IsChecked)} máy đã tích (CSV)…" : $"Xuất {Rows.Count} máy đang thấy (CSV)…";

    /// <summary>Column the rows are sorted by ("unit", "host", "maker"; null = as stored) and its direction.</summary>
    private string? _sortBy;
    private bool _sortDown;
    public string UnitHeader => "Đơn vị" + Mark("unit");
    public string HostHeader => "Máy" + Mark("host");
    public string MakerHeader => "Hãng" + Mark("maker");
    private string Mark(string col) => _sortBy != col ? "" : _sortDown ? " ▼" : " ▲";

    /// <summary>A click on a column name: sorts by it, a second click reverses.</summary>
    [RelayCommand]
    private void SortBy(string col)
    {
        (_sortBy, _sortDown) = (col, _sortBy == col && !_sortDown);
        OnPropertyChanged(nameof(UnitHeader)); OnPropertyChanged(nameof(HostHeader)); OnPropertyChanged(nameof(MakerHeader));
        Filter();
    }

    private void Filter()
    {
        var q = Search.Trim();
        var units = Units;
        IEnumerable<MasterRow> all = _all;
        if (_sortBy is { } col)
        {
            Func<MasterRow, string> key = col switch { "host" => r => r.Machine.Hostname ?? "", "maker" => r => r.Machine.Maker ?? "", _ => r => r.Machine.Unit ?? "" };
            var cmp = StringComparer.Create(CultureInfo.GetCultureInfo("vi-VN"), CompareOptions.IgnoreCase | CompareOptions.StringSort);
            all = _sortDown ? all.OrderByDescending(key, cmp) : all.OrderBy(key, cmp);
        }
        Rows = all.Where(r => (UnitFilter == NoUnitText ? string.IsNullOrWhiteSpace(r.Machine.Unit) : UnitPick.Shown(UnitFilter, r.Machine.Unit, units))
            && (q.Length == 0 || MachinesViewModel.Has(r.Machine.Hostname, q) || MachinesViewModel.Has(r.Machine.Unit, q) || MachinesViewModel.Has(r.Machine.Maker, q)
                || (MachineSystemCompare.Canon(q) is { Length: >= 2 } c && MachineSystemCompare.Canon(r.Machine.Ids).Contains(c, StringComparison.Ordinal)))).ToList();
        Number(Rows);
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(CountText));
        Ticked();
    }

    protected override IEnumerable<ITickRow> Shown => Rows;
    protected override void OnTicked() { OnPropertyChanged(nameof(ExportLabel)); OnPropertyChanged(nameof(DeleteLabel)); }

    [RelayCommand]
    private void Export()
    {
        if (_pickSaveAs("du-lieu-tong.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        var rows = Rows.Any(r => r.IsChecked) ? Rows.Where(r => r.IsChecked).ToList() : Rows;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Đơn vị", "Tên máy", "Hãng/Model", "Thông tin máy" },
                rows.Select((r, i) => new string?[] { (i + 1).ToString(CultureInfo.InvariantCulture), r.Machine.Unit, r.Machine.Hostname, r.Machine.Maker, r.Machine.Ids }));
            Status = $"Đã xuất {rows.Count} máy của Dữ liệu tổng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }
}

public sealed partial class DuplicateRow : ObservableObject, ITickRow
{
    public DuplicateRow(SystemMachine machine, string inMaster) { Machine = machine; InMaster = inMaster; }
    /// <summary>The row as read from the imported file.</summary>
    public SystemMachine Machine { get; }
    /// <summary>The Dữ liệu tổng row it matches ("Đơn vị · Tên máy").</summary>
    public string InMaster { get; }
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
    internal Action? Changed { get; set; }
}

/// <summary>"Máy trùng": rows of an imported file that are already in Dữ liệu tổng, so they were not imported. View and export only.</summary>
public sealed partial class DuplicateMachinesViewModel : DialogViewModel
{
    private readonly Func<string, string?> _pickSaveAs;

    public DuplicateMachinesViewModel(IEnumerable<DuplicateRow> rows, Func<string, string?> pickSaveAs)
    {
        _pickSaveAs = pickSaveAs;
        Rows = rows.ToList();
        foreach (var r in Rows) r.Changed = Ticked;
        Number(Rows);
    }

    public List<DuplicateRow> Rows { get; }
    public string CountText => $"{Rows.Count:N0} máy đã có trong Dữ liệu tổng nên không nhập";
    public string ExportLabel => Rows.Any(r => r.IsChecked) ? $"Xuất {Rows.Count(r => r.IsChecked)} máy đã tích (CSV)…" : $"Xuất {Rows.Count} máy (CSV)…";
    protected override IEnumerable<ITickRow> Shown => Rows;
    protected override void OnTicked() => OnPropertyChanged(nameof(ExportLabel));

    [RelayCommand]
    private void Export()
    {
        if (_pickSaveAs("may-trung.csv") is not { Length: > 0 } path) return;
        Error = null; Status = null;
        var rows = Rows.Any(r => r.IsChecked) ? Rows.Where(r => r.IsChecked).ToList() : Rows;
        try
        {
            CsvExporter.ExportTable(path, new[] { "STT", "Đơn vị", "Tên máy", "Hãng/Model", "Thông tin máy", "Trùng với (Dữ liệu tổng)" },
                rows.Select((r, i) => new string?[] { (i + 1).ToString(CultureInfo.InvariantCulture), r.Machine.Unit, r.Machine.Hostname, r.Machine.Maker, r.Machine.Ids, r.InMaster }));
            Status = $"Đã xuất {rows.Count} máy trùng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }
}

public sealed partial class AddToQueueRow : ObservableObject, ITickRow
{
    public AddToQueueRow(PackageEntry package, string state, bool inQueue) { Package = package; State = inQueue ? "Đã trong hàng đợi" : state; InQueue = inQueue; _isChecked = inQueue; }
    public PackageEntry Package { get; }
    public string State { get; }
    /// <summary>Already waiting (or running) in the queue: shown ticked and locked.</summary>
    public bool InQueue { get; }
    public bool CanTick => !InQueue;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
    internal Action? Changed { get; set; }
}

/// <summary>"Thêm phần mềm vào hàng đợi": tick packages to append to the running install queue.</summary>
public sealed partial class AddToQueueViewModel : DialogViewModel
{
    private readonly List<AddToQueueRow> _all;
    public AddToQueueViewModel(IEnumerable<AddToQueueRow> rows)
    {
        _all = rows.ToList();
        foreach (var r in _all) r.Changed = Ticked;
        Filter();
    }

    public List<AddToQueueRow> Rows { get; private set; } = new();
    [ObservableProperty] private string _search = "";
    partial void OnSearchChanged(string value) => Filter();
    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => q.Length == 0 || MachinesViewModel.Has(r.Package.Name, q)).ToList();
        Number(Rows);
        OnPropertyChanged(nameof(Rows));
        Ticked();
    }

    public List<PackageEntry> Picked => _all.Where(r => r.IsChecked && !r.InQueue).Select(r => r.Package).ToList();
    public string ConfirmLabel => Picked.Count > 0 ? $"Thêm {Picked.Count} phần mềm" : "Thêm phần mềm";
    protected override IEnumerable<ITickRow> Shown => Rows.Where(r => !r.InQueue);
    protected override void OnTicked() { OnPropertyChanged(nameof(ConfirmLabel)); ConfirmCommand.NotifyCanExecuteChanged(); }

    private bool CanConfirm() => Picked.Count > 0;
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Close?.Invoke(true);
}

/// <summary>One package that can join the bundle: what the admin needs to pick it (icon, id, newest version, kind, size).</summary>
public sealed partial class AddToBundleRow(BundlePickRow pick, byte[]? icon, string version, string typeText, string sizeText, bool hidden) : ObservableObject, ITickRow
{
    public BundlePickRow Pick => pick;
    public byte[]? Icon => icon;
    public string Name => pick.Name;
    public string Id => pick.PackageId;
    public string Version => version;
    public string TypeText => typeText;
    public string SizeText => sizeText;
    public string VersionsText => pick.Versions.Count > 2 ? $"{pick.Versions.Count - 1} phiên bản trong kho" : "";
    public string? Note => hidden ? "Đang ẩn khỏi danh sách cài" : null;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    internal Action? Changed { get; set; }
    partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
}

/// <summary>"+ Thêm phần mềm vào bộ": tick the software to append to the bundle, in list order.</summary>
public sealed partial class AddToBundleViewModel : DialogViewModel
{
    private readonly List<AddToBundleRow> _all;
    public AddToBundleViewModel(string bundleName, IEnumerable<AddToBundleRow> rows)
    {
        Title = string.IsNullOrWhiteSpace(bundleName) ? "Thêm phần mềm vào bộ" : $"Thêm phần mềm vào bộ {bundleName}";
        _all = rows.ToList();
        foreach (var r in _all) r.Changed = Ticked;
        Filter();
    }

    public string Title { get; }
    public List<AddToBundleRow> Rows { get; private set; } = new();
    [ObservableProperty] private string _search = "";
    partial void OnSearchChanged(string value) => Filter();
    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => q.Length == 0 || MachinesViewModel.Has(r.Name, q) || MachinesViewModel.Has(r.Id, q)).ToList();
        Number(Rows);
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(IsEmpty));
        Ticked();
    }
    public bool IsEmpty => Rows.Count == 0;

    public List<AddToBundleRow> Picked => _all.Where(r => r.IsChecked).ToList();
    public string ConfirmLabel => Picked.Count > 0 ? $"Thêm {Picked.Count} phần mềm" : "Thêm phần mềm";
    public string PickedText => Picked.Count > 0 ? "Đã chọn: " + string.Join(", ", Picked.Select(r => r.Name)) : "Tích phần mềm cần thêm; chúng được cài sau các phần mềm đã có trong bộ.";
    protected override IEnumerable<ITickRow> Shown => Rows;
    protected override void OnTicked() { OnPropertyChanged(nameof(ConfirmLabel)); OnPropertyChanged(nameof(PickedText)); ConfirmCommand.NotifyCanExecuteChanged(); }

    private bool CanConfirm() => Picked.Count > 0;
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Close?.Invoke(true);
}
