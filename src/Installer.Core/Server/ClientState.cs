using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>What this machine has already seen of one server: the highest catalog, server list and app versions (floors, never
/// lowered) and the log entries still to send. client-state.dat (DPAPI LocalMachine) keeps one record per signing public key of
/// server.json, so another server starts from empty floors and never gets the logs written for this one; those wait here until
/// this machine uses their server again.</summary>
public sealed class ClientState
{
    public const string FileName = "client-state.dat";

    sealed record Stored(int CatalogVersion, int ConfigVersion, string? AppVersion, List<LogUpload>? UnsentLogs);

    readonly byte[] _pub;
    readonly string _key, _dir;
    Func<string, bool> _verify = _ => true;
    /// <summary>Ids of the logs on disk when last read or saved: a save tells from them what this object added or sent.</summary>
    HashSet<string> _known = new();

    public int CatalogVersion { get; set; }
    public int ConfigVersion { get; set; }
    public string? AppVersion { get; set; }
    public List<LogUpload> UnsentLogs { get; private set; } = new();

    ClientState(byte[] signingPublicSpki, string dir) { _pub = signingPublicSpki; _key = Convert.ToBase64String(signingPublicSpki); _dir = dir; }

    /// <summary>Never throws: a missing, damaged or unreadable file gives an empty state. So does a folder that is not trusted: any local
    /// account can make a valid DPAPI LocalMachine file and plant floors or logs there; the next save quarantines that folder.</summary>
    /// <param name="verify">Is the folder trusted? Default: SecureDirectory.VerifyChain.</param>
    public static ClientState Load(byte[] signingPublicSpki, string? dir = null, Func<string, bool>? verify = null)
    {
        var s = new ClientState(signingPublicSpki, dir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller"));
        s._verify = verify ?? (p => SecureDirectory.VerifyChain(p, SecureDirectory.IsElevated()));
        try
        {
            if (!File.Exists(s.FilePath)) return s;
            if (!s._verify(s._dir)) return s;
            using var held = s.Lock();   // not while another process replaces the file; without the lock, read anyway
            if (s.ReadAll().GetValueOrDefault(s._key) is { } st) s.Take(st);
        }
        catch (Exception) { }
        return s;
    }

    /// <summary>The catalog, checked against the pinned key first; then one older than the floor is refused as tampered and a newer
    /// one raises the floor. A floor that cannot be saved is only logged.</summary>
    public Catalog OpenCatalog(CatalogView view, Action<Exception>? log = null)
    {
        var c = CatalogHeader.Open(view, _pub);
        if (c.Version < CatalogVersion)
            throw new VaultTamperedException(string.Format(Strings.CatalogRolledBack, c.Version, CatalogVersion)) { ShowMessage = true };
        RaiseCatalog(c.Version, log);
        return c;
    }

    public void RaiseCatalog(int version, Action<Exception>? log = null)
    {
        if (version <= CatalogVersion) return;
        CatalogVersion = version;
        Save(log);
    }

    /// <summary>Merges with what is on disk under a lock (two programs may run at once): floors only go up, logs another process
    /// added stay, logs either side sent are gone. This object then holds the merged values. Never throws: false when nothing was saved.</summary>
    public bool Save(Action<Exception>? log = null)
    {
        try
        {
            SecureDirectory.CreateProtected(_dir, SecureDirectory.IsElevated());
            using var held = Lock() ?? throw new IOException("client-state.lock is busy or not writable.");
            var all = ReadAll();   // a file that is there but cannot be read now fails the save: its floors must not be overwritten
            var found = all.GetValueOrDefault(_key);
            var disk = found ?? new Stored(0, 0, null, null);
            // no record (file deleted, damaged or quarantined): the logs missing from disk were not sent by another process
            var known = found is null ? new HashSet<string>() : _known;
            var logs = disk.UnsentLogs ?? new();
            var mineBy = UnsentLogs.DistinctBy(l => l.Id).ToDictionary(l => l.Id);
            var mine = mineBy.Keys;
            var merged = new Stored(Math.Max(disk.CatalogVersion, CatalogVersion), Math.Max(disk.ConfigVersion, ConfigVersion),
                Higher(disk.AppVersion, AppVersion),
                logs.Where(l => mine.Contains(l.Id) || !known.Contains(l.Id)).Select(l => mineBy.GetValueOrDefault(l.Id) ?? l)   // this side's copy wins (its report body may be trimmed)

                    .Concat(UnsentLogs.Where(l => !known.Contains(l.Id))).DistinctBy(l => l.Id).ToList());
            all[_key] = merged;
            AtomicCopy.Write(FilePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all, Json.Options), null, DataProtectionScope.LocalMachine));
            Take(merged);
            return true;
        }
        catch (Exception ex)
        {
            try { log?.Invoke(ex); } catch { }
            return false;
        }
    }

    /// <summary>Writes one log entry to the file now, through its own Load + add + Save, so it is safe to call while this object is
    /// in use elsewhere (Save's merge keeps what other writers added). This object is not changed; call <see cref="Refresh"/> to see it.
    /// Costs a read and a write of the whole file. Never throws: false when it could not be saved.</summary>
    public bool AppendLog(LogUpload u, Action<Exception>? log = null)
    {
        var s = Load(_pub, _dir, _verify);
        s.UnsentLogs.Add(u);
        return s.Save(log);
    }

    /// <summary>Takes in the logs other writers added to the file and drops the ones they sent; logs this object holds only in memory
    /// (a failed save) stay. Never throws; an untrusted folder or unreadable file changes nothing.</summary>
    public void Refresh()
    {
        try
        {
            if (!File.Exists(FilePath) || !_verify(_dir)) return;
            using var held = Lock();
            if (ReadAll().GetValueOrDefault(_key)?.UnsentLogs is not { } disk) return;
            var diskIds = disk.Select(l => l.Id).ToHashSet();
            UnsentLogs.RemoveAll(l => _known.Contains(l.Id) && !diskIds.Contains(l.Id));
            var have = UnsentLogs.Select(l => l.Id).ToHashSet();
            UnsentLogs.AddRange(disk.Where(l => !have.Contains(l.Id)));
            _known = diskIds;
        }
        catch (Exception) { }
    }

    string FilePath => Path.Combine(_dir, FileName);

    void Take(Stored s)
    {
        (CatalogVersion, ConfigVersion, AppVersion, UnsentLogs) = (s.CatalogVersion, s.ConfigVersion, s.AppVersion, s.UnsentLogs ?? new());
        _known = UnsentLogs.Select(l => l.Id).ToHashSet();
    }

    static string? Higher(string? disk, string? mine) =>
        mine is null ? disk : disk is null || ClientInstall.CompareVersions(mine, disk) > 0 ? mine : disk;

    /// <summary>Empty when missing or damaged; throws when the file exists but cannot be read now.</summary>
    Dictionary<string, Stored?> ReadAll()
    {
        if (!File.Exists(FilePath)) return new();
        var data = File.ReadAllBytes(FilePath);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Stored?>>(
                ProtectedData.Unprotect(data, null, DataProtectionScope.LocalMachine), Json.Options) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return new(); }
    }

    /// <summary>An exclusively opened file in the protected folder: unlike a named mutex, no unprivileged program can hold it.
    /// Null after 5 s or when the folder is not writable.</summary>
    FileStream? Lock()
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(Path.Combine(_dir, "client-state.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (sw.Elapsed < TimeSpan.FromSeconds(5)) { Thread.Sleep(20); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
