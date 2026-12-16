using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using Installer.Core.Notices;

namespace Installer.App.ViewModels;

/// <summary>One notice: the red box over the software list (<paramref name="page"/> false) or a card of the Thông báo page.</summary>
public sealed partial class NoticeBannerViewModel : ObservableObject
{
    private readonly Func<Notice, Task> _markRead;
    public Notice Notice { get; }
    private readonly bool _page;

    public NoticeBannerViewModel(Notice n, bool read, Func<Notice, Task> markRead, bool page = false)
    {
        (Notice, _isRead, _markRead, _page) = (n, read, markRead, page);
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Header)), NotifyPropertyChangedFor(nameof(CanMarkRead))] private bool _isRead;

    public string Title => Notice.Title;
    public string Body => Notice.Body;
    public bool IsImportant => Notice.Important;
    public bool CanMarkRead => !IsRead;

    /// <summary>Banner: "THÔNG BÁO TỪ QUẢN TRỊ · dd/MM/yyyy". Page card: the same plus " · QUAN TRỌNG" or " · ĐÃ ĐỌC" (read wins).</summary>
    public string Header
    {
        get
        {
            var h = "THÔNG BÁO TỪ QUẢN TRỊ · " + Notice.SentAt.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            return !_page ? h : IsRead ? h + " · ĐÃ ĐỌC" : IsImportant ? h + " · QUAN TRỌNG" : h;
        }
    }

    [RelayCommand] private Task MarkRead() => _markRead(Notice);
}
