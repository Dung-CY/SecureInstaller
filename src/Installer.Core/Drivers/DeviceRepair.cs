using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Scanning;

namespace Installer.Core.Drivers;

/// <summary>The changes a repair makes on Windows; every method throws when Windows refuses. Tests use a fake.</summary>
public interface IDeviceRepairPlatform
{
    /// <summary>Spooler or stisvc only: puts a disabled start type back to Windows' default, starts it and waits until it runs.</summary>
    Task StartServiceAsync(string name, CancellationToken ct);
    /// <summary>Stops and starts it; once the stop was sent the start is always tried, cancelled or not.</summary>
    Task RestartServiceAsync(string name, CancellationToken ct);
    void EnableDevice(string deviceId);
    /// <summary>Disables, enables and re-enumerates in one call: a device is never left disabled because the caller gave up.</summary>
    void RestartDevice(string deviceId);
    void SetOnline(string printer);
    void Resume(string printer);
    void DeleteJob(string printer, uint jobId);
}

public sealed record RepairStep(string Text, string Outcome, bool Ok);

/// <summary>After: the state read at the end; null when it could not be read, the device was gone or the repair was cancelled.
/// Advice: a step tells the user what to do (paper, disk, cable); never Fixed then, and nothing for the admin when After is Healthy.
/// Found: the problems the repair itself saw at its start; null when it could not read them (all).</summary>
public sealed record RepairResult(IReadOnlyList<RepairStep> Steps, bool Fixed, DeviceState? After, bool Cancelled = false, bool Advice = false,
    IReadOnlyList<DeviceProblem>? Found = null);

/// <summary>The vault driver of the device and what its log entry needs; only DeviceRepair may install it over a device that already has one.</summary>
public sealed record DriverReinstall(DriverInstaller Installer, PackageEntry Package, DriverInfo Driver, string User, HardwareInfo Hardware, string? Unit);

