using Installer.Core.Logging;
using Installer.Core.Model;

namespace Installer.Core.Repository;

public interface IRepositorySource
{
    Catalog Catalog { get; }
    Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct);
    /// <summary>Server mode: <paramref name="received"/> is told the bytes of the package that have arrived so far.</summary>
    Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, IProgress<long> received, CancellationToken ct) => OpenPackageBlobAsync(pkg, ct);
    Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct);
    Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct);
    Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct);
    void WriteLog(LogEntry entry);

    /// <summary>True when every <paramref name="action"/> entry written so far is where the admin reads it (server, the vault's logs folder);
    /// false when one still waits on this PC or was refused. A server is asked to take them first: slow, never on the UI thread.</summary>
    Task<bool> DeliveredAsync(string action) => Task.FromResult(true);

    /// <summary>Server mode: fetches the DuLieu files for the unit into a temp folder laid out like DuLieu\&lt;id&gt; (the caller deletes it); null = use the local DuLieu folder.</summary>
    Task<string?> PrepareDataAsync(PackageEntry pkg, string? unit, CancellationToken ct) => Task.FromResult<string?>(null);
}
