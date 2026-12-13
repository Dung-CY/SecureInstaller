using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core;
using Installer.Core.Vault;

namespace Installer.App.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly Func<VaultStore>? _openVault;
    private readonly Func<VaultSession, Task>? _onSuccess;
    private readonly TimeProvider _time = TimeProvider.System;
    private readonly Func<VaultSession, string?>? _admit;

    private VaultStore? _store;

    /// <param name="admit">Runs after a correct password (off the UI thread); returns a message to refuse the login
    /// (e.g. the account is open on another machine), or null to let it through.</param>
    public LoginViewModel(Func<VaultStore> openVault, Func<VaultSession, Task> onSuccess, TimeProvider time,
        Func<VaultSession, string?>? admit = null, string? message = null, bool guestFirst = false, VaultSession? signedIn = null)
    {
        Error = _message = message;
        _openVault = openVault; _onSuccess = onSuccess; _time = time; _admit = admit;
        Connecting = OpenVaultAsync();
        if (signedIn != null) _auto = () => EnterAsync(null!, _ => signedIn);
        else if (guestFirst) _auto = () => EnterAsync(null!, store => store.UnlockGuest());
        _ = AutoAsync();
    }

    // ---------- Entering without a press: the guest mode the program opens in, or an account checked in the sign-in box ----------
    private Func<Task>? _auto;
    private readonly string? _message;

    /// <summary>Goes in by itself while the card shows. Guest mode off: the form shows and says nothing. Server unreachable, or an update card in
    /// between: tried again after "Thử lại" or when this screen is back.</summary>
    internal Task AutoAsync() => _auto is { } go && !IsBusy ? go() : Task.CompletedTask;

    /// <summary>Off the UI thread: a share that answers slowly must not hold up the login screen.</summary>
    private async Task OpenVaultAsync()
    {
        try { await Task.Run(EnsureStore); }
        catch (Exception ex) { Error = Describe(ex); return; }
        OnPropertyChanged(nameof(VaultLine));
        OnPropertyChanged(nameof(GuestAvailable));
    }

    // ---------- Server mode ----------
    private readonly Func<string, string, Action, ClientSession>? _signIn;
    private readonly Func<Action, ClientSession>? _guest;
    private readonly Func<ClientSession, Task>? _onServer;
    private readonly Func<string?>? _connectError;
    private readonly Func<Task<bool>>? _updateFirst;

    /// <param name="signIn">Logs in on the server and opens its catalog (off the UI thread); calls its last argument in between.</param>
    /// <param name="guest">Guest login; null hides the guest button.</param>
    /// <param name="updateFirst">Ends the update check before the password is sent; false = no login now, an update took the window.</param>
    /// <param name="message">Why the login screen is back (e.g. the session was lost).</param>
    /// <param name="connectError">Checks the connection (off the UI thread): the message to show, or null when connected.</param>
    public LoginViewModel(Func<string, string, Action, ClientSession> signIn, Func<Action, ClientSession>? guest, Func<ClientSession, Task> onSuccess,
        Func<string?> connectError, Func<Task<bool>>? updateFirst = null, string? message = null, bool guestFirst = false, Func<Action, ClientSession>? signedIn = null)
    {
        _signIn = signIn; _guest = guest; _onServer = onSuccess; (_connectError, _updateFirst) = (connectError, updateFirst);
        Error = _message = message;   // before the check starts: what the check finds comes after it
        Connecting = RetryAsync();
        if (signedIn != null) _auto = () => { _auto = null; return EnterAsync(signedIn, null!); };   // once: its sign-in is used up
        else if (guestFirst) _auto = () => EnterAsync(guest!, null!);
        _ = AutoAsync();
    }

    /// <summary>Started by the constructor: the first connection check, or the opening of the folder vault.</summary>
    internal Task Connecting { get; } = Task.CompletedTask;

    /// <summary>Shows "Thử lại" while the server cannot be reached.</summary>
    [ObservableProperty] private bool _canRetry;

    /// <summary>"Thử lại": checks the connection again and goes on to the guest mode it was opening.</summary>
    [RelayCommand]
    private async Task RetryAsync() { if (await ConnectAsync()) await AutoAsync(); }

    /// <summary>True when connected.</summary>
    private Task<bool> ConnectAsync() => _checking is { IsCompleted: false } running ? running : _checking = CheckConnectionAsync();

    /// <summary>The running check, shared: a login pressed before the server answered must not connect a second time.</summary>
    private Task<bool>? _checking;

    private async Task<bool> CheckConnectionAsync()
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

    internal static string Describe(Exception ex) => ex switch
    {
        VaultNotFoundException => Strings.VaultNotFound,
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

    /// <summary>What shows instead of the form while <see cref="IsBusy"/>; a new one for each login.</summary>
    [ObservableProperty] private CardViewModel? _card;

    private static readonly string[] ServerSteps = { Strings.StepConnect, Strings.StepAccount, Strings.StepCatalog, Strings.StepMachine };
    private static readonly string[] FolderSteps = { Strings.StepAccount, Strings.StepMachine };

    private bool CanLogin() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task LoginAsync()
    {
        _auto = null;
        var (user, pw) = (Username, Password);
        Password = "";
        await EnterAsync(accountOk => _signIn!(user, pw, accountOk), store => store.Unlock(user, pw, _time.GetUtcNow()));
        if (CanRetry) Password = pw;   // only the connection failed: nothing to type again
    }

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private Task GuestLoginAsync()
    {
        _auto = null;
        Password = "";   // a typed one is not needed, and an update card would rebuild the form without it
        return EnterAsync(accountOk => _guest!(accountOk), store => store.UnlockGuest());
    }

    private async Task EnterAsync(Func<Action, ClientSession> server, Func<VaultStore, VaultSession> folder)
    {
        if (IsBusy) return;
        var card = Card = new CardViewModel { Title = Strings.Entering };
        card.ShowSteps(_signIn is null ? FolderSteps : ServerSteps, 0);
        IsBusy = true;
        Error = null;
        try
        {
            if (_signIn is not null)
            {
                // server unreachable: a clear error and a stop, never stale data
                if (!await ConnectAsync()) return;
                // nothing secret leaves this PC before the update check has ended
                if (_updateFirst is not null && !await _updateFirst()) return;
                card.ShowSteps(ServerSteps, 1);
                IProgress<int> step = new Progress<int>(n => { if (card.Percent < 50) card.ShowSteps(ServerSteps, n); });   // never back from the last step
                var s = await Task.Run(() => server(() => step.Report(2)));
                CanRetry = false;
                if (!s.MustChangePassword) card.ShowSteps(ServerSteps, 3);   // with a temporary password there is no catalog yet
                await _onServer!(s);
                return;
            }
            await Connecting;
            Error = null;   // an opening that failed is tried again
            var (session, refused) = await Task.Run(() =>
            {
                var v = folder(EnsureStore());
                return (v, _admit?.Invoke(v));
            });
            if (refused is not null) { Error = refused; return; }
            card.ShowSteps(FolderSteps, 1);
            await _onSuccess!(session);
        }
        catch (GuestDisabledException) when (_auto != null) { _auto = null; Error = _message; }
        catch (Exception ex) { Error = Describe(ex); CanRetry |= ex is ServerUnreachableException; if (!CanRetry) _auto = null; }
        finally { IsBusy = false; }
    }
}
