using Installer.Core.Model;

namespace Installer.Core.Drivers;

/// <summary>A USB printer/scanner driver stored as a hidden Zip package (PackageId). Class: "Printer" | "Image".
/// DriverVer is the INF's raw "mm/dd/yyyy,version"; Signer is the .cat's Authenticode signer.
/// Multi: the package drives the printer and the scanner of a multifunction device.
/// ScanAppPicked: the admin chose ScanAppId (or none); otherwise <see cref="DriverIds.LinkScanApps"/> fills it.
/// VendorThumbprint: SHA-1 thumbprint of the maker's certificate that signs every .cat; null = Microsoft WHQL.</summary>
public record DriverInfo(string PackageId, string Name, string Class, string? Provider, string? DriverVer,
    List<string> HardwareIds, List<string> Models, string CatSha256, string Signer, string? ScanAppId = null, bool Multi = false, bool ScanAppPicked = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? VendorThumbprint = null)
{
    public bool VendorSigned => VendorThumbprint != null;
}

public static class DriverIds
{
    public const string Prefix = "drv-";
    public static string For(string catSha256) => Prefix + catSha256[..12].ToLowerInvariant();
    public static bool IsDriver(Catalog c, string packageId) => c.Drivers?.Any(d => d.PackageId == packageId) == true;
    public static bool IsScanApp(Catalog c, string packageId) => c.Drivers?.Any(d => string.Equals(d.ScanAppId, packageId, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>Vendors' scan apps that installed on a PC without Internet (VM, 2026-12-13): the package is known by its name, the scanner by its
    /// USB vendor and, where the app takes only some, by its model name.</summary>
    static readonly (string App, string Vendor, string[]? Models)[] VendorScanApps =
    {
        ("Brother iPrint&Scan", "VID_04F9", null),
        ("Epson ScanSmart", "VID_04B8", new[] { "DS-", "ES-" }),
    };

    static string? VendorApp(DriverInfo d, IReadOnlyCollection<PackageEntry> packages) => VendorScanApps
        .Where(v => d.HardwareIds.Any(i => i.Contains(v.Vendor, StringComparison.OrdinalIgnoreCase))
            && (v.Models is null || d.Models.Append(d.Name).Any(m => v.Models.Any(x => m.Contains(x, StringComparison.OrdinalIgnoreCase)))))
        .Select(v => packages.FirstOrDefault(p => p.Name.Contains(v.App, StringComparison.OrdinalIgnoreCase))?.Id).FirstOrDefault(id => id != null);

    /// <summary>Every scanner driver the admin has not chosen an app for gets its vendor's own when the vault holds one that takes it, else NAPS2,
    /// whichever came into the vault first (user, 2026-12-13).</summary>
    public static List<DriverInfo>? LinkScanApps(List<DriverInfo>? drivers, IEnumerable<PackageEntry> packages)
    {
        var all = packages.ToList();
        var naps2 = all.FirstOrDefault(p => p.Name.StartsWith("NAPS2", StringComparison.OrdinalIgnoreCase))?.Id;
        return drivers?.Select(d => Scans(d) && !d.ScanAppPicked && (VendorApp(d, all) ?? naps2) is var app && d.ScanAppId != app ? d with { ScanAppId = app } : d).ToList();
    }

    public static bool Scans(DriverInfo d) => d.Class == "Image" || d.Multi;
    /// <summary>The newest version of a package, hidden or not: an app imported through Cập nhật starts hidden.</summary>
    public static PackageEntry? Newest(Catalog c, string packageId) => c.Packages.Where(p => p.Id == packageId)
        .OrderByDescending(p => p.Version, Comparer<string>.Create((a, b) => Versioning.VersionComparer.Compare(a, b) ?? string.CompareOrdinal(a, b))).FirstOrDefault();
}
