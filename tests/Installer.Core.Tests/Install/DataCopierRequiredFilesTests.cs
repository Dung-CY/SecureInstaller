using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

public class DataCopierRequiredFilesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_req Dự án " + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Src(params string[] files)
    {
        var src = Path.Combine(_root, "DuLieu", "x");
        foreach (var rel in files)
        {
            var p = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, rel);
        }
        return src;
    }

    DataCopy D(params string[] lines) => new(Path.Combine(_root, "đích"), lines.ToList());

    [Fact]
    public void Unit_line_returns_only_the_units_file_and_fixed_line_its_file()
    {
        var src = Src("LamThao.ini", "UBND.ini", "sub/huongdan.pdf");
        Assert.Equal(new[] { "LamThao.ini", @"sub\huongdan.pdf" },
            DataCopier.RequiredFiles(src, D("{DonVi} => cfg.ini", "sub/huongdan.pdf => h.pdf"), "LamThao"));
    }

    [Fact]
    public void Star_returns_every_file_with_subfolders_and_missing_files_are_left_out()
    {
        var src = Src("a.txt", "s/b.txt");
        Assert.Equal(new[] { "a.txt", @"s\b.txt" }, DataCopier.RequiredFiles(src, D("*"), null).OrderBy(x => x).ToArray());
        Assert.Empty(DataCopier.RequiredFiles(src, D("khong-co.txt => k.txt"), "LamThao"));
    }

    [Fact]
    public void Throws_like_Copy()
    {
        var src = Src("a.txt");
        Assert.Throws<InvalidDataException>(() => DataCopier.RequiredFiles(src, D("..\\a => b"), null));
        Assert.Throws<InvalidDataException>(() => DataCopier.RequiredFiles(Path.Combine(_root, "none"), D("*"), null));
        var two = Src("U.ini", "U.xml");
        Assert.Throws<InvalidDataException>(() => DataCopier.RequiredFiles(two, D("{DonVi} => c.cfg"), "U"));
    }
}
