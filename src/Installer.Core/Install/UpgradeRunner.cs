using Installer.Core.Model;
using Installer.Core.Versioning;

namespace Installer.Core.Install;

/// <summary>Wraps an install: removes older rows below the package's UninstallBelow first, and reports leftovers after (never removes then).</summary>
public sealed class UpgradeRunner(
    // Only a version's detect rule (name rule / ProductCode), never a name guess or the marker: a wrong row here gets uninstalled.
    Func<DetectRule?, IReadOnlyList<InstalledApp>> find,
    Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> install,
    Func<PackageEntry, InstalledApp, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> remove,
    Action<PackageEntry, string> note)
{
    // Every version of the same Id: an old version may have been detected by another rule.
    private List<InstalledApp> OldRows(PackageEntry pkg, IReadOnlyList<PackageEntry> catalog) =>
        catalog.Where(p => p.Id == pkg.Id && !ReferenceEquals(p, pkg)).Append(pkg).SelectMany(p => find(p.Detect))
            .Where(a => !a.SystemComponent && !a.PerUser && !a.IsMarker)
            .GroupBy(a => (a.KeyName, a.Is64Bit)).Select(g => g.First()).ToList();

    public async Task<InstallOutcome> RunAsync(PackageEntry pkg, IReadOnlyList<PackageEntry> catalog,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(pkg.UninstallBelow))
            foreach (var row in OldRows(pkg, catalog).Where(r => r.DisplayVersion != null
                && VersionComparer.Compare(r.DisplayVersion, pkg.UninstallBelow) < 0))
            {
                var o = await remove(pkg, row, progress, ct).ConfigureAwait(false);
                if (o.Status is not (InstallStatus.Success or InstallStatus.RebootRequired))
                    return new InstallOutcome(InstallStatus.Failed, o.ExitCode, string.Format(Strings.UpdateUninstallOldFailed, row.DisplayVersion), o.Detail);
            }
        var outcome = await install(pkg, progress, ct).ConfigureAwait(false);
        if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired)
            try
            {
                foreach (var row in OldRows(pkg, catalog).Where(r => r.DisplayVersion != null))
                    switch (VersionComparer.Check(new[] { row }, pkg.Version).Status)
                    {
                        case VersionStatus.Older: note(pkg, string.Format(Strings.UpdateLeftover, row.DisplayVersion)); break;
                        // a wrong stored version shows up here: the vault's version is what clients compare with
                        case VersionStatus.Newer or VersionStatus.Incomparable:
                            note(pkg, string.Format(Strings.UpdateVersionMismatch, row.DisplayVersion, pkg.Version)); break;
                    }
            }
            catch (Exception) { } // a registry read failing after the install must not turn it into a failure
        return outcome;
    }
}
