using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Installer.Core;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Updater.ViewModels;
using Installer.Updater.Watch;
using Installer.Updater.Winget;

namespace Installer.Updater.Tests;

public class MainViewModelTests
{
    // A real Authenticode-signed file standing in for an installer; it is only read, never run.
    static readonly byte[] Signed = File.ReadAllBytes(typeof(object).Assembly.Location);
    static readonly string SignedBy = Authenticode.Read(typeof(object).Assembly.Location)!.Name;
    const string Vendor = "https://vendor.example/download/setup.exe";

    /// <summary>A winget index with Acme.App 1.0 whose manifest lists <paramref name="installers"/>; other urls go to <paramref name="other"/>.</summary>
    static (MainViewModel Vm, WatchStore Store, string Dir) Make(string installers, string latest = "1.0",
        Func<HttpRequestMessage, HttpResponseMessage>? other = null)
    {
        var manifest = Encoding.UTF8.GetBytes($"""
            PackageIdentifier: Acme.App
            PackageVersion: {latest}
            Publisher: Acme
            Installers:
            {installers}
            """);
        var msix = Fixtures.Msix(("Acme.App", "Acme App", "acme", latest, "acme", "acmeapp", Convert.FromHexString("C0FFEE00")));
        var data = Fixtures.VersionData((latest, "manifests/a/1.yaml", Fixtures.Sha(manifest)));
        var h = new FakeHandler(r => r.RequestUri!.ToString() switch
        {
            Fixtures.Cdn + "source2.msix" => Fixtures.Bytes(msix),
            Fixtures.Cdn + "packages/Acme.App/c0ffee00/versionData.mszyml" => Fixtures.Bytes(data),
            Fixtures.Cdn + "manifests/a/1.yaml" => Fixtures.Bytes(manifest),
            Vendor => Fixtures.Bytes(Signed),
            _ => other?.Invoke(r) ?? new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var http = new HttpClient(h);
        var dir = Fixtures.NewDir();
        var store = new WatchStore(Path.Combine(dir, "theo-doi.json"));
        var vm = new MainViewModel(store, Path.Combine(dir, "tai-ve"), http,
            ct => WingetIndex.LoadAsync(http, Path.Combine(dir, "danh-muc-winget"), ct));
        return (vm, store, dir);
    }

    static string Exe(string sha) => $"""
        - Architecture: x64
          InstallerType: exe
          InstallerUrl: {Vendor}
          InstallerSha256: {sha}
        """;

    [Fact]
    public async Task Add_from_search_confirms_signer_and_saves_the_item()
    {
        var (vm, store, dir) = Make(Exe(Fixtures.Sha(Signed)));
        AddWatchViewModel? seen = null;
        var confirm = false;
        vm.ShowAdd = async d =>
        {
            seen = d;
            d.Query = "acme";
            await d.SearchCommand.ExecuteAsync(null);
            await d.ChooseCommand.ExecuteAsync(d.Hits.Single());
            if (confirm) d.ConfirmCommand.Execute(null);   // Thêm
            return confirm;
        };

        await vm.AddCommand.ExecuteAsync(null);   // Hủy: nothing of the fetched file is kept
        Assert.Equal(AddState.Signed, seen!.State);
        Assert.Equal($"Hãng ký số: {SignedBy} ✓ · Hãng theo winget: Acme", seen.SignerText);
        Assert.Null(seen.DriftNote);
        Assert.Empty(store.Load());
        Assert.Empty(Directory.Exists(Path.Combine(dir, "tai-ve")) ? Directory.GetFiles(Path.Combine(dir, "tai-ve"), "*", SearchOption.AllDirectories) : []);
        Assert.Empty(vm.Ticks.Rows);

        confirm = true;
        await vm.AddCommand.ExecuteAsync(null);
        Assert.True(seen.CanAdd);
        var w = Assert.Single(store.Load());
        Assert.Equal(("winget:Acme.App", "Acme App", SignedBy, false, "1.0"), (w.Source, w.Name, w.Signer, w.Unsigned, w.LastVersion));
        Assert.True(File.Exists(w.LastFile));
        Assert.Null(w.LastExportedVersion);
        var row = Assert.Single(vm.Ticks.Rows);
        Assert.Equal(("winget: Acme.App", "1.0", "—", RowState.NotExported), (row.SourceText, row.Downloaded, row.NewerText, row.State));
    }

    [Fact]
    public async Task Add_shows_unsupported_when_no_machine_installer()
    {
        var (vm, store, _) = Make($"""
            - Architecture: x64
              InstallerType: msix
              InstallerUrl: {Vendor}
              InstallerSha256: {Fixtures.Sha(Signed)}
            - Architecture: x64
              InstallerType: exe
              Scope: user
              InstallerUrl: {Vendor}
              InstallerSha256: {Fixtures.Sha(Signed)}
            """);
        AddWatchViewModel? seen = null;
        vm.ShowAdd = async d =>
        {
            seen = d;
            d.Query = "Acme";
            await d.SearchCommand.ExecuteAsync(null);
            await d.ChooseCommand.ExecuteAsync(d.Hits.Single());
            return d.CanAdd;
        };
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(AddState.Unsupported, seen!.State);
        Assert.Equal(Strings.UpdaterNoInstaller, seen.Message);
        Assert.False(seen.CanAdd);
        Assert.Empty(store.Load());
    }

    static WatchItem Downloaded(string dir, string key, string file, string version, string? exported)
    {
        var path = Path.Combine(dir, key, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, key + version);
        var item = new UpdateItem(key, "winget:" + key, key, null, version, file, Fixtures.Sha(File.ReadAllBytes(path)), SignedBy, false,
            "Exe", null, null, null);
        return new WatchItem(key, "winget:" + key, key, SignedBy, false, version, item.Sha256, path, exported, null, null, null, item);
    }

    static List<UpdateItem> Manifest(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        using var s = z.GetEntry(UpdateBundle.ManifestName)!.Open();
        var m = JsonSerializer.Deserialize<UpdateManifest>(s, Core.Model.Json.Options)!;
        Assert.All(m.Items, i => Assert.NotNull(z.GetEntry("files/" + i.File)));
        return m.Items;
    }

    [Fact]
    public async Task Export_writes_only_new_versions_and_remembers_them()
    {
        var (vm, store, dir) = Make(Exe(Fixtures.Sha(Signed)));
        var files = Path.Combine(dir, "tai-ve");
        store.Save(new[]
        {
            Downloaded(files, "A.Old", "setup.exe", "1.0", exported: "1.0"),
            Downloaded(files, "B.New", "setup.exe", "2.0", exported: "1.0"),
            Downloaded(files, "C.New", "setup.exe", "3.0", exported: null),   // same file name as B: renamed in the zip
        });
        vm.Load();
        var outDir = Path.Combine(dir, "xuất ra");
        vm.PickFolder = () => outDir;

        await vm.ExportCommand.ExecuteAsync(null);
        var zip = Assert.Single(Directory.GetFiles(outDir, "*.zip"));
        var items = Manifest(zip);
        Assert.Equal(new[] { "B.New", "C.New" }, items.Select(i => i.Key));
        Assert.Equal(2, items.Select(i => i.File.ToLowerInvariant()).Distinct().Count());
        Assert.Equal($"Đã xuất 2 phần mềm vào {zip}", vm.Status);
        Assert.Equal(zip, vm.ExportedZip);
        Assert.Equal(new[] { "1.0", "2.0", "3.0" }, store.Load().Select(w => w.LastExportedVersion));
        Assert.All(vm.Ticks.Rows, r => Assert.Equal(RowState.Exported, r.State));

        File.Delete(zip);
        await vm.ExportCommand.ExecuteAsync(null);   // nothing new
        Assert.Empty(Directory.GetFiles(outDir, "*.zip"));

        vm.Ticks.Rows[0].Reexport = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "A.Old" }, Manifest(Assert.Single(Directory.GetFiles(outDir, "*.zip"))).Select(i => i.Key));
        Assert.False(vm.Ticks.Rows[0].Reexport);
    }

