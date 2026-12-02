using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core;
using Installer.Core.Vault;

namespace Installer.App.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly Func<VaultStore>? _openVault;
    private readonly Action<VaultSession>? _onSuccess;
    private readonly TimeProvider _time = TimeProvider.System;
    private readonly Func<VaultSession, string?>? _admit;

    private VaultStore? _store;

    /// <param name="admit">Runs after a correct password (off the UI thread); returns a message to refuse the login
    /// (e.g. the account is open on another machine), or null to let it through.</param>
    public LoginViewModel(Func<VaultStore> openVault, Action<VaultSession> onSuccess, TimeProvider time,
        Func<VaultSession, string?>? admit = null)
    {
        _openVault = openVault; _onSuccess = onSuccess; _time = time; _admit = admit;
        try { EnsureStore(); }
        catch (Exception ex) { Error = Describe(ex); }
    }

    // ---------- Server mode ----------
    private readonly Func<string, string, ClientSession>? _signIn;
    private readonly Func<ClientSession>? _guest;
    private readonly Action<ClientSession>? _onServer;
    private readonly Func<string?>? _connectError;

    /// <param name="signIn">Logs in on the server and opens its catalog (off the UI thread).</param>
    /// <param name="guest">Guest login; null hides the guest button.</param>
    /// <param name="connectError">Checks the connection (off the UI thread): the message to show, or null when connected.</param>
    public LoginViewModel(Func<string, string, ClientSession> signIn, Func<ClientSession>? guest, Action<ClientSession> onSuccess,
        Func<string?> connectError)
    {
        _signIn = signIn; _guest = guest; _onServer = onSuccess; _connectError = connectError;
        Connecting = RetryAsync();
    }

    /// <summary>The first connection check started by the server-mode constructor.</summary>
    internal Task Connecting { get; } = Task.CompletedTask;

    /// <summary>Shows "Thử lại" while the server cannot be reached.</summary>
    [ObservableProperty] private bool _canRetry;

    /// <summary>"Thử lại": checks the connection again; true when connected.</summary>
    [RelayCommand]
    private async Task<bool> RetryAsync()
    {
        if (_connectError is null) return true;
        var err = await Task.Run(_connectError);
        if (err != null || CanRetry) Error = err;   // a message set by the caller (e.g. session lost) survives a good check
        CanRetry = err != null;
        return err == null;
    }

    /// <summary>"Mã kho …" under the login form, so a user can tell which vault this USB holds; null when it did not open.</summary>
    public string? VaultLine => _store is null ? null : "Mã kho " + VaultStore.Fingerprint(_store.Meta.SigningPublicKeyB64);

    /// <summary>Shows "Vào chế độ khách" only when an admin turned guest mode on.</summary>
    /// <summary>The note under the guest button is true of a folder vault only (a server guest sees only the packages ticked for Khách).</summary>
    public bool ShowGuestNote => _signIn == null;
    public bool GuestAvailable => _signIn != null ? _guest != null : _store?.GuestEnabled == true;

    private VaultStore EnsureStore()
    {
        if (_store is not null) return _store;
        return _store = _openVault!();
    }

    private static string Describe(Exception ex) => ex switch
    {
        VaultNotFoundException => Strings.VaultNotFound,
        VaultTamperedException => Strings.VaultTampered,
        FormatException => Strings.VaultTampered,
        BadCredentialsException => Strings.BadCredentials,
        GuestDisabledException => Strings.GuestDisabled,
        AccountLockedException l => string.Format(Strings.AccountLocked, l.Until.ToLocalTime()),
        SessionBusyException or ServerUnreachableException => ex.Message,
        _ => ErrorText.ForUser(ex)
    };

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LoginCommand), nameof(GuestLoginCommand))] private bool _isBusy;

    private bool CanLogin() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task LoginAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var user = Username;
            var pw = Password;
            Password = "";
            if (_signIn is not null)
            {
                // server unreachable: a clear error and a stop, never stale data
                if (!await RetryAsync()) return;
                var s = await Task.Run(() => _signIn(user, pw));
                CanRetry = false;
                _onServer!(s);
                return;
            }
            var now = _time.GetUtcNow();
            var session = await Task.Run(() => EnsureStore().Unlock(user, pw, now));
            if (_admit is not null && await Task.Run(() => _admit(session)) is { } refused) { Error = refused; return; }
            _onSuccess!(session);
        }
        catch (Exception ex) { Error = Describe(ex); CanRetry |= ex is ServerUnreachableException; }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task GuestLoginAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            if (_guest is not null) { if (await RetryAsync()) _onServer!(await Task.Run(_guest)); }
            else _onSuccess!(await Task.Run(() => EnsureStore().UnlockGuest()));
        }
        catch (Exception ex) { Error = Describe(ex); CanRetry |= ex is ServerUnreachableException; }
        finally { IsBusy = false; }
    }
}
