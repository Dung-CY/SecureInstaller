using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Installer.Core.Server;
using Installer.Core.Platform;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Server;

public class ResumableDownloadTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly byte[] _data = RandomNumberGenerator.GetBytes(100_000);
    string Sha => Convert.ToHexString(SHA256.HashData(_data)).ToLowerInvariant();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    class DropStream(byte[] data, int dropAt) : Stream
    {
        int _pos;
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default)
        {
            if (_pos >= dropAt) throw new IOException("dropped");
            var n = Math.Min(Math.Min(m.Length, 7000), dropAt - _pos);
            data.AsSpan(_pos, n).CopyTo(m.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    sealed class StallStream(byte[] data, int stallAt) : DropStream(data, int.MaxValue)
    {
        int _got;
        public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default)
        {
            if (_got >= stallAt) { await Task.Delay(Timeout.Infinite, ct); }
            var n = await base.ReadAsync(m.Length > stallAt - _got ? m[..(stallAt - _got)] : m, ct);
            _got += n;
            return n;
        }
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public List<RangeHeaderValue?> Ranges { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Ranges.Add(r.Headers.Range); return Task.FromResult(f(r)); }
    }

    static readonly Func<int, TimeSpan> Fast = _ => TimeSpan.Zero;

    [Fact]
    public async Task Cut_mid_stream_resumes_from_the_byte_reached()
    {
        var cut = 40_000;
        var h = new Handler(r => r.Headers.Range is null
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new DropStream(_data, cut)) }
            : new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(_data[(int)r.Headers.Range.Ranges.First().From!.Value..]) });
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast);
        Assert.Equal(2, h.Ranges.Count);
        Assert.Equal(cut, h.Ranges[1]!.Ranges.First().From);
        Assert.Equal(_data, File.ReadAllBytes(path));
        Assert.EndsWith(Sha + ".done", path);
    }

    [Fact]
    public async Task Busy_503_is_retried()
    {
        var n = 0;
        var h = new Handler(_ => n++ == 0 ? new(HttpStatusCode.ServiceUnavailable) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) });
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null, default, Fast);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Wrong_sha_deletes_the_file_and_throws()
    {
        var h = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) });
        await Assert.ThrowsAsync<PackageCorruptException>(() =>
            ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, new string('a', 64), _data.Length, null, default, Fast));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task A_damaged_kept_part_is_downloaded_again_from_the_start()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, Sha + ".part"), new byte[50_000]);   // zeros, as after a power cut
        var h = new Handler(r => r.Headers.Range is null ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) } : Rest(r, _data));
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast);
        Assert.Equal(_data, File.ReadAllBytes(path));
        Assert.Equal(2, h.Ranges.Count);
    }

    [Fact]
    public void MachineKey_is_stable_between_calls()
    {
        var a = MachineKey.Get(_dir);
        Assert.Equal(32, a.Length);
        Assert.Equal(a, MachineKey.Get(_dir));
        Assert.NotEqual(a, File.ReadAllBytes(Path.Combine(_dir, "machine.key")));
    }

    static HttpResponseMessage Rest(HttpRequestMessage r, byte[] d) =>
        new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(d[(int)r.Headers.Range!.Ranges.First().From!.Value..]) };

    [Fact]
    public async Task A_short_clean_body_resumes_instead_of_restarting()
    {
        var h = new Handler(r => r.Headers.Range is null
            ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data[..30_000]) }
            : Rest(r, _data));
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast);
        Assert.Equal(30_000, h.Ranges[1]!.Ranges.First().From);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_200_to_a_range_request_restarts_the_file_cleanly()
    {
        var h = new Handler(r => r.Headers.Range is null
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new DropStream(_data, 40_000)) }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) });
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Stalled_body_times_out_and_resumes()
    {
        var h = new Handler(r => r.Headers.Range is null
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new StallStream(_data, 10_000)) }
            : Rest(r, _data));
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast,
            TimeSpan.FromMilliseconds(300));
        Assert.Equal(10_000, h.Ranges[1]!.Ranges.First().From);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Busy_too_long_gives_the_vietnamese_message()
    {
        var h = new Handler(_ => new(HttpStatusCode.ServiceUnavailable));
        var ex = await Assert.ThrowsAsync<ServerUnreachableException>(() =>
            ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null, default, Fast));
        Assert.Equal(Strings.ServerBusy, ex.Message);
        Assert.Equal(6, h.Ranges.Count);
    }

    [Fact]
    public async Task A_416_that_keeps_coming_back_ends_as_a_corrupt_package_not_busy()
    {
        var h = new Handler(_ => new(HttpStatusCode.RequestedRangeNotSatisfiable));
        var ex = await Assert.ThrowsAsync<PackageCorruptException>(() =>
            ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null, default, Fast));
        Assert.Equal(Strings.PackageCorrupt, ex.Message);
    }

    [Fact]
    public void A_damaged_machine_key_is_replaced_by_a_fresh_one()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, "machine.key"), new byte[] { 1, 2, 3, 4, 5 });
        var a = MachineKey.Get(_dir);
        Assert.Equal(32, a.Length);
        Assert.Equal(a, MachineKey.Get(_dir));
    }

    [Fact]
    public async Task Retrying_download_reports_waiting_then_clears_it()
    {
        var events = new List<string>();
        var got = new List<long>();
        var n = 0;
        var h = new Handler(r => n++ == 0
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new DropStream(_data, 40_000)) }
            : new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(_data[(int)r.Headers.Range!.Ranges.First().From!.Value..]) });
        var progress = new SyncProgress(v => { events.Add("bytes"); got.Add(v); });
        await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, progress, default, Fast,
            waiting: w => events.Add(w ? "wait" : "clear"));
        var at = events.IndexOf("wait");
        Assert.True(at > 0);                                   // bytes came first, then the cut
        Assert.Equal("clear", events[events.IndexOf("bytes", at)  - 1]);   // cleared before the first byte after the wait
        Assert.Equal(1, events.Count(e => e == "wait"));
        Assert.Equal(1, events.Count(e => e == "clear"));
    }

    [Fact]
    public async Task Waiting_is_cleared_when_the_download_gives_up()
    {
        var events = new List<bool>();
        var h = new Handler(_ => throw new HttpRequestException("down"));
        await Assert.ThrowsAsync<HttpRequestException>(() => ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null,
            default, Fast, waiting: events.Add));
        Assert.False(events[^1]);
        Assert.Contains(true, events);
    }

    sealed class SyncProgress(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }

    [Fact]
    public async Task Waiting_is_cleared_when_cancelled_during_the_backoff()
    {
        var events = new List<bool>();
        using var cts = new CancellationTokenSource();
        var h = new Handler(_ => throw new HttpRequestException("down"));
        var t = ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null, cts.Token, _ => TimeSpan.FromMinutes(5),
            waiting: events.Add);
        while (!events.Contains(true)) await Task.Delay(10);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
        Assert.False(events[^1]);
    }

    [Fact]
    public async Task Server_busy_is_not_reported_as_waiting_for_the_network()
    {
        var events = new List<bool>();
        var n = 0;
        var h = new Handler(_ => n++ == 0 ? new(HttpStatusCode.ServiceUnavailable) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) });
        await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, 0, null, default, Fast, waiting: events.Add);
        Assert.DoesNotContain(true, events);
    }

    [Fact]
    public async Task Until_online_a_long_outage_ends_in_a_resumed_download()
    {
        var n = 0;
        var h = new Handler(r => ++n == 1 ? new(HttpStatusCode.OK) { Content = new StreamContent(new DropStream(_data, 40_000)) }
            : n < 40 ? throw new HttpRequestException("down") : Rest(r, _data));
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast, untilOnline: true);
        Assert.Equal(40_000, h.Ranges[^1]!.Ranges.First().From);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_line_that_drops_often_goes_on_as_long_as_bytes_arrive()
    {
        var h = new Handler(r => (int)(r.Headers.Range?.Ranges.First().From ?? 0) is var from && from == 0
            ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data[..7_000]) }
            : new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(_data[from..Math.Min(from + 7_000, _data.Length)]) });
        var path = await ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast);
        Assert.Equal(15, h.Ranges.Count);
        Assert.Equal(_data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Until_online_still_ends_when_the_servers_file_is_shorter_than_the_catalog_says()
    {
        var h = new Handler(r => r.Headers.Range is null
            ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data[..50_000]) } : new(HttpStatusCode.RequestedRangeNotSatisfiable));
        await Assert.ThrowsAsync<PackageCorruptException>(() =>
            ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast, untilOnline: true));
    }

    [Fact]
    public async Task Until_online_a_local_file_error_is_not_waited_for()
    {
        Directory.CreateDirectory(_dir);
        using var held = new FileStream(Path.Combine(_dir, Sha + ".part"), FileMode.Create, FileAccess.Write, FileShare.Read);
        var h = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) });
        await Assert.ThrowsAsync<IOException>(() =>
            ResumableDownload.FetchAsync(new HttpClient(h), "http://x/blob", _dir, Sha, _data.Length, null, default, Fast, untilOnline: true));
    }
}