    [Fact]
    public async Task Check_marks_rows_with_newer_versions()
    {
        var (vm, store, dir) = Make(Exe(Fixtures.Sha(Signed)), latest: "2.0",
            other: r => r.RequestUri!.Host == "down.example" ? throw new HttpRequestException("mất kết nối") : null!);
        store.Save(new[]
        {
            new WatchItem("Acme.App", "winget:Acme.App", "Acme App", SignedBy, false, "1.0", null, null, null, null, null, null),
            new WatchItem("down", "url:https://down.example/setup.exe", "Hãng hỏng", SignedBy, false, "1.0", null, null, null, null, null, null),
            new WatchItem("tay", "manual", "Tải tay", null, true, "5.0", null, null, null, null, null, null),
        });
        vm.Load();
        vm.Now = () => new DateTimeOffset(2026, 12, 9, 14, 5, 0, TimeSpan.FromHours(7));

        await vm.CheckCommand.ExecuteAsync(null);
        var (acme, down, tay) = (vm.Ticks.Rows[0], vm.Ticks.Rows[1], vm.Ticks.Rows[2]);
        Assert.Equal(("2.0", RowState.New, "Có bản mới"), (acme.NewerText, acme.State, acme.StateText));
        Assert.Equal((RowState.Error, "Lỗi: không kết nối được máy chủ hãng"), (down.State, down.StateText));
        Assert.Contains("mất kết nối", down.Tip);
        Assert.Equal("—", tay.NewerText);
        Assert.Equal("Đã kiểm tra lúc 14:05 · 1 phần mềm có bản mới", vm.Status);
        Assert.Equal("Tải về (1)", vm.DownloadLabel);
    }

