using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MasterStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_master_" + Guid.NewGuid().ToString("N"));
    public MasterStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>An .xlsx laid out the way Excel saves it: shared strings, the sheet found through the workbook's relationship,
    /// a skipped cell (no Hãng) and a number cell.</summary>
    string ExcelSaved(string name)
    {
        var path = Path.Combine(_dir, name);
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        void Put(string entry, string xml) { using var w = new StreamWriter(zip.CreateEntry(entry).Open()); w.Write(xml); }
        const string m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Put("xl/workbook.xml", $"<workbook xmlns=\"{m}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Máy\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>");
        Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Target=\"worksheets/data.xml\"/></Relationships>");
        Put("xl/sharedStrings.xml", $"<sst xmlns=\"{m}\"><si><t>STT</t></si><si><t>Đơn vị</t></si><si><t>Hãng</t></si><si><t>Thông tin máy tính</t></si>"
            + "<si><t>KeToan</t></si><si><r><t>ADF4122 | </t></r><r><t>FC-9D-05-25-A9-CB</t></r></si><si><t>Dell</t></si></sst>");
        Put("xl/worksheets/data.xml", $"<worksheet xmlns=\"{m}\"><sheetData>"
            + "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c><c r=\"D1\" t=\"s\"><v>3</v></c></row>"
            + "<row r=\"2\"><c r=\"A2\"><v>1</v></c><c r=\"B2\" t=\"s\"><v>4</v></c><c r=\"D2\" t=\"s\"><v>5</v></c></row>"
            + "<row r=\"3\"><c r=\"A3\"><v>2</v></c><c r=\"C3\" t=\"s\"><v>6</v></c><c r=\"D3\" t=\"inlineStr\"><is><t>| | DISK9</t></is></c></row>"
            + "</sheetData></worksheet>");
        return path;
    }

    [Fact]
    public void Import_reads_the_xlsx_template_as_excel_saves_it()
    {
        var back = MasterStore.ReadImport(ExcelSaved("mau-day-du-lieu.xlsx"), out var blank);
        Assert.Equal(0, blank);
        Assert.Equal(2, back.Count);
        Assert.Equal(("KeToan", (string?)null, "ADF4122 | FC-9D-05-25-A9-CB"), (back[0].Unit, back[0].Maker, back[0].Ids));
        Assert.Equal(("", "Dell", "| | DISK9"), (back[1].Unit, back[1].Maker, back[1].Ids));
    }

    [Fact]
    public void Import_refuses_a_file_that_is_neither_csv_nor_xlsx()
    {
        var path = Path.Combine(_dir, "danh-sach.xls");
        File.WriteAllBytes(path, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0, 0, 1, 2, 3 });   // old binary Excel
        var ex = Assert.Throws<Installer.Core.Errors.UserMessageException>(() => MasterStore.ReadImport(path, out _));
        Assert.Contains("không phải file CSV hay Excel .xlsx", ex.Message);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => UnitList.ReadCsv(path));
    }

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
    public void Maker_round_trips_and_old_files_without_it_still_read()
    {
        var path = Path.Combine(_dir, "du-lieu-tong.csv");
        MasterStore.SaveMaster(path, new List<SystemMachine> { new("KeToan", "PC1", "SER1", "Dell") });
        Assert.StartsWith("STT,Đơn vị,Tên máy,Hãng,Thông tin máy tính", File.ReadAllLines(path)[0].TrimStart('\uFEFF'));
        Assert.Equal("Dell", Assert.Single(MasterStore.Read(path)).Maker);
        File.WriteAllText(path, "STT,Đơn vị,Tên máy,Thông tin máy tính\r\n1,KeToan,PC1,SER1\r\n");
        Assert.Equal(("SER1", null), (Assert.Single(MasterStore.Read(path)).Ids, MasterStore.Read(path)[0].Maker));
    }

    [Fact]
    public void Ignored_machines_hide_only_scans_made_before_they_were_dropped()
    {
        var path = Path.Combine(_dir, MasterStore.IgnoredFileName);
        var t = new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
        MasterStore.AppendIgnored(path, new[] { "SER1 | 11-22-33-44-55-66 |" }, t);
        var ignored = MasterStore.ReadIgnored(path);
        Assert.True(MasterStore.IsIgnored(ignored, "SER1", t.AddHours(-1)));
        Assert.False(MasterStore.IsIgnored(ignored, "SER1", t.AddHours(1)));   // scanned again afterwards: back in the queue
        Assert.False(MasterStore.IsIgnored(ignored, "SER9", t.AddHours(-1)));
    }

    [Fact]
    public void Pending_queue_adds_replaces_the_same_machine_and_removes()
    {
        var path = Path.Combine(_dir, MasterStore.PendingFileName);
        var t = new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
        MasterStore.AddPending(path, new[] { new PendingEntry(t, "Sổ sửa chữa", new("KeToan", "PC1", "SER1 | |", "Dell")),
                                             new PendingEntry(t, "Nhập file", new("Phòng mới", null, "SER2 | |")) });
        MasterStore.AddPending(path, new[] { new PendingEntry(t.AddHours(1), "Sổ sửa chữa", new("VanThu", "PC1", "SER1 | |")) });
        var all = MasterStore.ReadPending(path);
        Assert.Equal(new[] { ("Nhập file", "Phòng mới"), ("Sổ sửa chữa", "VanThu") }, all.Select(e => (e.Source, e.Machine.Unit!)));
        Assert.Equal(t.AddHours(1), all[1].At);
        MasterStore.RemovePending(path, new[] { "ser2" });
        Assert.Equal("SER1 | |", Assert.Single(MasterStore.ReadPending(path)).Machine.Ids);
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
    public void Removed_rows_read_back_and_one_restores_over_the_row_that_replaced_it()
    {
        var log = Path.Combine(_dir, "danh-sach-bi-xoa.csv");
        var old = new SystemMachine("KeToan", "PC-7", "S7 | AA-AA-AA-AA-AA-07 | D7", "Dell Vostro 3910");
        var gone = new SystemMachine("HoaBinh", "PC-CU", "Z9 | |");
        MasterStore.AppendRemoved(log, new[] { old, gone });

        var rows = MasterStore.ReadRemoved(log);
        Assert.Equal(new[] { old, gone }, rows.Select(r => r.Machine));
        Assert.All(rows, r => Assert.True(DateTimeOffset.Now - r.At < TimeSpan.FromMinutes(1)));

        var master = new List<SystemMachine> { old with { Unit = "VanThu" }, new("LamThao", "PC-1", "S1 | |") };
        var displaced = MasterStore.Restore(master, old);                 // the approved move was a mistake
        Assert.Equal(("KeToan", "VanThu"), (master[0].Unit, displaced!.Unit));
        Assert.Null(MasterStore.Restore(master, gone));                   // no longer there: added back
        Assert.Equal(3, master.Count);
        Assert.Empty(MasterStore.ReadRemoved(Path.Combine(_dir, "khong-co.csv")));
    }

    [Fact]
    public void A_login_never_writes_the_master_but_queues_what_it_adds()
    {
        var pending = Path.Combine(_dir, MasterStore.PendingFileName);
        var master = new List<SystemMachine> { new(null, null, "SER1 | 11-22-33-44-55-66 | DISK1"), new("KeToan", "PC2", "SER2 | |", "HP") };
        Assert.True(MasterStore.ProposeFromLogin(master, pending, new("VanThu", "PC1", "SER1 | 11:22:33:44:55:66 | DISK1", "Dell")));
        Assert.False(MasterStore.ProposeFromLogin(master, pending, new("VanThu", "PC3", "SER3 | |")));        // unknown: left to the scan
        Assert.False(MasterStore.ProposeFromLogin(master, pending, new("VanThu", "PC2", "SER2 | |", "Lenovo"))); // nothing new (unit/maker kept)
        Assert.False(MasterStore.ProposeFromLogin(master, pending, new("", "PC4", "SER1 | |")));              // no unit: nothing
        Assert.True(MasterStore.ProposeFromLogin(master, pending, new("VanThu", "PC2", "SER2 | AA-BB-CC-DD-EE-FF | DISK2")));

        var q = MasterStore.ReadPending(pending);
        Assert.All(q, e => Assert.Equal("Đăng nhập", e.Source));
        Assert.Equal(("VanThu", "PC1", "Dell"), (q[0].Machine.Unit!, q[0].Machine.Hostname!, q[0].Machine.Maker!));   // row had no unit
        Assert.Equal(("KeToan", "SER2 | AA-BB-CC-DD-EE-FF | DISK2"), (q[1].Machine.Unit!, q[1].Machine.Ids));          // unit kept
    }
}
