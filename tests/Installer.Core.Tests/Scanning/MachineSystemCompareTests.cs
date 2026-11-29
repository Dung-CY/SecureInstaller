using Installer.Core.Licensing;
using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MachineSystemCompareTests
{
    [Fact]
    public void A_name_already_used_by_another_machine_is_found_but_not_this_machines_own()
    {
        var master = new[]
        {
            new SystemMachine("KeToan", "PTH-KT-01", "S1 | AA-AA-AA-AA-AA-01 | D1", "Dell"),
            new SystemMachine("VanThu", "pth-kt-01 ", "S2 | BB-BB-BB-BB-BB-02 | D2"),
            new SystemMachine("KeToan", "PTH-KT-02", "S3 | |"),
        };
        Assert.Equal(new[] { "KeToan", "VanThu" }, MachineSystemCompare.NameTakenBy(master, "PTH-KT-01", null).Select(m => m.Unit));
        // this machine (same identifiers) keeping or retaking its own name is no clash
        Assert.Equal(new[] { "VanThu" }, MachineSystemCompare.NameTakenBy(master, "PTH-KT-01", "S1 | AA-AA-AA-AA-AA-01 | D1").Select(m => m.Unit));
        Assert.Empty(MachineSystemCompare.NameTakenBy(master, "PTH-KT-09", null));
        Assert.Empty(MachineSystemCompare.NameTakenBy(master, "  ", null));
    }

    static LicenseInfo Lic => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());
    static readonly DateTimeOffset T = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    static ScanHistoryItem Scan(string host, string unit, string? serial, string? mac, string? disk, DateTimeOffset ts)
    {
        var hw = new HardwareInfo(host, "Dell", null, serial,
            disk is null ? new() : new() { new DiskInfo("SSD", disk, "SCSI") },
            mac is null ? new() : new() { new NicInfo("Eth", mac, @"PCI\VEN_1") }, new(), new());
        var r = new ScanReport(ts, hw, new NetworkHistory(new(), true), Lic, Lic, new KeywordScanResult(new(), false, false), Unit: unit);
        return new ScanHistoryItem(ts, "admin", host, serial, r);
    }

    static SystemMachine M(string unit, string? host, string ids) => new(unit, host, ids);

    [Fact]
    public void Full_match_is_on_system_and_master_is_unchanged()
    {
        var master = new List<SystemMachine> { new("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4", "Dell") };
        var hist = new List<ScanHistoryItem> { Scan("PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4", T) };

        var r = MachineSystemCompare.Run(master, hist);

        Assert.Equal(SystemStatus.OnSystem, r.Report[0].Status);
        Assert.Null(r.Report[0].Note);
        Assert.Single(r.Master);                 // unchanged
        Assert.Empty(r.Removed);
    }

    [Fact]
    public void Matched_but_different_unit_is_on_system_and_the_move_waits_for_approval()
    {
        var master = new List<SystemMachine> { new("KeToan", "PTH-HC-02", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4", "Dell") };
        var hist = new List<ScanHistoryItem> { Scan("PTH-HC-02", "HanhChinh", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4", T) };

        var r = MachineSystemCompare.Run(master, hist);

        Assert.Equal(SystemStatus.OnSystem, r.Report[0].Status);
        Assert.Equal("Chờ duyệt chuyển đơn vị: KeToan → HanhChinh", r.Report[0].Note);
        Assert.Equal("KeToan", Assert.Single(r.Master).Unit);                 // unchanged until approved
        Assert.Empty(r.Removed);
        var p = Assert.Single(r.New);
        Assert.Equal(("HanhChinh", "KeToan"), (p.Machine.Unit, p.FromUnit));
    }

    [Fact]
    public void A_scan_that_reads_fewer_identifiers_never_takes_any_away()
    {
        var old = new SystemMachine("VanThu", null, "OLDSERIAL | 50-EB-71-22-0C-9A | OLDDISK", "Dell");
        var hist = new List<ScanHistoryItem> { Scan("", "VanThu", null, "50:EB:71:22:0C:9A", null, T) }; // only the MAC read

        var r = MachineSystemCompare.Run(new List<SystemMachine> { old }, hist);

        Assert.Equal(SystemStatus.IncompleteInfo, r.Report[0].Status);
        Assert.Equal(old, Assert.Single(r.Master));
        Assert.Empty(r.New);                                         // nothing new: nothing to approve
        Assert.Null(r.Report[0].Note);
    }

    [Fact]
    public void A_full_scan_of_a_thinner_row_waits_for_approval_with_what_it_adds()
    {
        var old = M("KeToan", null, "ADF4122");                       // imported with the serial only
        var hist = new List<ScanHistoryItem> { Scan("PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4", T) };

        var r = MachineSystemCompare.Run(new List<SystemMachine> { old }, hist);

        Assert.Equal(SystemStatus.OnSystem, r.Report[0].Status);
        Assert.Equal("Chờ duyệt bổ sung: + MAC, + seri ổ, + Hãng, + tên máy", r.Report[0].Note);
        Assert.Equal(old, Assert.Single(r.Master));                    // unchanged until approved
        Assert.Empty(r.Removed);
        var p = Assert.Single(r.New);
        Assert.Equal(("KeToan", "PTH-KT-01", "Dell", "ADF4122 | FC:9D:05:25:A9:CB | ASDFKJ232KJ4", (string?)null),
            (p.Machine.Unit, p.Machine.Hostname, p.Machine.Maker, p.Machine.Ids, p.FromUnit));
        Assert.Equal("+ MAC, + seri ổ, + Hãng, + tên máy", p.Change);
        Assert.Empty(MachineSystemCompare.Run(new List<SystemMachine> { p.Machine }, hist).New);   // once approved: settled
    }

    [Fact]
    public void Machines_sharing_a_serial_are_different_machines_and_each_waits_for_approval()
    {
        // Cloned/OEM boards often report the same BIOS serial: only all three identifiers make one machine.
        var a = new SystemMachine("KeToan", "PC-A", "OEM123 | AA-AA-AA-AA-AA-01 | DISKA", "Dell");
        var hist = new List<ScanHistoryItem>
        {
            Scan("PC-A", "KeToan", "OEM123", "AA:AA:AA:AA:AA:01", "DISKA", T),
            Scan("PC-B", "KeToan", "OEM123", "BB:BB:BB:BB:BB:02", "DISKB", T.AddMinutes(-1)),
            Scan("PC-C", "VanThu", "OEM123", "CC:CC:CC:CC:CC:03", "DISKC", T.AddMinutes(-2)),
        };

        var r = MachineSystemCompare.Run(new List<SystemMachine> { a }, hist);

        Assert.Equal(3, r.Report.Count);                                   // none folded into another
        Assert.Equal(new[] { "PC-B", "PC-C" }, r.New.Select(n => n.Machine.Hostname));   // PC-A matches in full: skipped
        Assert.All(r.New, n => Assert.Null(n.FromUnit));
        Assert.Equal("Trùng seri máy với KeToan · PC-A", r.New[0].Note);
        Assert.Equal(SystemStatus.NotOnSystem, r.Report[1].Status);
        Assert.True(MachineSystemCompare.SameMachine(a.Ids, r.New[0].Machine.Ids));
        Assert.False(MachineSystemCompare.Compatible(a.Ids, r.New[0].Machine.Ids));
        Assert.True(MachineSystemCompare.Compatible("OEM123", a.Ids));     // a thinner row is the same machine
    }

    [Theory]
    [InlineData("Dell Inc.", "OptiPlex 5080", "Dell OptiPlex 5080")]
    [InlineData("HP", "HP ProDesk 400 G7 Small Form Factor PC", "HP ProDesk 400 G7 Small Form Factor PC")]   // no "HP HP"
    [InlineData("Hewlett-Packard", "HP Compaq Elite 8300 SFF", "HP Compaq Elite 8300 SFF")]
    [InlineData("ASUSTeK COMPUTER INC.", "System Product Name", "ASUS")]                                    // filler model dropped
    [InlineData("To be filled by O.E.M.", "To be filled by O.E.M.", null)]
    [InlineData(null, "Vostro 3910", "Vostro 3910")]
    public void Maker_and_model_read_as_one_name(string? manufacturer, string? model, string? expected) =>
        Assert.Equal(expected, MachineSystemCompare.Maker(manufacturer, model));

    [Fact]
    public void A_model_after_a_bare_brand_is_proposed_as_an_addition()
    {
        var row = new SystemMachine("KeToan", "PC-1", "S1 | AA-AA-AA-AA-AA-01 | D1", "Dell");
        var (m, change) = MachineSystemCompare.Merge(row, row with { Maker = "Dell OptiPlex 5080" });
        Assert.Equal(("+ Model", "Dell OptiPlex 5080"), (change, m.Maker));
        Assert.Null(MachineSystemCompare.Merge(row with { Maker = "Dell OptiPlex 5080" }, row).Change);   // a reading with less keeps the row
    }

    [Fact]
    public void Merge_names_replaced_identifiers_and_a_new_host_name_and_keeps_the_unit()
    {
        var row = new SystemMachine("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | OLDDISK", "Dell");
        var (m, change) = MachineSystemCompare.Merge(row, new SystemMachine("HanhChinh", "PTH-KT-09", "ADF4122 | FC:9D:05:25:A9:CB | NEWDISK", "HP"));
        Assert.Equal("đổi seri ổ, tên máy mới", change);
        Assert.Equal(("KeToan", "PTH-KT-09", "Dell", "ADF4122 | FC-9D-05-25-A9-CB | NEWDISK"), (m.Unit, m.Hostname, m.Maker, m.Ids));
        Assert.Null(MachineSystemCompare.Merge(row, row with { Unit = "X" }).Change);
    }

    [Fact]
    public void Unknown_machine_waits_for_approval_instead_of_joining_the_master()
    {
        var master = new List<SystemMachine>();
        var hist = new List<ScanHistoryItem>
        {
            Scan("PTH-KH-04", "KhoQuy", "ZZ9981K2", "9C:7B:EF:10:22:80", "WD-WCC4E1AH", T),
            Scan("PTH-VT-03", "VanThu", null, "50:EB:71:22:0C:9A", null, T.AddMinutes(-5)),   // incomplete and unknown: waits too
        };

        var r = MachineSystemCompare.Run(master, hist);

        Assert.Equal(new[] { SystemStatus.NotOnSystem, SystemStatus.IncompleteInfo }, r.Report.Select(x => x.Status));
        Assert.Empty(r.Master);
        Assert.Equal(new[] { ("KhoQuy", "PTH-KH-04", "Dell", T), ("VanThu", "PTH-VT-03", "Dell", T.AddMinutes(-5)) },
            r.New.Select(n => (n.Machine.Unit!, n.Machine.Hostname!, n.Machine.Maker!, n.Ts)));
        Assert.Empty(r.Removed);
    }

    [Fact]
    public void A_maker_for_a_row_without_one_waits_for_approval_too()
    {
        var master = new List<SystemMachine> { M("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4") };
        var hist = new List<ScanHistoryItem> { Scan("PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4", T) };
        var r = MachineSystemCompare.Run(master, hist);
        Assert.Null(Assert.Single(r.Master).Maker);
        Assert.Equal(("Dell", "+ Hãng"), (Assert.Single(r.New).Machine.Maker, r.New[0].Change));
    }

    [Theory]
    [InlineData("Dell Inc.", "Dell")]
    [InlineData("Hewlett-Packard", "HP")]
    [InlineData("HP", "HP")]
    [InlineData("LENOVO", "Lenovo")]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("Micro-Star International Co., Ltd.", "MSI")]
    [InlineData("Vinfast Computer", "Vinfast Computer")]
    [InlineData("To be filled by O.E.M.", null)]
    [InlineData("  ", null)]
    public void Maker_is_shortened_to_the_brand(string raw, string? brand) => Assert.Equal(brand, MachineSystemCompare.Maker(raw));

    [Fact]
    public void SameMachine_matches_on_any_shared_identifier()
    {
        Assert.True(MachineSystemCompare.SameMachine("ADF4122 | FC-9D-05-25-A9-CB", "fc:9d:05:25:a9:cb"));
        Assert.False(MachineSystemCompare.SameMachine("SER1", "SER2 | MAC2"));
        Assert.False(MachineSystemCompare.SameMachine("", "SER1"));
    }

    [Fact]
    public void Repeated_scans_of_one_machine_collapse_to_the_newest()
    {
        var hist = new List<ScanHistoryItem>
        {
            Scan("OLD-NAME", "U1", "SER1", "11:22:33:44:55:66", "D1", T),
            Scan("NEW-NAME", "U2", "SER1", "11:22:33:44:55:66", "D1", T.AddDays(1)),
        };
        var r = MachineSystemCompare.Run(new List<SystemMachine>(), hist);

        Assert.Equal("NEW-NAME", Assert.Single(r.Report).Hostname);
        Assert.Equal("NEW-NAME", Assert.Single(r.New).Machine.Hostname);
    }
}
