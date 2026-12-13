using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.App.Tests;

/// <summary>"Máy in, máy scan": device states, repair, downloads. Everything behind the page is a fake.</summary>
public class DevicesPageTests
{
    internal static PackageEntry Pkg(string id, string name) => new(id, name, "1.0", InstallerType.Zip, "a.zip", "", null, 60,
        new DetectRule(null, "^x$"), new(), new(), new(), "b.enc", "00", "AA==", BlobSize: 3 << 20, Hidden: true);
    static DriverInfo Drv(string id, string name, string cls, string hw, string provider = "Canon", bool multi = false) =>
        new(id, name, cls, provider, "01/02/2024,3.4.5.6", new() { hw }, new() { name + " Series" }, "00", "MS", Multi: multi);

    internal static Catalog Cat => Catalog.Empty() with
    {
        Packages = new() { Pkg("drv-1", "Canon LBP2900"), Pkg("drv-2", "Máy quét Epson V39"), Pkg("drv-3", "Brother MFC"), Pkg("drv-4", "HP Smart") },
        Drivers = new()
        {
            Drv("drv-1", "Canon LBP2900", "Printer", @"USBPRINT\CANONLBP2900"), Drv("drv-2", "Máy quét Epson V39", "Image", @"USB\VID_04B8&PID_013D", "Epson"),
            Drv("drv-3", "Brother MFC", "Printer", @"USB\VID_04F9&PID_0001", "Brother", multi: true), Drv("drv-4", "HP Smart", "Image", @"USBPRINT\HPSMART", "HP"),
        },
    };

    internal static DeviceState Dev(string name, DeviceKind kind = DeviceKind.Printer, string? hw = null, bool complete = true, params DeviceProblem[] problems)
    {
        var id = @"USB\" + name;
        var d = new UsbDevice(id, id, kind, name, new() { hw ?? id }, new(), problems.Any(p => p.Kind == ProblemKind.NoDriver) ? 28 : 0);
        return new(id, d, new[] { id }, kind == DeviceKind.Printer ? new PrinterQueue(name, "USB001", name, "winprint", false, false, Array.Empty<uint>()) : null, problems, complete);
    }
    internal static DeviceProblem P(ProblemKind k, uint code = 0, int count = 0) => new(k, DeviceKind.Printer, code, count);

    static DeviceState Canon => Dev("Canon LBP2900", hw: @"USBPRINT\CANONLBP2900", problems: P(ProblemKind.NoDriver));
    static DeviceState Broken => Dev("HP 107a", problems: new[] { P(ProblemKind.Offline), P(ProblemKind.StuckJobs, count: 3) });
    static DeviceState Unknown => Dev(UsbDevices.UnnamedPrinter, hw: @"USB\VID_04B8&PID_1129", problems: P(ProblemKind.NoDriver));

    sealed class Fakes
    {
        public List<DeviceState>? Found = new();
        public int Reads, Repairs, Sends;
        public bool Reported = true, Locked;
        public bool? Sent = true;
        public List<object> Dialogs = new();
        public Queue<bool> Answers = new();
        public List<PackageEntry> Installed = new();
        public TaskCompletionSource<RepairResult>? Hold;
        public RepairResult Result = new(Array.Empty<RepairStep>(), true, null);
        public CancellationToken Ct;
        public Func<int, Task<bool>> Ask = null!;
        public DevicesViewModel Vm;

        public Fakes()
        {
            Vm = new DevicesViewModel
            {
                Read = () => { Interlocked.Increment(ref Reads); return Found; },
                Report = _ => Task.FromResult(Reported),
                Repair = (_, ask, p, ct) => { (Ct, Ask) = (ct, ask); p.Report(new(null, "Bước 1")); Repairs++; return Hold?.Task ?? Task.FromResult(Result); },
                Send = (_, _) => { Sends++; return Task.FromResult(Sent); },
                Install = Installed.Add,
                ShowDialog = d => { Dialogs.Add(d); return Answers.TryDequeue(out var a) && a; },
                Locked = () => Locked,
                Confirm = _ => true,
            };
            Vm.Use(Cat);
        }
        public async Task<DevicesViewModel> Load(params DeviceState[] found) { Found = found.ToList(); await Vm.RefreshAsync(); return Vm; }
    }

