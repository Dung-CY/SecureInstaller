using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>A dialog hosted by the app's dialog window: <see cref="Close"/> is set by the window (true = confirmed).</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public Action<bool>? Close { get; set; }
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;
    [RelayCommand] private void Cancel() => Close?.Invoke(false);
}

public sealed partial class RemovedRow : ObservableObject
{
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
    private readonly string _path;
    private readonly MasterDb _db;
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private List<RemovedRow> _all = new();

    public RemovedMachinesViewModel(string removedPath, MasterDb db, bool isAdmin, Func<string, string?> pickSaveAs, Func<string, bool> confirm)
    {
        _path = removedPath; _db = db; IsAdmin = isAdmin; _pickSaveAs = pickSaveAs; _confirm = confirm;
        _to = DateTime.Today; _from = DateTime.Today.AddMonths(-3);
        Reload();
    }

    public bool IsAdmin { get; }
    public string? AdminOnlyTip => IsAdmin ? null : MachinesViewModel.AdminOnly;
    public int Restored { get; private set; }
    public List<RemovedRow> Rows { get; private set; } = new();
    public IReadOnlyList<string> UnitFilters { get; private set; } = new[] { MachinesViewModel.AllUnitsText };
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _unitFilter = MachinesViewModel.AllUnitsText;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    partial void OnSearchChanged(string value) => Filter();
    partial void OnUnitFilterChanged(string value) => Filter();
    partial void OnFromChanged(DateTime? value) => Filter();
    partial void OnToChanged(DateTime? value) => Filter();
    public string RestoreLabel => $"Khôi phục {Rows.Count(r => r.IsChecked)} máy đã tích";

    private void Reload()
    {
        List<SystemMachine> master;
        try { master = _db.Read(); } catch (Exception ex) { Error = ErrorText.ForUser(ex); master = new(); }
        var ix = new MachineIndex(master);
        string Now(SystemMachine m) => ix.FindCompatible(m.Ids) is var i and >= 0 && master[i] is var cur
            ? (cur == m ? "Đang dùng đúng dòng này" : $"{cur.Unit} · {cur.Hostname ?? "(chưa có tên máy)"}")
            : "Không còn — khôi phục sẽ thêm lại máy";
        _all = MasterStore.ReadRemoved(_path).OrderByDescending(r => r.At).Select(r => new RemovedRow(r.At, r.Machine, Now(r.Machine))).ToList();
        foreach (var r in _all) r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RemovedRow.IsChecked)) Changed(); };
        UnitFilters = new[] { MachinesViewModel.AllUnitsText }.Concat(_all.Select(r => r.Machine.Unit).OfType<string>().Where(u => u.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u)).ToList();
        OnPropertyChanged(nameof(UnitFilters));
        Filter();
    }

    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => (UnitFilter == MachinesViewModel.AllUnitsText || string.Equals(r.Machine.Unit, UnitFilter, StringComparison.OrdinalIgnoreCase))
            && (From is not { } f || r.At == default || r.At.ToLocalTime().Date >= f.Date)
            && (To is not { } t || r.At == default || r.At.ToLocalTime().Date <= t.Date)
            && (q.Length == 0 || MachinesViewModel.Has(r.Machine.Hostname, q) || MachinesViewModel.Has(r.Machine.Unit, q)
                || MachineSystemCompare.Canon(r.Machine.Ids).Contains(MachineSystemCompare.Canon(q), StringComparison.Ordinal))).ToList();
        OnPropertyChanged(nameof(Rows));
        Changed();
    }

    private void Changed() { OnPropertyChanged(nameof(RestoreLabel)); RestoreCommand.NotifyCanExecuteChanged(); }
    private bool CanRestore() => IsAdmin && Rows.Any(r => r.IsChecked);

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void Restore()
    {
        var picked = Rows.Where(r => r.IsChecked).ToList();
        if (!_confirm($"Khôi phục {picked.Count} máy vào Dữ liệu tổng? Dòng đang có của các máy đó sẽ chuyển sang danh sách đã xóa.")) return;
        Error = null; Status = null;
        try
        {
            var master = _db.Read();
            var displaced = picked.Select(r => MasterStore.Restore(master, r.Machine)).OfType<SystemMachine>().ToList();
            _db.Save(master);
            MasterStore.AppendRemoved(_path, displaced);
            Restored += picked.Count;
            Status = $"Đã khôi phục {picked.Count} máy vào Dữ liệu tổng";
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Reload();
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

public sealed partial class TransferRow : ObservableObject
{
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
    private readonly string _receiver, _repairPath;

    public TransferToRepairViewModel(IEnumerable<PendingMachineRow> pending, IReadOnlyList<string> units, string receiver, string repairPath,
        Func<DateTime> today)
    {
        _receiver = receiver; _repairPath = repairPath;
        _all = pending.Select(p => new TransferRow(p, Changed)).ToList();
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
    private List<TransferRow> Picked => Rows.Where(r => r.IsChecked).ToList();

    private void Filter()
    {
        var q = Search.Trim();
        Rows = _all.Where(r => string.Equals(r.Unit, Unit, StringComparison.OrdinalIgnoreCase)
            && (q.Length == 0 || MachinesViewModel.Has(r.Hostname, q) || MachinesViewModel.Has(r.Maker, q)
                || MachineSystemCompare.Canon(r.Ids).Contains(MachineSystemCompare.Canon(q), StringComparison.Ordinal))).ToList();
        OnPropertyChanged(nameof(Rows));
        Changed();
    }

    private void Changed() { OnPropertyChanged(nameof(SaveLabel)); SaveCommand.NotifyCanExecuteChanged(); }
    private bool CanSave() => Picked.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        Error = null;
        var picked = Picked;
        if (ReceivedDate is not { } date) { Error = "Chọn ngày nhận"; return; }
        if (date.Date > DateTime.Today) { Error = "Ngày nhận không được sau hôm nay"; return; }
        if (picked.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Reason)) is { } miss)
        { Error = $"Nhập lý do sửa chữa cho máy {miss.Hostname ?? miss.Ids}"; return; }
        static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        try
        {
            foreach (var r in picked)
                RepairStore.Upsert(_repairPath, new RepairRecord(Guid.NewGuid().ToString("N"), Unit, r.Hostname, r.Ids, date.Date, _receiver,
                    r.Reason.Trim(), Opt(Repairer), Opt(Phone), Opt(Note), null, null, r.Maker));
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Saved = picked.Count;
        Status = $"Đã tiếp nhận {picked.Count} máy của {Unit} vào Sửa chữa, cài đặt";
        Close?.Invoke(true);
    }
}
