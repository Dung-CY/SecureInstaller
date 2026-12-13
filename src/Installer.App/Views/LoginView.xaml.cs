using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is LoginViewModel vm)
            {
                PwBox.Password = vm.Password;
                vm.PropertyChanged += (_, a) =>
                {
                    if (a.PropertyName == nameof(LoginViewModel.Password) && PwBox.Password != vm.Password)
                        PwBox.Password = vm.Password;
                    if (a.PropertyName == nameof(LoginViewModel.IsBusy)) Dispatcher.BeginInvoke(FocusField, DispatcherPriority.Input);   // once the form or the card shows
                };
            }
        };
        Loaded += (_, _) => FocusField();
    }

    /// <summary>The user name at the start, the password once a name is there (a failed login), the card while it runs.</summary>
    private void FocusField()
    {
        if (DataContext is not LoginViewModel vm) return;
        Control field = vm.IsBusy ? Progress : vm.Username.Length == 0 ? UserBox : PwBox;
        field.Focus();
    }

    private void PwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm) vm.Password = PwBox.Password;
    }
}
