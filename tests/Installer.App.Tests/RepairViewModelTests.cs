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
        new(Master, Repairs, "nv01", me, () => Today, _ => _saveAs, _ => _confirm, () => { });

    static RepairRecord Rec(string id, SystemMachine m, DateTime received, DateTime? returned = null, string phone = "0912 345 678") =>
        new(id, m.Unit, m.Hostname, m.Ids, received, "admin", "Không lên nguồn", "Nguyễn Văn An", phone, null, returned);

    [Fact]
    public void Typing_lists_matches_with_all_three_identifiers_and_marks_missing_ones()
    {
        var vm = Make();
        vm.SearchText = "fc-9d-05";
        Assert.True(vm.IsDropOpen);
        Assert.Equal("2 máy khớp “fc-9d-05”", vm.HitsHeader);
        var kt = vm.Hits[0];
        Assert.Equal(("KeToan · PTH-KT-01", "ADF4122", "FC-9D-05-25-A9-CB", "ASDFKJ232KJ4"), (kt.Title, kt.Serial.Value, kt.Mac.Value, kt.Disk.Value));
        Assert.Equal("✓ Đủ 3 thông số · chưa sửa", kt.Badge);
        var vt = vm.Hits[1];
        Assert.Equal(("VanThu · (chưa có tên máy)", "chưa có", true), (vt.Title, vt.Serial.Value, vt.Serial.Missing));
        Assert.Same(kt, vm.Highlighted);
    }

    [Fact]
    public void Empty_box_offers_this_machine_first_and_keyboard_picks()
    {
        var vm = Make(Me);
        vm.OpenDropCommand.Execute(null);
        Assert.True(Assert.Single(vm.Hits).IsThisMachine);
        Assert.StartsWith("Máy đang mở phần mềm: TaiChinh · PTH-TC-09", vm.Hits[0].Title);

        vm.SearchText = "fc9d05";
        vm.MoveCommand.Execute(1);                                  // ↓ to the second hit
        vm.AcceptCommand.Execute(null);                             // Enter
        Assert.Equal(VanThu, vm.Selected);
        Assert.False(vm.IsDropOpen);
        Assert.Equal("VanThu · (chưa có tên máy)", vm.SearchText);
        Assert.Equal("Seri chưa có · MAC FC-9D-05-77-10-02 · Ổ chưa có", vm.SelectedIdsText);
    }

    [Fact]
    public void Intake_needs_a_machine_and_a_reason_then_records_the_receiver_and_date()
    {
        var vm = Make();
        vm.SaveIntakeCommand.Execute(null);
        Assert.StartsWith("Chọn máy trong danh sách", vm.Error);
        vm.SearchText = "PTH-KT"; vm.AcceptCommand.Execute(null);
        vm.SaveIntakeCommand.Execute(null);
        Assert.Equal("Nhập lý do sửa chữa", vm.Error);

        vm.Reason = "Không lên nguồn"; vm.Repairer = "Nguyễn Văn An"; vm.Phone = "0912 345 678";
        Assert.Equal(Today, vm.ReceivedDate);                       // defaults to the computer's date
        vm.SaveIntakeCommand.Execute(null);
        Assert.Null(vm.Error);
        var r = Assert.Single(RepairStore.Read(Repairs));
        Assert.Equal(("nv01", Today, "PTH-KT-01", (DateTime?)null), (r.Receiver, r.Received, r.Hostname, r.Returned));
        Assert.Equal("Đang sửa · hôm nay", Assert.Single(vm.Rows).DaysText);
        Assert.Equal("", vm.SearchText);                            // form cleared for the next machine
    }

    [Fact]
    public void Manual_entry_adds_the_machine_to_master_and_refuses_a_known_one()
    {
        var vm = Make();
        vm.SearchText = "3C-52-82-11-AB-09";
        Assert.Empty(vm.Hits);
        vm.AcceptCommand.Execute(null);                             // Enter with no match → type it by hand
        Assert.True(vm.ManualMode);
        Assert.Equal("3C-52-82-11-AB-09", vm.ManualMac);            // what was typed is kept
        vm.ManualUnit = "TaiChinh"; vm.ManualHost = "PTH-TC-05"; vm.ManualSerial = "8CG1234XYZ"; vm.Reason = "Thay ổ cứng";
        vm.ReceivedDate = new DateTime(2026, 11, 16);               // a date can be typed / picked
        vm.SaveIntakeCommand.Execute(null);
        Assert.Null(vm.Error);
        Assert.Contains(MasterStore.Read(Master), m => m.Hostname == "PTH-TC-05" && m.Ids == "8CG1234XYZ | 3C-52-82-11-AB-09 |");
        Assert.Equal(new DateTime(2026, 11, 16), Assert.Single(RepairStore.Read(Repairs)).Received);

        vm.StartManualCommand.Execute(null);
        vm.ManualSerial = "adf4122"; vm.Reason = "x";
        vm.SaveIntakeCommand.Execute(null);
        Assert.StartsWith("Máy này đã có trong Dữ liệu tổng: KeToan · PTH-KT-01", vm.Error);
    }

    [Fact]
    public void Overview_highlights_repairs_over_three_days_and_complete_returns_the_machine()
    {
        RepairStore.Upsert(Repairs, Rec("late", Kt01, Today.AddDays(-5)));
        RepairStore.Upsert(Repairs, Rec("new", VanThu, Today.AddDays(-1)));
        var vm = Make();
        Assert.Equal(("late", true, "⚠ Đang sửa · 5 ngày"), (vm.Rows[0].Record.Id, vm.Rows[0].Over, vm.Rows[0].DaysText));
        Assert.False(vm.Rows[1].Over);
        Assert.Equal(("⚠ Quá 3 ngày: 1", "Đang sửa: 2"), (vm.OverText, vm.OngoingText));

        vm.SelectedRow = vm.Rows[0];
        vm.ReturnDate = Today.AddDays(-6);                          // before it was received
        vm.CompleteCommand.Execute(null);
        Assert.Equal("Ngày trả không được trước ngày nhận", vm.Error);
        vm.ReturnDate = Today;
        vm.CompleteCommand.Execute(null);
        Assert.Equal(Today, RepairStore.Read(Repairs).Single(r => r.Id == "late").Returned);
        Assert.Equal("new", Assert.Single(vm.Rows).Record.Id);      // "Đang sửa" filter
        Assert.Equal("Xong tháng này: 1", vm.DoneMonthText);
        vm.StatusFilter = "Đã xong";
        Assert.Equal("⚠ Xong · 5 ngày", Assert.Single(vm.Rows).DaysText);   // finished late is still flagged
    }

    [Fact]
    public void Edit_keeps_the_record_id_and_receiver_and_delete_asks_first()
    {
        RepairStore.Upsert(Repairs, Rec("a", Kt01, Today.AddDays(-2)));
        var vm = Make();
        vm.SelectedRow = vm.Rows[0];
        vm.EditRowCommand.Execute(null);
        Assert.Equal(("Sửa lần sửa chữa", "Không lên nguồn", Kt01), (vm.FormTitle, vm.Reason, vm.Selected));
        vm.Reason = "Thay bộ nguồn 450W";
        vm.SaveIntakeCommand.Execute(null);
        var r = Assert.Single(RepairStore.Read(Repairs));
        Assert.Equal(("a", "admin", "Thay bộ nguồn 450W"), (r.Id, r.Receiver, r.Reason));

        vm.SelectedRow = vm.Rows[0];
        _confirm = false; vm.DeleteRowCommand.Execute(null);
        Assert.Single(RepairStore.Read(Repairs));
        _confirm = true; vm.DeleteRowCommand.Execute(null);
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
}
