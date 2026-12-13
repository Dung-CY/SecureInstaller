using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Installer.App.ViewModels;

/// <summary>"Đăng nhập" over a guest's screen: the box stays, with the reason, until the password is right.</summary>
public sealed partial class SignInViewModel(Func<string, string, SignInViewModel.SignedIn> check) : DialogViewModel
{
    /// <param name="Enter">Ends the guest session and goes on with this one (UI thread).</param>
    /// <param name="Drop">Frees the account again: the box was closed before the answer came.</param>
    public sealed record SignedIn(Action Enter, Action Drop);

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConfirmCommand))] private bool _isBusy;

    public SignedIn? Accepted { get; private set; }
    private bool _abandoned;

    private bool CanConfirm() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        var (user, pw) = (Username, Password);
        (IsBusy, Error) = (true, null);
        try
        {
            var ok = await Task.Run(() => check(user, pw));
            if (_abandoned) { ok.Drop(); return; }
            Accepted = ok;
            Close?.Invoke(true);
        }
        catch (Exception ex) { Error = LoginViewModel.Describe(ex); }
        finally { IsBusy = false; }
    }

    /// <summary>The box is gone without a sign-in: an answer still on its way must not keep the account locked.</summary>
    public void Abandon()
    {
        _abandoned = true;
        if (Accepted is { } ok) { Accepted = null; ok.Drop(); }
    }
}
