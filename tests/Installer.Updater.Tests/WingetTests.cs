using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Installer.Updater.Winget;

namespace Installer.Updater.Tests;

public class WingetTests
{
    static async Task<(WingetIndex Index, FakeHandler Handler, string Cache)> Load(Func<HttpRequestMessage, HttpResponseMessage>? more = null)
    {
        var msix = Fixtures.StandardMsix();
        var h = new FakeHandler(r => r.RequestUri!.ToString() == Fixtures.Cdn + "source2.msix" ? Fixtures.Bytes(msix)
            : more?.Invoke(r) ?? new HttpResponseMessage(HttpStatusCode.NotFound));
        var cache = Fixtures.NewDir();
        return (await WingetIndex.LoadAsync(new HttpClient(h), cache, default), h, cache);
    }

    [Fact]
    public async Task Search_finds_by_name_id_and_moniker()
    {
        var (index, _, _) = await Load();
        var hit = Assert.Single(index.Search("chrome"));
        Assert.Equal(new WingetHit("Google.Chrome", "Google Chrome", "google", "143.0.7499.41"), hit);
        Assert.Equal("Mozilla.Firefox", Assert.Single(index.Search("Mozilla.Fire")).Id);
        Assert.Equal("Notepad++.Notepad++", Assert.Single(index.Search("notepad++")).Id);
        Assert.Equal("Mozilla.Firefox", Assert.Single(index.Search("mozillafire")).Id);   // norm_names2
        Assert.Equal("Acme.Tool", Assert.Single(index.Search("50_")).Id);                  // _ is literal
        Assert.Empty(index.Search("5%T"));                                                    // % is literal
        Assert.Empty(index.Search("  "));
    }

    [Fact]
    public async Task Versions_url_uses_the_first_8_hex_of_the_hash()
    {
        var data = Fixtures.VersionData(("142.0.1", "manifests/g/Google/Chrome/142.0.1/aa.yaml", new string('a', 64)),
            ("143.0.7499.41", "manifests/g/Google/Chrome/143.0.7499.41/bb.yaml", new string('b', 64)));
        var (index, h, _) = await Load(r => r.RequestUri!.ToString() == Fixtures.Cdn + "packages/Google.Chrome/bb3bcda9/versionData.mszyml"
            ? Fixtures.Bytes(data) : null);
        var versions = await index.VersionsAsync("Google.Chrome", default);
        Assert.Equal(new[]
        {
            new WingetVersion("Google.Chrome", "143.0.7499.41", "manifests/g/Google/Chrome/143.0.7499.41/bb.yaml", new string('b', 64)),
            new WingetVersion("Google.Chrome", "142.0.1", "manifests/g/Google/Chrome/142.0.1/aa.yaml", new string('a', 64)),
        }, versions);
    }

    [Fact]
    public async Task Manifest_with_a_wrong_sha_is_refused()
    {
        var yaml = Encoding.UTF8.GetBytes(Fixtures.ChromeManifest());
        var (index, _, _) = await Load(r => r.RequestUri!.ToString() == Fixtures.Cdn + "manifests/c.yaml" ? Fixtures.Bytes(yaml) : null);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            index.ManifestAsync(new WingetVersion("Google.Chrome", "143.0.7499.41", "manifests/c.yaml", new string('0', 64)), default));

