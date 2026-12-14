using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Drivers;
using Installer.Core.Licensing;
using Installer.Core.Model;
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
            if (r.RequestUri!.AbsolutePath != "/api/presence") return new(HttpStatusCode.NotFound);
            var p = (await r.Content!.ReadFromJsonAsync<PresenceReport>())!;
            var code = _answer(p);
            if (code == 0) throw new HttpRequestException("mất mạng");
            if (code == HttpStatusCode.NoContent) _got.Add(p);
            return new(code);
        })) { BaseAddress = new Uri("https://may-chu/") });
        var pc = new BackgroundPc(() => Hw, c => { _scans++; _scannedWith = c; _whileScanning?.Invoke(); return Task.FromResult(Report(Clock.Now)); },
            () => new[] { NoDriver }, () => null, () => pending, _ => "văn bản", Cache, Settings, Path.Combine(_tmp, "reports.json"));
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
}
