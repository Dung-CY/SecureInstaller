using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>One identifier slot shown in a search hit: "chưa có" (muted) when the machine does not have it.</summary>
public sealed record IdCell(string Label, string Value, bool Missing);

/// <summary>A machine in the search drop-down: title (đơn vị · tên máy), a badge (completeness, repairs) and the 3 identifiers.</summary>
public sealed record MachineHit(SystemMachine Machine, string Title, string Badge, IdCell Serial, IdCell Mac, IdCell Disk, bool IsThisMachine);

/// <summary>One repair as a grid row; Over = took (or is taking) more than 3 days.</summary>
public sealed record RepairRow(RepairRecord Record, string Unit, string Host, string IdsText, string Reason, string Receiver,
    string Repairer, string Phone, string RepairerPhone, string Note, string In, string Out, string DaysText, bool Over);

/// <summary>
/// "Sổ sửa chữa máy": one screen with the intake form (search Dữ liệu tổng in one box, or type a machine by hand) on the
/// left and the overview of open repairs on the right; "Lịch sử sửa chữa" opens a box to look up and export every repair.
/// Any account except a guest can use it; the logged-in account is recorded as the receiver.
/// </summary>
public partial class RepairViewModel : ObservableObject
{
    public static readonly string[] OverviewStatuses = { "Đang sửa", "Đã xong", "Tất cả" };
    public static readonly string[] HistoryStatuses = { "Mọi trạng thái", "Đang sửa", "Đã xong" };
    public const string AllUnits = "Tất cả đơn vị";

    private readonly string _masterPath, _repairPath;
    private readonly SystemMachine? _thisMachine;
    private readonly Func<DateTime> _today;
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private readonly Action _onBack;
    private List<SystemMachine> _master = new();
    private List<RepairRecord> _records = new();
    private bool _settingSearch;

    public RepairViewModel(string masterPath, string repairPath, string receiver, SystemMachine? thisMachine,
        Func<DateTime> today, Func<string, string?> pickSaveAs, Func<string, bool> confirm, Action onBack)
    {
        _masterPath = masterPath; _repairPath = repairPath; _thisMachine = thisMachine; _today = today;
        _pickSaveAs = pickSaveAs; _confirm = confirm; _onBack = onBack;
        Receiver = receiver;
        var t = Today;
        _receivedDate = t; _returnDate = t; _historyFrom = t.AddMonths(-3); _historyTo = t;
        Reload();
    }

    private DateTime Today => _today().Date;
    public string Receiver { get; }
    public string ReceiverText => $"Đăng nhập: {Receiver} — tự ghi là người tiếp nhận";
    public IReadOnlyList<string> OverviewStatusOptions => OverviewStatuses;
    public IReadOnlyList<string> HistoryStatusOptions => HistoryStatuses;
    public List<string> UnitOptions { get; private set; } = new() { AllUnits };

    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;