    /// <summary>The grey buttons say why, here and on the main list.</summary>
    [Fact]
    public async Task Locked_buttons_have_a_reason()
    {
        var f = new Fakes { Hold = new() };
        await f.Load(Broken);
        Assert.Null(f.Vm.LockReason);
        var said = new List<string?>();
        f.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(f.Vm.LockReason)) said.Add(f.Vm.LockReason); };
        var home = PackageListViewModelTests.AdminHome();
        home.DevicesPage = f.Vm;
        var run = f.Vm.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal(DevicesViewModel.JobReason, said.Last());
        Assert.Equal(DevicesViewModel.JobReason, home.LockReason);
        Assert.Equal("Quản trị: " + DevicesViewModel.JobReason, home.AdminTip);
        f.Hold.SetResult(f.Result);
        await run;
        Assert.Null(said.Last());
        f.Locked = true; f.Vm.LockChanged();
        Assert.Equal(DevicesViewModel.QueueReason, said.Last());
        home.InstallDriver(Pkg("drv-1", "Canon"), home);
        Assert.Equal(DevicesViewModel.QueueReason, home.LockReason);
    }

    static async Task Until(Func<bool> ok) { for (var i = 0; i < 250 && !ok(); i++) await Task.Delay(20); Assert.True(ok()); }

    [Fact]
    public async Task Each_state_has_its_text_colour_and_one_action_with_the_work_first()
    {
        var f = new Fakes();
        var vm = await f.Load(Dev("Máy tốt"), Dev("Epson V39", DeviceKind.Scanner, complete: false), Unknown, Broken, Canon);
        Assert.Equal(new[]
        {
            "1 HP 107a|Máy in|Có lỗi: đang dùng ngoại tuyến; lệnh in bị kẹt|danger|Sửa lỗi|True",
            "2 Canon LBP2900|Máy in|Chưa có driver|warn|Cài ngay|True",
            "3 Máy in (chưa rõ tên)|Máy in|Kho chưa có driver, đã báo quản trị|muted||False",
            "4 Máy tốt|Máy in|Đang dùng tốt|ok|Kiểm tra|False",
            "5 Epson V39|Máy scan|Chưa kiểm tra được hết|muted|Kiểm tra|False",
        }, vm.Devices.Select(d => $"{d.Stt} {d.Name}|{d.KindText}|{d.StateText}|{d.Tone}|{d.ActionText}|{d.IsPrimary}"));
        Assert.Equal(UsbDevices.UnnamedPrinter + " VID_04B8&PID_1129", vm.Devices[2].Title);
        Assert.Equal("HP 107a", vm.Devices[0].Title);
        Assert.Equal("2", vm.Badge);                                   // what the user can act on
        Assert.Equal(vm.Devices.Take(3), vm.Attention);                // the main screen shows the same rows, read once
        Assert.True(vm.HasAttention);
        Assert.Equal(1, f.Reads);
    }

    [Fact]
    public async Task Reported_is_said_only_when_the_admin_really_has_it()
    {
        var f = new Fakes { Reported = false };
        var vm = await f.Load(Unknown);
        Assert.Equal("Kho chưa có driver", vm.Devices[0].StateText);
        vm.Report = _ => throw new IOException();
        await vm.RefreshAsync();
        Assert.Equal("Kho chưa có driver", vm.Devices[0].StateText);
        Assert.Null(vm.Badge);
        vm.Report = _ => Task.FromResult(true);
        await vm.RefreshAsync();
        Assert.Equal("Kho chưa có driver, đã báo quản trị", vm.Devices[0].StateText);
    }

    [Fact]
    public async Task An_unreadable_or_hanging_Windows_keeps_the_rows_and_says_so()
    {
        var f = new Fakes();
        Assert.Null(f.Vm.DevicesNote);
        var vm = await f.Load();
        Assert.StartsWith("Không thấy máy in, máy scan nào", vm.DevicesNote);
        await f.Load(Canon);
        Assert.Null(vm.DevicesNote);
        f.Found = null;
        await vm.RescanCommand.ExecuteAsync(null);
        Assert.Single(vm.Devices);
        Assert.StartsWith("Chưa đọc được thiết bị đang kết nối", vm.DevicesNote);

        using var hang = new ManualResetEventSlim();
        vm.ReadLimit = TimeSpan.FromMilliseconds(100);
        vm.Read = () => { hang.Wait(10000); return new(); };
        var read = vm.RescanCommand.ExecuteAsync(null);
        Assert.True(vm.IsReading);
        Assert.False(vm.RescanCommand.CanExecute(null));
        await read;
        Assert.False(vm.IsReading);
        Assert.Single(vm.Devices);
        Assert.StartsWith("Chưa đọc được thiết bị đang kết nối", vm.DevicesNote);
        vm.ReadLimit = TimeSpan.FromSeconds(30);
        vm.Read = () => new() { Canon, Broken };
        await vm.RescanCommand.ExecuteAsync(null);
        hang.Set();                                                    // the late answer changes nothing
        await Task.Delay(50);
        Assert.Equal(2, vm.Devices.Count);
    }

    [Fact]
    public async Task Cai_ngay_hands_the_vault_package_to_the_queue_and_waits_while_one_runs()
    {
        var f = new Fakes();
        var vm = await f.Load(Canon, Broken);
        f.Locked = true; vm.LockChanged();
        Assert.All(vm.Devices, d => Assert.False(d.ActCommand.CanExecute(null)));
        f.Locked = false; vm.LockChanged();
        Assert.All(vm.Devices, d => Assert.True(d.ActCommand.CanExecute(null)));
        await vm.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal("drv-1", Assert.Single(f.Installed).Id);
        Assert.Equal(0, f.Repairs);
    }

    [Fact]
    public async Task A_repair_runs_alone_shows_its_step_then_its_result_and_reads_again()
    {
        var f = new Fakes { Hold = new() };
        var vm = await f.Load(Broken, Dev("Máy tốt"), Canon);
        var changes = 0; vm.BusyChanged = () => changes++;
        var run = vm.Devices[0].ActCommand.ExecuteAsync(null);
        await Until(() => vm.JobStep == "Bước 1");
        Assert.Equal((true, "Đang sửa lỗi: HP 107a"), (vm.IsBusy, vm.JobTitle));
        Assert.Contains("Đang sửa lỗi máy in, máy scan", vm.BusyMessage);
        Assert.All(vm.Devices, d => Assert.False(d.ActCommand.CanExecute(null)));
        Assert.False(vm.RescanCommand.CanExecute(null));
        Assert.False(vm.DownloadCommand.CanExecute(null));
        Assert.Equal(1, changes);

        f.Found = new() { Dev("HP 107a") };
        f.Hold.SetResult(new(new[] { new RepairStep("Máy in đang tạm dừng", "Đã cho in tiếp", true) }, true, Dev("HP 107a")));
        await run;
        Assert.Equal((false, 2), (vm.IsBusy, changes));
        Assert.Null(vm.BusyMessage);
        Assert.Equal("HP 107a", Assert.IsType<RepairResultViewModel>(Assert.Single(f.Dialogs)).Title);
        Assert.Equal(0, f.Sends);                                      // fixed: nothing for the admin
        await Until(() => vm.Devices is [{ StateText: "Đang dùng tốt" }]);
        Assert.Null(vm.Badge);
    }

    [Fact]
    public async Task Thu_lai_repairs_again_and_the_admin_is_told_each_time()
    {
        var f = new Fakes { Result = new(new[] { new RepairStep("a", Strings.RepairNotFixed, false) }, false, Broken) };
        f.Answers.Enqueue(true);
        var vm = await f.Load(Broken);
        await vm.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal((2, 2, 2), (f.Repairs, f.Sends, f.Dialogs.Count));
        Assert.Equal("Chưa tự sửa được. Đã gửi lỗi cho quản trị.", ((RepairResultViewModel)f.Dialogs[0]).NoteHead);
    }

    [Fact]
    public async Task Advice_for_the_user_is_never_sent()
    {
        var f = new Fakes { Result = new(new[] { new RepairStep("Lỗi khi in", Strings.AdvicePaper, false) }, false, Dev("HP 107a"), Advice: true) };
        var vm = await f.Load(Broken);
        await vm.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal((0, 1), (f.Sends, f.Dialogs.Count));
    }

    [Fact]
    public async Task Huy_stops_without_a_result_box_or_a_report()
    {
        var f = new Fakes { Hold = new() };
        var vm = await f.Load(Broken);
        var run = vm.Devices[0].ActCommand.ExecuteAsync(null);
        await Until(() => vm.JobStep == "Bước 1");
        vm.CancelJobCommand.Execute(null);
        Assert.True(f.Ct.IsCancellationRequested);
        Assert.False(vm.CancelJobCommand.CanExecute(null));
        Assert.Equal("Đang dừng…", vm.JobStep);
        f.Hold.SetResult(new(Array.Empty<RepairStep>(), false, null, Cancelled: true));
        await run;
        Assert.Equal((0, 0, Strings.RepairCancelled), (f.Dialogs.Count, f.Sends, vm.Status));
    }

    [Fact]
    public async Task Stuck_jobs_are_deleted_only_after_a_yes()
    {
        var f = new Fakes { Hold = new() };
        var vm = await f.Load(Broken);
        string? asked = null; var answer = false;
        vm.Confirm = t => { asked = t; return answer; };
        _ = vm.Devices[0].ActCommand.ExecuteAsync(null);
        await Until(() => f.Repairs == 1);
        Assert.False(await Task.Run(() => f.Ask(3)));
        Assert.Contains("xóa 3 lệnh in bị kẹt", asked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HP 107a", asked);
        answer = true;
        Assert.True(await Task.Run(() => f.Ask(3)));
        vm.Confirm = _ => throw new InvalidOperationException();
        Assert.False(await Task.Run(() => f.Ask(3)));
        vm.End();                                                      // the session ended: nobody to ask
        asked = null; vm.Confirm = t => { asked = t; return true; };
        Assert.False(await Task.Run(() => f.Ask(3)));
        Assert.Null(asked);
    }

    [Fact]
    public async Task A_session_that_ends_stops_the_repair_and_hears_nothing_more()
    {
        var f = new Fakes { Hold = new() };
        var vm = await f.Load(Broken);
        var run = vm.Devices[0].ActCommand.ExecuteAsync(null);
        await Until(() => f.Repairs == 1);
        vm.End();
        Assert.True(f.Ct.IsCancellationRequested);
        f.Hold.SetResult(new(new[] { new RepairStep("a", "b", false) }, false, Broken));
        await run;
        Assert.Equal((0, 0, 1), (f.Dialogs.Count, f.Sends, f.Reads));
        await vm.RefreshAsync(true);
        Assert.Equal(1, f.Reads);
    }

    [Fact]
    public async Task A_result_box_still_open_is_closed_with_its_session()
    {
        var f = new Fakes { Result = new(new[] { new RepairStep("a", "b", false) }, false, Broken) };
        var vm = await f.Load(Broken);
        bool? closed = null;
        vm.ShowDialog = d => { ((DialogViewModel)d).Close = ok => closed = ok; vm.End(); return true; };   // as if Thử lại came too late
        await vm.Devices[0].ActCommand.ExecuteAsync(null);
        Assert.Equal((false, 1), (closed, f.Repairs));
    }

    // ---------- drivers of the vault ----------

    [Fact]
    public void Drivers_are_listed_filtered_searched_and_numbered()
    {
        var vm = new Fakes().Vm;
        Assert.Equal(new[] { "Brother MFC|Máy in, scan|Brother|3.4.5.6|3,0 MB", "Canon LBP2900|Máy in|Canon|3.4.5.6|3,0 MB", "HP Smart|Máy in, scan|HP|3.4.5.6|3,0 MB", "Máy quét Epson V39|Máy scan|Epson|3.4.5.6|3,0 MB" },
            vm.Drivers.Rows.Select(d => $"{d.Name}|{d.KindText}|{d.Provider}|{d.Version}|{d.SizeText}"));
        Assert.Equal(("Tất cả (4)", "Máy in (3)", "Máy scan (3)"), (vm.AllLabel, vm.PrinterLabel, vm.ScannerLabel));
        vm.SetFilterCommand.Execute("scanner");
        Assert.Equal(new[] { "1 Brother MFC", "2 HP Smart", "3 Máy quét Epson V39" }, vm.Drivers.Rows.Select(d => $"{d.Stt} {d.Name}"));
        vm.Search = "may quet";
        Assert.Equal("Máy quét Epson V39", Assert.Single(vm.Drivers.Rows).Name);
        vm.Search = "v39 series";                                       // a model of the .inf
        Assert.Single(vm.Drivers.Rows);
        Assert.Null(vm.DriversNote);
        vm.Search = "lbp2900";
        Assert.Equal("Không có driver nào khớp với bộ lọc và từ tìm.", vm.DriversNote);
        Assert.Equal("Máy scan (3)", vm.ScannerLabel);
        vm.Use(Catalog.Empty());
        Assert.Equal("Kho chưa có driver máy in, máy scan nào.", vm.DriversNote);
    }

    [Fact]
    public async Task Select_all_ticks_the_shown_rows_and_the_download_takes_every_ticked_one()
    {
        var f = new Fakes();
        var vm = f.Vm;
        Assert.Equal("Tải về…", vm.DownloadLabel);
        Assert.False(vm.DownloadCommand.CanExecute(null));
        vm.Drivers.Rows.Single(d => d.Name == "Canon LBP2900").IsChecked = true;
        vm.SetFilterCommand.Execute("scanner");
        vm.Search = "epson";
        vm.Drivers.AllChecked = true;
        Assert.Equal("Tải về… (2)", vm.DownloadLabel);                 // the hidden Canon still counts
        vm.Use(Cat);                                                   // the catalog read again keeps the ticks
        Assert.Equal("Tải về… (2)", vm.DownloadLabel);

        IReadOnlyList<string>? ids = null; string? to = null; var opened = new List<string>();
        var hold = new TaskCompletionSource<List<DriverExportResult>?>();
        vm.PickFolder = () => @"E:\";
        vm.OpenFolder = opened.Add;
        vm.Export = (i, t, _, p, _) => { (ids, to) = (i, t); p.Report(new(40, "Đang tải 1/2")); return hold.Task; };
        var run = vm.DownloadCommand.ExecuteAsync(null);
        await Until(() => vm.JobStep == "Đang tải 1/2");
        Assert.Equal((40, false), (vm.JobPercent, vm.IsJobIndeterminate));
        Assert.Contains("Đang tải driver", vm.BusyMessage);
        Assert.Equal(new[] { "drv-1", "drv-2" }, ids!.Order());
        Assert.Equal(@"E:\", to);
        hold.SetResult(new() { new("drv-1", "Canon LBP2900", DriverExportState.Done, "ok", @"E:\Driver may in\Canon LBP2900"), new("drv-2", "Epson", DriverExportState.Failed, "Hết chỗ") });
        await run;
        var dlg = Assert.IsType<RepairResultViewModel>(Assert.Single(f.Dialogs));
        Assert.Equal("Mở thư mục", dlg.PrimaryText);
        await dlg.PrimaryCommand.ExecuteAsync(null);
        Assert.Equal(new[] { @"E:\Driver may in" }, opened);
        Assert.Equal(0, f.Reads);                                      // a download changes no device
    }

    [Fact]
    public async Task The_scan_software_goes_along_only_for_a_ticked_scanner_that_has_one()
    {
        var vm = new Fakes().Vm;
        var cat = Cat;
        cat.Packages.Add(Pkg("naps2", "NAPS2"));
        vm.Use(cat with { Drivers = cat.Drivers!.Select(d => d.PackageId == "drv-2" ? d with { ScanAppId = "naps2" } : d).ToList() });
        var asked = new List<bool>();
        vm.PickFolder = () => @"E:\";
        vm.Export = (_, _, app, _, _) => { asked.Add(app); return Task.FromResult<List<DriverExportResult>?>(null); };
        vm.Drivers.Rows.Single(d => d.PackageId == "drv-1").IsChecked = true;
        Assert.Equal((false, "Kèm phần mềm scan"), (vm.CanAddScanApp, vm.ScanAppLabel));
        await vm.DownloadCommand.ExecuteAsync(null);
        vm.Drivers.Rows.Single(d => d.PackageId == "drv-2").IsChecked = true;
        Assert.Equal((true, "Kèm phần mềm scan (NAPS2)"), (vm.CanAddScanApp, vm.ScanAppLabel));
        await vm.DownloadCommand.ExecuteAsync(null);
        vm.WithScanApp = false;
        await vm.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(new[] { false, true, false }, asked);

        var dlg = RepairResultViewModel.ForExport(new[] { new DriverExportResult("drv-2", "Epson", DriverExportState.Done, "ok", @"E:\Driver may in\Epson", "Chưa kèm phần mềm scan: x") }, null);
        Assert.Equal(("warn", "Chưa kèm phần mềm scan: x", "warn"), (dlg.Rows[0].Tone, dlg.Rows[0].Sub, dlg.NoteTone));
    }

    [Fact]
    public async Task A_download_stops_quietly_when_nothing_is_picked_the_queue_started_or_the_session_is_gone()
    {
        var f = new Fakes();
        var exports = 0;
        f.Vm.Export = (_, _, _, _, _) => { exports++; return Task.FromResult<List<DriverExportResult>?>(null); };
        f.Vm.Drivers.Rows[0].IsChecked = true;
        f.Vm.PickFolder = () => null;
        await f.Vm.DownloadCommand.ExecuteAsync(null);
        f.Vm.PickFolder = () => { f.Locked = true; return @"E:\"; };   // opened while the folder box was up
        await f.Vm.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(0, exports);
        f.Locked = false;
        f.Vm.PickFolder = () => @"E:\";
        await f.Vm.DownloadCommand.ExecuteAsync(null);                 // null: the session was lost, the login screen says so
        Assert.Equal((1, 0, false), (exports, f.Dialogs.Count, f.Vm.IsBusy));
        f.Vm.Export = (ids, _, _, _, _) => Task.FromResult<List<DriverExportResult>?>(ids.Select(i => new DriverExportResult(i, i, DriverExportState.Cancelled, "")).ToList());
        await f.Vm.DownloadCommand.ExecuteAsync(null);
        Assert.Equal((0, "Đã dừng tải driver."), (f.Dialogs.Count, f.Vm.Status));
    }

    [Fact]
    public async Task The_guide_is_saved_where_the_user_says()
    {
        var vm = new Fakes().Vm;
        var file = Path.Combine(Path.GetTempPath(), "SI_guide_" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            string? name = null;
            vm.PickSaveAs = n => { name = n; return file; };
            await vm.SaveGuideCommand.ExecuteAsync(null);
            Assert.Equal(DriverGuide.FileName, name);
            Assert.Contains("CAI-DRIVER", File.ReadAllText(file));
            Assert.Contains(file, vm.Status);
            vm.PickSaveAs = _ => Path.Combine(file, "x", "y.txt");
            await vm.SaveGuideCommand.ExecuteAsync(null);
            Assert.Null(vm.Status);
            Assert.StartsWith("Không lưu được hướng dẫn", vm.StatusError);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task A_server_admin_gets_the_drivers_only()
    {
        var f = new Fakes();
        f.Vm.Read = null;
        await f.Vm.RefreshAsync();
        Assert.False(f.Vm.ShowDevices);
        Assert.Empty(f.Vm.Devices);
        Assert.Null(f.Vm.DevicesNote);
        Assert.False(f.Vm.RescanCommand.CanExecute(null));
        Assert.Equal(4, f.Vm.Drivers.Rows.Count);
    }
}
