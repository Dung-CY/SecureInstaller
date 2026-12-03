using Installer.Core.Platform;

namespace Installer.App;

internal static class Program
{
    /// <summary>"--apply-update" runs without WPF: no window, and no need for the native DLLs it may have to replace.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == SelfUpdate.ApplyArg)
            return SelfUpdate.RunApply(args, Environment.ProcessPath ?? "", UpdateHost.Real(ex => CrashLog.Append(ex)));
        App.Main();
        return 0;
    }
}
