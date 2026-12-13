using Installer.Core.Model;

namespace Installer.Core.Drivers;

/// <summary>A USB printer/scanner driver stored as a hidden Zip package (PackageId). Class: "Printer" | "Image".
/// DriverVer is the INF's raw "mm/dd/yyyy,version"; Signer is the .cat's Authenticode signer.
/// Multi: the package drives the printer and the scanner of a multifunction device.</summary>
public record DriverInfo(string PackageId, string Name, string Class, string? Provider, string? DriverVer,
    List<string> HardwareIds, List<string> Models, string CatSha256, string Signer, string? ScanAppId = null, bool Multi = false);

public static class DriverIds
{
    public const string Prefix = "drv-";
    public static string For(string catSha256) => Prefix + catSha256[..12].ToLowerInvariant();
    public static bool IsDriver(Catalog c, string packageId) => c.Drivers?.Any(d => d.PackageId == packageId) == true;
    public static bool Scans(DriverInfo d) => d.Class == "Image" || d.Multi;
    /// <summary>The newest version of a package, hidden or not: an app imported through Cập nhật starts hidden.</summary>
    public static PackageEntry? Newest(Catalog c, string packageId) => c.Packages.Where(p => p.Id == packageId)
        .OrderByDescending(p => p.Version, Comparer<string>.Create((a, b) => Versioning.VersionComparer.Compare(a, b) ?? string.CompareOrdinal(a, b))).FirstOrDefault();
}
