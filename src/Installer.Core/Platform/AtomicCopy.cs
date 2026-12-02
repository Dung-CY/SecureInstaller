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
                using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    i.CopyTo(o);
                    o.Flush(true);
                }
                staged.Add((tmp, target));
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
