using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Notices;
using Installer.Core.Platform;

namespace Installer.App.ViewModels;

/// <summary>One unit of the "Gửi tới" list.</summary>
public sealed partial class NoticeUnitRow(string name) : ObservableObject
{
    public string Name => name;
    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private bool _shown = true;
}

/// <summary>One sent notice of the Admin's list.</summary>
public sealed partial class NoticeRow(NoticeAdminRow row) : ObservableObject, ITickRow
{
    public NoticeAdminRow Row => row;
    public string Title => row.Notice.Title;
    public bool Important => row.Notice.Important;
    public string UnitsText => row.Notice.Units is { Count: > 0 } u ? string.Join(", ", u) : "Tất cả";
    public string TimeText => $"{row.Notice.From:dd/MM} – {row.Notice.To:dd/MM}";
    public string ReadText => $"{row.Read} / {row.Received}";
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>"Thông báo" of the server Admin (mockup 29a): the send form and the list of what was sent. The page is shown by
/// <see cref="NoticesViewModel"/> (side item), which owns one of these per session.</summary>
public partial class AdminViewModel
{
    public const string NoticesLoadFailed = "Không tải được danh sách thông báo. Mở lại mục Thông báo để thử lại.";

    /// <summary>The notices page only needs the unit list: no packages, users, logs or server tab are read.</summary>
    private async Task LoadNoticesOnlyAsync()
    {
        try { await Task.Run(() => _ = _backend.Catalog); _ready = true; }
        catch (Exception) { Error = NoticesLoadFailed; }   // _ready stays false: the page builds a new one when it opens again
    }

    private TickSet<NoticeRow>? _noticeTicks;
    public TickSet<NoticeRow> NoticeTicks => _noticeTicks ??= new(() => RevokeNoticesCommand.NotifyCanExecuteChanged());
    public ObservableCollection<NoticeUnitRow> NoticeUnits { get; } = new();

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendNoticeCommand))] private string _noticeTitle = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendNoticeCommand))] private string _noticeBody = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendNoticeCommand)), NotifyPropertyChangedFor(nameof(NoticeUnitsText))] private bool _noticeAllUnits = true;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendNoticeCommand))] private DateTime? _noticeFrom;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendNoticeCommand))] private DateTime? _noticeTo;
    [ObservableProperty] private bool _noticeImportant = true;
    [ObservableProperty] private bool _noticeUnitsOpen;
    [ObservableProperty] private string _noticeUnitSearch = "";

    // same matching as the unit filter of the other lists; hidden units keep their tick
    partial void OnNoticeUnitSearchChanged(string value)
    {
        foreach (var u in NoticeUnits) u.Shown = value.Trim() is not { Length: > 0 } q || MachinesViewModel.Has(u.Name, q);
    }

    partial void OnNoticeUnitsOpenChanged(bool value) { if (!value) NoticeUnitSearch = ""; }

    public string NoticeUnitsText => NoticeAllUnits ? "Tất cả đơn vị"
        : NoticeUnits.Where(u => u.IsChecked).Select(u => u.Name).ToList() is { Count: > 0 } n ? string.Join(", ", n) : "Chọn đơn vị…";

    /// <summary>null while the form is not fit to send (also: "not all units" with none ticked, which would mean everyone).</summary>
    private NoticeDraft? Draft()
    {
        if (NoticeFrom is not { } from || NoticeTo is not { } to) return null;
        var units = NoticeAllUnits ? null : NoticeUnits.Where(u => u.IsChecked).Select(u => u.Name).ToList();
        if (units is { Count: 0 }) return null;
        var d = new NoticeDraft(NoticeTitle.Trim(), NoticeBody.Trim(), NoticeImportant, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to), units);
        return NoticeDraft.Check(d) is null ? d : null;
    }

    private bool CanSendNotice() => _ready && !IsBusy && Draft() is not null;
    private bool CanRevokeNotices() => _ready && !IsBusy && NoticeTicks.TickedCount > 0;

    private void OnNoticeUnitChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (s is NoticeUnitRow { IsChecked: true } && NoticeAllUnits) NoticeAllUnits = false;   // ticking one unit leaves "Tất cả đơn vị"
        OnPropertyChanged(nameof(NoticeUnitsText)); SendNoticeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Reads the units and the sent list (the server call runs off the UI thread); a ticked unit stays ticked.</summary>
    public async Task LoadNoticesAsync()
    {
        await InitialLoad;
        if (!_ready) return;
        if (NoticeFrom is null) { NoticeFrom = Clock.Now.Date; NoticeTo = Clock.Now.Date.AddDays(7); }   // first load only; Hủy and a send reset them (a session can span midnight)
        var ticked = NoticeUnits.Where(u => u.IsChecked).Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var u in NoticeUnits) u.PropertyChanged -= OnNoticeUnitChanged;
        NoticeUnits.Clear();
        foreach (var name in _backend.Catalog.Units ?? new())
        {
            var row = new NoticeUnitRow(name) { IsChecked = ticked.Contains(name) };
            row.PropertyChanged += OnNoticeUnitChanged;
            NoticeUnits.Add(row);
        }
        try
        {
            var rows = await Task.Run(() => _backend.ListNotices());
            NoticeTicks.Show(rows.Select(r => new NoticeRow(r)));
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    private LogEntry NoticeLog(string action, string detail) =>
        new(Clock.Now, _backend.Username, Environment.MachineName, null, action, null, null, "ok", null, detail);

    [RelayCommand(CanExecute = nameof(CanSendNotice))]
    private async Task SendNotice()
    {
        if (Draft() is not { } d) return;
        var ok = await Run(() =>
        {
            _backend.SendNotice(d);
            try { _backend.WriteLog(NoticeLog("notice-send", d.Title)); } catch (Exception) { /* the notice is out; a missing log line is not worth an error */ }
        }, "Đã gửi thông báo");
        if (ok) CancelNotice();
        await LoadNoticesAsync();
    }

    [RelayCommand]
    private void CancelNotice()
    {
        NoticeTitle = ""; NoticeBody = ""; NoticeAllUnits = true; NoticeImportant = true;
        NoticeFrom = Clock.Now.Date; NoticeTo = Clock.Now.Date.AddDays(7);
        foreach (var u in NoticeUnits) u.IsChecked = false;
    }

    [RelayCommand(CanExecute = nameof(CanRevokeNotices))]
    private async Task RevokeNotices()
    {
        var rows = NoticeTicks.Ticked.Select(r => r.Row.Notice).ToList();
        if (!_confirm($"Thu hồi {rows.Count} thông báo? Máy trạm sẽ không hiện thông báo này nữa.")) return;
        await Run(() =>
        {
            foreach (var n in rows)
            {
                _backend.RevokeNotice(n.Id);
                try { _backend.WriteLog(NoticeLog("notice-revoke", n.Title)); } catch (Exception) { }
            }
        }, $"Đã thu hồi {rows.Count} thông báo");
        await LoadNoticesAsync();
    }
}
