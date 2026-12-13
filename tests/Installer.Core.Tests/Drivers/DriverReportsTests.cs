using System.Reflection;
using System.Text.Json;
using Installer.Core.Drivers;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DriverReportsTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drvrep_" + Guid.NewGuid().ToString("N"));
    string State => Path.Combine(_tmp, "driver-reports.json");
    static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(7));

    public DriverReportsTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    static UsbDevice Missing(string vidPid = "VID_03F0&PID_2B17", DeviceKind kind = DeviceKind.Printer) =>
        new(@"USB\" + vidPid + @"\1", vidPid, kind, "HP LaserJet 1020", new() { @"USB\" + vidPid }, new() { @"USB\Class_07" }, 28);

    static UsbDevice Working(string inf, string vidPid = "VID_04A9&PID_2676") =>
        new(@"USB\" + vidPid + @"\1", vidPid, DeviceKind.Printer, "Canon LBP2900", new() { @"USB\" + vidPid }, new(), 0,
            "Canon", "1.0.0.5", inf, "MS");

    static Catalog Vault(params string[] hwids) => Catalog.Empty() with
    {
        Drivers = hwids.Select((h, i) => new DriverInfo("drv-" + i, "X", "Printer", "HP", "01/01/2024,1.0", new() { h }, new(), "00", "MS")).ToList()
    };

    List<LogEntry> Log(UsbDevice d, string host, string? unit, DateTimeOffset at, Catalog? c = null) =>
        DriverReports.ToLog(new[] { d }, c ?? Vault(), "u", host, unit, at, Path.Combine(_tmp, host + ".json")).ToList();

    [Fact]
    public void Missing_device_logged_once_per_day()
    {
        var first = DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", "UBND", Now, State).ToList();
        var e = Assert.Single(first);
        Assert.Equal("driver-missing", e.Action);
        Assert.Contains("UBND", e.Detail);
        Assert.Empty(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", "UBND", Now.AddHours(3), State));
        Assert.Single(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", "UBND", Now.AddDays(1), State));
    }

    [Fact]
    public void Day_follows_the_offset_of_now_not_the_machine_zone()
    {
        var late = new DateTimeOffset(2026, 12, 10, 23, 30, 0, TimeSpan.FromHours(-8)); // 07:30 UTC on the 11th
        Assert.Single(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", null, late, State));
        Assert.Empty(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", null, late.AddMinutes(20), State));
        Assert.Single(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", null, late.AddMinutes(40), State));
    }

    [Fact]
    public void Corrupt_state_file_treated_as_empty()
    {
        File.WriteAllText(State, "{not json");
        Assert.Single(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", null, Now, State));
    }

    [Fact]
    public void Unwritable_state_file_still_returns_entries()
    {
        Directory.CreateDirectory(State); // a folder where the file should be: read and write both fail
        Assert.Single(DriverReports.ToLog(new[] { Missing() }, Vault(), "u", "PC1", null, Now, State));
    }

    [Fact]
    public void Matched_device_not_logged_missing()
    {
        Assert.Empty(DriverReports.ToLog(new[] { Missing() }, Vault(@"USB\VID_03F0&PID_2B17"), "u", "PC1", null, Now, State));
    }

    [Fact]
    public void Inbox_driver_not_logged_seen()
    {
        Assert.Empty(DriverReports.ToLog(new[] { Working("usbprint.inf") }, Vault(), "u", "PC1", null, Now, State));
        var seen = Assert.Single(DriverReports.ToLog(new[] { Working("oem7.inf") }, Vault(), "u", "PC1", null, Now, State));
        Assert.Equal("driver-seen", seen.Action);
    }

    [Fact]
    public void Aggregate_groups_by_key_counts_machines_and_units()
    {
        var entries = Log(Missing(), "PC1", "UBND", Now)
            .Concat(Log(Missing(), "PC2", "LamThao", Now.AddHours(1)))
            .Concat(Log(Missing(), "PC1", "UBND", Now.AddDays(1)))
            .Concat(Log(Working("oem7.inf"), "PC3", "UBND", Now));
        var rows = DriverReports.Aggregate(entries, Vault(), Now.AddDays(2));
        Assert.Equal(2, rows.Count);
        var hp = rows.Single(r => r.Key == "VID_03F0&PID_2B17");
        Assert.Equal(2, hp.Machines);
        Assert.Equal(new[] { "LamThao", "UBND" }, hp.Units);
        Assert.Equal(Now.AddDays(1), hp.LastSeen);
        var canon = rows.Single(r => r.Key == "VID_04A9&PID_2676");
        Assert.False(canon.Missing);
        Assert.Equal(("1.0.0.5", "Canon"), (canon.RunningVersion, canon.RunningProvider));
    }

    [Fact]
    public void Aggregate_hides_rows_older_than_90_days_and_matched_rows()
    {
        var entries = Log(Missing(), "PC1", null, Now.AddDays(-91))
            .Concat(Log(Missing("VID_1111&PID_2222"), "PC1", null, Now));
        Assert.Single(DriverReports.Aggregate(entries, Vault(), Now));
        Assert.Empty(DriverReports.Aggregate(entries, Vault(@"USB\VID_1111&PID_2222"), Now));
    }

    [Fact]
    public void Missing_rows_sort_first()
    {
        var entries = Log(Working("oem7.inf"), "PC1", null, Now)
            .Concat(Log(Working("oem7.inf"), "PC2", null, Now))
            .Concat(Log(Missing(), "PC3", null, Now));
        var rows = DriverReports.Aggregate(entries, Vault(), Now);
        Assert.True(rows[0].Missing);
        Assert.False(rows[1].Missing);
    }

    [Fact]
    public void Export_writes_named_file_with_selected_rows()
    {
        var rows = DriverReports.Aggregate(Log(Missing(), "PC1", "UBND", Now), Vault(), Now);
        var path = DriverReports.Export(rows, _tmp, Now);
        Assert.Equal("thieu-driver-20261210-0900.json", Path.GetFileName(path));
        var list = JsonSerializer.Deserialize<DriverWantList>(File.ReadAllText(path), Json.Options)!;
        Assert.Equal(1, list.Format);
        var row = Assert.Single(list.Devices);
        Assert.Equal("VID_03F0&PID_2B17", row.Key);
        Assert.Equal(new[] { @"USB\VID_03F0&PID_2B17" }, row.HardwareIds);
    }

    // ---- Thiết bị cần xử lý ----

    const string Reinstalled = "Windows báo lỗi thiết bị (mã 43): Đã khởi động lại thiết bị; Cài lại driver từ kho: Đã cài lại";

    static LogEntry Problem(string host, DateTimeOffset at, string? problem = "lỗi thiết bị (mã 43)", string? tried = Reinstalled, string? unit = "UBND",
        UsbDevice? d = null) =>
        new(at, "u", host, null, DriverReports.ProblemAction, null, null, "Failed", null, JsonSerializer.Serialize(
            new DriverReport(d ?? Working("oem7.inf") with { ErrorCode = 43 }, unit, null, problem, tried), Json.Options));

    static List<DeviceProblemRow> Problems(params LogEntry[] entries) => DriverReports.Problems(entries, Now.AddHours(1));

    static LogEntry Done(params LogEntry[] entries) =>
        DriverReports.DoneLog(Problems(entries), "admin", "PC-ADMIN", Now.AddMinutes(-10));

    [Fact]
    public void A_machine_counts_once_in_the_state_of_its_newest_report()
    {
        var entries = Log(Missing(), "PC1", "UBND", Now)
            .Concat(Log(Missing() with { ErrorCode = 0, InfName = "oem3.inf", DriverVer = "1.2", Provider = "HP" }, "PC1", "UBND", Now.AddDays(1)))
            .Concat(Log(Missing(), "PC2", "LamThao", Now))
            .Concat(Log(Missing(), "PC3", "AnNghia", Now));
        var rows = DriverReports.Aggregate(entries, Vault(), Now.AddDays(2));
        Assert.Equal(new[] { (true, 2), (false, 1) }, rows.Select(r => (r.Missing, r.Machines)));
        Assert.Equal(new[] { "AnNghia", "LamThao" }, rows[0].Units);

        var one = Assert.Single(DriverReports.OnePerDevice(rows));   // the Updater gets a device once, with what both rows know
        Assert.True(one.Missing);
        Assert.Equal((3, "1.2", "HP", Now.AddDays(1)), (one.Machines, one.RunningVersion, one.RunningProvider, one.LastSeen));
        Assert.Equal(new[] { "AnNghia", "LamThao", "UBND" }, one.Units);
    }

    [Fact]
    public void Problem_rows_group_machines_by_device_and_state()
    {
        var rows = Problems(
            Problem("PC1", Now.AddDays(-2), "đang tạm dừng", "Máy in đang tạm dừng: Đã cho in tiếp"),   // PC1 counts in its newest state only
            Problem("PC1", Now.AddDays(-1)), Problem("PC2", Now, unit: "LamThao"), Problem("PC2", Now.AddHours(-3)),
            Problem("PC3", Now, "lỗi khi in (mã 0x6BA)", "Khởi động lại dịch vụ in: Đã khởi động lại"),
            Problem("PC4", Now.AddDays(-91)));
        Assert.Equal(new[] { "Cài lỗi (mã 43)", "Có lỗi: lỗi khi in (mã 0x6BA)" }, rows.Select(r => r.State));
        var r43 = rows[0];
        Assert.Equal(("Canon LBP2900", 2, Now, Reinstalled), (r43.Device.Name, r43.Device.Machines, r43.Device.LastSeen, r43.Tried));
        Assert.Equal(new[] { "LamThao", "UBND" }, r43.Device.Units);
    }

    [Theory]
    [InlineData("lỗi thiết bị (mã 43)", Reinstalled, "Cài lỗi (mã 43)")]
    [InlineData("lỗi thiết bị (mã 43)", "Cài lại driver từ kho: Windows không cài được driver.", "Cài lỗi (mã 43)")]
    [InlineData("chưa có driver", "Thiết bị chưa có driver: Đã khởi động lại thiết bị; Cài lại driver từ kho: Windows không cài được driver.", "Cài lỗi (mã 28)")]
    [InlineData("lỗi thiết bị (mã 43)", "Cài lại driver từ kho: Kho chưa có driver", "Có lỗi: lỗi thiết bị (mã 43)")]
    [InlineData("lỗi thiết bị (mã 43)", "Cài lại driver từ kho: Driver đang dùng mới hơn bản trong kho, giữ nguyên", "Có lỗi: lỗi thiết bị (mã 43)")]
    [InlineData("lỗi thiết bị (mã 43)", null, "Có lỗi: lỗi thiết bị (mã 43)")]
    [InlineData("lỗi khi in (mã 0x2)", "Cài lại driver từ kho: Đã cài lại", "Có lỗi: lỗi khi in (mã 0x2)")]
    [InlineData("lỗi thiết bị (mã 43); đang tạm dừng", Reinstalled, "Có lỗi: lỗi thiết bị (mã 43); đang tạm dừng")]
    [InlineData(null, null, "Có lỗi")]
    public void Install_failed_is_said_only_when_the_report_says_so(string? problem, string? tried, string state) =>
        Assert.Equal(state, Assert.Single(Problems(Problem("PC1", Now, problem, tried))).State);

    [Fact]
    public void A_device_the_vault_has_no_driver_for_is_not_a_problem_row_too()
    {
        var none = Problem("PC1", Now, "chưa có driver", "Thiết bị chưa có driver: Đã khởi động lại thiết bị; Cài lại driver từ kho: Kho chưa có driver");
        Assert.Empty(Problems(none));
        Assert.Empty(Problems(none, Problem("PC1", Now.AddDays(-1))));   // its older error is not its state any more
        Assert.Equal("Có lỗi: chưa có driver; đang tạm dừng", Assert.Single(Problems(Problem("PC1", Now, "chưa có driver; đang tạm dừng",
            "Cài lại driver từ kho: Kho chưa có driver"))).State);
    }

    [Fact]
    public void Mark_text_names_the_devices()
    {
        string? Text(int n) => DriverReports.DoneText(DriverReports.DoneLog(Problems(Enumerable.Range(1, n)
            .Select(i => Problem("PC1", Now, d: Missing("VID_" + i) with { Name = "Máy " + i, ErrorCode = 43 })).ToArray()), "a", "b", Now).Detail);
        Assert.Equal("Máy 1", Text(1));
        Assert.Equal("Máy 1, Máy 2, Máy 3", Text(3));
        Assert.Equal("4 thiết bị", Text(4));
        Assert.Equal("VID_1", DriverReports.DoneText("[{\"Key\":\"VID_1\",\"Kind\":0,\"Reports\":{}}]"));   // written before marks had names
        Assert.Null(DriverReports.DoneText("{x"));
        Assert.Null(DriverReports.DoneText(null));
    }

    [Fact]
    public void Problem_marked_done_hides_until_a_report_the_admin_has_not_seen()
    {
        var a = Problem("PC1", Now.AddHours(-2));
        var fast = Problem("PC2", Now.AddYears(3));   // this PC's clock runs years ahead
        var done = Done(a, fast);
        Assert.Equal("driver-problem-done", done.Action);
        Assert.Contains("PID_2676", done.Detail);
        Assert.Empty(Problems(a, fast, done));

        // newer by a clock that runs behind the admin's, and a first report from another machine written before the mark but sent later
        Assert.Equal("PC1", Assert.Single(Assert.Single(Problems(a, fast, done, Problem("PC1", Now.AddHours(-1)))).Reports).Key);
        Assert.Single(Problems(a, fast, done, Problem("PC3", Now.AddDays(-5))));
        Assert.Single(Problems(a, fast, done, Problem("PC2", Now)));   // its clock was put right
    }

    static DeviceState Dev(string id, int code, UsbDevice? d = null, bool complete = true, params string[] entries)
    {
        d = (d ?? Missing()) with { ErrorCode = code };
        return new(id, d, entries.Length == 0 ? new[] { id } : entries, null,
            code == 0 ? Array.Empty<DeviceProblem>() : new[] { new DeviceProblem(ProblemKind.NoDriver, d.Kind) }, complete);
    }

    static readonly RepairResult Nothing = new(new[] { new RepairStep(Strings.RepairDriver, Strings.DriverInstallFailed, false) }, false, null);

    [Fact]
    public void A_device_that_works_again_hides_its_own_reports_and_may_be_reported_again()
    {
        var file = Path.Combine(_tmp, "fixed.json");
        LogEntry? Report(DateTimeOffset at) => DriverReports.ToProblemLog(Dev("A", 28), Nothing, "u", "PC1", "UBND", at, file);
        LogEntry? Fixed(params DeviceState[] s) => DriverReports.ToFixedLog(s, "u", "PC1", Now.AddDays(1), file);
        var (a, b) = (Report(Now)!, Report(Now.AddDays(1))!);
        var elsewhere = Problem("PC2", Now, "chưa có driver", "Cài lại driver từ kho: Windows không cài được driver.", d: Missing());
        Assert.Null(Fixed());                                        // unplugged
        Assert.Null(Fixed(Dev("A", 28)));
        Assert.Null(Fixed(Dev("A", 0, complete: false)));          // "không đọc được" proves nothing
        Assert.Null(Fixed(Dev("B", 0, Working("oem1.inf"))));      // another model
        Assert.Null(Fixed(Dev("A", 28), Dev("B", 0)));           // its twin works, it does not

        // once the driver is in, Windows names the device anew; the entry it had is still among its ids
        var done = Fixed(Dev("C", 0, Missing("USBPRINT\\HP"), true, "A", "A2"))!;
        Assert.Equal(("driver-problem-fixed", "ok"), (done.Action, done.Status));
        Assert.Equal(2, Assert.Single(Problems(a, b, elsewhere)).Device.Machines);
        Assert.Equal("PC2", Assert.Single(Assert.Single(Problems(a, b, elsewhere, done)).Reports).Key);
        Assert.Single(Problems(a, b, done with { Hostname = "PC2" }));   // only for the PC that says so
        Assert.Null(Fixed(Dev("A", 0)));                           // said once

        var again = Report(Now.AddDays(1).AddHours(1))!;             // the same fault, the same day
        Assert.Single(Problems(a, b, done, again));
        Assert.NotNull(Fixed(Dev("other-port", 0)));               // moved to another USB port: same model, the old one is gone
    }

    [Fact]
    public void A_print_error_windows_forgot_after_a_day_is_not_fixed_by_silence()
    {
        var file = Path.Combine(_tmp, "print.json");
        var broken = Dev("A", 0) with { Problems = new[] { new DeviceProblem(ProblemKind.PrintError, DeviceKind.Printer, 5) } };
        Assert.NotNull(DriverReports.ToProblemLog(broken, Nothing, "u", "PC1", "UBND", Now, file));
        Assert.Null(DriverReports.ToFixedLog(new[] { Dev("A", 0) }, "u", "PC1", Now.AddDays(2), file));
        Assert.NotNull(DriverReports.ToFixedLog(new[] { Dev("A", 0) }, "u", "PC1", Now.AddDays(2), file, "A"));   // a repair fixed it
    }

    [Fact]
    public void A_mark_covers_only_the_marked_row()
    {
        var a = Problem("PC1", Now); var b = Problem("PC2", Now, "đang tạm dừng", null); var other = Problem("PC1", Now, d: Missing() with { ErrorCode = 43 });
        var mark = DriverReports.DoneLog(Problems(a, b, other).Where(r => r.Device.Name == "Canon LBP2900" && r.State.StartsWith("Cài")), "admin", "PC-ADMIN", Now);
        Assert.Equal(new[] { "Canon LBP2900", "HP LaserJet 1020" }, Problems(a, b, other, mark).Select(r => r.Device.Name).Order());
    }

    [Fact]
    public void Hostile_reports_do_not_break_the_rows()
    {
        LogEntry Raw(string action, string? detail, string? host = "PC9", DateTimeOffset? at = null) => new(at ?? Now, "u", host!, null, action, null, null, "ok", null, detail);
        string Device(string inner) => "{\"device\":{" + inner + "},\"unit\":\"a\\u0000b\\r\\nc\",\"problem\":\"x\\u202ey\\n" + new string('p', 5000) + "\"}";
        const string ok = "\"device_id\":\"d\",\"key\":\"VID_1\",\"kind\":\"printer\",\"name\":\"Tên\\u0007 \\n máy\",\"hardware_ids\":[null,\"USB\\\\VID_1\"],\"compatible_ids\":[null]";
        foreach (var action in new[] { DriverReports.ProblemAction, DriverReports.MissingAction })
        {
            var entries = new[]
            {
                Raw(action, Device(ok), null), Raw(action, Device(ok), at: DateTimeOffset.MaxValue), Raw(action, "{"), Raw(action, null), Raw(action, "null"),
                Raw(action, Device(ok.Replace("\"printer\"", "77"))), Raw(action, Device(ok.Replace("VID_1\",\"kind", " \",\"kind"))),
                Raw(action, "{\"device\":{" + ok + "},\"unit\":\"" + new string('x', 200_000) + "\"}"),
                Raw(DriverReports.ProblemDoneAction, "{\"a\":1}"), Raw(DriverReports.ProblemDoneAction, "[null,{}]"), Raw(DriverReports.ProblemDoneAction, null),
            };
            var row = action == DriverReports.MissingAction ? Assert.Single(DriverReports.Aggregate(entries, Vault(@"USB\X"), Now)) : Assert.Single(Problems(entries)).Device;
            Assert.Equal(2, row.Machines);
            Assert.Equal("Tên máy", row.Name);
            Assert.Equal("a b c", Assert.Single(row.Units));
            Assert.Equal(new[] { @"USB\VID_1" }, row.HardwareIds);
            Assert.Empty(row.CompatibleIds);
        }
        var state = Assert.Single(Problems(Raw(DriverReports.ProblemAction, Device(ok)))).State;
        Assert.StartsWith("Có lỗi: xy ppp", state);
        Assert.InRange(state.Length, 100, 500);
        Assert.Empty(Problems(Raw(DriverReports.ProblemAction, Device(ok), null), DriverReports.DoneLog(Problems(Raw(DriverReports.ProblemAction, Device(ok), null)), "a", "b", Now)));
    }

    [Fact]
    public void Folder_backend_stores_the_mark_for_every_admin_and_fails_loudly()
    {
        var root = Path.Combine(_tmp, "Dự án 1");
        VaultStore.Create(root, "admin", "pw-1");
        var s = VaultStore.Open(root).Unlock("admin", "pw-1", Now);
        var fallback = Path.Combine(_tmp, "fb");
        IAdminBackend Admin(string logs) => new FolderAdminBackend(s, null, logs, fallback);
        var logs = Path.Combine(root, "logs");
        var at = DateTimeOffset.Now.AddHours(-1);
        Admin(logs).WriteLog(Problem("PC1", at));
        var read = DriverReports.ReadAll(Admin(logs), DateTimeOffset.Now);
        Admin(logs).WriteLog(DriverReports.DoneLog(Assert.IsType<List<DeviceProblemRow>>(DriverReports.Problems(read, DateTimeOffset.Now)), "admin", "PC1", DateTimeOffset.Now));

        read = DriverReports.ReadAll(Admin(logs), DateTimeOffset.Now);
        Assert.Equal(2, read.Count);
        Assert.Empty(DriverReports.Problems(read, DateTimeOffset.Now));

        var blocked = Path.Combine(_tmp, "blocked");
        File.WriteAllText(blocked, "");   // a file where the logs folder should be
        Assert.ThrowsAny<IOException>(() => Admin(blocked).WriteLog(Problem("PC1", at)));
        Assert.False(Directory.Exists(fallback));   // kept on this PC alone, the mark would be seen by no other admin
    }

    static LogEntry Install(string pkg, string host, string? bios, string status = "Success") =>
        new(Now, "u", host, bios, "driver-install", pkg, "1", status, 0, null);

    [Fact]
    public void Installs_counts_distinct_machines_per_driver_and_total()
    {
        var c = Vault(@"USB\A", @"USB\B");
        var stats = DriverReports.Installs(new[]
        {
            Install("drv-0", "PC1", "S1"), Install("drv-0", "PC1-renamed", "S1"),
            Install("drv-0", "PC2", null), Install("drv-1", "PC2", null),
            Install("drv-1", "PC3", "S3", "Failed"), Install("drv-gone", "PC4", "S4"),
        }, c);
        Assert.Equal(2, stats.Drivers);
        Assert.Equal(2, stats.ByDriver["drv-0"].Count);
        Assert.Single(stats.ByDriver["drv-1"]);
        Assert.False(stats.ByDriver.ContainsKey("drv-gone"));
        Assert.Equal(2, stats.Machines);
    }

    [Fact]
    public void Malformed_detail_is_skipped()
    {
        var good = Log(Missing(), "PC1", "UBND", Now);
        LogEntry Bad(string? detail) => new(Now, "u", "PC9", null, DriverReports.MissingAction, null, null, "ok", null, detail);
        var entries = good.Concat(new[] { Bad("{not json"), Bad(null), Bad("[1,2]"), Bad("{\"device\":{\"name\":\"x\"}}"), Bad("null") });
        var row = Assert.Single(DriverReports.Aggregate(entries, Vault(), Now));
        Assert.Equal(1, row.Machines);
        var installs = DriverReports.Installs(new[] { Install("drv-0", "PC1", null) with { Detail = "{garbage" } }, Vault(@"USB\A"));
        Assert.Null(Assert.Single(installs.ByDriver["drv-0"]).Unit);
    }

    [Fact]
    public void ReadAll_and_ReadInstalls_read_each_entry_once_from_a_backend_ignoring_filters()
    {
        var log = Log(Missing(), "PC1", null, Now)
            .Concat(Log(Working("oem7.inf"), "PC2", null, Now))
            .Concat(Log(Missing("VID_1111&PID_2222"), "PC3", null, Now.AddDays(-100)))
            .Append(Install("drv-0", "PC1", "S1"))
            .Append(Problem("PC5", Now)).Append(Problem("PC5", Now.AddDays(-100))).Append(Done(Problem("PC5", Now)) with { Ts = Now.AddDays(-100) })
            .Append(new LogEntry(Now, "u", "PC1", null, "scan", null, null, "ok", null, null))
            .Concat(Enumerable.Range(0, 450).Select(i => new LogEntry(Now.AddMinutes(-i), "u", "PC" + i, null, "install", "p", "1", "Success", 0, null)))
            .ToList();
        var admin = FolderLikeAdmin.Create(log);
        var all = DriverReports.ReadAll(admin, Now);
        Assert.Equal(4, all.Count);   // a mark has no age limit: a report from a clock running ahead may outlive the 90 days
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Single(DriverReports.ReadInstalls(admin));
        Assert.Equal(2, ((FolderLikeAdmin)(object)admin).Calls); // the whole log is decrypted once for both report actions, never a page loop
    }

    /// <summary>Like FolderAdminBackend.ReadLogs: Action/From ignored, only Skip/Take applied.</summary>
    public class FolderLikeAdmin : DispatchProxy
    {
        public List<LogEntry> Log = new();
        public int Calls;

        public static IAdminBackend Create(List<LogEntry> log)
        {
            var p = Create<IAdminBackend, FolderLikeAdmin>();
            ((FolderLikeAdmin)(object)p).Log = log;
            return p;
        }

        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m?.Name == "get_" + nameof(IAdminBackend.IsServer)) return false;
            if (m?.Name != nameof(IAdminBackend.ReadLogs)) throw new NotSupportedException(m?.Name);
            Calls++;
            var q = (LogQuery)args![0]!;
            return Log.Skip(q.Skip).Take(q.Take).ToList();
        }
    }

    [Fact]
    public void Vault_rows_list_each_driver_once_with_the_version_held_and_skip_the_superseded()
    {
        DriverInfo D(string id, string cls, string ver, params string[] ids) => new(id, id, cls, "HP", ver, ids.ToList(), new(), "00", "MS");
        var rows = DriverReports.VaultRows(Catalog.Empty() with { Drivers = new()
        {
            D("old", "Printer", "01/01/2020,1.0", @"USB\VID_1"), D("new", "Printer", "01/01/2024,1.0", @"USB\VID_1", @"USB\VID_2"),
            D("scan", "Image", "01/01/2021,2.0", @"USB\Class_06", @"USB\VID_3"), D("any", "Printer", "01/01/2021,2.0", @"USB\Class_07"),
        } }, DateTimeOffset.Now);
        Assert.Equal(new[] { ("new", @"USB\VID_1", DeviceKind.Printer, "01/01/2024,1.0"), ("scan", @"USB\VID_3", DeviceKind.Scanner, "01/01/2021,2.0") },
            rows.Select(r => (r.Name, r.Key, r.Kind, r.Have!)));
    }
}
