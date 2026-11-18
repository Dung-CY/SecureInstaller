using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class RepairView : UserControl
{
    public RepairView() => InitializeComponent();

    private RepairViewModel? Vm => DataContext as RepairViewModel;

    /// <summary>↑ ↓ move through the drop-down, Enter takes the machine (or searches), Esc closes the list.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Down: vm.MoveCommand.Execute(1); e.Handled = true; break;
            case Key.Up: vm.MoveCommand.Execute(-1); e.Handled = true; break;
            case Key.Enter: vm.AcceptCommand.Execute(null); e.Handled = true; break;
            case Key.Escape: vm.CloseDropCommand.Execute(null); e.Handled = true; break;
        }
    }

    private void SearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Vm?.OpenDropCommand.Execute(null);

    /// <summary>Moving into the form below closes the drop-down.</summary>
    private void Form_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Vm?.CloseDropCommand.Execute(null);

    private void HitList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Only a click on an item takes it (not on the scrollbar).
        for (var d = e.OriginalSource as DependencyObject; d != null && d != HitList; d = VisualTreeHelper.GetParent(d))
            if (d is ListBoxItem { DataContext: MachineHit hit }) { Vm?.PickCommand.Execute(hit); return; }
    }
}
