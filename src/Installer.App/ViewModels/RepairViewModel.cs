using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Platform;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>One identifier slot shown in a search hit: "chưa có" (muted) when the machine does not have it.</summary>
public sealed record IdCell(string Label, string Value, bool Missing);

/// <summary>A machine in the search drop-down: title (đơn vị · tên máy), a badge (completeness, repairs) and the 3 identifiers.</summary>
public sealed record MachineHit(SystemMachine Machine, string Title, string Badge, IdCell Serial, IdCell Mac, IdCell Disk, bool IsThisMachine);

/// <summary>One repair as a grid row; Over = took (or is taking) more than 3 days; IsChecked = ticked for a batch action.</summary>
public sealed partial class RepairRow : ObservableObject, ITickRow
{
    private readonly Action? _onChecked;
    public RepairRow(RepairRecord record, int stt, string unit, string host, string idsText, string repairerPhone,
        string inText, string outText, string daysText, bool over, Action? onChecked = null)
    {
        Record = record; Stt = stt; Unit = unit; Host = host; IdsText = idsText; RepairerPhone = repairerPhone;
        In = inText; Out = outText; DaysText = daysText; Over = over; _onChecked = onChecked;
    }
    public RepairRecord Record { get; }
    [ObservableProperty] private int _stt;
    public string Unit { get; }
    public string Host { get; }
    public string IdsText { get; }
    public string Reason => Record.Reason;
    public string Receiver => Record.Receiver;
    public string Repairer => Record.Repairer ?? "";
    public string Phone => Record.Phone ?? "";
    public string RepairerPhone { get; }
    public string Note => Record.Note ?? "";
    public string MakerText => string.IsNullOrWhiteSpace(Record.Maker) ? "(chưa có hãng)" : Record.Maker!;
    public string SerialText => Id(p => p.Serial);
    public string MacText => Id(p => p.Mac);
    public string DiskText => Id(p => p.Disk);
    private string Id(Func<MachineIdParts, string> part) => part(MachineIds.Parse(Record.Ids)) is { Length: > 0 } v ? v : "chưa có";
    public string PickedUpBy => Record.PickedUpBy ?? "";
    public string In { get; }
    public string Out { get; }
    public string DaysText { get; }
    public bool Over { get; }
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => _onChecked?.Invoke();
}

/// <summary>A machine on the intake form: picked from Dữ liệu tổng, or typed by hand; each has its own repair reason.</summary>
public sealed partial class IntakeCard : ObservableObject
{
    private readonly Action<IntakeCard> _remove;
    public IntakeCard(SystemMachine? machine, string title, string idsText, string historyText, Action<IntakeCard> remove)
    {
        Machine = machine; Title = title; IdsText = idsText; HistoryText = historyText; _remove = remove;
    }
    /// <summary>Null for a machine typed by hand.</summary>
    public SystemMachine? Machine { get; }
    public bool IsManual => Machine is null;
    public bool IsKnown => Machine is not null;
    public string Title { get; }
    public string IdsText { get; }
    public string HistoryText { get; }
    [ObservableProperty] private string _reason = "";
    [ObservableProperty] private string _manualHost = "";
    [ObservableProperty] private string _manualSerial = "";
    [ObservableProperty] private string _manualMac = "";
    [ObservableProperty] private string _manualDisk = "";
    public string ManualIds => MachineIds.Join(ManualSerial, ManualMac, ManualDisk);
    [RelayCommand] private void Remove() => _remove(this);
}

/// <summary>
/// "Sổ sửa chữa máy": one screen with the intake form on the left — the unit, shared info ("Thông tin"), then one or more
/// machines (searched in Dữ liệu tổng, or typed by hand), each with its own reason — and the overview of repairs on the
/// right, where ticked rows are completed or deleted together; "Lịch sử sửa chữa" opens a box to look up and export every
/// repair. Any account except a guest can use it; the logged-in account is recorded as the receiver.
/// </summary>
public partial class RepairViewModel : ObservableObject
{
    public static readonly string[] OverviewStatuses = { "Đang sửa", "Đã xong", "Tất cả" };
    public static readonly string[] HistoryStatuses = { "Mọi trạng thái", "Đang sửa", "Đã xong" };
    public const string AllUnits = "Tất cả đơn vị";

