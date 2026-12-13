using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Installer.App.ViewModels;

/// <summary>
/// "Đổi mật khẩu" for the logged-in account (any account except a guest). The current password must be right;
/// <paramref name="change"/> returns null on success or the message to show.
/// </summary>
public sealed partial class ChangePasswordViewModel(string username, Func<string, string, string?> change, Action onBack, bool forced = false) : ObservableObject
{
    /// <summary>First login with a password the admin set: the screen says it must be changed.</summary>
    public bool IsForced { get; } = forced;
    public string Username { get; } = username;
    public string Title => "Đổi mật khẩu — " + Username;

    // Set from the PasswordBoxes by the view (they cannot be bound).
    public string Current { get; set; } = "";
    public string Next { get; set; } = "";
    public string Confirm { get; set; } = "";

    [ObservableProperty] private string? _error;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Done))] private string? _status;
    public bool Done => Status is not null;
    /// <summary>The change runs off the UI thread (a server call may take a while).</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(BackCommand))] private bool _isBusy;

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null; Status = null;
        if (Current.Length == 0) { Error = "Nhập mật khẩu hiện tại"; return; }
        if (Next.Length == 0) { Error = "Nhập mật khẩu mới"; return; }
        if (Next != Confirm) { Error = "Mật khẩu nhập lại không khớp"; return; }
        if (Next == Current) { Error = "Mật khẩu mới phải khác mật khẩu hiện tại"; return; }
        string? err;
        IsBusy = true;
        try { var (c, n) = (Current, Next); err = await Task.Run(() => change(c, n)); }
        finally { IsBusy = false; }
        if (err is not null) { Error = err; return; }
        Status = "Đã đổi mật khẩu. Lần đăng nhập sau dùng mật khẩu mới.";
        if (IsForced) onBack();   // the first login goes on by itself; the text stays for a login that fails and comes back here
    }

    /// <summary>Not while the change runs: leaving a forced change logs out, which would cut a server admin's key upload short.</summary>
    private bool CanBack() => !IsBusy;
    [RelayCommand(CanExecute = nameof(CanBack))] private void Back() => onBack();
}
