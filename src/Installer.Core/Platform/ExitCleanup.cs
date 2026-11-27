using System.Diagnostics;

namespace Installer.Core.Platform;

/// <summary>On app exit (user request 2026-11-27): a hidden cmd, left running after the app closes, empties the temp folder and
/// the "recent files" list and drops the network connections opened in this (elevated) session. Never throws.</summary>
public static class ExitCleanup
{
    /// <summary>Waits ~2 s so the app's own files are unlocked; every step is quiet and a file in use is simply skipped.</summary>
    public const string Arguments = @"/d /c ping -n 3 127.0.0.1 >nul"
        + @" & del /a /s /f /q ""%TEMP%\*"" >nul 2>&1"
        + @" & del /a /s /f /q ""%APPDATA%\Microsoft\Windows\Recent\*"" >nul 2>&1"
        + @" & net use * /delete /y >nul 2>&1";

    public static void Start()
    {
        try
        {
            var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            using var _ = Process.Start(new ProcessStartInfo(cmd, Arguments) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { }
    }
}
