using Installer.Core.Licensing;
using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MachineListReportTests
{
    static LicenseInfo Lic => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());

    static ScanHistoryItem Scan(string host, string unit, string serial, string mac, string disk, DateTimeOffset ts)
    {
        var hw = new HardwareInfo(host, "Dell", "M", serial,
            new() { new DiskInfo("SSD", disk, "SCSI") },
            new() { new NicInfo("Eth", mac, @"PCI\VEN_1") }, new(), new());
        var r = new ScanReport(ts, hw, new NetworkHistory(new(), true), Lic, Lic, new KeywordScanResult(new(), false, false), Unit: unit);
        return new ScanHistoryItem(ts, "admin", host, serial, r);
    }

    static readonly DateTimeOffset T = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Matches_by_any_id_regardless_of_order_separator_or_mac_format()
    {
        var history = new List<ScanHistoryItem>
        {
            Scan("PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4", T),
            Scan("PTH-HC-02", "HanhChinh", "7X9K2L3", "AA:BB:CC:00:11:22", "S4EVNX0N123", T.AddMinutes(5)),
        };
        var lines = new[]
        {
            "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4",   // full row, dashed MAC, pipe separators
            "7X9K2L3",                                        // serial only
            "S4EVNX0N123",                                    // disk serial only -> matches PTH-HC-02
            "WD-WCC4E1",                                      // not scanned
        };
        var rows = MachineListReport.Build(lines, history);

        Assert.Equal((true, "PTH-KT-01", "KeToan"), (rows[0].Scanned, rows[0].Hostname, rows[0].Unit));
        Assert.True(rows[1].Scanned);
        Assert.Equal("PTH-HC-02", rows[2].Hostname);         // matched by disk serial
        Assert.False(rows[3].Scanned);
        Assert.Equal(3, rows.Count(r => r.Scanned));
    }

    [Fact]
    public void Most_recent_matching_scan_wins_and_blank_lines_are_dropped()
    {
        var history = new List<ScanHistoryItem>
        {
            Scan("OLD-NAME", "U1", "SER1", "11:22:33:44:55:66", "D1", T),
            Scan("NEW-NAME", "U2", "SER1", "11:22:33:44:55:66", "D1", T.AddDays(1)),
        };
        var rows = MachineListReport.Build(new[] { "SER1", "", "   " }, history);
        var row = Assert.Single(rows);
        Assert.Equal(("NEW-NAME", "U2"), (row.Hostname, row.Unit));
        Assert.Equal(T.AddDays(1), row.ScannedAt);
    }
}
