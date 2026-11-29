using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Server.Vault;

public enum PushResult { Ok, Bad, Conflict }

/// <summary>The server's copy of the vault: the full catalog (with package keys, DPAPI-protected on disk), its signed header,
/// and the folders for blobs, docs and DuLieu. Readers get an immutable snapshot.</summary>
public sealed class ServerVault
{
    sealed record Snapshot(Catalog Full, string HeaderJson, string HeaderSigB64, byte[] SigningPublicSpki, Guid VaultId);

    readonly string _dataDir;
    readonly string _vaultDir;
    readonly object _write = new();
    volatile Snapshot? _snap;

    public ServerVault(string dataDir)
    {
        _dataDir = dataDir;
        _vaultDir = Path.Combine(dataDir, "vault");
        Directory.CreateDirectory(Path.Combine(_vaultDir, "packages"));
        _snap = Load();
    }

    public Catalog? Full => _snap?.Full;
    public string? HeaderJson => _snap?.HeaderJson;
    public string? HeaderSigB64 => _snap?.HeaderSigB64;
    public byte[]? SigningPublicSpki => _snap?.SigningPublicSpki;
    public Guid? VaultId => _snap?.VaultId;

    public string BlobPath(string blobFile) => Path.Combine(_vaultDir, "packages", blobFile);
    public string DocsDir(PackageEntry e) => DocsDir(e.Id, e.Version);
    public string DocsDir(string id, string version) => Path.Combine(_vaultDir, "docs", id, version);
    public string DataDir(string packageId) => Path.Combine(_dataDir, "DuLieu", packageId);

    string P(string name) => Path.Combine(_vaultDir, name);

    Snapshot? Load()
    {
        if (!File.Exists(P("catalog.dat"))) return null;
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(P("catalog.dat")), null, DataProtectionScope.LocalMachine);
        var full = JsonSerializer.Deserialize<Catalog>(plain, Json.Options)!;
        var h = File.ReadAllText(P("header.json"), Encoding.UTF8);
        var hd = JsonSerializer.Deserialize<CatalogHeader>(h, Json.Options)!;
        return new(full, h, File.ReadAllText(P("header.sig")), Convert.FromBase64String(File.ReadAllText(P("signing.pub"))), hd.VaultId);
    }

    static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, true);
    }

    public PushResult Push(CatalogPush p)
    {
        lock (_write)
        {
            try
            {
                var pub = Convert.FromBase64String(p.SigningPublicKeyB64);
                var cur = _snap;
                if (cur != null && !CryptographicOperations.FixedTimeEquals(cur.SigningPublicSpki, pub)) return PushResult.Bad;
                if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(p.HeaderJson), Convert.FromBase64String(p.HeaderSigB64), pub)) return PushResult.Bad;
                var h = JsonSerializer.Deserialize<CatalogHeader>(p.HeaderJson, Json.Options);
                if (h is null || p.Full.Packages.Any(x => !SafeEntry(x))) return PushResult.Bad;
                var want = p.Full.Packages.ToDictionary(x => $"{x.Id}|{x.Version}", CatalogHeader.EntryHash);
                if (want.Count != h.EntryHashes.Count || want.Any(kv => !h.EntryHashes.TryGetValue(kv.Key, out var v) || v != kv.Value)) return PushResult.Bad;
                if (cur != null && h.VaultId != cur.VaultId) return PushResult.Bad;
                if (cur != null && h.Version <= cur.Full.Version) return PushResult.Conflict;

                var plain = JsonSerializer.SerializeToUtf8Bytes(p.Full, Json.Options);
                WriteAtomic(P("catalog.dat"), ProtectedData.Protect(plain, null, DataProtectionScope.LocalMachine));
                WriteAtomic(P("header.json"), Encoding.UTF8.GetBytes(p.HeaderJson));
                WriteAtomic(P("header.sig"), Encoding.UTF8.GetBytes(p.HeaderSigB64));
                WriteAtomic(P("signing.pub"), Encoding.UTF8.GetBytes(p.SigningPublicKeyB64));
                _snap = new(p.Full, p.HeaderJson, p.HeaderSigB64, pub, h.VaultId);
                return PushResult.Ok;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException) { return PushResult.Bad; }
        }
    }

    // Ids, versions and blob names become folder/file names later, so they must be plain names.
    static bool SafeEntry(PackageEntry e) =>
        VaultStore.IsSafeFileName(e.Id) && VaultStore.IsSafeFileName(e.Version) && VaultStore.IsSafeFileName(e.BlobFile);

    /// <summary>Streams to a temp file beside <paramref name="dest"/>, moving it into place only when the SHA-256 matches (when given).</summary>
    public static async Task<bool> SaveAsync(Stream body, string dest, string? sha256, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await body.ReadAsync(buf, ct)) > 0)
                {
                    hash.AppendData(buf, 0, n);
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            if (sha256 != null && !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase)) return false;
            File.Move(tmp, dest, true);
            return true;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
}
