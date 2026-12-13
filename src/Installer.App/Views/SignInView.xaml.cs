using System.Windows;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class SignInView : System.Windows.Controls.UserControl
{
    public SignInView()
    {
        InitializeComponent();
        Loaded += (_, _) => UserBox.Focus();
    }

    private void PwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SignInViewModel vm) vm.Password = PwBox.Password;
    }
}
