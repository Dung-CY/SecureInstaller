using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ServerMachineDataTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> _f;
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    static readonly DateTimeOffset T0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    public ServerMachineDataTests()
    {
        _f = TestServer.Create(_dir);
        var a = _f.Services.GetRequiredService<Accounts>();
        a.Create("admin", AccountRole.Admin, null, "adm", false);
        a.Create("centre", AccountRole.Centre, null, "c", false);
        a.Create("lt", AccountRole.Unit, "LamThao", "lt", false);
        var full = Catalog.Empty() with { Version = 1 };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(full, Guid.NewGuid()), _key.Priv);
        Assert.Equal(PushResult.Ok, _f.Services.GetRequiredService<ServerVault>().Push(new(json, sig, Convert.ToBase64String(_key.Pub), full)));
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_dir, true); } catch { } }

    async Task<ServerMachineData> As(string user, string pw, bool withKey = false)
    {
        var c = new ServerClient(_f.CreateDefaultClient());
        await c.LoginAsync(user, pw, "PC", "M-" + user);
        return new(c, _key.Pub, withKey ? _key.Priv : null);
    }

    static SystemMachine M(string ids) => new("LamThao", "PC-" + ids, ids, "Dell");

    [Fact]
    public async Task Centre_reads_master_pending_repairs_and_scan_book_written_by_others()
    {
        var admin = await As("admin", "adm", withKey: true);
        Assert.True(admin.CanWriteMaster);
        admin.SaveMaster([M("S1")]);
        admin.AddPending([new(T0, "Quét", M("S2"), true)]);
        admin.UpsertRepair(new("R1", "LamThao", "PC", "S1", new DateTime(2026, 11, 1), "admin", "Hỏng", null, null, null, null));
        admin.AppendScanBook(new(T0, "x", "LamThao", "PC", "Dell", "X", "S1", new() { "M1" }, new() { "D1" }));

        var centre = await As("centre", "c");
        Assert.False(centre.CanWriteMaster);
        Assert.Equal("S1", centre.ReadMaster().Single().Ids);
        var p = centre.ReadPending().Single();
        Assert.True(p.Edited);
        Assert.Equal("S2", p.Machine.Ids);
        Assert.Equal("R1", centre.ReadRepairs().Single().Id);
        Assert.Equal("admin", centre.ReadScanBook().Single().User);
        Assert.Empty(centre.ReadIgnored());
        Assert.Null(centre.MasterBackupInfo());
        centre.DeleteRepair("R1");
        Assert.Empty(centre.ReadRepairs());
    }

    [Fact]
    public async Task A_tampered_stored_master_reads_as_MasterTamperedException()
    {
        var admin = await As("admin", "adm", withKey: true);
        admin.SaveMaster([M("S1")]);
        using (var c = _f.Services.GetRequiredService<ServerDb>().Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE master SET json = replace(json, 'S1', 'EVIL') WHERE slot='current'";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }
        Assert.Throws<MasterTamperedException>(() => admin.ReadMaster());
    }

    [Fact]
    public async Task Admin_key_saves_master_through_the_server()
    {
        var admin = await As("admin", "adm", withKey: true);
        Assert.Empty(admin.ReadMaster());
        admin.SaveMaster([M("S1")]);
        admin.SaveMaster([M("S1"), M("S2")]);
        Assert.Equal(2, admin.ReadMaster().Count);
        Assert.Equal(1, admin.MasterBackupInfo()!.Value.Count);
        admin.RestoreMasterBackup();
        Assert.Single(admin.ReadMaster());

        // no key -> no write; a batch over 500 is split into chunks the server accepts
        Assert.Throws<UnauthorizedAccessException>(() => (new ServerMachineData(new ServerClient(_f.CreateDefaultClient()), _key.Pub, null)).SaveMaster([]));
        admin.AddPending(Enumerable.Range(0, 1200).Select(i => new PendingEntry(T0, "Quét", M("N" + i))));
        Assert.Equal(1200, admin.ReadPending().Count);
        admin.AppendIgnored(Enumerable.Range(0, 600).Select(i => "I" + i), T0);
        Assert.Equal(600, admin.ReadIgnored().Count);
        admin.RemovePending(Enumerable.Range(0, 1200).Select(i => "N" + i));
        Assert.Empty(admin.ReadPending());
    }

    [Fact]
    public async Task Unit_session_append_scan_works_and_read_master_is_unauthorized()
    {
        var lt = await As("lt", "lt");
        lt.AppendScanBook(new(T0, "ignored", "LamThao", "PC", "Dell", "X", "S1", new(), new()));
        Assert.Throws<UnauthorizedAccessException>(() => lt.ReadMaster());
        Assert.Throws<UnauthorizedAccessException>(() => lt.ReadScanBook());
        var admin = await As("admin", "adm");
        Assert.Equal("lt", admin.ReadScanBook().Single().User);
    }
}
