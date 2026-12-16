using System.Diagnostics;
using System.Security;
using System.Text;

namespace Installer.Core.Platform;

/// <summary>The scheduled task that starts the corner-box notifier (SecureInstaller.ThongBao.exe) for whoever is logged on: at logon, then every 4 hours.
/// Runs as the Users group without elevation: a box must show on the user's desktop.</summary>
public static class NoticeTask
{
    /// <summary>build\may-tram.wxs deletes it by this name.</summary>
    public const string Name = "SecureInstaller - Thong bao";
    /// <summary>Raise it when the task below changes: installed PCs then register it again.</summary>
    const string Version = "v1";

    public static void Ensure(string exe, Func<string[], (int Code, string Text)>? run = null, string? workDir = null)
    {
        run ??= Schtasks;
        var now = run(["/Query", "/TN", Name, "/XML"]);
        if (now.Code == 0 && now.Text.Contains(Mark(exe), StringComparison.OrdinalIgnoreCase)) return;
        using var ws = Install.TempWorkspace.Create(workDir);
        var file = Path.Combine(ws.Path, "task.xml");
        File.WriteAllText(file, Xml(exe), Encoding.Unicode);
        var r = run(["/Create", "/TN", Name, "/XML", file, "/F"]);
        if (r.Code != 0) throw new InvalidOperationException($"schtasks /Create: {r.Code} {r.Text}");
    }

    static string Mark(string exe) => $"<Description>{Version} {SecurityElement.Escape(exe)}</Description>";

    internal static string Xml(string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>{Mark(exe)}</RegistrationInfo>
          <Triggers>
            <LogonTrigger><Delay>PT1M</Delay></LogonTrigger>
            <TimeTrigger><Repetition><Interval>PT4H</Interval></Repetition><StartBoundary>2026-01-01T00:00:00</StartBoundary></TimeTrigger>
          </Triggers>
          <Principals><Principal id="Users"><GroupId>S-1-5-32-545</GroupId><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Users"><Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec></Actions>
        </Task>
        """;

    static (int, string) Schtasks(string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text + err.GetAwaiter().GetResult());
    }
}
