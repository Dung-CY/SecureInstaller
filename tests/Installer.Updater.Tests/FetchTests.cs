using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Installer.Core.Platform;
using Installer.Updater.Watch;
using Installer.Updater.Winget;

namespace Installer.Updater.Tests;

public class FetchTests
{
    // A real Authenticode-signed file standing in for an installer; it is only read, never run.
    static readonly byte[] Signed = File.ReadAllBytes(typeof(object).Assembly.Location);
    static readonly string SignedBy = Authenticode.Read(typeof(object).Assembly.Location)!.Name;
    const string Vendor = "https://vendor.example/download/setup.exe";

    static WatchItem Item(string source, string? signer, bool unsigned = false) =>
        new("k1", source, "Phần mềm A", signer, unsigned, null, null, null, null, null, null, null);

    /// <summary>A winget index whose only package lists version 1.0, its x64 exe at <see cref="Vendor"/> with SHA <paramref name="sha"/>.</summary>
    static async Task<(Fetcher Fetcher, FakeHandler Handler, string Dir)> Winget(string sha, Func<HttpRequestMessage, HttpResponseMessage?> vendor,
        string type = "exe")
    {
        var manifest = Encoding.UTF8.GetBytes($"""
            PackageIdentifier: Acme.App
            PackageVersion: 1.0
            Publisher: Acme
            Installers:
            - Architecture: x64
              InstallerType: {type}
              InstallerUrl: {Vendor}
              InstallerSha256: {sha}
            """);
        var msix = Fixtures.Msix(("Acme.App", "Acme App", "acme", "1.0", "acme", "acmeapp", Convert.FromHexString("C0FFEE00")));
        var data = Fixtures.VersionData(("1.0", "manifests/a/1.0.yaml", Fixtures.Sha(manifest)));
        var h = new FakeHandler(r => r.RequestUri!.ToString() switch
        {
            Fixtures.Cdn + "source2.msix" => Fixtures.Bytes(msix),
            Fixtures.Cdn + "packages/Acme.App/c0ffee00/versionData.mszyml" => Fixtures.Bytes(data),
            Fixtures.Cdn + "manifests/a/1.0.yaml" => Fixtures.Bytes(manifest),
            _ => vendor(r) ?? new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var http = new HttpClient(h);
        var dir = Fixtures.NewDir();
        var index = await WingetIndex.LoadAsync(http, Path.Combine(dir, "cache"), default);
        return (new Fetcher(http, Path.Combine(dir, "tai-ve"), index), h, dir);
    }

    [Fact]
    public async Task Drifted_hash_with_right_signer_is_taken_with_the_file_version()
    {
        var (f, _, _) = await Winget(new string('a', 64), r => Fixtures.Bytes(Signed));
        var res = await f.FetchAsync(Item("winget:Acme.App", SignedBy), default);

        Assert.Null(res.Problem);
        var fileVersion = InstallerInfoReader.Read(res.FilePath!).Version!;
        Assert.Equal(fileVersion, res.Item!.Version);
        Assert.NotEqual("1.0", res.Item.Version);
        Assert.Equal(Fixtures.Sha(Signed), res.Item.Sha256);
        Assert.Equal(("winget:Acme.App", "setup.exe", SignedBy, false), (res.Item.Source, res.Item.File, res.Item.Signer, res.Item.Unsigned));
        Assert.Equal((fileVersion, Fixtures.Sha(Signed), res.FilePath), (res.Updated.LastVersion, res.Updated.LastSha256, res.Updated.LastFile));
    }

    [Fact]
    public async Task Matching_winget_hash_keeps_the_winget_version()
    {
        var (f, _, _) = await Winget(Fixtures.Sha(Signed).ToUpperInvariant(), r => Fixtures.Bytes(Signed));
        var res = await f.FetchAsync(Item("winget:Acme.App", SignedBy), default);
        Assert.Null(res.Problem);
        Assert.Equal(("1.0", "Acme"), (res.Item!.Version, res.Item.Publisher));
    }

    [Fact]
    public async Task A_portable_installer_is_exported_as_kind_portable()
    {
        var (f, _, _) = await Winget(Fixtures.Sha(Signed), r => Fixtures.Bytes(Signed), "portable");
        var res = await f.FetchAsync(Item("winget:Acme.App", SignedBy), default);
        Assert.Null(res.Problem);
        Assert.Equal("Portable", res.Item!.Kind);
    }

    [Fact]
    public async Task Drifted_hash_on_an_unsigned_item_is_refused()
    {
        var (f, _, _) = await Winget(new string('a', 64), r => Fixtures.Bytes(Signed));
        var res = await f.FetchAsync(Item("winget:Acme.App", null, unsigned: true), default);
        Assert.Null(res.Item);
        Assert.Contains("setup.exe", res.Problem);
        Assert.Contains("SHA-256", res.Problem);
    }

    [Fact]
    public async Task Wrong_signer_is_refused_and_named()
    {
        var (f, _, dir) = await Winget(Fixtures.Sha(Signed), r => Fixtures.Bytes(Signed));
        var res = await f.FetchAsync(Item("winget:Acme.App", "CN=Hãng Khác, O=Hãng Khác"), default);
        Assert.Null(res.Item);
        Assert.Contains("setup.exe", res.Problem);
        Assert.Contains("CN=Hãng Khác, O=Hãng Khác", res.Problem);
        Assert.Empty(Directory.GetFiles(Path.Combine(dir, "tai-ve"), "setup.exe", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Unsigned_file_for_a_signed_item_is_refused()
    {
        var h = new FakeHandler(_ => Fixtures.Bytes(new byte[] { (byte)'M', (byte)'Z', 1, 2, 3 }));
        var f = new Fetcher(new HttpClient(h), Fixtures.NewDir());
        var res = await f.FetchAsync(Item("url:" + Vendor, SignedBy), default);
        Assert.Null(res.Item);
        Assert.Contains("setup.exe", res.Problem);
        Assert.Contains("không có chữ ký", res.Problem);
    }

    static byte[] Zip(params (string Name, byte[] Body)[] entries)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, body) in entries)
                using (var s = z.CreateEntry(name).Open()) s.Write(body);
        return ms.ToArray();
    }

    [Fact]
    public async Task Zip_entry_outside_or_missing_is_refused()
    {
        var zip = Zip(("bin/setup.exe", Signed), ("../evil.exe", Signed));
        var h = new FakeHandler(_ => Fixtures.Bytes(zip));
        var dir = Fixtures.NewDir();
        var f = new Fetcher(new HttpClient(h), Path.Combine(dir, "tai-ve"));
        const string link = "https://vendor.example/goi.zip";

        var outside = await f.FetchAsync(Item("url:" + link + "#../evil.exe", SignedBy), default);
        Assert.Null(outside.Item);
        Assert.Contains("goi.zip", outside.Problem);
        Assert.Contains("../evil.exe", outside.Problem);
        Assert.False(File.Exists(Path.Combine(dir, "evil.exe")));

        var missing = await f.FetchAsync(Item("url:" + link + "#bin/setup2.exe", SignedBy), default);
        Assert.Null(missing.Item);
        Assert.Contains("goi.zip", missing.Problem);
        Assert.Contains("bin/setup2.exe", missing.Problem);

        var ok = await f.FetchAsync(Item("url:" + link + "#bin\\setup.exe", SignedBy), default);
        Assert.Null(ok.Problem);
        Assert.Equal(("setup.exe", Fixtures.Sha(Signed)), (ok.Item!.File, ok.Item.Sha256));
        Assert.Equal(Signed, File.ReadAllBytes(ok.FilePath!));
    }

    /// <summary>Sends <paramref name="cut"/> bytes then drops the stream.</summary>
    sealed class Dropping(byte[] body, int cut) : Stream
    {
        int pos;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (pos >= cut) throw new IOException("mất mạng");
            var n = Math.Min(count, cut - pos);
            Array.Copy(body, pos, buffer, offset, n);
            pos += n;
            return n;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => pos; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    const int Cut = 100_000;

    static HttpResponseMessage Full(string etag, Stream? body = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = body is null ? new ByteArrayContent(Signed) : new StreamContent(body) };
        r.Headers.ETag = new EntityTagHeaderValue(etag);
        return r;
    }

    static HttpResponseMessage Partial(int from, string etag)
    {
        var rest = new ByteArrayContent(Signed[from..]);
        rest.Headers.ContentRange = new ContentRangeHeaderValue(from, Signed.Length - 1, Signed.Length);
        var r = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = rest };
        r.Headers.ETag = new EntityTagHeaderValue(etag);
        return r;
    }

    /// <summary>A first fetch whose stream drops after <see cref="Cut"/> bytes of a file tagged "e1".</summary>
    static async Task<(Fetcher, FakeHandler, WatchItem)> Interrupted()
    {
        var h = new FakeHandler(_ => Full("\"e1\"", new Dropping(Signed, Cut)));
        var f = new Fetcher(new HttpClient(h), Fixtures.NewDir());
        var w = Item("url:" + Vendor, SignedBy);
        var first = await f.FetchAsync(w, default);
        Assert.Null(first.Item);
        Assert.Contains("setup.exe", first.Problem);
        return (f, h, w);
    }

    [Fact]
    public async Task Resume_answered_at_the_wrong_byte_starts_again()
    {
        var (f, h, w) = await Interrupted();
        h.Answer = r => r.Headers.Range is null ? Full("\"e1\"") : Partial(Cut + 5, "\"e1\"");
        var res = await f.FetchAsync(w, default);
        Assert.Null(res.Problem);
        Assert.Equal(Signed, File.ReadAllBytes(res.FilePath!));
        Assert.Null(h.Requests[^1].Headers.Range);
    }

    [Fact]
    public async Task Resume_of_a_changed_file_starts_again()
    {
        var (f, h, w) = await Interrupted();
        h.Answer = r => r.Headers.Range is null ? Full("\"e2\"") : Partial(Cut, "\"e2\"");   // a server ignoring If-Range
        var res = await f.FetchAsync(w, default);
        Assert.Null(res.Problem);
        Assert.Equal(Signed, File.ReadAllBytes(res.FilePath!));
        Assert.Equal("\"e2\"", res.Updated.ETag);
        Assert.Null(h.Requests[^1].Headers.Range);   // the old bytes were not kept
    }

    [Fact]
    public async Task Drifted_hash_on_a_first_fetch_is_refused()
    {
        var (f, _, _) = await Winget(new string('a', 64), r => Fixtures.Bytes(Signed));
        var res = await f.FetchAsync(Item("winget:Acme.App", null), default);
        Assert.Null(res.Item);
        Assert.Contains("SHA-256", res.Problem);

        // the add dialog shows the signer and keeps nothing unless the admin confirms it
        res = await f.FetchAsync(Item("winget:Acme.App", null), default, confirming: true);
        Assert.Null(res.Problem);
        Assert.Equal("1.0", res.DriftFrom);
        Assert.Equal((SignedBy, false), (res.Item!.Signer, res.Item.Unsigned));
        Assert.Equal(((string?)null, false), (res.Updated.Signer, res.Updated.Unsigned));
        res = await f.FetchAsync(Item("winget:Acme.App", null, unsigned: true), default, confirming: true);
        Assert.Contains("SHA-256", res.Problem);
    }

    [Fact]
    public async Task First_fetch_reports_the_signer_but_leaves_the_trust_state()
    {
        var unsignedExe = File.ReadAllBytes(typeof(FetchTests).Assembly.Location);   // the test dll: no signature, has a version
        var h = new FakeHandler(_ => Fixtures.Bytes(unsignedExe));
        var f = new Fetcher(new HttpClient(h), Fixtures.NewDir());
        var res = await f.FetchAsync(Item("url:" + Vendor, null), default);
        Assert.Null(res.Problem);
        Assert.Equal((true, (string?)null), (res.Item!.Unsigned, res.Item.Signer));
        Assert.Equal((false, (string?)null), (res.Updated.Unsigned, res.Updated.Signer));

        h.Answer = _ => Fixtures.Bytes(Signed);
        res = await f.FetchAsync(Item("url:" + Vendor, null, unsigned: true), default);
        Assert.Null(res.Problem);
        Assert.Equal((false, SignedBy), (res.Item!.Unsigned, res.Item.Signer));
        Assert.Equal((true, (string?)null), (res.Updated.Unsigned, res.Updated.Signer));
    }

    [Fact]
    public async Task Interrupted_download_resumes_with_range()
    {
        var (f, h, w) = await Interrupted();
        h.Answer = r =>
        {
            Assert.Equal(new RangeItemHeaderValue(Cut, null), r.Headers.Range!.Ranges.Single());
            Assert.Equal("\"e1\"", r.Headers.GetValues("If-Range").Single());
            return Partial(Cut, "\"e1\"");
        };
        var second = await f.FetchAsync(w, default);
        Assert.Null(second.Problem);
        Assert.Equal(Fixtures.Sha(Signed), second.Item!.Sha256);
        Assert.Equal(InstallerInfoReader.Read(second.FilePath!).Version, second.Item.Version);
        Assert.Equal(("\"e1\"", (long?)Signed.Length), (second.Updated.ETag, second.Updated.Length));
    }

    [Fact]
    public async Task A_refused_download_keeps_the_earlier_good_file()
    {
        var h = new FakeHandler(_ => Fixtures.Bytes(Signed));
        var f = new Fetcher(new HttpClient(h), Fixtures.NewDir());
        var first = await f.FetchAsync(Item("url:" + Vendor, SignedBy), default);
        Assert.Null(first.Problem);

        h.Answer = _ => Fixtures.Bytes(new byte[] { (byte)'M', (byte)'Z', 9, 9, 9 });   // same name, no signature
        var res = await f.FetchAsync(first.Updated, default);
        Assert.Contains("không có chữ ký", res.Problem);
        Assert.Equal(Signed, File.ReadAllBytes(first.Updated.LastFile!));
    }

    [Fact]
    public async Task A_failed_download_is_named_in_Vietnamese_with_the_detail_kept()
    {
        var f = new Fetcher(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), Fixtures.NewDir());
        var res = await f.FetchAsync(Item("url:" + Vendor, SignedBy), default);
        Assert.Equal("Không tải được setup.exe: máy chủ hãng trả về lỗi 404", res.Problem);
        Assert.Contains("404", res.Detail);
    }

