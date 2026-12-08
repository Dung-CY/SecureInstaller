using System.IO.Compression;
using System.Text.Json;
using Installer.Core.Errors;
using Installer.Core.Model;
using Installer.Core.Updates;

namespace Installer.Core.Tests.Updates;

public class UpdateBundleTests : IDisposable
{
    readonly string _d = Path.Combine(Path.GetTempPath(), "Dự án 1 " + Guid.NewGuid().ToString("N"));
    public UpdateBundleTests() => Directory.CreateDirectory(_d);
    public void Dispose() { try { Directory.Delete(_d, true); } catch { } }

    static UpdateItem Item(string name, string file) =>
        new("k-" + file, "winget:X.Y", name, "Pub", "1.2.3", file, "AB", "CN=Pub", false, "exe", null, null, "1.2");

    (UpdateItem, string) Make(string name, string file, byte[] bytes)
    {
        var p = Path.Combine(_d, "src-" + file); File.WriteAllBytes(p, bytes); return (Item(name, file), p);
    }

    [Fact]
    public void Write_then_Read_round_trips_items_and_bytes()
    {
        var a = Make("Bộ gõ", "bo go.exe", [1, 2, 3]); var b = Make("B", "b.msi", [9, 8]);
        var now = new DateTimeOffset(2026, 12, 8, 9, 5, 0, TimeSpan.FromHours(7));
        var zip = UpdateBundle.Write(Path.Combine(_d, "out"), now, [a, b]);
        Assert.EndsWith("CapNhat-20261208-0905.zip", zip);
        var m = UpdateBundle.Read(zip, Path.Combine(_d, "x"));
        Assert.Equal(1, m.Format);
        Assert.Equal([a.Item1, b.Item1], m.Items);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_d, "x", "bo go.exe")));
        Assert.Equal([9, 8], File.ReadAllBytes(Path.Combine(_d, "x", "b.msi")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_d, "out"), "*.tmp"));
    }

    [Fact]
    public void Write_never_overwrites_an_existing_zip()
    {
        var a = Make("A", "a.exe", [1]); var now = DateTimeOffset.Now;
        var p1 = UpdateBundle.Write(Path.Combine(_d, "out"), now, [a]);
        var p2 = UpdateBundle.Write(Path.Combine(_d, "out"), now, [a]);
        Assert.NotEqual(p1, p2); Assert.EndsWith("-2.zip", p2); Assert.True(File.Exists(p1));
    }

    string Raw(string name, string? manifest, params string[] entries)
    {
        var p = Path.Combine(_d, name);
        using var z = ZipFile.Open(p, ZipArchiveMode.Create);
        if (manifest != null) { using var w = new StreamWriter(z.CreateEntry("capnhat.json").Open()); w.Write(manifest); }
        foreach (var e in entries) { using var s = z.CreateEntry(e).Open(); s.WriteByte(7); }
        return p;
    }

    static string Manifest(string file, int format = 1) => JsonSerializer.Serialize(
        new UpdateManifest(format, DateTimeOffset.Now, [Item("A", file)]), Json.Options);

    [Fact]
    public void Read_refuses_a_non_bundle_and_a_traversing_file_name()
    {
        var bad = new[]
        {
            Raw("plain.zip", null, "files/a.exe"),
            Raw("trav.zip", Manifest("..\\x.exe"), "files/..\\x.exe"),
            Raw("fmt.zip", Manifest("a.exe", 2), "files/a.exe"),
            Raw("miss.zip", Manifest("a.exe")),
            Raw("json.zip", "{not json"),
        };
        foreach (var z in bad)
            Assert.Equal(Strings.ImportNotBundle, Assert.Throws<UserMessageException>(() => UpdateBundle.Read(z, Path.Combine(_d, "y"))).Message);
        var notZip = Path.Combine(_d, "n.zip"); File.WriteAllText(notZip, "hello");
        Assert.Throws<UserMessageException>(() => UpdateBundle.Read(notZip, Path.Combine(_d, "y")));
    }

    [Fact]
    public void Unlisted_entries_are_not_extracted()
    {
        var z = Raw("extra.zip", Manifest("a.exe"), "files/a.exe", "files/evil.exe");
        UpdateBundle.Read(z, Path.Combine(_d, "z"));
        Assert.True(File.Exists(Path.Combine(_d, "z", "a.exe")));
        Assert.False(File.Exists(Path.Combine(_d, "z", "evil.exe")));
    }
}
