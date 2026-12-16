using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Server;
using Installer.Core.Versioning;

namespace Installer.Core.Tests;

public class NoticeTests : IDisposable
{
    readonly string _tmp = Directory.CreateTempSubdirectory("SI_notice_").FullName;
    public void Dispose() => Directory.Delete(_tmp, true);

    static readonly DateOnly D = new(2026, 12, 16);
    static PackageEntry Pkg(string id, string name, string version, bool hidden = false, string? source = null, string key = "k") =>
        new PackageEntry(id, name, version, InstallerType.Msi, "a.msi", "", null, 900, new DetectRule(null, null), new(), new(), new(), "b", "s", key)
        { Hidden = hidden, UpdateSource = source, IconPngB64 = "icon", DocsKeyB64 = "dk" };

    [Fact]
    public void Draft_check_refuses_empty_long_and_reversed()
    {
        Assert.Null(NoticeDraft.Check(new("T", "B", true, D, D, null)));
        Assert.NotNull(NoticeDraft.Check(new(" ", "B", true, D, D, null)));
        Assert.NotNull(NoticeDraft.Check(new(new string('a', 81), "B", true, D, D, null)));
        Assert.NotNull(NoticeDraft.Check(new("T", "", true, D, D, null)));
        Assert.NotNull(NoticeDraft.Check(new("T", new string('a', 501), true, D, D, null)));
        Assert.Equal("Ngày kết thúc trước ngày bắt đầu.", NoticeDraft.Check(new("T", "B", true, D, D.AddDays(-1), null)));
    }

    [Fact]
    public void File_has_the_fixed_shape()
    {
        var n = new Notice("n1", "Tiêu đề", "Nội dung", true, D, new(2026, 12, 20), null, new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(7)), "admin");
        NoticeFile.Write(_tmp, new[] { ("Chrome", "130.0") }, new[] { n });
        var root = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_tmp, NoticeFile.FileName))).RootElement;
        Assert.Equal(new[] { "at", "updates", "notices" }, root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Chrome", root.GetProperty("updates")[0].GetProperty("name").GetString());
        var o = root.GetProperty("notices")[0];
        Assert.Equal(new[] { "id", "title", "body", "important", "to", "sent" }, o.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2026-12-20", o.GetProperty("to").GetString());
        Assert.Equal("2026-12-16", o.GetProperty("sent").GetString());
        Assert.True(o.GetProperty("important").GetBoolean());
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("at").GetString(), out _));
    }

    [Fact]
    public void File_shows_the_local_sent_date_and_mark_names_must_be_plain()
    {
        var sent = new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero);   // 03:00 next day in Vietnam
        NoticeFile.Write(_tmp, new List<(string, string)>(), new[] { new Notice("n1", "T", "B", false, D, D, null, sent, "") });
        var o = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_tmp, NoticeFile.FileName))).RootElement.GetProperty("notices")[0];
        Assert.Equal(sent.ToLocalTime().ToString("yyyy-MM-dd"), o.GetProperty("sent").GetString());
        Assert.Equal(Path.Combine(_tmp, NoticeFile.MarksDir, "n1.doc"), NoticeFile.MarkPath(_tmp, "n1", ".doc"));
        foreach (var bad in new[] { "", "..\\x", "a/b", "a:b", "x*" }) Assert.Null(NoticeFile.MarkPath(_tmp, bad, ".doc"));
    }

    [Fact]
    public void Marks_are_the_doc_file_ids()
    {
        NoticeFile.EnsureMarksDir(Path.Combine(_tmp, "acl"));   // the locked-down folder itself is only checked not to throw (its files could not be cleaned up)
        Directory.CreateDirectory(Path.Combine(_tmp, NoticeFile.MarksDir));
        File.WriteAllText(Path.Combine(_tmp, NoticeFile.MarksDir, "n1.doc"), "");
        File.WriteAllText(Path.Combine(_tmp, NoticeFile.MarksDir, "x.txt"), "");
        Assert.Equal(new[] { "n1" }, NoticeFile.ReadMarks(_tmp));
        Assert.Empty(NoticeFile.ReadMarks(Path.Combine(_tmp, "none")));
    }

    [Fact]
    public void Outdated_keeps_newest_older_only_and_skips_hidden_and_pinned()
    {
        var pkgs = new[]
        {
            Pkg("a", "Zalo", "2.0"), Pkg("a", "Zalo", "3.0"), Pkg("b", "Chrome", "2.0"), Pkg("c", "Ẩn", "2.0", hidden: true),
            Pkg("d", "Ghim", "2.0", source: "pinned"), Pkg("e", "Ngoài", "2.0", source: "external"), Pkg("f", "Chưa cài", "1.0"),
        };
        IReadOnlyList<InstalledApp> Find(PackageEntry p) => p.Id == "f" ? new List<InstalledApp>() : new List<InstalledApp> { new(p.Name, "1.0", "K" + p.Id, true, false) };
        Assert.Equal(new[] { ("Chrome", "2.0"), ("Zalo", "3.0") }, Outdated.List(pkgs, Find));
    }

    [Fact]
    public void Background_settings_keep_packages_without_keys()
    {
        var vault = Guid.NewGuid(); var mk = new byte[32]; Random.Shared.NextBytes(mk);
        var s = new BackgroundSettings(vault, mk, _tmp);
        Assert.Empty(s.Packages());
        s.Save(Catalog.Empty() with { Packages = new() { Pkg("a", "Zalo", "2.0", key: "SECRET-KEY-VALUE") } });
        var p = Assert.Single(s.Packages());
        Assert.Equal("Zalo", p.Name);
        Assert.Equal("", p.KeyB64);
        Assert.Null(p.DocsKeyB64);
        Assert.Null(p.IconPngB64);
        Assert.Equal(("", "", "", null, null, null), (p.InstallerFile, p.BlobFile, p.Sha256, p.TargetDir, p.PreScript, p.Data));
        Assert.Empty(p.PostActions);
        var plain = Encoding.UTF8.GetString(PackageCrypto.DecryptBytes(File.ReadAllBytes(Directory.GetFiles(_tmp, "background-*.enc")[0]), mk));
        Assert.DoesNotContain("SECRET-KEY-VALUE", plain);
        Assert.NotNull(s.Load());
    }
}