    [Fact]
    public async Task A_deleted_file_is_downloaded_again_even_when_unchanged()
    {
        var f = new Fetcher(new HttpClient(new FakeHandler(_ => Fixtures.Bytes(Signed))), Fixtures.NewDir());
        var first = await f.FetchAsync(Item("url:" + Vendor, SignedBy), default);
        File.Delete(first.Updated.LastFile!);
        var again = await f.FetchAsync(first.Updated, default);
        Assert.Null(again.Problem);
        Assert.NotNull(again.Item);
        Assert.Equal(Signed, File.ReadAllBytes(again.Updated.LastFile!));
    }

    [Fact]
    public void Keys_ending_in_dots_share_a_folder_and_staging_names_are_reserved()
    {
        Assert.Equal(Fetcher.Safe("foo"), Fetcher.Safe("foo. "));
        Assert.NotEqual("_them", Fetcher.Safe("_them"), StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("_moi", Fetcher.Safe("_MOI"), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Same_file_from_a_link_is_no_new_version()
    {
        var h = new FakeHandler(_ => Fixtures.Bytes(Signed));
        var f = new Fetcher(new HttpClient(h), Fixtures.NewDir());
        var first = await f.FetchAsync(Item("url:" + Vendor, SignedBy), default);
        var again = await f.FetchAsync(first.Updated, default);
        Assert.Null(again.Problem);
        Assert.Null(again.Item);
    }

    [Fact]
    public async Task Checker_compares_winget_versions_and_link_headers()
    {
        var (index, _, _) = await LoadIndex();
        var c = new Checker(new HttpClient(new FakeHandler(_ => throw new InvalidOperationException())), index);
        Assert.Equal("143.0.7499.41", await c.NewerVersionAsync(Item("winget:Google.Chrome", null) with { LastVersion = "142.9" }, default));
        Assert.Null(await c.NewerVersionAsync(Item("winget:Google.Chrome", null) with { LastVersion = "143.0.7499.41" }, default));
        Assert.Null(await c.NewerVersionAsync(Item("manual", null), default));

        HttpResponseMessage Head(string? etag)
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
            r.Content.Headers.ContentLength = null;
            if (etag != null) r.Headers.ETag = new EntityTagHeaderValue(etag);
            return r;
        }
        var h = new FakeHandler(r => { Assert.Equal(HttpMethod.Head, r.Method); return Head("\"e1\""); });
        c = new Checker(new HttpClient(h), null);
        var w = Item("url:" + Vendor + "#bin/a.exe", null) with { ETag = "\"e1\"" };
        Assert.Null(await c.NewerVersionAsync(w, default));
        Assert.Equal(Vendor, h.Requests[0].RequestUri!.ToString());
        Assert.Equal("?", await c.NewerVersionAsync(w with { ETag = "\"e0\"" }, default));
        h.Answer = _ => Head(null);
        Assert.Equal("?", await c.NewerVersionAsync(w, default));
    }

    static async Task<(WingetIndex, FakeHandler, string)> LoadIndex()
    {
        var msix = Fixtures.StandardMsix();
        var h = new FakeHandler(_ => Fixtures.Bytes(msix));
        var cache = Fixtures.NewDir();
        return (await WingetIndex.LoadAsync(new HttpClient(h), cache, default), h, cache);
    }
}
