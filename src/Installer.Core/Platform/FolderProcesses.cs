using System.Diagnostics;

namespace Installer.Core.Platform;

/// <summary>Programs running from a folder the app is about to overwrite or delete (UniKey sits in the tray and locks
/// UniKeyNT.exe, so a zip install or uninstall failed with "file in use").</summary>
public static class FolderProcesses
{
    /// <summary>Stops every process whose exe lies under <paramref name="dir"/>; returns their exe paths (distinct).
    /// A process whose path cannot be read is matched by exe name, in this session only (never another user's). Never throws.</summary>
    public static List<string> Stop(string dir)
    {
        var stopped = new List<string>();
        string prefix;
        try { prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar; }
        catch { return stopped; }
        // a process whose path cannot be read is matched by the names of the exes in the folder instead
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            if (Directory.Exists(prefix))
                foreach (var f in Directory.EnumerateFiles(prefix, "*.exe", opts)) byName.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        }
        catch { }
        int session; using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    string? exe;
                    try { exe = p.MainModule?.FileName; }
                    catch { exe = p.SessionId == session ? byName.GetValueOrDefault(p.ProcessName) : null; }
                    if (exe is null || !exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    p.Kill();
                    p.WaitForExit(10_000);
                    if (!stopped.Contains(exe, StringComparer.OrdinalIgnoreCase)) stopped.Add(exe);
                }
                catch { }
            }
        return stopped;
    }

    /// <summary>Starts the programs again as the signed-in user (through Explorer, so not elevated like this app). Never throws.</summary>
    public static void Restart(IEnumerable<string> exes)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        foreach (var exe in exes)
            try { if (File.Exists(exe)) using (Process.Start(new ProcessStartInfo(explorer, $"\"{exe}\"") { UseShellExecute = false })) { } }
            catch { }
    }
}
