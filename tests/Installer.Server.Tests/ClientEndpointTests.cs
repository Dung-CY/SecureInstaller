using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ClientEndpointTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly Guid _vault = Guid.NewGuid();
    readonly ServerVault _sv;
    readonly byte[] _blob = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    public ClientEndpointTests()
    {
        _f = TestServer.Create(_dir);
        _sv = _f.Services.GetRequiredService<ServerVault>();
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "cen", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        using (var c = _f.Services.GetRequiredService<ServerDb>().Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES('guest','1')";
            cmd.ExecuteNonQuery();
        }
        Push(1, Pkg("shared", "1.0", forUnit: true, forGuest: true, data: new("%TEMP%\\x", new() { "{DonVi} => cfg.ini" })),
            Pkg("centre-only", "1.0", data: new("%TEMP%\\x", new() { "*" })));
        foreach (var id in new[] { "shared", "centre-only" })
        {
            File.WriteAllBytes(_sv.BlobPath(id + ".pkg.enc"), _blob);
            Directory.CreateDirectory(_sv.DocsDir(id + ".pkg.enc"));
            File.WriteAllText(Path.Combine(_sv.DocsDir(id + ".pkg.enc"), "doc.txt"), "doc");
            Directory.CreateDirectory(_sv.DataDir(id));
            File.WriteAllText(Path.Combine(_sv.DataDir(id), "LamThao.ini"), "lt");
            File.WriteAllText(Path.Combine(_sv.DataDir(id), "UBND.ini"), "ubnd");
        }
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    PackageEntry Pkg(string id, string ver, bool forUnit = false, bool forGuest = false, bool hidden = false, DataCopy? data = null) =>
        new(id, id, ver, InstallerType.Msi, "x.msi", "", null, 100, new DetectRule(null, id), new(), new(), new(),
            id + ".pkg.enc", new string('a', 64), "KEY-" + id, Data: data, Hidden: hidden, ForUnit: forUnit, ForGuest: forGuest);

    void Push(int version, params PackageEntry[] pkgs)
    {
        var full = Catalog.Empty() with { Version = version, Packages = pkgs.ToList() };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, _vault), _key.Priv);
        Assert.Equal(PushResult.Ok, _sv.Push(new(json, sig, Convert.ToBase64String(_key.Pub), full)));
    }

    async Task<HttpClient> As(string user, string pw)
    {
        var anon = _f.CreateClient();
        var r = user == "guest"
            ? await anon.PostAsJsonAsync("/api/login/guest", new GuestLoginRequest("PC", "M-guest"))
            : await anon.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    static (string User, string Pw) Who(string role) => role switch { "unit" => ("lt", "lt"), _ => ("guest", "") };

    [Fact]
    public async Task Guest_view_contains_only_guest_packages_and_no_keys()
    {
        var c = await As("guest", "");
        var view = (await c.GetFromJsonAsync<CatalogView>("/api/catalog"))!;
        var p = Assert.Single(view.Packages);
        Assert.Equal("shared", p.Id);
        Assert.Equal("", p.KeyB64);
        Assert.DoesNotContain("KEY-", System.Text.Json.JsonSerializer.Serialize(view));
        var centre = (await (await As("centre", "cen")).GetFromJsonAsync<CatalogView>("/api/catalog"))!;
        Assert.Equal(2, centre.Packages.Count);
    }

    [Theory]
    [InlineData("unit", "key")]
    [InlineData("unit", "blob")]
    [InlineData("unit", "docs")]
    [InlineData("unit", "files")]
    [InlineData("unit", "file")]
    [InlineData("guest", "key")]
    [InlineData("guest", "blob")]
    [InlineData("guest", "docs")]
    [InlineData("guest", "files")]
    [InlineData("guest", "file")]
    public async Task Unit_and_guest_get_403_for_key_blob_docs_and_data_of_a_package_they_cannot_see(string role, string what)
    {
        var (u, pw) = Who(role);
        var c = await As(u, pw);
        var url = what switch
        {
            "key" => "/api/packages/centre-only/1.0/key",
            "blob" => "/api/packages/centre-only/1.0/blob",
            "docs" => "/api/packages/centre-only/1.0/docs/doc.txt",
            "files" => "/api/packages/centre-only/data/files",
            _ => "/api/packages/centre-only/data/file?path=LamThao.ini",
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(url.Replace("centre-only", "nope"))).StatusCode);
    }

    [Fact]
    public async Task Hiding_a_package_after_the_view_was_fetched_makes_its_key_403()
    {
        var c = await As("guest", "");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/packages/shared/1.0/key")).StatusCode);
        Push(2, Pkg("shared", "1.0", forUnit: true, forGuest: true, hidden: true));
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/packages/shared/1.0/key")).StatusCode);
        // Admin still gets it, and every fetch is logged.
        var key = await (await As("admin", "adm")).GetFromJsonAsync<System.Text.Json.JsonElement>("/api/packages/shared/1.0/key");
        Assert.Equal("KEY-shared", key.GetProperty("keyB64").GetString());
        using var db = _f.Services.GetRequiredService<ServerDb>().Open();
        using var q = db.CreateCommand();
        q.CommandText = "SELECT username, json FROM logs ORDER BY ts";
        using var r = q.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal("Khách", r.GetString(0));
        Assert.Contains("\"action\": \"key\"", r.GetString(1));
        Assert.True(r.Read());
        Assert.Equal("admin", r.GetString(0));
        Assert.False(r.Read());
    }

    [Fact]
    public async Task Docs_key_falls_back_to_the_package_key()
    {
        var c = await As("centre", "cen");
        var k = await c.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/packages/shared/1.0/docskey");
        Assert.Equal("KEY-shared", k.GetProperty("keyB64").GetString());
        Assert.Equal("doc", await c.GetStringAsync("/api/packages/shared/1.0/docs/doc.txt"));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/packages/shared/1.0/docs/..%5Cx")).StatusCode);
    }

    [Fact]
    public async Task Blob_supports_range_requests()
    {
        var c = await As("centre", "cen");
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/packages/shared/1.0/blob");
        req.Headers.Range = new RangeHeaderValue(10, null);
        var r = await c.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal(_blob.Length - 10, (await r.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal(_blob.Length, (await c.GetByteArrayAsync("/api/packages/shared/1.0/blob")).Length);
    }

    [Fact]
    public async Task Unit_account_gets_only_its_own_unit_file()
    {
        var c = await As("lt", "lt");
        Assert.Equal(new[] { "LamThao.ini" }, await c.GetFromJsonAsync<string[]>("/api/packages/shared/data/files?unit=UBND"));
        Assert.Equal("lt", await c.GetStringAsync("/api/packages/shared/data/file?path=LamThao.ini&unit=UBND"));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/packages/shared/data/file?path=UBND.ini&unit=UBND")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/packages/shared/data/file?path=..%5C..%5Ccatalog.dat")).StatusCode);
        var centre = await As("centre", "cen");
        Assert.Equal(new[] { "UBND.ini" }, await centre.GetFromJsonAsync<string[]>("/api/packages/shared/data/files?unit=UBND"));
    }

    [Fact]
    public async Task Star_line_lists_every_file()
    {
        var c = await As("centre", "cen");
        var files = (await c.GetFromJsonAsync<string[]>("/api/packages/centre-only/data/files"))!.OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "LamThao.ini", "UBND.ini" }, files);
    }

    [Fact]
    public async Task A_DuLieu_error_reaches_the_client_as_its_Vietnamese_text()
    {
        Directory.Delete(_sv.DataDir("shared"), true);
        using var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync("centre", "cen", "PC", "M-c");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => c.GetDataFilesAsync("shared", "LamThao"));
        Assert.StartsWith("Không thấy thư mục dữ liệu", ex.Message);
    }

    [Fact]
    public void Zero_concurrent_downloads_is_refused_at_startup()
    {
        using var f = TestServer.Create(Path.Combine(_dir, "zero")).WithWebHostBuilder(b => b.UseSetting("SecureInstaller:MaxConcurrentDownloads", "0"));
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("MaxConcurrentDownloads", ex.ToString());
    }

    [Fact]
    public async Task Without_a_stored_catalog_the_catalog_is_404()
    {
        using var f = TestServer.Create(Path.Combine(_dir, "empty"));
        f.Services.GetRequiredService<Accounts>().Create("centre", AccountRole.Centre, null, "cen", false);
        var anon = f.CreateClient();
        var r = await anon.PostAsJsonAsync("/api/login", new LoginRequest("centre", "cen", "PC", "M"));
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/catalog")).StatusCode);
    }
}
