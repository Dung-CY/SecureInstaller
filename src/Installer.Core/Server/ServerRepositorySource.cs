using System.Collections.Concurrent;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>The catalog and blobs come from the LAN server; package keys live in memory only.</summary>
public sealed class ServerRepositorySource(ServerClient client, Catalog catalog, string downloadDir) : IRepositorySource
{
    readonly Dictionary<string, byte[]> _keys = new();
    readonly ConcurrentQueue<LogUpload> _unsent = new();

    public Catalog Catalog => catalog;

    public async Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct)
    {
        var url = $"api/packages/{Uri.EscapeDataString(pkg.Id)}/{Uri.EscapeDataString(pkg.Version)}/blob";
        var file = await ResumableDownload.FetchAsync(client.Http, url, downloadDir, pkg.Sha256, pkg.BlobSize, null, ct).ConfigureAwait(false);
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

    public void WriteLog(LogEntry entry)
    {
        try
        {
            _unsent.Enqueue(new LogUpload(Guid.NewGuid().ToString("N"), entry));
            _ = Task.Run(SendPendingAsync);
        }
        catch (Exception) { }
    }

    internal async Task SendPendingAsync()
    {
        var batch = new List<LogUpload>();
        while (_unsent.TryDequeue(out var u)) batch.Add(u);
        if (batch.Count == 0) return;
        try { await client.SendLogsAsync(batch.ToArray()).ConfigureAwait(false); }
        catch (Exception) { foreach (var u in batch) _unsent.Enqueue(u); }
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
