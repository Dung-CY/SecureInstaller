using System.Net;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>The catalog and blobs come from the LAN server; package keys live in memory only.</summary>
public sealed class ServerRepositorySource(ServerClient client, Catalog catalog, string downloadDir, ClientState state) : IRepositorySource
{
    readonly Dictionary<string, byte[]> _keys = new();

    public Catalog Catalog => catalog;

    public async Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct)
    {
        var url = $"api/packages/{Uri.EscapeDataString(pkg.Id)}/{Uri.EscapeDataString(pkg.Version)}/blob";
        var file = await ResumableDownload.FetchAsync(client.Http, url, downloadDir, pkg.Sha256, pkg.BlobSize, null, ct, waiting: Waiting).ConfigureAwait(false);
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
    }

    public async Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct)
    {
        var ms = new MemoryStream();
        await client.OpenDocAsync(pkg.Id, pkg.Version, docName, ms, ct).ConfigureAwait(false);
        ms.Position = 0;
        return ms;
    }

    public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => Key("k", pkg, client.GetKeyAsync, ct);

    public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => Key("d", pkg, client.GetDocsKeyAsync, ct);

    async Task<byte[]> Key(string kind, PackageEntry pkg, Func<string, string, CancellationToken, Task<string>> fetch, CancellationToken ct)
    {
        var id = $"{kind}|{pkg.Id}|{pkg.Version}";
        lock (_keys) if (_keys.TryGetValue(id, out var k)) return k;
        var key = Convert.FromBase64String(await fetch(pkg.Id, pkg.Version, ct).ConfigureAwait(false));
        lock (_keys) _keys[id] = key;
        return key;
    }

    // ---- Logs: never lost, never blocking. A fresh entry waits in _fresh; a flush moves it into state.UnsentLogs (the queue that survives
    // a restart), sends the queue in order and saves once at the end. An entry that cannot be sent stays queued. ----

    public const int MaxUnsent = 5000;
    const int BatchSize = 200, MaxReportChars = 256 * 1024, ReportsKept = 50;

    readonly object _gate = new();
    readonly List<LogUpload> _fresh = new();
    Task? _flushing;
    bool _again;
    bool _onDisk = state.UnsentLogs.Count > 0;

    /// <summary>One line into the local crash log (set by the App).</summary>
    public Action<string>? Log { get; set; }
    /// <summary>A package download is waiting for the network (true) or moving again (false).</summary>
    public Action<bool>? Waiting { get; set; }

    public void WriteLog(LogEntry entry)
    {
        try
        {
            lock (_gate) _fresh.Add(new LogUpload(Guid.NewGuid().ToString("N"), entry));
            _ = FlushAsync();
        }
        catch (Exception) { }
    }

    /// <summary>Sends the queue (after a login, after each entry). Off the calling thread; a call while one runs joins it, so entries
    /// are sent once and the returned task ends when everything that could be sent was. Never throws.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            if (_flushing is not null) { _again = true; return _flushing; }
            return _flushing = Task.Run(FlushLoop);
        }
    }

    async Task FlushLoop()
    {
        while (true)
        {
            try { await FlushOnce().ConfigureAwait(false); }
            catch (Exception ex) { try { Log?.Invoke("Gửi nhật ký: " + ex.Message); } catch { } }
            lock (_gate)
            {
                if (!_again && _fresh.Count == 0) { _flushing = null; return; }
                _again = false;
            }
        }
    }

    // FlushOnce runs one at a time (see FlushAsync), and it is the only code touching `state`: ClientState is not thread-safe.
    async Task FlushOnce()
    {
        List<LogUpload> fresh;
        lock (_gate) { fresh = _fresh.ToList(); _fresh.Clear(); }
        foreach (var u in fresh) state.UnsentLogs.Add(u with { Entry = Bounded(u.Entry) });
        var over = state.UnsentLogs.Count - MaxUnsent;
        if (over > 0)
        {
            state.UnsentLogs.RemoveRange(0, over);
            try { Log?.Invoke($"Hàng đợi nhật ký chưa gửi quá {MaxUnsent} mục: bỏ {over} mục cũ nhất."); } catch { }
        }
        DropOldReports(state.UnsentLogs);
        var queue = state.UnsentLogs.ToList();
        var sent = new HashSet<string>();
        try
        {
            for (var i = 0; i < queue.Count; i += BatchSize)
            {
                var batch = queue.Skip(i).Take(BatchSize).ToArray();
                try { await Send(batch).ConfigureAwait(false); foreach (var u in batch) sent.Add(u.Id); }
                catch (Exception ex) when (Refused(ex))
                {
                    // one bad entry must not jam the queue: find it by sending the batch one by one
                    foreach (var u in batch)
                    {
                        try { await Send(new[] { u }).ConfigureAwait(false); sent.Add(u.Id); }
                        catch (Exception e) when (Refused(e))
                        {
                            sent.Add(u.Id);
                            try { Log?.Invoke($"Máy chủ từ chối mục nhật ký {u.Id} ({u.Entry.Action}); đã bỏ: {e.Message}"); } catch { }
                        }
                    }
                }
            }
        }
        catch (Exception) { }   // unreachable, timeout, 5xx, session lost: what is not sent stays queued
        state.UnsentLogs.RemoveAll(u => sent.Contains(u.Id));
        // The file is written only when it holds logs or must lose some: nothing is written while the network is fine. A failed save
        // keeps the entries in memory for the next flush.
        if (state.UnsentLogs.Count > 0 || _onDisk)
        {
            state.Save(e => { try { Log?.Invoke("client-state.dat: " + e.Message); } catch { } });
            _onDisk = state.UnsentLogs.Count > 0;
        }
    }

    static bool Refused(Exception ex) => ex is HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge };

    async Task Send(LogUpload[] batch)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await client.SendLogsAsync(batch, cts.Token).ConfigureAwait(false);
    }

    /// <summary>A queued scan's report body is dropped when it is huge: the file is rewritten whole on each save.</summary>
    static LogEntry Bounded(LogEntry e) => e.ScanReportJson is { Length: > MaxReportChars } ? e with { ScanReportJson = null } : e;

    /// <summary>Only the newest scans keep their report body; the short line of each scan (unit, host, ids) is in the sổ máy quét.</summary>
    static void DropOldReports(List<LogUpload> q)
    {
        var kept = 0;
        for (var i = q.Count - 1; i >= 0; i--)
            if (q[i].Entry.ScanReportJson is not null && ++kept > ReportsKept) q[i] = q[i] with { Entry = q[i].Entry with { ScanReportJson = null } };
    }

    /// <summary>Downloads the DuLieu files this unit may have into a fresh temp folder (InstallService deletes it after copying).</summary>
    public async Task<string?> PrepareDataAsync(PackageEntry pkg, string? unit, CancellationToken ct)
    {
        SecureDirectory.CreateProtected(downloadDir, SecureDirectory.IsElevated());
        var dir = Path.Combine(downloadDir, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);   // inherits the protected folder's rules
        try
        {
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            foreach (var rel in await client.GetDataFilesAsync(pkg.Id, unit, ct).ConfigureAwait(false))
            {
                var full = Path.GetFullPath(Path.Combine(root, rel));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Đường dẫn dữ liệu không hợp lệ: " + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await using var f = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await client.DownloadDataFileAsync(pkg.Id, rel, unit, f, ct).ConfigureAwait(false);
            }
            return dir;
        }
        catch { try { Directory.Delete(dir, true); } catch { } throw; }
    }
}
