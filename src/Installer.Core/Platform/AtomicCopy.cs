using System.Security.AccessControl;
using System.Security.Principal;

namespace Installer.Core.Platform;

/// <summary>Copies files so a power cut or a failure never leaves a half-written file under its real name:
/// every file goes to "name.new" (flushed to disk), then each target is replaced by one atomic move, in the order given
/// (put the exe last: an exe in place then means a complete install). Reused by the self-update.</summary>
public static class AtomicCopy
{
    public const string Suffix = ".new";

    /// <summary>Deletes "*.new" leftovers of an interrupted copy under dir (reparse points are not entered).</summary>
    public static void DeleteLeftovers(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*" + Suffix))
                try { File.Delete(f); } catch { }
            foreach (var d in Directory.GetDirectories(dir))
                if (!IsReparse(d)) DeleteLeftovers(d);
        }
        catch { }
    }

    public static bool IsReparse(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    public const string DefaultLockName = @"Global\SecureInstaller.Install";

    /// <summary>One machine-wide lock for installing/updating the program files. Owned by the calling thread: take it, do
    /// synchronous work, dispose it on the same thread (never await while holding it). Null when the wait ran out.</summary>
    public static IDisposable? AcquireLock(string? name = null, TimeSpan? wait = null)
    {
        var security = new MutexSecurity();
        foreach (var w in new[] { WellKnownSidType.BuiltinUsersSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(w, null),
                MutexRights.Synchronize | MutexRights.Modify | MutexRights.ReadPermissions, AccessControlType.Allow));
        name ??= DefaultLockName;
        const MutexRights Use = MutexRights.Synchronize | MutexRights.Modify;
        Mutex m;
        try { m = MutexAcl.OpenExisting(name, Use); }
        catch (WaitHandleCannotBeOpenedException)
        {
            // MutexAcl.Create on an existing mutex asks for more rights than the ACL grants: after a creation race, open it instead.
            try { m = MutexAcl.Create(false, name, out _, security); }
            catch (UnauthorizedAccessException) { m = MutexAcl.OpenExisting(name, Use); }
        }
        try { if (!m.WaitOne(wait ?? TimeSpan.FromMinutes(2))) { m.Dispose(); return null; } }
        catch (AbandonedMutexException) { }   // the previous owner died: the lock is ours
        return new Held(m);
    }

    sealed class Held(Mutex m) : IDisposable
    {
        public void Dispose() { try { m.ReleaseMutex(); } catch { } m.Dispose(); }
    }

    /// <summary>Throws on the first failure; nothing is half-written, and targets not yet moved keep their old content.</summary>
    public static void Replace(IReadOnlyList<(string Source, string Target)> files)
    {
        var staged = new List<(string Tmp, string Target)>();
        try
        {
            foreach (var (src, target) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var tmp = target + Suffix;
                if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); }
                staged.Add((tmp, target));   // before opening: a failed write cleans its own partial file
                using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    i.CopyTo(o);
                    o.Flush(true);
                }
            }
            foreach (var (tmp, target) in staged)
            {
                if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);   // read-only would block the next upgrade
                File.Move(tmp, target, true);
            }
        }
        catch
        {
            foreach (var (tmp, _) in staged) try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}
