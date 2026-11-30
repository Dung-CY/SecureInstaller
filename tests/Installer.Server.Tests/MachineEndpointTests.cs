using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class MachineEndpointTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    public MachineEndpointTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre1", AccountRole.Centre, null, "c", false);
        a.Create("centre2", AccountRole.Centre, null, "c", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        using var c = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES('guest','1')";
        cmd.ExecuteNonQuery();
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<HttpClient> As(string user, string pw = "")
    {
        var anon = _f.CreateClient();
        var r = user == "guest"
            ? await anon.PostAsJsonAsync("/api/login/guest", new GuestLoginRequest("PC", "M-guest"))
            : await anon.PostAsJsonAsync("/api/login", new LoginRequest(user, pw, "PC", "M-" + user));
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        return c;
    }

    Task<HttpClient> Admin() => As("admin", "adm");
    Task<HttpClient> Centre(int n = 1) => As("centre" + n, "c");

    static PendingDto P(string ids, bool edited = false, string src = "Quét") => new(T0, src, new SystemMachine("LamThao", "PC-" + ids, ids, "Dell"), edited);

    static RepairRecord Rep(string id) => new(id, "LamThao", "PC", "S1", new DateTime(2026, 11, 1), "admin", "Hỏng", null, null, null, null);

    static ScanBookEntry Scan(string user) => new(T0, user, "LamThao", "PC", "Dell", "X", "S1", new() { "M1" }, new() { "D1" });

    [Fact]
    public async Task Pending_add_merges_compatible_machines_and_edited_flag_round_trips()
    {
        var c = await Centre();
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/machines/pending", new[] { P("S1", edited: true), P("S2") })).StatusCode);
        // a newer row of machine S1 (same serial, one more id) replaces the waiting one
        await c.PostAsJsonAsync("/api/machines/pending", new[] { P("S1 | M1", edited: false, src: "Đăng nhập") });
        var list = (await c.GetFromJsonAsync<List<PendingDto>>("/api/machines/pending"))!;
        Assert.Equal(2, list.Count);
        Assert.Equal("Đăng nhập", list.Single(x => x.Machine.Ids.StartsWith("S1")).Source);
        Assert.False(list.Single(x => x.Machine.Ids.StartsWith("S1")).Edited);
        await c.PostAsJsonAsync("/api/machines/pending", new[] { P("S3", edited: true) });
        Assert.True((await c.GetFromJsonAsync<List<PendingDto>>("/api/machines/pending"))!.Single(x => x.Machine.Ids == "S3").Edited);

        var admin = await Admin();
        await admin.PostAsJsonAsync("/api/machines/pending/remove", new[] { "S1" });
        Assert.DoesNotContain((await c.GetFromJsonAsync<List<PendingDto>>("/api/machines/pending"))!, x => x.Machine.Ids.StartsWith("S1"));
    }

    [Fact]
    public async Task Concurrent_pending_adds_and_repair_saves_all_land()
    {
        var clients = new[] { await Centre(1), await Centre(2) };
        var calls = Enumerable.Range(0, 20).SelectMany(i => new[]
        {
            clients[i % 2].PostAsJsonAsync("/api/machines/pending", new[] { P("SER" + i) }),
            clients[i % 2].PutAsJsonAsync("/api/repairs/R" + i, Rep("R" + i)),
        });
        Assert.All(await Task.WhenAll(calls), r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal(20, (await clients[0].GetFromJsonAsync<List<PendingDto>>("/api/machines/pending"))!.Select(x => x.Machine.Ids).Distinct().Count());
        Assert.Equal(20, (await clients[0].GetFromJsonAsync<List<RepairRecord>>("/api/repairs"))!.Select(x => x.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("unit")]
    [InlineData("guest")]
    public async Task Unit_and_guest_get_403_on_every_machine_and_repair_endpoint_but_can_append_a_scan(string who)
    {
        var c = who == "unit" ? await As("lt", "lt") : await As("guest");
        foreach (var u in new[] { "/api/machines/pending", "/api/machines/ignored", "/api/machines/removed", "/api/repairs", "/api/scanbook" })
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(u)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/pending/remove", new[] { "S1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/ignored", new[] { new IgnoredDto("S1", T0) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/removed", new[] { new RemovedDto(T0, new("U", "H", "S1")) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync("/api/repairs/R1", Rep("R1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.DeleteAsync("/api/repairs/R1")).StatusCode);
        // table: adding to Chờ duyệt is open to any non-guest session (a unit login proposes its own machine)
        Assert.Equal(who == "unit" ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden,
            (await c.PostAsJsonAsync("/api/machines/pending", new[] { P("S1") })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/scanbook", Scan("x"))).StatusCode);
    }

    [Fact]
    public async Task Centre_cannot_remove_pending_or_append_ignored_or_removed()
    {
        var c = await Centre();
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/pending/remove", new[] { "S1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/ignored", new[] { new IgnoredDto("S1", T0) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/machines/removed", new[] { new RemovedDto(T0, new("U", "H", "S1")) })).StatusCode);
        var admin = await Admin();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/machines/ignored", new[] { new IgnoredDto("S1", T0) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/machines/removed", new[] { new RemovedDto(T0, new("U", "H", "S1")) })).StatusCode);
        Assert.Equal("S1", (await c.GetFromJsonAsync<List<IgnoredDto>>("/api/machines/ignored"))!.Single().Ids);
        Assert.Equal("S1", (await c.GetFromJsonAsync<List<RemovedDto>>("/api/machines/removed"))!.Single().Machine.Ids);
    }

    [Fact]
    public async Task Scan_book_entry_user_comes_from_the_session()
    {
        var guest = await As("guest");
        await guest.PostAsJsonAsync("/api/scanbook", Scan("someone-else"));
        var rows = (await (await Centre()).GetFromJsonAsync<List<ScanBookEntry>>("/api/scanbook"))!;
        Assert.Equal(Strings.GuestName, rows.Single().User);
    }

    [Fact]
    public async Task Repair_put_with_mismatched_id_is_400()
    {
        var c = await Centre();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/repairs/R9", Rep("R1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/repairs/R1", Rep("R1"))).StatusCode);
        await c.PutAsJsonAsync("/api/repairs/R1", Rep("R1") with { Reason = "mới" });
        Assert.Equal("mới", (await c.GetFromJsonAsync<List<RepairRecord>>("/api/repairs"))!.Single().Reason);
        await c.DeleteAsync("/api/repairs/R1");
        Assert.Empty((await c.GetFromJsonAsync<List<RepairRecord>>("/api/repairs"))!);
    }

    static StringContent Raw(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    [Fact]
    public async Task Oversized_batch_is_400()
    {
        var admin = await Admin();
        var big = Enumerable.Range(0, 501).Select(i => P("S" + i)).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/machines/pending", big)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/machines/pending/remove", Enumerable.Range(0, 501).Select(i => "S" + i))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/machines/pending", big.Take(500))).StatusCode);
    }

    [Theory]
    [InlineData("/api/machines/pending", "[null]")]
    [InlineData("/api/machines/pending", "[{\"at\":\"2026-11-30T08:00:00+00:00\",\"source\":\"x\",\"machine\":null}]")]
    [InlineData("/api/machines/pending", "[{\"at\":\"2026-11-30T08:00:00+00:00\",\"source\":\"x\",\"machine\":{\"ids\":\" \"}}]")]
    [InlineData("/api/machines/pending/remove", "[null]")]
    [InlineData("/api/machines/pending/remove", "[\" \"]")]
    [InlineData("/api/machines/ignored", "[null]")]
    [InlineData("/api/machines/removed", "[{\"at\":\"2026-11-30T08:00:00+00:00\",\"machine\":null}]")]
    [InlineData("/api/scanbook", "null")]
    public async Task Null_element_is_400(string url, string body)
    {
        var admin = await Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(url, Raw(body))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync("/api/repairs/R1", Raw("null"))).StatusCode);
    }

    [Fact]
    public async Task Scan_book_without_host_or_oversized_is_400_and_null_lists_are_stored_empty()
    {
        var g = await As("guest");
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/scanbook", Scan("x") with { Host = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/scanbook", Scan("x") with { Macs = Enumerable.Range(0, 33).Select(i => "M" + i).ToList() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/scanbook", Scan("x") with { Model = new string('a', 20000) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await g.PostAsync("/api/scanbook", Raw("{\"ts\":\"2026-11-30T08:00:00+00:00\",\"host\":\"PC\"}"))).StatusCode);
        var row = (await (await Centre()).GetFromJsonAsync<List<ScanBookEntry>>("/api/scanbook"))!.Single();
        Assert.Empty(row.Macs);
        Assert.Empty(row.Disks);
    }
}