/// <summary>Repairs one USB printer/scanner: only the problems a fresh read still shows, one step each, then reads again. One repair at a time.</summary>
public sealed class DeviceRepair(IDeviceRepairPlatform platform, DeviceHealth health)
{
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(3);
    const int Polls = 6;
    static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(1);
    static readonly TimeSpan DriverTimeout = TimeSpan.FromMinutes(10);

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    internal TimeSpan StepTimeout { get; init; } = TimeSpan.FromSeconds(90);
    internal TimeSpan NoteTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Runs on the thread pool, callable from the UI thread; never throws. confirmDeleteJobs (the number of jobs; null = nobody to ask, so
    /// nothing is deleted) and progress are called on a pool thread. driver: null when the vault has none.
    /// Cancelling stops before the next step; a step already sent to Windows is first left to finish (at most its timeout).</summary>
    public Task<RepairResult> RepairAsync(DeviceState state, DriverReinstall? driver, Func<int, Task<bool>>? confirmDeleteJobs,
        IProgress<InstallProgress>? progress, CancellationToken ct) => Task.Run(async () =>
    {
        var run = new Run(this, progress, ct);
        try { return await RepairAsync(run, state.Id, driver, confirmDeleteJobs).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new RepairResult(run.Steps, false, null, true, run.Advice, run.Found); }
        catch (Exception ex)
        {
            run.Steps.Add(new(Strings.RepairRead, ErrorText.ForUser(ex), false));
            return new RepairResult(run.Steps, false, null, false, run.Advice, run.Found);
        }
    });

    async Task<RepairResult> RepairAsync(Run run, string id, DriverReinstall? driver, Func<int, Task<bool>>? confirm)
    {
        // The page may be minutes old: what is fine by now is not touched.
        var (read, state, at) = await ReadAsync(id, null, run.Ct).ConfigureAwait(false);
        run.Found = state is { Complete: false, Problems.Count: 0 } ? null : state?.Problems;
        if (state is null || state.Problems.Count == 0) return End(run, read, state);

        if (Has(state, ProblemKind.ServiceStopped) && await StartServiceAsync(run, state).ConfigureAwait(false))
        {
            // The queue could not be read while the service was down.
            (read, state, at) = await SettleAsync(id, null, s => !Has(s, ProblemKind.ServiceStopped) && s.Complete, run.Ct).ConfigureAwait(false);
            if (state is null) return End(run, read, state);
            run.Found = run.Found!.UnionBy(state.Problems, p => (p.Kind, p.Code)).ToList();
        }
        var current = state;
        await FixDeviceAsync(run, current).ConfigureAwait(false);

        DateTimeOffset? printErrorsSince = null;
        var spoolerRestarted = false;
        async Task<bool> Spooler()
        {
            var before = health.Now;
            if (!await RestartSpoolerAsync(run).ConfigureAwait(false)) return false;
            printErrorsSince = before;
            return spoolerRestarted = true;
        }

        bool? installed = null;
        if (Has(current, ProblemKind.NoDriver))
        {
            if (driver != null) installed = await ReinstallAsync(run, driver, current).ConfigureAwait(false);
            else run.Steps.Add(new(Strings.RepairDriver, Strings.RepairNoVaultDriver, false));
        }
        else if (Has(current, ProblemKind.DeviceError) && driver != null)
        {
            (_, state, _) = await SettleAsync(id, null, s => !Has(s, ProblemKind.DeviceError), run.Ct).ConfigureAwait(false);
            if (state != null && Has(state, ProblemKind.DeviceError)) installed = await ReinstallAsync(run, driver, state).ConfigureAwait(false);
        }

        if (current.Queue is { StuckJobs.Count: > 0 } q && await DeleteJobsAsync(run, current, q, confirm).ConfigureAwait(false) is { } left)
        {
            printErrorsSince = health.Now;      // Windows may log the deleted documents as failed
            if (left) await Spooler().ConfigureAwait(false);
        }

        if (current.Problems.FirstOrDefault(p => p.Kind == ProblemKind.PrintError) is { } print)
        {
            // Paper and disk: nothing Windows can do. A cable that was pulled can leave the spooler waiting.
            var ok = print.Advice is Strings.AdvicePaper or Strings.AdviceDisk ? false : spoolerRestarted || await Spooler().ConfigureAwait(false);
            if (print.Advice is { } advice)
            {
                run.Steps.Add(new(print.Text, advice, ok));
                run.Advice = true;
                printErrorsSince ??= health.Now;    // the user has been told: only a new error brings the row back
            }
            else
            {
                if (NeedsDriver(print))
                {
                    if (driver != null) installed ??= await ReinstallAsync(run, driver, current).ConfigureAwait(false);
                    else if (!run.Steps.Any(s => s.Text == Strings.RepairDriver)) run.Steps.Add(new(Strings.RepairDriver, Strings.RepairNoVaultDriver, false));
                    ok &= installed == true;
                }
                if (!ok) printErrorsSince = null;   // not dealt with: the old error still counts
            }
        }

        (read, state, at) = run.Steps.Any(s => s.Ok)
            ? await SettleAsync(id, printErrorsSince, s => s.Healthy, run.Ct).ConfigureAwait(false)
            : await ReadAsync(id, printErrorsSince, run.Ct).ConfigureAwait(false);
        if (state?.Healthy == true) health.Repaired(id, at);
        return End(run, read, state);
    }

    /// <summary>One try to get a device ready for a second driver install (DriverInstaller): services, device, spooler; never print jobs.
    /// False when the device is not there or cannot be read.</summary>
    internal Task<bool> PrepareRetryAsync(string deviceId, IProgress<InstallProgress>? progress, CancellationToken ct) => Task.Run(async () =>
    {
        if (Find(await ReadAllAsync(null, null, ct).ConfigureAwait(false), deviceId) is not { } state) return false;
        var run = new Run(this, progress, ct);
        if (Has(state, ProblemKind.ServiceStopped)) await StartServiceAsync(run, state).ConfigureAwait(false);
        await FixDeviceAsync(run, state).ConfigureAwait(false);
        if (Has(state, ProblemKind.NoDriver)) await RestartDeviceAsync(run, state, Strings.ProblemNoDriver).ConfigureAwait(false);
        if (state.Device.Kind == DeviceKind.Printer) await RestartSpoolerAsync(run).ConfigureAwait(false);
        await Delay(Settle, ct).ConfigureAwait(false);
        return true;
    }, ct);

    /// <summary>A driver was installed: print errors from before it no longer count. Never throws, gives up after NoteTimeout.</summary>
    internal async Task NoteInstalledAsync(string deviceId)
    {
        var at = health.Now;
        try
        {
            if (Find(await Task.Run(health.Read).WaitAsync(NoteTimeout).ConfigureAwait(false), deviceId) is { } s) health.Repaired(s.Id, at);
        }
        catch (Exception) { }
    }

    static DeviceState? Find(List<DeviceState>? all, string deviceId) => all?.FirstOrDefault(s => s.DeviceIds.Contains(deviceId, StringComparer.OrdinalIgnoreCase));

    static bool Has(DeviceState s, ProblemKind kind) => s.Problems.Any(p => p.Kind == kind);

    /// <summary>Errors that name the driver: no driver or print processor, its files missing, damaged or unknown to Windows.</summary>
    static bool NeedsDriver(DeviceProblem p) => p.NamesDriver || p.Code is 0x2 or 0x57 or 0x7E or 0x7F or 0xC1 or 0x705 or 0x706;

    // ---- steps

    static string ServiceOf(DeviceState s) => s.Device.Kind == DeviceKind.Printer ? DeviceHealth.Spooler : DeviceHealth.ScanService;

    Task<bool> StartServiceAsync(Run run, DeviceState s) => run.Step(new DeviceProblem(ProblemKind.ServiceStopped, s.Device.Kind).Text, Strings.RepairSwitchedOn,
        ct => platform.StartServiceAsync(ServiceOf(s), ct));

    async Task FixDeviceAsync(Run run, DeviceState s)
    {
        var id = s.Device.DeviceId;
        if (Has(s, ProblemKind.Disabled)) await run.Step(Strings.ProblemDisabled, Strings.RepairSwitchedOn, () => platform.EnableDevice(id)).ConfigureAwait(false);
        if (s.Problems.FirstOrDefault(p => p.Kind == ProblemKind.DeviceError) is { } error) await RestartDeviceAsync(run, s, error.Text).ConfigureAwait(false);
        if (s.Queue is not { } q) return;
        if (q.Offline) await run.Step(Strings.ProblemOffline, Strings.RepairOnline, () => platform.SetOnline(q.Name)).ConfigureAwait(false);
        if (q.Paused) await run.Step(Strings.ProblemPaused, Strings.RepairResumed, () => platform.Resume(q.Name)).ConfigureAwait(false);
    }

    Task<bool> RestartDeviceAsync(Run run, DeviceState s, string text) =>
        run.Step(text, Strings.RepairDeviceRestarted, () => platform.RestartDevice(s.Device.DeviceId));

    /// <summary>Null: nothing was deleted. True: Windows took the delete but still lists the jobs, only a spooler restart drops them.</summary>
    async Task<bool?> DeleteJobsAsync(Run run, DeviceState s, PrinterQueue q, Func<int, Task<bool>>? confirm)
    {
        var text = string.Format(Strings.ProblemJobs, q.StuckJobs.Count);
        var yes = false;
        try { yes = confirm != null && await confirm(q.StuckJobs.Count).WaitAsync(run.Ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        if (!yes)
        {
            run.Steps.Add(new(text, Strings.RepairJobsKept, false));
            return null;
        }
        // Only what the user agreed to and what is still stuck after the question.
        async Task<List<uint>> Still() => ((await ReadAsync(s.Id, null, run.Ct).ConfigureAwait(false)).State?.Queue?.StuckJobs ?? Array.Empty<uint>()).Intersect(q.StuckJobs).ToList();
        var ids = await Still().ConfigureAwait(false);
        if (ids.Count == 0)
        {
            run.Steps.Add(new(text, Strings.RepairJobsGone, true));
            return null;
        }
        if (!await run.Step(text, Strings.RepairJobsDeleted, () => { foreach (var id in ids) platform.DeleteJob(q.Name, id); }).ConfigureAwait(false)) return null;
        run.Deleted = (q.Name, ids);
        await Delay(Poll, run.Ct).ConfigureAwait(false);
        return (await Still().ConfigureAwait(false)).Count > 0;
    }

    /// <summary>Refused while any printer is printing: its document would stop halfway. The jobs the user had deleted do not count.</summary>
    Task<bool> RestartSpoolerAsync(Run run) => run.Step(Strings.RepairSpooler, Strings.RepairSpoolerDone, ct => health.AnyPrinting(run.Deleted) switch
    {
        true => throw new UserMessageException(Strings.RepairSpoolerBusy),
        null => throw new UserMessageException(Strings.RepairSpoolerUnknown),
        _ => platform.RestartServiceAsync(DeviceHealth.Spooler, ct),
    }, Strings.RepairSpoolerTimeout);

    Task<bool> ReinstallAsync(Run run, DriverReinstall d, DeviceState s) => run.Step(Strings.RepairDriver, async ct =>
    {
        var o = await d.Installer.ReinstallAsync(d, s.Device, s.DeviceIds, run.Progress ?? new Progress<InstallProgress>(), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();      // the installer turns a cancel into an outcome
        return o.Status switch
        {
            InstallStatus.Success => Strings.RepairDriverDone,
            InstallStatus.RebootRequired => Strings.RepairDriverReboot,
            _ => throw new UserMessageException(o.Message),
        };
    }, DriverTimeout);

    // ---- reading

    async Task<List<DeviceState>?> ReadAllAsync(string? id, DateTimeOffset? since, CancellationToken ct)
    {
        try { return await Task.Run(() => health.Read(id, since), ct).WaitAsync(ReadTimeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
    }

    /// <summary>At: just before the read, so an error logged meanwhile is not taken for repaired.</summary>
    async Task<(bool Read, DeviceState? State, DateTimeOffset At)> ReadAsync(string id, DateTimeOffset? since, CancellationToken ct)
    {
        var at = health.Now;
        var all = await ReadAllAsync(id, since, ct).ConfigureAwait(false);
        return (all != null, all?.FirstOrDefault(s => s.Id == id), at);
    }

    /// <summary>Devices and queues come back a few seconds after a change: reads until done says so, at most Polls times.</summary>
    async Task<(bool Read, DeviceState? State, DateTimeOffset At)> SettleAsync(string id, DateTimeOffset? since, Func<DeviceState, bool> done, CancellationToken ct)
    {
        await Delay(Settle, ct).ConfigureAwait(false);
        for (var i = 1; ; i++)
        {
            var r = await ReadAsync(id, since, ct).ConfigureAwait(false);
            if (r.State != null && done(r.State) || i >= Polls) return r;
            await Delay(Poll, ct).ConfigureAwait(false);
        }
    }

    /// <summary>What is still wrong goes under the steps; "fixed" only when the last read was complete and clean and nothing is left to the user.</summary>
    static RepairResult End(Run run, bool read, DeviceState? state)
    {
        if (state is null) run.Steps.Add(new(Strings.RepairRead, read ? Strings.RepairDeviceGone : Strings.RepairUnreadable, false));
        else if (state.Problems.Count == 0 && !state.Complete) run.Steps.Add(new(Strings.RepairRead, Strings.RepairUnreadable, false));
        else foreach (var p in state.Problems.Where(p => !run.Steps.Any(s => !s.Ok && s.Text == p.Text))) run.Steps.Add(new(p.Text, Strings.RepairNotFixed, false));
        return new(run.Steps, state?.Healthy == true && !run.Advice, state, false, run.Advice, run.Found);
    }

    /// <summary>The steps of one repair; a failing step is written down and the next one goes on, only a cancel gets out.</summary>
    sealed class Run(DeviceRepair r, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        public List<RepairStep> Steps { get; } = new();
        public bool Advice;
        public IReadOnlyList<DeviceProblem>? Found;
        /// <summary>The jobs Windows took the delete for; a driver that hangs may keep them listed as printing.</summary>
        public (string Queue, IReadOnlyList<uint> Ids)? Deleted;
        public IProgress<InstallProgress>? Progress => progress;
        public CancellationToken Ct => ct;

        public Task<bool> Step(string text, string done, Action change) => Step(text, _ => { change(); return Task.FromResult(done); }, r.StepTimeout);
        public Task<bool> Step(string text, string done, Func<CancellationToken, Task> change, string late = Strings.RepairTimeout) =>
            Step(text, async c => { await change(c).ConfigureAwait(false); return done; }, r.StepTimeout, late);

        /// <summary>late: the outcome when Windows took too long.</summary>
        public async Task<bool> Step(string text, Func<CancellationToken, Task<string>> change, TimeSpan timeout, string late = Strings.RepairTimeout)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallProgress(null, text));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                // Twice the time before giving up on a call that ignores the token: Windows may still finish it.
                Steps.Add(new(text, await Task.Run(() => change(limit.Token)).WaitAsync(timeout * 2).ConfigureAwait(false), true));
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Steps.Add(new(text, Strings.RepairCancelled, false));
                throw;
            }
            catch (Exception ex)
            {
                Steps.Add(new(text, ex is TimeoutException or OperationCanceledException ? late : ErrorText.ForUser(ex), false));
                return false;
            }
        }
    }
}
