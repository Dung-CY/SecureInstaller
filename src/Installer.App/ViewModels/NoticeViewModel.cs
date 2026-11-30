namespace Installer.App.ViewModels;

/// <summary>A page that only shows a message (server-mode admin for now).</summary>
public sealed class NoticeViewModel(string text, Action? logout = null)
{
    public string Text { get; } = text;
    public System.Windows.Input.ICommand LogoutCommand { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand(() => logout?.Invoke());
}