    static Func<AddWatchViewModel, Task<bool>> FromSearch(Action<AddWatchViewModel>? seen = null) => async d =>
    {
        d.Query = "acme";
        await d.SearchCommand.ExecuteAsync(null);
        await d.ChooseCommand.ExecuteAsync(d.Hits.Single());
        seen?.Invoke(d);
        if (d.CanAdd) d.ConfirmCommand.Execute(null);
        return d.CanAdd;
    };

    [Fact]
    public async Task Re_adding_keeps_the_confirmed_signer_and_blocks_another()
    {
        var (vm, store, _) = Make(Exe(Fixtures.Sha(Signed)));
        store.Save(new[] { new WatchItem("Acme.App", "winget:acme.app", "Acme App", "CN=Hãng Khác", false, "1.0", null, null, "1.0", null, null, null) });
        vm.Load();
        AddWatchViewModel? d = null;
        vm.ShowAdd = FromSearch(x => d = x);
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(AddState.Blocked, d!.State);
        Assert.Equal("Khác hãng ký đã xác nhận: CN=Hãng Khác — muốn đổi hãng thì xóa phần mềm khỏi danh sách rồi thêm lại.", d.Message);
        Assert.False(d.CanAdd);
        Assert.Equal("CN=Hãng Khác", Assert.Single(store.Load()).Signer);

        store.Save(new[] { new WatchItem("Acme.App", "winget:acme.app", "Acme App", SignedBy, false, "1.0", null, null, "1.0", null, null, null) });
        vm.Load();
        await vm.AddCommand.ExecuteAsync(null);
        var w = Assert.Single(store.Load());   // same program, matched by source whatever its case
        Assert.Equal((SignedBy, "1.0", "1.0", "Acme.App"), (w.Signer, w.LastVersion, w.LastExportedVersion, w.Key));
        Assert.Equal(RowState.Exported, vm.Ticks.Rows.Single().State);
    }

    [Fact]
    public async Task A_file_taken_on_its_signature_only_says_so()
    {
        var (vm, _, _) = Make(Exe(new string('a', 64)));   // the link serves another build than winget lists
        AddWatchViewModel? d = null;
        vm.ShowAdd = FromSearch(x => d = x);
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(AddState.Signed, d!.State);
        Assert.Equal("Tệp khác bản winget liệt kê (1.0) — chỉ xác minh bằng chữ ký", d.DriftNote);
    }