        var m = await index.ManifestAsync(new WingetVersion("Google.Chrome", "143.0.7499.41", "manifests/c.yaml", Fixtures.Sha(yaml).ToUpperInvariant()), default);
        Assert.Equal(("Google.Chrome", "143.0.7499.41", "Google LLC", "wix", "{C1DFDF69-5945-32F2-A35E-EE94C99C7CF4}", "143.0.7499.41"),
            (m.Id, m.Version, m.Publisher, m.DefaultType, m.UpgradeCode, m.DisplayVersion));
        Assert.Equal(3, m.Installers.Count);
        var x64 = WingetInstaller.Pick(m)!;
        Assert.Equal(("x64", "wix", "machine", "{AAAAAAAA-0000-0000-0000-000000000064}"), (x64.Architecture, x64.Type, x64.Scope, x64.ProductCode));
        Assert.EndsWith("GoogleChromeStandaloneEnterprise64.msi", x64.Url);
    }

    [Fact]
    public void Codes_and_display_version_come_from_the_picked_installer_else_the_root()
    {
        var m = WingetManifest.Parse("""
            PackageIdentifier: A.B
            PackageVersion: 2.0
            InstallerType: msi
            AppsAndFeaturesEntries:
            - DisplayVersion: 2.0.0
              UpgradeCode: '{00000000-0000-0000-0000-000000000000}'
            Installers:
            - Architecture: x86
              InstallerUrl: https://a/x86.msi
              InstallerSha256: 2222222222222222222222222222222222222222222222222222222222222222
              AppsAndFeaturesEntries:
              - UpgradeCode: '{86868686-0000-0000-0000-000000000000}'
                DisplayVersion: 2.0.86
            - Architecture: x64
              InstallerUrl: https://a/x64.msi
              InstallerSha256: 1111111111111111111111111111111111111111111111111111111111111111
              AppsAndFeaturesEntries:
              - UpgradeCode: '{64646464-0000-0000-0000-000000000000}'
            - Architecture: neutral
              InstallerUrl: https://a/n.msi
              InstallerSha256: 3333333333333333333333333333333333333333333333333333333333333333
            """, new WingetVersion("A.B", "2.0", "m.yaml", ""));
        var x64 = WingetInstaller.Pick(m)!;
        Assert.Equal(("x64", "{64646464-0000-0000-0000-000000000000}", "2.0.0"), (x64.Architecture, x64.UpgradeCode, x64.DisplayVersion));
        Assert.Equal(("{86868686-0000-0000-0000-000000000000}", "2.0.86"), (m.Installers[0].UpgradeCode, m.Installers[0].DisplayVersion));
        Assert.Equal(("{00000000-0000-0000-0000-000000000000}", "2.0.0"), (m.Installers[2].UpgradeCode, m.Installers[2].DisplayVersion));
    }

    static WingetInstaller I(string arch, string? type, string? scope = null, string url = "u") => new(arch, url, new string('1', 64), type, scope, null);

    [Fact]
    public void Pick_prefers_x64_machine_msi_and_skips_user_scope_and_msix()
    {
        var m = new WingetManifest("A", "1", null, "exe", null, null, new()
        {
            I("x64", "msix", url: "msix"), I("x64", "msi", "user", "user-msi"), I("x86", "msi", "machine", "x86-msi"),
            I("x64", null, url: "x64-exe"), I("x64", "inno", url: "x64-inno"), I("x64", "wix", "machine", "x64-wix"), I("neutral", "msi", url: "neutral"),
            I("arm64", "msi", url: "arm"),
        });
        Assert.Equal("x64-wix", WingetInstaller.Pick(m)!.Url);
        m.Installers.RemoveAll(i => i.Url == "x64-wix");
        Assert.Equal("x64-inno", WingetInstaller.Pick(m)!.Url);
        m.Installers.RemoveAll(i => i.Url == "x64-inno");
        Assert.Equal("x64-exe", WingetInstaller.Pick(m)!.Url);   // the root type applies
        m.Installers.RemoveAll(i => i.Url.StartsWith("x64"));
        Assert.Equal("x86-msi", WingetInstaller.Pick(m)!.Url);
    }

    [Fact]
    public void Pick_returns_null_when_only_user_or_store_installers()
    {
        var m = new WingetManifest("A", "1", null, null, null, null, new()
            { I("x64", "msi", "user"), I("x64", "msix"), I("x86", "appx"), I("neutral", "pwa"), I("arm64", "exe") });
        Assert.Null(WingetInstaller.Pick(m));
    }

    [Fact]
    public async Task Unchanged_index_is_not_downloaded_again()
    {
        var msix = Fixtures.StandardMsix();
        var h = new FakeHandler(_ =>
        {
            var r = Fixtures.Bytes(msix);
            r.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            r.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
            return r;
        });
        var cache = Fixtures.NewDir();
        await WingetIndex.LoadAsync(new HttpClient(h), cache, default);

        h.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        var index = await WingetIndex.LoadAsync(new HttpClient(h), cache, default);
        Assert.Equal("\"v1\"", h.Requests[1].Headers.IfNoneMatch.Single().ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero), h.Requests[1].Headers.IfModifiedSince);
        Assert.Single(index.Search("chrome"));
    }

    [Fact]
    public async Task Cached_index_is_used_when_offline()
    {
        var (_, h, cache) = await Load();
        h.Answer = _ => throw new HttpRequestException("offline");
        var index = await WingetIndex.LoadAsync(new HttpClient(h), cache, default);
        Assert.Single(index.Search("firefox"));
        Assert.Equal("146.0", index.LatestVersion("Mozilla.Firefox"));

        await Assert.ThrowsAsync<HttpRequestException>(() => WingetIndex.LoadAsync(new HttpClient(h), Fixtures.NewDir(), default));
    }
}
