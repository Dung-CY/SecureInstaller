using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App.Tests;

/// <summary>Quản trị over a server, in memory, with the server's account rules: one Admin, a Cán bộ đơn vị needs a listed unit,
/// a set password must be changed at the next login. Of the catalog changes only SetVisibility is needed by these tests.</summary>
internal sealed class FakeServerAdmin : IAdminBackend
{
    public List<AdminUser> Accounts { get; } = new() { new("sadmin", AccountRole.Admin, null, false, null) };
    public List<string> Calls { get; } = new();
    Catalog _catalog = Catalog.Empty() with { Units = new() { "LamThao", "HoaBinh" } };
    /// <summary>Holds catalog reads (the first load) until set; every reading thread is recorded first.</summary>
    public ManualResetEventSlim? CatalogGate { get; set; }
    public System.Collections.Concurrent.ConcurrentBag<int> CatalogReaders { get; } = new();
    public bool FailCatalog { get; set; }
    public Catalog Catalog
    {
        get { if (FailCatalog) throw new System.IO.IOException("x"); CatalogReaders.Add(Environment.CurrentManagedThreadId); CatalogGate?.Wait(TimeSpan.FromSeconds(5)); return _catalog; }
        set => _catalog = value;
    }
    public string Username { get; set; } = "sadmin";
    public bool IsServer { get; set; } = true;
    public bool IsReadOnly { get; set; }
    public string Fingerprint => "AA-BB";
    public bool GuestEnabled { get; set; }
    public List<SystemMachine> ReadMaster() => new();

