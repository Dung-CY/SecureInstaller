using System.Runtime.CompilerServices;
using Installer.Core.Platform;
using Installer.Core.Server;

namespace Installer.App;

internal static class Program
{
    /// <summary>The update runs without WPF: no window, and no need for the native DLLs it may have to replace.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        var first = args.Length > 0 ? args[0] : "";
        if (first == SelfUpdate.SelfCheckArg) return SelfCheck();
        if (first == BackgroundRun.Arg) return Background.Run();
        if (first == BackgroundRun.RegisterArg) return Background.Register() ? 0 : 1;
        CrashLog.Errors = new ErrorQueue(ErrorQueue.DefaultPath);
        var host = UpdateHost.Real(ex => CrashLog.Report(ex, "update"));
        if (first == SelfUpdate.ApplyArg) return SelfUpdate.RunApply(args, Environment.ProcessPath ?? "", host);
        if (!SelfUpdate.ResumeBeforeWindow(AppContext.BaseDirectory, args, host)) RunApp();
        return 0;
    }

    // Not inlined: compiling Main must not load the WPF types.
    [MethodImpl(MethodImplOptions.NoInlining)] private static int SelfCheck() => App.SelfCheck();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void RunApp() => App.Main();
}
