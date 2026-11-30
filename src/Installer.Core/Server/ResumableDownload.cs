using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Installer.Core.Vault;

namespace Installer.Core.Server;

public static class ResumableDownload
{
    static readonly int[] WaitSeconds = { 2, 4, 8, 16, 30 };

    /// <summary>Downloads <paramref name="url"/> into <c>partDir\&lt;sha&gt;.part</c>, resuming with Range after a dropped stream or a busy
    /// server (503), then returns <c>partDir\&lt;sha&gt;.done</c> once its SHA-256 matches. <paramref name="size"/> 0 = unknown.</summary>
    public static async Task<string> FetchAsync(HttpClient http, string url, string partDir, string sha256Hex, long size,
        IProgress<long>? progress, CancellationToken ct, Func<int, TimeSpan>? backoff = null)
    {
        backoff ??= i => TimeSpan.FromSeconds(WaitSeconds[i]);
        sha256Hex = sha256Hex.ToLowerInvariant();
        Directory.CreateDirectory(partDir);
        var part = Path.Combine(partDir, sha256Hex + ".part");
        var done = Path.Combine(partDir, sha256Hex + ".done");

        if (File.Exists(done))
        {
            if (await HashOf(done, ct).ConfigureAwait(false) == sha256Hex) return done;
            File.Delete(done);
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (await Pull(http, url, part, size, progress, ct).ConfigureAwait(false)) break;
                throw new IOException("busy");
            }
            catch (Exception ex) when ((ex is IOException or HttpRequestException { StatusCode: null }) && attempt < WaitSeconds.Length)
            {
                await Task.Delay(backoff(attempt), ct).ConfigureAwait(false);
            }
        }

        if (await HashOf(part, ct).ConfigureAwait(false) != sha256Hex)
        {
            File.Delete(part);
            throw new PackageCorruptException(Strings.PackageCorrupt);
        }
        File.Move(part, done, true);
        return done;
    }

    /// <summary>True when the file is complete; false on 503 (caller waits and retries); a dropped stream throws IOException.</summary>
    static async Task<bool> Pull(HttpClient http, string url, string part, long size, IProgress<long>? progress, CancellationToken ct)
    {
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (size > 0 && have > size) { File.Delete(part); have = 0; }
        if (size > 0 && have == size) return true;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.ServiceUnavailable) return false;
        if (r.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        if (r.StatusCode == HttpStatusCode.Forbidden) throw new UnauthorizedAccessException();
        if (r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { File.Delete(part); return false; }
        r.EnsureSuccessStatusCode();
        // 200 to a ranged request: the server sent everything again.
        var append = have > 0 && r.StatusCode == HttpStatusCode.PartialContent;
        if (!append) have = 0;
        await using var src = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            have += n;
            progress?.Report(have);
        }
        return true;
    }

    static async Task<string> HashOf(string file, CancellationToken ct)
    {
        await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
}
