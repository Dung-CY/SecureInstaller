using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        if (Installer.Core.Errors.ErrorReports.AppVersion is { } v) Title += " " + v;
        Closing += OnClosing;
        _fixedZoom = UiZoom.Load();
        SizeChanged += (_, _) => ApplyZoom();
        PreviewKeyDown += OnZoomKey;
        AddHandler(KeyDownEvent, new KeyEventHandler(OnEscape));
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ZoomToast.Visibility = Visibility.Collapsed; };
    }

    private double? _fixedZoom;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private void ApplyZoom()
    {
        var s = UiZoom.Effective(_fixedZoom, ActualWidth);
        Zoom.ScaleX = Zoom.ScaleY = s;
    }

    /// <summary>
    /// Esc closes the dialog box open on the page (the repair Hoàn thành box, the intake form, then the repair history); otherwise it presses
    /// the screen's "Quay lại" button where there is one (finished queue, Đổi mật khẩu, a re-opened scan report).
    /// Dialog windows close themselves on Esc (DialogWindow). Bubbling, so a control that handled Esc itself (an open drop-down) keeps it.
    /// </summary>
    private void OnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        System.Windows.Input.ICommand? cmd = (DataContext as MainViewModel)?.Current switch
        {
            RepairViewModel { IsCompleteOpen: true } r => r.CancelCompleteCommand,
            RepairViewModel { IsIntakeOpen: true } r => r.CancelEditCommand,
            RepairViewModel { IsHistoryOpen: true } r => r.CloseHistoryCommand,
            QueueInstallViewModel q => q.BackCommand,   // enabled only once the queue is done
            ChangePasswordViewModel c => c.BackCommand,
            ScanReportViewModel { IsReadOnly: true } s => s.ContinueCommand,   // "Quay lại"; the first scan's "Tiếp tục" is not Esc
            _ => null,
        };
        if (cmd?.CanExecute(null) != true) return;
        cmd.Execute(null);
        e.Handled = true;
    }

    /// <summary>Ctrl + / Ctrl - zoom by 10% (kept on this machine); Ctrl 0 goes back to fitting the window.</summary>
    private void OnZoomKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        int dir = e.Key switch { Key.OemPlus or Key.Add => 1, Key.OemMinus or Key.Subtract => -1, Key.D0 or Key.NumPad0 => 0, _ => 2 };
        if (dir == 2) return;
        _fixedZoom = dir == 0 ? null : UiZoom.Next(Zoom.ScaleX, dir);
        UiZoom.Save(_fixedZoom);
        ApplyZoom();
        ZoomToastText.Text = $"Cỡ chữ {Math.Round(Zoom.ScaleX * 100)}%" + (_fixedZoom is null ? " (tự động)" : "");
        ZoomToast.Visibility = Visibility.Visible;
        _toastTimer.Stop(); _toastTimer.Start();
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is MainViewModel { CloseBlockedMessage: { } msg })
        {
            e.Cancel = true;
            Dim.While(() => MessageBox.Show(msg, "SecureInstaller", MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    }
}
