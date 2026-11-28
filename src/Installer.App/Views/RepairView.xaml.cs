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

    /// <summary>"Tiếp nhận máy" (or a click on the folded bar): open the card and start at Đơn vị.</summary>
    private void OpenIntake_Click(object sender, RoutedEventArgs e)
    {
        Vm?.OpenIntakeCommand.Execute(null);
        Dispatcher.BeginInvoke(() => UnitBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void IntakeHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (Vm is { IsIntakeOpen: false }) OpenIntake_Click(sender, e);
    }

    /// <summary>Leaving the card while it is still empty folds it back to its bar.</summary>
    private void IntakeCard_FocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Vm?.FoldIntakeIfEmpty();
    }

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

    /// <summary>Unit box: Enter takes the first matching unit, Esc closes the list.</summary>
    private void UnitBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter) { vm.AcceptUnitCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { vm.IsUnitDropOpen = false; e.Handled = true; }
    }

    private void UnitBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Vm?.CloseDropCommand.Execute(null);
        if (Vm != null) Vm.IsFilterDropOpen = false;
        Vm?.OpenUnitDropCommand.Execute(null);
    }

    private void UnitList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != UnitList; d = VisualTreeHelper.GetParent(d))
            if (d is ListBoxItem { DataContext: string unit }) { Vm?.PickUnitCommand.Execute(unit); return; }
    }

    /// <summary>Overview unit filter: Enter takes the first match, Esc closes the list.</summary>
    private void FilterUnitBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter) { vm.AcceptFilterUnitCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { vm.IsFilterDropOpen = false; e.Handled = true; }
    }

    private void FilterUnitBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Vm?.CloseDropCommand.Execute(null);
        if (Vm != null) Vm.IsUnitDropOpen = false;
        Vm?.OpenFilterDropCommand.Execute(null);
    }

    private void FilterUnitList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != FilterUnitList; d = VisualTreeHelper.GetParent(d))
            if (d is ListBoxItem { DataContext: string unit }) { Vm?.PickFilterUnitCommand.Execute(unit); return; }
    }

    private void SearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Vm != null) { Vm.IsUnitDropOpen = false; Vm.IsFilterDropOpen = false; }
        Vm?.OpenDropCommand.Execute(null);
    }

    /// <summary>Moving into the form below closes the drop-down.</summary>
    private void Form_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Vm?.CloseDropCommand.Execute(null);
        if (Vm != null) { Vm.IsUnitDropOpen = false; Vm.IsFilterDropOpen = false; }
    }

    private void HitList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Only a click on an item takes it (not on the scrollbar).
        for (var d = e.OriginalSource as DependencyObject; d != null && d != HitList; d = VisualTreeHelper.GetParent(d))
            if (d is ListBoxItem { DataContext: MachineHit hit }) { Vm?.PickCommand.Execute(hit); return; }
    }
}