    [Fact]
    public async Task Two_links_serving_setup_exe_stay_two_programs()
    {
        const string other = "https://other.example/x/setup.exe";
        var (vm, store, _) = Make(Exe(Fixtures.Sha(Signed)), other: r => r.RequestUri!.ToString() == other ? Fixtures.Bytes(Signed) : null!);
        foreach (var link in new[] { Vendor, other })
        {
            vm.ShowAdd = async d =>
            {
                d.Link = link;
                await d.UseLinkCommand.ExecuteAsync(null);
                d.ConfirmCommand.Execute(null);
                return d.Result is not null;
            };
            await vm.AddCommand.ExecuteAsync(null);
        }
        var items = store.Load();
        Assert.Equal(2, items.Select(i => i.Key).Distinct().Count());
        Assert.Equal(2, items.Select(i => i.LastFile).Distinct().Count());
        Assert.All(items, i => Assert.True(File.Exists(i.LastFile)));
    }

    [Fact]
    public async Task Add_files_creates_refreshes_and_refuses_another_signer()
    {
        var (vm, store, dir) = Make(Exe(Fixtures.Sha(Signed)));
        var src = Path.Combine(dir, "nguồn", "setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllBytes(src, Signed);
        var product = InstallerInfoReader.Read(src).Name!;

        await vm.AddFilesAsync(new[] { src, Path.Combine(dir, "không có.exe") });   // a missing file does not stop the others
        var w = Assert.Single(store.Load());
        Assert.Equal((UpdateSources.Manual, product, SignedBy, false), (w.Source, w.Name, w.Signer, w.Unsigned));
        Assert.StartsWith(Path.Combine(dir, "tai-ve"), w.LastFile);
        Assert.Equal(RowState.NotExported, vm.Ticks.Rows.Single().State);

        await vm.AddFilesAsync(new[] { src });
        Assert.Single(store.Load());

        store.Save(new[] { w with { Signer = "CN=Hãng Khác" } });
        vm.Load();
        await vm.AddFilesAsync(new[] { src });
        Assert.Contains("chữ ký không đúng hãng CN=Hãng Khác", vm.Status);
        Assert.Equal("CN=Hãng Khác", Assert.Single(store.Load()).Signer);
    }

    [Fact]
    public void A_downloaded_file_that_is_gone_asks_for_a_new_download()
    {
        var (vm, store, dir) = Make(Exe(Fixtures.Sha(Signed)));
        var w = Downloaded(Path.Combine(dir, "tai-ve"), "A", "setup.exe", "2.0", exported: null);
        File.Delete(w.LastFile!);
        store.Save(new[] { w });
        vm.Load();
        Assert.Equal("Lỗi: tệp đã tải không còn — bấm Tải về lại", vm.Ticks.Rows.Single().StateText);

        store.Save(new[] { w with { Source = UpdateSources.Manual } });   // Tải về skips manual rows
        vm.Load();
        Assert.Equal("Lỗi: tệp đã thêm không còn — bấm Thêm tệp… để chọn lại", vm.Ticks.Rows.Single().StateText);
    }

    [Fact]
    public async Task Re_adding_an_unsigned_program_whose_file_is_now_signed_pins_that_signer()
    {
        var (vm, store, _) = Make(Exe(Fixtures.Sha(Signed)));
        store.Save(new[] { new WatchItem("Acme.App", "winget:Acme.App", "Acme App", null, true, "1.0", null, null, null, null, null, null) });
        vm.Load();
        vm.ShowAdd = FromSearch();
        await vm.AddCommand.ExecuteAsync(null);
        var w = Assert.Single(store.Load());
        Assert.Equal((SignedBy, false), (w.Signer, w.Unsigned));
    }

    static Installer.Core.Drivers.DriverWantRow Want(string key, string name) =>
        new(key, Installer.Core.Drivers.DeviceKind.Printer, name, true, [key], [], 1, ["UBND"], DateTimeOffset.Now, null, null);

    static string WantFile(string dir, params Installer.Core.Drivers.DriverWantRow[] rows)
    {
        var f = Path.Combine(dir, "thieu-driver-20261210-1430.json");
        File.WriteAllText(f, JsonSerializer.Serialize(new Installer.Core.Drivers.DriverWantList(1, DateTimeOffset.Now, rows.ToList()), Installer.Core.Model.Json.Options));
        return f;
    }

    [Fact]
    public async Task Opening_the_driver_list_searches_every_row_and_export_adds_found_drivers()
    {
        var (vm, _, dir) = Make(Exe(Fixtures.Sha(Signed)));
        var folder = Path.Combine(dir, "drv", "files");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "hp.inf"), "inf");
        var info = new Installer.Core.Drivers.DriverInfo("drv-1", "HP LaserJet 1020", "Printer", "HP", "05/01/2024,6.2.1.0", [@"USB\VID_1"], ["HP LaserJet 1020"], "ab", "CN=Microsoft Windows Hardware Compatibility Publisher");
        var asked = new List<string>();
        vm.FetchDriver = (w, _) =>
        {
            asked.Add(w.Key);
            return Task.FromResult(w.Key == @"USB\VID_1" ? new Installer.Updater.Drivers.DriverFetchResult("Đã tải", folder, info)
                : new Installer.Updater.Drivers.DriverFetchResult("Không tìm thấy", null, null));
        };
        await vm.OpenDriversAsync(WantFile(dir, Want(@"USB\VID_1", "HP LaserJet 1020"), Want(@"USB\VID_2", "Epson L3150")));
        Assert.Equal([@"USB\VID_1", @"USB\VID_2"], asked);
        Assert.Equal("thieu-driver-20261210-1430.json", vm.DriverFile);
        Assert.Equal([(1, DriverRowState.Found, "Đã tải", "bản 6.2.1.0 · Microsoft WHQL"), (2, DriverRowState.NotFound, "Không tìm thấy", null)],
            vm.Drivers.Select(r => (r.Stt, r.State, r.Text, r.Hint)));

