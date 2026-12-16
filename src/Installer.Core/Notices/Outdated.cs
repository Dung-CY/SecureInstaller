using Installer.Core.Model;
using Installer.Core.Updates;
using Installer.Core.Versioning;

namespace Installer.Core.Notices;

public static class Outdated
{
    /// <summary>Same rule as the main list: newest version of each visible package whose installed copy is older.</summary>
    public static List<(string Name, string Version)> List(IEnumerable<PackageEntry> packages, Func<PackageEntry, IReadOnlyList<InstalledApp>> find) =>
        packages.Where(p => !p.Hidden)
            .GroupBy(p => p.Id)
            .Select(g => g.Aggregate((a, b) => VersionComparer.Compare(b.Version, a.Version) > 0 ? b : a))
            .Where(p => UpdateSources.Effective(p, VersionComparer.Check(find(p), p.Version).Status) == VersionStatus.Older)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => (p.Name, p.Version)).ToList();
}
