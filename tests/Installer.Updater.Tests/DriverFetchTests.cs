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
        var dir = Path.Combine(Path.GetTempPath(), "si-cab-" + Guid.NewGuid().ToString("N")[..8]);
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
        try { Directory.Delete(dir, true); } catch { }
        return bytes;
    }

    static DriverWantRow Want(string? running = null, string hw = Hw) =>
        new("USB\\VID_03F0&PID_2B17", DeviceKind.Printer, "HP LaserJet 1020", true, [@"USB\VID_03F0&PID_2B17&REV_0100", hw], [Compat],
            3, ["UBND"], DateTimeOffset.Now, running, null);

    /// <summary>Catalog site from search pages per id; every update's DownloadDialog points at CabA for A and CabB (http) for others.</summary>
    static (DriverFetch Fetch, FakeHandler H, string Dir) Make(Dictionary<string, string> searches, byte[] cab,
        Func<string, CatSignature>? cat = null, Func<string, SignerInfo?>? cabSig = null)
    {
        var h = new FakeHandler(r =>
        {
            var u = r.RequestUri!;
            if (u.AbsolutePath == "/Search.aspx")
            {
                var q = Uri.UnescapeDataString(u.Query["?q=".Length..]);
                return Fixtures.Bytes(System.Text.Encoding.UTF8.GetBytes(searches.TryGetValue(q, out var page) ? page : CatalogPages.NoResults));
            }
            if (u.AbsolutePath == "/DownloadDialog.aspx")
            {
                var body = r.Content!.ReadAsStringAsync().Result;
                var id = body.Contains(A.ToString()) ? A : body.Contains(B.ToString()) ? B : X;
                return Fixtures.Bytes(System.Text.Encoding.UTF8.GetBytes(CatalogPages.Download(id, id == A ? CabA : CabB)));
            }
            return u.Host.EndsWith("windowsupdate.com") ? Fixtures.Bytes(cab) : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var dir = Fixtures.NewDir();
        return (new DriverFetch(new HttpClient(h), dir, cabSig ?? (_ => MsCab), cat ?? (_ => Ms)), h, dir);
    }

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
}
