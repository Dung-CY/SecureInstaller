using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

public class DataCopierTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_data Dự án " + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Src(params string[] files)
    {
        var src = Path.Combine(_root, "DuLieu", "qlvbdh");
        foreach (var rel in files)
        {
            var p = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, rel);
        }
        return src;
    }

    string Target => Path.Combine(_root, "Cài đặt", "QLVBDH");
    string[] Copied() => Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Target, f)).OrderBy(x => x).ToArray();

    [Fact]
    public void Picks_the_units_file_under_a_common_name_and_copies_only_listed_files()
    {
        var src = Src("LamThao.txt", "HoaBinh.txt", "ThanhBa.txt", "huongdan.pdf", "khong-liet-ke.ini");
        var d = new DataCopy(Target, new() { "{DonVi}.txt => config.txt", "huongdan.pdf => huongdan.pdf" });

        var r = DataCopier.Copy(src, d, "LamThao");

        Assert.Equal((2, 0), (r.Copied, r.Missing.Count));
        Assert.Equal(new[] { "config.txt", "huongdan.pdf" }, Copied());
        Assert.Equal("LamThao.txt", File.ReadAllText(Path.Combine(Target, "config.txt")));
    }

    [Fact]
    public void Unit_name_without_extension_takes_the_units_file_whatever_its_extension_under_any_name()
    {
        var src = Src("LamThao.cfg", "HoaBinh.dat", "ThanhBa.lic");
        var d = new DataCopy(Target, new() { "{DonVi} => QLVB_DONVI" });

        Assert.Equal(1, DataCopier.Copy(src, d, "lamthao").Copied);   // unit case does not matter on Windows
        Assert.Equal(new[] { "QLVB_DONVI" }, Copied());               // the name the admin chose, no extension
        Assert.Equal("LamThao.cfg", File.ReadAllText(Path.Combine(Target, "QLVB_DONVI")));

        Assert.Equal(new[] { "VanThu" }, DataCopier.Copy(src, d, "VanThu").Missing);
        Src("LamThao.bak");
        Assert.Contains("Có 2 file trùng tên LamThao", Assert.Throws<InvalidDataException>(() => DataCopier.Copy(src, d, "LamThao")).Message);
    }

    [Fact]
    public void An_extension_written_after_the_unit_is_ignored()
    {
        var src = Src("LamThao.cfg");
        Assert.Equal(1, DataCopier.Copy(src, new DataCopy(Target, new() { "{DonVi}.txt => config.txt" }), "LamThao").Copied);
        Assert.Equal("LamThao.cfg", File.ReadAllText(Path.Combine(Target, "config.txt")));
    }

    [Fact]
    public void A_unit_without_its_file_is_reported_not_copied()
    {
        var src = Src("HoaBinh.txt");
        var r = DataCopier.Copy(src, new DataCopy(Target, new() { "{DonVi} => config.txt" }), "LamThao");
        Assert.Equal(0, r.Copied);
        Assert.Equal(new[] { "LamThao" }, r.Missing);
        Assert.False(Directory.Exists(Target));
    }

    [Theory]
    [InlineData("a.txt => ../thoat.txt")]
    [InlineData("a.txt => C:\\Windows\\x.txt")]
    [InlineData("../a.txt")]
    [InlineData("=> b.txt")]
    public void Bad_lines_are_rejected(string line) =>
        Assert.NotNull(DataCopier.Validate(new DataCopy(@"C:\App", new() { line })));

    [Fact]
    public void An_empty_list_is_rejected() =>
        Assert.Equal("Nhập ít nhất một file cần chép", DataCopier.Validate(new DataCopy(@"C:\App", new() { " " })));

    [Fact]
    public void A_unit_that_would_climb_out_is_refused()
    {
        var src = Src("a.txt");
        Assert.Throws<InvalidDataException>(() => DataCopier.Copy(src, new DataCopy(Target, new() { "a.txt => {DonVi}/a.txt" }), ".."));
        Assert.False(File.Exists(Path.Combine(_root, "Cài đặt", "a.txt")));
    }

    [Fact]
    public void Overwrites_a_read_only_file_of_the_same_name_already_in_the_target()
    {
        var src = Src("LamThao.cfg");
        Directory.CreateDirectory(Target);
        var old = Path.Combine(Target, "config.ini");
        File.WriteAllText(old, "mac dinh");
        File.SetAttributes(old, FileAttributes.ReadOnly);

        Assert.Equal(1, DataCopier.Copy(src, new DataCopy(Target, new() { "{DonVi} => config.ini" }), "LamThao").Copied);
        Assert.Equal("LamThao.cfg", File.ReadAllText(old));
    }

    [Fact]
    public void A_missing_data_folder_is_reported_by_its_path()
    {
        var missing = Path.Combine(_root, "DuLieu", "chua-tao");
        var ex = Assert.Throws<InvalidDataException>(() => DataCopier.Copy(missing, new DataCopy(Target, new() { "{DonVi} => a" }), "LamThao"));
        Assert.Contains(missing, ex.Message);
    }

    [Fact]
    public void A_bare_line_is_the_name_after_copying_the_units_own_file()
    {
        var src = Src("AnNghia.ini", "LamThao.ini", "AnNghia.xml", "LamThao.xml");
        var r = DataCopier.Copy(src, new DataCopy(Target, new() { "config.ini", "danhmuc.xml" }), "AnNghia");
        Assert.Equal((2, 0), (r.Copied, r.Missing.Count));
        Assert.Equal(new[] { "config.ini", "danhmuc.xml" }, Copied());
        Assert.Equal("AnNghia.ini", File.ReadAllText(Path.Combine(Target, "config.ini")));   // several files of the unit: the one with the same extension
        Assert.Equal("AnNghia.xml", File.ReadAllText(Path.Combine(Target, "danhmuc.xml")));
        Assert.Equal(new[] { "VanThu" }, DataCopier.Copy(src, new DataCopy(Target, new() { "config.ini" }), "VanThu").Missing);
    }

    [Fact]
    public void A_star_copies_every_file_as_it_is_whatever_the_unit_overwriting()
    {
        var src = Src("plugin.dll", "Mẫu biểu.docx", @"cau hinh\app.ini");
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "plugin.dll"), "cu");
        File.SetAttributes(Path.Combine(Target, "plugin.dll"), FileAttributes.ReadOnly);

        var r = DataCopier.Copy(src, new DataCopy(Target, new() { "*" }), null);   // no unit needed

        Assert.Equal((3, 0), (r.Copied, r.Missing.Count));
        Assert.Equal(new[] { @"cau hinh\app.ini", "Mẫu biểu.docx", "plugin.dll" }, Copied());
        Assert.Equal("plugin.dll", File.ReadAllText(Path.Combine(Target, "plugin.dll")));   // replaced, never skipped
        Assert.Null(DataCopier.Validate(new DataCopy(Target, new() { "*" })));
    }
}
