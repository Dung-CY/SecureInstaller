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
    /// synchronous work, dispose it on the same thread (never await while holding it). Null when the wait ran out or the
    /// mutex cannot be created/opened (access denied): the caller logs it and runs from the current folder.
    /// The mutex we create gets the default owner/DACL of an elevated process. Any account can create the name first, though,
    /// and then hold it or deny it to us: so a busy or refused lock only ever skips the work, it never stops the program.</summary>
    public static IDisposable? AcquireLock(string? name = null, TimeSpan? wait = null)
    {
        Mutex m;
        try { m = new Mutex(false, name ?? DefaultLockName, out _); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { return null; }
        try { if (!m.WaitOne(wait ?? TimeSpan.FromMinutes(2))) { m.Dispose(); return null; } }
        catch (AbandonedMutexException) { }   // the previous owner died: the lock is ours
        return new Held(m);
    }

    sealed class Held(Mutex m) : IDisposable
    {
        public void Dispose() { try { m.ReleaseMutex(); } catch { } m.Dispose(); }
    }

    /// <summary>One file with the given content, by the same "name.new" and move. Throws on failure, the target then keeps its old content.</summary>
    public static void Write(string target, byte[] content)
    {
        var tmp = target + Suffix;
        try
        {
            using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                o.Write(content);
                o.Flush(true);
            }
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
            File.Move(tmp, target, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Throws on the first failure; nothing is half-written, and targets not yet moved keep their old content.</summary>
    /// <param name="progress">Fraction of the bytes staged so far, reported after each file.</param>
    /// <param name="beforeMoves">Runs once everything is staged, right before the first move; throwing there changes no target.</param>
    public static void Replace(IReadOnlyList<(string Source, string Target)> files, IProgress<double>? progress = null, Action? beforeMoves = null)
    {
        long done = 0, total = progress is null ? 0 : files.Sum(f => File.Exists(f.Source) ? new FileInfo(f.Source).Length : 0);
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
                    if (total > 0) progress!.Report((double)(done += i.Length) / total);
                }
            }
            beforeMoves?.Invoke();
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
