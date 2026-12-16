using System.Windows;
using Installer.App.ViewModels;

namespace Installer.App.Views;

/// <summary>Modal window for a <see cref="DialogViewModel"/>; the view model closes it (true = confirmed).</summary>
public partial class DialogWindow : Window
{
    public DialogWindow(DialogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // the fix-help box is a short message, not a list: as tall as its text
        if (vm is FixHelpViewModel or EditPendingViewModel or CreateUnitAccountsViewModel or ChangeSignerViewModel or RepairResultViewModel or MarkFixedViewModel or SetUnitViewModel or ChangeUnitViewModel) { Width = 600; MinWidth = 0; MinHeight = 0; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; }
        if (vm is SignInViewModel) { Width = 900; MinWidth = 0; MinHeight = 0; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; }
        if (vm is DriverMachinesViewModel) { Width = 720; Height = 560; MinWidth = 0; }   // two columns: no need for the wide list window
        if (vm is SupportPackViewModel) { Width = 900; Height = 700; }
        if (vm is ConfirmRemoveViewModel) { Width = 600; MinWidth = 0; MinHeight = 0; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; }
        if (vm is RepairResultViewModel) Background = (System.Windows.Media.Brush)FindResource("CardBrush");   // its soft rows need the lighter surface
        var closed = false;   // Esc reaches both an IsCancel button and the handler below: close once
        vm.Close = ok => { if (closed) return; closed = true; DialogResult = ok; };
        // Esc closes the dialog (as Hủy / Đóng) unless a control used it first, e.g. an open drop-down
        AddHandler(KeyDownEvent, new System.Windows.Input.KeyEventHandler((_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || e.Handled) return;
            vm.Close?.Invoke(false);
            e.Handled = true;
        }));
    }

    /// <summary>Shows <paramref name="vm"/> over the main window; true when the dialog was confirmed.</summary>
    public static bool Show(object vm) =>
        vm is DialogViewModel d && Dim.While(() =>
        {
            var owner = Application.Current.MainWindow;
            var w = new DialogWindow(d) { Owner = owner };
            // machine lists (up to ~10,000 rows): nearly the whole window instead of 1120 × 640 (approved mockup 20, 15-12)
            if (vm is MasterDataViewModel or RemovedMachinesViewModel or DuplicateMachinesViewModel or TransferToRepairViewModel && owner is { ActualWidth: > 0 })
                (w.Width, w.Height) = (Math.Max(w.Width, owner.ActualWidth - 80), Math.Max(w.Height, owner.ActualHeight - 60));
            return w.ShowDialog() == true;
        });
}
