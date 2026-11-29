using System.Diagnostics;

namespace Installer.Core.Install;

public sealed class ExeInstaller : IInstallerRunner
{
    /// <summary>How long to keep waiting for child processes once the installer itself has exited.</summary>
    public TimeSpan TailWait { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Once the package shows as installed, how long the installer still gets to finish (write its last files, exit).</summary>
    public TimeSpan InstalledGrace { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>How often <see cref="InstallRequest.Installed"/> is asked.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    public const string StillRunning = "Cài đặt thành công (đã thấy phần mềm trên máy, bộ cài vẫn mở)";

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
            // The package seen on the machine since this moment (null = not yet).
            DateTime? seenAt = null;
            bool InstalledLongEnough()
            {
                bool now;
                try { now = req.Installed?.Invoke() == true; } catch { now = false; }
                if (!now) { seenAt = null; return false; }
                seenAt ??= DateTime.UtcNow;
                return DateTime.UtcNow - seenAt >= InstalledGrace;
            }
            InstallOutcome Detected()
            {
                // The installer (or the app it became) is left running: killing it could undo the end of the install.
                progress.Report(new InstallProgress(100, "Hoàn tất"));
                return new InstallOutcome(InstallStatus.Success, 0, StillRunning);
            }
            try
            {
                while (true)
                {
                    using var tick = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                    tick.CancelAfter(Poll);
                    try { await proc.WaitForExitAsync(tick.Token).ConfigureAwait(false); break; }
                    catch (OperationCanceledException) when (!linked.IsCancellationRequested) { }
                    if (InstalledLongEnough()) return Detected();
                }
            }
            catch (OperationCanceledException)
            {
                // Time is up but the package is on the machine: done, not a failure.
                if (!ct.IsCancellationRequested && seenAt != null) return Detected();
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
                    while (job.ActiveProcesses > 0 && DateTime.UtcNow < until && !InstalledLongEnough()) await Task.Delay(500, linked.Token).ConfigureAwait(false);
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
