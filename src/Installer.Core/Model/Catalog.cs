namespace Installer.Core.Model;

public enum InstallerType { Msi, Exe, Zip, Script }
public enum UserRole { User, Admin }

public record DetectRule(string? ProductCode, string? DisplayNameRegex);
public record PostAction(string Type, string? Src, string Dst);
public record RuleSpec(string Type);
public record KeywordScanConfig(List<string> Keywords, List<string> Paths, int MaxSeconds);
public record CrackSignature(string Kind, string Pattern);

public record PackageEntry(string Id, string Name, string Version, InstallerType InstallerType, string InstallerFile,
    string SilentArgs, string? TargetDir, int TimeoutSec, DetectRule Detect, List<string> Docs,
    List<PostAction> PostActions, List<RuleSpec> Rules, string BlobFile, string Sha256, string KeyB64,
    long BlobSize = 0, string? DocsKeyB64 = null, string? IconPngB64 = null, UninstallSpec? Uninstall = null,
    string? PreScript = null, string? PostScript = null, int ScriptTimeoutSec = 600,
    InstallerKind Kind = InstallerKind.Unknown, string? UninstallScript = null, List<string>? Extras = null,
    DataCopy? Data = null, bool Hidden = false, ScriptTexts? Scripts = null, InstallOrder Order = InstallOrder.Normal,
    bool ForUnit = false, bool ForGuest = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? UpdateSource = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Signer = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? UpgradeCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? UninstallBelow = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Description = null);

/// <summary>Where a package goes when several are installed in one run: First (runtimes, token drivers…), Normal, Last.
/// Normal is 0 so packages stored before this field existed read as Normal.</summary>
public enum InstallOrder { Normal, First, Last }

public static class InstallQueue
{
    /// <summary>First → Normal → Last; a stable sort, so equal levels keep the order the admin chose (list or bundle order).</summary>
    public static List<T> Sort<T>(IEnumerable<T> items, Func<T, PackageEntry> package) =>
        items.OrderBy(i => package(i).Order switch { InstallOrder.First => 0, InstallOrder.Last => 2, _ => 1 }).ToList();

    public static string Label(InstallOrder o) => o switch
    {
        InstallOrder.First => "Cài đầu tiên",
        InstallOrder.Last => "Cài cuối cùng",
        _ => "Bình thường",
    };
}

/// <summary>Contents of the package's scripts, kept in the (encrypted) catalog so the editor can show them without
/// decrypting the whole package. Installer: the main script of a Script package. Null when unknown (older packages, huge files).</summary>
public record ScriptTexts(string? Installer, string? Pre, string? Post, string? Uninstall);

/// <summary>After install, copy the listed files of DuLieu\&lt;id&gt; (next to the exe, not encrypted) into TargetDir.
/// Each line: "tên trong DuLieu =&gt; tên khi chép" or just a name; {DonVi} is the session's unit.</summary>
public record DataCopy(string TargetDir, List<string>? Files);

/// <summary>Type: "msi" | "command" | "zip".</summary>
public record UninstallSpec(string Type, string? Command = null, string? Args = null);
public record BundleItem(string PackageId, string? Version = null);
public record Bundle(string Id, string Name, string Description, List<BundleItem> Items);

/// <summary>Require: block the install list while Secure Boot is on. Message: admin-editable warning text (null = default).</summary>
public record SecureBootPolicy(bool Require, string? Message);

public record Catalog(int Version, DateTimeOffset UpdatedAt, List<PackageEntry> Packages,
    KeywordScanConfig KeywordScan, List<CrackSignature> CrackSignatures,
    List<Bundle>? Bundles = null, int Format = 1, bool DisableBitLocker = false, SecureBootPolicy? SecureBoot = null, bool DisableIpv6 = false,
    List<string>? Units = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<Installer.Core.Drivers.DriverInfo>? Drivers = null)
{
    public static Catalog Empty() => new(0, DateTimeOffset.UtcNow, new(),
        new KeywordScanConfig(new(), new(), 60),
        Installer.Core.Licensing.CrackSignatureDefaults.All.ToList(), null, 2);
}
