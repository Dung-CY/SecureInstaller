using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class AdminView : UserControl
{
    private AdminViewModel? _vm;

    /// <summary>A button with a menu ("Nâng cao ▾", "+ Thêm phần mềm vào bộ"): the menu opens under it on a left click.</summary>
    private void OnMenuButton(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.DataContext = b.DataContext;
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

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
        if (a.PropertyName == nameof(AdminViewModel.NewPassword) && _vm is { NewPassword.Length: 0 } && PwBox.Password.Length != 0)
            PwBox.Clear();
        if (a.PropertyName == nameof(AdminViewModel.NewPasswordConfirm) && _vm is { NewPasswordConfirm.Length: 0 } && PwBox2.Password.Length != 0)
            PwBox2.Clear();
    }

    private void PwBox2_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AdminViewModel vm) vm.NewPasswordConfirm = PwBox2.Password;
    }

    private void PwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AdminViewModel vm) vm.NewPassword = PwBox.Password;
    }
}
