using System.Runtime.CompilerServices;
using Installer.App.ViewModels;
using Installer.Core.Logging;
using Installer.Core.Notices;
using Installer.Core.Platform;
using Installer.Core.Vault;
using Xunit;

namespace Installer.App.Tests;

public class AdminNoticesTests
{
    readonly FakeServerAdmin _b = new();
    readonly List<string> _asked = new();
    bool _yes = true;

    async Task<AdminViewModel> Open()
    {
        var vm = new AdminViewModel(_b, () => null, () => null, q => { _asked.Add(q); return _yes; }, () => { });
        await vm.InitialLoad;
        await vm.LoadNoticesAsync();
        return vm;
    }

    static Notice N(string id, string title, List<string>? units, bool important = false) =>
        new(id, title, "nội dung", important, new(2026, 12, 15), new(2026, 12, 20), units, DateTimeOffset.Now, "sadmin");

    [Fact]
    public async Task Send_builds_draft_and_logs()
    {
        var vm = await Open();
        vm.NoticeTitle = "Cập nhật Kaspersky"; vm.NoticeBody = "Cài bản mới";
        vm.NoticeAllUnits = false;
        vm.NoticeUnits.Single(u => u.Name == "HoaBinh").IsChecked = true;
        vm.NoticeImportant = true;
        Assert.Equal(Clock.Now.Date.AddDays(7), vm.NoticeTo);
        await vm.SendNoticeCommand.ExecuteAsync(null);

        var d = Assert.Single(_b.Sent);
        Assert.Equal(("Cập nhật Kaspersky", "Cài bản mới", true), (d.Title, d.Body, d.Important));
        Assert.Equal(new[] { "HoaBinh" }, d.Units);
        Assert.Equal(DateOnly.FromDateTime(Clock.Now.Date), d.From);
        var log = Assert.Single(_b.Logs, l => l.Action == "notice-send");
        Assert.Equal("Cập nhật Kaspersky", log.Detail);
        Assert.Single(vm.NoticeTicks.Rows);
        Assert.Equal("", vm.NoticeTitle);   // the form is cleared after a send

        vm.NoticeTitle = "Tất cả"; vm.NoticeBody = "b"; vm.NoticeAllUnits = true;
        await vm.SendNoticeCommand.ExecuteAsync(null);
        Assert.Null(_b.Sent[1].Units);
    }

