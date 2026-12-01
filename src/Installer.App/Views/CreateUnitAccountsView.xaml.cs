using System.Windows;
using System.Windows.Controls;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class CreateUnitAccountsView : UserControl
{
    public CreateUnitAccountsView() => InitializeComponent();

    // PasswordBox.Password cannot be bound.
    private void Pw_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is CreateUnitAccountsViewModel vm) vm.Password = Pw.Password;
    }

    private void Pw2_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is CreateUnitAccountsViewModel vm) vm.PasswordAgain = Pw2.Password;
    }
}