    private readonly IMachineData _data;
    private readonly SystemMachine? _thisMachine;
    private readonly Func<DateTime> _today;
    private readonly Func<string, string?> _pickSaveAs;
    private readonly Func<string, bool> _confirm;
    private readonly Action _onBack;
    private readonly IReadOnlyList<string>? _units;
    private List<SystemMachine> _master = new();
    private List<RepairRecord> _records = new();
    private bool _settingSearch;

    /// <param name="units">The official unit list (Catalog.Units); empty or null = no check, units come from the data.</param>
    public RepairViewModel(IMachineData data, string receiver, SystemMachine? thisMachine,
        Func<DateTime> today, Func<string, string?> pickSaveAs, Func<string, bool> confirm, Action onBack,
        IReadOnlyList<string>? units = null, bool deferLoad = false)
    {
        _data = data; _thisMachine = thisMachine; _today = today;
        _pickSaveAs = pickSaveAs; _confirm = confirm; _onBack = onBack;
        _units = units is { Count: > 0 } ? units : null;
        Receiver = receiver;
        var t = Today;
        _receivedDate = t; _returnDate = t; _historyFrom = t.AddMonths(-3); _historyTo = t;
        if (!deferLoad) Reload();   // deferLoad: the caller runs LoadAsync once the screen is shown
    }

