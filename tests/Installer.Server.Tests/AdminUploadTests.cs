using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class AdminUploadTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly HttpClient _http;
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly Guid _vault = Guid.NewGuid();
    const string SecretKey = "TOP-SECRET-PACKAGE-KEY-b64==";

    public AdminUploadTests()
    {
        _f = TestServer.Create(_dir);
        _http = _f.CreateClient();
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "cen", false);
    }

    public void Dispose() { _http.Dispose(); _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> As(string user, string pw)
    {
        var r = await _http.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    PackageEntry Pkg() => new("7zip", "7-Zip", "24.08", InstallerType.Msi, "7z.msi", "", null, 900, new DetectRule(null, "7-Zip"),
        new(), new(), new(), "7zip.pkg.enc", new string('a', 64), SecretKey);

    CatalogPush Push(int version, byte[]? priv = null, byte[]? pub = null, bool tamper = false)
    {
        var full = Catalog.Empty() with { Version = version, Packages = new() { Pkg() } };
        var h = CatalogHeader.Build(full, _vault);
        if (tamper) h.EntryHashes["7zip|24.08"] = new string('0', 64);
        var (json, sig) = CatalogHeader.Sign(h, priv ?? _key.Priv);
        return new(json, sig, Convert.ToBase64String(pub ?? _key.Pub), full);
    }

    [Fact]
    public async Task Centre_cannot_upload()
    {
        var c = await As("centre", "cen");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/admin/state")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync("/api/admin/catalog", Push(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsync("/api/admin/docs/a.pkg.enc/x.txt", new StringContent("x"))).StatusCode);
    }

    [Fact]
    public async Task First_catalog_push_sets_the_signing_key_and_a_different_key_is_refused_later()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", Push(1))).StatusCode);
        var vault = _f.Services.GetRequiredService<ServerVault>();
        Assert.Equal(_key.Pub, vault.SigningPublicSpki);
        Assert.Equal(_vault, vault.VaultId);
        Assert.Equal(SecretKey, vault.Full!.Packages[0].KeyB64);
        var other = CatalogSigner.NewKeyPair();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Push(2, other.PrivatePkcs8, other.PublicSpki))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", Push(2))).StatusCode);
    }

    [Fact]
    public async Task A_header_whose_hashes_do_not_match_the_entries_is_refused()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Push(1, tamper: true))).StatusCode);
        Assert.Null(_f.Services.GetRequiredService<ServerVault>().Full);
    }

    [Fact]
    public async Task An_older_or_equal_version_is_refused()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", Push(5))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PutAsJsonAsync("/api/admin/catalog", Push(5))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PutAsJsonAsync("/api/admin/catalog", Push(4))).StatusCode);
    }

    [Fact]
    public async Task Blob_with_wrong_sha_is_not_kept_and_right_sha_is()
    {
        var c = await As("admin", "adm");
        var data = Encoding.UTF8.GetBytes("hello blob");
        var bad = await c.PutAsync("/api/admin/blobs/x.pkg.enc?sha256=" + new string('0', 64), new ByteArrayContent(data));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var path = _f.Services.GetRequiredService<ServerVault>().BlobPath("x.pkg.enc");
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));
        var good = await c.PutAsync("/api/admin/blobs/x.pkg.enc?sha256=" + Convert.ToHexString(SHA256.HashData(data)), new ByteArrayContent(data));
        Assert.Equal(HttpStatusCode.NoContent, good.StatusCode);
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Data_path_escaping_the_package_folder_is_refused()
    {
        var c = await As("admin", "adm");
        foreach (var rel in new[] { "..%5Cx", "a%5C..%5C..%5Cx", "C:%5Cx" })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsync("/api/admin/data/7zip/" + rel, new StringContent("x"))).StatusCode);
        // An encoded slash stays a literal file name inside the package folder, never a separator.
        await c.PutAsync("/api/admin/data/7zip/..%2Fx", new StringContent("x"));
        Assert.False(File.Exists(Path.Combine(_dir, "DuLieu", "x")));
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsync("/api/admin/data/7zip/sub/LamThao.xml", new StringContent("x"))).StatusCode);
        Assert.True(File.Exists(Path.Combine(_dir, "DuLieu", "7zip", "sub", "LamThao.xml")));
    }

    [Fact]
    public async Task Catalog_file_on_disk_is_not_plain_json()
    {
        var c = await As("admin", "adm");
        await c.PutAsJsonAsync("/api/admin/catalog", Push(1));
        var bytes = File.ReadAllBytes(Path.Combine(_dir, "vault", "catalog.dat"));
        Assert.DoesNotContain(SecretKey, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Account_push_is_an_upsert()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/admin/accounts", new AccountPush("lt", AccountRole.Unit, "LamThao", "p1", true))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/admin/accounts", new AccountPush("LT", AccountRole.Unit, "LamThao", "p2", false))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/login", new LoginRequest("lt", "p2", "PC", "M-lt"))).StatusCode);
    }

    CatalogPush Custom(Func<CatalogHeader, CatalogHeader> edit, int fullVersion = 1, List<Installer.Core.Drivers.DriverInfo>? drivers = null)
    {
        var full = Catalog.Empty() with { Version = fullVersion, Packages = new() { Pkg() }, Drivers = drivers };
        var (json, sig) = CatalogHeader.Sign(edit(CatalogHeader.Build(full, _vault)), _key.Priv);
        return new(json, sig, Convert.ToBase64String(_key.Pub), full);
    }

    [Fact]
    public async Task A_signed_header_that_differs_from_the_body_is_refused()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Custom(h => h with { Version = 10 }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Custom(h => h with { Units = new() { "LamThao" } }))).StatusCode);
        Assert.Null(_f.Services.GetRequiredService<ServerVault>().Full);
    }

    [Fact]
    public async Task A_damaged_stored_catalog_stops_the_server_clearly_and_a_failed_write_keeps_the_old_one()
    {
        var c = await As("admin", "adm");
        await c.PutAsJsonAsync("/api/admin/catalog", Push(1));
        var vault = _f.Services.GetRequiredService<ServerVault>();
        var file = Path.Combine(_dir, "vault", "catalog.dat");
        Directory.CreateDirectory(file + ".tmp");   // makes the next write fail
        Assert.ThrowsAny<Exception>(() => vault.Push(Push(2)));
        Directory.Delete(file + ".tmp");
        Assert.Equal(1, new ServerVault(_dir).Full!.Version);

        var bytes = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(file, bytes);
        Assert.Throws<InvalidDataException>(() => new ServerVault(_dir));
    }

    static readonly Installer.Core.Drivers.DriverInfo Driver = new("drv-aaa", "Canon LBP2900", "Printer", "Canon", null, new() { "X" }, new() { "Y" }, "00", "MS");

    /// <summary>Rewrites the stored catalog as JSON, like another version of the server would have written it.</summary>
    void EditStored(Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var file = Path.Combine(_dir, "vault", "catalog.dat");
        var st = System.Text.Json.Nodes.JsonNode.Parse(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.LocalMachine))!;
        edit(st["full"]!.AsObject());
        File.WriteAllBytes(file, ProtectedData.Protect(Encoding.UTF8.GetBytes(st.ToJsonString()), null, DataProtectionScope.LocalMachine));
    }

    [Fact]
    public async Task A_catalog_stored_by_a_server_that_knew_no_drivers_loads_with_the_signed_ones()
    {
        var c = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", Custom(h => h, drivers: new() { Driver }))).StatusCode);
        EditStored(full => Assert.True(full.Remove("drivers")));   // a pre-3b server kept the signed header text but dropped the unknown field

        var d = Assert.Single(new ServerVault(_dir).Full!.Drivers!);
        Assert.Equal(("drv-aaa", "Canon LBP2900"), (d.PackageId, d.Name));

        EditStored(full => full["drivers"] = new System.Text.Json.Nodes.JsonArray());   // present but different: still damaged
        Assert.Throws<InvalidDataException>(() => new ServerVault(_dir));
    }

    [Fact]
    public async Task A_push_whose_drivers_differ_from_the_signed_header_is_refused()
    {
        var c = await As("admin", "adm");
        var other = Driver with { Name = "Khác" };
        foreach (var signed in new List<Installer.Core.Drivers.DriverInfo>?[] { new() { other }, null })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Custom(h => h with { Drivers = signed }, drivers: new() { Driver }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/catalog", Custom(h => h with { Drivers = new() { Driver } }))).StatusCode);   // body without them
        Assert.Null(_f.Services.GetRequiredService<ServerVault>().Full);
    }

    [Fact]
    public async Task A_demoted_admin_loses_the_old_token_and_the_last_or_own_admin_cannot_be_demoted()
    {
        _f.Services.GetRequiredService<Accounts>().Create("admin2", AccountRole.Admin, null, "ad2", false);
        var a1 = await As("admin", "adm");
        var a2 = await As("admin2", "ad2");
        Assert.Equal(HttpStatusCode.BadRequest, (await a1.PostAsJsonAsync("/api/admin/accounts", new AccountPush("admin", AccountRole.Centre, null, "x", false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a1.PostAsJsonAsync("/api/admin/accounts", new AccountPush("admin2", AccountRole.Centre, null, "x", false))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a2.GetAsync("/api/admin/state")).StatusCode);
        // admin is now the only admin
        Assert.Equal(HttpStatusCode.BadRequest, (await a1.PostAsJsonAsync("/api/admin/accounts", new AccountPush("admin", AccountRole.Centre, null, "x", false))).StatusCode);
    }

    [Fact]
    public async Task Referenced_blob_cannot_be_deleted()
    {
        var c = await As("admin", "adm");
        var vault = _f.Services.GetRequiredService<ServerVault>();
        foreach (var name in new[] { "7zip.pkg.enc", "old.pkg.enc" })
        {
            var data = Encoding.UTF8.GetBytes(name);
            await c.PutAsync($"/api/admin/blobs/{name}?sha256=" + Convert.ToHexString(SHA256.HashData(data)), new ByteArrayContent(data));
        }
        await c.PutAsJsonAsync("/api/admin/catalog", Push(1));

        // A client may still be downloading a blob the catalog lists, so it stays.
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync("/api/admin/blobs/7ZIP.pkg.enc")).StatusCode);
        Assert.True(File.Exists(vault.BlobPath("7zip.pkg.enc")));
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("/api/admin/blobs/old.pkg.enc")).StatusCode);
        Assert.False(File.Exists(vault.BlobPath("old.pkg.enc")));
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync("/api/admin/blobs/old.pkg.enc")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.DeleteAsync("/api/admin/blobs/..%5Cx")).StatusCode);
    }
}
