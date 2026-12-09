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
        var (vm, store, _) = Make(Exe(Fixtures.Sha(Signed)));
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
        Assert.Equal($"Hãng ký số: {SignedBy} ✓", seen.SignerText);
        Assert.Empty(store.Load());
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
        Assert.Equal((RowState.Error, "Lỗi: mất kết nối"), (down.State, down.StateText));
        Assert.Equal("—", tay.NewerText);
        Assert.Equal("Đã kiểm tra lúc 14:05 · 1 phần mềm có bản mới", vm.Status);
        Assert.Equal("Tải về (1)", vm.DownloadLabel);
    }
}
