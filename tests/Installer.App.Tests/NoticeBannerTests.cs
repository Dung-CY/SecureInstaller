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
    public void Header_shows_the_local_date_of_a_utc_send()
    {
        var sent = new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero);   // already the 16th in Vietnam
        Assert.EndsWith(sent.ToLocalTime().ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture), new NoticeBannerViewModel(N("a", sent), false, _ => Task.CompletedTask).Header);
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

    static AppServices ServerApp(out string tmp)
    {
        tmp = Path.Combine(Path.GetTempPath(), "SI_notice_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        File.WriteAllText(Path.Combine(tmp, ServerConfig.FileName),
            """{"addresses":["127.0.0.1"],"port":1,"pin_sha256_b64":"AA==","vault_id":"5f0c1d2e-3a4b-4c5d-8e9f-0a1b2c3d4e5f","signing_public_key_b64":"AA=="}""");
        return new AppServices(tmp);
    }

    [Fact]
    public async Task Changing_the_unit_loads_that_units_notices()
    {
        var app = ServerApp(out var tmp);
        try
        {
            Task<Notice[]> Get(string? unit, string ids, int days, CancellationToken ct) =>
                Task.FromResult(new[] { N(unit == "LamThao" ? "lt" : "hb", Dec15) });
            var a = app.WireNotices("LamThao", "x", Get, _ => Task.CompletedTask, tmp, false);
            await a.LoadAsync();
            Assert.Same(a, app.WireNotices("lamthao", "x", Get, _ => Task.CompletedTask, tmp, false));   // same unit, other spelling: kept
            var b = app.WireNotices("HoaBinh", "x", Get, _ => Task.CompletedTask, tmp, false);
            await b.LoadAsync();
            Assert.NotSame(a, b);
            Assert.Same(b, app.Main.Notices);
            Assert.Equal("hb", Assert.Single(b.Cards).Notice.Id);
            Assert.Contains("HoaBinh", b.Subtitle);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task A_mark_that_cannot_be_written_still_sends_the_read()
    {
        var app = ServerApp(out var tmp);
        try
        {
            var plainFile = Path.Combine(tmp, "file");
            File.WriteAllText(plainFile, "");   // a file where the folder should be: the mark cannot be written
            var sent = new List<NoticeRead>();
            var n = N("a", Dec15);
            var page = app.WireNotices("U", "x", (_, _, _, _) => Task.FromResult(new[] { n }), r => { sent.Add(r); return Task.CompletedTask; }, plainFile, false);
            await page.LoadAsync();
            await page.MarkReadAsync(n);
            Assert.Equal(new[] { "a" }, Assert.Single(sent).Notices);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task A_late_load_after_the_session_ended_writes_nothing()
    {
        var gone = false;
        var vm = new NoticesViewModel("U", d => Task.FromResult<IReadOnlyList<Notice>>(new[] { N("a", Dec15) }), () => Array.Empty<string>(), _ => Task.CompletedTask) { Stale = () => gone };
        gone = true;
        await vm.LoadAsync();
        Assert.Empty(vm.Cards);
        Assert.Empty(vm.Banners);
    }

    [Fact]
    public void Dates_ignore_the_culture()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("th-TH");   // Buddhist year
            Assert.EndsWith("15/12/2026", new NoticeBannerViewModel(N("a", Dec15), false, _ => Task.CompletedTask).Header);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Side_item_shows_when_the_session_has_notices()
    {
        var main = new MainViewModel();
        var raised = new List<string?>();
        main.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.False(main.HasNotices);
        main.Notices = new NoticesViewModel("U", _ => Task.FromResult<IReadOnlyList<Notice>>(Array.Empty<Notice>()), () => Array.Empty<string>(), _ => Task.CompletedTask);
        Assert.True(main.HasNotices);
        Assert.Contains(nameof(MainViewModel.HasNotices), raised);
    }
}
