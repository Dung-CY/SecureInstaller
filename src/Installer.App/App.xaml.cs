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

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        // Installers that reset the display (KES 14.2 restarts DWM) kill WPF's GPU render thread for good
        // (UCEERR_RENDERTHREADFAILURE, blank window); software rendering survives it. Seen on the VM 2026-12-16.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        DispatcherUnhandledException += (_, a) =>
        {
            ReportCrash(a.Exception);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) CrashLog.Report(ex, dying: a.IsTerminating);
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ReportCrash(a.Exception, show: false);
            a.SetObserved();
        };
        ErrorText.Unexpected = ErrorQueue.Shown;
        var shell = new MainViewModel();
        StartupViewModel? startup = null;
        startup = StartupViewModel.For(AppContext.BaseDirectory, e.Args, UpdateHost.Real(ex => CrashLog.Report(ex, "update")), ServerClient.Connect,
            () => { _services = null; Shutdown(); },   // handed over: OnExit cleans nothing up
            () => ShowWindow(shell),
            connect =>
            {
                if (_services is { } open)   // back from an update card: the same login screen, the name kept
                {
                    ShowWindow(open.Main);
                    _ = (open.Main.Current as LoginViewModel)?.AutoAsync();
                }
                else ShowLogin(() => new AppServices(AppContext.BaseDirectory, connect, updateFirst: startup!.FinishCheckAsync, guestFirst: true));
            });
        if (startup is null) { ShowLogin(() => new AppServices()); return; }
        if (ClientInstall.IsInstalledCopy(AppContext.BaseDirectory, ClientInstall.DefaultInstallDir)) _ = Task.Run(Background.Register);
        // Server mode: the install and a staged update come first, behind a card in the same window.
        shell.NavigateTo(startup);
        ShowWindow(shell);
        await startup.RunAsync();   // what the login screen throws reaches DispatcherUnhandledException
    }

    /// <summary>"--self-check": builds the resources, the main window, the login screen and the startup card, shows nothing and leaves nothing behind; 0 = the
    /// program can open on this machine. The dispatcher never runs, so OnStartup does not either.</summary>
    internal static int SelfCheck()
    {
        try
        {
            var app = new App();
            app.InitializeComponent();
            foreach (var page in new[] { (FrameworkElement)new MainWindow().Content, new LoginView(), new StartupView() })
            {
                page.Measure(new Size(1280, 800));
                page.Arrange(new Rect(0, 0, 1280, 800));
                new System.Windows.Media.Imaging.RenderTargetBitmap(1, 1, 96, 96, System.Windows.Media.PixelFormats.Pbgra32).Render(page);   // loads wpfgfx too
            }
            return 0;
        }
        catch (Exception ex) { CrashLog.Append(ex); return 1; }
        finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    }

    private void ShowLogin(Func<AppServices> services)
    {
        _ = Task.Run(() => { try { TempWorkspace.SweepStale(TimeSpan.FromDays(1)); } catch { } });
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
        CrashLog.Report(ex);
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
