using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Drivers;
using Installer.Core.Licensing;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Versioning;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core.Server;

namespace Installer.Core.Tests.Server;

public sealed class BackgroundRunTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly Guid _vault = Guid.NewGuid();
    readonly byte[] _machineKey = new byte[32];
    readonly List<PresenceReport> _got = new();
    readonly List<Exception> _log = new();
    Func<PresenceReport, HttpStatusCode> _answer = _ => HttpStatusCode.NoContent;
    int _scans;
    bool _window;
    Catalog? _scannedWith;
    Action? _whileScanning;
    Func<HttpRequestMessage, HttpResponseMessage> _notices = _ => new(HttpStatusCode.NotFound);
    HttpStatusCode _readAnswer = HttpStatusCode.NoContent;
    readonly List<NoticeRead> _reads = new();
    readonly List<string> _queries = new();
    string NoticeDir => Path.Combine(_tmp, "thong-bao");
    static readonly Notice N1 = new("n1", "Họp", "Mai 8h", true, new(2026, 12, 1), new(2026, 12, 30), null, new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero), "");
    static PackageEntry Pkg(string id, string name, string version) =>
        new(id, name, version, InstallerType.Msi, "a.msi", "", null, 900, new DetectRule(null, null), new(), new(), new(), "b", "s", "k");

    static readonly HardwareInfo Hw = new("PC-1", "Dell", "Vostro", "S1", new() { new("SSD", "D1", "SATA") }, new() { new("Lan", "AA-BB-CC-00-00-01", "PCI\\1") }, new(), new());
    static ScanReport Report(DateTimeOffset at, string? unit = null)
    {
        var lic = new LicenseInfo("Windows", null, LicenseChannel.Unknown, null, null, null, LicenseVerdict.Unknown, new());
        return new(at, Hw, new(new(), false), lic, lic, new(new(), false, false), Unit: unit);
    }
    static readonly UsbDevice NoDriver = new(@"USB\VID_03F0&PID_2B17\SN1", "VID_03F0&PID_2B17", DeviceKind.Printer, "HP LaserJet 1020", new() { @"USB\VID_03F0&PID_2B17" }, new(), 28, null, null, null);

    LastScanCache Cache => new(_vault, _machineKey, _tmp);
    BackgroundSettings Settings => new(_vault, _machineKey, _tmp);

    public BackgroundRunTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => f(r);
    }

    async Task Run(string? pending = null)
    {
        using var client = new ServerClient(new HttpClient(new Handler(async r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/notices/read") { _reads.Add((await r.Content!.ReadFromJsonAsync<NoticeRead>())!); return new(_readAnswer); }
            if (r.RequestUri.AbsolutePath == "/api/notices") { _queries.Add(r.RequestUri.Query); return _notices(r); }
            if (r.RequestUri!.AbsolutePath != "/api/presence") return new(HttpStatusCode.NotFound);
            var p = (await r.Content!.ReadFromJsonAsync<PresenceReport>())!;
            var code = _answer(p);
            if (code == 0) throw new HttpRequestException("mất mạng");
            if (code == HttpStatusCode.NoContent) _got.Add(p);
            return new(code);
        })) { BaseAddress = new Uri("https://may-chu/") });
        var pc = new BackgroundPc(() => Hw, c => { _scans++; _scannedWith = c; _whileScanning?.Invoke(); return Task.FromResult(Report(Clock.Now)); },
            () => new[] { NoDriver }, () => null, () => pending, _ => "văn bản", Cache, Settings, Path.Combine(_tmp, "reports.json"),
            p => p.Id == "z" ? new List<InstalledApp> { new(p.Name, "1.0", "K", true, false) } : new List<InstalledApp>(), NoticeDir);
        var host = new UpdateHost(_tmp, _tmp, _ => Assert.Fail("không được mở gì"), () => _window, (_, _) => true) { UpdaterRuns = () => true };
        await BackgroundRun.RunAsync(client, new(new() { "may-chu" }, 8443, "pin", _vault, Convert.ToBase64String(_key.Pub)), pc, host, _log.Add, Path.Combine(_tmp, "state"));
    }

    string[] Sent => _got.SelectMany(r => r.Logs ?? []).Select(l => l.Entry.Action).ToArray();
    ClientState State => ClientState.Load(_key.Pub, Path.Combine(_tmp, "state"));

    [Fact]
    public async Task A_fresh_scan_is_kept_and_only_the_attendance_goes()
    {
        Cache.Save(Report(Clock.Now.AddDays(-6), "LamThao"));
        await Run(pending: "PC-MOI");
        var r = Assert.Single(_got);
        Assert.Equal(("PC-MOI", "LamThao", 0), (r.Host, r.Unit, r.Logs!.Length));
        Assert.Contains("AA-BB-CC-00-00-01", r.Ids);
        Assert.Equal(0, _scans);
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData(-7.1)]
    [InlineData(3)]     // written while the PC clock was wrong
    public async Task An_old_scan_is_made_again_and_keeps_the_unit(double days)
    {
        Cache.Save(Report(Clock.Now.AddDays(days), "LamThao"));
        await Run();
        Assert.Equal(1, _scans);
        Assert.Equal(new[] { "scanbook", "scan" }, Sent);
        Assert.Equal("LamThao", JsonSerializer.Deserialize<ScanBookEntry>(_got[1].Logs![0].Entry.Detail!, Json.Options)!.Unit);
        var now = Cache.Load("S1", "PC-1")!;
        Assert.Equal("LamThao", now.Unit);
        Assert.True(Clock.Now - now.ScannedAt < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_machine_nobody_signed_in_on_is_scanned_without_a_unit_and_reports_no_devices()
    {
        await Run();
        Assert.Equal(new[] { "scanbook", "scan" }, Sent);   // no driver list known: every device would look like one without a driver
        Assert.Null(_got[0].Unit);
        Assert.Null(Cache.Load("S1", "PC-1")!.Unit);
    }

    [Fact]
    public async Task A_scan_made_in_a_window_meanwhile_wins()
    {
        var theirs = Report(Clock.Now.AddSeconds(-5), "HungLo");
        _whileScanning = () => Cache.Save(theirs);
        await Run();
        Assert.Empty(Sent);
        Assert.Equal("HungLo", Cache.Load("S1", "PC-1")!.Unit);
    }

    [Fact]
    public async Task Devices_without_a_driver_are_told_once_a_day_and_not_beside_an_open_window()
    {
        Cache.Save(Report(Clock.Now, "LamThao"));
        Settings.Save(Catalog.Empty() with { KeywordScan = new(new() { "mật" }, new(), 5) });
        _window = true;
        await Run();
        Assert.Empty(Sent);
        _window = false;
        await Run(); await Run();
        Assert.Equal(new[] { DriverReports.MissingAction }, Sent);
        Assert.Equal("S1", _got.SelectMany(g => g.Logs!).Single().Entry.BiosSerial);
    }

    [Fact]
    public async Task The_scan_uses_what_the_last_login_left()
    {
        Settings.Save(Catalog.Empty() with { KeywordScan = new(new() { "mật" }, new(), 5) });
        await Run();
        Assert.Equal("mật", Assert.Single(_scannedWith!.KeywordScan.Keywords));
        Assert.Null(new BackgroundSettings(Guid.NewGuid(), _machineKey, _tmp).Load());
    }

    [Fact]
    public async Task Without_the_server_nothing_is_done_and_the_next_run_does_it_all()
    {
        _answer = _ => 0;
        await Run();
        Assert.Equal(0, _scans);
        Assert.Empty(_log);   // a PC away from the network is not an error
        _answer = _ => HttpStatusCode.NoContent;
        await Run();
        Assert.Equal(1, _scans);
    }

    [Fact]
    public async Task Reports_the_server_did_not_take_wait_for_the_next_login()
    {
        _answer = r => r.Logs is { Length: > 0 } ? 0 : HttpStatusCode.NoContent;
        await Run();
        Assert.Equal(new[] { "scan", "scanbook" }, State.UnsentLogs.Select(l => l.Entry.Action).Order().ToArray());
    }

    [Fact]
    public async Task Writes_updates_and_notices_after_attendance()
    {
        Cache.Save(Report(Clock.Now, "Lâm Thao"));
        Settings.Save(Catalog.Empty() with { Packages = [Pkg("z", "Zalo", "2.0"), Pkg("y", "Chưa cài", "1.0")] });
        _notices = _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { N1 }) };
        await Run();
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(NoticeDir, NoticeFile.FileName))).RootElement;
        Assert.Equal("Zalo", Assert.Single(root.GetProperty("updates").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("n1", Assert.Single(root.GetProperty("notices").EnumerateArray()).GetProperty("id").GetString());
        Assert.Contains("unit=L%C3%A2m%20Thao", Assert.Single(_queries));
        Assert.True(Directory.Exists(Path.Combine(NoticeDir, NoticeFile.MarksDir)));
    }

    [Fact]
    public async Task Old_server_404_writes_no_notices_and_run_goes_on()
    {
        await Run();
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(NoticeDir, NoticeFile.FileName))).RootElement;
        Assert.Empty(root.GetProperty("notices").EnumerateArray());
        Assert.Equal(1, _scans);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Read_marks_are_sent()
    {
        NoticeFile.EnsureMarksDir(NoticeDir);
        File.WriteAllText(Path.Combine(NoticeDir, NoticeFile.MarksDir, "n1.doc"), "");
        await Run();
        var r = Assert.Single(_reads);
        Assert.Equal(new[] { "n1" }, r.Notices);
        Assert.Contains("AA-BB-CC-00-00-01", r.Ids);
    }

    [Fact]
    public async Task Unreachable_server_keeps_previous_notices()
    {
        Directory.CreateDirectory(NoticeDir);   // plain file: NoticeFile.Write locks it to SYSTEM/admins, which a test user may not rewrite
        File.WriteAllText(Path.Combine(NoticeDir, NoticeFile.FileName), "{\"at\":\"x\",\"updates\":[],\"notices\":[{\"id\":\"n1\",\"title\":\"Họp\",\"body\":\"Mai 8h\",\"important\":true,\"to\":\"2026-12-30\",\"sent\":\"2026-12-15\"}]}");
        _notices = _ => throw new HttpRequestException("mất mạng");
        Settings.Save(Catalog.Empty() with { Packages = [Pkg("z", "Zalo", "2.0")] });
        await Run();
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(NoticeDir, NoticeFile.FileName))).RootElement;
        var n = Assert.Single(root.GetProperty("notices").EnumerateArray());
        Assert.Equal(("n1", "Họp", "2026-12-30"), (n.GetProperty("id").GetString(), n.GetProperty("title").GetString(), n.GetProperty("to").GetString()));
        Assert.Equal("Zalo", Assert.Single(root.GetProperty("updates").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(1, _scans);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_refused_fetch_still_writes_the_file_with_the_outdated_list(HttpStatusCode answer)
    {
        _notices = _ => new(answer);
        Settings.Save(Catalog.Empty() with { Packages = [Pkg("z", "Zalo", "2.0")] });
        await Run();
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(NoticeDir, NoticeFile.FileName))).RootElement;
        Assert.Equal("Zalo", Assert.Single(root.GetProperty("updates").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(1, _scans);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task A_refused_read_send_does_not_stop_the_fetch_and_the_file(HttpStatusCode answer)
    {
        _readAnswer = answer;
        _notices = _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { N1 }) };
        NoticeFile.EnsureMarksDir(NoticeDir);
        File.WriteAllText(Path.Combine(NoticeDir, NoticeFile.MarksDir, "n1.doc"), "");
        await Run();
        Assert.Single(_queries);
        Assert.Equal("n1", Assert.Single(JsonDocument.Parse(File.ReadAllText(Path.Combine(NoticeDir, NoticeFile.FileName))).RootElement.GetProperty("notices").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(1, _scans);
        Assert.Equal(answer == HttpStatusCode.BadRequest ? 1 : 0, _log.Count);   // 404 = old server, not an error
    }

    [Fact]
    public async Task Read_marks_go_in_chunks_of_50()
    {
        NoticeFile.EnsureMarksDir(NoticeDir);
        for (var i = 0; i < 120; i++) File.WriteAllText(Path.Combine(NoticeDir, NoticeFile.MarksDir, $"n{i}.doc"), "");
        await Run();
        Assert.Equal(new[] { 50, 50, 20 }, _reads.Select(r => r.Notices.Count).ToArray());
    }

    [Fact]
    public async Task Marks_older_than_60_days_are_pruned_after_the_send()
    {
        var dir = Path.Combine(NoticeDir, NoticeFile.MarksDir);
        Directory.CreateDirectory(dir);   // a plain folder: EnsureMarksDir's ACL (SYSTEM/admins delete) would shut a non-elevated test user out of its own files
        _notices = _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { N1 }) };   // n1 stays active
        string[] old = ["a.doc", "b.hien", "n1.doc", "n1.hien"], fresh = ["c.doc", "d.hien"];
        foreach (var f in old.Concat(fresh)) File.WriteAllText(Path.Combine(dir, f), "");
        foreach (var f in old) File.SetLastWriteTimeUtc(Path.Combine(dir, f), Clock.Now.UtcDateTime.AddDays(-61));
        foreach (var f in fresh) File.SetLastWriteTimeUtc(Path.Combine(dir, f), Clock.Now.UtcDateTime.AddDays(-59));
        await Run();
        Assert.Equal(fresh.Concat(["n1.doc", "n1.hien"]).Order(), Directory.GetFiles(dir).Select(Path.GetFileName).Order());   // an active notice keeps its old marks
        Assert.Equal(new[] { "a", "c", "n1" }, Assert.Single(_reads).Notices.Order());   // sent first, then pruned
    }

    [Fact]
    public async Task Old_marks_stay_when_the_notice_fetch_failed()
    {
        var dir = Path.Combine(NoticeDir, NoticeFile.MarksDir);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.doc"), "");
        File.SetLastWriteTimeUtc(Path.Combine(dir, "a.doc"), Clock.Now.UtcDateTime.AddDays(-61));
        _notices = _ => throw new HttpRequestException("mất mạng");
        await Run();
        Assert.True(File.Exists(Path.Combine(dir, "a.doc")));
    }

    /// <summary>A junction from the marks folder to a folder with an old file in it (the target is what a standard user could aim the SYSTEM task at).</summary>
    string Junction(out string target)
    {
        target = Path.Combine(_tmp, "target");
        Directory.CreateDirectory(target);
        var victim = Path.Combine(target, "victim.doc");
        File.WriteAllText(victim, "");
        File.SetLastWriteTimeUtc(victim, Clock.Now.UtcDateTime.AddDays(-61));
        Directory.CreateDirectory(NoticeDir);
        var link = Path.Combine(NoticeDir, NoticeFile.MarksDir);
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        return link;
    }

    [Fact]
    public void Prune_and_read_do_nothing_through_a_junction()
    {
        Junction(out var target);
        Assert.False(NoticeFile.MarksDirTrusted(Path.Combine(NoticeDir, NoticeFile.MarksDir)));
        NoticeFile.PruneMarks(NoticeDir, Clock.Now, new HashSet<string>());
        Assert.True(File.Exists(Path.Combine(target, "victim.doc")));
        Assert.Empty(NoticeFile.ReadMarks(NoticeDir));
    }

    [Fact]
    public async Task A_junction_is_removed_and_the_target_survives_the_run()
    {
        var link = Junction(out var target);
        await Run();
        Assert.True(File.Exists(Path.Combine(target, "victim.doc")));
        Assert.False((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);   // a fresh folder took its place
        Assert.True(NoticeFile.MarksDirTrusted(link));
    }

    [Fact]
    public void An_untrusted_marks_folder_is_moved_aside_not_secured_in_place()
    {
        // the owner check cannot be made to fail unelevated, so the verdict goes in through the seam
        var marks = Path.Combine(NoticeDir, NoticeFile.MarksDir);
        Directory.CreateDirectory(marks);
        File.WriteAllText(Path.Combine(marks, "planted.doc"), "");
        NoticeFile.EnsureMarksDir(NoticeDir, _ => false);
        Assert.True(NoticeFile.MarksDirTrusted(marks));
        Assert.Empty(Directory.GetFiles(marks));
        var aside = Assert.Single(Directory.GetDirectories(NoticeDir, NoticeFile.MarksDir + ".cu-*"));
        Assert.True(File.Exists(Path.Combine(aside, "planted.doc")));
    }
}
