using System.Diagnostics;
using System.Security;
using System.Text;

namespace Installer.Core.Platform;

/// <summary>The Windows scheduled task that starts the installed program with "--background" as SYSTEM: some minutes after Windows starts,
/// then every 4 hours while it is on.</summary>
public static class BackgroundTask
{
    /// <summary>In the root folder of the Task Scheduler, so removing it leaves no empty folder. build\may-tram.wxs deletes it by this name.</summary>
    public const string Name = "SecureInstaller - Chay ngam";
    /// <summary>Raise it when the task below changes: installed PCs then register it again.</summary>
    const string Version = "v1";

    /// <summary>Registers the task when it is missing, older or starts another program.</summary>
    /// <param name="run">schtasks.exe with these arguments: exit code and output (tests pass their own).</param>
    public static void Ensure(string exe, Func<string[], (int Code, string Text)>? run = null, string? workDir = null)
    {
        run ??= Schtasks;
        var now = run(["/Query", "/TN", Name, "/XML"]);
        if (now.Code == 0 && now.Text.Contains(Mark(exe), StringComparison.OrdinalIgnoreCase)) return;
        // what is in the file runs as SYSTEM: only administrators may write it meanwhile
        using var ws = Install.TempWorkspace.Create(workDir);
        var file = Path.Combine(ws.Path, "task.xml");
        // Spread over 10 minutes: every PC of the network starts at the same time in the morning.
        File.WriteAllText(file, Xml(exe, TimeSpan.FromSeconds(180 + Random.Shared.Next(600))), Encoding.Unicode);
        var r = run(["/Create", "/TN", Name, "/XML", file, "/F"]);
        if (r.Code != 0) throw new InvalidOperationException($"schtasks /Create: {r.Code} {r.Text}");
    }

    static string Mark(string exe) => $"<Description>{Version} {SecurityElement.Escape(exe)}</Description>";

    /// <summary>Three triggers because a PC shut down with Fast Startup does not "boot" the next morning: the boot event 27 is written on
    /// every start, and the clock trigger covers a PC that only sleeps.</summary>
    internal static string Xml(string exe, TimeSpan delay)
    {
        var after = System.Xml.XmlConvert.ToString(delay);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>{Mark(exe)}</RegistrationInfo>
              <Triggers>
                <TimeTrigger><Repetition><Interval>PT4H</Interval></Repetition><StartBoundary>2026-01-01T{delay.Minutes / 4:00}:{delay.Minutes * 4:00}:00</StartBoundary></TimeTrigger>
                <BootTrigger><Delay>{after}</Delay></BootTrigger>
                <EventTrigger><Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="System"&gt;&lt;Select Path="System"&gt;*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription><Delay>{after}</Delay></EventTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>{Server.BackgroundRun.Arg}</Arguments></Exec></Actions>
            </Task>
            """;
    }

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
