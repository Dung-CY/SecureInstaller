using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Drivers;
using static Installer.App.Tests.DevicesPageTests;

namespace Installer.App.Tests;

public class RepairResultTests
{
    static readonly RepairStep Ok = new(Strings.ProblemPaused, Strings.RepairResumed, true);
    static readonly RepairStep Bad = new(Strings.ProblemSpooler, Strings.RepairTimeout, false);
    static DeviceState Printer(params DeviceProblem[] p) => Dev("Canon LBP2900", problems: p);
    static DeviceState Scanner(params DeviceProblem[] p) => Dev("Epson V39", DeviceKind.Scanner, problems: p);
    static RepairResultViewModel Box(RepairResult r, bool? sent = null, DeviceState? before = null, Action<string>? print = null) =>
        RepairResultViewModel.ForRepair(before ?? Printer(), r, sent, print ?? (_ => { }));

    [Fact]
    public void Fixed_asks_for_a_test_page_or_a_test_scan()
    {
        var a = Box(new(new[] { Ok }, true, Printer()));
        Assert.Equal(("Canon LBP2900", "Kết quả kiểm tra và sửa lỗi", "ok", "Đã sửa xong. Hãy in thử một trang.", "In thử"), (a.Title, a.Subtitle, a.NoteTone, a.NoteHead, a.PrimaryText));
        Assert.Equal(new ResultRow(Strings.ProblemPaused, Strings.RepairResumed, "ok"), Assert.Single(a.Rows));
        var s = Box(new(new[] { Ok }, true, Scanner()), before: Scanner());
        Assert.Equal(("Đã sửa xong. Hãy quét thử một trang.", (string?)null), (s.NoteHead, s.PrimaryText));
        var healthy = Box(new(Array.Empty<RepairStep>(), true, Printer()));
        Assert.Equal("Không thấy lỗi nào. Hãy in thử một trang.", healthy.NoteHead);
        Assert.Single(healthy.Rows);
        var reboot = Box(new(new[] { new RepairStep(Strings.RepairDriver, Strings.RepairDriverReboot, true) }, true, Printer()));
        Assert.Equal(("Đã sửa xong. Hãy khởi động lại máy rồi in thử một trang.", (string?)null), (reboot.NoteHead, reboot.PrimaryText));
    }

    [Theory]
    [InlineData(true, "Chưa tự sửa được. Đã gửi lỗi cho quản trị.")]
    [InlineData(false, "Chưa tự sửa được. Lỗi sẽ được gửi cho quản trị khi có kết nối lại.")]
    [InlineData(null, "Chưa tự sửa được.")]
    public void Not_fixed_says_sent_only_when_it_is(bool? sent, string head)
    {
        var b = Box(new(new[] { Ok, Bad }, false, Printer(P(ProblemKind.ServiceStopped)), Found: new[] { P(ProblemKind.ServiceStopped) }), sent);
        Assert.Equal(("warn", head, "Thử lại"), (b.NoteTone, b.NoteHead, b.PrimaryText));
        Assert.Contains("rút cáp USB, tắt máy in 10 giây, bật lại rồi cắm sang cổng USB khác.", b.NoteBody);
        Assert.DoesNotContain("in thử", b.NoteBody);
        Assert.Equal(new[] { "ok", "danger" }, b.Rows.Select(r => r.Tone));
        Assert.Contains("tắt máy scan", Box(new(new[] { Bad }, false, Scanner(P(ProblemKind.ServiceStopped))), sent, Scanner()).NoteBody);
    }

    [Fact]
    public async Task Thu_lai_closes_with_yes()
    {
        var b = Box(new(new[] { Bad }, false, Printer(P(ProblemKind.Offline))));
        bool? closed = null; b.Close = ok => closed = ok;
        await b.PrimaryCommand.ExecuteAsync(null);
        Assert.True(closed);
    }

    [Fact]
    public void A_print_error_always_ends_with_a_test_print_and_a_failed_driver_install_names_itself()
    {
        var print = Box(new(new[] { Bad }, false, Printer(P(ProblemKind.PrintError, 0x709)), Found: new[] { P(ProblemKind.PrintError, 0x709) }), true);
        Assert.EndsWith("Sau đó in thử một trang.", print.NoteBody);
        var offline = Printer(P(ProblemKind.Offline));
        Assert.Equal("Cài driver chưa thành công", Box(new(new[] { new RepairStep(Strings.RepairDriver, Strings.DriverInstallFailed, false) }, false, offline)).Subtitle);
        Assert.Equal("Kết quả kiểm tra và sửa lỗi", Box(new(new[] { new RepairStep(Strings.RepairDriver, Strings.RepairNoVaultDriver, false) }, false, offline)).Subtitle);
    }

