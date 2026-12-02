using System.Diagnostics;
using System.IO;
using System.Windows;
using Installer.App.Views;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Platform;

namespace Installer.App;

public partial class App : Application
{
    private AppServices? _services;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, a) =>
        {
            ReportCrash(a.Exception);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) ReportCrash(ex, show: false);
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ReportCrash(a.Exception, show: false);
            a.SetObserved();
        };
        if (InstallToProgramFiles(e.Args)) { Shutdown(); return; }
        try { TempWorkspace.SweepStale(TimeSpan.FromDays(1)); } catch { }
        _services = new AppServices();
        var window = new MainWindow { DataContext = _services.Main };
        MainWindow = window;
        window.Show();
    }

    /// <summary>Server mode only: ClientInstall decides; when the installed exe should run, start it with the same args.
    /// Any failure is logged and the program keeps running from where it is.</summary>
    private static bool InstallToProgramFiles(string[] args)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return false;
            if (!ClientInstall.InstallIfNeeded(Path.GetDirectoryName(exe)!, ClientInstall.DefaultInstallDir, log: ex => CrashLog.Append(ex))) return false;
            var target = ClientInstall.DefaultInstallDir;
            var psi = new ProcessStartInfo(Path.Combine(target, ClientInstall.ExeName)) { UseShellExecute = false, WorkingDirectory = target };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var _ = Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            CrashLog.Append(ex);
            return false;
        }
    }

    private static void ReportCrash(Exception ex, bool show = true)
    {
        CrashLog.Append(ex);
        if (!show) return;
        try
        {
            Views.Dim.While(() => MessageBox.Show($"Đã xảy ra lỗi không mong muốn: {ErrorText.ForUser(ex)}", "SecureInstaller",
                MessageBoxButton.OK, MessageBoxImage.Error));
        }
        catch { }
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        if (_services is null) return;   // handed over to the installed copy: no temp cleanup, no "net use" drop
        try { _services?.Shutdown(); } catch { }
        try { InstallService.CleanupDocs(); } catch { }
        Installer.Core.Platform.ExitCleanup.Start();
    }
}