    private void Reload()
    {
        _master = MasterStore.Read(_masterPath);
        _records = RepairStore.Read(_repairPath);
        UnitOptions = new[] { AllUnits }.Concat(_records.Select(r => r.Unit).Concat(_master.Select(m => m.Unit))
            .OfType<string>().Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u)).ToList();
        OnPropertyChanged(nameof(UnitOptions));
        RefreshOverview();
        if (IsHistoryOpen) RefreshHistory();
        if (Selected is not null) RaiseSelected();
    }

    static string Or(string? v, string fallback) => string.IsNullOrWhiteSpace(v) ? fallback : v;
    static string? Opt(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    static string Title(SystemMachine m) => $"{Or(m.Unit, "(chưa có đơn vị)")} · {Or(m.Hostname, "(chưa có tên máy)")}";
    static IdCell Cell(string label, string v) => new(label, v.Length == 0 ? "chưa có" : v, v.Length == 0);
    int RepairCount(string ids) => _records.Count(r => MachineSystemCompare.SameMachine(r.Ids, ids));

    // ---------- Search: one box, a live drop-down, keyboard ↑ ↓ Enter Esc ----------
    [ObservableProperty] private string _searchText = "";
    public ObservableCollection<MachineHit> Hits { get; } = new();
    [ObservableProperty] private MachineHit? _highlighted;
    [ObservableProperty] private bool _isDropOpen;
    [ObservableProperty] private string _hitsHeader = "";

    partial void OnSearchTextChanged(string value)
    {
        if (_settingSearch) return;
        Selected = null;
        RefreshHits();
        IsDropOpen = true;
    }

    private void SetSearch(string text) { _settingSearch = true; SearchText = text; _settingSearch = false; }

    private MachineHit Hit(SystemMachine m, bool me)
    {
        var p = MachineIds.Parse(m.Ids);
        var n = RepairCount(m.Ids);
        var badge = (p.Complete ? "✓ Đủ 3 thông số" : "Chưa đầy đủ thông tin") + " · " + (n == 0 ? "chưa sửa" : $"đã sửa {n} lần");
        return new MachineHit(m, (me ? "Máy đang mở phần mềm: " : "") + Title(m), badge,
            Cell("Seri máy", p.Serial), Cell("MAC vật lý", p.Mac), Cell("Seri ổ cứng", p.Disk), me);
    }

    private void RefreshHits()
    {
        Hits.Clear();
        var q = SearchText.Trim();
        if (q.Length == 0)
        {
            // Empty box: offer the machine this program is running on (the one being repaired, usually).
            if (_thisMachine is { } me)
                Hits.Add(Hit(_master.FirstOrDefault(m => MachineSystemCompare.SameMachine(m.Ids, me.Ids)) ?? me, true));
            HitsHeader = Hits.Count > 0 ? "Gợi ý" : "Gõ để tìm máy";
        }
        else
        {
            foreach (var m in MachineIds.Search(_master, q)) Hits.Add(Hit(m, false));
            HitsHeader = Hits.Count > 0 ? $"{Hits.Count} máy khớp “{q}”" : $"Không có máy nào khớp “{q}”";
        }
        Highlighted = Hits.FirstOrDefault();
    }

    [RelayCommand] private void Search() { RefreshHits(); IsDropOpen = true; }
    [RelayCommand] private void OpenDrop() { if (Selected is null && !ManualMode) { RefreshHits(); IsDropOpen = true; } }
    [RelayCommand] private void CloseDrop() => IsDropOpen = false;

    [RelayCommand]
    private void Move(int delta)
    {
        if (!IsDropOpen || Hits.Count == 0) return;
        var i = Highlighted is null ? -1 : Hits.IndexOf(Highlighted);
        Highlighted = Hits[Math.Clamp(i + delta, 0, Hits.Count - 1)];
    }

    /// <summary>Enter: take the highlighted machine; with no match, start typing it by hand; with the list closed, search.</summary>
    [RelayCommand]
    private void Accept()
    {
        if (!IsDropOpen) { Search(); return; }
        if (Highlighted is { } h) Pick(h);
        else if (SearchText.Trim().Length > 0) StartManual();
    }

    [RelayCommand]
    private void Pick(MachineHit? h)
    {
        if (h is null) return;
        ManualMode = false;
        Selected = h.Machine;
        SetSearch(Title(h.Machine));
        IsDropOpen = false;
    }

    [RelayCommand]
    private void StartManual()
    {
        var q = SearchText.Trim();
        ManualMode = true; Selected = null; IsDropOpen = false;
        ManualUnit = ""; ManualHost = ""; ManualSerial = ""; ManualMac = ""; ManualDisk = "";
        if (MachineIds.Parse(q).Mac.Length > 0) ManualMac = q; else ManualHost = q;   // keep what was typed
    }

    [RelayCommand] private void CancelManual() => ManualMode = false;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelected))] private SystemMachine? _selected;
    public bool HasSelected => Selected is not null;
    public string SelectedTitle => Selected is { } m ? Title(m) : "";
    public string SelectedIdsText
    {
        get
        {
            if (Selected is null) return "";
            var p = MachineIds.Parse(Selected.Ids);
            static string V(string v) => v.Length == 0 ? "chưa có" : v;
            return $"Seri {V(p.Serial)} · MAC {V(p.Mac)} · Ổ {V(p.Disk)}";
        }
    }
    public string SelectedHistoryText
    {
        get
        {
            if (Selected is null) return "";
            var mine = _records.Where(r => MachineSystemCompare.SameMachine(r.Ids, Selected.Ids)).ToList();
            return mine.Count == 0 ? "Chưa sửa lần nào"
                : $"Đã sửa {mine.Count} lần · gần nhất {mine.Max(r => r.Received):dd/MM/yyyy}";
        }
    }
    partial void OnSelectedChanged(SystemMachine? value) => RaiseSelected();
    private void RaiseSelected()
    {
        OnPropertyChanged(nameof(SelectedTitle)); OnPropertyChanged(nameof(SelectedIdsText)); OnPropertyChanged(nameof(SelectedHistoryText));
    }

    [ObservableProperty] private bool _manualMode;
    [ObservableProperty] private string _manualUnit = "";
    [ObservableProperty] private string _manualHost = "";
    [ObservableProperty] private string _manualSerial = "";
    [ObservableProperty] private string _manualMac = "";
    [ObservableProperty] private string _manualDisk = "";

    // ---------- Intake / edit form ----------
    [ObservableProperty] private DateTime? _receivedDate;
    [ObservableProperty] private string _reason = "";
    [ObservableProperty] private string _repairer = "";
    [ObservableProperty] private string _phone = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(FormTitle), nameof(SaveLabel))] private RepairRecord? _editing;
    public bool IsEditing => Editing is not null;
    public string FormTitle => IsEditing ? "Sửa lần sửa chữa" : "Tiếp nhận sửa chữa";
    public string SaveLabel => IsEditing ? "Lưu thay đổi" : "Lưu tiếp nhận";

    [RelayCommand]
    private void SaveIntake()
    {
        Error = null; Status = null;
        SystemMachine? m;
        if (ManualMode)
        {
            var ids = MachineIds.Join(ManualSerial, ManualMac, ManualDisk);
            if (MachineIds.Parse(ids) is { Serial: "", Mac: "", Disk: "" }) { Error = "Nhập ít nhất 1 trong 3 thông số (seri máy, MAC vật lý, seri ổ cứng)"; return; }
            if (MasterStore.Read(_masterPath).FirstOrDefault(x => MachineSystemCompare.SameMachine(x.Ids, ids)) is { } dup)
            { Error = $"Máy này đã có trong Dữ liệu tổng: {Title(dup)} — tìm và chọn máy đó trong danh sách."; return; }
            m = new SystemMachine(Opt(ManualUnit), Opt(ManualHost), ids);
        }
        else m = Selected;
        if (m is null) { Error = "Chọn máy trong danh sách, hoặc chọn \"Không thấy máy? Nhập bằng tay\""; return; }
        if (string.IsNullOrWhiteSpace(Reason)) { Error = "Nhập lý do sửa chữa"; return; }
        if (ReceivedDate is not { } received) { Error = "Chọn ngày nhận"; return; }
        if (received.Date > Today) { Error = "Ngày nhận không được sau hôm nay"; return; }
        if (Editing?.Returned is { } back && back.Date < received.Date) { Error = "Ngày nhận không được sau ngày trả"; return; }
        try
        {
            // A machine typed by hand (or "this machine" when it was never scanned) joins Dữ liệu tổng.
            var master = MasterStore.Read(_masterPath);
            if (!master.Any(x => MachineSystemCompare.SameMachine(x.Ids, m.Ids))) { master.Add(m); MasterStore.SaveMaster(_masterPath, master); }
            RepairStore.Upsert(_repairPath, new RepairRecord(Editing?.Id ?? Guid.NewGuid().ToString("N"), m.Unit, m.Hostname, m.Ids,
                received.Date, Editing?.Receiver ?? Receiver, Reason.Trim(), Opt(Repairer), Opt(Phone), Opt(Note), Editing?.Returned));
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Status = IsEditing ? $"Đã lưu thay đổi cho máy {Title(m)}" : $"Đã tiếp nhận máy {Title(m)}";
        ClearForm();
        Reload();
    }

    [RelayCommand] private void CancelEdit() { ClearForm(); Error = null; }

    private void ClearForm()
    {
        Editing = null; Reason = ""; Repairer = ""; Phone = ""; Note = ""; ReceivedDate = Today;
        ManualMode = false; Selected = null; IsDropOpen = false; SetSearch("");
    }

    // ---------- Overview (right) ----------
    [ObservableProperty] private string _statusFilter = OverviewStatuses[0];
    [ObservableProperty] private string _unitFilter = AllUnits;
    partial void OnStatusFilterChanged(string value) => RefreshOverview();
    partial void OnUnitFilterChanged(string value) => RefreshOverview();

    public List<RepairRow> Rows { get; private set; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedRowText))]
    [NotifyCanExecuteChangedFor(nameof(CompleteCommand), nameof(EditRowCommand), nameof(DeleteRowCommand))]
    private RepairRow? _selectedRow;
    [ObservableProperty] private DateTime? _returnDate;
    public string SelectedRowText => SelectedRow is { } r ? $"Đang chọn: {Or(r.Record.Hostname, r.Unit)}" : "Chọn một dòng để hoàn thành, sửa hoặc xóa";
    public string OverText { get; private set; } = "";
    public string OngoingText { get; private set; } = "";
    public string DoneMonthText { get; private set; } = "";

    private RepairRow Row(RepairRecord r)
    {
        var today = Today;
        var d = r.Days(today);
        var over = r.IsOver(today);
        var days = r.Done ? (d == 0 ? "Xong · trong ngày" : $"Xong · {d} ngày") : (d == 0 ? "Đang sửa · hôm nay" : $"Đang sửa · {d} ngày");
        var p = MachineIds.Parse(r.Ids);
        static string V(string v) => v.Length == 0 ? "chưa có" : v;
        return new RepairRow(r, r.Unit ?? "", Or(r.Hostname, "(chưa có tên máy)"), $"{V(p.Serial)} | {V(p.Mac)} | {V(p.Disk)}",
            r.Reason, r.Receiver, r.Repairer ?? "", r.Phone ?? "",
            string.Join(" · ", new[] { r.Repairer, r.Phone }.Where(x => !string.IsNullOrWhiteSpace(x))), r.Note ?? "",
            r.Received.ToString("dd/MM/yyyy"), r.Returned?.ToString("dd/MM/yyyy") ?? "—", (over ? "⚠ " : "") + days, over);
    }

    private static bool StatusOk(RepairRecord r, string filter) => filter switch
    {
        "Đang sửa" => !r.Done,
        "Đã xong" => r.Done,
        _ => true,
    };

    private void RefreshOverview()
    {
        var today = Today;
        Rows = _records.Where(r => StatusOk(r, StatusFilter)
                && (UnitFilter == AllUnits || string.Equals(r.Unit, UnitFilter, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Done ? 0 : 1).ThenByDescending(r => r.Days(today)).ThenByDescending(r => r.Received)
            .Select(Row).ToList();
        OverText = $"⚠ Quá 3 ngày: {_records.Count(r => !r.Done && r.IsOver(today))}";
        OngoingText = $"Đang sửa: {_records.Count(r => !r.Done)}";
        DoneMonthText = $"Xong tháng này: {_records.Count(r => r.Returned is { } x && x.Year == today.Year && x.Month == today.Month)}";
        SelectedRow = null;
        OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(OverText)); OnPropertyChanged(nameof(OngoingText)); OnPropertyChanged(nameof(DoneMonthText));
    }

    private bool CanComplete() => SelectedRow is { Record.Done: false };
    private bool HasRow() => SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanComplete))]
    private void Complete()
    {
        if (SelectedRow is not { } row) return;
        Error = null; Status = null;
        if (ReturnDate is not { } back) { Error = "Chọn ngày trả"; return; }
        if (back.Date < row.Record.Received.Date) { Error = "Ngày trả không được trước ngày nhận"; return; }
        if (back.Date > Today) { Error = "Ngày trả không được sau hôm nay"; return; }
        try { RepairStore.Upsert(_repairPath, row.Record with { Returned = back.Date }); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Status = $"Đã trả máy {Or(row.Record.Hostname, row.Unit)}";
        ReturnDate = Today;
        Reload();
    }

    /// <summary>Loads the selected repair into the form on the left to change it.</summary>
    [RelayCommand(CanExecute = nameof(HasRow))]
    private void EditRow()
    {
        if (SelectedRow is not { } row) return;
        var r = row.Record;
        ManualMode = false;
        Editing = r;
        Selected = _master.FirstOrDefault(m => MachineSystemCompare.SameMachine(m.Ids, r.Ids)) ?? new SystemMachine(r.Unit, r.Hostname, r.Ids);
        SetSearch(Title(Selected));
        IsDropOpen = false;
        ReceivedDate = r.Received; Reason = r.Reason; Repairer = r.Repairer ?? ""; Phone = r.Phone ?? ""; Note = r.Note ?? "";
    }

    [RelayCommand(CanExecute = nameof(HasRow))]
    private void DeleteRow()
    {
        if (SelectedRow is not { } row) return;
        var r = row.Record;
        if (!_confirm($"Xóa lần sửa chữa của máy {Or(r.Hostname, row.Unit)} (nhận ngày {r.Received:dd/MM/yyyy})?")) return;
        Error = null;
        try { RepairStore.Delete(_repairPath, r.Id); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        if (Editing?.Id == r.Id) ClearForm();
        Status = "Đã xóa lần sửa chữa";
        Reload();
    }

    // ---------- History box: look up and export every repair ----------
    [ObservableProperty] private bool _isHistoryOpen;
    [ObservableProperty] private string _historyQuery = "";
    [ObservableProperty] private DateTime? _historyFrom;
    [ObservableProperty] private DateTime? _historyTo;
    [ObservableProperty] private string _historyStatus = HistoryStatuses[0];
    [ObservableProperty] private string _historyUnit = AllUnits;
    partial void OnHistoryQueryChanged(string value) => RefreshHistory();
    partial void OnHistoryFromChanged(DateTime? value) => RefreshHistory();
    partial void OnHistoryToChanged(DateTime? value) => RefreshHistory();
    partial void OnHistoryStatusChanged(string value) => RefreshHistory();
    partial void OnHistoryUnitChanged(string value) => RefreshHistory();

    public List<RepairRow> HistoryRows { get; private set; } = new();
    public string HistoryCountText { get; private set; } = "";
    private List<RepairRecord> _historyRecords = new();

    private bool HistoryMatch(RepairRecord r)
    {
        if (HistoryFrom is { } f && r.Received.Date < f.Date) return false;
        if (HistoryTo is { } t && r.Received.Date > t.Date) return false;
        if (!StatusOk(r, HistoryStatus)) return false;
        if (HistoryUnit != AllUnits && !string.Equals(r.Unit, HistoryUnit, StringComparison.OrdinalIgnoreCase)) return false;
        var q = HistoryQuery.Trim();
        if (q.Length == 0) return true;
        bool Has(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        var cq = MachineSystemCompare.Canon(q);
        return Has(r.Unit) || Has(r.Hostname) || Has(r.Reason) || Has(r.Repairer) || Has(r.Phone) || Has(r.Note) || Has(r.Receiver)
            || (cq.Length >= 2 && MachineSystemCompare.Canon(r.Ids).Contains(cq, StringComparison.Ordinal));
    }

    private void RefreshHistory()
    {
        _historyRecords = _records.Where(HistoryMatch).OrderByDescending(r => r.Received).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        HistoryRows = _historyRecords.Select(Row).ToList();
        HistoryCountText = $"Tìm thấy {HistoryRows.Count} lần sửa · gõ tìm theo máy, đơn vị, 3 thông số, lý do, người sửa, số điện thoại · Xuất CSV xuất đúng danh sách đang lọc";
        OnPropertyChanged(nameof(HistoryRows)); OnPropertyChanged(nameof(HistoryCountText));
    }

    [RelayCommand] private void OpenHistory() { IsHistoryOpen = true; RefreshHistory(); }
    [RelayCommand] private void CloseHistory() => IsHistoryOpen = false;

    [RelayCommand]
    private void ExportHistory()
    {
        var path = _pickSaveAs("lich-su-sua-chua.csv");
        if (string.IsNullOrEmpty(path)) return;
        Error = null; Status = null;
        try { RepairStore.Export(path, _historyRecords, Today); Status = $"Đã xuất {_historyRecords.Count} lần sửa"; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand] private void Back() => _onBack();
}
