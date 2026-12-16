using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Installer.Core.Notices;

namespace Installer.App.ViewModels;

/// <summary>"Thông báo" (server mode, every account): the notices of the last 30 days, unread first, and the red boxes over the software
/// list. Marking read in either place updates both and the side badge.</summary>
public sealed partial class NoticesViewModel : ObservableObject
{
    public const string Empty = "Chưa có thông báo nào trong 30 ngày gần nhất.";

    private readonly Func<int, Task<IReadOnlyList<Notice>>> _fetch;
    private readonly Func<IReadOnlyList<string>> _marks;
    private readonly Func<Notice, Task> _record;
    private readonly HashSet<string> _read = new();

    /// <param name="fetch">days → notices (30 = the page, 0 = the ones still current). Throwing = none.</param>
    /// <param name="marks">ids this PC has already marked read.</param>
    /// <param name="record">writes the mark and sends it; a failure is not the user's business.</param>
    /// <param name="banners">the list screen's collection, filled and emptied here.</param>
    public NoticesViewModel(string? unit, Func<int, Task<IReadOnlyList<Notice>>> fetch, Func<IReadOnlyList<string>> marks, Func<Notice, Task> record,
        ObservableCollection<NoticeBannerViewModel>? banners = null)
    {
        (Unit, _fetch, _marks, _record, Banners) = (unit, fetch, marks, record, banners ?? new());
    }

    public string? Unit { get; }
    /// <summary>True once the session that made this page is over: a late answer then writes nothing.</summary>
    public Func<bool> Stale { get; set; } = () => false;
    /// <summary>The server admin's page: the send form and the sent list (mockup 29a), driven by <see cref="Admin"/>.</summary>
    public bool IsAdminPage { get; set; }
    /// <summary>Makes the admin side of the page; called once, when the page first opens.</summary>
    public Func<AdminViewModel>? CreateAdmin { get; set; }
    [ObservableProperty] private AdminViewModel? _admin;
    public ObservableCollection<NoticeBannerViewModel> Cards { get; } = new();
    public ObservableCollection<NoticeBannerViewModel> Banners { get; }

    public string Subtitle => IsAdminPage ? "Gửi thông báo tới máy trạm. Máy nhận ở lần chạy ngầm kế tiếp (tối đa 4 giờ) hoặc khi mở chương trình."
        : (Unit is { Length: > 0 } u ? $"Thông báo quản trị gửi tới đơn vị {u}" : "Thông báo quản trị gửi tới máy này") + " trong 30 ngày gần nhất. Chưa đọc nằm trên cùng.";
    public bool IsEmpty => Cards.Count == 0;
    public int UnreadCount => Cards.Count(c => !c.IsRead);
    /// <summary>The side badge: the unread count, null when none.</summary>
    public string? Badge => UnreadCount is > 0 and var n ? n.ToString() : null;

    private void Changed() { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(UnreadCount)); OnPropertyChanged(nameof(Badge)); }

    public async Task LoadAsync()
    {
        if (IsAdminPage)
        {
            // a failed first load leaves the page unusable: build it again
            if (Admin is { InitialLoad.IsCompleted: true, IsLoaded: false }) Admin = null;
            if (Admin is null && CreateAdmin is { } make) Admin = make();
            if (Admin is { } a && !Stale()) await a.LoadNoticesAsync();
            return;
        }
        IReadOnlyList<Notice> page, current;
        try
        {
            var (a, b) = (_fetch(30), _fetch(0));
            (page, current) = (await a, await b);
        }
        catch (Exception) { return; }   // an old server, no network: no box and no error
        if (Stale()) return;
        var done = _marks().ToHashSet();
        _read.UnionWith(done);
        Cards.Clear(); Banners.Clear();
        foreach (var n in page.OrderBy(n => _read.Contains(n.Id)).ThenByDescending(n => n.SentAt))
            Cards.Add(new(n, _read.Contains(n.Id), MarkReadAsync, page: true));
        foreach (var n in current.Where(n => !_read.Contains(n.Id)).OrderByDescending(n => n.SentAt))
            Banners.Add(new(n, false, MarkReadAsync));
        Changed();
    }

    /// <summary>Once per notice: the mark and the send happen on the first press only.</summary>
    public async Task MarkReadAsync(Notice n)
    {
        if (!_read.Add(n.Id)) return;
        foreach (var c in Cards.Where(c => c.Notice.Id == n.Id)) c.IsRead = true;
        foreach (var b in Banners.Where(b => b.Notice.Id == n.Id).ToList()) Banners.Remove(b);
        // the page keeps unread above read at the next load; the card stays where it is until then
        Changed();
        try { await _record(n).ConfigureAwait(false); } catch (Exception) { /* the mark file stays; the background run sends it */ }
    }
}
