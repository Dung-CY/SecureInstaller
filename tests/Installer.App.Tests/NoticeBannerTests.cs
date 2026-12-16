using System.IO;
using System.Net.Http;
using Installer.App.ViewModels;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Notices;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Tests.Drivers;
using Installer.Core.Vault;

namespace Installer.App.Tests;

public class NoticeBannerTests
{
    static Notice N(string id, DateTimeOffset sent, bool important = false) =>
        new(id, "Tiêu đề " + id, "Nội dung " + id, important, new(2026, 12, 1), new(2026, 12, 31), null, sent, "admin");

    static readonly DateTimeOffset Dec15 = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero), Dec12 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero), Dec2 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    sealed class World
    {
        public List<Notice> Page = new(), Current = new();
        public List<string> Marks = new(), Recorded = new();
        public bool Throw;
        public NoticesViewModel Make(string? unit = "LamThao") => new(unit,
            days => Throw ? throw new HttpRequestException("404") : Task.FromResult<IReadOnlyList<Notice>>(days == 0 ? Current : Page),
            () => Marks, n => { Recorded.Add(n.Id); Marks.Add(n.Id); return Task.CompletedTask; });
    }

    [Fact]
    public void Header_has_sent_date()
    {
        var n = N("a", Dec15, important: true);
        Assert.Equal("THÔNG BÁO TỪ QUẢN TRỊ · 15/12/2026", new NoticeBannerViewModel(n, false, _ => Task.CompletedTask).Header);
        Assert.Equal("THÔNG BÁO TỪ QUẢN TRỊ · 15/12/2026 · QUAN TRỌNG", new NoticeBannerViewModel(n, false, _ => Task.CompletedTask, page: true).Header);
        Assert.Equal("THÔNG BÁO TỪ QUẢN TRỊ · 15/12/2026 · ĐÃ ĐỌC", new NoticeBannerViewModel(n, true, _ => Task.CompletedTask, page: true).Header);
        Assert.Equal("THÔNG BÁO TỪ QUẢN TRỊ · 15/12/2026", new NoticeBannerViewModel(N("b", Dec15), false, _ => Task.CompletedTask, page: true).Header);
    }

    [Fact]
    public async Task Page_lists_unread_first_and_counts_badge()
    {
        var w = new World { Page = { N("old", Dec2), N("read", Dec12), N("new", Dec15, true) }, Marks = { "read", "old" } };
        var vm = w.Make();
        await vm.LoadAsync();
        Assert.Equal(new[] { "new", "read", "old" }, vm.Cards.Select(c => c.Notice.Id));   // unread, then newest first
        Assert.Equal(new[] { false, true, true }, vm.Cards.Select(c => c.IsRead));
        Assert.Equal((1, "1"), (vm.UnreadCount, vm.Badge));
        Assert.Equal("Thông báo quản trị gửi tới đơn vị LamThao trong 30 ngày gần nhất. Chưa đọc nằm trên cùng.", vm.Subtitle);
        Assert.Equal("Thông báo quản trị gửi tới máy này trong 30 ngày gần nhất. Chưa đọc nằm trên cùng.", w.Make(null).Subtitle);
    }

    [Fact]
    public async Task Empty_text_when_none()
    {
        var vm = new World().Make();
        await vm.LoadAsync();
        Assert.True(vm.IsEmpty);
        Assert.Null(vm.Badge);
        Assert.Equal("Chưa có thông báo nào trong 30 ngày gần nhất.", NoticesViewModel.Empty);
    }

    [Fact]
    public async Task Read_on_page_removes_banner()
    {
        var n = N("a", Dec15, true);
        var w = new World { Page = { n }, Current = { n } };
        var vm = w.Make();
        await vm.LoadAsync();
        Assert.Single(vm.Banners);
        await vm.Cards[0].MarkReadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Banners);
        Assert.True(vm.Cards[0].IsRead);
        Assert.Null(vm.Badge);
        Assert.Equal(new[] { "a" }, w.Recorded);
    }

    [Fact]
    public async Task Mark_read_removes_banner_and_sends_once()
    {
        var n = N("a", Dec15);
        var w = new World { Page = { n }, Current = { n } };
        var vm = w.Make();
        await vm.LoadAsync();
        var banner = vm.Banners[0];
        await banner.MarkReadCommand.ExecuteAsync(null);
        await banner.MarkReadCommand.ExecuteAsync(null);
        await vm.Cards[0].MarkReadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Banners);
        Assert.True(vm.Cards[0].IsRead);
        Assert.Equal(new[] { "a" }, w.Recorded);
        Assert.Equal(0, vm.UnreadCount);
    }

    [Fact]
    public async Task Already_marked_notice_has_no_banner()
    {
        var n = N("a", Dec15);
        var w = new World { Page = { n }, Current = { n }, Marks = { "a" } };
        var vm = w.Make();
        await vm.LoadAsync();
        Assert.Empty(vm.Banners);
        Assert.True(vm.Cards[0].IsRead);
    }

    [Fact]
    public async Task Old_server_404_shows_no_banner_and_no_error()
    {
        var w = new World { Throw = true };
        var vm = w.Make();
        await vm.LoadAsync();                                  // must not throw
        Assert.Empty(vm.Banners);
        Assert.Empty(vm.Cards);
        w.Throw = false;                                       // an old server answers [] (ServerClient turns the 404 into it)
        await vm.LoadAsync();
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task A_failed_send_is_not_an_error_and_the_notice_stays_read()
    {
        var n = N("a", Dec15);
        var vm = new NoticesViewModel("U", d => Task.FromResult<IReadOnlyList<Notice>>(new[] { n }), () => Array.Empty<string>(), _ => throw new HttpRequestException("mất mạng"));
        await vm.LoadAsync();
        await vm.Banners[0].MarkReadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Banners);
        Assert.True(vm.Cards[0].IsRead);
    }

    [Fact]
    public void Folder_mode_has_no_banner()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "SI_notice_" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(tmp, "Dự án 1");
        try
        {
            VaultStore.Create(root, "admin", "pw-1234");
            var pc = new DeviceWorld();
            var app = new AppServices(root);
            app.Tools = app.Tools with { Wmi = pc.Wmi, Health = pc.Health(), ReportFile = Path.Combine(tmp, "reports.json") };   // no real device is read
            var v = VaultStore.Open(root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow);
            var log = new EncryptedLog(root, v.Store.Meta.VaultId, v.VaultKey, false, Path.Combine(tmp, "fallback"));
            var lic = new LicenseInfo("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());
            var report = new ScanReport(DateTimeOffset.Now, new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()), new NetworkHistory(new(), true), lic, lic, new KeywordScanResult(new(), false, false), Unit: "LamThao");
            app.ShowPackages(ClientSession.FromVault(v, new PortableRepositorySource(v, log)), report);
            Assert.Null(app.Main.Notices);
            Assert.Empty(app.Main.Home!.Notices);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}
