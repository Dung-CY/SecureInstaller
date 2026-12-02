using System.IO;
using Installer.App.ViewModels;
using Installer.Core.Scanning;

namespace Installer.App.Tests;

public class RepairViewModelTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_repairvm_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    static readonly DateTime Today = new(2026, 11, 18);
    string Master => Path.Combine(_dir, MasterStore.FileName);
    string Repairs => Path.Combine(_dir, RepairStore.FileName);
    bool _confirm = true;
    string? _saveAs;

    static readonly SystemMachine Kt01 = new("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4");
    static readonly SystemMachine VanThu = new("VanThu", null, "| FC-9D-05-77-10-02 |");
    static readonly SystemMachine Me = new("TaiChinh", "PTH-TC-09", "SERME | 11-22-33-44-55-66 | DISKME");

    public RepairViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        MasterStore.SaveMaster(Master, new[] { Kt01, VanThu });
    }
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch { } }

    RepairViewModel Make(SystemMachine? me = null) =>
        new(new CsvMachineData(_dir), "nv01", me, () => Today, _ => _saveAs, _ => _confirm, () => { });

    /// <summary>The repair screen over the plain files of a folder: Dữ liệu tổng from du-lieu-tong.csv (no vault needed here).</summary>
    sealed class CsvMachineData(string dir) : IMachineData
    {
        string P(string name) => Path.Combine(dir, name);
        public bool CanWriteMaster => false;
        public List<SystemMachine> ReadMaster() => MasterStore.Read(P(MasterStore.FileName));
        public List<PendingEntry> ReadPending() => MasterStore.ReadPending(P(MasterStore.PendingFileName));
        public void AddPending(IEnumerable<PendingEntry> add) => MasterStore.AddPending(P(MasterStore.PendingFileName), add);
        public List<RepairRecord> ReadRepairs() => RepairStore.Read(P(RepairStore.FileName));
        public void UpsertRepair(RepairRecord record) => RepairStore.Upsert(P(RepairStore.FileName), record);
        public void DeleteRepair(string id) => RepairStore.Delete(P(RepairStore.FileName), id);
        public void SaveMaster(IEnumerable<SystemMachine> machines) => throw new NotSupportedException();
        public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() => null;
        public void RestoreMasterBackup() => throw new NotSupportedException();
        public bool MigrateMasterFromCsv(string csvPath) => false;
        public void RemovePending(IEnumerable<string> ids) => throw new NotSupportedException();
        public List<(string Ids, DateTimeOffset At)> ReadIgnored() => new();
        public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) => throw new NotSupportedException();
        public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() => new();
        public void AppendRemoved(IEnumerable<SystemMachine> removed) => throw new NotSupportedException();
        public List<ScanBookEntry> ReadScanBook() => new();
        public void AppendScanBook(ScanBookEntry entry) => throw new NotSupportedException();
    }

    static RepairRecord Rec(string id, SystemMachine m, DateTime received, DateTime? returned = null, string phone = "0912 345 678") =>
        new(id, m.Unit, m.Hostname, m.Ids, received, "admin", "Không lên nguồn", "Nguyễn Văn An", phone, null, returned);

    [Fact]
    public void Typing_lists_matches_with_all_three_identifiers_and_marks_missing_ones()
    {
        var vm = Make();
        vm.SearchText = "fc-9d-05";
        Assert.True(vm.IsDropOpen);
        Assert.Null(vm.HitsHeader);
        var kt = vm.Hits[0];
        Assert.Equal(("KeToan · PTH-KT-01", "ADF4122", "FC-9D-05-25-A9-CB", "ASDFKJ232KJ4"), (kt.Title, kt.Serial.Value, kt.Mac.Value, kt.Disk.Value));
        Assert.Equal("✓ Đủ 3 thông số · chưa sửa", kt.Badge);
        var vt = vm.Hits[1];
        Assert.Equal(("VanThu · (chưa có tên máy)", "chưa có", true), (vt.Title, vt.Serial.Value, vt.Serial.Missing));
        Assert.Same(kt, vm.Highlighted);
    }

    [Fact]
    public void Empty_box_offers_this_machine_first_and_keyboard_adds_machines_to_the_intake()
    {
        var vm = Make(Me);
        vm.OpenDropCommand.Execute(null);
        Assert.True(Assert.Single(vm.Hits).IsThisMachine);
        Assert.StartsWith("Máy đang mở phần mềm: TaiChinh · PTH-TC-09", vm.Hits[0].Title);

        vm.SearchText = "fc9d05";
        vm.MoveCommand.Execute(1);                                  // ↓ to the second hit
        vm.AcceptCommand.Execute(null);                             // Enter adds it
        var card = Assert.Single(vm.Cards);
        Assert.Equal(VanThu, card.Machine);
        Assert.Equal("Seri chưa có · MAC FC-9D-05-77-10-02 · Ổ chưa có", card.IdsText);
        Assert.Equal(("VanThu", false, ""), (vm.IntakeUnit, vm.IsDropOpen, vm.SearchText));   // the first machine fills the unit

        vm.SearchText = "fc9d05"; vm.AcceptCommand.Execute(null);   // with VanThu chosen only its machine is offered
        Assert.StartsWith("Máy VanThu · (chưa có tên máy) đã có trong phiếu", vm.Error);
        vm.IntakeUnit = "";
        vm.SearchText = "fc9d05"; vm.AcceptCommand.Execute(null);   // no unit: PTH-KT-01 too
        Assert.Equal(("Máy tiếp nhận (2)", "Lưu tiếp nhận (2 máy)"), (vm.CardsHeader, vm.SaveLabel));
        vm.SearchText = "fc9d05"; vm.AcceptCommand.Execute(null);
        Assert.StartsWith("Máy KeToan · PTH-KT-01 đã có trong phiếu", vm.Error);
        vm.Cards[0].RemoveCommand.Execute(null);
        Assert.Equal("Máy tiếp nhận (1)", vm.CardsHeader);
    }

    [Fact]
    public async Task Intake_of_several_machines_writes_one_record_each_with_the_shared_info()
    {
        MasterStore.SaveMaster(Master, new[] { Kt01, VanThu, new SystemMachine("KeToan", null, "KT02SER | |") });
        var vm = Make();
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Equal("Chọn đơn vị", vm.Error);
        vm.IntakeUnit = "ketoan";
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.StartsWith("Thêm ít nhất 1 máy", vm.Error);
        vm.SearchText = "PTH-KT"; vm.AcceptCommand.Execute(null);
        vm.SearchText = "KT02SER"; vm.AcceptCommand.Execute(null);
        vm.Cards[1].Reason = "Không lên nguồn";   // the first machine added: the newest is on top
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Equal("Nhập lý do sửa chữa cho máy Ketoan · (chưa có tên máy)", vm.Error);

        vm.Cards[0].Reason = "Màn hình sọc";
        vm.Repairer = "Nguyễn Văn An"; vm.Phone = "0912 345 678";
        Assert.Equal(Today, vm.ReceivedDate);                       // defaults to the computer's date
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal("Đã tiếp nhận 2 máy của Ketoan", vm.Status);
        var recs = RepairStore.Read(Repairs).OrderBy(r => r.Reason).ToList();
        Assert.Equal(2, recs.Count);
        Assert.All(recs, r => Assert.Equal(("Ketoan", "nv01", Today, "Nguyễn Văn An"), (r.Unit, r.Receiver, r.Received, r.Repairer)));
        Assert.Equal(new[] { "Không lên nguồn", "Màn hình sọc" }, recs.Select(r => r.Reason));
        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal((1, "nv01"), (vm.Rows[0].Stt, vm.Rows[0].Receiver));   // the logged-in account took them in
        Assert.Empty(vm.Cards);                                     // form cleared for the next intake
        Assert.Equal("", vm.IntakeUnit);
    }

    [Fact]
    public void Unit_picker_filters_the_official_list_and_warns_on_an_unknown_unit()
    {
        var vm = new RepairViewModel(new CsvMachineData(_dir), "nv01", null, () => Today, _ => null, _ => true, () => { },
            new[] { "KeToan", "TaiChinh", "VanThu" });
        vm.IntakeUnit = "tai";
        Assert.Equal(new[] { "TaiChinh" }, vm.UnitChoices);
        Assert.True(vm.IsUnitDropOpen);
        vm.AcceptUnitCommand.Execute(null);
        Assert.Equal(("TaiChinh", false, null), (vm.IntakeUnit, vm.IsUnitDropOpen, vm.UnitWarning));
        vm.IntakeUnit = "Phòng mới";
        Assert.StartsWith("⚠ “PhongMoi” chưa có trong danh sách đơn vị", vm.UnitWarning);
    }

    [Fact]
    public async Task Manual_entry_queues_the_machine_for_approval_with_the_unit_and_refuses_a_known_one()
    {
        var vm = Make();
        vm.SearchText = "3C-52-82-11-AB-09";
        Assert.Empty(vm.Hits);
        vm.AcceptCommand.Execute(null);                             // Enter with no match → type it by hand
        var card = Assert.Single(vm.Cards);
        Assert.True(card.IsManual);
        Assert.Equal("3C-52-82-11-AB-09", card.ManualMac);          // what was typed is kept
        vm.IntakeUnit = "TaiChinh"; card.ManualHost = "PTH-TC-05"; card.ManualSerial = "8CG1234XYZ"; card.Reason = "Thay ổ cứng";
        vm.ReceivedDate = new DateTime(2026, 11, 16);               // a date can be typed / picked
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.DoesNotContain(MasterStore.Read(Master), m => m.Hostname == "PTH-TC-05");
        var q = Assert.Single(MasterStore.ReadPending(Path.Combine(Path.GetDirectoryName(Master)!, MasterStore.PendingFileName)));
        Assert.Equal(("Sổ sửa chữa", "TaiChinh", "PTH-TC-05", "8CG1234XYZ | 3C-52-82-11-AB-09 |"), (q.Source, q.Machine.Unit!, q.Machine.Hostname!, q.Machine.Ids));
        Assert.EndsWith("; 1 máy mới chờ quản trị duyệt vào Dữ liệu tổng", vm.Status);
        Assert.Equal(new DateTime(2026, 11, 16), Assert.Single(RepairStore.Read(Repairs)).Received);

        vm.IntakeUnit = "KeToan";
        vm.StartManualCommand.Execute(null);
        vm.Cards[0].ManualSerial = "adf4122"; vm.Cards[0].Reason = "x";
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.StartsWith("Máy này đã có trong Dữ liệu tổng: KeToan · PTH-KT-01", vm.Error);
    }

    [Fact]
    public void Overview_unit_filter_is_typed_contains_ignoring_marks_and_a_picked_unit_matches_exactly()
    {
        RepairStore.Upsert(Repairs, Rec("kt", Kt01, Today.AddDays(-1)));
        RepairStore.Upsert(Repairs, Rec("vt", VanThu, Today.AddDays(-1)));
        RepairStore.Upsert(Repairs, Rec("tc", Me, Today.AddDays(-1)));
        var vm = Make();
        Assert.Equal(3, vm.Rows.Count);
        vm.UnitFilterText = "toan";                                   // contains, case-insensitive
        Assert.Equal(new[] { "kt" }, vm.Rows.Select(r => r.Record.Id));
        vm.UnitFilterText = "a";
        Assert.Equal(3, vm.Rows.Count);
        vm.UnitFilterText = "VanThu";
        Assert.Equal(new[] { "vt" }, vm.Rows.Select(r => r.Record.Id));
        vm.UnitFilterText = "";
        Assert.Equal(3, vm.Rows.Count);
    }

    [Fact]
    public void Unit_filters_offer_only_the_units_their_list_shows()
    {
        RepairStore.Upsert(Repairs, Rec("kt", Kt01, Today.AddDays(-1)));
        RepairStore.Upsert(Repairs, Rec("kt2", Kt01, Today.AddDays(-9), returned: Today.AddDays(-8)));
        RepairStore.Upsert(Repairs, Rec("tc", Me, Today.AddDays(-9), returned: Today.AddDays(-8)));
        var vm = Make();   // VanThu is in Dữ liệu tổng but has no repair
        Assert.Equal(new UnitCount[] { new("KeToan", 1) }, vm.OverviewUnits);
        vm.StatusFilter = "Tất cả";
        Assert.Equal(new UnitCount[] { new("KeToan", 2), new("TaiChinh", 1) }, vm.OverviewUnits);
        vm.OpenHistoryCommand.Execute(null);
        Assert.Equal(new UnitCount[] { new("KeToan", 2), new("TaiChinh", 1) }, vm.HistoryUnits);
        vm.HistoryUnit = "tài";   // typed part, marks ignored
        Assert.Equal("tc", Assert.Single(vm.HistoryRows).Record.Id);
    }

    [Fact]
    public async Task Every_change_reports_the_machines_still_being_repaired_and_new_machines_for_approval()
    {
        RepairStore.Upsert(Repairs, Rec("kt", Kt01, Today.AddDays(-1)));
        var vm = Make();
        var seen = new List<int>(); var queued = 0;
        vm.Reloaded = () => seen.Add(vm.Ongoing);
        vm.MachinesQueued = () => queued++;
        vm.StatusFilter = "Đã xong";                           // a filter does not change the figure
        Assert.Equal((1, 0), (vm.Ongoing, seen.Count));
        vm.StatusFilter = "Đang sửa";
        vm.IntakeUnit = "KeToan"; vm.StartManualCommand.Execute(null);
        vm.Cards[0].ManualSerial = "NEWSER1"; vm.Cards[0].Reason = "x";
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        vm.AllChecked = true; await vm.CompleteCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 2, 0 }, seen);
        Assert.Equal(1, queued);
    }

    [Fact]
    public async Task Intake_form_opens_for_new_and_edit_puts_the_last_machine_on_top_and_asks_before_dropping_it()
    {
        RepairStore.Upsert(Repairs, Rec("kt", Kt01, Today.AddDays(-1)));
        var vm = Make();
        Assert.False(vm.IsIntakeOpen);
        vm.OpenIntakeCommand.Execute(null);
        vm.StartManualCommand.Execute(null); vm.Cards[0].ManualSerial = "A1";
        vm.StartManualCommand.Execute(null); vm.Cards[0].ManualSerial = "B2";
        Assert.Equal(new[] { "B2", "A1" }, vm.Cards.Select(c => c.ManualSerial));
        _confirm = false; vm.CancelEditCommand.Execute(null);
        Assert.Equal((true, 2), (vm.IsIntakeOpen, vm.Cards.Count));
        await vm.SaveIntakeCommand.ExecuteAsync(null);                    // no unit yet: stays open with the reason
        Assert.Equal((true, "Chọn đơn vị"), (vm.IsIntakeOpen, vm.Error));
        _confirm = true; vm.CancelEditCommand.Execute(null);
        Assert.Equal((false, 0), (vm.IsIntakeOpen, vm.Cards.Count));
        vm.SelectedRow = vm.Rows[0];
        vm.EditRowCommand.Execute(null);
        Assert.Equal((true, "Sửa lần sửa chữa"), (vm.IsIntakeOpen, vm.FormTitle));
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Equal((false, null as string), (vm.IsIntakeOpen, vm.Error));
    }

    [Fact]
    public void Done_this_week_counts_returns_since_last_weeks_saturday()
    {
        // Today is Wednesday 18/11/2026: the week counts from Saturday 14/11.
        RepairStore.Upsert(Repairs, Rec("fri", Kt01, Today.AddDays(-10), returned: new DateTime(2026, 11, 13)));
        RepairStore.Upsert(Repairs, Rec("sat", Me, Today.AddDays(-10), returned: new DateTime(2026, 11, 14)));
        RepairStore.Upsert(Repairs, Rec("wed", VanThu, Today.AddDays(-2), returned: Today));
        Assert.Equal("Xong từ T7 (14/11): 2", Make().DoneWeekText);
    }

    [Fact]
    public void Overview_filters_by_received_date_from_and_to()
    {
        RepairStore.Upsert(Repairs, Rec("old", Kt01, Today.AddDays(-20)));
        RepairStore.Upsert(Repairs, Rec("mid", VanThu, Today.AddDays(-5)));
        RepairStore.Upsert(Repairs, Rec("new", Me, Today));
        var vm = Make();
        Assert.Equal(3, vm.Rows.Count);
        vm.FilterFrom = Today.AddDays(-7);
        Assert.Equal(new[] { "mid", "new" }, vm.Rows.Select(r => r.Record.Id).OrderBy(x => x));
        vm.FilterTo = Today.AddDays(-1);                            // both ends inclusive, by received date
        Assert.Equal("mid", Assert.Single(vm.Rows).Record.Id);
        vm.ClearDateFilterCommand.Execute(null);
        Assert.Equal((null, null, 3), (vm.FilterFrom, vm.FilterTo, vm.Rows.Count));
    }

    [Fact]
    public async Task Overview_highlights_repairs_over_three_days_and_complete_returns_the_machine()
    {
        RepairStore.Upsert(Repairs, Rec("late", Kt01, Today.AddDays(-5)));
        RepairStore.Upsert(Repairs, Rec("new", VanThu, Today.AddDays(-1)));
        var vm = Make();
        Assert.Equal(("late", true, "⚠ Đang sửa · 5 ngày"), (vm.Rows[0].Record.Id, vm.Rows[0].Over, vm.Rows[0].DaysText));
        Assert.False(vm.Rows[1].Over);
        Assert.Equal(("⚠ Quá 3 ngày: 1", "Đang sửa: 2"), (vm.OverText, vm.OngoingText));

        vm.SelectedRow = vm.Rows[0];
        vm.ReturnDate = Today.AddDays(-6);                          // before it was received
        await vm.CompleteCommand.ExecuteAsync(null);
        Assert.Equal("Ngày trả không được trước ngày nhận", vm.Error);
        vm.ReturnDate = Today;
        await vm.CompleteCommand.ExecuteAsync(null);
        Assert.Equal(Today, RepairStore.Read(Repairs).Single(r => r.Id == "late").Returned);
        Assert.Equal("new", Assert.Single(vm.Rows).Record.Id);      // "Đang sửa" filter
        Assert.Equal("Xong tháng này: 1", vm.DoneMonthText);
        vm.StatusFilter = "Đã xong";
        Assert.Equal("⚠ Xong · 5 ngày", Assert.Single(vm.Rows).DaysText);   // finished late is still flagged
    }

    [Fact]
    public async Task Ticked_rows_are_completed_or_deleted_together_and_edit_needs_exactly_one()
    {
        RepairStore.Upsert(Repairs, Rec("a", Kt01, Today.AddDays(-2)));
        RepairStore.Upsert(Repairs, Rec("b", VanThu, Today.AddDays(-1)));
        RepairStore.Upsert(Repairs, Rec("c", Me, Today));
        var vm = Make();
        Assert.Equal(new[] { 1, 2, 3 }, vm.Rows.Select(r => r.Stt));
        vm.AllChecked = true;
        Assert.True(vm.Rows.All(r => r.IsChecked));
        Assert.Equal("Đang chọn 3 máy", vm.SelectedRowText);
        Assert.False(vm.EditRowCommand.CanExecute(null));
        vm.Rows[2].IsChecked = false;
        Assert.Null(vm.AllChecked);                                 // some ticked

        Assert.Equal("Hoàn thành 2 máy", vm.CompleteLabel);
        vm.OpenCompleteCommand.Execute(null);                       // the small box asking who takes them back and when
        Assert.True(vm.IsCompleteOpen);
        vm.PickedUpBy = "Lê Thị Hoa (KeToan)";                     // whoever comes to take them back
        await vm.CompleteCommand.ExecuteAsync(null);
        Assert.False(vm.IsCompleteOpen);
        Assert.Equal("Đã trả 2 máy", vm.Status);
        Assert.Equal(2, RepairStore.Read(Repairs).Count(r => r.PickedUpBy == "Lê Thị Hoa (KeToan)"));
        Assert.Equal("", vm.PickedUpBy);
        Assert.Equal("c", Assert.Single(vm.Rows).Record.Id);
        Assert.Equal(2, RepairStore.Read(Repairs).Count(r => r.Returned == Today));

        vm.StatusFilter = "Tất cả";
        vm.Rows[0].IsChecked = true; vm.Rows[1].IsChecked = true;
        _confirm = false; await vm.DeleteRowCommand.ExecuteAsync(null);
        Assert.Equal(3, RepairStore.Read(Repairs).Count);
        _confirm = true; await vm.DeleteRowCommand.ExecuteAsync(null);
        Assert.Equal("Đã xóa 2 lần sửa chữa", vm.Status);
        Assert.Single(RepairStore.Read(Repairs));
    }

    [Fact]
    public async Task Edit_keeps_the_record_id_and_receiver_and_delete_asks_first()
    {
        RepairStore.Upsert(Repairs, Rec("a", Kt01, Today.AddDays(-2)));
        var vm = Make();
        vm.SelectedRow = vm.Rows[0];
        vm.EditRowCommand.Execute(null);
        var card = Assert.Single(vm.Cards);
        Assert.Equal(("Sửa lần sửa chữa", "Không lên nguồn", Kt01, "KeToan"), (vm.FormTitle, card.Reason, card.Machine, vm.IntakeUnit));
        Assert.False(vm.CanAddMachines);
        card.Reason = "Thay bộ nguồn 450W";
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        var r = Assert.Single(RepairStore.Read(Repairs));
        Assert.Equal(("a", "admin", "Thay bộ nguồn 450W"), (r.Id, r.Receiver, r.Reason));

        vm.SelectedRow = vm.Rows[0];
        _confirm = false; await vm.DeleteRowCommand.ExecuteAsync(null);
        Assert.Single(RepairStore.Read(Repairs));
        _confirm = true; await vm.DeleteRowCommand.ExecuteAsync(null);
        Assert.Empty(RepairStore.Read(Repairs));
    }

    [Fact]
    public void History_looks_up_by_text_identifier_and_dates_and_exports_what_is_shown()
    {
        RepairStore.Upsert(Repairs, Rec("a", Kt01, new DateTime(2026, 11, 10), new DateTime(2026, 11, 15)));
        RepairStore.Upsert(Repairs, Rec("b", VanThu, new DateTime(2026, 10, 20), new DateTime(2026, 10, 21), phone: "0987 654 321"));
        RepairStore.Upsert(Repairs, Rec("c", Kt01, new DateTime(2026, 5, 5), new DateTime(2026, 5, 5)));
        var vm = Make();
        vm.OpenHistoryCommand.Execute(null);
        Assert.Equal(2, vm.HistoryRows.Count);                      // default: the last 3 months
        vm.HistoryQuery = "0987";
        Assert.Equal("b", Assert.Single(vm.HistoryRows).Record.Id);
        vm.HistoryQuery = "fc:9d:05:25";
        Assert.Equal("a", Assert.Single(vm.HistoryRows).Record.Id);
        vm.HistoryQuery = ""; vm.HistoryFrom = new DateTime(2026, 1, 1);
        Assert.Equal(3, vm.HistoryRows.Count);
        Assert.True(vm.HistoryRows.Single(r => r.Record.Id == "a").Over);

        _saveAs = Path.Combine(_dir, "lich-su.csv");
        vm.ExportHistoryCommand.Execute(null);
        Assert.Equal(4, File.ReadAllLines(_saveAs).Length);          // header + 3
        Assert.Equal("Đã xuất 3 lần sửa", vm.Status);
    }
    [Fact]
    public async Task A_chosen_unit_limits_the_search_to_its_machines_and_save_refuses_a_machine_of_another_unit()
    {
        var vm = Make();
        vm.IntakeUnit = "KeToan";
        vm.SearchText = "fc-9d-05";
        var hit = Assert.Single(vm.Hits);
        Assert.Equal(Kt01, hit.Machine);
        Assert.Null(vm.HitsHeader);
        vm.SearchText = "FC-9D-05-77";
        Assert.Empty(vm.Hits);
        Assert.Equal("Không có máy nào khớp “FC-9D-05-77”", vm.HitsHeader);

        // Unit changed after a machine was added: the machine stays with its own unit.
        vm.SearchText = "ADF4122";
        vm.AcceptCommand.Execute(null);
        vm.Cards[0].Reason = "Không lên nguồn";
        vm.IntakeUnit = "VanThu";
        await vm.SaveIntakeCommand.ExecuteAsync(null);
        Assert.Equal("Máy KeToan · PTH-KT-01 thuộc đơn vị KeToan — chỉ tiếp nhận máy của VanThu (bỏ máy này hoặc chọn lại đơn vị)", vm.Error);
        Assert.False(File.Exists(Repairs));
    }
}
