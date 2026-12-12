using System.Diagnostics;
using Installer.Core.Errors;

namespace Installer.Core.Drivers;

/// <summary>Turns what the admin picked into a folder for DriverCheck. Nothing from the driver is ever executed.</summary>
public static class DriverSource
{
    /// <summary>Folder → itself; .inf → its folder; .zip / .cab → unpacked into <paramref name="workDir"/>, giving the folder in it that holds the driver; .exe refused.</summary>
    public static string Prepare(string picked, string workDir)
    {
        if (Directory.Exists(picked)) return picked;
        switch (Path.GetExtension(picked).ToLowerInvariant())
        {
            case ".inf": return Path.GetDirectoryName(Path.GetFullPath(picked))!;
            case ".zip":
                Install.InstallService.ExtractZip(picked, workDir, CancellationToken.None);   // zip-slip checked there
                return DriverFolder(workDir);
            case ".cab":
                Directory.CreateDirectory(workDir);
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "expand.exe"))
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-F:*", picked, workDir }) psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi)!)
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode != 0) throw new UserMessageException(Strings.DriverNoDeviceInf);
                }
                return DriverFolder(workDir);
            case ".exe": throw new UserMessageException(Strings.DriverExeRefused);
            default: throw new UserMessageException(Strings.DriverNoDeviceInf);
        }
    }

    /// <summary>An archive made from a folder has no .inf at its top: then the one folder directly holding a printer/scanner .inf.
    /// None or several = the top, which DriverCheck refuses.</summary>
    static string DriverFolder(string top)
    {
        if (Directory.EnumerateFiles(top, "*.inf").Any()) return top;
        var dirs = Directory.EnumerateFiles(top, "*.inf", SearchOption.AllDirectories)
            .Where(f => DriverCheck.IsDeviceClass(InfFile.Parse(File.ReadAllText(f)).Class))
            .Select(f => Path.GetDirectoryName(f)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return dirs.Count == 1 ? dirs[0] : top;
    }
}
