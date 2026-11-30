namespace Installer.App.ViewModels;

/// <summary>A page that only shows a message (server-mode admin for now).</summary>
public sealed class NoticeViewModel(string text)
{
    public string Text { get; } = text;

    // shortcut: no DataTemplate yet, so the ContentControl shows ToString(); task 10b adds the styled page
    public override string ToString() => Text;
}
