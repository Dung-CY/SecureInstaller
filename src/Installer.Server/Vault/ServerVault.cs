using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Server.Vault;

public enum PushResult { Ok, Bad, Conflict }
public enum BlobDelete { Deleted, Missing, Referenced, InUse }

/// <summary>The server's copy of the vault: the full catalog (with package keys, DPAPI-protected on disk), its signed header,
/// and the folders for blobs, docs and DuLieu. Readers get an immutable snapshot.</summary>
public sealed class ServerVault
{
    sealed record Snapshot(Catalog Full, string HeaderJson, string HeaderSigB64, byte[] SigningPublicSpki, CatalogHeader Header)
    {
        public Guid VaultId => Header.VaultId;
    }

    sealed record Stored(string HeaderJson, string HeaderSigB64, string SigningPublicKeyB64, Catalog Full);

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
    public string DocsDir(PackageEntry e) => DocsDir(e.BlobFile);
    /// <summary>One folder per build (blob), not per id/version: a same-version repack gets a new docs key, and its docs must not
    /// replace the live ones before the catalog naming them is pushed.</summary>
    public string DocsDir(string blobFile) => Path.Combine(_vaultDir, "docs", blobFile);
    public string DataDir(string packageId) => Path.Combine(_dataDir, "DuLieu", packageId);

    string P(string name) => Path.Combine(_vaultDir, name);

    // One DPAPI-protected file holds the whole snapshot, so a crash can never leave catalog and header out of step.
    Snapshot? Load()
    {
        if (!File.Exists(P("catalog.dat"))) return null;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(P("catalog.dat")), null, DataProtectionScope.LocalMachine);
            var st = JsonSerializer.Deserialize<Stored>(plain, Json.Options)!;
            return Validate(new(st.HeaderJson, st.HeaderSigB64, st.SigningPublicKeyB64, st.Full), stored: true)
                ?? throw new InvalidDataException("catalog.dat does not match its signed header.");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or NullReferenceException)
        { throw new InvalidDataException("The stored server catalog (vault/catalog.dat) is damaged or tampered with.", ex); }
    }

    /// <summary>Flushed to disk before the rename: a power cut must not bring back the older catalog, which clients refuse.</summary>
    static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(data);
            f.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    static string Canon(CatalogHeader h) =>
        JsonSerializer.Serialize(h with { EntryHashes = h.EntryHashes.OrderBy(k => k.Key, StringComparer.Ordinal).ToDictionary(k => k.Key, k => k.Value) }, Json.Options);

    /// <summary>The signed header must verify and equal, field by field, the header built from the body.</summary>
    /// <param name="stored">Read from disk: a server older than the driver list kept the signed header text but dropped the body's
    /// unknown "drivers", so a body without them takes the signed ones.</param>
    static Snapshot? Validate(CatalogPush p, bool stored = false)
    {
        var pub = Convert.FromBase64String(p.SigningPublicKeyB64);
        if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(p.HeaderJson), Convert.FromBase64String(p.HeaderSigB64), pub)) return null;
        var h = JsonSerializer.Deserialize<CatalogHeader>(p.HeaderJson, Json.Options);
        if (stored && h is not null && p.Full.Drivers is null) p = p with { Full = p.Full with { Drivers = h.Drivers } };
        if (h is null || p.Full.Packages.Any(x => !SafeEntry(x))) return null;
        if (Canon(CatalogHeader.Build(p.Full, h.VaultId)) != Canon(h)) return null;
        return new(p.Full, p.HeaderJson, p.HeaderSigB64, pub, h);
    }

    public PushResult Push(CatalogPush p)
    {
        lock (_write)
        {
            Snapshot? s;
            try { s = Validate(p); }
            catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException or ArgumentException) { return PushResult.Bad; }
            if (s is null) return PushResult.Bad;
            var cur = _snap;
            if (cur != null)
            {
                if (!CryptographicOperations.FixedTimeEquals(cur.SigningPublicSpki, s.SigningPublicSpki) || s.VaultId != cur.VaultId) return PushResult.Bad;
                if (s.Header.Version <= cur.Header.Version) return PushResult.Conflict;
            }
            var plain = JsonSerializer.SerializeToUtf8Bytes(new Stored(p.HeaderJson, p.HeaderSigB64, p.SigningPublicKeyB64, p.Full), Json.Options);
            WriteAtomic(P("catalog.dat"), ProtectedData.Protect(plain, null, DataProtectionScope.LocalMachine));
            _snap = s;
            return PushResult.Ok;
        }
    }

    /// <summary>Deletes a blob no entry of the stored catalog references. A referenced one stays, so a client still downloading
    /// an old version finishes; the write lock keeps a catalog push from slipping in between the check and the delete.</summary>
    public BlobDelete DeleteBlob(string blobFile)
    {
        lock (_write)
        {
            if (_snap?.Full.Packages.Any(p => string.Equals(p.BlobFile, blobFile, StringComparison.OrdinalIgnoreCase)) == true) return BlobDelete.Referenced;
            var path = BlobPath(blobFile);
            // The build's docs go with it (best effort: orphan docs cost disk only).
            try { if (Directory.Exists(DocsDir(blobFile))) Directory.Delete(DocsDir(blobFile), true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (!File.Exists(path)) return BlobDelete.Missing;
            // A file still open (being read or scanned) cannot go yet: the caller may try again later.
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return BlobDelete.InUse; }
            return BlobDelete.Deleted;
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
