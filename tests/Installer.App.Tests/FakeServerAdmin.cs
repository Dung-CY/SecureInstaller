using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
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
    public Catalog Catalog
    {
        get { CatalogReaders.Add(Environment.CurrentManagedThreadId); CatalogGate?.Wait(TimeSpan.FromSeconds(5)); return _catalog; }
        set => _catalog = value;
    }
    public string Username { get; set; } = "sadmin";
    public bool IsServer => true;
    public bool IsReadOnly => false;
    public string Fingerprint => "AA-BB";
    public bool GuestEnabled { get; set; }
    public List<SystemMachine> ReadMaster() => new();

    public PackageEntry AddPackage(string sourceFolder) => throw new NotSupportedException();
    public PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null) => throw new NotSupportedException();
    public PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated) => throw new NotSupportedException();
    public Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) => throw new NotSupportedException();
    public void RemovePackage(string id, string? version) => throw new NotSupportedException();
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
    public void UpdateUnits(List<string> units) => Catalog = Catalog with { Units = units };
    public void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures, bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6) =>
        throw new NotSupportedException();
    public bool HasBundle(string id) => false;
    public Bundle AddBundle(Bundle b) => throw new NotSupportedException();
    public Bundle UpdateBundle(Bundle b) => throw new NotSupportedException();
    public void RemoveBundle(string id) => throw new NotSupportedException();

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
        var made = (Catalog.Units ?? new()).Where(u => !Accounts.Any(a => Same(a.Username, u))).ToList();
        foreach (var u in made) Accounts.Add(new(u, AccountRole.Unit, u, true, null));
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
    public IReadOnlyList<LogEntry> ReadLogs(LogQuery q) => Array.Empty<LogEntry>();
}
