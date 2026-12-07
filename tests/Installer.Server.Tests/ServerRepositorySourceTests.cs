using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ServerRepositorySourceTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly string _dl;
    string Target => Path.Combine(_base, "target");
    readonly WebApplicationFactory<Program> _f;
    readonly ServerClient _bob;
    readonly ServerRepositorySource _src;
    readonly PackageEntry _pkg;
    readonly Catalog _cat;
    readonly byte[] _keyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    readonly byte[] _keyB = Enumerable.Range(40, 32).Select(i => (byte)i).ToArray();

    sealed class Runner : IInstallerRunner
    {
        public string? Path; public bool Existed;
        public Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> p, CancellationToken ct)
        { Path = req.InstallerPath; Existed = File.Exists(Path); return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "OK")); }
    }

    public ServerRepositorySourceTests()
    {
        var old = Path.Combine(_base, "old"); _dl = Path.Combine(_base, "dl");
        VaultStore.Create(old, "boss", "pw-boss");
        var admin = new VaultAdmin(VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow));
        admin.AddUser("bob", "pw-bob", UserRole.User);
        var pkg = Path.Combine(_base, "pkg");
        Directory.CreateDirectory(Path.Combine(pkg, "installer"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"),
            "{ \"id\": \"demo\", \"name\": \"Demo\", \"version\": \"1.0\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\", \"silent_args\": \"/S\", " +
            "\"data\": { \"target_dir\": \"" + Target.Replace('\\', '/') + "\", \"files\": [\"*\"] } }");
        File.WriteAllBytes(Path.Combine(pkg, "installer", "setup.exe"), Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray());
        admin.AddPackage(pkg);
        Directory.CreateDirectory(Path.Combine(old, "DuLieu", "demo", "sub"));
        File.WriteAllText(Path.Combine(old, "DuLieu", "demo", "sub", "LamThao.xml"), "<x/>");
        var session = VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);

        _f = TestServer.Create(Path.Combine(_base, "srv"));
        _f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
        using var a = new ServerClient(_f.CreateDefaultClient());
        a.LoginAsync("sadmin", "sad", "PC", "M-a").Wait();
        var temp = VaultPush.RunAsync(session, a, null, default, null, "sad").Result.Accounts.Single().TempPassword;

        _bob = new ServerClient(_f.CreateDefaultClient());
        _bob.LoginAsync("bob", temp, "PC", "M-b").Wait();
        _bob.ChangePasswordAsync(temp, "bob-moi").Wait();
        var cat = CatalogHeader.Open(_bob.GetCatalogAsync().Result, Convert.FromBase64String(session.Store.Meta.SigningPublicKeyB64));
        _pkg = cat.Packages[0];
        _cat = cat;
        _src = new ServerRepositorySource(_bob, cat, _dl, State(_keyA));
    }

    public void Dispose() { _bob.Dispose(); _f.Dispose(); try { Directory.Delete(_base, true); } catch { } }

    [Fact]
    public async Task Install_through_ServerRepositorySource_decrypts_the_pushed_package()
    {
        var runner = new Runner();
        var svc = new InstallService(_src, new InstallerRunnerFactory(_ => runner),
            () => TempWorkspace.Create(Path.Combine(_base, "ws"))) { Unit = () => "LamThao" };
        var o = await svc.InstallAsync(_pkg, "bob", new HardwareInfo("H", null, null, "B", new(), new(), new(), new()),
            new Progress<InstallProgress>(), default);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.True(runner.Existed);
        Assert.EndsWith("setup.exe", runner.Path);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(Target, "sub", "LamThao.xml"))); // DuLieu came from the server
        Assert.Empty(Directory.GetDirectories(_dl)); // temp data folder removed
        Assert.Empty(Directory.GetFiles(_dl)); // the downloaded blob is deleted once read
    }

    [Fact]
    public async Task Key_is_fetched_once_per_package_and_never_written_to_disk()
    {
        var k1 = await _src.GetPackageKeyAsync(_pkg, default);
        Assert.Same(k1, await _src.GetPackageKeyAsync(_pkg, default));
        await using (var s = await _src.OpenPackageBlobAsync(_pkg, default))
        {
            var b64 = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(k1));
            foreach (var f in Directory.GetFiles(_dl, "*", SearchOption.AllDirectories))
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var bytes = new byte[fs.Length]; fs.ReadExactly(bytes);
                Assert.True(bytes.AsSpan().IndexOf(k1) < 0);
                Assert.True(bytes.AsSpan().IndexOf(b64) < 0);
            }
        }
    }

    [Fact]
    public async Task PrepareData_downloads_the_unit_files_into_a_temp_folder()
    {
        var dir = await _src.PrepareDataAsync(_pkg, "LamThao", default);
        Assert.NotNull(dir);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(dir!, "sub", "LamThao.xml")));
    }

    // ---- Offline log queue ----

    string StateDir => Path.Combine(_base, "state", "Dự án 1");
    ClientState State(byte[] key) => ClientState.Load(key, StateDir);

    sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => throw new HttpRequestException("down");
    }

    /// <summary>Sees every POST api/logs: counts its entries, may delay it, may answer 400 to a batch holding a "bad" entry.</summary>
    sealed class LogTap : DelegatingHandler
    {
        public int Entries, Posts; public int DelayMs; public bool RefuseBad;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/logs")
            {
                var body = await r.Content!.ReadAsStringAsync(ct);
                var n = System.Text.Json.JsonDocument.Parse(body).RootElement.GetArrayLength();
                Interlocked.Increment(ref Posts); Interlocked.Add(ref Entries, n);
                if (DelayMs > 0) await Task.Delay(DelayMs, ct);
                if (RefuseBad && body.Contains("\"bad\"")) return new(HttpStatusCode.BadRequest);
            }
            return await base.SendAsync(r, ct);
        }
    }

    static ServerClient Down() => new(new HttpClient(new Offline()) { BaseAddress = new Uri("https://down/") });

    ServerClient Online(DelegatingHandler tap)
    {
        var c = new ServerClient(_f.CreateDefaultClient(tap));
        c.LoginAsync("bob", "bob-moi", "PC", "M-b").Wait();
        return c;
    }

    static LogEntry Entry(string detail) => new(DateTimeOffset.Parse("2026-12-07T08:00:00+07:00"), "bob", "PC", null, "install", "demo", "1.0", "ok", 0, detail);

    int ServerRows()
    {
        using var db = _f.Services.GetRequiredService<Installer.Server.Data.ServerDb>().Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM logs";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Logs_written_offline_survive_a_restart_and_reach_the_server_once()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        for (var i = 0; i < 3; i++) off.WriteLog(Entry("n" + i));
        await off.FlushAsync();
        Assert.Equal(0, ServerRows());

        var restarted = State(_keyA);   // a new process reads the file
        Assert.Equal(new[] { "n0", "n1", "n2" }, restarted.UnsentLogs.Select(l => l.Entry.Detail));

        var tap = new LogTap();
        using var up = Online(tap);
        var src = new ServerRepositorySource(up, _cat, _dl, restarted);
        await src.FlushAsync();
        Assert.Equal(3, ServerRows());
        Assert.Empty(State(_keyA).UnsentLogs);

        await src.FlushAsync();
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)).FlushAsync();
        Assert.Equal((3, 1), (tap.Entries, tap.Posts));   // nothing is sent twice, nothing is sent when the queue is empty
        Assert.Equal(3, ServerRows());
    }

    [Fact]
    public async Task Queue_is_capped_at_5000_dropping_the_oldest()
    {
        using var down = Down();
        var lines = new List<string>();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA)) { Log = lines.Add };
        for (var i = 0; i < 5005; i++) off.WriteLog(Entry("n" + i));
        await off.FlushAsync();
        var q = State(_keyA).UnsentLogs;
        Assert.Equal(5000, q.Count);
        Assert.Equal("n5", q[0].Entry.Detail);
        Assert.Equal("n5004", q[^1].Entry.Detail);
        Assert.Contains(lines, l => l.Contains("5") && l.Contains("bỏ"));
    }

    [Fact]
    public async Task Queued_scans_keep_a_bounded_report()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Entry("huge") with { Action = "scan", ScanReportJson = new string('x', 300_000) });
        off.WriteLog(Entry("small") with { Action = "scan", ScanReportJson = "{}" });
        await off.FlushAsync();
        var q = State(_keyA).UnsentLogs;
        Assert.Null(q[0].Entry.ScanReportJson);
        Assert.Equal("{}", q[1].Entry.ScanReportJson);
    }

    [Fact]
    public async Task A_refused_entry_is_dropped_and_does_not_block_the_rest()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        foreach (var d in new[] { "a", "bad", "c" }) off.WriteLog(Entry(d));
        await off.FlushAsync();

        var lines = new List<string>();
        using var up = Online(new LogTap { RefuseBad = true });
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)) { Log = lines.Add }.FlushAsync();
        Assert.Equal(2, ServerRows());
        Assert.Empty(State(_keyA).UnsentLogs);
        Assert.Single(lines, l => l.Contains("từ chối"));
    }

    [Fact]
    public async Task Logs_of_another_key_are_not_sent_to_this_server()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Entry("for-A"));
        await off.FlushAsync();

        var tap = new LogTap();
        using var up = Online(tap);
        var other = new ServerRepositorySource(up, _cat, _dl, State(_keyB));
        other.WriteLog(Entry("for-B"));
        await other.FlushAsync();
        Assert.Equal(1, tap.Entries);
        Assert.Equal(1, ServerRows());
        Assert.Equal("for-A", State(_keyA).UnsentLogs.Single().Entry.Detail);   // still waits for its own server
    }

    [Fact]
    public async Task Two_flushes_at_once_send_each_entry_once()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        for (var i = 0; i < 10; i++) off.WriteLog(Entry("n" + i));
        await off.FlushAsync();

        var tap = new LogTap { DelayMs = 100 };
        using var up = Online(tap);
        var src = new ServerRepositorySource(up, _cat, _dl, State(_keyA));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(src.FlushAsync)));
        Assert.Equal(10, tap.Entries);
        Assert.Equal(10, ServerRows());
    }
}
