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
            .Append(new LogEntry(Now, "u", "PC1", null, "scan", null, null, "ok", null, null))
            .Concat(Enumerable.Range(0, 450).Select(i => new LogEntry(Now.AddMinutes(-i), "u", "PC" + i, null, "install", "p", "1", "Success", 0, null)))
            .ToList();
        var admin = FolderLikeAdmin.Create(log);
        var all = DriverReports.ReadAll(admin, Now);
        Assert.Equal(2, all.Count);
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
}
