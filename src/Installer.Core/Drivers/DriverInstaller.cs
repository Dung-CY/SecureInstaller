using System.Diagnostics;
using System.Runtime.InteropServices;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Scanning;

namespace Installer.Core.Drivers;

/// <summary>What the driver install touches on Windows; tests use a fake.</summary>
public interface IDriverPlatform
{
    /// <summary>pnputil /add-driver "&lt;inf&gt;" /install; returns its exit code.</summary>
    Task<int> AddDriverAsync(string infPath, CancellationToken ct);
    /// <summary>ConfigManagerErrorCode of the device (28 = no driver); -1 when it cannot be read.</summary>
    int ErrorCode(string deviceId);
    IReadOnlyList<(string Name, string Port)> Printers();
    bool SetDefault(string printer, string port);
    /// <summary>Installs the INF for the devices with this hardware id even when they already have the driver (pnputil leaves those
    /// alone). Returns 0 or the Windows error.</summary>
    int ForceDriver(string infPath, string hardwareId, out bool reboot);
}

public sealed class WindowsDriverPlatform(IWmi wmi) : IDriverPlatform
{
    public async Task<int> AddDriverAsync(string infPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe")) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("/add-driver");
        psi.ArgumentList.Add(infPath);
        psi.ArgumentList.Add("/install");
        using var p = Process.Start(psi)!;
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return p.ExitCode;
    }

    public int ErrorCode(string deviceId)
    {
        try
        {
            var id = deviceId.Replace(@"\", @"\\").Replace("'", @"\'");
            var row = wmi.Query($"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID = '{id}'").FirstOrDefault();
            return row != null && int.TryParse(row["ConfigManagerErrorCode"]?.ToString(), out var c) ? c : -1;
        }
        catch (Exception) { return -1; }
    }

    public IReadOnlyList<(string Name, string Port)> Printers() =>
        wmi.Query("SELECT Name, PortName FROM Win32_Printer")
            .Select(r => (r["Name"]?.ToString() ?? "", r.TryGetValue("PortName", out var port) ? port?.ToString() ?? "" : ""))
            .Where(x => x.Item1.Length > 0).ToList();

    public bool SetDefault(string printer, string port) => DefaultPrinter.Set(printer, port);

    public int ForceDriver(string infPath, string hardwareId, out bool reboot) =>
        UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, hardwareId, infPath, 0x1 /* INSTALLFLAG_FORCE */ | 0x4 /* INSTALLFLAG_NONINTERACTIVE */, out reboot)
            ? 0 : Marshal.GetLastWin32Error();

    [DllImport("newdev.dll", EntryPoint = "UpdateDriverForPlugAndPlayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parent, string hardwareId, string fullInfPath, uint flags, out bool rebootRequired);
}

/// <summary>Installs a vault driver for one USB device: every top-level INF of the package (main INF last) through pnputil,
/// waits for the device to take it, then makes the print queue that appeared on a USB port the default printer.
/// repair: when given, a failed install gets one repair of the device and one more try.</summary>
public sealed class DriverInstaller(IRepositorySource repo, IDriverPlatform platform, Func<TempWorkspace> workspace, DeviceRepair? repair = null)
{
    public const string NoNewQueue = "Không thấy hàng in USB mới: không đặt máy in mặc định";
    /// <summary>Log note: the scan app linked to the driver is hidden or not open to this account, so the client cannot queue it.</summary>
    public const string ScanAppUnseen = "Không cài kèm phần mềm scan {0}: phần mềm đã bị xóa khỏi kho hoặc tài khoản này không thấy nó";
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);
    /// <summary>The spooler may add the queue a moment after the device took the driver.</summary>
    public static readonly TimeSpan QueueWait = TimeSpan.FromSeconds(10);

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public Task<InstallOutcome> InstallAsync(PackageEntry pkg, DriverInfo drv, UsbDevice device, string user, HardwareInfo hw, string? unit,
        IProgress<InstallProgress> progress, CancellationToken ct) => InstallAsync(pkg, drv, device, user, hw, unit, progress, reinstall: false, ct);

    /// <summary>Over a device that already has its driver: only DeviceRepair may ask for this (it already repaired, so no repair in here).</summary>
    internal Task<InstallOutcome> ReinstallAsync(DriverReinstall d, UsbDevice device, IProgress<InstallProgress> progress, CancellationToken ct) =>
        InstallAsync(d.Package, d.Driver, device, d.User, d.Hardware, d.Unit, progress, reinstall: true, ct);

    async Task<InstallOutcome> InstallAsync(PackageEntry pkg, DriverInfo drv, UsbDevice device, string user, HardwareInfo hw, string? unit,
        IProgress<InstallProgress> progress, bool reinstall, CancellationToken ct)
    {
        InstallOutcome outcome;
        TempWorkspace? ws = null;
        try
        {
            ws = workspace();
            outcome = await RunAsync(pkg, drv, device, ws, progress, reinstall, ct).ConfigureAwait(false);
            if (repair != null && !reinstall && outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired) repair.NoteInstalled(device.DeviceId);
        }
        catch (OperationCanceledException) { outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.Cancelled); }
        catch (Exception ex) { outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.ForUser(ex), ex.Message); }
        finally { try { ws?.Dispose(); } catch { } }

