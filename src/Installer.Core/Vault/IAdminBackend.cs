using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Scanning;
using Installer.Core.Server;

namespace Installer.Core.Vault;

public sealed record AdminUser(string Username, AccountRole Role, string? Unit, bool MustChange, LiveSessionInfo? Session);

/// <summary>Everything Quản trị needs from the vault, so the same screens run over a folder vault or the server.
/// Members are exactly what AdminViewModel uses; signatures follow VaultAdmin.</summary>
public interface IAdminBackend
{
    string Username { get; }
    Catalog Catalog { get; }
    bool IsServer { get; }
    /// <summary>The package file is present and whole (folder vault); a server keeps its files itself, so always true there.</summary>
    bool BlobOk(PackageEntry p) => true;
    bool IsReadOnly { get; }
    string Fingerprint { get; }
    bool GuestEnabled { get; }
    /// <summary>Dữ liệu tổng, read only for the Đơn vị tab's machine counts.</summary>
    List<SystemMachine> ReadMaster();

    PackageEntry AddPackage(string sourceFolder);
    PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null);
    PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated);
    Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct = default);
    void RemovePackage(string id, string? version);
    /// <summary>The confirmed signer of every stored version of the package, published once (a vendor renamed or re-signed). Returns how many versions.</summary>
    int SetSigner(string id, string signer);
    /// <summary>"Cán bộ đơn vị" / "Khách" flags of the given package versions, published once; null keeps a flag. Returns how many changed.</summary>
    int SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest);
    /// <summary>Checks a WHQL printer/scanner driver folder and stores it as a hidden package plus its DriverInfo, published once.</summary>
    Drivers.DriverInfo AddDriver(string folder);
    void RemoveDriver(string packageId);
    void SetScanApp(string packageId, string? appId);
    int FillMissingIcons(Func<TempWorkspace> workspaceFactory, CancellationToken ct = default);
    void UpdateUnits(List<string> units);
    void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures,
        bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6);
    bool HasBundle(string id);
    Bundle AddBundle(Bundle b);
    Bundle UpdateBundle(Bundle b);
    void RemoveBundle(string id);

    IReadOnlyList<AdminUser> Users();
    /// <summary>Add or update one account. Folder mode: Centre = ordinary user, Admin as VaultAdmin allows, Unit/Guest throw NotSupportedException.</summary>
    void SaveUser(string username, AccountRole role, string? unit, string? newPassword);
    /// <summary>Server only; folder mode throws NotSupportedException.</summary>
    IReadOnlyList<string> CreateUnitAccounts(string password);
    /// <summary>Folder where the editor keeps a package's data files: folder mode DuLieu\id next to the exe; a server backend gives a staging folder.</summary>
    string DuLieuDir(string packageId);
    /// <summary>The editor was left without saving: a server backend drops its staged data files; folder mode keeps DuLieu as it is.</summary>
    void DiscardDuLieu();
    /// <summary>On while a package is being saved (its installer is copied before the publish starts): discarding is ignored.</summary>
    void HoldDuLieu(bool on);
    void RemoveUser(string username);
    void ReleaseSession(string username);
    void SetGuest(bool enabled);

    /// <summary>The server caps Take at 1000, so a server backend must page through the results. Newest first. Folder mode returns every entry (the screen filters); Skip/Take are applied.</summary>
    IReadOnlyList<LogEntry> ReadLogs(LogQuery q);
    /// <summary>Stores one entry where every admin PC reads it; throws when it could not (no queue and no local copy, unlike the session's log).</summary>
    void WriteLog(LogEntry entry);

    // Tab Máy chủ, server only: folder mode throws NotSupportedException.

    /// <summary>The address this PC is connected to.</summary>
    Uri? ServerAddress { get; }
    /// <summary>The newest SecureInstaller release on the server; null when none is published.</summary>
    AppRelease? ReadAppRelease();
    /// <summary>The version of the program in an update zip; refuses a zip the clients could not use.</summary>
    string ReadReleaseVersion(string zipPath);
    /// <summary>Checks the zip and the version, signs the manifest and uploads both; <paramref name="progress"/> gets the bytes sent so far.</summary>
    AppRelease PublishAppRelease(string zipPath, string version, IProgress<long>? progress = null);
    /// <summary>The server's address list, else the installed server.json.</summary>
    ServerConfig ReadServerConfig();
    void SaveServerConfig(List<string> addresses, int port);

    // Thông báo (plan 3h), server only: folder mode throws NotSupportedException.
    IReadOnlyList<NoticeAdminRow> ListNotices();
    Notice SendNotice(NoticeDraft d);
    void RevokeNotice(string id);
}