    [Fact]
    public async Task Send_disabled_for_empty_title_or_reversed_dates()
    {
        var vm = await Open();
        vm.NoticeBody = "b";
        Assert.False(vm.SendNoticeCommand.CanExecute(null));   // no title
        vm.NoticeTitle = "T";
        Assert.True(vm.SendNoticeCommand.CanExecute(null));
        vm.NoticeTo = vm.NoticeFrom!.Value.AddDays(-1);
        Assert.False(vm.SendNoticeCommand.CanExecute(null));
        vm.NoticeTo = vm.NoticeFrom;
        vm.NoticeAllUnits = false;                              // no unit ticked would mean "everyone"
        Assert.False(vm.SendNoticeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rows_show_units_and_read_counts()
    {
        _b.Notices.Add(new(N("a", "Một", new() { "LamThao", "HoaBinh" }, true), 500, 412));
        _b.Notices.Add(new(N("b", "Hai", null), 3, 1));
        var vm = await Open();

        var r = vm.NoticeTicks.Rows;
        Assert.Equal(new[] { 1, 2 }, r.Select(x => x.Stt));
        Assert.Equal(("LamThao, HoaBinh", "412 / 500", "15/12 – 20/12"), (r[0].UnitsText, r[0].ReadText, r[0].TimeText));
        Assert.Equal("Tất cả", r[1].UnitsText);
        Assert.True(r[0].Important);
    }

    [Fact]
    public async Task Dates_are_set_on_the_first_load_only_and_ticking_a_unit_leaves_all()
    {
        var vm = await Open();
        var picked = Clock.Now.Date.AddDays(30);
        vm.NoticeTo = picked;
        await vm.LoadNoticesAsync();   // the page is opened again
        Assert.Equal(picked, vm.NoticeTo);
        vm.CancelNoticeCommand.Execute(null);
        Assert.Equal(Clock.Now.Date.AddDays(7), vm.NoticeTo);

        Assert.True(vm.NoticeAllUnits);
        vm.NoticeUnits[0].IsChecked = true;
        Assert.False(vm.NoticeAllUnits);
    }

    [Fact]
    public async Task Unit_search_filters_the_list_and_keeps_ticks()
    {
        var vm = await Open();
        var hoa = vm.NoticeUnits.Single(u => u.Name == "HoaBinh");
        hoa.IsChecked = true;
        vm.NoticeUnitSearch = "lâm";                            // marks and case ignored
        Assert.True(vm.NoticeUnits.Single(u => u.Name == "LamThao").Shown);
        Assert.False(hoa.Shown);
        Assert.True(hoa.IsChecked);
        vm.NoticeUnitsOpen = true; vm.NoticeUnitsOpen = false;  // closing clears the search
        Assert.Equal("", vm.NoticeUnitSearch);
        Assert.All(vm.NoticeUnits, u => Assert.True(u.Shown));
    }

    [Fact]
    public async Task Revoke_asks_and_logs()
    {
        _b.Notices.Add(new(N("a", "Một", null), 1, 0)); _b.Notices.Add(new(N("b", "Hai", null), 1, 0));
        var vm = await Open();
        vm.NoticeTicks.AllChecked = true;

        _yes = false;
        await vm.RevokeNoticesCommand.ExecuteAsync(null);
        Assert.Equal("Thu hồi 2 thông báo? Máy trạm sẽ không hiện thông báo này nữa.", Assert.Single(_asked));
        Assert.DoesNotContain(_b.Calls, c => c.StartsWith("RevokeNotice"));

        _yes = true;
        await vm.RevokeNoticesCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "RevokeNotice a", "RevokeNotice b" }, _b.Calls.Where(c => c.StartsWith("RevokeNotice")));
        Assert.Equal(new[] { "Một", "Hai" }, _b.Logs.Where(l => l.Action == "notice-revoke").Select(l => l.Detail));
        Assert.Empty(vm.NoticeTicks.Rows);
    }

    [Fact]
    public async Task Notices_only_reads_no_logs_and_does_not_discard()
    {
        var vm = new AdminViewModel(_b, () => null, () => null, _ => true, () => { }, noticesOnly: true);
        await vm.InitialLoad; await vm.LoadNoticesAsync();
        Assert.Equal((0, 0), (_b.LogReads, _b.Discards));
        Assert.Equal(2, vm.NoticeUnits.Count);
    }

    [Fact]
    public async Task A_failed_first_load_is_retried_by_a_new_page_model()
    {
        _b.CatalogGate = null;
        var made = 0;
        var page = new NoticesViewModel("x", _ => Task.FromResult<IReadOnlyList<Notice>>(new List<Notice>()), () => new List<string>(), _ => Task.CompletedTask)
        {
            IsAdminPage = true,
            CreateAdmin = () => { made++; return new AdminViewModel(_b, () => null, () => null, _ => true, () => { }, noticesOnly: true); },
        };
        _b.FailCatalog = true;
        await page.LoadAsync();
        Assert.Equal(AdminViewModel.NoticesLoadFailed, page.Admin!.Error);
        _b.FailCatalog = false;
        await page.LoadAsync();
        Assert.Equal(2, made);
        Assert.Null(page.Admin!.Error);
        Assert.Equal(2, page.Admin.NoticeUnits.Count);
    }

    [Fact]
    public void Folder_mode_has_no_notices_item()
    {
        IAdminBackend folder = (FolderAdminBackend)RuntimeHelpers.GetUninitializedObject(typeof(FolderAdminBackend));
        Assert.Throws<NotSupportedException>(() => folder.ListNotices());
        Assert.Throws<NotSupportedException>(() => folder.SendNotice(new("t", "b", false, new(2026, 1, 1), new(2026, 1, 2), null)));
        Assert.Throws<NotSupportedException>(() => folder.RevokeNotice("x"));
        Assert.Equal("Gửi thông báo", new LogRow(new(DateTimeOffset.Now, "a", "h", null, "notice-send", null, null, "ok", null, null)).ActionText);
        Assert.Equal("Thu hồi thông báo", new LogRow(new(DateTimeOffset.Now, "a", "h", null, "notice-revoke", null, null, "ok", null, null)).ActionText);
    }
}
