using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Signed = Installer.Core.Scanning.MasterBlob;
using MasterBlob = Installer.Core.Server.MasterBlob;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class MasterEndpointTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    public MasterEndpointTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "c", false);
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    void PushCatalog()
    {
        var full = Catalog.Empty() with { Version = 1 };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, Guid.NewGuid()), _key.Priv);
        Assert.Equal(PushResult.Ok, _f.Services.GetRequiredService<ServerVault>().Push(new(json, sig, Convert.ToBase64String(_key.Pub), full)));
    }

    async Task<HttpClient> As(string user, string pw)
    {
        var r = await _f.CreateClient().PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    MasterBlob Blob(params string[] ids)
    {
        var (j, s) = Signed.Sign(ids.Select(i => new SystemMachine("LamThao", "PC-" + i, i, "Dell")), T0, _key.Priv);
        return new(j, s);
    }

    static List<SystemMachine> Machines(MasterBlob b, byte[] pub) => Signed.Open(b.Json, b.SigB64, pub).Machines;

    [Fact]
    public async Task Admin_saves_master_and_the_previous_version_becomes_the_backup()
    {
        PushCatalog();
        var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/master")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/master/backup-info")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/master", Blob("S1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/master/backup-info")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/master", Blob("S1", "S2"))).StatusCode);
        var cur = (await admin.GetFromJsonAsync<MasterBlob>("/api/master"))!;
        Assert.Equal(2, Machines(cur, _key.Pub).Count);
        var info = await (await admin.GetAsync("/api/master/backup-info")).Content.ReadAsStringAsync();
        Assert.Contains("\"count\":1", info);
    }

    [Fact]
    public async Task A_bad_signature_is_refused_and_nothing_changes()
    {
        PushCatalog();
        var admin = await As("admin", "adm");
        var good = Blob("S1");
        await admin.PutAsJsonAsync("/api/master", good);
        var other = CatalogSigner.NewKeyPair();
        var (j, s) = Signed.Sign(new[] { new SystemMachine("U", "H", "EVIL") }, T0, other.PrivatePkcs8);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/master", new MasterBlob(j, s))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/master", good with { Json = good.Json.Replace("S1", "S9") })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/master", good with { SigB64 = "###" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync("/api/master", new StringContent("null", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(good, await admin.GetFromJsonAsync<MasterBlob>("/api/master"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/master/backup-info")).StatusCode);
    }

    [Fact]
    public async Task Save_before_any_catalog_push_is_409()
    {
        var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/master", Blob("S1"))).StatusCode);
    }

    [Fact]
    public async Task Centre_reads_but_cannot_save_or_restore()
    {
        PushCatalog();
        var admin = await As("admin", "adm");
        await admin.PutAsJsonAsync("/api/master", Blob("S1"));
        await admin.PutAsJsonAsync("/api/master", Blob("S2"));
        var c = await As("centre", "c");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/master")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/master/backup-info")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync("/api/master", Blob("S3"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync("/api/master/restore", null)).StatusCode);
        Assert.Equal("S2", Machines((await c.GetFromJsonAsync<MasterBlob>("/api/master"))!, _key.Pub).Single().Ids);
    }

    [Fact]
    public async Task Restore_brings_back_the_backup()
    {
        PushCatalog();
        var admin = await As("admin", "adm");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/master/restore", null)).StatusCode);
        await admin.PutAsJsonAsync("/api/master", Blob("S1"));
        await admin.PutAsJsonAsync("/api/master", Blob("S2"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/api/master/restore", null)).StatusCode);
        Assert.Equal("S1", Machines((await admin.GetFromJsonAsync<MasterBlob>("/api/master"))!, _key.Pub).Single().Ids);
        Assert.Contains("\"count\":1", await (await admin.GetAsync("/api/master/backup-info")).Content.ReadAsStringAsync());
    }
}
