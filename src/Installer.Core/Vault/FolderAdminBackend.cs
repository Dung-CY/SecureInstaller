using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Scanning;
using Installer.Core.Server;

namespace Installer.Core.Vault;

/// <summary>Quản trị over a portable folder vault: forwards to VaultAdmin, SessionLocks and EncryptedLog unchanged.</summary>
public sealed class FolderAdminBackend : IAdminBackend
{
    readonly VaultSession _s;
    readonly Func<string, byte[]?>? _iconFromExe;
    readonly string _logsDir, _fallbackDir;
    VaultAdmin? _admin;

    public FolderAdminBackend(VaultSession session, Func<string, byte[]?>? iconFromExe, string logsDir, string fallbackDir)
    {
        if (!session.IsAdmin) throw new NotAdminException("Chỉ quản trị viên mới được vào khu vực này.");
        _s = session; _iconFromExe = iconFromExe; _logsDir = logsDir; _fallbackDir = fallbackDir;
    }

    // Created on first use: it refuses a read-only vault, which must not stop the screen from opening.
    VaultAdmin Admin => _admin ??= new VaultAdmin(_s, _iconFromExe);

    public string Username => _s.Username;
    public Catalog Catalog => _s.Catalog;
    public bool IsServer => false;
    public bool IsReadOnly => _s.Store.IsReadOnly;
    public string Fingerprint => VaultStore.Fingerprint(_s.Store.Meta.SigningPublicKeyB64);
    public bool GuestEnabled => _s.Store.GuestEnabled;
    public List<SystemMachine> ReadMaster() => MasterDb.For(_s).Read();

    public PackageEntry AddPackage(string sourceFolder) => Admin.AddPackage(sourceFolder);
    public PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null) =>
        Admin.UpdatePackage(id, sourceFolder, keepOld, replaceVersion);
    public PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated) => Admin.UpdatePackageInfo(id, version, updated);
    public Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) =>
        Admin.UpdatePackageFilesAsync(d, keepOld, workspaceFactory, ct);
    public void RemovePackage(string id, string? version) => Admin.RemovePackage(id, version);
    public int SetSigner(string id, string signer) => Admin.SetSigner(id, signer);
    public int SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest) => Admin.SetVisibility(rows, forUnit, forGuest);
    public Drivers.DriverInfo AddDriver(string folder) => Admin.AddDriver(folder);
    public void RemoveDriver(string packageId) => Admin.RemoveDriver(packageId);
    public void SetScanApp(string packageId, string? appId) => Admin.SetScanApp(packageId, appId);
    public int FillMissingIcons(Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) => Admin.FillMissingIcons(workspaceFactory, ct);
    public void UpdateUnits(List<string> units) => Admin.UpdateUnits(units);
    public void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures,
        bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6) =>
        Admin.UpdateSettings(keywordScan, signatures, disableBitLocker, secureBoot, disableIpv6);
    public bool HasBundle(string id) => Admin.HasBundle(id);
    public Bundle AddBundle(Bundle b) => Admin.AddBundle(b);
    public Bundle UpdateBundle(Bundle b) => Admin.UpdateBundle(b);
    public void RemoveBundle(string id) => Admin.RemoveBundle(id);

    public IReadOnlyList<AdminUser> Users()
    {
        var live = new SessionLocks(_s.Store.Root).Active(DateTimeOffset.UtcNow)
            .GroupBy(s => s.User, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // Admin status = holds a wrapped signing key; the Role field is never trusted.
        return _s.Store.Meta.Users.Select(u => new AdminUser(u.Username,
            u.WrappedSigningKeyB64 != null ? AccountRole.Admin : AccountRole.Centre, null, false,
            live.TryGetValue(u.Username, out var l) ? new LiveSessionInfo(l.Machine, l.Since, l.Beat) : null)).ToList();
    }
    public void SaveUser(string username, AccountRole role, string? unit, string? newPassword)
    {
        if (role is AccountRole.Unit or AccountRole.Guest) throw new NotSupportedException("Chế độ thư mục chỉ có quản trị viên và người dùng");
        var r = role == AccountRole.Admin ? UserRole.Admin : UserRole.User;
        if (_s.Store.Meta.Users.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
            Admin.SetPassword(username, newPassword ?? "", r);
        else Admin.AddUser(username, newPassword ?? "", r);
    }
    public IReadOnlyList<string> CreateUnitAccounts(string password) => throw new NotSupportedException();
    public string DuLieuDir(string packageId) => Path.Combine(_s.Store.Root, DataCopier.FolderName, packageId);
    public void DiscardDuLieu() { }
    public bool BlobOk(PackageEntry p) => _s.Store.BlobOk(p);
    public void HoldDuLieu(bool on) { }
    public void RemoveUser(string username) => Admin.RemoveUser(username);
    public void ReleaseSession(string username) => new SessionLocks(_s.Store.Root).ForceRelease(username);
    public void SetGuest(bool enabled) => Admin.SetGuest(enabled);

    public IReadOnlyList<LogEntry> ReadLogs(LogQuery q)
    {
        var id = _s.Store.Meta.VaultId;
        return EncryptedLog.ReadAll(_logsDir, id, _s.VaultKey).Concat(EncryptedLog.ReadAll(_fallbackDir, id, _s.VaultKey))
            .OrderByDescending(e => e.Ts).Skip(q.Skip).Take(q.Take).ToList();
    }

    public void WriteLog(LogEntry entry) => EncryptedLog.Write(_logsDir, _s.Store.Meta.VaultId, _s.VaultKey, entry);

    public Uri? ServerAddress => throw new NotSupportedException();
    public AppRelease? ReadAppRelease() => throw new NotSupportedException();
    public string ReadReleaseVersion(string zipPath) => throw new NotSupportedException();
    public AppRelease PublishAppRelease(string zipPath, string version, IProgress<long>? progress = null) => throw new NotSupportedException();
    public ServerConfig ReadServerConfig() => throw new NotSupportedException();
    public void SaveServerConfig(List<string> addresses, int port) => throw new NotSupportedException();
    public IReadOnlyList<NoticeAdminRow> ListNotices() => throw new NotSupportedException();
    public Notice SendNotice(NoticeDraft d) => throw new NotSupportedException();
    public void RevokeNotice(string id) => throw new NotSupportedException();
}