    public PackageEntry AddPackage(string sourceFolder) => throw new NotSupportedException();
    public PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null) => throw new NotSupportedException();
    public PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated) => throw new NotSupportedException();
    public Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) => throw new NotSupportedException();
    public void RemovePackage(string id, string? version) => throw new NotSupportedException();
    public int SetSigner(string id, string signer) => throw new NotSupportedException();
    public int SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest)
    {
        var keys = rows.ToList();
        Calls.Add($"SetVisibility {string.Join(",", keys.Select(k => k.Id + "/" + k.Version))} {forUnit?.ToString() ?? "-"} {forGuest?.ToString() ?? "-"}");
        var n = 0;
        _catalog = _catalog with { Packages = _catalog.Packages.Select(p =>
        {
            if (!keys.Contains((p.Id, p.Version))) return p;
            var q = p with { ForUnit = forUnit ?? p.ForUnit, ForGuest = forGuest ?? p.ForGuest };
            if (q.ForUnit != p.ForUnit || q.ForGuest != p.ForGuest) n++;
            return q;
        }).ToList() };
        return n;
    }
    public int FillMissingIcons(Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) => 0;
    /// <summary>An initial password was set once: units added later get their account, as on the server.</summary>
    public bool UnitPassword { get; set; }
    public void UpdateUnits(List<string> units)
    {
        if (UnitPassword) foreach (var u in units.Except(Catalog.Units ?? new())) Accounts.Add(new(UnitList.AccountName(u), AccountRole.Unit, u, true, null));
        Catalog = Catalog with { Units = units, Version = Catalog.Version + 1 };
    }
    public void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures, bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6) =>
        throw new NotSupportedException();
    public bool HasBundle(string id) => false;
    public Bundle AddBundle(Bundle b) => throw new NotSupportedException();
    public Bundle UpdateBundle(Bundle b) => throw new NotSupportedException();
    public void RemoveBundle(string id) => throw new NotSupportedException();
    /// <summary>What AddDriver checks the picked folder into (throws a refusal, or returns the driver); null = not supported.</summary>
    public Func<string, Installer.Core.Drivers.DriverInfo>? OnAddDriver { get; set; }
    public Installer.Core.Drivers.DriverInfo AddDriver(string folder)
    {
        Calls.Add("AddDriver " + folder);
        var d = (OnAddDriver ?? throw new NotSupportedException())(folder);
        _catalog = _catalog with { Drivers = (_catalog.Drivers ?? new()).Append(d).ToList(), Packages = _catalog.Packages.Append(DriverPackage(d)).ToList() };
        return d;
    }
    public void RemoveDriver(string packageId)
    {
        Calls.Add("RemoveDriver " + packageId);
        _catalog = _catalog with { Drivers = (_catalog.Drivers ?? new()).Where(d => d.PackageId != packageId).ToList(), Packages = _catalog.Packages.Where(p => p.Id != packageId).ToList() };
    }
    public void SetScanApp(string packageId, string? appId)
    {
        _catalog = _catalog with { Drivers = (_catalog.Drivers ?? new()).Select(d => d.PackageId == packageId ? d with { ScanAppId = appId } : d).ToList() };
        Calls.Add($"SetScanApp {packageId} {appId ?? "-"}");   // last: tests wait for it
    }
    /// <summary>The hidden Zip package VaultAdmin.AddDriver stores beside a driver.</summary>
    public static PackageEntry DriverPackage(Installer.Core.Drivers.DriverInfo d) => Package(d.PackageId, d.Name, "1.0", InstallerType.Zip) with { Hidden = true };
    public static PackageEntry Package(string id, string name, string version = "1.0", InstallerType type = InstallerType.Exe) =>
        new(id, name, version, type, "setup.exe", "", null, 900, new DetectRule(null, null), new(), new(), new(), "b", "s", "k");

    public bool FailUsers { get; set; }
    public IReadOnlyList<AdminUser> Users() => FailUsers ? throw new ServerUnreachableException(Strings.ServerUnreachable) : Accounts.ToList();

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void SaveUser(string username, AccountRole role, string? unit, string? newPassword)
    {
        Calls.Add($"SaveUser {username} {role} {unit}");
        if (role == AccountRole.Admin) throw new UserMessageException(Strings.OneAdminOnly);
        if (string.IsNullOrEmpty(newPassword)) throw new UserMessageException("Mật khẩu mới không được để trống");
        if (role == AccountRole.Unit && (unit is null || !(Catalog.Units ?? new()).Contains(unit))) throw new UserMessageException(Strings.AccountRefused);
        Accounts.RemoveAll(a => Same(a.Username, username));
        Accounts.Add(new(username, role, role == AccountRole.Unit ? unit : null, true, null));
    }

    public IReadOnlyList<string> CreateUnitAccounts(string password)
    {
        Calls.Add("CreateUnitAccounts " + password);
        var made = (Catalog.Units ?? new()).Where(u => !Accounts.Any(a => Same(a.Username, UnitList.AccountName(u)))).ToList();
        UnitPassword = true;
        foreach (var u in made) Accounts.Add(new(UnitList.AccountName(u), AccountRole.Unit, u, true, null));
        return made;
    }

    public string DuLieuDir(string packageId) => throw new NotSupportedException();
    public int Discards { get; private set; }
    public void DiscardDuLieu() => Discards++;
    public List<bool> Holds { get; } = new();
    public void HoldDuLieu(bool on) => Holds.Add(on);
    public void RemoveUser(string username) { Calls.Add("RemoveUser " + username); Accounts.RemoveAll(a => Same(a.Username, username)); }
    public void ReleaseSession(string username) => Calls.Add("ReleaseSession " + username);
    public void SetGuest(bool enabled) => GuestEnabled = enabled;
    public List<LogEntry> Logs { get; } = new();
    /// <summary>Runs at the start of every log read, on the reading thread (tests hold a read there).</summary>
    public Action? OnReadLogs { get; set; }
    public int LogReads { get; private set; }
    public IReadOnlyList<LogEntry> ReadLogs(LogQuery q) { LogReads++; var now = Logs.ToList(); OnReadLogs?.Invoke(); return now; }

    /// <summary>Runs before an entry is stored; throwing = the write failed.</summary>
    public Action? OnWriteLog { get; set; }
    public void WriteLog(LogEntry entry) { OnWriteLog?.Invoke(); Logs.Add(entry); }

    // ---- Máy chủ ----
    public bool FailServerTab { get; set; }
    public AppRelease? Release { get; set; }
    public ServerConfig Config { get; set; } = new(new() { "maychu.trungtam", "4.44.10.5" }, 8443, Convert.ToBase64String(new byte[32]), Guid.NewGuid(), "AAAA");
    public string ZipVersion { get; set; } = "3.4.0";
    public string? PublishError { get; set; }
    public Uri? ServerAddress { get; set; } = new("https://4.44.10.5:8443/");
    public AppRelease? ReadAppRelease() => FailServerTab ? throw new ServerUnreachableException(Strings.ServerUnreachable) : Release;
    public string ReadReleaseVersion(string zipPath) => zipPath.EndsWith(".zip") ? ZipVersion : throw new UserMessageException(Strings.ReleaseBadZip);
    public AppRelease PublishAppRelease(string zipPath, string version, IProgress<long>? progress = null)
    {
        if (PublishError is { } e) throw new UserMessageException(e);
        Calls.Add($"Publish {zipPath} {version}");
        return Release = new(version, new string('0', 64), 5, new DateTimeOffset(new DateTime(2026, 12, 3, 8, 5, 0)));
    }
    public ServerConfig ReadServerConfig() => Config;
    public void SaveServerConfig(List<string> addresses, int port) => Calls.Add($"SaveConfig {string.Join(",", addresses)} {port}");

    // ---- Thông báo ----
    public List<NoticeAdminRow> Notices { get; } = new();
    public List<NoticeDraft> Sent { get; } = new();
    public IReadOnlyList<NoticeAdminRow> ListNotices() => Notices.ToList();
    public Notice SendNotice(NoticeDraft d)
    {
        Sent.Add(d);
        var n = new Notice("n" + Sent.Count, d.Title, d.Body, d.Important, d.From, d.To, d.Units, DateTimeOffset.Now, "sadmin");
        Notices.Insert(0, new(n, 0, 0));
        return n;
    }
    public void RevokeNotice(string id) { Calls.Add("RevokeNotice " + id); Notices.RemoveAll(r => r.Notice.Id == id); }
}
