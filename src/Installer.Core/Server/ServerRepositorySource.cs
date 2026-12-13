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

    public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) => Blob(pkg, null, ct);

    public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, IProgress<long> received, CancellationToken ct) => Blob(pkg, received, ct);

    async Task<Stream> Blob(PackageEntry pkg, IProgress<long>? received, CancellationToken ct)
    {
        var url = $"api/packages/{Uri.EscapeDataString(pkg.Id)}/{Uri.EscapeDataString(pkg.Version)}/blob";
        var file = await ResumableDownload.FetchAsync(client.Http, url, downloadDir, pkg.Sha256, pkg.BlobSize, received, ct, waiting: Waiting, untilOnline: true).ConfigureAwait(false);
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

    internal TimeSpan RetryEvery { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The short calls of an install (its key, its data files): asked again until the server answers or the user cancels, so a
    /// network lost after the download does not fail the install.</summary>
    async Task<T> Online<T>(Func<Task<T>> call, CancellationToken ct)
    {
        var waiting = false;
        void Tell(bool on) { if (waiting == on) return; waiting = on; try { Waiting?.Invoke(on); } catch { } }
        try
        {
            while (true)
            {
                try { return await call().ConfigureAwait(false); }
                catch (ServerUnreachableException) { Tell(true); await Task.Delay(RetryEvery, ct).ConfigureAwait(false); }
            }
        }
        finally { Tell(false); }
    }

    async Task<byte[]> Key(string kind, PackageEntry pkg, Func<string, string, CancellationToken, Task<string>> fetch, CancellationToken ct)
    {
        var id = $"{kind}|{pkg.Id}|{pkg.Version}";
        lock (_keys) if (_keys.TryGetValue(id, out var k)) return k;
        var key = Convert.FromBase64String(await Online(() => fetch(pkg.Id, pkg.Version, ct), ct).ConfigureAwait(false));
        lock (_keys) _keys[id] = key;
        return key;
    }

    // ---- Logs: never lost, never blocking. A fresh entry waits in _fresh; a flush moves it into state.UnsentLogs (the queue that survives
    // a restart), sends the queue in order and saves once at the end. An entry that cannot be sent stays queued. ----

    public const int MaxUnsent = 5000;
    const int ReportChars = 64 * 1024, ReportsKept = 10;

    readonly object _gate = new();
    readonly List<LogUpload> _fresh = new();
    readonly HashSet<string> _stuckLogged = new();
    Task? _flushing;
    bool _again, _allRefusedLogged;
    // The last save failed: the next flush saves again. Entries sent before that save reach the server twice; it deduplicates by id.
    bool _saveFailed;
    // Actions the last flush left unsent, other accounts' entries of this PC too; null = no flush got that far.
    volatile HashSet<string>? _unsent;
    /// <summary>Actions of entries the server refused and the queue dropped; DeliveredAsync tells each once.</summary>
    readonly HashSet<string> _dropped = new();

    /// <summary>One line into the local crash log (set by the App).</summary>
    public Action<string>? Log { get; set; }
    /// <summary>A package download is waiting for the network (true) or moving again (false).</summary>
    public Action<bool>? Waiting { get; set; }
    internal TimeSpan SendTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal int MaxBatchChars { get; set; } = 1_000_000;

    void Say(string m) { try { Log?.Invoke(m); } catch { } }

    /// <summary>The entry is on disk (client-state.dat) before this returns: a read and a write of the whole file, a few ms with a short
    /// queue and longer near 5000 entries. Callers run it off the UI thread. If the file cannot be written the entry waits in memory
    /// for the next flush, which saves again. Then a flush sends it.</summary>
    public void WriteLog(LogEntry entry)
    {
        try
        {
            var u = new LogUpload(Guid.NewGuid().ToString("N"), Errors.ErrorReports.Stamp(entry));
            var one = new List<LogUpload> { u };
            TrimReports(one);
            if (!state.AppendLog(one[0], e => Say("client-state.dat: " + e.Message))) lock (_gate) _fresh.Add(one[0]);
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

    public async Task<bool> DeliveredAsync(string action)
    {
        await FlushAsync().ConfigureAwait(false);
        lock (_gate) if (_dropped.Remove(action)) return false;
        return _unsent is { } waiting && !waiting.Contains(action);
    }

    /// <summary>App exit: waits up to <paramref name="max"/> for a running flush (entries are on disk before any send, so this only saves a re-send).</summary>
    public void WaitIdle(TimeSpan max)
    {
        Task? t; lock (_gate) t = _flushing;
        try { t?.Wait(max); } catch { }
    }

    async Task FlushLoop()
    {
        while (true)
        {
            try { await FlushOnce().ConfigureAwait(false); }
            catch (Exception ex) { Say("Gửi nhật ký: " + ex.Message); }
            lock (_gate)
            {
                if (!_again && _fresh.Count == 0) { _flushing = null; return; }
                _again = false;
            }
        }
    }

    bool SaveState() => !(_saveFailed = !state.Save(e => Say("client-state.dat: " + e.Message)));

    // FlushOnce runs one at a time (see FlushAsync), and it is the only code touching `state`: ClientState is not thread-safe.
    async Task FlushOnce()
    {
        _unsent = null;
        state.Refresh();   // the entries WriteLog saved, and what another window sent
        List<LogUpload> fresh;
        lock (_gate) { fresh = _fresh.ToList(); _fresh.Clear(); }
        foreach (var u in fresh) state.UnsentLogs.Add(u);
        var over = state.UnsentLogs.Count - MaxUnsent;
        if (over > 0)
        {
            state.UnsentLogs.RemoveRange(0, over);
            Say($"Hàng đợi nhật ký chưa gửi quá {MaxUnsent} mục: bỏ {over} mục cũ nhất.");
        }
        var trimmed = TrimReports(state.UnsentLogs);
        if (fresh.Count > 0 || trimmed || over > 0 || _saveFailed) SaveState();

        // The server stamps entries with the session's account: only this account's entries go now, the rest wait for their own login.
        var account = client.User ?? Strings.GuestName;
        var queue = state.UnsentLogs.Where(u => string.Equals(u.Entry.Username, account, StringComparison.OrdinalIgnoreCase)).ToList();
        var accepted = new HashSet<string>();
        var refused = new List<LogUpload>();
        try
        {
            for (var i = 0; i < queue.Count;)
            {
                var batch = new List<LogUpload>();
                for (var size = 0; i < queue.Count; i++)
                {
                    var w = Weight(queue[i]);
                    if (batch.Count > 0 && size + w > MaxBatchChars) break;
                    batch.Add(queue[i]); size += w;
                }
                await SendBatch(batch, accepted, refused).ConfigureAwait(false);
            }
        }
        catch (Exception) { }   // unreachable, timeout of a single entry, 5xx, session lost: what is not sent stays queued
        var sent = new HashSet<string>(accepted);
        if (refused.Count > 0)
        {
            // entries refused while others went through are bad; refused with nothing accepted can be a proxy or a changed contract: keep them
            if (accepted.Count > 0)
                foreach (var u in refused) { sent.Add(u.Id); lock (_gate) _dropped.Add(u.Entry.Action); Say($"Máy chủ từ chối mục nhật ký {u.Id} ({u.Entry.Action}); đã bỏ."); }
            else if (!_allRefusedLogged) { _allRefusedLogged = true; Say($"Máy chủ từ chối {refused.Count} mục nhật ký và không nhận mục nào: giữ lại trong hàng đợi."); }
        }
        state.UnsentLogs.RemoveAll(u => sent.Contains(u.Id));
        if (sent.Count > 0 || _saveFailed) SaveState();
        _unsent = state.UnsentLogs.Select(u => u.Entry.Action).ToHashSet();
    }

    async Task SendBatch(List<LogUpload> batch, HashSet<string> accepted, List<LogUpload> refused)
    {
        try { await Send(batch.ToArray()).ConfigureAwait(false); foreach (var u in batch) accepted.Add(u.Id); return; }
        catch (Exception ex) when (batch.Count > 1 && (Refused(ex) || ex is OperationCanceledException)) { }
        catch (Exception ex) when (batch.Count == 1 && Refused(ex)) { refused.Add(batch[0]); return; }
        catch (OperationCanceledException)
        {
            if (_stuckLogged.Add(batch[0].Id)) Say($"Mục nhật ký {batch[0].Id} ({batch[0].Entry.Action}) không gửi được trong {SendTimeout.TotalSeconds:0} giây: để lại hàng đợi.");
            throw;
        }
        // a batch that was refused or timed out: entry by entry finds the culprit
        foreach (var u in batch) await SendBatch(new List<LogUpload> { u }, accepted, refused).ConfigureAwait(false);
    }

    static int Weight(LogUpload u) => 400 + (u.Entry.Detail?.Length ?? 0) + (u.Entry.ScanReportJson?.Length ?? 0);

    static bool Refused(Exception ex) => ex is HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge };

    async Task Send(LogUpload[] batch)
    {
        using var cts = new CancellationTokenSource(SendTimeout);
        await client.SendLogsAsync(batch, cts.Token).ConfigureAwait(false);
    }

    /// <summary>The file is rewritten whole on each save: a scan's report body over 64K chars is dropped, and only the newest 10 scans keep
    /// theirs (the short scan-book line of each scan is stored apart).</summary>
    static bool TrimReports(List<LogUpload> q)
    {
        var kept = 0; var changed = false;
        for (var i = q.Count - 1; i >= 0; i--)
            if (q[i].Entry.ScanReportJson is { } r && (r.Length > ReportChars || ++kept > ReportsKept))
            { q[i] = q[i] with { Entry = q[i].Entry with { ScanReportJson = null } }; changed = true; }
        return changed;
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
            foreach (var rel in await Online(() => client.GetDataFilesAsync(pkg.Id, unit, ct), ct).ConfigureAwait(false))
            {
                var full = Path.GetFullPath(Path.Combine(root, rel));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Đường dẫn dữ liệu không hợp lệ: " + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await Online(async () =>
                {
                    await using var f = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    await client.DownloadDataFileAsync(pkg.Id, rel, unit, f, ct).ConfigureAwait(false);
                    return true;
                }, ct).ConfigureAwait(false);
            }
            return dir;
        }
        catch { try { Directory.Delete(dir, true); } catch { } throw; }
    }
}
