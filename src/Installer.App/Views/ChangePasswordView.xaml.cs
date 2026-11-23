using System.Windows;
using System.Windows.Controls;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class ChangePasswordView : UserControl
{
    public ChangePasswordView() => InitializeComponent();

    private void Box_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ChangePasswordViewModel vm) return;
        vm.Current = CurrentBox.Password;
        vm.Next = NextBox.Password;
        vm.Confirm = ConfirmBox.Password;
    }
}
