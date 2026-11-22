using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Model;

namespace Installer.Core.Vault;

/// <summary>A live login: account, machine name, machine identity (BIOS serial, else host name), since when, last heartbeat.</summary>
public sealed record LiveSession(string User, string Machine, string MachineId, DateTimeOffset Since, DateTimeOffset Beat);

/// <summary>
/// One account is open on one machine at a time. Each account has a lock file in &lt;root&gt;\sessions; the holder refreshes
/// it every minute and a lock not refreshed for <see cref="Expiry"/> is stale (crash, power loss, network drop). The same
/// machine can always take its own lock back. Never throws: if the folder cannot be written the login goes ahead unlocked
/// (degrade rather than block). Freshness compares the writer's clock with the reader's, so machines need roughly synced clocks.
/// </summary>
public sealed class SessionLocks
{
    public static readonly TimeSpan Expiry = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan BeatEvery = TimeSpan.FromMinutes(1);

    readonly string _dir;
    public SessionLocks(string root) => _dir = Path.Combine(root, "sessions");

    // File name from a hash: user names may hold characters a file name cannot.
    string FileFor(string user) => Path.Combine(_dir,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.Trim().ToLowerInvariant())))[..32] + ".lock");

    static bool Fresh(LiveSession s, DateTimeOffset now) => now - s.Beat < Expiry;
    static bool Mine(LiveSession s, string machineId) => string.Equals(s.MachineId, machineId, StringComparison.OrdinalIgnoreCase);

    static LiveSession? Load(string path)
    {
        try { return JsonSerializer.Deserialize<LiveSession>(File.ReadAllBytes(path), Json.Options); }
        catch { return null; }
    }

    void Save(string path, LiveSession s)
    {
        Directory.CreateDirectory(_dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(s, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Takes the account's lock for this machine. Returns the other machine's live session when the account is busy, else null.</summary>
    public LiveSession? TryAcquire(string user, string machine, string machineId, DateTimeOffset now)
    {
        var path = FileFor(user);
        var cur = Load(path);
        if (cur != null && Fresh(cur, now) && !Mine(cur, machineId)) return cur;
        var since = cur != null && Fresh(cur, now) ? cur.Since : now;   // re-login on the same machine keeps "since"
        try { Save(path, new LiveSession(user, machine, machineId, since, now)); } catch { }
        return null;
    }

    /// <summary>Heartbeat. Never recreates a lock an admin removed, nor steals one another machine took after ours went stale.</summary>
    public void Beat(string user, string machineId, DateTimeOffset now)
    {
        var path = FileFor(user);
        if (Load(path) is not { } cur || !Mine(cur, machineId)) return;
        try { Save(path, cur with { Beat = now }); } catch { }
    }

    /// <summary>Releases our own lock on exit; leaves another machine's lock alone.</summary>
    public void Release(string user, string machineId)
    {
        var path = FileFor(user);
        if (Load(path) is not { } cur || !Mine(cur, machineId)) return;
        try { File.Delete(path); } catch { }
    }

    /// <summary>Admin "Gỡ khóa": frees the account at once, whoever holds it.</summary>
    public void ForceRelease(string user)
    {
        try { File.Delete(FileFor(user)); } catch { }
    }

    public IReadOnlyList<LiveSession> Active(DateTimeOffset now)
    {
        try
        {
            if (!Directory.Exists(_dir)) return Array.Empty<LiveSession>();
            return Directory.EnumerateFiles(_dir, "*.lock").Select(Load).OfType<LiveSession>().Where(s => Fresh(s, now)).ToList();
        }
        catch { return Array.Empty<LiveSession>(); }
    }
}