        var outDir = Path.Combine(dir, "out");
        vm.PickFolder = () => outDir;
        await vm.ExportCommand.ExecuteAsync(null);
        using var z = ZipFile.OpenRead(vm.ExportedZip!);
        using var m = z.GetEntry(UpdateBundle.ManifestName)!.Open();
        var item = Assert.Single(JsonSerializer.Deserialize<UpdateManifest>(m, Installer.Core.Model.Json.Options)!.Items);
        Assert.Equal(("Driver", @"driver:USB\VID_1", "6.2.1.0"), (item.Kind, item.Source, item.Version));
    }

    [Fact]
    public async Task Printers_come_first_then_scanners_each_numbered_under_its_own_heading()
    {
        var (vm, _, dir) = Make(Exe(Fixtures.Sha(Signed)));
        vm.FetchDriver = (_, _) => Task.FromResult(new Installer.Updater.Drivers.DriverFetchResult("Không tìm thấy", null, null));
        await vm.OpenDriversAsync(WantFile(dir, Want("S", "S") with { Kind = Installer.Core.Drivers.DeviceKind.Scanner }, Want("P1", "P1"), Want("P2", "P2")));
        Assert.Equal([(1, "P1", "Máy in (2)"), (2, "P2", null), (1, "S", "Máy scan (1)")], vm.Drivers.Select(r => (r.Stt, r.Want.Name, r.Group)));
    }

    [Fact]
    public async Task Cancel_stops_the_remaining_driver_rows()
    {
        var (vm, _, dir) = Make(Exe(Fixtures.Sha(Signed)));
        vm.FetchDriver = (w, ct) =>
        {
            vm.CancelDriversCommand.Execute(null);   // "Hủy" pressed while the first row searches
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new Installer.Updater.Drivers.DriverFetchResult("Không tìm thấy", null, null));
        };
        Assert.False(vm.CancelDriversCommand.CanExecute(null));
        await vm.OpenDriversAsync(WantFile(dir, Want("A", "A"), Want("B", "B")));
        Assert.All(vm.Drivers, r => Assert.Equal(DriverRowState.Waiting, r.State));
        Assert.False(vm.CancelDriversCommand.CanExecute(null));
        Assert.False(vm.Busy);
    }

    [Fact]
    public async Task A_file_that_is_not_a_driver_list_says_so()
    {
        var (vm, _, dir) = Make(Exe(Fixtures.Sha(Signed)));
        var f = Path.Combine(dir, "x.json");
        File.WriteAllText(f, "not json");
        await vm.OpenDriversAsync(f);
        Assert.StartsWith("Lỗi: x.json", vm.Status);
        Assert.Empty(vm.Drivers);
    }
}
