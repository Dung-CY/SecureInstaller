using System.Windows;
using Installer.App.ViewModels;
using Installer.App.Views;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Platform;
using Installer.Core.Server;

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
        var startup = StartupViewModel.For(AppContext.BaseDirectory, e.Args, UpdateHost.Real(ex => CrashLog.Append(ex)), ServerClient.Connect,
            Shutdown, connect => ShowLogin(() => new AppServices(AppContext.BaseDirectory, connect)));
        if (startup is null) { ShowLogin(() => new AppServices()); return; }
        // Server mode: the install and the self-update come first, behind a card in the same window.
        var shell = new MainViewModel();
        shell.NavigateTo(startup);
        ShowWindow(shell);
        _ = startup.RunAsync();
    }

    private void ShowLogin(Func<AppServices> services)
    {
        try { TempWorkspace.SweepStale(TimeSpan.FromDays(1)); } catch { }
        _services = services();
        ShowWindow(_services.Main);
    }

    private void ShowWindow(MainViewModel vm)
    {
        if (MainWindow is not MainWindow window) MainWindow = window = new MainWindow();
        window.DataContext = vm;
        window.Show();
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