        var unseen = outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired && drv.ScanAppId is { } app
            && !repo.Catalog.Packages.Any(p => p.Id == app) ? string.Format(ScanAppUnseen, app) : null;
        var note = string.Join("; ", new[] { outcome.Message, outcome.Detail, unseen, ws is { Deleted: false } ? "Không xóa được thư mục tạm" : null }
            .Where(s => !string.IsNullOrEmpty(s)));
        try
        {
            repo.WriteLog(new LogEntry(DateTimeOffset.Now, user, hw.Hostname, hw.BiosSerial, DriverReports.InstallAction,
                pkg.Id, pkg.Version, outcome.Status.ToString(), outcome.ExitCode, DriverReports.Detail(device, unit, note.Length > 0 ? note : null)));
        }
        catch { }
        return outcome;
    }

    async Task<InstallOutcome> RunAsync(PackageEntry pkg, DriverInfo drv, UsbDevice device, TempWorkspace ws, IProgress<InstallProgress> progress,
        bool reinstall, CancellationToken ct)
    {
        var code = platform.ErrorCode(device.DeviceId);
        // A device that already works (code 0) is never touched, except by a repair.
        if (code == 0 && !reinstall) return new InstallOutcome(InstallStatus.Failed, null, Strings.DriverNoDevice);
        var corrupt = new InstallOutcome(InstallStatus.Failed, null, Strings.PackageCorrupt);
        if (!await InstallService.ExtractAsync(repo, pkg, ws, progress, ct).ConfigureAwait(false)) return corrupt;
        // Only the top-level INFs: those are the ones DriverCheck validated when the driver entered the vault.
        var dir = Path.Combine(ws.Path, "pkg", "installer");
        var infs = Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.inf")
                .OrderBy(f => Path.GetFileName(f).Equals(pkg.InstallerFile, StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        if (infs.Count == 0) return corrupt;

        List<(string Name, string Port)>? before = null;
        if (device.Kind == DeviceKind.Printer)
            try { before = platform.Printers().ToList(); } catch (Exception) { }

        var reboot = false;
        // Null: the device has the driver.
        async Task<InstallOutcome?> AddAsync()
        {
            progress.Report(new InstallProgress(null, "Đang cài driver"));
            foreach (var inf in infs)
            {
                var exit = await platform.AddDriverAsync(inf, ct).ConfigureAwait(false);
                if (exit == 3010) reboot = true;
                // 259: staged but no device updated by this INF; the ErrorCode poll below decides.
                else if (exit is not (0 or 259))
                    return new InstallOutcome(InstallStatus.Failed, exit, Strings.DriverInstallFailed, $"pnputil {Path.GetFileName(inf)}: mã thoát {exit}");
            }
            return null;
        }

        async Task<InstallOutcome?> TakenAsync()
        {
            progress.Report(new InstallProgress(null, "Đang chờ thiết bị nhận driver"));
            // -1 = unreadable or unplugged: not taken either.
            for (var waited = TimeSpan.Zero; platform.ErrorCode(device.DeviceId) is 28 or -1; waited += Poll)
            {
                if (waited >= MaxWait) return new InstallOutcome(InstallStatus.Failed, null, Strings.DriverNotTaken);
                await Delay(Poll, ct).ConfigureAwait(false);
            }
            return null;
        }

        if (reinstall && code != 28)
        {
            if (await AddAsync().ConfigureAwait(false) is { } refused) return refused;
            // pnputil skips a device that already has this driver, so it is installed over by force, for the ids the driver names.
            var ids = device.HardwareIds.Concat(device.CompatibleIds)
                .Where(i => !DriverMatcher.IsClassId(i) && drv.HardwareIds.Contains(i, StringComparer.OrdinalIgnoreCase)).ToList();
            var (done, error) = (false, 0);
            foreach (var inf in infs)
                foreach (var id in ids)
                {
                    ct.ThrowIfCancellationRequested();
                    error = platform.ForceDriver(inf, id, out var restart);
                    reboot |= restart;
                    if (error != 0) continue;
                    done = true;
                    break;
                }
            if (!done) return new InstallOutcome(InstallStatus.Failed, null, Strings.DriverInstallFailed, $"cài đè: mã 0x{error:X}");
            // The queue and the default printer stay as they were.
            return await TakenAsync().ConfigureAwait(false) ?? new InstallOutcome(reboot ? InstallStatus.RebootRequired : InstallStatus.Success, reboot ? 3010 : 0, "");
        }

        var failed = await AddAsync().ConfigureAwait(false) ?? await TakenAsync().ConfigureAwait(false);
        var retried = false;
        if (failed != null && repair != null && !reinstall && await repair.PrepareRetryAsync(device.DeviceId, progress, ct).ConfigureAwait(false))
        {
            retried = true;
            // The repair alone may have brought the driver in: then nothing is installed over it.
            failed = platform.ErrorCode(device.DeviceId) == 0 ? null : await AddAsync().ConfigureAwait(false) ?? await TakenAsync().ConfigureAwait(false);
        }
        if (failed != null) return retried ? failed with { Detail = failed.Detail is null ? Strings.DriverRetried : $"{Strings.DriverRetried}; {failed.Detail}" } : failed;

        string? note = null;
        if (device.Kind == DeviceKind.Printer)
        {
            (string Name, string Port)? queue = null;
            for (var waited = TimeSpan.Zero; before != null; waited += Poll)
            {
                try
                {
                    queue = platform.Printers().FirstOrDefault(q => q.Port.StartsWith("USB", StringComparison.OrdinalIgnoreCase)
                        && !before.Any(b => b.Name.Equals(q.Name, StringComparison.OrdinalIgnoreCase)));
                }
                catch (Exception) { }
                if (queue is { Name.Length: > 0 } || waited >= QueueWait) break;
                await Delay(Poll, ct).ConfigureAwait(false);
            }
            if (queue is not { Name.Length: > 0 } q2) note = NoNewQueue;
            else
            {
                bool set;
                try { set = platform.SetDefault(q2.Name, q2.Port); } catch (Exception) { set = false; }
                note = set ? $"Đã đặt máy in mặc định: {q2.Name}" : $"Không đặt được máy in mặc định {q2.Name} (không thấy người dùng Windows đang đăng nhập)";
            }
        }
        return new InstallOutcome(reboot ? InstallStatus.RebootRequired : InstallStatus.Success, reboot ? 3010 : 0, note ?? "", retried ? Strings.DriverRetried : null);
    }
}
