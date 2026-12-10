using System.Diagnostics;
using Installer.Core.Errors;

namespace Installer.Core.Drivers;

/// <summary>Turns what the admin picked into a folder for DriverCheck. Nothing from the driver is ever executed.</summary>
public static class DriverSource
{
    /// <summary>Folder → itself; .inf → its folder; .zip / .cab → unpacked into <paramref name="workDir"/>; .exe refused.</summary>
    public static string Prepare(string picked, string workDir)
    {
        if (Directory.Exists(picked)) return picked;
        switch (Path.GetExtension(picked).ToLowerInvariant())
        {
            case ".inf": return Path.GetDirectoryName(Path.GetFullPath(picked))!;
            case ".zip":
                Install.InstallService.ExtractZip(picked, workDir, CancellationToken.None);   // zip-slip checked there
                return workDir;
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
                return workDir;
            case ".exe": throw new UserMessageException(Strings.DriverExeRefused);
            default: throw new UserMessageException(Strings.DriverNoDeviceInf);
        }
    }
}
