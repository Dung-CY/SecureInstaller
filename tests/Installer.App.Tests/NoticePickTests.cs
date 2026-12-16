using System;
using System.IO;
using System.Collections.Generic;
using Installer.Core.Notices;
using Installer.Notifier;

namespace Installer.App.Tests;

public class NoticePickTests
{
    static readonly DateTime Today = new(2026, 12, 16);

    static string Json(string updates, params string[] notices) =>
        "{\"at\":\"x\",\"updates\":[" + updates + "],\"notices\":[" + string.Join(",", notices) + "]}";

    static string N(string id, bool important, string to = "2026-12-20", string sent = "2026-12-15") =>
        "{\"id\":\"" + id + "\",\"title\":\"T" + id + "\",\"body\":\"B" + id + "\",\"important\":" + (important ? "true" : "false") + ",\"to\":\"" + to + "\",\"sent\":\"" + sent + "\"}";

    const string Up = "{\"name\":\"A\",\"version\":\"1\"}";

    static Pick? Choose(string json, Func<string, bool>? read = null, Func<string, bool>? shown = null, DateTime? last = null) =>
        NoticePick.Choose(json, read ?? (_ => false), shown ?? (_ => false), Today, last);

    [Fact]
    public void Important_before_normal_before_updates()
    {
        var json = Json(Up, N("n1", false, sent: "2026-12-16"), N("i1", true, sent: "2026-12-10"), N("i2", true, sent: "2026-12-14"));
        var p = Choose(json)!;
        Assert.Equal(Kind.Important, p.Kind); Assert.Equal("i2", p.NoticeId);
        Assert.Equal("Thông báo từ quản trị · Quan trọng", p.Label);
        p = Choose(json, id => id.StartsWith("i"))!;
        Assert.Equal(Kind.Normal, p.Kind); Assert.Equal("n1", p.NoticeId); Assert.Equal("Tn1", p.Title); Assert.Equal("Bn1", p.Body);
        Assert.Equal("Thông báo từ quản trị · Thường", p.Label);
        p = Choose(Json(Up), null)!;
        Assert.Equal(Kind.Updates, p.Kind); Assert.Null(p.NoticeId); Assert.Equal("Phần mềm", p.Label);
        Assert.Equal("1 phần mềm cần cập nhật", p.Title);
        Assert.Equal("A. Bấm để mở SecureInstaller và cập nhật.", p.Body);
    }

    [Fact]
    public void Read_important_and_shown_normal_are_skipped()
    {
        var json = Json("", N("i1", true), N("n1", false));
        Assert.Null(Choose(json, id => id == "i1", id => id == "n1"));
        Assert.Equal("n1", Choose(json, id => id == "i1")!.NoticeId);
    }

    [Fact]
    public void Updates_once_a_day()
    {
        var json = Json(Up);
        Assert.Null(Choose(json, last: Today));
        Assert.NotNull(Choose(json, last: Today.AddDays(-1)));
        Assert.Null(Choose(Json(""), last: null));
    }

    [Fact]
    public void Expired_notice_is_dropped()
    {
        Assert.Null(Choose(Json("", N("i1", true, to: "2026-12-15"))));
        Assert.NotNull(Choose(Json("", N("i1", true, to: "2026-12-16"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{\"at\":")]
    [InlineData("nonsense")]
    public void Garbage_or_empty_json_gives_null(string json) => Assert.Null(Choose(json));

    [Fact]
    public void Names_text_lists_three_then_rest()
    {
        Assert.Equal("A, B, C và 2 phần mềm khác", NoticePick.Names(new[] { "A", "B", "C", "D", "E" }));
        Assert.Equal("A, B, C", NoticePick.Names(new[] { "A", "B", "C" }));
    }

    [Fact]
    public void Reads_what_NoticeFile_writes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tb-" + Guid.NewGuid().ToString("N"));
        try
        {
            var n = new Notice("abc", "Cập nhật Kaspersky", "Nội dung", true, DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today).AddDays(3), null, new DateTimeOffset(Today), "admin");
            NoticeFile.Write(dir, new List<(string, string)> { ("Google Chrome", "1") }, new List<Notice> { n });
            var p = NoticePick.Choose(File.ReadAllText(Path.Combine(dir, NoticeFile.FileName)), _ => false, _ => false, Today, null)!;
            Assert.Equal("abc", p.NoticeId); Assert.Equal("Cập nhật Kaspersky", p.Title);
            Assert.Equal(NoticePick.FileName, NoticeFile.FileName); Assert.Equal(NoticePick.MarksDir, NoticeFile.MarksDir);
            Assert.Equal(NoticePick.ReadExt, NoticeFile.ReadExt); Assert.Equal(NoticePick.ShownExt, NoticeFile.ShownExt);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
