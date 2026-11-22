using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MasterStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_master_" + Guid.NewGuid().ToString("N"));
    public MasterStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Master_round_trips_with_stt_and_bom()
    {
        var path = Path.Combine(_dir, "du-lieu-tong.csv");
        var list = new List<SystemMachine>
        {
            new("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB"),
            new("VanThu", null, "50-EB-71-22-0C-9A"),
        };
        MasterStore.SaveMaster(path, list);

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(path).Take(3).ToArray());
        var back = MasterStore.Read(path);
        Assert.Equal(2, back.Count);
        Assert.Equal(("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB"), (back[0].Unit, back[0].Hostname, back[0].Ids));
        Assert.Null(back[1].Hostname);
    }

    [Fact]
    public void Import_template_without_hostname_column_reads()
    {
        var path = Path.Combine(_dir, "import.csv");
        File.WriteAllText(path, "STT,Đơn vị,Thông tin máy tính\r\n1,KeToan,ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4\r\n2,VanThu,50-EB-71-22-0C-9A\r\n");
        var list = MasterStore.Read(path);
        Assert.Equal(2, list.Count);
        Assert.Equal("KeToan", list[0].Unit);
        Assert.Equal("ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4", list[0].Ids);
        Assert.Null(list[0].Hostname);
        Assert.Empty(MasterStore.Read(Path.Combine(_dir, "khong-co.csv")));   // missing file -> empty, no throw
    }

    [Fact]
    public void Quoted_field_with_comma_round_trips()
    {
        var path = Path.Combine(_dir, "q.csv");
        MasterStore.SaveMaster(path, new List<SystemMachine> { new("Phòng A, B", "PC1", "SER,1 | MAC1") });
        var back = Assert.Single(MasterStore.Read(path));
        Assert.Equal(("Phòng A, B", "SER,1 | MAC1"), (back.Unit, back.Ids));
    }

    [Fact]
    public void Removed_log_appends_with_header_once()
    {
        var path = Path.Combine(_dir, "danh-sach-bi-xoa.csv");
        MasterStore.AppendRemoved(path, new List<SystemMachine> { new("U1", "PC1", "SER1") });
        MasterStore.AppendRemoved(path, new List<SystemMachine> { new("U2", "PC2", "SER2") });
        var lines = File.ReadAllLines(path).Where(l => l.Length > 0).ToArray();
        Assert.Equal(3, lines.Length);                 // 1 header + 2 rows
        Assert.StartsWith("Thời gian,", lines[0]);
        MasterStore.AppendRemoved(path, new List<SystemMachine>());   // nothing to add -> unchanged
        Assert.Equal(3, File.ReadAllLines(path).Count(l => l.Length > 0));
    }

    [Fact]
    public void Ensure_adds_an_unknown_machine_fills_a_missing_unit_and_leaves_a_filed_one()
    {
        var path = Path.Combine(_dir, "du-lieu-tong.csv");
        MasterStore.SaveMaster(path, new List<SystemMachine> { new(null, null, "SER1 | 11-22-33-44-55-66 | DISK1"), new("KeToan", "PC2", "SER2 | |") });
        Assert.True(MasterStore.Ensure(path, new("VanThu", "PC1", "SER1 | 11:22:33:44:55:66 | DISK1")));   // row had no unit
        Assert.True(MasterStore.Ensure(path, new("VanThu", "PC3", "SER3 | |")));                          // unknown -> added
        Assert.False(MasterStore.Ensure(path, new("VanThu", "PC2", "SER2 | |")));                         // already filed under KeToan
        Assert.False(MasterStore.Ensure(path, new("", "PC4", "SER4 | |")));                               // no unit -> nothing
        var all = MasterStore.Read(path);
        Assert.Equal(new[] { ("VanThu", "PC1"), ("KeToan", "PC2"), ("VanThu", "PC3") }, all.Select(m => (m.Unit!, m.Hostname!)));

        // PC2 was filed with its serial only: a login that knows all 3 ids fills them in, keeping its unit.
        Assert.True(MasterStore.Ensure(path, new("VanThu", "PC2-NEW", "SER2 | AA-BB-CC-DD-EE-FF | DISK2")));
        var pc2 = MasterStore.Read(path)[1];
        Assert.Equal(("KeToan", "PC2-NEW", "SER2 | AA-BB-CC-DD-EE-FF | DISK2"), (pc2.Unit, pc2.Hostname, pc2.Ids));
        Assert.Contains("SER2", File.ReadAllText(Path.Combine(_dir, "danh-sach-bi-xoa.csv")));
    }
}
