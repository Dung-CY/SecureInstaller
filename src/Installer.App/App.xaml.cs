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

    /// <summary>Server mode only: a copy outside Program Files installs itself and starts the installed exe.
    /// Any failure is logged and the program keeps running from where it is.</summary>
    private static bool InstallToProgramFiles(string[] args)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return false;
            var dir = Path.GetDirectoryName(exe)!;
            var target = ClientInstall.DefaultInstallDir;
            if (!File.Exists(Path.Combine(dir, Installer.Core.Server.ServerConfig.FileName))
                || ClientInstall.IsInstalledCopy(dir, target)) return false;
            if (!ClientInstall.InstalledIsSameOrNewer(exe, target))
            {
                ClientInstall.CopyProgram(dir, target);
                ClientInstall.CreateShortcuts(Path.Combine(target, Path.GetFileName(exe)), log: ex => CrashLog.Append(ex));
            }
            Process.Start(new ProcessStartInfo(Path.Combine(target, Path.GetFileName(exe)))
            {
                UseShellExecute = false,
                WorkingDirectory = target,
                Arguments = string.Join(" ", args.Select(a => $"\"{a}\"")),
            });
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
        try { _services?.Shutdown(); } catch { }
        try { InstallService.CleanupDocs(); } catch { }
        Installer.Core.Platform.ExitCleanup.Start();
    }
}
