using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Admin;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class AppReleaseTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly HttpClient _anon;
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly Guid _vault = Guid.NewGuid();
    readonly byte[] _zip = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();

    public AppReleaseTests()
    {
        _f = TestServer.Create(_dir);
        _anon = _f.CreateClient();
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "cen", false);
    }

    public void Dispose() { _anon.Dispose(); _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> As(string user, string pw)
    {
        var r = await _anon.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    async Task<HttpClient> AdminWithVault()
    {
        var c = await As("admin", "adm");
        var full = Catalog.Empty() with { Version = 1 };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, _vault), _key.Priv);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", new CatalogPush(json, sig, Convert.ToBase64String(_key.Pub), full))).StatusCode);
        return c;
    }

    AppRelease Rel(string version, byte[]? zip = null, long? size = null) =>
        new(version, Convert.ToHexString(SHA256.HashData(zip ?? _zip)).ToLowerInvariant(), size ?? (zip ?? _zip).Length, DateTimeOffset.UtcNow);

    static HttpRequestMessage Put(AppRelease r, byte[] priv, byte[] body, string? sigOverride = null)
    {
        var (json, sig) = AppRelease.Sign(r, priv);
        var m = new HttpRequestMessage(HttpMethod.Put, "/api/admin/app") { Content = new ByteArrayContent(body) };
        m.Headers.Add(AppReleaseEndpoints.ManifestHeader, Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        m.Headers.Add(AppReleaseEndpoints.SignatureHeader, sigOverride ?? sig);
        return m;
    }

    string AppDir => Path.Combine(_dir, "app");
    string[] Leftovers() => Directory.Exists(AppDir) ? Directory.GetFiles(AppDir).Where(f => !f.EndsWith(".zip")).ToArray() : [];

    [Fact]
    public async Task Admin_uploads_a_signed_release_and_anyone_reads_latest()
    {
        var c = await AdminWithVault();
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/app/latest")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Put(Rel("3.10.0"), _key.Priv, _zip))).StatusCode);   // 10 > 3, not text order
        var latest = await _anon.GetFromJsonAsync<SignedJson>("/api/app/latest");
        var r = AppRelease.Open(latest!.Json, latest.SigB64, _key.Pub);
        Assert.Equal("3.10.0", r!.Version);
        Assert.Equal(_zip, await _anon.GetByteArrayAsync("/api/app/package/3.10.0"));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Release_with_wrong_sha_or_signature_or_old_version_is_refused()
    {
        var c = await AdminWithVault();
        var other = CatalogSigner.NewKeyPair();
        var wrongSha = Rel("3.3.0") with { Sha256 = new string('0', 64) };
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(wrongSha, _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(Rel("3.3.0"), other.PrivatePkcs8, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip, "AAAA"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/app/latest")).StatusCode);
        Assert.Empty(Leftovers());

        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);   // a failed upload can be retried
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Put(Rel("3.2.9"), _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Put(Rel("3.3"), _key.Priv, _zip))).StatusCode);
    }

    [Fact]
    public async Task Package_download_supports_range()
    {
        var c = await AdminWithVault();
        await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip));
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/app/package/3.3.0");
        req.Headers.Range = new RangeHeaderValue(100, 199);
        var r = await _anon.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal(_zip[100..200], await r.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/app/package/9.9.9")).StatusCode);
    }

    ServerList List(int version, Guid? vault = null, byte[]? pub = null, string? pubB64 = null, List<string>? addresses = null, int port = 8443, string? pin = null) =>
        new(new ServerConfig(addresses ?? ["10.0.0.5"], port, pin ?? Convert.ToBase64String(new byte[32]), vault ?? _vault, pubB64 ?? Convert.ToBase64String(pub ?? _key.Pub)), version);

    static Task<HttpResponseMessage> PutList(HttpClient c, ServerList l, byte[] priv)
    {
        var (json, sig) = ServerList.Sign(l, priv);
        return c.PutAsJsonAsync("/api/admin/server-config", new SignedJson(json, sig));
    }

    [Fact]
    public async Task Server_config_needs_signature_and_a_higher_version()
    {
        var c = await AdminWithVault();
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/server-config")).StatusCode);
        var other = CatalogSigner.NewKeyPair();
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1), other.PrivatePkcs8)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutList(c, List(2), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutList(c, List(2), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutList(c, List(1), _key.Priv)).StatusCode);
        var (json, sig) = ServerList.Sign(List(3, addresses: ["10.0.0.6", "srv.local"]), _key.Priv);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/server-config", new SignedJson(json, sig))).StatusCode);
        var got = await _anon.GetFromJsonAsync<SignedJson>("/api/server-config");
        Assert.Equal(json, got!.Json);   // the exact bytes that were signed
        Assert.Equal(sig, got.SigB64);
        Assert.Equal(["10.0.0.6", "srv.local"], ServerList.Open(got.Json, got.SigB64, _key.Pub)!.Config.Addresses);
    }

    [Fact]
    public async Task Server_config_for_another_vault_or_key_or_with_missing_parts_is_refused()
    {
        var c = await AdminWithVault();
        var other = CatalogSigner.NewKeyPair();
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, vault: Guid.NewGuid()), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, pub: other.PublicSpki), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, addresses: []), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, port: 0), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, port: 70000), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, pin: ""), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, pubB64: "not base64!"), _key.Priv)).StatusCode);
        foreach (var bad in new[] { "10.0.0.5:8443", "https://srv", "[::1]", "a b", "srv/x", " 10.0.0.5", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, addresses: [bad]), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, addresses: ["srv.local", "SRV.local"]), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/server-config")).StatusCode);
        var big = await c.PutAsJsonAsync("/api/admin/server-config", new SignedJson(new string('x', 70_000), "AAAA"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
    }

    [Fact]
    public async Task Non_admin_cannot_upload()
    {
        var c = await As("centre", "cen");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutList(c, List(1), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anon.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutList(_anon, List(1), _key.Priv)).StatusCode);
    }

    [Theory]
    [InlineData("..\\..\\evil")]
    [InlineData("../x")]
    [InlineData("3.3.0.1.2")]
    [InlineData("3.3.0\\..")]
    [InlineData("v3")]
    [InlineData("")]
    [InlineData("3.3.0\n")]
    [InlineData("\uFF13.\uFF13")]
    [InlineData("0.\u0663")]
    public async Task A_version_that_is_not_digits_and_dots_never_reaches_a_path(string version)
    {
        var c = await AdminWithVault();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(Rel(version), _key.Priv, _zip))).StatusCode);
        Assert.Empty(Directory.Exists(AppDir) ? Directory.GetFileSystemEntries(AppDir) : []);
        Assert.False(File.Exists(Path.Combine(_dir, "evil.zip")));
        Assert.NotEqual(HttpStatusCode.OK, (await _anon.GetAsync("/api/app/package/" + Uri.EscapeDataString(version))).StatusCode);
    }

    [Fact]
    public async Task Oversized_or_short_body_and_a_server_cap_leave_nothing_and_a_retry_works()
    {
        var c = await AdminWithVault();
        var tooBig = _zip.Concat(new byte[10]).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, tooBig))).StatusCode);      // more than the manifest says
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip[..100]))).StatusCode); // interrupted: fewer bytes
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put(Rel("3.3.0", size: (1L << 30) + 1), _key.Priv, _zip))).StatusCode);
        Assert.Empty(Leftovers());
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/app/latest")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);
    }

    [Fact]
    public async Task Two_uploads_of_one_version_at_once_leave_one_good_release()
    {
        var c = await AdminWithVault();
        var rs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))));
        Assert.Single(rs, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.All(rs.Where(r => r.StatusCode != HttpStatusCode.NoContent), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(_zip, await _anon.GetByteArrayAsync("/api/app/package/3.3.0"));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_server_without_a_vault_answers_clearly()
    {
        var c = await As("admin", "adm");
        var (priv, _) = _key;
        var r = await c.SendAsync(Put(Rel("3.3.0"), priv, _zip));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("kho", await r.Content.ReadAsStringAsync());
        var l = await PutList(c, List(1), priv);
        Assert.Equal(HttpStatusCode.Conflict, l.StatusCode);
        Assert.Contains("kho", await l.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_open_download_pool_is_separate_from_the_signed_in_one()
    {
        var c = await AdminWithVault();
        await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip));
        var blob = new byte[] { 1, 2, 3 };
        var entry = new PackageEntry("7zip", "7-Zip", "24.08", InstallerType.Msi, "7z.msi", "", null, 900, new DetectRule(null, "7-Zip"),
            new(), new(), new(), "7zip.pkg.enc", Convert.ToHexString(SHA256.HashData(blob)).ToLowerInvariant(), "k==");
        var full = Catalog.Empty() with { Version = 2, Packages = new() { entry } };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, _vault), _key.Priv);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/catalog", new CatalogPush(json, sig, Convert.ToBase64String(_key.Pub), full))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsync("/api/admin/blobs/7zip.pkg.enc?sha256=" + entry.Sha256, new ByteArrayContent(blob))).StatusCode);
        var centre = await As("centre", "cen");

        var open = _f.Services.GetRequiredService<Installer.Server.Vault.OpenDownloadSlots>();
        var taken = 0;
        while (open.TryTake()) taken++;
        try
        {
            Assert.Equal(blob, await centre.GetByteArrayAsync("/api/packages/7zip/24.08/blob"));
            var r = await _anon.GetAsync("/api/app/package/3.3.0");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.True(r.Headers.RetryAfter is not null);
        }
        finally { for (var i = 0; i < taken; i++) open.Release(); }
        Assert.Equal(HttpStatusCode.OK, (await _anon.GetAsync("/api/app/package/3.3.0")).StatusCode);
    }

    [Fact]
    public async Task A_list_whose_pin_is_not_the_servers_certificate_is_refused()
    {
        await AdminWithVault();
        var good = Convert.ToBase64String(SHA256.HashData([1]));
        using var f2 = _f.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton(new ServerPin(good))));
        var r = await f2.CreateClient().PostAsJsonAsync("/api/login", new LoginRequest("admin", "adm", "PC", "M-admin"));
        var c = f2.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutList(c, List(1, pin: Convert.ToBase64String(new byte[32])), _key.Priv)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutList(c, List(1, pin: good), _key.Priv)).StatusCode);
        Assert.True(new ServerPin(null).Accepts("anything"));
        Assert.False(new ServerPin(good).Accepts("other"));
    }

    [Fact]
    public async Task The_identical_manifest_again_repairs_a_damaged_zip_but_another_manifest_of_that_version_is_refused()
    {
        var c = await AdminWithVault();
        var rel = Rel("3.3.0");
        var (json, sig) = AppRelease.Sign(rel, _key.Priv);
        HttpRequestMessage Same() => new(HttpMethod.Put, "/api/admin/app")
        {
            Content = new ByteArrayContent(_zip),
            Headers = { { AppReleaseEndpoints.ManifestHeader, Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) }, { AppReleaseEndpoints.SignatureHeader, sig } },
        };
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Same())).StatusCode);
        File.WriteAllBytes(Path.Combine(AppDir, "3.3.0.zip"), [9, 9]);   // damaged on disk
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Same())).StatusCode);
        Assert.Equal(_zip, await _anon.GetByteArrayAsync("/api/app/package/3.3.0"));
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Put(rel with { At = rel.At.AddSeconds(1) }, _key.Priv, _zip))).StatusCode);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Releases_signed_by_an_older_key_do_not_count()
    {
        var c = await AdminWithVault();
        var old = CatalogSigner.NewKeyPair();
        var (json, sig) = AppRelease.Sign(Rel("9.0.0"), old.PrivatePkcs8);
        using (var db = _f.Services.GetRequiredService<Installer.Server.Data.ServerDb>().Open())
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO releases(version, json, sig) VALUES('9.0.0', $j, $s)";
            cmd.Parameters.AddWithValue("$j", json);
            cmd.Parameters.AddWithValue("$s", sig);
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(HttpStatusCode.NotFound, (await _anon.GetAsync("/api/app/latest")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Put(Rel("3.3.0"), _key.Priv, _zip))).StatusCode);   // higher than the ignored 9.0.0
        var latest = (await _anon.GetFromJsonAsync<SignedJson>("/api/app/latest"))!;
        Assert.Equal("3.3.0", AppRelease.Open(latest.Json, latest.SigB64, _key.Pub)!.Version);
    }

    [Fact]
    public void Leftover_uploads_are_deleted_at_startup()
    {
        Directory.CreateDirectory(AppDir);
        File.WriteAllBytes(Path.Combine(AppDir, "upload-abc.tmp"), [1]);
        File.WriteAllBytes(Path.Combine(AppDir, "3.3.0.zip"), [1]);
        using var f = TestServer.Create(_dir);
        using var _ = f.CreateClient();
        Assert.False(File.Exists(Path.Combine(AppDir, "upload-abc.tmp")));
        Assert.True(File.Exists(Path.Combine(AppDir, "3.3.0.zip")));
    }

    [Fact]
    public void Signed_documents_do_not_open_as_one_another()
    {
        var (priv, pub) = _key;
        var (aj, asig) = AppRelease.Sign(Rel("3.3.0"), priv);
        var (lj, lsig) = ServerList.Sign(List(1), priv);
        var (hj, hsig) = CatalogHeader.Sign(CatalogHeader.Build(Catalog.Empty(), _vault), priv);
        var (mj, msig) = Installer.Core.Scanning.MasterSigner.Sign([], DateTimeOffset.UtcNow, priv);
        var docs = new[] { ("app", aj, asig), ("list", lj, lsig), ("header", hj, hsig), ("master", mj, msig) };
        foreach (var (name, j, s) in docs)
        {
            if (name != "app") Assert.Null(AppRelease.Open(j, s, pub));
            if (name != "list") Assert.Null(ServerList.Open(j, s, pub));
            if (name != "header") Assert.ThrowsAny<Exception>(() => CatalogHeader.Open(new CatalogView(j, s, new()), pub));
            if (name != "master") Assert.ThrowsAny<Exception>(() => Installer.Core.Scanning.MasterSigner.Open(j, s, pub));
        }
        Assert.NotNull(AppRelease.Open(aj, asig, pub));
        Assert.NotNull(ServerList.Open(lj, lsig, pub));
    }

    [Fact]
    public async Task The_connection_probe_skips_an_address_that_is_not_a_url_and_a_later_good_one_connects()
    {
        using var http = new HttpClient(new Ok("good"));
        var chosen = await ServerClient.FirstAnswering(["bad host", "a:b:c", "good"],
            a => ServerClient.Ping(http, $"https://{a}:8443/", TimeSpan.FromSeconds(5)));
        Assert.Equal("good", chosen);
    }

    sealed class Ok(string host) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(r.RequestUri!.Host == host ? HttpStatusCode.OK : HttpStatusCode.NotFound));
    }
}
