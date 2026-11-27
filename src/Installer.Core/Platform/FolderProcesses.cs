using System.Diagnostics;

namespace Installer.Core.Platform;

/// <summary>Programs running from a folder the app is about to overwrite or delete (UniKey sits in the tray and locks
/// UniKeyNT.exe, so a zip install or uninstall failed with "file in use").</summary>
public static class FolderProcesses
{
    /// <summary>Stops every process whose exe lies under <paramref name="dir"/>; returns their exe paths (distinct).
    /// Processes whose path cannot be read (other sessions, protected) are skipped. Never throws.</summary>
    public static List<string> Stop(string dir)
    {
        var stopped = new List<string>();
        string prefix;
        try { prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar; }
        catch { return stopped; }
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    var exe = p.MainModule?.FileName;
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
