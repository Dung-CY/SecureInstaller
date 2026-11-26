using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MachineIdsTests
{
    [Theory]
    [InlineData("ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4", "ADF4122", "FC-9D-05-25-A9-CB", "ASDFKJ232KJ4")]
    [InlineData("| 50:EB:71:22:0C:9A |", "", "50:EB:71:22:0C:9A", "")]                       // written by the app, positional
    [InlineData(" |  | WD-WCC4E1AH", "", "", "WD-WCC4E1AH")]
    [InlineData("FC-9D-05-25-A9-CB | ADF4122 | ASDFKJ232KJ4", "ADF4122", "FC-9D-05-25-A9-CB", "ASDFKJ232KJ4")] // MAC typed first
    [InlineData("ZZ9981K2 | WD-WCC4E1AH", "ZZ9981K2", "", "WD-WCC4E1AH")]                     // free order, no MAC
    [InlineData("50-EB-71-22-0C-9A", "", "50-EB-71-22-0C-9A", "")]
    [InlineData("SER1; 001122334455, D1", "SER1", "001122334455", "D1")]
    [InlineData("S | AA-BB-CC-00-11-22, AA-BB-CC-00-11-33 | D1, D2", "S", "AA-BB-CC-00-11-22, AA-BB-CC-00-11-33", "D1, D2")]
    public void Parse_splits_serial_mac_and_disk(string ids, string serial, string mac, string disk) =>
        Assert.Equal(new MachineIdParts(serial, mac, disk), MachineIds.Parse(ids));

    [Fact]
    public void Join_is_positional_and_parses_back()
    {
        var s = MachineIds.Join("8CG1234XYZ", "3C-52-82-11-AB-09", "");
        Assert.Equal("8CG1234XYZ | 3C-52-82-11-AB-09 |", s);
        Assert.Equal(new MachineIdParts("8CG1234XYZ", "3C-52-82-11-AB-09", ""), MachineIds.Parse(s));
        Assert.False(MachineIds.Parse(s).Complete);
    }

    [Fact]
    public void Search_finds_by_unit_host_or_any_identifier_whatever_the_separators()
    {
        var master = new List<SystemMachine>
        {
            new("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4"),
            new("VanThu", null, "| 50:EB:71:22:0C:9A |"),
            new("HanhChinh", "PTH-HC-02", "7X9K2L3 | AA-BB-CC-00-11-22 | S4EVNX0N123"),
        };
        Assert.Equal("PTH-KT-01", Assert.Single(MachineIds.Search(master, "fc:9d:05")).Hostname);
        Assert.Equal("PTH-KT-01", Assert.Single(MachineIds.Search(master, "fc9d05")).Hostname);
        Assert.Equal("VanThu", Assert.Single(MachineIds.Search(master, "50-eb-71")).Unit);
        Assert.Equal("PTH-HC-02", Assert.Single(MachineIds.Search(master, "hanhchinh")).Hostname);
        Assert.Equal(2, MachineIds.Search(master, "PTH-").Count);
        Assert.Empty(MachineIds.Search(master, "   "));
    }
}

public class RepairStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_repair_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    string FilePath => Path.Combine(_dir, RepairStore.FileName);
    public RepairStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch { } }

    static RepairRecord R(string id, DateTime received, DateTime? returned = null, string? note = null) =>
        new(id, "KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4", received, "nv01",
            "Không lên nguồn, thay bộ nguồn", "Nguyễn Văn An", "0912 345 678", note, returned);

    [Fact]
    public void Maker_round_trips_and_a_file_without_the_column_still_reads()
    {
        var path = Path.Combine(_dir, RepairStore.FileName);
        RepairStore.Upsert(path, R("a", new DateTime(2026, 11, 13)) with { Maker = "Dell" });
        Assert.Equal("Dell", Assert.Single(RepairStore.Read(path)).Maker);
        File.WriteAllText(path, "Mã,Đơn vị,Tên máy,Thông tin máy tính,Ngày nhận\r\nb,KeToan,PC1,SER1,2026-11-13\r\n");
        Assert.Null(Assert.Single(RepairStore.Read(path)).Maker);
    }

    [Fact]
    public void Round_trip_keeps_every_field_including_a_leading_dash()
    {
        var r = R("a", new DateTime(2026, 11, 13), new DateTime(2026, 11, 18), "- để lại sạc, 1 \"pin\"");
        RepairStore.Upsert(FilePath, r);
        Assert.Equal(r, Assert.Single(RepairStore.Read(FilePath)));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(FilePath).Take(3).ToArray());   // Excel reads Vietnamese
    }

    [Fact]
    public void Upsert_merges_with_what_another_machine_wrote_meanwhile()
    {
        RepairStore.Upsert(FilePath, R("a", new DateTime(2026, 11, 13)));
        RepairStore.Upsert(FilePath, R("b", new DateTime(2026, 11, 14)));                 // "another machine"
        var all = RepairStore.Upsert(FilePath, R("a", new DateTime(2026, 11, 13), new DateTime(2026, 11, 15)));
        Assert.Equal(2, all.Count);
        Assert.NotNull(all.Single(x => x.Id == "a").Returned);
        Assert.Equal("b", Assert.Single(RepairStore.Delete(FilePath, "a")).Id);
        Assert.Empty(RepairStore.Read(Path.Combine(_dir, "khong-co.csv")));
    }

    [Fact]
    public void Days_count_to_today_while_open_and_over_three_days_is_flagged()
    {
        var today = new DateTime(2026, 11, 18);
        Assert.Equal((5, true), (R("a", new DateTime(2026, 11, 13)).Days(today), R("a", new DateTime(2026, 11, 13)).IsOver(today)));
        Assert.Equal((3, false), (R("b", new DateTime(2026, 11, 15)).Days(today), R("b", new DateTime(2026, 11, 15)).IsOver(today)));
        var done = R("c", new DateTime(2026, 10, 1), new DateTime(2026, 10, 3));
        Assert.Equal((2, false, true), (done.Days(today), done.IsOver(today), done.Done));
    }

    [Fact]
    public void Export_splits_the_three_identifiers_and_adds_days_and_status()
    {
        var path = Path.Combine(_dir, "xuat.csv");
        RepairStore.Export(path, new[] { R("a", new DateTime(2026, 11, 13)) }, new DateTime(2026, 11, 18));
        var lines = File.ReadAllLines(path);
        Assert.StartsWith("STT,Đơn vị,Tên máy,Hãng,Seri máy,MAC vật lý,Seri ổ cứng,", lines[0].TrimStart('﻿'));
        Assert.Equal("1,KeToan,PTH-KT-01,,ADF4122,FC-9D-05-25-A9-CB,ASDFKJ232KJ4,\"Không lên nguồn, thay bộ nguồn\",nv01,Nguyễn Văn An,0912 345 678,,13/11/2026,,,5,Đang sửa", lines[1]);
    }
}
