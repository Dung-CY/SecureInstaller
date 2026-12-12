using Installer.Core.Drivers;
using Microsoft.Win32;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DeviceHealthTests : IDisposable
{
    readonly DeviceWorld _w = new();
    public void Dispose() { try { File.Delete(_w.File); } catch { } }

    static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    List<DeviceState> Read() => _w.Health().Read()!;
    DeviceProblem Problem() => Assert.Single(Assert.Single(Read()).Problems);

    [Fact]
    public void One_printer_seen_twice_is_one_healthy_row_with_its_queue()
    {
        var s = Assert.Single(Read());
        Assert.True(s.Healthy);
        Assert.Equal(DeviceWorld.Child, s.Device.DeviceId);
        Assert.Equal("Canon LBP2900", s.Device.Name);
        Assert.Equal("Canon LBP2900", s.Queue!.Name);
        Assert.Equal(new[] { DeviceWorld.Child, DeviceWorld.Parent }.Order(), s.DeviceIds.Order());
        Assert.Contains(@"USB\VID_04A9&PID_2676", s.Device.HardwareIds);   // a vault driver may name either entry
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{00000000-0000-0000-0000-000000000000}")]
    [InlineData("{00000000-0000-0000-ffff-ffffffffffff}")]
    public void Without_a_container_the_parent_prefix_joins_and_two_identical_printers_stay_apart(string? box)
    {
        _w.Devices.Clear();
        _w.Printers.Clear();
        foreach (var (n, prefix) in new[] { (1, "7&1A2B&0"), (2, "7&9C9C&0") })
        {
            var parent = $@"USB\VID_04A9&PID_2676\5&{n}";
            _w.AddPrinter(parent, $@"USBPRINT\CANONLBP2900\{prefix}&USB00{n}", box, "Canon LBP2900", $"USB00{n}");
            _w.Reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Enum\" + parent, new() { ["ParentIdPrefix"] = prefix });
        }
        var all = Read();
        Assert.Equal(2, all.Count);
        Assert.All(all, s => Assert.Equal(2, s.DeviceIds.Count));
        Assert.Equal(new[] { "USB001", "USB002" }, all.Select(s => s.Queue!.Port).Order());
    }

    [Fact]
    public void Two_identical_printers_with_their_own_containers_only_the_broken_one_is_reported()
    {
        _w.AddPrinter(@"USB\VID_04A9&PID_2676\SN2", @"USBPRINT\CANONLBP2900\7&9C&0&USB002", "{22222222-2222-3333-4444-555555555555}", "Canon LBP2900", "USB002");
        _w.Printers[1]["Name"] = "Canon LBP2900 (Copy 1)";
        _w.Printers[1]["WorkOffline"] = true;
        var all = Read();
        Assert.Equal(2, all.Count);
        Assert.Equal("USB002", Assert.Single(all, s => s.Problems.Count > 0).Queue!.Port);
        Assert.Single(all, s => s.Healthy);
    }

    [Fact]
    public void Multifunction_gives_one_printer_and_one_scanner()
    {
        _w.AddDevice(@"USB\VID_04A9&PID_2676&MI_01\6&2", DeviceWorld.Box, "Image", new[] { @"USB\VID_04A9&PID_2676&MI_01" }, new[] { @"USB\Class_06" }, name: "Canon scan");
        // a second vendor-class entry of the same box, without a driver, next to the working scanner
        _w.AddDevice(@"USB\VID_04A9&PID_2676&MI_02\6&3", DeviceWorld.Box, "", new[] { @"USB\VID_04A9&PID_2676&MI_02" }, new[] { @"USB\Class_FF" }, 28);
        var all = Read();
        Assert.Equal(new[] { DeviceKind.Printer, DeviceKind.Scanner }, all.Select(s => s.Device.Kind).Order());
        Assert.All(all, s => Assert.True(s.Healthy));
    }

    [Theory]
    [InlineData(28, ProblemKind.NoDriver)]
    [InlineData(22, ProblemKind.Disabled)]
    [InlineData(43, ProblemKind.DeviceError)]
    public void Device_codes(int code, ProblemKind kind)
    {
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = (uint)code;
        var p = Problem();
        Assert.Equal(kind, p.Kind);
        if (code == 43) Assert.Equal(("Windows báo lỗi thiết bị (mã 43)", "lỗi thiết bị (mã 43)"), (p.Text, p.Short));
    }

    [Fact]
    public void Disabled_parent_without_child_is_reported()
    {
        _w.Devices.Remove(_w.Device(DeviceWorld.Child));
        _w.Device(DeviceWorld.Parent)["ConfigManagerErrorCode"] = 22u;
        Assert.Equal(ProblemKind.Disabled, Problem().Kind);
    }

    [Theory]
    [InlineData("Stopped", "Auto")]
    [InlineData("Stop Pending", "Auto")]
    [InlineData("Running", "Disabled")]
    public void Spooler_stopped_or_disabled_is_the_only_problem_even_though_no_queue_can_be_read(string state, string mode)
    {
        (_w.Spooler["State"], _w.Spooler["StartMode"]) = (state, mode);
        if (state != "Running") _w.Wmi.Throws.Add("Win32_Printer");
        Assert.Equal(ProblemKind.ServiceStopped, Problem().Kind);
    }

    [Theory]
    [InlineData("Stopped", "Manual", 0, false)]      // normal: started on demand
    [InlineData("Stopped", "Disabled", 0, true)]
    [InlineData("Stopped", "Manual", 10, true)]
    [InlineData("Running", "Manual", 10, false)]
    public void Scan_service_counts_only_when_disabled_or_a_scanner_fails(string state, string mode, int code, bool problem)
    {
        _w.Devices.Clear();
        _w.AddDevice(@"USB\VID_04A9&PID_1909\5&1", DeviceWorld.Box, "Image", new[] { @"USB\VID_04A9&PID_1909" }, new[] { @"USB\Class_06" }, code, "LiDE 110");
        (_w.Stisvc["State"], _w.Stisvc["StartMode"]) = (state, mode);
        var s = Assert.Single(Read());
        Assert.Equal(problem, s.Problems.Any(p => p.Kind == ProblemKind.ServiceStopped));
        Assert.Equal(code != 0, s.Problems.Any(p => p.Kind == ProblemKind.DeviceError));
        Assert.Equal(!problem && code == 0, s.Healthy);
    }

    [Fact]
    public void Offline_and_paused()
    {
        _w.Printers[0]["WorkOffline"] = true;
        Assert.Equal(ProblemKind.Offline, Problem().Kind);
        _w.Printers[0]["WorkOffline"] = false;
        _w.Printers[0]["ExtendedPrinterStatus"] = (ushort)8;
        Assert.Equal(ProblemKind.Paused, Problem().Kind);
    }

    [Fact]
    public void Stuck_jobs_in_error_or_waiting_over_ten_minutes_while_nothing_prints()
    {
        const string q = "Canon LBP2900";
        _w.AddJob(q, 1, 0, TimeSpan.FromMinutes(5));
        Assert.True(Assert.Single(Read()).Healthy);
        _w.AddJob(q, 2, 0x2, TimeSpan.FromMinutes(1));           // error
        _w.AddJob("Canon LBP2900, 2", 9, 0x2, Hour);              // another queue whose name holds a comma
        Assert.Equal(1, Problem().Count);
        _w.AddJob(q, 3, 0, TimeSpan.FromMinutes(11));
        _w.AddJob(q, 4, 0x1, Hour);                               // paused by the user
        _w.AddJob(q, 5, 0x80, Hour);                              // printed, kept
        var s = Assert.Single(Read());
        Assert.Equal(2, Assert.Single(s.Problems).Count);
        Assert.Equal(new uint[] { 2, 3 }, s.Queue!.StuckJobs.Order());
        _w.AddJob(q, 6, 0x10, TimeSpan.FromMinutes(1));           // printing: the waiting ones get their turn
        Assert.Equal(1, Problem().Count);
    }

    [Fact]
    public void Jobs_waiting_in_a_paused_queue_are_not_stuck()
    {
        _w.Printers[0]["PrinterState"] = 1u;
        _w.AddJob("Canon LBP2900", 1, 0, Hour);
        Assert.Equal(ProblemKind.Paused, Problem().Kind);
    }

    [Theory]
    [InlineData("126", 0x7E)]
    [InlineData("0x7e", 0x7E)]
    [InlineData(126, 0x7E)]
    [InlineData("0", -1)]
    [InlineData("63", -1)]     // the user deleted the document
    [InlineData("1223", -1)]
    [InlineData("gì đó", -1)]
    [InlineData(unchecked((int)0x80070005), 0x5)]
    public void Failed_document_gives_its_code(object raw, int code)
    {
        _w.Failed("Canon LBP2900", raw, Hour);
        Assert.Equal(code, (int?)Assert.Single(Read()).Problems.SingleOrDefault()?.Code ?? -1);
    }

    public static TheoryData<int, object?[], uint> Events => new()
    {
        { 215, new object?[] { "", "", "", "x.inf", "Canon LBP2900 CAPT", "", "x64", "", "", 0x3E3, 0 }, 0x3E3 },
        { 319, new object?[] { "Canon LBP2900", "CAPT" }, 0 },
        { 320, new object?[] { "Canon LBP2900", "USB001" }, 0 },
        { 361, new object?[] { "Canon LBP2900", "1801" }, 1801 },
        { 365, new object?[] { "winprint", "126", "x.dll" }, 0x7E },
        { 367, new object?[] { "Canon LBP2900", "winprint" }, 0 },
        { 866, new object?[] { "Canon LBP2900", "SWD", 5 }, 5 },
    };

    [Theory, MemberData(nameof(Events))]
    public void Every_event_id_is_read_at_its_own_index(int id, object?[] props, uint code)
    {
        _w.AddEvent(id, Hour, props);
        var p = Problem();
        Assert.Equal((ProblemKind.PrintError, code, id), (p.Kind, p.Code, p.EventId));
        Assert.StartsWith("Lỗi khi in: ", p.Text);
    }

    [Fact]
    public void Errors_of_another_printer_old_ones_and_broken_records_do_not_count()
    {
        _w.Failed("HP LaserJet", "126", Hour);
        _w.Failed("Canon LBP2900", "126", TimeSpan.FromHours(25));
        _w.AddEvent(372, Hour, "short");
        _w.AddEvent(215, Hour, "", "", "", "", "HP driver", "", "", "", "", 5, 0);
        Assert.True(Assert.Single(Read()).Healthy);
    }

    [Fact]
    public void Error_from_before_the_last_successful_repair_is_gone_a_newer_one_is_shown()
    {
        _w.Failed("Canon LBP2900", "126", Hour);
        var h = _w.Health();
        var id = Assert.Single(h.Read()!).Id;
        h.Repaired(id, _w.Now);
        Assert.True(Assert.Single(Read()).Healthy);          // read by another instance: from the file
        _w.Now += Hour;
        _w.Failed("Canon LBP2900", "126", TimeSpan.FromMinutes(1));
        Assert.Equal(0x7Eu, Problem().Code);
        File.WriteAllText(_w.File, "{broken");
        Assert.Equal(0x7Eu, Problem().Code);
    }

    [Fact]
    public void Spooler_wide_808_and_an_event_dated_ahead_do_not_count()
    {
        _w.AddEvent(808, Hour, "x.dll", 0x7E, (short)1);
        _w.Failed("Canon LBP2900", "126", -Hour);
        Assert.True(Assert.Single(Read()).Healthy);
    }

    [Fact]
    public void A_repair_date_in_the_future_hides_nothing()
    {
        var h = _w.Health();
        h.Repaired(Assert.Single(h.Read()!).Id, _w.Now.AddDays(3));
        _w.Failed("Canon LBP2900", "126", Hour);
        Assert.Equal(0x7Eu, Problem().Code);
    }

    [Fact]
    public void Queue_left_on_the_old_port_is_not_this_printer()
    {
        _w.Printers[0]["PortName"] = "USB002";
        _w.Printers[0]["WorkOffline"] = true;
        // Windows still ties it to this printer; its port is another one all the same
        _w.Reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Enum\SWD\PRINTENUM\{A}",
            new() { ["ContainerID"] = DeviceWorld.Box, ["FriendlyName"] = "Canon LBP2900" });
        var s = Assert.Single(Read());
        Assert.Null(s.Queue);
        Assert.Empty(s.Problems);
        Assert.False(s.Healthy);    // nothing known about printing: not "đang dùng tốt"
    }

    [Fact]
    public void Queue_on_a_vendor_port_is_found_by_container_but_never_a_network_one()
    {
        _w.Printers[0]["PortName"] = "DOT4_001";
        _w.Reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Enum\SWD\PRINTENUM\{A}",
            new() { ["ContainerID"] = DeviceWorld.Box, ["FriendlyName"] = "Canon LBP2900" });
        Assert.True(Assert.Single(Read()).Healthy);
        _w.Printers[0]["Network"] = true;
        Assert.Null(Assert.Single(Read()).Queue);
    }

    [Fact]
    public void Two_queues_on_the_port_the_default_one_counts()
    {
        _w.AddQueue("Canon LBP2900 (Copy 1)", "USB001", isDefault: true)["ExtendedPrinterStatus"] = (ushort)8;
        Assert.Equal("Canon LBP2900 (Copy 1)", Assert.Single(Read()).Queue!.Name);
        Assert.Equal(ProblemKind.Paused, Problem().Kind);
    }

    [Theory]
    [InlineData("Win32_Printer")]
    [InlineData("Win32_PrintJob")]
    [InlineData("Win32_Service")]
    public void A_source_that_cannot_be_read_gives_no_problem_and_no_healthy(string source)
    {
        _w.Wmi.Throws.Add(source);
        var s = Assert.Single(Read());
        Assert.Empty(s.Problems);
        Assert.False(s.Complete);
    }

    [Fact]
    public void Unreadable_event_log_and_device_code_give_no_problem_and_no_healthy()
    {
        _w.Events.Readable = false;
        Assert.Equal((0, false), (Read()[0].Problems.Count, Read()[0].Complete));
        (_w.Events.Readable, _w.Events.Throws) = (true, true);
        Assert.Equal((0, false), (Read()[0].Problems.Count, Read()[0].Complete));
        _w.Events.Throws = false;
        _w.Device(DeviceWorld.Child)["ConfigManagerErrorCode"] = null;
        Assert.Equal((0, false), (Read()[0].Problems.Count, Read()[0].Complete));
    }

    [Fact]
    public void Unreadable_device_list_is_null_and_a_missing_registry_still_gives_rows()
    {
        _w.Wmi.Throws.Add("Win32_PnPEntity");
        Assert.Null(_w.Health().Read());
        _w.Wmi.Throws.Clear();
        _w.Reg.DeleteKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Enum");
        Assert.Contains(Read(), s => s.Device.DeviceId == DeviceWorld.Child && s.Healthy);
    }

    [Theory]
    [InlineData(10, false, 0)]
    [InlineData(31, false, 1)]
    [InlineData(31, true, 0)]       // paused: it goes on when the queue does
    public void A_job_printing_for_over_half_an_hour_hangs_the_ones_behind_it_are_not_offered(int minutes, bool paused, int stuck)
    {
        const string q = "Canon LBP2900";
        if (paused) _w.Printers[0]["PrinterState"] = 1u;
        _w.AddJob(q, 1, 0x10, TimeSpan.FromMinutes(minutes));
        _w.AddJob(q, 2, 0, TimeSpan.FromMinutes(minutes));
        var s = Assert.Single(Read());
        Assert.Equal(stuck, s.Problems.SingleOrDefault(p => p.Kind == ProblemKind.StuckJobs)?.Count ?? 0);
        Assert.Equal(stuck == 1 ? new uint[] { 1 } : Array.Empty<uint>(), s.Queue!.StuckJobs);
    }
}
