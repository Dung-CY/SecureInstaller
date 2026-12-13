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

    sealed class Steps : IProgress<InstallProgress>
    {
        public readonly List<InstallProgress> All = new();
        public void Report(InstallProgress p) => All.Add(p);
    }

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
        var steps = new Steps();
        var o = await svc.InstallAsync(_pkg, "bob", new HardwareInfo("H", null, null, "B", new(), new(), new(), new()),
            steps, default);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains(new InstallProgress(100, "Đang tải về 1/1 MB"), steps.All);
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

    /// <summary>Every address of the package fails a few times before it answers.</summary>
    sealed class Outages(int times) : DelegatingHandler
    {
        public readonly Dictionary<string, int> Seen = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (!path.StartsWith("/api/packages/")) return base.SendAsync(r, ct);
            lock (Seen) Seen[path] = Seen.GetValueOrDefault(path) + 1;
            return Seen[path] <= (path.EndsWith("/blob") ? 1 : times) ? throw new HttpRequestException("down") : base.SendAsync(r, ct);
        }
    }

    [Fact]
    public async Task An_install_whose_network_fails_at_every_step_waits_and_finishes()
    {
        var net = new Outages(10);
        using var bob = Online(net);
        var waits = new List<bool>();
        var src = new ServerRepositorySource(bob, _cat, _dl, State(_keyA)) { RetryEvery = TimeSpan.FromMilliseconds(1), Waiting = waits.Add };
        var svc = new InstallService(src, new InstallerRunnerFactory(_ => new Runner()), () => TempWorkspace.Create(Path.Combine(_base, "ws"))) { Unit = () => "LamThao" };
        var o = await svc.InstallAsync(_pkg, "bob", new HardwareInfo("H", null, null, "B", new(), new(), new(), new()), new Progress<InstallProgress>(), default);
        Assert.Equal((InstallStatus.Success, 4), (o.Status, net.Seen.Count));   // blob, key, list of data files, data file
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(Target, "sub", "LamThao.xml")));
        Assert.Equal(4, waits.Count(w => w));
        Assert.False(waits[^1]);
    }

    [Fact]
    public async Task Waiting_for_the_network_ends_when_the_user_cancels()
    {
        using var down = Down();
        using var cts = new CancellationTokenSource(200);
        var src = new ServerRepositorySource(down, _cat, _dl, State(_keyA)) { RetryEvery = TimeSpan.FromMilliseconds(10) };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => src.GetPackageKeyAsync(_pkg, cts.Token));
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
    public async Task A_scan_made_offline_reaches_the_scan_book_once_and_not_the_log()
    {
        var line = new Installer.Core.Scanning.ScanBookEntry(DateTimeOffset.Parse("2026-12-13T14:12:00+07:00"), "bob", "LamThao", "PC", "Dell", "X", "S1", new() { "AA" }, new());
        LogEntry Queued(string detail) => new(line.Ts, "bob", "PC", "S1", Installer.Core.Scanning.ScanBookEntry.LogAction, null, null, "failed", null, detail);
        var json = System.Text.Json.JsonSerializer.Serialize(line, Installer.Core.Model.Json.Options);
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Queued(json)); off.WriteLog(Queued(json)); off.WriteLog(Queued("not json"));
        await off.FlushAsync();

        using var up = Online(new LogTap());
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)).FlushAsync();
        Assert.Empty(State(_keyA).UnsentLogs);
        Assert.Equal(1, ServerRows());   // only the unreadable one
        using var db = _f.Services.GetRequiredService<Installer.Server.Data.ServerDb>().Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) || MIN(json) FROM scanbook";
        var book = (string)cmd.ExecuteScalar()!;
        Assert.StartsWith("1{", book);
        Assert.Contains("\"S1\"", book);
    }

    [Fact]
    public async Task Queue_is_capped_at_5000_dropping_the_oldest()
    {
        using var down = Down();
        var lines = new List<string>();
        var seed = State(_keyA);   // 4995 waiting from earlier (one write: every WriteLog rewrites the whole file)
        for (var i = 0; i < 4995; i++) seed.UnsentLogs.Add(new LogUpload("old" + i, Entry("n" + i)));
        Assert.True(seed.Save());
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA)) { Log = lines.Add };
        for (var i = 4995; i < 5005; i++) off.WriteLog(Entry("n" + i));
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

    // ---- Review round 1 ----

    sealed class Flaky : DelegatingHandler
    {
        public volatile bool Down;
        public readonly TaskCompletionSource FirstSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Hold;
        public int Posts, MaxBody; public Func<int, int, bool>? Stall;   // (entries in the POST, nth post) -> never answers in time
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/logs")
            {
                var body = await r.Content!.ReadAsStringAsync(ct);
                var n = System.Text.Json.JsonDocument.Parse(body).RootElement.GetArrayLength();
                var nth = Interlocked.Increment(ref Posts);
                MaxBody = Math.Max(MaxBody, body.Length);
                FirstSend.TrySetResult();
                if (Hold) { await Release.Task; throw new HttpRequestException("down"); }
                if (Down) throw new HttpRequestException("down");
                if (Stall?.Invoke(n, nth) == true) await Task.Delay(Timeout.Infinite, ct);
            }
            return await base.SendAsync(r, ct);
        }
    }

    [Fact]
    public async Task An_entry_is_on_disk_before_it_is_sent()
    {
        var hold = new Flaky { Hold = true };
        using var c = Online(hold);
        var src = new ServerRepositorySource(c, _cat, _dl, State(_keyA));
        src.WriteLog(Entry("last install"));
        await hold.FirstSend.Task;   // the send is under way and the app is "closed" now
        Assert.Equal("last install", State(_keyA).UnsentLogs.Single().Entry.Detail);
        hold.Release.SetResult();
        await src.FlushAsync();
        using var up = Online(new LogTap());
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)).FlushAsync();
        Assert.Equal(1, ServerRows());
    }

    [Fact]
    public async Task Only_the_logged_in_accounts_entries_are_sent()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Entry("mine"));
        off.WriteLog(Entry("hers") with { Username = "Alice" });
        off.WriteLog(Entry("mine too") with { Username = "BOB" });
        await off.FlushAsync();

        var tap = new LogTap();
        using var up = Online(tap);
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)).FlushAsync();
        Assert.Equal(2, tap.Entries);
        Assert.Equal("hers", State(_keyA).UnsentLogs.Single().Entry.Detail);   // waits for Alice's own login
    }

    [Fact]
    public async Task Batches_are_limited_by_size_and_a_timeout_falls_back_to_one_by_one()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        for (var i = 0; i < 5; i++) off.WriteLog(Entry(new string('d', 400_000)));
        await off.FlushAsync();
        var big = new Flaky();
        using var up = Online(big);
        await new ServerRepositorySource(up, _cat, _dl, State(_keyA)).FlushAsync();
        Assert.Equal(5, ServerRows());
        Assert.True(big.Posts >= 3);
        Assert.True(big.MaxBody < 1_500_000);

        // a multi-entry POST that never answers: the batch is retried entry by entry
        using var d2 = Down();
        var off2 = new ServerRepositorySource(d2, _cat, _dl, State(_keyB));
        for (var i = 0; i < 3; i++) off2.WriteLog(Entry("s" + i));
        await off2.FlushAsync();
        var slow = new Flaky { Stall = (n, _) => n > 1 };
        using var up2 = Online(slow);
        await new ServerRepositorySource(up2, _cat, _dl, State(_keyB)) { SendTimeout = TimeSpan.FromMilliseconds(300) }.FlushAsync();
        Assert.Equal(8, ServerRows());
        Assert.Empty(State(_keyB).UnsentLogs);
    }

    [Fact]
    public async Task Entries_all_refused_stay_queued()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        foreach (var d in new[] { "bad", "bad" }) off.WriteLog(Entry(d));
        await off.FlushAsync();
        var lines = new List<string>();
        using var up = Online(new LogTap { RefuseBad = true });
        var src = new ServerRepositorySource(up, _cat, _dl, State(_keyA)) { Log = lines.Add };
        await src.FlushAsync(); await src.FlushAsync();
        Assert.Equal(2, State(_keyA).UnsentLogs.Count);
        Assert.Single(lines);
    }

    [Fact]
    public async Task An_entry_added_while_a_flush_runs_is_sent_in_the_next_pass()
    {
        var tap = new LogTap { DelayMs = 300 };
        using var up = Online(tap);
        var src = new ServerRepositorySource(up, _cat, _dl, State(_keyA));
        src.WriteLog(Entry("first"));
        while (tap.Posts == 0) await Task.Delay(10);
        src.WriteLog(Entry("second"));
        await src.FlushAsync();
        Assert.Equal(2, ServerRows());
    }

    [Fact]
    public async Task A_failed_save_keeps_the_entries_for_the_next_flush()
    {
        var blocker = Path.Combine(_base, "not-a-folder");
        File.WriteAllText(blocker, "x");
        var flaky = new Flaky { Down = true };
        using var c = Online(flaky);
        var src = new ServerRepositorySource(c, _cat, _dl, ClientState.Load(_keyA, Path.Combine(blocker, "x"))) { Log = _ => { } };
        src.WriteLog(Entry("kept")); src.WriteLog(Entry("kept 2"));
        await src.FlushAsync();
        flaky.Down = false;
        await src.FlushAsync();
        Assert.Equal(2, ServerRows());
    }

    // ---- Review round 2 ----

    [Fact]
    public async Task An_entry_written_while_a_send_hangs_is_on_disk_at_once_and_a_new_repo_sends_it()
    {
        var hold = new Flaky { Hold = true };
        using var c = Online(hold);
        var src = new ServerRepositorySource(c, _cat, _dl, State(_keyA));
        src.WriteLog(Entry("first"));
        await hold.FirstSend.Task;          // a pass is now waiting on the network
        src.WriteLog(Entry("second"));      // not in this pass, not sent before the app could close
        Assert.Equal(new[] { "first", "second" }, State(_keyA).UnsentLogs.Select(l => l.Entry.Detail));

        using var up = Online(new LogTap());
        var other = new ServerRepositorySource(up, _cat, _dl, State(_keyA));
        await other.FlushAsync();
        Assert.Equal(2, ServerRows());
        hold.Release.SetResult();
        await src.FlushAsync();
        Assert.Equal(2, ServerRows());      // the hung pass ends without sending anything twice
        Assert.Empty(State(_keyA).UnsentLogs);
    }

    [Fact]
    public async Task Trimmed_scan_reports_are_what_lands_on_disk()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Entry("huge") with { Action = "scan", ScanReportJson = new string('x', 70_000) });
        for (var i = 0; i < 12; i++) off.WriteLog(Entry("s" + i) with { Action = "scan", ScanReportJson = "{\"n\":" + i + "}" });
        await off.FlushAsync();
        var q = State(_keyA).UnsentLogs;
        Assert.Null(q[0].Entry.ScanReportJson);                                   // over 64K chars
        Assert.Equal(new[] { "s0", "s1" }, q.Skip(1).Take(2).Where(l => l.Entry.ScanReportJson is null).Select(l => l.Entry.Detail));   // older than the newest 10
        Assert.Equal(10, q.Count(l => l.Entry.ScanReportJson is not null));
        Assert.Equal("{\"n\":11}", q[^1].Entry.ScanReportJson);
    }

    [Fact]
    public async Task Delivered_only_when_the_server_took_every_entry_of_that_action()
    {
        using var down = Down();
        var off = new ServerRepositorySource(down, _cat, _dl, State(_keyA));
        off.WriteLog(Entry("n0") with { Username = Installer.Core.Strings.GuestName });   // a client that never logged in is the guest
        Assert.False(await off.DeliveredAsync("install"));
        Assert.True(await off.DeliveredAsync("scan"));       // nothing of that action waits
        off.WriteLog(Entry("n2") with { Username = "ai khác", Action = "driver-missing" });
        Assert.False(await off.DeliveredAsync("driver-missing"));   // another account's entry waits for its own login

        using var up = Online(new LogTap { RefuseBad = true });
        var src = new ServerRepositorySource(up, _cat, _dl, State(_keyA));
        src.WriteLog(Entry("bad") with { Action = "driver-problem" });
        src.WriteLog(Entry("n1"));
        Assert.False(await src.DeliveredAsync("driver-problem"));   // refused: the admin never sees it
        Assert.False(await src.DeliveredAsync("install"));          // the guest's entry of this PC still waits
        src.WriteLog(Entry("n3") with { Action = "driver-export" });
        Assert.True(await src.DeliveredAsync("driver-export"));
        Assert.Equal(2, ServerRows());
    }
}
