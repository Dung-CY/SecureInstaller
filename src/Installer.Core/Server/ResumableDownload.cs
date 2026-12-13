using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Installer.Core.Platform;
using Installer.Core.Vault;

namespace Installer.Core.Server;

public static class ResumableDownload
{
    static readonly int[] WaitSeconds = { 2, 4, 8, 16, 30 };

    /// <summary>Downloads <paramref name="url"/> into <c>partDir\&lt;sha&gt;.part</c>, resuming with Range after a dropped stream or a busy
    /// server (503), then returns <c>partDir\&lt;sha&gt;.done</c> once its SHA-256 matches. <paramref name="size"/> 0 = unknown.</summary>
    /// <param name="untilOnline">Waits for the network (or a busy server) as long as it takes, until <paramref name="ct"/>: for a download the
    /// user can cancel. Otherwise it gives up after five waits without a new byte.</param>
    public static async Task<string> FetchAsync(HttpClient http, string url, string partDir, string sha256Hex, long size,
        IProgress<long>? progress, CancellationToken ct, Func<int, TimeSpan>? backoff = null, TimeSpan? stall = null, Action<bool>? waiting = null, bool untilOnline = false)
    {
        // "waiting" is true from a failure until bytes move again (or the call ends), so the screen can say "Chờ mạng…".
        var isWaiting = false;
        void Wait(bool on) { if (isWaiting == on) return; isWaiting = on; try { waiting?.Invoke(on); } catch { } }
        if (waiting is not null) progress = new Moved(progress, () => Wait(false));
        try { return await FetchCore(http, url, partDir, sha256Hex, size, progress, ct, backoff, stall, Wait, untilOnline).ConfigureAwait(false); }
        finally { Wait(false); }
    }

    sealed class Moved(IProgress<long>? inner, Action moved) : IProgress<long>
    {
        public void Report(long v) { moved(); inner?.Report(v); }
    }

    static async Task<string> FetchCore(HttpClient http, string url, string partDir, string sha256Hex, long size,
        IProgress<long>? progress, CancellationToken ct, Func<int, TimeSpan>? backoff, TimeSpan? stall, Action<bool> wait, bool untilOnline)
    {
        stall ??= TimeSpan.FromSeconds(60);
        backoff ??= i => TimeSpan.FromSeconds(WaitSeconds[i]);
        sha256Hex = sha256Hex.ToLowerInvariant();
        SecureDirectory.CreateProtected(partDir, SecureDirectory.IsElevated());
        var part = Path.Combine(partDir, sha256Hex + ".part");
        var done = Path.Combine(partDir, sha256Hex + ".done");

        if (File.Exists(done))
        {
            if (await HashOf(done, ct).ConfigureAwait(false) == sha256Hex) return done;
            File.Delete(done);
        }

        var best = Reached(part);
        var resumed = best > 0;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (await Pull(http, url, part, size, progress, stall.Value, ct).ConfigureAwait(false)) break;
                throw new BusyException();
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException { StatusCode: null })
            {
                // Only bytes never reached before count as progress: a server sending the same wrong file again and again must still end.
                if (Reached(part) is var now && now > best) (best, attempt) = (now, 0);
                if (attempt >= WaitSeconds.Length && !(untilOnline && ex is BusyException or DroppedException or HttpRequestException))
                {
                    if (ex is BusyException) throw new ServerUnreachableException(Strings.ServerBusy);
                    if (ex is RangeRefusedException) throw new PackageCorruptException(Strings.PackageCorrupt, ex);
                    throw;
                }
                if (ex is not BusyException) wait(true);   // a busy server is not a network problem
                await Task.Delay(backoff(Math.Min(attempt, WaitSeconds.Length - 1)), ct).ConfigureAwait(false);
            }
        }

        if (await HashOf(part, ct).ConfigureAwait(false) != sha256Hex)
        {
            File.Delete(part);
            // a power cut can leave a damaged end in the kept part: once more from the first byte, then it is the server's file that is wrong
            if (resumed) return await FetchCore(http, url, partDir, sha256Hex, size, progress, ct, backoff, stall, wait, untilOnline).ConfigureAwait(false);
            throw new PackageCorruptException(Strings.PackageCorrupt);
        }
        File.Move(part, done, true);
        return done;
    }

    /// <summary>True when the file is complete; false on 503 (caller waits and retries); a dropped stream throws IOException.</summary>
    sealed class BusyException : IOException { }

    /// <summary>The stream broke, as opposed to a local file error (a full disk), which no waiting repairs.</summary>
    sealed class DroppedException(string why, Exception? inner = null) : IOException(why, inner) { }

    static long Reached(string part) => File.Exists(part) ? new FileInfo(part).Length : 0;

    /// <summary>416 even after the partial file was dropped: the server's copy does not match what the catalog says.</summary>
    sealed class RangeRefusedException : IOException { }

    static async Task<bool> Pull(HttpClient http, string url, string part, long size, IProgress<long>? progress, TimeSpan stall, CancellationToken ct)
    {
        // A stalled connection (no header or byte for `stall`) counts as a dropped stream, not a cancel.
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { return await PullCore(http, url, part, size, progress, stall, timer, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DroppedException("stalled"); }
    }

    static async Task<bool> PullCore(HttpClient http, string url, string part, long size, IProgress<long>? progress, TimeSpan stall,
        CancellationTokenSource timer, CancellationToken ct)
    {
        var have = Reached(part);
        if (size > 0 && have > size) { File.Delete(part); have = 0; }
        if (size > 0 && have == size) return true;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        timer.CancelAfter(stall);
        using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timer.Token).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.ServiceUnavailable) return false;
        if (r.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        if (r.StatusCode == HttpStatusCode.Forbidden) throw new UnauthorizedAccessException();
        if (r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { File.Delete(part); throw new RangeRefusedException(); }
        r.EnsureSuccessStatusCode();
        // 200 to a ranged request: the server sent everything again.
        var append = have > 0 && r.StatusCode == HttpStatusCode.PartialContent;
        if (!append) have = 0;
        await using var src = await r.Content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
        await using var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        timer.CancelAfter(stall);
        while (true)
        {
            int n;
            try { n = await src.ReadAsync(buf, timer.Token).ConfigureAwait(false); }
            catch (IOException ex) { throw new DroppedException("dropped", ex); }
            if (n == 0) break;
            timer.CancelAfter(stall);
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            have += n;
            progress?.Report(have);
        }
        if (size > 0 && have < size) throw new DroppedException("short body"); // resume from the byte reached
        return true;
    }

    static async Task<string> HashOf(string file, CancellationToken ct)
    {
        await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
}
