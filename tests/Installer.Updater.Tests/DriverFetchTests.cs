using System.Diagnostics;
using System.Net;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Platform;
using Installer.Updater.Drivers;

namespace Installer.Updater.Tests;

public class DriverFetchTests
{
    const string Hw = @"USB\VID_03F0&PID_2B17", Compat = "HPLaserJet1020";
    const string CabA = "https://catalog.s.download.windowsupdate.com/msdownload/a.cab", CabB = "http://catalog.s.download.windowsupdate.com/msdownload/b.cab";
    static readonly Guid A = Guid.Parse("0cea6c52-6ecd-4936-b0cc-b48fdddb9a87"), B = Guid.Parse("1978a9f2-1941-4f2c-99b6-3cb8b427294e"),
        X = Guid.Parse("43a712ae-0d75-4700-baf0-299c95eb0e03");

    static readonly CatSignature Ms = new(true, "CN=Microsoft Windows Hardware Compatibility Publisher", true);
    static CatSignature MsCat(string cat) => Ms with { Content = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.ChangeExtension(cat, ".inf"))) };
    static readonly SignerInfo MsCab = new("CN=Microsoft Corporation, O=Microsoft Corporation", true);

    static string Inf(string models) => $"""
        [Version]
        Signature="$Windows NT$"
        Class=Printer
        Provider=%Mfg%
        CatalogFile=hp.cat
        DriverVer=05/01/2024,6.2.1.0

        [Manufacturer]
        %Mfg% = HP, NTamd64

        [HP.NTamd64]
        {models}

        [SourceDisksFiles]
        hpdrv.dll = 1

        [Strings]
        Mfg="HP"
        """;

    static readonly string Good = Inf($"\"HP LaserJet 1020\" = Inst, {Hw}, {Compat}");

    /// <summary>A real .cab made by Windows' own makecab.exe (a system tool, nothing downloaded is run).</summary>
    static byte[] Cab(string inf)
    {
        var dir = Path.Combine(Fixtures.RunDir, "cab-" + Guid.NewGuid().ToString("N")[..8]);   // makecab wants a plain path
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "hp.inf"), inf);
        File.WriteAllText(Path.Combine(dir, "hp.cat"), "cat bytes");
        File.WriteAllText(Path.Combine(dir, "hpdrv.dll"), "dll bytes");
        File.WriteAllText(Path.Combine(dir, "a.ddf"), """
            .OPTION EXPLICIT
            .Set CabinetNameTemplate=d.cab
            .Set DiskDirectoryTemplate=.
            .Set Cabinet=on
            .Set Compress=on
            .Set MaxDiskSize=0
            .Set RptFileName=nul
            .Set InfFileName=nul
            "hp.inf"
            "hp.cat"
            "hpdrv.dll"
            """);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"), "/F a.ddf")
            { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using (var p = Process.Start(psi)!) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
        var bytes = File.ReadAllBytes(Path.Combine(dir, "d.cab"));
        return bytes;
    }

    static DriverWantRow Want(string? running = null, string hw = Hw) =>
        new("USB\\VID_03F0&PID_2B17", DeviceKind.Printer, "HP LaserJet 1020", true, [@"USB\VID_03F0&PID_2B17&REV_0100", hw], [Compat],
            3, ["UBND"], DateTimeOffset.Now, running, null);

    /// <summary>Catalog site from search pages per id. Update A downloads CabA, B (over http) CabB, any other &lt;id&gt;.cab;
    /// <paramref name="cabs"/> gives the bytes of one update, <paramref name="cab"/> those of every other.</summary>
    static (DriverFetch Fetch, FakeHandler H, string Dir) Make(Dictionary<string, string> searches, byte[] cab,
        Func<string, CatSignature>? cat = null, Func<string, SignerInfo?>? cabSig = null, Dictionary<Guid, byte[]>? cabs = null)
    {
        static string Link(Guid id) => id == A ? CabA : id == B ? CabB : $"https://catalog.s.download.windowsupdate.com/msdownload/{id}.cab";
        var h = new FakeHandler(r =>
        {
            var u = r.RequestUri!;
            if (u.AbsolutePath == "/Search.aspx")
            {
                var q = Uri.UnescapeDataString(u.Query["?q=".Length..]);
                return Page(searches.TryGetValue(q, out var page) ? page : CatalogPages.NoResults);
            }
            if (u.AbsolutePath == "/DownloadDialog.aspx")
            {
                var body = Uri.UnescapeDataString(r.Content!.ReadAsStringAsync().Result);
                var id = Guid.Parse(System.Text.RegularExpressions.Regex.Match(body, "\"updateID\":\"([^\"]+)\"").Groups[1].Value);
                return Page(CatalogPages.Download(id, Link(id)));
            }
            if (!u.Host.EndsWith("windowsupdate.com")) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var own = cabs?.Where(c => new Uri(Link(c.Key)).AbsolutePath == u.AbsolutePath).Select(c => c.Value).FirstOrDefault();
            return Fixtures.Bytes(own ?? cab);
        });
        var dir = Fixtures.NewDir();
        return (new DriverFetch(new HttpClient(h), dir, cabSig ?? (_ => MsCab), cat ?? MsCat), h, dir);
    }

    static HttpResponseMessage Page(string html) => Fixtures.Bytes(System.Text.Encoding.UTF8.GetBytes(html));

    static List<string> Downloads(FakeHandler h) => h.Requests.Where(r => r.RequestUri!.Host.EndsWith("windowsupdate.com")).Select(r => r.RequestUri!.ToString()).ToList();
    static List<string> Searched(FakeHandler h) => h.Requests.Where(r => r.RequestUri!.AbsolutePath == "/Search.aspx")
        .Select(r => Uri.UnescapeDataString(r.RequestUri!.Query["?q=".Length..])).ToList();

    [Fact]
    public async Task Fetch_prefers_running_version()
    {
        var page = CatalogPages.Search(
            CatalogPages.Row(A, "HP - Printer - 6.2.1.0", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0", 0),
            CatalogPages.Row(B, "HP - Printer - 7.0.0.0", "Windows 11 Client, version 22H2 and later, Servicing Drivers", "9/1/2025", "7.0.0.0", 1));
        var (f, h, dir) = Make(new() { [Hw] = page }, Cab(Good));
        var r = await f.FetchAsync(Want(running: "6.2.1.0"), default);
        Assert.Equal(DriverFetch.Found, r.State);
        Assert.Equal([CabA], Downloads(h));
        Assert.True(File.Exists(Path.Combine(r.Folder!, "hp.inf")));
        Assert.StartsWith(dir, r.Folder);
        Assert.Contains(Hw, r.Info!.HardwareIds, StringComparer.OrdinalIgnoreCase);

        // without a running version the newest one is taken, its http link fetched over https
        (f, h, _) = Make(new() { [Hw] = page }, Cab(Good));
        Assert.Equal(DriverFetch.Found, (await f.FetchAsync(Want(), default)).State);
        Assert.Equal([CabB.Replace("http:", "https:")], Downloads(h));
    }

    [Theory]
    [InlineData("04/30/2024,9.0", DriverFetch.Found)]          // the date counts before the version, as in Windows
    [InlineData("05/01/2024,6.2.1.0", DriverFetch.UpToDate)]
    [InlineData("01/01/2025,1.0", DriverFetch.UpToDate)]
    [InlineData("", DriverFetch.Found)]
    public async Task A_vault_driver_is_replaced_only_by_a_newer_one(string have, string state)
    {
        var (f, _, dir) = Make(new() { [Hw] = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0")) }, Cab(Good));
        var r = await f.FetchAsync(Want() with { Have = have }, default);
        Assert.Equal(state, r.State);
        Assert.Equal(state == DriverFetch.Found, Directory.EnumerateFiles(dir, "hp.inf", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task A_vault_driver_of_many_models_is_searched_by_its_first_three()
    {
        var (f, h, _) = Make(new(), Cab(Good));
        var r = await f.FetchAsync(Want() with { Have = "01/01/2020,1.0", HardwareIds = Enumerable.Range(0, 9).Select(i => $@"USB\VID_03F0&PID_000{i}").ToList(), CompatibleIds = [] }, default);
        Assert.Equal(DriverFetch.NotFound, r.State);
        Assert.Equal(3, Searched(h).Count);
    }

    [Fact]
    public async Task Fetch_falls_back_to_compatible_id()
    {
        var unusable = CatalogPages.Search(
            CatalogPages.Row(X, "HP - Printer - ARM64", "Windows 10 and later drivers", "1/1/2026", "9.0", 0),
            CatalogPages.Row(B, "HP - Printers - USB Printing Support", "Windows 2000, Windows XP", "10/13/2003", "n/a", 1));
        var compat = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, h, _) = Make(new() { [Hw] = unusable, [Compat] = compat }, Cab(Good));
        var r = await f.FetchAsync(Want(), default);
        Assert.Equal(DriverFetch.Found, r.State);
        Assert.Equal([@"USB\VID_03F0&PID_2B17&REV_0100", Hw, Compat], Searched(h));
        Assert.Equal([CabA], Downloads(h));
    }

    static readonly string X86Inf = Good.Replace("NTamd64", "NTx86");
    const string W10 = "Windows 10 and later upgrade &amp; servicing drivers";
    const string Canon = "Canon - Image - 3/10/2016 12:00:00 AM - 20.4.2.18";

    [Fact]
    public async Task Fetch_tries_the_next_hit_when_the_first_is_the_x86_cab()
    {
        // the real case: x86 and x64 rows with the same title, products and date
        var page = CatalogPages.Search(CatalogPages.Row(B, Canon, W10, "3/10/2016", "n/a", 0), CatalogPages.Row(A, Canon, W10, "3/10/2016", "n/a", 1));
        var (f, h, _) = Make(new() { [Hw] = page }, Cab(Good), cabs: new() { [B] = Cab(X86Inf) });
        Assert.Equal(DriverFetch.Found, (await f.FetchAsync(Want(), default)).State);
        Assert.Equal([CabB.Replace("http:", "https:"), CabA], Downloads(h));
    }

    [Fact]
    public async Task Fetch_goes_on_with_the_next_id_when_every_hit_fails()
    {
        var (f, h, _) = Make(new()
        {
            [Hw] = CatalogPages.Search(CatalogPages.Row(B, Canon, W10, "3/10/2016", "n/a")),
            [Compat] = CatalogPages.Search(CatalogPages.Row(B, Canon, W10, "3/10/2016", "n/a", 0), CatalogPages.Row(A, Canon, W10, "3/10/2016", "n/a", 1)),
        }, Cab(Good), cabs: new() { [B] = Cab(X86Inf) });
        Assert.Equal(DriverFetch.Found, (await f.FetchAsync(Want(), default)).State);
        Assert.Equal(2, Downloads(h).Count);   // B failed once already: not downloaded again
    }

    [Fact]
    public async Task Fetch_shows_the_first_error_after_at_most_six_downloads()
    {
        var rows = Enumerable.Range(0, 9).Select(n => (Id: Guid.NewGuid(), n)).ToList();
        var page = CatalogPages.Search(rows.Select(r => CatalogPages.Row(r.Id, Canon, W10, $"3/{20 - r.n}/2016", "n/a", r.n)).ToArray());
        var (f, h, _) = Make(new() { [Hw] = page }, Cab(X86Inf), cabs: new() { [rows[0].Id] = Cab(Inf(@"""Other"" = Inst, USB\VID_1&PID_1")) });
        var r = await f.FetchAsync(Want(), default);
        Assert.StartsWith("Lỗi: ", r.State);
        Assert.Contains(Hw, r.State);          // the first hit's error, not the later ones'
        Assert.Null(r.Folder);
        Assert.Equal(6, Downloads(h).Count);
    }

    [Fact]
    public async Task Fetch_orders_hits_by_windows_group_running_version_then_date()
    {
        Guid[] g = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        var page = CatalogPages.Search(
            CatalogPages.Row(g[0], "Canon - Image", "Windows Server 2003, Windows Vista, Windows Server 2008, Windows 7", "1/1/2026", "n/a", 0),
            CatalogPages.Row(g[1], "Canon - Image", "Windows 8.1 Drivers", "1/1/2026", "n/a", 1),
            CatalogPages.Row(g[2], "Canon - Image", "Windows - Client, version 21H2 AND LATER, Servicing Drivers", "1/1/2025", "n/a", 2),
            CatalogPages.Row(g[3], "Canon - Image - 120.4.2.18", "Windows 10 version 1803 and Later Servicing Drivers, Windows 10 S Version 1803 and Later Servicing Drivers", "1/1/2020", "n/a", 3),
            CatalogPages.Row(g[4], Canon, "Windows 8, Windows 8.1 and later drivers , Windows 10 Creators Update and Later Servicing Drivers", "3/10/2016", "n/a", 4),
            CatalogPages.Row(g[5], Canon, "Windows Server 2019 and later, Servicing Drivers", "3/10/2016", "n/a", 5),
            CatalogPages.Row(g[6], "Canon - Image", "Windows 11 Client, version 22H2 and later, Servicing Drivers", "1/1/2019", "n/a", 6));
        var (f, h, _) = Make(new() { [Hw] = page }, Cab(X86Inf));
        await f.FetchAsync(Want(running: "20.4.2.18"), default);
        Assert.Equal(new[] { 4, 3, 6, 5, 2 }.Select(n => $"/msdownload/{g[n]}.cab"), Downloads(h).Select(u => new Uri(u).AbsolutePath));
    }

    [Fact]
    public async Task Cancel_during_a_failing_check_is_a_cancellation()
    {
        using var cts = new CancellationTokenSource();
        var page = CatalogPages.Search(CatalogPages.Row(A, Canon, W10, "3/10/2016", "n/a"));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Good), cabSig: _ => { cts.Cancel(); return null; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.FetchAsync(Want(), cts.Token));
    }

    [Fact]
    public async Task Fetch_never_searches_class_ids()
    {
        var (f, h, _) = Make(new(), Cab(Good));
        var r = await f.FetchAsync(Want() with { CompatibleIds = [@"USB\Class_07&SubClass_01&Prot_02", @"usb\class_07"] }, default);
        Assert.Equal(DriverFetch.NotFound, r.State);
        Assert.Equal([@"USB\VID_03F0&PID_2B17&REV_0100", Hw], Searched(h));
    }

    [Fact]
    public async Task Fetch_error_page_is_an_error_not_khong_tim_thay()
    {
        var (f, _, _) = Make(new() { [Hw] = CatalogPages.Error }, Cab(Good));
        var r = await f.FetchAsync(Want(), default);
        Assert.StartsWith("Lỗi: ", r.State);

        // one unreadable page does not hide a driver the next ID finds
        (f, _, _) = Make(new() { [Hw] = CatalogPages.Error, [Compat] = CatalogPages.Search(CatalogPages.Row(A, Canon, W10, "3/10/2016", "n/a")) }, Cab(Good));
        Assert.Equal(DriverFetch.Found, (await f.FetchAsync(Want(), default)).State);
    }

    [Fact]
    public async Task Fetch_nothing_found_says_khong_tim_thay()
    {
        var (f, h, _) = Make(new(), Cab(Good));
        var r = await f.FetchAsync(Want(), default);
        Assert.Equal(new DriverFetchResult("Không tìm thấy", null, null), r);
        Assert.Empty(Downloads(h));
    }

    [Fact]
    public async Task Fetch_vendor_signed_cat_is_error()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Good), cat: _ => new CatSignature(true, "CN=HP Inc.", false));
        var r = await f.FetchAsync(Want(), default);
        Assert.Equal("Lỗi: " + Strings.DriverNotMicrosoft, r.State);
        Assert.Null(r.Folder);
        Assert.Null(r.Info);
    }

    [Fact]
    public async Task Fetch_models_without_wanted_id_is_error()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Inf(@"""HP LaserJet 1018"" = Inst, USB\VID_03F0&PID_4117")));
        var r = await f.FetchAsync(Want(), default);
        Assert.StartsWith("Lỗi: ", r.State);
        Assert.Contains(Hw, r.State);
        Assert.Null(r.Folder);
    }

    [Fact]
    public async Task Fetch_unsigned_cab_or_foreign_link_is_error()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, h, _) = Make(new() { [Hw] = page }, Cab(Good), cabSig: _ => null);
        Assert.StartsWith("Lỗi: ", (await f.FetchAsync(Want(), default)).State);

        var foreign = CatalogPages.Search(CatalogPages.Row(X, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        (f, h, _) = Make(new() { [Hw] = foreign }, Cab(Good));
        h.Answer = r => r.RequestUri!.AbsolutePath == "/DownloadDialog.aspx"
            ? Fixtures.Bytes(System.Text.Encoding.UTF8.GetBytes(CatalogPages.Download(X, "https://evil.example/a.cab")))
            : Fixtures.Bytes(System.Text.Encoding.UTF8.GetBytes(foreign));
        Assert.StartsWith("Lỗi: ", (await f.FetchAsync(Want(), default)).State);
        Assert.DoesNotContain(h.Requests, r => r.RequestUri!.Host == "evil.example");
    }

    [Fact]
    public async Task Printer_and_scanner_rows_of_one_device_keep_their_own_folder()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Good));
        var printer = await f.FetchAsync(Want(), default);
        var scanner = await f.FetchAsync(Want() with { Kind = DeviceKind.Scanner, HardwareIds = [@"USB\VID_NONE"], CompatibleIds = [Hw] }, default);
        Assert.Equal(DriverFetch.Found, scanner.State);
        Assert.NotEqual(printer.Folder, scanner.Folder);
        Assert.True(Directory.Exists(printer.Folder));
    }

    [Fact]
    public async Task Pack_zips_the_folder_as_a_driver_item()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0"));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Good));
        var want = Want();
        var (item, path) = DriverFetch.Pack(want, await f.FetchAsync(want, default));
        Assert.Equal("Driver", item.Kind);
        Assert.Equal("driver:" + want.Key, item.Source);
        Assert.Equal("6.2.1.0", item.Version);
        Assert.Equal(Ms.Signer, item.Signer);
        Assert.False(item.Unsigned);
        Assert.Equal(Fixtures.Sha(File.ReadAllBytes(path)), item.Sha256);
        using var z = System.IO.Compression.ZipFile.OpenRead(path);
        Assert.Equal(["hp.cat", "hp.inf", "hpdrv.dll"], z.Entries.Select(e => e.FullName).Order());
    }

    [Fact]
    public async Task Fetch_inf_not_covered_by_its_cat_is_error()
    {
        var page = CatalogPages.Search(CatalogPages.Row(A, "HP - Printer - 6.2.1.0", "Windows 10 and later drivers", "5/1/2024", "6.2.1.0", 0));
        var (f, _, _) = Make(new() { [Hw] = page }, Cab(Good), cat: _ => Ms with { Content = new byte[64] });
        var r = await f.FetchAsync(Want(), default);
        Assert.Equal("Lỗi: " + string.Format(Strings.DriverInfChanged, "hp.inf"), r.State);
        Assert.Null(r.Folder);
    }
}
