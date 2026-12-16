using System.Text.Json;
using Installer.Core.Drivers;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.Core.Server;

/// <summary>What the background start reads on this PC (tests pass their own).</summary>
public sealed record BackgroundPc(Func<HardwareInfo> Hardware, Func<Catalog, Task<ScanReport>> Scan, Func<IReadOnlyList<UsbDevice>> Usb,
    Func<IReadOnlyList<DeviceState>?> Devices, Func<string?> PendingName, Func<ScanReport, string> ScanText, LastScanCache Cache, BackgroundSettings Settings, string ReportFile,
    Func<PackageEntry, IReadOnlyList<InstalledApp>>? FindInstalled = null, string? NoticeDir = null)
{
    public string NoticeFolder => NoticeDir ?? NoticeFile.DefaultDir;
}

/// <summary>"SecureInstaller.exe --background", started by a scheduled task without anybody signed in: tells the server this PC is on, scans
/// it again once the last scan is 7 days old, reports USB devices without a driver, and takes a new release. Never shows anything, never
/// installs other software. One failing job does not stop the next; a server that cannot be reached ends the run (the next one is hours away).</summary>
public static class BackgroundRun
{
    public const string Arg = "--background", RegisterArg = "--register-background";
    public static readonly TimeSpan ScanEvery = TimeSpan.FromDays(7);
    /// <summary>The server takes at most 50 log entries a report.</summary>
    const int Batch = 50;

    public static async Task RunAsync(ServerClient client, ServerConfig cfg, BackgroundPc pc, UpdateHost host, Action<Exception> log,
        string? stateDir = null, CancellationToken ct = default)
    {
        var key = Convert.FromBase64String(cfg.SigningPublicKeyB64);
        var hw = pc.Hardware();
        var cached = pc.Cache.Load(hw.BiosSerial, hw.Hostname);
        var ids = MachineSystemCompare.PositionalIds(hw);
        var name = pc.PendingName() is { Length: > 0 } n ? n : hw.Hostname;

        Task Send(params LogUpload[] logs) => client.SendPresenceAsync(new(name, cached?.Unit, ids, logs)).WaitAsync(TimeSpan.FromMinutes(1), ct);

        // A report lost after the PC has noted it as sent would never be sent again: it waits in the queue the next login sends.
        async Task SendOrKeep(IEnumerable<LogEntry> entries)
        {
            foreach (var part in entries.Select(e => new LogUpload(Guid.NewGuid().ToString("N"), e)).Chunk(Batch))
                try { await Send(part).ConfigureAwait(false); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Note(ex);
                    var state = ClientState.Load(key, stateDir);
                    foreach (var u in part) state.AppendLog(u, log);
                }
        }

        void Note(Exception ex) { if (ex is not (ServerUnreachableException or TimeoutException)) log(ex); }

        async Task Job(Func<Task> job)
        {
            try { await job().ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Note(ex); }
        }

        // Attendance first: its answer also corrects Clock, so a wrong PC clock does not move the 7 days.
        try { await Send().ConfigureAwait(false); }
        catch (Exception ex) when (ex is ServerUnreachableException or TimeoutException) { return; }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log(ex); }

