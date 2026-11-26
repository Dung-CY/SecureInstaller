using System.Diagnostics;

namespace Installer.Core.Install;

public sealed class ExeInstaller : IInstallerRunner
{
    /// <summary>How long to keep waiting for child processes once the installer itself has exited.</summary>
    public TimeSpan TailWait { get; init; } = TimeSpan.FromMinutes(5);

    public async Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (req.Timeout <= TimeSpan.Zero)
            return new InstallOutcome(InstallStatus.Failed, null, "Lỗi cài đặt (thời gian chờ không hợp lệ)");
        progress.Report(new InstallProgress(null, "Đang khởi động bộ cài"));
        var psi = new ProcessStartInfo(req.InstallerPath)
        {
            Arguments = req.SilentArgs ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(req.InstallerPath)) ?? "",
        };
        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex) { return new InstallOutcome(InstallStatus.Failed, null, Errors.ErrorText.ForUser(ex), ex.ToString()); }
        if (proc == null) return new InstallOutcome(InstallStatus.Failed, null, "Không khởi động được bộ cài");

        using (proc)
        using (var job = ProcessJob.TryAttach(proc))
        {
            progress.Report(new InstallProgress(null, "Đang cài đặt"));
            using var timeoutCts = new CancellationTokenSource(req.Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                job?.Terminate();
                try
                {
                    using var killWait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await proc.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
                }
                catch { }
                return timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested
                    ? new InstallOutcome(InstallStatus.Timeout, null, "Quá thời gian cài đặt")
                    : new InstallOutcome(InstallStatus.Failed, null, Errors.ErrorText.Cancelled);
            }
            // A bootstrapper may exit at once and leave a child doing the install: wait for the whole tree, because the
            // workspace holding the installer is deleted as soon as this returns. A child still running when the time
            // is up, or after TailWait (an app or updater the installer launched at the end), is left alone and the main
            // exit code stands.
            if (job != null)
                try
                {
                    var until = DateTime.UtcNow + TailWait;
                    while (job.ActiveProcesses > 0 && DateTime.UtcNow < until) await Task.Delay(500, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (OperationCanceledException) { job.Terminate(); return new InstallOutcome(InstallStatus.Failed, null, Errors.ErrorText.Cancelled); }
            var outcome = ExitCodeMapper.Map(proc.ExitCode);
            if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired)
                progress.Report(new InstallProgress(100, "Hoàn tất"));
            return outcome;
        }
    }
}
