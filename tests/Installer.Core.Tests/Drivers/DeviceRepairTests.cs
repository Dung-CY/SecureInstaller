using System.Text.Json;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Model;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DeviceRepairTests : IDisposable
{
    readonly DeviceWorld _w = new();
    readonly FakeRepairPlatform _p;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_repair_" + Guid.NewGuid().ToString("N"));

    public DeviceRepairTests()
    {
        _p = new(_w);
        Directory.CreateDirectory(_tmp);
    }

    public void Dispose()
    {
        try { File.Delete(_w.File); Directory.Delete(_tmp, true); } catch { }
    }

    const string Q = "Canon LBP2900";
    int _asked;
    bool _answer = true;
    Task<bool> Ask(int n) { _asked = n; return Task.FromResult(_answer); }

    DeviceRepair Repair(TimeSpan? timeout = null) => new(_p, _w.Health())
    {
        Delay = (t, _) => { _w.Now += t; return Task.CompletedTask; }, StepTimeout = timeout ?? TimeSpan.FromSeconds(20),
    };
    DeviceState State() => Assert.Single(_w.Health().Read()!);
    Task<RepairResult> Run(CancellationToken ct = default) => Repair().RepairAsync(State(), null, Ask, null, ct);

    [Fact]
    public async Task Healthy_device_is_left_alone()
    {
        var r = await Run();
        Assert.True(r.Fixed);
        Assert.Empty(r.Steps);
        Assert.Empty(_p.Calls);
    }

    [Fact]
    public async Task Device_that_got_well_since_the_page_was_read_is_left_alone()
    {
        _w.Printers[0]["WorkOffline"] = true;
        var old = State();
        _w.Printers[0]["WorkOffline"] = false;
        Assert.True((await Repair().RepairAsync(old, null, Ask, null, default)).Fixed);
        Assert.Empty(_p.Calls);
    }

    [Fact]
    public async Task Offline_paused_and_jobs_in_error_are_fixed_in_order_after_asking()
    {
        _w.Printers[0]["WorkOffline"] = true;
        _w.Printers[0]["ExtendedPrinterStatus"] = (ushort)8;
        _w.AddJob(Q, 7, 0x2, TimeSpan.FromMinutes(1));
        var r = await Run();
        Assert.True(r.Fixed);
        Assert.Equal(1, _asked);
        Assert.Equal(new[] { "online " + Q, "resume " + Q, $"job {Q} 7" }, _p.Calls);
        Assert.Equal(new[] { Strings.RepairOnline, Strings.RepairResumed, Strings.RepairJobsDeleted }, r.Steps.Select(s => s.Outcome));
        Assert.All(r.Steps, s => Assert.True(s.Ok));
        Assert.True(r.After!.Healthy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Jobs_stay_when_the_user_refuses_or_nobody_can_ask(bool canAsk)
    {
        _answer = false;
        _w.AddJob(Q, 7, 0x2, TimeSpan.FromMinutes(1));
        var r = await Repair().RepairAsync(State(), null, canAsk ? Ask : null, null, default);
        Assert.False(r.Fixed);
        Assert.Empty(_p.Calls);
        Assert.Single(_w.Jobs);
        Assert.Equal((Strings.RepairJobsKept, false), (Assert.Single(r.Steps).Outcome, r.Steps[0].Ok));
    }

    [Fact]
    public async Task Job_that_printed_or_came_while_asking_is_not_deleted()
    {
        _w.AddJob(Q, 7, 0x2, TimeSpan.FromMinutes(1));
        _w.AddJob(Q, 8, 0x2, TimeSpan.FromMinutes(1));
        var r = await Repair().RepairAsync(State(), null, _ =>
        {
            _w.Jobs.RemoveAt(0);
            _w.AddJob(Q, 9, 0x2, TimeSpan.Zero);
            return Task.FromResult(true);
        }, null, default);
        Assert.Equal(new[] { $"job {Q} 8" }, _p.Calls);
        Assert.False(r.Fixed);     // job 9 was never asked about
    }

    [Fact]
    public async Task Job_windows_cannot_drop_goes_with_a_spooler_restart()
    {
        _w.AddJob(Q, 7, 0x4, TimeSpan.FromHours(1));     // stuck "deleting": Windows accepts the delete, the job stays
        _p.KeepJobs = true;
        _p.OnCall = c => { if (c.StartsWith("restart")) _w.Jobs.Clear(); };
        var r = await Run();
        Assert.Equal(new[] { $"job {Q} 7", "restart Spooler" }, _p.Calls);
        Assert.True(r.Fixed);
    }

    [Fact]
    public async Task Stopped_spooler_is_started_then_everything_is_read_again()
    {
        (_w.Spooler["State"], _w.Spooler["StartMode"]) = ("Stopped", "Disabled");
        var r = await Run();
        Assert.Equal(new[] { "start Spooler" }, _p.Calls);
        Assert.True(r.Fixed);
        Assert.Equal((Strings.ProblemSpooler, Strings.RepairSwitchedOn), (r.Steps[0].Text, r.Steps[0].Outcome));
    }

    [Fact]
    public async Task Problem_hidden_behind_the_stopped_spooler_is_repaired_too()
    {
        _w.Spooler["State"] = "Stopped";
        _w.Printers[0]["WorkOffline"] = true;
        var r = await Run();
        Assert.Equal(new[] { "start Spooler", "online " + Q }, _p.Calls);
        Assert.True(r.Fixed);
    }

    [Fact]
    public async Task Disabled_scan_service_is_stisvc()
    {
        _w.Devices.Clear();
        _w.AddDevice(@"USB\VID_04A9&PID_1909\5&1", DeviceWorld.Box, "Image", new[] { @"USB\VID_04A9&PID_1909" }, new[] { @"USB\Class_06" }, 0, "LiDE 110");
        _w.Stisvc["StartMode"] = "Disabled";
        Assert.True((await Run()).Fixed);
        Assert.Equal(new[] { "start stisvc" }, _p.Calls);
    }

    [Fact]
    public async Task Disabled_device_is_enabled_and_a_failing_one_restarted()
    {
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 22u;
        Assert.True((await Run()).Fixed);
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 10u;
        Assert.True((await Run()).Fixed);
        Assert.Equal(new[] { "enable " + DeviceWorld.Child, "device " + DeviceWorld.Child }, _p.Calls);
    }

    [Fact]
    public async Task Error_that_stays_is_named_and_never_called_fixed()
    {
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 43u;
        _p.CodeAfterRestart = 43;
        var r = await Run();
        Assert.False(r.Fixed);
        Assert.Equal(new RepairStep("Windows báo lỗi thiết bị (mã 43)", Strings.RepairNotFixed, false), r.Steps[^1]);
        Assert.Equal(43u, Assert.Single(r.After!.Problems).Code);
    }

    [Fact]
    public async Task A_failing_step_is_shown_and_the_others_still_run()
    {
        _w.Printers[0]["WorkOffline"] = true;
        _w.Printers[0]["PrinterState"] = 1u;
        _p.Fails["online"] = new UserMessageException("Windows từ chối (mã 5)");
        var r = await Run();
        Assert.False(r.Fixed);
        Assert.Equal("resume " + Q, _p.Calls[^1]);
        Assert.Equal((false, "Windows từ chối (mã 5)"), (r.Steps[0].Ok, r.Steps[0].Outcome));
        Assert.True(r.Steps[1].Ok);
        Assert.Equal(2, r.Steps.Count);     // the problem left is already in the list as failed
    }

    [Fact]
    public async Task A_step_that_hangs_times_out()
    {
        _w.Spooler["State"] = "Stop Pending";
        _p.Hang = new();
        var r = await Repair(TimeSpan.FromMilliseconds(50)).RepairAsync(State(), null, Ask, null, default);
        Assert.False(r.Fixed);
        Assert.Equal((Strings.RepairTimeout, false), (r.Steps[0].Outcome, r.Steps[0].Ok));
        Assert.DoesNotContain("start Spooler", _p.Calls);
    }

    [Fact]
    public async Task Cancel_stops_before_the_next_step_and_never_throws()
    {
        _w.Printers[0]["WorkOffline"] = true;
        _w.Printers[0]["PrinterState"] = 1u;
        using var cts = new CancellationTokenSource();
        _p.OnCall = _ => cts.Cancel();
        var r = await Run(cts.Token);
        Assert.Equal(new[] { "online " + Q }, _p.Calls);
        Assert.True(r.Cancelled);
        Assert.False(r.Fixed);
    }

    [Fact]
    public async Task Nothing_is_changed_when_the_state_cannot_be_read_or_the_device_is_gone()
    {
        _w.Printers[0]["WorkOffline"] = true;
        var s = State();
        _w.Wmi.Throws.Add("Win32_PnPEntity");
        var r = await Repair().RepairAsync(s, null, Ask, null, default);
        Assert.Equal((false, Strings.RepairUnreadable), (r.Fixed, Assert.Single(r.Steps).Outcome));
        _w.Wmi.Throws.Clear();
        _w.Devices.Clear();
        r = await Repair().RepairAsync(s, null, Ask, null, default);
        Assert.Equal((false, Strings.RepairDeviceGone), (r.Fixed, Assert.Single(r.Steps).Outcome));
        Assert.Empty(_p.Calls);
    }

    [Fact]
    public async Task Not_fixed_while_a_source_cannot_be_read()
    {
        _w.Printers[0]["WorkOffline"] = true;
        _w.Events.Readable = false;
        var r = await Run();
        Assert.False(r.Fixed);
        Assert.Empty(r.After!.Problems);
        Assert.Equal(new RepairStep(Strings.RepairRead, Strings.RepairUnreadable, false), r.Steps[^1]);
    }

    [Fact]
    public async Task Print_error_restarts_the_spooler_and_is_then_gone_for_good()
    {
        _w.Failed(Q, "5", TimeSpan.FromHours(1));
        var r = await Run();
        Assert.Equal(new[] { "restart Spooler" }, _p.Calls);
        Assert.True(r.Fixed);
        Assert.True(State().Healthy);
    }

    [Fact]
    public async Task Print_error_that_comes_back_is_not_fixed()
    {
        _w.AddEvent(361, TimeSpan.FromHours(1), Q, "1801");
        _p.OnCall = c => { if (c.StartsWith("restart")) _w.AddEvent(361, TimeSpan.FromSeconds(-1), Q, "1801"); };
        Assert.False((await Run()).Fixed);
        Assert.False(File.Exists(_w.File));
    }

    [Theory]
    [InlineData("HP LaserJet", false)]
    [InlineData(Q, false)]
    [InlineData("HP LaserJet", true)]
    public async Task Spooler_is_not_restarted_while_any_queue_prints_or_jobs_are_unreadable(string queue, bool unreadable)
    {
        _w.Failed(Q, "5", TimeSpan.FromHours(1));
        _w.AddJob(queue, 3, 0x10, TimeSpan.FromMinutes(1));
        var s = State();
        if (unreadable) _w.Wmi.Throws.Add("Win32_PrintJob");
        var r = await Repair().RepairAsync(s, null, Ask, null, default);
        Assert.Empty(_p.Calls);
        Assert.False(r.Fixed);
        Assert.Equal((Strings.RepairSpooler, unreadable ? Strings.RepairSpoolerUnknown : Strings.RepairSpoolerBusy), (r.Steps[0].Text, r.Steps[0].Outcome));
    }

    [Fact]
    public async Task Driver_error_without_a_vault_driver_is_not_called_fixed()
    {
        _w.Failed(Q, "126", TimeSpan.FromHours(1));
        var r = await Run();
        Assert.Equal(new[] { "restart Spooler" }, _p.Calls);
        Assert.Contains(new RepairStep(Strings.RepairDriver, Strings.RepairNoVaultDriver, false), r.Steps);
        Assert.False(r.Fixed);
    }

    [Fact]
    public async Task Problem_log_once_a_day_per_problem_and_readable_as_an_old_report()
    {
        var state = Path.Combine(_tmp, "driver-reports.json");
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = 43u;
        _p.CodeAfterRestart = 43;
        var before = State();
        var r = await Run();
        var e = DriverReports.ToProblemLog(before, r, "u", "PC1", "UBND", DeviceWorld.T0, state)!;
        Assert.Equal("driver-problem", e.Action);
        var rep = JsonSerializer.Deserialize<DriverReport>(e.Detail!, Json.Options)!;
        Assert.Equal("lỗi thiết bị (mã 43)", rep.Problem);
        Assert.Contains(Strings.RepairDeviceRestarted, rep.Tried);
        Assert.Contains("mã 43", rep.Note);
        Assert.Contains(rep.Tried!, rep.Note);
        Assert.Null(DriverReports.ToProblemLog(before, r, "u", "PC1", "UBND", DeviceWorld.T0.AddHours(2), state));
        Assert.NotNull(DriverReports.ToProblemLog(before, r, "u", "PC1", "UBND", DeviceWorld.T0.AddDays(1), state));

        // entries of plan 3b have neither field
        var old = JsonSerializer.Deserialize<DriverReport>(
            """{"device":{"device_id":"a","key":"k","kind":"printer","name":"n","hardware_ids":[],"compatible_ids":[],"error_code":0},"unit":null}""", Json.Options)!;
        Assert.Equal(("k", null, null), (old.Device.Key, old.Problem, old.Tried));
    }

    [Fact]
    public async Task Nothing_to_report_when_fixed()
    {
        _w.Printers[0]["WorkOffline"] = true;
        var before = State();
        var r = await Run();
        Assert.Null(DriverReports.ToProblemLog(before, r, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "s.json")));
    }

    /// <summary>A vault driver that must not be touched: installing it would throw.</summary>
    static DriverReinstall Untouchable() => new(new DriverInstaller(null!, null!, () => throw new InvalidOperationException()), null!, null!, "u", null!, null);

    [Theory]
    [InlineData("28", "hết giấy", "thêm giấy", false)]
    [InlineData("112", "đầy", "dọn bớt ổ C:", false)]
    [InlineData("995", "ngắt giữa chừng", "cáp USB", true)]
    [InlineData("1167", "mất kết nối", "cáp USB", true)]
    public async Task Paper_disk_and_cable_give_advice_not_fixed_not_for_the_admin_and_the_row_clears(string code, string cause, string todo, bool spooler)
    {
        _w.Failed(Q, code, TimeSpan.FromHours(1));
        var before = State();
        var r = await Repair().RepairAsync(before, Untouchable(), Ask, null, default);
        Assert.Equal(spooler ? new[] { "restart Spooler" } : Array.Empty<string>(), _p.Calls);
        Assert.Equal((false, true, true), (r.Fixed, r.Advice, r.After!.Healthy));
        var step = Assert.Single(r.Steps, s => s.Outcome.Contains(todo));
        Assert.Contains(cause, step.Text);
        Assert.DoesNotContain(r.Steps, s => s.Text == Strings.RepairDriver);
        Assert.Null(DriverReports.ToProblemLog(before, r, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "a.json")));
        Assert.Null(DriverReports.ToProblemLog(before, r with { After = null }, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "a.json")));
        Assert.True(State().Healthy);

        _w.Now += TimeSpan.FromHours(1);
        _w.Failed(Q, code, TimeSpan.FromMinutes(1));     // it happened again
        Assert.Equal(ProblemKind.PrintError, Assert.Single(State().Problems).Kind);
    }

    [Fact]
    public async Task A_real_problem_left_beside_the_advice_is_still_reported()
    {
        _w.Failed(Q, "28", TimeSpan.FromHours(1));
        _w.Printers[0]["WorkOffline"] = true;
        _p.Fails["online"] = new UserMessageException("x");
        var before = State();
        var r = await Run();
        Assert.Equal((false, true), (r.Fixed, r.Advice));
        var e = DriverReports.ToProblemLog(before, r, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "a.json"))!;
        Assert.Equal(Strings.ProblemOfflineShort, JsonSerializer.Deserialize<DriverReport>(e.Detail!, Json.Options)!.Problem);
    }

    [Fact]
    public async Task A_problem_only_the_repair_itself_saw_is_reported_when_the_last_read_fails()
    {
        var page = State();
        Assert.True(page.Healthy);
        _w.Printers[0]["WorkOffline"] = true;
        _p.OnCall = _ => _w.Wmi.Throws.Add("Win32_PnPEntity");
        var r = await Repair().RepairAsync(page, null, Ask, null, default);
        Assert.Null(r.After);
        Assert.Equal(ProblemKind.Offline, Assert.Single(r.Found!).Kind);
        Assert.NotNull(DriverReports.ToProblemLog(page, r, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "a.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hung_printing_job_is_asked_about_and_goes_with_a_spooler_restart(bool yes)
    {
        _answer = yes;
        _w.AddJob(Q, 7, 0x10, TimeSpan.FromHours(1));
        _p.KeepJobs = true;
        _p.OnCall = c => { if (c.StartsWith("restart")) _w.Jobs.Clear(); };
        var r = await Run();
        Assert.Equal(1, _asked);
        Assert.Equal(yes ? new[] { $"job {Q} 7", "restart Spooler" } : Array.Empty<string>(), _p.Calls);
        Assert.Equal(yes, r.Fixed);
        Assert.Equal(yes ? 0 : 1, _w.Jobs.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_deleted_job_windows_still_calls_printing_does_not_hold_up_the_restart_but_another_document_does(bool other)
    {
        _w.AddQueue("HP P1102", "USB002");
        _w.AddJob(Q, 7, 0x10, TimeSpan.FromHours(1));
        if (other) _w.AddJob("HP P1102", 7, 0x10, TimeSpan.Zero);       // job ids are counted per queue on some Windows versions
        _p.IgnoreDelete = true;
        _p.OnCall = c => { if (c.StartsWith("restart")) _w.Jobs.Clear(); };
        var r = await Run();
        Assert.Equal(other ? new[] { $"job {Q} 7" } : new[] { $"job {Q} 7", "restart Spooler" }, _p.Calls);
        Assert.Equal(!other, r.Fixed);
        Assert.Equal(other, r.Steps.Any(s => s.Outcome == Strings.RepairSpoolerBusy));
    }

    [Fact]
    public async Task An_incomplete_first_read_without_problems_reports_what_the_page_showed()
    {
        _w.Printers[0]["WorkOffline"] = true;
        var before = State();
        _w.Printers[0]["WorkOffline"] = false;
        _w.Wmi.Throws.Add("Win32_Service");
        var r = await Repair().RepairAsync(before, null, Ask, null, default);
        Assert.Null(r.Found);
        var e = DriverReports.ToProblemLog(before, r, "u", "PC1", null, DeviceWorld.T0, Path.Combine(_tmp, "a.json"))!;
        Assert.Equal(Strings.ProblemOfflineShort, JsonSerializer.Deserialize<DriverReport>(e.Detail!, Json.Options)!.Problem);
    }

    [Fact]
    public async Task A_timed_out_spooler_restart_says_what_to_do()
    {
        _w.Failed(Q, "5", TimeSpan.FromHours(1));
        _p.Hang = new();
        var r = await Repair(TimeSpan.FromMilliseconds(50)).RepairAsync(State(), null, Ask, null, default);
        Assert.Equal(new RepairStep(Strings.RepairSpooler, Strings.RepairSpoolerTimeout, false), r.Steps[0]);
        Assert.False(r.Fixed);
    }

    [Theory]
    [InlineData("1801")]
    [InlineData("9999")]
    public async Task Unknown_code_never_asks_for_a_driver(string code)
    {
        _w.Failed(Q, code, TimeSpan.FromHours(1));
        var r = await Run();
        Assert.True(r.Fixed);
        Assert.DoesNotContain(r.Steps, s => s.Outcome == Strings.RepairNoVaultDriver);
    }

    [Fact]
    public async Task Problem_is_reported_when_the_last_read_failed_or_was_incomplete()
    {
        _w.Printers[0]["WorkOffline"] = true;
        var before = State();
        _p.OnCall = _ => _w.Wmi.Throws.Add("Win32_Service");
        var r = await Run();
        Assert.Empty(r.After!.Problems);
        var file = Path.Combine(_tmp, "a.json");
        Assert.NotNull(DriverReports.ToProblemLog(before, r, "u", "PC1", null, DeviceWorld.T0, file));
        Assert.NotNull(DriverReports.ToProblemLog(before, r with { After = null }, "u", "PC1", null, DeviceWorld.T0, file + "2"));
    }
}