    [Fact]
    public void What_could_not_be_read_is_no_fault_found()
    {
        var u = Box(new(new[] { new RepairStep(Strings.RepairRead, Strings.RepairUnreadable, false) }, false, null), null, Dev("Canon", complete: false));
        Assert.Equal(("Chưa kiểm tra được hết.", "Thử lại"), (u.NoteHead, u.PrimaryText));
        Assert.Contains("khởi động lại máy", u.NoteBody);
        var gone = Box(new(new[] { new RepairStep(Strings.RepairRead, Strings.RepairDeviceGone, false) }, false, null, Found: Array.Empty<DeviceProblem>()));
        Assert.Equal("Chưa kiểm tra được hết.", gone.NoteHead);
        Assert.Contains("Cắm lại cáp USB", gone.NoteBody);
    }

    [Fact]
    public void Advice_claims_neither_a_fix_nor_a_report()
    {
        var c = Box(new(new[] { Ok, new RepairStep("Lỗi khi in: máy in hết giấy", Strings.AdvicePaper, false) }, false, Printer(), Advice: true, Found: new[] { P(ProblemKind.PrintError, 0x1C) }));
        Assert.Equal(("warn", "Cần bạn làm tiếp.", "In thử"), (c.NoteTone, c.NoteHead, c.PrimaryText));
        Assert.Contains("in thử một trang", c.NoteBody);
        Assert.Equal(new[] { "ok", "warn" }, c.Rows.Select(r => r.Tone));
        Assert.DoesNotContain("Đã sửa xong", c.NoteHead + c.NoteBody);
        Assert.DoesNotContain("quản trị", c.NoteHead + c.NoteBody);
    }

    [Fact]
    public async Task In_thu_prints_on_that_queue_in_the_background_and_tells_what_Windows_said()
    {
        string? queue = null; Exception? fail = null;
        using var go = new ManualResetEventSlim();
        var a = Box(new(new[] { Ok }, true, Printer()), print: q => { queue = q; go.Wait(10000); if (fail != null) throw fail; });
        var run = a.PrimaryCommand.ExecuteAsync(null);                  // returns while Windows still works
        Assert.False(run.IsCompleted);
        Assert.Equal("Đang gửi trang in thử…", a.Status);
        Assert.False(a.PrimaryCommand.CanExecute(null));
        go.Set();
        await run;
        Assert.Equal("Canon LBP2900", queue);
        Assert.Equal("Đã gửi trang in thử tới máy in. Hãy xem tờ giấy vừa in ra.", a.Status);
        Assert.Null(a.Error);
        fail = new Installer.Core.Errors.UserMessageException(Strings.TestPageDenied);
        await a.PrimaryCommand.ExecuteAsync(null);
        Assert.Equal((null, Strings.TestPageDenied), (a.Status, a.Error));
    }

    [Fact]
    public void Download_result_lists_every_driver_with_its_reason()
    {
        DriverExportResult R(string n, DriverExportState s, string m, string? f = null) => new(n, n, s, m, f);
        var all = RepairResultViewModel.ForExport(new[] { R("A", DriverExportState.Done, "x", @"E:\Driver may in\A") }, _ => { });
        Assert.Equal(("Tải driver về", "ok", "Đã tải xong 1 driver."), (all.Title, all.NoteTone, all.NoteHead));
        Assert.Equal(@"Lưu trong E:\Driver may in", all.Subtitle);
        var some = RepairResultViewModel.ForExport(new[] { R("A", DriverExportState.Done, "x", @"E:\Driver may in\A"), R("B", DriverExportState.Failed, "Hết chỗ"), R("C", DriverExportState.Cancelled, "Đã hủy") }, _ => { });
        Assert.Equal(("warn", "Tải được 1/3 driver."), (some.NoteTone, some.NoteHead));
        Assert.Equal(new[] { new ResultRow("A", "Đã tải", "ok"), new("B", "Chưa tải được", "danger", "Hết chỗ"), new("C", "Đã hủy", "muted") }, some.Rows);
        var none = RepairResultViewModel.ForExport(new[] { R("B", DriverExportState.Failed, "Hết chỗ") }, _ => { });
        Assert.Equal(("Chưa tải được driver nào.", (string?)null), (none.NoteHead, none.PrimaryText));
    }
}
