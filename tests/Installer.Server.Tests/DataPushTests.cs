using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core;
using Installer.Core.Crypto;
using Installer.Core.Errors;
using Installer.Core.Licensing;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class DataPushTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly string _old, _logs;
    readonly WebApplicationFactory<Program> _f;
    readonly VaultSession _session;
    readonly Spy _spy = new();
    static readonly DateTimeOffset T0 = new(2026, 11, 20, 8, 0, 0, TimeSpan.FromHours(7));

    sealed class Spy : DelegatingHandler
    {
        public readonly List<string> Calls = new();
        public Func<HttpRequestMessage, bool>? Fail;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            lock (Calls) Calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return Fail?.Invoke(req) == true ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)) : base.SendAsync(req, ct);
        }
        public int Count(string call) { lock (Calls) return Calls.Count(c => c == call); }
        public int Writes() { lock (Calls) return Calls.Count(c => !c.StartsWith("GET ") && !c.EndsWith("/api/login")); }
    }

    public DataPushTests()
    {
        _old = Path.Combine(_base, "old"); _logs = Path.Combine(_old, "logs");
        VaultStore.Create(_old, "boss", "pw-boss");
        var admin = new VaultAdmin(VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow));
        var pkg = Path.Combine(_base, "pkg");
        Directory.CreateDirectory(Path.Combine(pkg, "installer"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"),
            """{ "id": "demo", "name": "Demo", "version": "1.0", "installer_type": "exe", "installer_file": "setup.exe", "silent_args": "/S" }""");
        File.WriteAllBytes(Path.Combine(pkg, "installer", "setup.exe"), Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray());
        admin.AddPackage(pkg);
        _session = VaultStore.Open(_old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);

        _f = TestServer.Create(Path.Combine(_base, "srv"));
        _f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
        using (var c = AdminClient(spy: false).GetAwaiter().GetResult())
            VaultPush.RunAsync(_session, c, null, default, null, "sad").GetAwaiter().GetResult();

        // the folder data: Dữ liệu tổng saved twice (so it has a backup), the three queues, Sổ sửa chữa, a scan book and logs of two users
        var db = MasterDb.For(_session);
        db.Save(new[] { M("LamThao", "PC1", "S1"), M("LamThao", "PC2", "S2") });
        db.Save(new[] { M("LamThao", "PC1", "S1"), M("LamThao", "PC2", "S2"), M("UBND", "PC3", "S3") });
        MasterStore.AddPending(Csv("may-cho-duyet.csv"), new[]
        {
            new PendingEntry(T0, "Nhập file", M("UBND", "PC4", "S4")),
            new PendingEntry(T0.AddHours(1), "Sổ sửa chữa", M("UBND", "PC5", "S5"), Edited: true),
        });
        MasterStore.AppendIgnored(Csv("may-bo-qua.csv"), new[] { "S6", "S7" }, T0);
        MasterStore.AppendRemoved(Csv("danh-sach-bi-xoa.csv"), new[] { M("LamThao", "PC8", "S8") });
        RepairStore.Upsert(Csv("so-sua-chua.csv"), Repair("R1"));
        RepairStore.Upsert(Csv("so-sua-chua.csv"), Repair("R2"));
        ScanBook.Append(_logs, VaultId, _session.VaultKey, new[] { Book("bob", "PC1"), Book("ann", "PC2") });
        // the book was never marked built: the scan logged before the book is added to it, a later one is in the book already
        WriteLogs(new[] { Log("bob", 0), Log("ann", 1), ScanLog("bob", "PC1", 30), ScanLog("ann", "PC9", -30) });
    }

    public void Dispose() { _f.Dispose(); try { Directory.Delete(_base, true); } catch { } }

    Guid VaultId => _session.Store.Meta.VaultId;
    string Csv(string name) => Path.Combine(_old, name);
    static SystemMachine M(string unit, string host, string ids) => new(unit, host, ids, "Dell");
    static RepairRecord Repair(string id) => new(id, "LamThao", "PC1", "S1", new DateTime(2026, 11, 1), "boss", "Hỏng", null, null, null, null);
    static ScanBookEntry Book(string user, string host) => new(T0, user, "LamThao", host, "Dell", "X", "S-" + host, new() { "M-" + host }, new() { "D-" + host });
    static LogEntry Log(string user, int i) => new(T0.AddMinutes(i), user, "PC1", "S1", "install", "demo", "1.0", "Success", 0, null);

    static LogEntry ScanLog(string user, string host, int minutes)
    {
        var lic = new LicenseInfo("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());
        var hw = new HardwareInfo(host, "Dell Inc.", "OptiPlex", "S-" + host, new() { new DiskInfo("SSD", "D-" + host, "SCSI") },
            new() { new NicInfo("Eth", "AA:AA:AA:AA:AA:09", @"PCI\VEN_1") }, new(), new());
        var report = new ScanReport(T0, hw, new(new(), true), lic, lic, new(new(), false, false), Unit: "LamThao");
        return new LogEntry(T0.AddMinutes(minutes), user, host, "S-" + host, "scan", null, null, "Success", null, null, JsonSerializer.Serialize(report, Json.Options));
    }

    // Written as EncryptedLog does (one AES-GCM line per entry), without its per-line flush.
    void WriteLogs(IEnumerable<LogEntry> entries, string file = "20261120-PC1")
    {
        Directory.CreateDirectory(_logs);
        var sb = new StringBuilder();
        foreach (var e in entries)
            sb.Append(Convert.ToBase64String(PackageCrypto.EncryptBytes(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e, Json.Options)), _session.VaultKey))).Append('\n');
        File.AppendAllText(Path.Combine(_logs, $"{VaultId:N}-{file}.log.enc"), sb.ToString(), Encoding.ASCII);
    }

    // one spied client per test: the handler chain is disposed with its client
    async Task<ServerClient> AdminClient(bool spy = true)
    {
        var c = new ServerClient(spy ? _f.CreateDefaultClient(_spy) : _f.CreateDefaultClient());
        await c.LoginAsync("sadmin", "sad", "PC", "M-a");
        return c;
    }

    Task<DataPushReport> Push(ServerClient c, bool cont = false, IProgress<string>? progress = null) =>
        DataPush.RunAsync(_session, _old, c, cont, progress, default);

    int Count(string sql)
    {
        using var c = _f.Services.GetRequiredService<ServerDb>().Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    byte[] Pub => Convert.FromBase64String(_session.Store.Meta.SigningPublicKeyB64);

    async Task AssertServerHoldsTheFolder(ServerClient c)
    {
        var master = await c.GetMasterAsync();
        Assert.Equal(new[] { "S1", "S2", "S3" }, MasterSigner.Open(master!.Json, master.SigB64, Pub).Machines.Select(m => m.Ids));
        Assert.Equal(2, (await c.GetMasterBackupInfoAsync())!.Count);
        var pending = await c.GetPendingAsync();
        Assert.Equal(2, pending.Length);
        var p5 = pending.Single(p => p.Machine.Ids == "S5");
        Assert.Equal((T0.AddHours(1), "Sổ sửa chữa", true), (p5.At, p5.Source, p5.Edited));
        Assert.Equal(new[] { "S6", "S7" }, (await c.GetIgnoredAsync()).Select(i => i.Ids));
        Assert.Equal("S8", Assert.Single(await c.GetRemovedAsync()).Machine.Ids);
        Assert.Equal(new[] { "R1", "R2" }, (await c.GetRepairsAsync()).Select(r => r.Id).Order());
        Assert.Equal(3, (await c.GetScanBookAsync()).Length);
        Assert.Equal(4, Count("SELECT COUNT(*) FROM logs WHERE username IN ('bob','ann')"));
    }

    [Fact]
    public async Task Everything_moves_and_the_report_counts_it()
    {
        using var c = await AdminClient();
        var rep = await Push(c);
        Assert.Equal(new DataPushReport(3, 2, 2, 2, 1, 2, 3, 4, 0), rep);
        await AssertServerHoldsTheFolder(c);
        Assert.Equal(new[] { "ann", "ann", "bob" }, (await c.GetScanBookAsync()).Select(e => e.User).Order());
        Assert.Equal(string.Format(Strings.ImportDone, 3, 2, 2, 2, 1, 2, 3, 4),
            "Đã nhập: Dữ liệu tổng 3 máy (bản sao lưu 2), chờ duyệt 2, bỏ qua 2, đã xóa 1, sổ sửa chữa 2, sổ máy quét 3, nhật ký 4.");
    }

    [Fact]
    public async Task A_broken_master_stops_the_import_before_anything_is_sent()
    {
        var sig = Path.Combine(_old, "vault", MasterDb.FileName + ".sig");
        var bytes = File.ReadAllBytes(sig); bytes[^1] ^= 0xFF; File.WriteAllBytes(sig, bytes);
        using var c = await AdminClient();
        var writes = _spy.Writes();
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => Push(c));
        Assert.Equal(Strings.ImportMasterBroken, ex.Message);
        Assert.Equal(writes, _spy.Writes());
        Assert.Equal(0, Count("SELECT COUNT(*) FROM logs") + Count("SELECT COUNT(*) FROM pending") + Count("SELECT COUNT(*) FROM repairs"));
    }

    [Fact]
    public async Task Csv_rows_that_cannot_be_read_are_skipped_and_counted()
    {
        File.AppendAllText(Csv("may-cho-duyet.csv"), "2026-11-20T08:00:00+07:00,Quét,UBND,PC-X,Dell,,\r\n");   // no identifiers
        File.AppendAllText(Csv("may-bo-qua.csv"), "khong-phai-ngay,S9\r\n");                                    // no date
        File.AppendAllText(Csv("so-sua-chua.csv"), "R9,LamThao,PC,S9,khong-phai-ngay,boss,Hỏng,,,,,,\r\n");      // no date received
        using var c = await AdminClient();
        var rep = await Push(c);
        Assert.Equal(new DataPushReport(3, 2, 2, 2, 1, 2, 3, 4, 3), rep);
        await AssertServerHoldsTheFolder(c);
    }

    [Fact]
    public async Task A_refused_batch_is_sent_one_by_one_and_only_the_refused_entry_is_skipped()
    {
        WriteLogs(new[] { new LogEntry(T0.AddMinutes(9), " ", "PC1", null, "install", "demo", "1.0", "Success", 0, null) }, "20261121-PC1");
        using var c = await AdminClient();
        var said = new List<string>();
        var rep = await Push(c, progress: new SyncProgress(said.Add));
        Assert.Equal(4, rep.Logs);
        Assert.Equal(1, rep.SkippedRows);
        Assert.Contains(said, s => s.StartsWith("Bỏ qua nhật ký", StringComparison.Ordinal) && s.Contains("install"));
        Assert.Equal(4, Count("SELECT COUNT(*) FROM logs"));
    }

    sealed class SyncProgress(Action<string> said) : IProgress<string> { public void Report(string value) => said(value); }

    [Fact]
    public async Task Logs_go_in_batches_and_keep_their_user_names()
    {
        WriteLogs(Enumerable.Range(10, 1197).Select(i => Log(i % 2 == 0 ? "bob" : "ann", i)), "20261122-PC1");   // 4 + 1197 = 1 201
        using var c = await AdminClient();
        var rep = await Push(c);
        Assert.Equal(1201, rep.Logs);
        Assert.Equal(3, _spy.Count("POST /api/admin/import/logs"));
        Assert.Equal(1201, Count("SELECT COUNT(*) FROM logs WHERE username IN ('bob','ann')"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM logs WHERE username='sadmin'"));
        Assert.Equal(Count("SELECT COUNT(*) FROM logs WHERE json_extract(json, '$.username')='bob'"), Count("SELECT COUNT(*) FROM logs WHERE username='bob'"));
    }

    [Fact]
    public async Task A_server_with_data_is_refused_unless_continue()
    {
        using var c = await AdminClient();
        await c.UpsertRepairAsync(Repair("R1"));
        var writes = _spy.Writes();
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => Push(c));
        Assert.Equal(Strings.ServerHasData, ex.Message);
        Assert.Equal(writes, _spy.Writes());
        await Push(c, cont: true);
        await AssertServerHoldsTheFolder(c);
    }

    [Fact]
    public async Task Continue_after_an_interruption_doubles_nothing()
    {
        using var c = await AdminClient();
        var repairs = 0;
        _spy.Fail = r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.StartsWith("/api/repairs/") && ++repairs == 2;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Push(c));
        _spy.Fail = null;
        await Assert.ThrowsAsync<UserMessageException>(() => Push(c));   // one repair landed: live data
        var rep = await Push(c, cont: true);
        Assert.Equal(new DataPushReport(3, 2, 2, 2, 1, 2, 3, 4, 0), rep);
        await AssertServerHoldsTheFolder(c);
        Assert.Equal(4, Count("SELECT COUNT(*) FROM logs"));
        Assert.Equal(3, Count("SELECT COUNT(*) FROM scanbook"));
        Assert.Equal(2, Count("SELECT COUNT(*) FROM ignored"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM removed"));
    }

    [Fact]
    public async Task Continue_is_refused_once_the_server_master_changed_after_the_import()
    {
        using var c = await AdminClient();
        await Push(c);
        await Push(c, cont: true);                         // right after the import: the server still holds the folder's list
        new ServerMachineData(c, Pub, _session.SigningPrivateKey).SaveMaster(new[] { M("A", "P1", "X1") });   // an approval on the server
        var writes = _spy.Writes();
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => Push(c, cont: true));
        Assert.Equal(Strings.ImportTooLate, ex.Message);
        Assert.Equal(writes, _spy.Writes());
    }

    [Fact]
    public async Task The_server_keeps_the_old_master_as_its_backup()
    {
        using var c = await AdminClient();
        await Push(c);
        var data = new ServerMachineData(c, Pub, _session.SigningPrivateKey);
        Assert.Equal(3, data.ReadMaster().Count);
        Assert.Equal(2, data.MasterBackupInfo()!.Value.Count);
        data.RestoreMasterBackup();
        Assert.Equal(new[] { "S1", "S2" }, data.ReadMaster().Select(m => m.Ids));
    }

    [Fact]
    public async Task The_folder_vault_is_not_changed()
    {
        var before = Hashes();
        using var c = await AdminClient();
        await Push(c);
        Assert.Equal(before, Hashes());
    }

    Dictionary<string, string> Hashes() => Directory.GetFiles(_old, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public async Task Live_counts_the_machines_of_a_real_signed_master_and_an_unreadable_one_as_data()
    {
        using var c = await AdminClient();
        Assert.Equal(new ServerClient.ImportLive(0, 0), await c.GetImportLiveAsync());
        new ServerMachineData(c, Pub, _session.SigningPrivateKey).SaveMaster(new[] { M("A", "P1", "X1"), M("A", "P2", "X2"), M("B", "P3", "X3") });
        Assert.Equal(new ServerClient.ImportLive(3, 0), await c.GetImportLiveAsync());

        using (var db = _f.Services.GetRequiredService<ServerDb>().Open())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "UPDATE master SET json='không phải json' WHERE slot='current'";
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(1, (await c.GetImportLiveAsync()).Master);
    }

    [Fact]
    public async Task Import_accepts_a_user_name_of_128_characters()
    {
        using var c = await AdminClient();
        var name = new string('u', 128);
        await c.ImportLogsAsync(new[] { new LogUpload("x", Log(name, 0)) });
        await Assert.ThrowsAsync<HttpRequestException>(() => c.ImportLogsAsync(new[] { new LogUpload("y", Log(name + "u", 0)) }));
        Assert.Equal(1, Count($"SELECT COUNT(*) FROM logs WHERE username='{name}'"));
    }

    [Fact]
    public void The_log_id_is_the_same_for_the_same_entry()
    {
        var a = DataPush.LogId(Log("bob", 1));
        Assert.Equal(a, DataPush.LogId(Log("bob", 1)));
        Assert.NotEqual(a, DataPush.LogId(Log("bob", 2)));
        Assert.Equal(64, a.Length);
    }
}
