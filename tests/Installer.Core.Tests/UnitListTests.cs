using System.Text;
using Installer.Core.Scanning;

namespace Installer.Core.Tests;

public class UnitListTests
{
    static readonly string[] Units = { "KeToan", "LamThao", "VanThu" };

    [Theory]
    [InlineData("ketoan", "KeToan")]
    [InlineData("Lâm Thao", "LamThao")]
    [InlineData("TaiChinh", null)]
    [InlineData("", null)]
    public void Match_ignores_case_and_accents(string typed, string? expected) => Assert.Equal(expected, UnitList.Match(Units, typed));

    [Fact]
    public void Suggest_finds_typos_and_parts()
    {
        Assert.Equal(new[] { "LamThao" }, UnitList.Suggest(Units, "LamThau"));
        Assert.Equal(new[] { "VanThu" }, UnitList.Suggest(Units, "Thu"));
        Assert.Empty(UnitList.Suggest(Units, "XyzAbc"));
        Assert.Empty(UnitList.Suggest(null, "KeToan"));
    }

    [Fact]
    public void Csv_round_trip_skips_blank_and_duplicate_units()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI_units_" + Guid.NewGuid().ToString("N"), "Dự án 1");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "dv.csv");
            File.WriteAllText(path, "STT,Đơn vị\r\n1,Kế toán\r\n2,\r\n3,KETOAN\r\n4,Văn thư\r\n", new UTF8Encoding(true));
            var read = UnitList.ReadCsv(path);
            Assert.Equal(new[] { "KeToan", "VanThu" }, read);
            UnitList.ExportCsv(path, read);
            Assert.Equal(read, UnitList.ReadCsv(path));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // like a file open in Excel
                Assert.Contains("đang mở ở chương trình khác", Assert.Throws<Installer.Core.Errors.UserMessageException>(() => UnitList.ReadCsv(path)).Message);
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }
}