        await Job(async () =>
        {
            var dir = pc.NoticeFolder;
            NoticeFile.EnsureMarksDir(dir);
            var marks = NoticeFile.ReadMarks(dir);
            // a refused send must never stop the fetch and the file: the marks stay and the next run tries again (50 ids is the server's limit)
            foreach (var part in marks.Chunk(Batch))
                try { await client.SendNoticeReadAsync(new(ids, part.ToList())).WaitAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    if (ex is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }) Note(ex);   // an old server has no such route
                    break;
                }
            IReadOnlyList<Notice> notices;
            try
            {
                notices = await client.GetNoticesAsync(cached?.Unit, ids, 0 /* 0 = active today; the program's page asks for 30 */, ct).WaitAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
                // after the send and only with a fresh answer: marks of notices still active stay, whatever their age
                NoticeFile.PruneMarks(dir, Clock.Now, notices.Select(n => n.Id).ToHashSet());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Note(ex); notices = Previous(dir); }   // any fetch error: keep the old notices, still write the file
            NoticeFile.Write(dir, Outdated.List(pc.Settings.Packages(), pc.FindInstalled ?? (_ => [])), notices);
        }).ConfigureAwait(false);

        await Job(async () =>
        {
            var age = Clock.Now - (cached?.ScannedAt ?? DateTimeOffset.MinValue);
            if (age >= TimeSpan.Zero && age < ScanEvery) return;
            var report = await pc.Scan(pc.Settings.Load() ?? Catalog.Empty()).ConfigureAwait(false);
            var now = pc.Cache.Load(hw.BiosSerial, hw.Hostname);
            if (now != null && now.ScannedAt != cached?.ScannedAt) return;   // a window scanned meanwhile: its scan is as fresh
            report = report with { Unit = now?.Unit };
            pc.Cache.Save(report);
            var sent = report with { Hardware = report.Hardware with { Hostname = name } };
            var at = Clock.Now;
            LogEntry Entry(string action, string? detail, string? body = null) =>
                new(at, Strings.BackgroundUser, name, hw.BiosSerial, action, null, null, "ok", null, detail, body);
            await SendOrKeep(new[] { Entry(ScanBookEntry.LogAction, JsonSerializer.Serialize(ScanBookEntry.From(at, Strings.BackgroundUser, sent), Json.Options)) }).ConfigureAwait(false);
            await SendOrKeep(new[] { Entry("scan", pc.ScanText(sent), JsonSerializer.Serialize(sent, Json.Options)) }).ConfigureAwait(false);
        }).ConfigureAwait(false);

        await Job(async () =>
        {
            // an open window reports by itself, and the vault's driver list is known only after a first login
            if (host.OtherInstance() || pc.Settings.Load() is not { } catalog) return;
            var entries = DriverReports.ToLog(pc.Usb(), catalog, Strings.BackgroundUser, name, cached?.Unit, Clock.Now, pc.ReportFile).ToList();
            if (pc.Devices() is { } states && DriverReports.ToFixedLog(states, Strings.BackgroundUser, name, Clock.Now, pc.ReportFile) is { } ok) entries.Add(ok);
            await SendOrKeep(entries.Select(e => e with { BiosSerial = hw.BiosSerial })).ConfigureAwait(false);
        }).ConfigureAwait(false);

        await Job(() => UpdateAsync(client, key, host, log, stateDir, ct)).ConfigureAwait(false);
    }

    /// <summary>The notices of the file the last run wrote (a failed fetch keeps them); none when it is missing or unreadable.</summary>
    static List<Notice> Previous(string dir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, NoticeFile.FileName)));
            return doc.RootElement.GetProperty("notices").EnumerateArray().Select(n => new Notice(Id: n.GetProperty("id").GetString()!, Title: n.GetProperty("title").GetString()!,
                Body: n.GetProperty("body").GetString()!, Important: n.GetProperty("important").GetBoolean(), From: default,
                To: DateOnly.Parse(n.GetProperty("to").GetString()!), Units: null,
                SentAt: new DateTimeOffset(DateOnly.Parse(n.GetProperty("sent").GetString()!).ToDateTime(TimeOnly.MinValue)), SentBy: "")).ToList();
        }
        catch (Exception) { return new(); }
    }

    /// <summary>Downloads a newer release once and applies it only while no window is open; the updater then starts nothing.</summary>
    static async Task UpdateAsync(ServerClient client, byte[] key, UpdateHost host, Action<Exception> log, string? stateDir, CancellationToken ct)
    {
        if (host.UpdaterRuns()) return;
        var release = await SelfUpdate.CheckAsync(client, host.Version(host.InstalledExe) ?? "", key, ClientState.Load(key, stateDir), ct, log).ConfigureAwait(false);
        SelfUpdate.Pending? pending;
        try { pending = SelfUpdate.FindPending(host); }
        catch (TimeoutException) { return; }   // another start installs or applies right now
        if (release != null && SelfUpdate.WhyRefused(release, host) is null
            && (pending is null || ClientInstall.CompareVersions(release.Version, pending.Version) > 0))
        {
            await SelfUpdate.StageAsync(client.Http, release, host, null, ct).ConfigureAwait(false);
            pending = SelfUpdate.FindPending(host);
        }
        if (pending is { Automatic: true } && !host.OtherInstance()) SelfUpdate.StartApply(pending, host, quiet: true);
    }
}

/// <summary>What the last login's catalog says about scanning and drivers, kept for the background start, which has no account to read the
/// catalog with. No package and no key in it; encrypted with the machine key like the scan cache.</summary>
public sealed class BackgroundSettings(Guid vaultId, byte[] machineKey, string? dir = null)
{
    sealed record Stored(KeywordScanConfig KeywordScan, List<CrackSignature> CrackSignatures, List<DriverInfo>? Drivers, List<PackageEntry>? Packages = null);

    string FilePath => Path.Combine(dir ?? LastScanCache.DefaultDir, $"background-{vaultId:N}.enc");

    public Catalog? Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Stored>(Crypto.PackageCrypto.DecryptBytes(File.ReadAllBytes(FilePath), machineKey), Json.Options) is { KeywordScan: not null, CrackSignatures: not null } s
                ? Catalog.Empty() with { KeywordScan = s.KeywordScan, CrackSignatures = s.CrackSignatures, Drivers = s.Drivers } : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The vault's packages without keys, icons and scripts (for the outdated list); empty for older files.</summary>
    public List<PackageEntry> Packages()
    {
        try { return JsonSerializer.Deserialize<Stored>(Crypto.PackageCrypto.DecryptBytes(File.ReadAllBytes(FilePath), machineKey), Json.Options)?.Packages ?? new(); }
        catch (Exception) { return new(); }
    }

    /// <summary>Never throws: without it the next background start only knows less.</summary>
    public void Save(Catalog c)
    {
        try
        {
            AtomicCopy.Write(FilePath, Crypto.PackageCrypto.EncryptBytes(JsonSerializer.SerializeToUtf8Bytes(new Stored(c.KeywordScan, c.CrackSignatures, c.Drivers,
                c.Packages.Select(p => p with
                {
                    KeyB64 = "", DocsKeyB64 = null, Scripts = null, IconPngB64 = null, InstallerFile = "", BlobFile = "", Sha256 = "", SilentArgs = "", TargetDir = null,
                    PreScript = null, PostScript = null, UninstallScript = null, Uninstall = null, Extras = null, Data = null, PostActions = new(), Rules = new(), Docs = new(),
                }).ToList()), Json.Options), machineKey));
        }
        catch (Exception) { }
    }
}
