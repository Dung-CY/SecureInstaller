using Installer.Core.Model;

namespace Installer.Core.Install;

public enum InstallStatus { Success, RebootRequired, Failed, Timeout, Blocked }

public record InstallProgress(int? Percent, string Step);

/// <summary><paramref name="Installed"/>: true once the package shows on the machine (its Uninstall entry, right version);
/// lets an installer that never exits (a dialog left open, the app launched in its place) count as done.</summary>
public record InstallRequest(InstallerType Type, string InstallerPath, string SilentArgs, string? TargetDir, TimeSpan Timeout,
    Func<bool>? Installed = null);

public record InstallOutcome(InstallStatus Status, int? ExitCode, string Message, string? Detail = null)
{
    /// <summary>Said to the user after Message.</summary>
    public string? Note { get; init; }
    /// <summary>For the log only: why a failed MSI failed, from its verbose log.</summary>
    public string? Excerpt { get; init; }
}

public interface IInstallerRunner
{
    Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> progress, CancellationToken ct);
}

public sealed class InstallerRunnerFactory
{
    private readonly Func<InstallerType, IInstallerRunner>? _override;

    public InstallerRunnerFactory() { }

    public InstallerRunnerFactory(Func<InstallerType, IInstallerRunner>? overrideFactory) => _override = overrideFactory;

    public IInstallerRunner For(InstallerType t) => _override?.Invoke(t) ?? t switch
    {
        InstallerType.Msi => new MsiInstaller(),
        InstallerType.Exe => new ExeInstaller(),
        InstallerType.Zip => new ZipInstaller(),
        InstallerType.Script => new ScriptRunner(),
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };
}
