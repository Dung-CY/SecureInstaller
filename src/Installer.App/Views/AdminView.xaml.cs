using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class AdminView : UserControl
{
    private AdminViewModel? _vm;


    public AdminView()
    {
        InitializeComponent();
        // The view is rebuilt each time the admin VM is shown again (e.g. Back from a history report),
        // so the handler is moved, not added, to avoid old views staying subscribed.
        DataContextChanged += (_, e) => Attach(e.NewValue as AdminViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as AdminViewModel);
    }

    private void Attach(AdminViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = vm;
        if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs a)
    {
        // the folder form and the server form each have a pair; both follow the view model being cleared
        if (a.PropertyName == nameof(AdminViewModel.NewPassword) && _vm is { NewPassword.Length: 0 })
            foreach (var box in new[] { PwBox, SrvPwBox }) if (box.Password.Length != 0) box.Clear();
        if (a.PropertyName == nameof(AdminViewModel.NewPasswordConfirm) && _vm is { NewPasswordConfirm.Length: 0 })
            foreach (var box in new[] { PwBox2, SrvPwBox2 }) if (box.Password.Length != 0) box.Clear();
    }

    // "Phần mềm scan": WPF changes a closed combo on the wheel, the arrows and typed letters; each change would publish the catalog.
    // Open, only Enter or a click picks.

    private void ScanApp_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } box) return;
        e.Handled = true;
        (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = box });
    }

    private void ScanApp_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } box && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            box.IsDropDownOpen = e.Handled = true;
    }

    private void ScanApp_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: false } box) box.IsDropDownOpen = e.Handled = true;
    }

    private void PwBox2_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AdminViewModel vm) vm.NewPasswordConfirm = ((PasswordBox)sender).Password;
    }

    private void PwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AdminViewModel vm) vm.NewPassword = ((PasswordBox)sender).Password;
    }
}
