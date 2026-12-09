using YamlDotNet.Serialization;

namespace Installer.Updater.Winget;

public sealed record WingetInstaller(string Architecture, string Url, string Sha256, string? Type, string? Scope, string? ProductCode,
    string? UpgradeCode = null, string? DisplayVersion = null)
{
    static readonly string[] Archs = { "x64", "x86", "neutral" };
    static readonly string[][] Types = { new[] { "msi", "wix" }, new[] { "inno" }, new[] { "nullsoft" }, new[] { "burn" }, new[] { "exe" }, new[] { "zip", "portable" } };

    /// <summary>Spec §5.1: x64 > x86 > neutral, then msi/wix > inno > nullsoft > burn > exe > zip/portable; never user scope,
    /// never msix/appx/pwa (or any other type). Null when nothing qualifies.</summary>
    public static WingetInstaller? Pick(WingetManifest m) => m.Installers
        .Select(i => (i, a: Array.IndexOf(Archs, i.Architecture.ToLowerInvariant()),
            t: Array.FindIndex(Types, g => g.Contains((i.Type ?? m.DefaultType ?? "").ToLowerInvariant()))))
        .Where(x => x.a >= 0 && x.t >= 0 && !string.Equals(x.i.Scope, "user", StringComparison.OrdinalIgnoreCase))
        .OrderBy(x => x.a).ThenBy(x => x.t).Select(x => x.i).FirstOrDefault();
}

public sealed record WingetManifest(string Id, string Version, string? Publisher, string? DefaultType, string? UpgradeCode, string? DisplayVersion,
    List<WingetInstaller> Installers)
{
    static readonly IDeserializer Yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

    /// <summary>Reads a merged winget manifest; root InstallerType/Scope/ProductCode and AppsAndFeaturesEntries apply to installers
    /// that leave them out (x86 and x64 builds often carry different UpgradeCodes).</summary>
    internal static WingetManifest Parse(string yaml, WingetVersion v)
    {
        var d = Yaml.Deserialize<Dto>(yaml) ?? new Dto();
        static string? First(List<Arp>? arp, Func<Arp, string?> f) => (arp ?? new()).Select(f).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
        var (rootCode, rootDisplay) = (First(d.AppsAndFeaturesEntries, a => a.UpgradeCode), First(d.AppsAndFeaturesEntries, a => a.DisplayVersion));
        return new WingetManifest(d.PackageIdentifier ?? v.Id, d.PackageVersion ?? v.Version, d.Publisher, d.InstallerType, rootCode, rootDisplay,
            (d.Installers ?? new()).Where(i => i.InstallerUrl is not null && i.InstallerSha256 is not null)
                .Select(i => new WingetInstaller(i.Architecture ?? "", i.InstallerUrl!, i.InstallerSha256!, i.InstallerType ?? d.InstallerType,
                    i.Scope ?? d.Scope, i.ProductCode ?? d.ProductCode,
                    First(i.AppsAndFeaturesEntries, a => a.UpgradeCode) ?? rootCode,
                    First(i.AppsAndFeaturesEntries, a => a.DisplayVersion) ?? rootDisplay)).ToList());
    }

    sealed class Dto
    {
        public string? PackageIdentifier { get; set; }
        public string? PackageVersion { get; set; }
        public string? Publisher { get; set; }
        public string? InstallerType { get; set; }
        public string? Scope { get; set; }
        public string? ProductCode { get; set; }
        public List<Arp>? AppsAndFeaturesEntries { get; set; }
        public List<Inst>? Installers { get; set; }
    }

    sealed class Inst
    {
        public string? Architecture { get; set; }
        public string? InstallerUrl { get; set; }
        public string? InstallerSha256 { get; set; }
        public string? InstallerType { get; set; }
        public string? Scope { get; set; }
        public string? ProductCode { get; set; }
        public List<Arp>? AppsAndFeaturesEntries { get; set; }
    }

    sealed class Arp
    {
        public string? UpgradeCode { get; set; }
        public string? DisplayVersion { get; set; }
    }
}