    private DateTime Today => _today().Date;
    public string Receiver { get; }
    public string ReceiverText => $"Đăng nhập: {Receiver} — tự ghi là người tiếp nhận";
    public IReadOnlyList<string> OverviewStatusOptions => OverviewStatuses;
    public IReadOnlyList<string> HistoryStatusOptions => HistoryStatuses;
    public List<string> UnitOptions { get; private set; } = new() { AllUnits };

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageError))] private string? _error;
    /// <summary>The intake form shows the error itself while it is open.</summary>
    public string? PageError => IsIntakeOpen ? null : Error;
    [ObservableProperty] private string? _status;

    /// <summary>A command that talks to the data (a server may take 30 s to answer) is running: the other commands wait.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveIntakeCommand), nameof(CompleteCommand), nameof(OpenCompleteCommand), nameof(DeleteRowCommand), nameof(EditRowCommand), nameof(CancelEditCommand), nameof(OpenIntakeCommand))]
    private bool _isBusy;
    private bool NotBusy() => !IsBusy;

    /// <summary>Both lists, read without touching the screen (safe on a worker thread): Dữ liệu tổng is empty with the reason
    /// when it failed its check (the admin restores it); any other failure throws.</summary>
    private (List<SystemMachine> Master, string? MasterError, List<RepairRecord> Records) Fetch()
    {
        List<SystemMachine> master; string? masterError = null;
        try { master = _data.ReadMaster(); }
        catch (Installer.Core.Vault.MasterTamperedException ex) { master = new(); masterError = ex.Message; }
        return (master, masterError, _data.ReadRepairs());
    }

    /// <summary>Re-reads both lists; when they cannot be read (server unreachable) the rows on screen stay and Error says why.</summary>
    private void Reload()
    {
        try { Apply(Fetch()); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    /// <summary>The first read when the screen opens (deferLoad): on a worker thread, so a slow server never freezes the window.</summary>
    public async Task LoadAsync()
    {
        try { Apply(await Task.Run(Fetch)); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    private async Task ReloadAsync()
    {
        try { Apply(await Task.Run(Fetch)); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    private void Apply((List<SystemMachine> Master, string? MasterError, List<RepairRecord> Records) f)
    {
        (_master, _records) = (f.Master, f.Records);
        if (f.MasterError is { } err) Error = err;
        UnitOptions = new[] { AllUnits }.Concat(_records.Select(r => r.Unit).Concat(_master.Select(m => m.Unit))
            .OfType<string>().Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u)).ToList();
        OnPropertyChanged(nameof(UnitOptions));
        RefreshUnitChoices();
        RefreshOverview();
        if (IsHistoryOpen) RefreshHistory();
        Reloaded?.Invoke();
    }

    static string Or(string? v, string fallback) => string.IsNullOrWhiteSpace(v) ? fallback : v;
    static string? Opt(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    static string Title(SystemMachine m) =>
        $"{Or(m.Unit, "(chưa có đơn vị)")} · {(string.IsNullOrWhiteSpace(m.Maker) ? "" : m.Maker + " · ")}{Or(m.Hostname, "(chưa có tên máy)")}";
    static IdCell Cell(string label, string v) => new(label, v.Length == 0 ? "chưa có" : v, v.Length == 0);
    int RepairCount(string ids) => _records.Count(r => MachineSystemCompare.Compatible(r.Ids, ids));

    // ---------- Unit picker: the official list when there is one, else the units already used; typing filters it ----------
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UnitWarning))] private string _intakeUnit = "";
    public List<string> UnitChoices { get; private set; } = new();
    [ObservableProperty] private bool _isUnitDropOpen;
    private bool _settingUnit;
    partial void OnIntakeUnitChanged(string value)
    {
        RefreshUnitChoices();
        if (!_settingUnit) IsUnitDropOpen = UnitChoices.Count > 0 && !UnitChoices.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private void SetUnit(string unit) { _settingUnit = true; IntakeUnit = unit; _settingUnit = false; }

    [RelayCommand]
    private void PickUnit(string? unit)
    {
        if (unit is { Length: > 0 }) SetUnit(unit);
        IsUnitDropOpen = false;
    }

    /// <summary>Enter in the unit box: take the first match.</summary>
    [RelayCommand] private void AcceptUnit() => PickUnit(IsUnitDropOpen ? UnitChoices.FirstOrDefault() : null);
    [RelayCommand] private void OpenUnitDrop() { if (!IsEditing) { RefreshUnitChoices(); IsUnitDropOpen = UnitChoices.Count > 0; } }

    private void RefreshUnitChoices()
    {
        var all = _units?.ToList() ?? UnitOptions.Skip(1).ToList();
        var q = IntakeUnit.Trim();
        UnitChoices = all.Where(u => q.Length == 0 || u.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        OnPropertyChanged(nameof(UnitChoices));
    }

    private string SavedUnit => UnitList.Match(_units, IntakeUnit) ?? ComputerName.NormalizeUnit(IntakeUnit);

    /// <summary>Warns (never blocks) when an official unit list exists and the unit is not in it.</summary>
    public string? UnitWarning => _units == null || SavedUnit.Length == 0 || UnitList.Match(_units, IntakeUnit) != null ? null
        : $"⚠ “{SavedUnit}” chưa có trong danh sách đơn vị — kiểm tra lại, hoặc báo quản trị thêm.";

    // ---------- Search: one box, a live drop-down, keyboard ↑ ↓ Enter Esc ----------
    [ObservableProperty] private string _searchText = "";
    public ObservableCollection<MachineHit> Hits { get; } = new();
    [ObservableProperty] private MachineHit? _highlighted;
    [ObservableProperty] private bool _isDropOpen;
    [ObservableProperty] private string? _hitsHeader = "";

    partial void OnSearchTextChanged(string value)
    {
        if (_settingSearch) return;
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
            if (_thisMachine is { } me && _master.FirstOrDefault(m => MachineSystemCompare.Compatible(m.Ids, me.Ids)) is var row
                && (row is null || OfIntakeUnit(row)))
                Hits.Add(Hit(row ?? me, true));
            HitsHeader = Hits.Count > 0 ? "Gợi ý" : "Gõ để tìm máy";
        }
        else
        {
            foreach (var m in MachineIds.Search(_master, q).Where(OfIntakeUnit)) Hits.Add(Hit(m, false));
            HitsHeader = Hits.Count > 0 ? null : $"Không có máy nào khớp “{q}”";
        }
        Highlighted = Hits.FirstOrDefault();
    }

    /// <summary>With a unit chosen, only that unit's machines can be taken in: a machine of another unit is not repaired here.</summary>
    bool OfIntakeUnit(SystemMachine m) => SavedUnit.Length == 0 || SameUnit(m.Unit, SavedUnit);
    bool SameUnit(string? a, string b) => string.Equals(UnitList.Match(_units, a) ?? a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    [RelayCommand] private void Search() { RefreshHits(); IsDropOpen = true; }
    [RelayCommand] private void OpenDrop() { if (!IsEditing) { RefreshHits(); IsDropOpen = true; } }
    [RelayCommand] private void CloseDrop() => IsDropOpen = false;

    [RelayCommand]
    private void Move(int delta)
    {
        if (!IsDropOpen || Hits.Count == 0) return;
        var i = Highlighted is null ? -1 : Hits.IndexOf(Highlighted);
        Highlighted = Hits[Math.Clamp(i + delta, 0, Hits.Count - 1)];
    }

    /// <summary>Enter: add the highlighted machine; with no match, add it typed by hand; with the list closed, search.</summary>
    [RelayCommand]
    private void Accept()
    {
        if (!IsDropOpen) { Search(); return; }
        if (Highlighted is { } h) Pick(h);
        else if (SearchText.Trim().Length > 0) StartManual();
    }

    /// <summary>Adds the machine to "Máy tiếp nhận"; the first machine also fills an empty unit.</summary>
    [RelayCommand]
    private void Pick(MachineHit? h)
    {
        if (h is null || IsEditing) return;
        Error = null;
        IsDropOpen = false;
        SetSearch("");
        var m = h.Machine;
        if (Cards.Any(c => c.Machine is { } x && MachineSystemCompare.Compatible(x.Ids, m.Ids))) { Error = $"Máy {Title(m)} đã có trong phiếu"; return; }
        if (IntakeUnit.Trim().Length == 0 && m.Unit is { Length: > 0 } u) SetUnit(UnitList.Match(_units, u) ?? u);
        AddCard(new IntakeCard(m, Title(m), IdsText(m.Ids), HistoryText(m.Ids), RemoveCard));
    }

    /// <summary>A machine not in Dữ liệu tổng: a blank card (what was typed in the search box is kept).</summary>
    [RelayCommand]
    private void StartManual()
    {
        if (IsEditing) return;
        var q = SearchText.Trim();
        IsDropOpen = false; SetSearch("");
        var card = new IntakeCard(null, "Máy nhập bằng tay", "", "", RemoveCard);
        if (MachineIds.Parse(q).Mac.Length > 0) card.ManualMac = q; else card.ManualHost = q;
        AddCard(card);
    }

    private static string IdsText(string ids)
    {
        var p = MachineIds.Parse(ids);
        static string V(string v) => v.Length == 0 ? "chưa có" : v;
        return $"Seri {V(p.Serial)} · MAC {V(p.Mac)} · Ổ {V(p.Disk)}";
    }

    private string HistoryText(string ids)
    {
        var mine = _records.Where(r => MachineSystemCompare.Compatible(r.Ids, ids)).ToList();
        return mine.Count == 0 ? "Chưa sửa lần nào" : $"Đã sửa {mine.Count} lần · gần nhất {mine.Max(r => r.Received):dd/MM/yyyy}";
    }

    // ---------- Intake / edit form ----------
    public ObservableCollection<IntakeCard> Cards { get; } = new();
    public string CardsHeader => $"Máy tiếp nhận ({Cards.Count})";
    public bool NoCards => Cards.Count == 0;
    public string SaveLabel => IsEditing ? "Lưu thay đổi" : Cards.Count > 1 ? $"Lưu tiếp nhận ({Cards.Count} máy)" : "Lưu tiếp nhận";
    /// <summary>The machine added last is on top.</summary>
    private void AddCard(IntakeCard c) { Cards.Insert(0, c); RaiseCards(); }
    private void RemoveCard(IntakeCard c) { Cards.Remove(c); RaiseCards(); }
    private void RaiseCards() { OnPropertyChanged(nameof(CardsHeader)); OnPropertyChanged(nameof(SaveLabel)); OnPropertyChanged(nameof(NoCards)); }

    [ObservableProperty] private DateTime? _receivedDate;
    [ObservableProperty] private string _repairer = "";
    [ObservableProperty] private string _phone = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(FormTitle), nameof(SaveLabel), nameof(CanAddMachines))]
    private RepairRecord? _editing;
    public bool IsEditing => Editing is not null;
    public bool CanAddMachines => !IsEditing;
    public string FormTitle => IsEditing ? "Sửa lần sửa chữa" : "Phiếu tiếp nhận máy";

    /// <summary>One RepairRecord per machine, all with the unit and shared info of the form.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task SaveIntake()
    {
        Error = null; Status = null;
        var unit = SavedUnit;
        if (unit.Length == 0) { Error = "Chọn đơn vị"; return; }
        if (ReceivedDate is not { } received) { Error = "Chọn ngày nhận"; return; }
        if (received.Date > Today) { Error = "Ngày nhận không được sau hôm nay"; return; }
        if (Editing?.Returned is { } back && back.Date < received.Date) { Error = "Ngày nhận không được sau ngày trả"; return; }
        if (Cards.Count == 0) { Error = "Thêm ít nhất 1 máy: tìm trong ô tìm máy, hoặc \"Nhập bằng tay\""; return; }

        IsBusy = true;
        try { await SaveIntakeCore(unit, received); }
        finally { IsBusy = false; }
    }

    private async Task SaveIntakeCore(string unit, DateTime received0)
    {
        var received = received0;
        // the form may change while the server answers: everything below works on this snapshot
        var cards = Cards.ToList(); var editing = Editing; var (repairer, phone, note) = (Repairer, Phone, Note);
        List<SystemMachine> master;
        try { master = await Task.Run(_data.ReadMaster); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        var machines = new List<(IntakeCard Card, SystemMachine M)>();
        foreach (var c in cards)
        {
            SystemMachine m;
            if (c.Machine is { } known)
            {
                if (editing is null && master.FirstOrDefault(x => MachineSystemCompare.Compatible(x.Ids, known.Ids)) is { Unit: { Length: > 0 } own } && !SameUnit(own, unit))
                { Error = $"Máy {Title(known)} thuộc đơn vị {own} — chỉ tiếp nhận máy của {unit} (bỏ máy này hoặc chọn lại đơn vị)"; return; }
                m = known with { Unit = unit };
            }
            else
            {
                var ids = c.ManualIds;
                if (MachineIds.Parse(ids) is { Serial: "", Mac: "", Disk: "" })
                { Error = "Máy nhập bằng tay: nhập ít nhất 1 trong 3 thông số (seri máy, MAC vật lý, seri ổ cứng)"; return; }
                if (master.FirstOrDefault(x => MachineSystemCompare.Compatible(x.Ids, ids)) is { } dup)
                { Error = $"Máy này đã có trong Dữ liệu tổng: {Title(dup)} — tìm và thêm máy đó trong ô tìm máy."; return; }
                m = new SystemMachine(unit, Opt(c.ManualHost), ids);
            }
            if (machines.Any(x => MachineSystemCompare.Compatible(x.M.Ids, m.Ids))) { Error = $"Máy {Title(m)} bị nhập 2 lần"; return; }
            if (string.IsNullOrWhiteSpace(c.Reason)) { Error = $"Nhập lý do sửa chữa cho máy {Title(m)}"; return; }
            machines.Add((c, m));
        }
        // Machines typed by hand (or "this machine" when it was never scanned) wait for the admin in Chờ duyệt.
        var added = machines.Select(x => x.M).Where(m => !master.Any(y => MachineSystemCompare.Compatible(y.Ids, m.Ids))).ToList();
        var records = machines.Select(x => new RepairRecord(editing?.Id ?? Guid.NewGuid().ToString("N"), unit, x.M.Hostname, x.M.Ids,
            received.Date, editing?.Receiver ?? Receiver, x.Card.Reason.Trim(), Opt(repairer), Opt(phone), Opt(note), editing?.Returned, editing?.PickedUpBy,
            x.M.Maker ?? editing?.Maker)).ToList();
        try
        {
            await Task.Run(() =>
            {
                if (added.Count > 0)
                    _data.AddPending(added.Select(m => new PendingEntry(DateTimeOffset.Now, "Sổ sửa chữa", m)));
                foreach (var rec in records) _data.UpsertRepair(rec);
            });
            _queued = added.Count;
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        Status = (editing is not null ? $"Đã lưu thay đổi cho máy {Title(machines[0].M)}"
            : machines.Count == 1 ? $"Đã tiếp nhận máy {Title(machines[0].M)}" : $"Đã tiếp nhận {machines.Count} máy của {unit}")
            + (_queued > 0 ? $"; {_queued} máy mới chờ quản trị duyệt vào Dữ liệu tổng" : "");
        IsIntakeOpen = false;
        ClearForm();
        await ReloadAsync();
        if (_queued > 0) MachinesQueued?.Invoke();
    }

    private int _queued;

    /// <summary>The intake form over the list: "+ Tiếp nhận máy" opens it empty, "Sửa" opens it on one repair.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageError))] private bool _isIntakeOpen;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void OpenIntake() { if (IsBusy) return; ClearForm(); Error = null; Status = null; IsIntakeOpen = true; }

    /// <summary>Hủy or Esc; a new form that already holds machines asks first.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void CancelEdit()
    {
        if (IsBusy) return;
        if (!IsEditing && Cards.Count > 0 && !_confirm($"Bỏ phiếu đang nhập ({Cards.Count} máy)?")) return;
        IsIntakeOpen = false; ClearForm(); Error = null;
    }

    private void ClearForm()
    {
        Editing = null; Repairer = ""; Phone = ""; Note = ""; ReceivedDate = Today; SetUnit(""); IsUnitDropOpen = false;
        Cards.Clear(); RaiseCards();
        IsDropOpen = false; SetSearch("");
    }

    // ---------- Overview (right) ----------
    [ObservableProperty] private string _statusFilter = OverviewStatuses[0];
    /// <summary>Typed unit filter (<see cref="UnitPick"/>) over the units of the repairs the other two filters show.</summary>
    [ObservableProperty] private string _unitFilterText = "";
    public IReadOnlyList<UnitCount> OverviewUnits { get; private set; } = Array.Empty<UnitCount>();
    partial void OnStatusFilterChanged(string value) => RefreshOverview();
    /// <summary>Received between these days (both inclusive); empty = no limit.</summary>
    [ObservableProperty] private DateTime? _filterFrom;
    [ObservableProperty] private DateTime? _filterTo;
    partial void OnFilterFromChanged(DateTime? value) => RefreshOverview();
    partial void OnFilterToChanged(DateTime? value) => RefreshOverview();
    [RelayCommand] private void ClearDateFilter() { FilterFrom = null; FilterTo = null; }
    private bool InDates(RepairRecord r) => (FilterFrom is not { } f || r.Received.Date >= f.Date) && (FilterTo is not { } t || r.Received.Date <= t.Date);
    partial void OnUnitFilterTextChanged(string value) => RefreshOverview();

    public List<RepairRow> Rows { get; private set; } = new();
    [ObservableProperty] private RepairRow? _selectedRow;
    partial void OnSelectedRowChanged(RepairRow? value) => RaiseTargets();
    [ObservableProperty] private DateTime? _returnDate;
    /// <summary>Who takes the machines back (anyone, e.g. someone from the unit); one name for every ticked machine.</summary>
    [ObservableProperty] private string _pickedUpBy = "";
    public string OverText { get; private set; } = "";
    public string OngoingText { get; private set; } = "";
    /// <summary>Machines still being repaired, whatever the filters show.</summary>
    public int Ongoing => _records.Count(r => !r.Done);
    /// <summary>The repair book was read again (after every change made here).</summary>
    public Action? Reloaded { get; set; }
    /// <summary>An intake put new machines into Chờ duyệt.</summary>
    public Action? MachinesQueued { get; set; }
    public string DoneMonthText { get; private set; } = "";
    /// <summary>Returned since the Saturday of last week (the week runs Monday–Sunday), named by its date.</summary>
    public string DoneWeekText { get; private set; } = "";

    /// <summary>What the buttons act on: the ticked rows, else the highlighted row.</summary>
    private List<RepairRow> Targets => Rows.Where(r => r.IsChecked).ToList() is { Count: > 0 } t ? t
        : SelectedRow is { } s ? new() { s } : new();

    public string SelectedRowText => Targets switch
    {
        { Count: 0 } => "Tích chọn máy để hoàn thành, sửa hoặc xóa",
        [var one] => $"Đang chọn: {Or(one.Record.Hostname, one.Unit)}",
        var t => $"Đang chọn {t.Count} máy",
    };

    /// <summary>Header box: ticks or clears every row shown (null = some ticked).</summary>
    public bool? AllChecked
    {
        get => Rows.Count == 0 || Rows.All(r => !r.IsChecked) ? false : Rows.All(r => r.IsChecked) ? true : null;
        set
        {
            _bulk = true;
            foreach (var r in Rows) r.IsChecked = value == true;
            _bulk = false;
            RaiseTargets();
        }
    }
    private bool _bulk;

    private void RaiseTargets()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(SelectedRowText)); OnPropertyChanged(nameof(AllChecked)); OnPropertyChanged(nameof(CompleteLabel));
        CompleteCommand.NotifyCanExecuteChanged(); OpenCompleteCommand.NotifyCanExecuteChanged(); EditRowCommand.NotifyCanExecuteChanged(); DeleteRowCommand.NotifyCanExecuteChanged();
    }

    private RepairRow Row(RepairRecord r, int index)
    {
        var today = Today;
        var d = r.Days(today);
        var over = r.IsOver(today);
        var days = r.Done ? (d == 0 ? "Xong · trong ngày" : $"Xong · {d} ngày") : (d == 0 ? "Đang sửa · hôm nay" : $"Đang sửa · {d} ngày");
        var p = MachineIds.Parse(r.Ids);
        static string V(string v) => v.Length == 0 ? "chưa có" : v;
        return new RepairRow(r, index + 1, r.Unit ?? "", Or(r.Hostname, "(chưa có tên máy)"), $"{V(p.Serial)} | {V(p.Mac)} | {V(p.Disk)}",
            string.Join(" · ", new[] { r.Repairer, r.Phone }.Where(x => !string.IsNullOrWhiteSpace(x))),
            r.Received.ToString("dd/MM/yyyy"), r.Returned?.ToString("dd/MM/yyyy") ?? "—", (over ? "⚠ " : "") + days, over, RaiseTargets);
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
        var listed = _records.Where(r => StatusOk(r, StatusFilter) && InDates(r)).ToList();
        OverviewUnits = UnitPick.Count(listed.Select(r => r.Unit));
        Rows = listed.Where(r => UnitPick.Shown(UnitFilterText, r.Unit, OverviewUnits))
            .OrderByDescending(r => r.Done ? 0 : 1).ThenByDescending(r => r.Days(today)).ThenByDescending(r => r.Received)
            .Select(Row).ToList();
        OverText = $"⚠ Quá 3 ngày: {_records.Count(r => !r.Done && r.IsOver(today))}";
        OngoingText = $"Đang sửa: {_records.Count(r => !r.Done)}";
        var weekFrom = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 2);
        DoneWeekText = $"Xong từ T7 ({weekFrom:dd/MM}): {_records.Count(r => r.Returned is { } x && x.Date >= weekFrom && x.Date <= today)}";
        DoneMonthText = $"Xong tháng này: {_records.Count(r => r.Returned is { } x && x.Year == today.Year && x.Month == today.Month)}";
        SelectedRow = null;
        OnPropertyChanged(nameof(OverviewUnits)); OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(OverText)); OnPropertyChanged(nameof(OngoingText)); OnPropertyChanged(nameof(DoneMonthText)); OnPropertyChanged(nameof(DoneWeekText));
        RaiseTargets();
    }

    private bool CanComplete() => !IsBusy && Targets.Any(r => !r.Record.Done);

    public string CompleteLabel => Targets.Count(r => !r.Record.Done) is var n and > 1 ? $"Hoàn thành {n} máy" : "Hoàn thành";

    /// <summary>The small box over the overview asking who takes the machines back and on which day.</summary>
    [ObservableProperty] private bool _isCompleteOpen;

    [RelayCommand(CanExecute = nameof(CanComplete))]
    private void OpenComplete() { Error = null; ReturnDate ??= Today; IsCompleteOpen = true; }

    [RelayCommand] private void CancelComplete() => IsCompleteOpen = false;
    private bool OneRow() => !IsBusy && Targets.Count == 1;
    private bool HasRow() => !IsBusy && Targets.Count > 0;

    /// <summary>Returns every selected machine still being repaired, all on the same date.</summary>
    [RelayCommand(CanExecute = nameof(CanComplete))]
    private async Task Complete()
    {
        var rows = Targets.Where(r => !r.Record.Done).ToList();
        if (rows.Count == 0) return;
        Error = null; Status = null;
        if (ReturnDate is not { } back) { Error = "Chọn ngày trả"; return; }
        if (rows.FirstOrDefault(r => back.Date < r.Record.Received.Date) is { } early)
        {
            Error = rows.Count == 1 ? "Ngày trả không được trước ngày nhận"
                : $"Ngày trả không được trước ngày nhận ({Or(early.Record.Hostname, early.Unit)} nhận {early.In})";
            return;
        }
        if (back.Date > Today) { Error = "Ngày trả không được sau hôm nay"; return; }
        var done = rows.Select(r => r.Record with { Returned = back.Date, PickedUpBy = Opt(PickedUpBy) }).ToList();
        IsBusy = true;
        try
        {
            try { await Task.Run(() => { foreach (var rec in done) _data.UpsertRepair(rec); }); }
            catch (Exception ex) { Error = ErrorText.ForUser(ex); await ReloadAsync(); return; }
            Status = rows.Count == 1 ? $"Đã trả máy {Or(rows[0].Record.Hostname, rows[0].Unit)}" : $"Đã trả {rows.Count} máy";
            ReturnDate = Today; PickedUpBy = ""; IsCompleteOpen = false;
            await ReloadAsync();
        }
        finally { IsBusy = false; }
    }

    /// <summary>Loads the one selected repair into the form on the left to change it.</summary>
    [RelayCommand(CanExecute = nameof(OneRow))]
    private void EditRow()
    {
        if (IsBusy || Targets is not [var row]) return;
        var r = row.Record;
        ClearForm();
        Editing = r;
        var m = _master.FirstOrDefault(x => MachineSystemCompare.Compatible(x.Ids, r.Ids)) ?? new SystemMachine(r.Unit, r.Hostname, r.Ids, r.Maker);
        SetUnit(r.Unit ?? "");
        AddCard(new IntakeCard(m, Title(m with { Unit = r.Unit }), IdsText(m.Ids), HistoryText(m.Ids), RemoveCard) { Reason = r.Reason });
        ReceivedDate = r.Received; Repairer = r.Repairer ?? ""; Phone = r.Phone ?? ""; Note = r.Note ?? "";
        Error = null; Status = null; IsIntakeOpen = true;
    }

    [RelayCommand(CanExecute = nameof(HasRow))]
    private async Task DeleteRow()
    {
        var rows = Targets;
        if (rows.Count == 0) return;
        var r0 = rows[0].Record;
        var ask = rows.Count == 1 ? $"Xóa lần sửa chữa của máy {Or(r0.Hostname, rows[0].Unit)} (nhận ngày {r0.Received:dd/MM/yyyy})?"
            : $"Xóa {rows.Count} lần sửa chữa đang chọn?";
        if (!_confirm(ask)) return;
        Error = null;
        var ids = rows.Select(r => r.Record.Id).ToList();
        IsBusy = true;
        try
        {
            try { await Task.Run(() => { foreach (var id in ids) _data.DeleteRepair(id); }); }
            catch (Exception ex) { Error = ErrorText.ForUser(ex); await ReloadAsync(); return; }
            if (Editing is { } e && ids.Contains(e.Id)) ClearForm();
            Status = rows.Count == 1 ? "Đã xóa lần sửa chữa" : $"Đã xóa {rows.Count} lần sửa chữa";
            await ReloadAsync();
        }
        finally { IsBusy = false; }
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

    public IReadOnlyList<UnitCount> HistoryUnits { get; private set; } = Array.Empty<UnitCount>();
    public List<RepairRow> HistoryRows => HistoryTicks.Rows;
    private TickSet<RepairRow>? _historyTicks;
    public TickSet<RepairRow> HistoryTicks => _historyTicks ??= new(() => OnPropertyChanged(nameof(ExportHistoryLabel)));
    public string ExportHistoryLabel => HistoryTicks.TickedCount > 0 ? $"Xuất {HistoryTicks.TickedCount} dòng đã tích (CSV)…" : "Xuất CSV…";
    public string HistoryCountText { get; private set; } = "";
    private List<RepairRecord> _historyRecords = new();

    private bool HistoryMatch(RepairRecord r)
    {
        if (HistoryFrom is { } f && r.Received.Date < f.Date) return false;
        if (HistoryTo is { } t && r.Received.Date > t.Date) return false;
        if (!StatusOk(r, HistoryStatus)) return false;
        var q = HistoryQuery.Trim();
        if (q.Length == 0) return true;
        bool Has(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        var cq = MachineSystemCompare.Canon(q);
        return Has(r.Unit) || Has(r.Hostname) || Has(r.Reason) || Has(r.Repairer) || Has(r.Phone) || Has(r.Note) || Has(r.Receiver) || Has(r.PickedUpBy)
            || (cq.Length >= 2 && MachineSystemCompare.Canon(r.Ids).Contains(cq, StringComparison.Ordinal));
    }

    private void RefreshHistory()
    {
        var listed = _records.Where(HistoryMatch).ToList();
        HistoryUnits = UnitPick.Count(listed.Select(r => r.Unit));
        OnPropertyChanged(nameof(HistoryUnits));
        _historyRecords = listed.Where(r => UnitPick.Shown(HistoryUnit, r.Unit, HistoryUnits)).OrderByDescending(r => r.Received).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        HistoryTicks.Show(_historyRecords.Select((r, i) => Row(r, i)));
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
        // The ticked rows, else every row the filters show.
        var rows = HistoryTicks.TickedCount > 0 ? HistoryTicks.Ticked.Select(r => r.Record).ToList() : _historyRecords;
        try { RepairStore.Export(path, rows, Today); Status = $"Đã xuất {rows.Count} lần sửa"; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    [RelayCommand] private void Back() => _onBack();
}
