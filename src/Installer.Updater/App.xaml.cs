using System.Windows;
using System.Windows.Threading;

namespace Installer.Updater;

public partial class App : Application
{
    public App() => DispatcherUnhandledException += OnUnhandled;

    // A failure the commands did not catch is shown, never a crash.
    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        global::Installer.App.Views.Dim.While(() => MessageBox.Show("Đã xảy ra lỗi không mong muốn: " + e.Exception.Message, "SecureInstaller Cập nhật",
            MessageBoxButton.OK, MessageBoxImage.Error));
    }
}
