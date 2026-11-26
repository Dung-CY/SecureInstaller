using System.Security.Cryptography;
using Installer.Core.Licensing;
using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class ScanBookTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_book_" + Guid.NewGuid().ToString("N"), "Dự án 1", "logs");
    readonly Guid _vault = Guid.NewGuid();
    readonly byte[] _vk = RandomNumberGenerator.GetBytes(32);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(_dir))!, true); } catch { } }

    static ScanReport Report(string host, string serial, string mac, string disk)
    {
        var lic = new LicenseInfo("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());
        var hw = new HardwareInfo(host, "Dell Inc.", "OptiPlex 5080", serial, new() { new DiskInfo("SSD", disk, "SCSI") },
            new() { new NicInfo("Eth", mac, @"PCI\VEN_1"), new NicInfo("VPN", "00-FF-00-FF-00-FF", @"ROOT\NET") }, new(), new());
        return new ScanReport(DateTimeOffset.Now, hw, new(new(), true), lic, lic, new(new() { "C:\\bao-gia.docx" }, false, false), Unit: "KeToan");
    }

    [Fact]
    public void A_scan_is_kept_as_a_short_encrypted_line_that_compares_like_the_full_report()
    {
        var ts = new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.FromHours(7));
        var full = Report("PC-1", "SERIALQQ71", "AA:AA:AA:AA:AA:01", "D1");
        Assert.True(ScanBook.Append(_dir, _vault, _vk, new[] { ScanBookEntry.From(ts, "nv01", full) }));
        ScanBook.Append(_dir, _vault, _vk, new[] { ScanBookEntry.From(ts.AddMinutes(1), "nv01", Report("PC-2", "S2", "BB:BB:BB:BB:BB:02", "D2")) });

        var raw = string.Concat(Directory.GetFiles(_dir).Select(File.ReadAllText));
        Assert.DoesNotContain("SERIALQQ71", raw);                                   // encrypted
        var book = ScanBook.ReadAll(_dir, _vault, _vk);
        Assert.Equal(new[] { "PC-1", "PC-2" }, book.Select(e => e.Host).OrderBy(h => h));
        var e1 = book.Single(e => e.Host == "PC-1");
        Assert.Equal(new[] { "AA:AA:AA:AA:AA:01" }, e1.Macs);              // the VPN adapter is left out
        Assert.Equal("KeToan", e1.Unit);

        var master = new List<SystemMachine> { new("KeToan", "PC-1", "SERIALQQ71 | AA-AA-AA-AA-AA-01 | D1", "Dell OptiPlex 5080") };
        var fromBook = MachineSystemCompare.Run(master, new[] { e1.ToItem() });
        var fromLog = MachineSystemCompare.Run(master, new[] { new ScanHistoryItem(ts, "nv01", "PC-1", "SERIALQQ71", full) });
        Assert.Equal(fromLog.Report.Single() with { }, fromBook.Report.Single());
        Assert.Empty(ScanBook.ReadAll(_dir, Guid.NewGuid(), _vk));           // another vault's book is not read
    }

    [Fact]
    public void The_book_remembers_that_older_logs_were_copied_in()
    {
        Assert.False(ScanBook.IsBuilt(_dir, _vault));
        Directory.CreateDirectory(_dir);
        ScanBook.MarkBuilt(_dir, _vault);
        Assert.True(ScanBook.IsBuilt(_dir, _vault));
        Assert.Empty(ScanBook.ReadAll(_dir, _vault, _vk));
    }
}
