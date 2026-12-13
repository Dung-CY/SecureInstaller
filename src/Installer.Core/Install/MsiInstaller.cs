using System.Text.RegularExpressions;

namespace Installer.Core.Install;

/// <summary>Pure parser for MSI INSTALLMESSAGE_PROGRESS strings ("1: a 2: b 3: c 4: d").</summary>
internal sealed class MsiProgressParser
{
    private static readonly Regex Fields = new(@"(\d+):\s*(-?\d+)", RegexOptions.Compiled);
    private long _total, _position;
    private bool _forward = true;
    private int _last;

    /// <summary>Returns a new percent only when it increased, otherwise null.</summary>
    public int? Handle(string progressMessage)
    {
        if (string.IsNullOrEmpty(progressMessage)) return null;
        var f = new Dictionary<int, long>();
        foreach (Match m in Fields.Matches(progressMessage))
            if (int.TryParse(m.Groups[1].Value, out int k) && long.TryParse(m.Groups[2].Value, out long v) && k is >= 1 and <= 4)
                f[k] = v;
        if (!f.TryGetValue(1, out long type)) return null;
        long b = f.GetValueOrDefault(2), c = f.GetValueOrDefault(3);
        switch (type)
        {
            case 0:
                _total = b;
                _last = 0; // each MSI phase reports from 0 again
                _forward = c == 0;
                _position = _forward ? 0 : _total;
                break;
            case 1:
                return null; // action info: step size only matters for tick accounting
            case 2:
                _position += _forward ? b : -b;
                break;
            case 3:
                _total += b;
                break;
            default:
                return null;
        }
        if (_total <= 0) return null;
        int pct = (int)Math.Clamp(_position * 100 / _total, 0, 100);
        if (pct > _last) { _last = pct; return pct; }
        return null;
    }
}

public sealed class MsiInstaller : IInstallerRunner
{
    internal const string LogNote = ". Log chi tiết: ";
    // The external UI handler is process-global: serialize all MSI installs.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Regex ActionName = new(@"Action \d+:\d+:\d+:\s*([^.]+)\.", RegexOptions.Compiled);

    /// <summary>Verbose MSI logs: %ProgramData%\SecureInstaller\logs\msi. Kept only when the install fails.</summary>
    public static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "logs", "msi");

    /// <summary>Starts msiexec.exe (by full System32 path, never via PATH); the fallback when the in-process API fails.</summary>
    internal Func<InstallRequest, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> RunMsiexec { get; init; } =
        (r, p, c) => new ExeInstaller().RunAsync(r, p, c);

    internal string LogDirectory { get; init; } = LogDir;

    internal Func<string, string, uint> InstallProduct { get; init; } = MsiNative.MsiInstallProductW;

    public async Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        string? log = null;
        try
        {
            Directory.CreateDirectory(LogDirectory);
            log = Path.Combine(LogDirectory, $"{Path.GetFileNameWithoutExtension(req.InstallerPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        }
        catch (Exception) { }

        var outcome = await RunMsiAsync(() =>
        {
            if (log != null) MsiNative.MsiEnableLogW(MsiNative.INSTALLLOGMODE_VERBOSE_ALL, log, MsiNative.INSTALLLOGATTRIBUTES_FLUSHEACHLINE);
            try { return InstallProduct(req.InstallerPath, ("ACTION=INSTALL REBOOT=ReallySuppress " + PropertiesOnly(req.SilentArgs)).Trim()); }
            finally { if (log != null) MsiNative.MsiEnableLogW(0, null, 0); }
        }, req.Timeout, progress, ct).ConfigureAwait(false);

        // 1603 (fatal error) seen on real machines where "msiexec /i x.msi /qn /norestart" succeeds: retry once that way.
        if (outcome.ExitCode == 1603 && !ct.IsCancellationRequested)
        {
            progress.Report(new InstallProgress(null, "Thử lại bằng msiexec"));
            var msiexec = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            var args = $"/i \"{req.InstallerPath}\" /qn /norestart REBOOT=ReallySuppress {PropertiesOnly(req.SilentArgs)}".Trim()
                + (log != null ? $" /L*v+ \"{log}\"" : "");
            outcome = await RunMsiexec(req with { InstallerPath = msiexec, SilentArgs = args }, progress, ct).ConfigureAwait(false);
        }

        if (log == null) return outcome;
        if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired)
        {
            try { File.Delete(log); } catch (Exception) { }
            return outcome;
        }
        return File.Exists(log) ? outcome with { Message = outcome.Message + LogNote + log, Excerpt = MsiLogExcerpt.Read(log) } : outcome;
    }

    private static readonly Regex Token = new(@"(?:""[^""]*""|[^\s""])+", RegexOptions.Compiled);

    /// <summary>
    /// PROPERTY=value pairs only: msiexec switches (/qn, /norestart, /L*v "file") pasted from a working command line are
    /// dropped — the MSI API refuses them (1639) and the UI is already silent.
    /// </summary>
    internal static string PropertiesOnly(string? args)
    {
        var kept = new List<string>();
        var skipNext = false;
        foreach (Match m in Token.Matches(args ?? ""))
        {
            var t = m.Value;
            if (skipNext) { skipNext = false; continue; }
            if (t.StartsWith('/') || t.StartsWith('-'))
            {
                skipNext = Regex.IsMatch(t, @"^[/-](l|log)|^[/-]l[*a-z+!]*$", RegexOptions.IgnoreCase);   // log switch takes a file
                continue;
            }
            kept.Add(t);
        }
        return string.Join(" ", kept);
    }

    /// <summary>Shared MSI machinery: global gate, silent UI, progress parsing, cancel via IDCANCEL, timeout.
    /// <paramref name="nativeCall"/> runs on a dedicated thread while the external UI handler is registered.</summary>
    internal static async Task<InstallOutcome> RunMsiAsync(Func<uint> nativeCall, TimeSpan timeout,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        try { await Gate.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new InstallOutcome(InstallStatus.Failed, null, Errors.ErrorText.Cancelled); }
        try
        {
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            progress.Report(new InstallProgress(null, "Đang khởi động bộ cài"));
            var token = linked.Token;
            // Always wait for the install thread: the caller deletes the workspace afterwards.
            uint code = await Task.Factory.StartNew(() => Install(nativeCall, progress, token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);

            if (code == 1602)
                return timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested
                    ? new InstallOutcome(InstallStatus.Timeout, null, "Quá thời gian cài đặt")
                    : new InstallOutcome(InstallStatus.Failed, 1602, Errors.ErrorText.Cancelled);
            var outcome = ExitCodeMapper.Map((int)code);
            if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired)
                progress.Report(new InstallProgress(100, "Hoàn tất"));
            return outcome;
        }
        catch (Exception ex)
        {
            return new InstallOutcome(InstallStatus.Failed, null, Errors.ErrorText.ForUser(ex), ex.ToString());
        }
        finally { Gate.Release(); }
    }

    private static uint Install(Func<uint> nativeCall, IProgress<InstallProgress> progress, CancellationToken token)
    {
        var parser = new MsiProgressParser();
        MsiNative.ExternalUIHandler handler = (_, msgType, msg) =>
        {
            try
            {
                if (token.IsCancellationRequested) return 2; // IDCANCEL -> MSI rolls back
                uint kind = msgType & 0xFF000000;
                if (kind == MsiNative.MSG_PROGRESS)
                {
                    int? p = parser.Handle(msg);
                    if (p != null) progress.Report(new InstallProgress(p, "Đang cài đặt"));
                }
                else if (kind == MsiNative.MSG_ACTIONSTART)
                {
                    var m = ActionName.Match(msg ?? "");
                    progress.Report(new InstallProgress(null, m.Success ? m.Groups[1].Value.Trim() : "Đang cài đặt"));
                }
            }
            catch { }
            return 0;
        };

        int prevUi = MsiNative.MsiSetInternalUI(MsiNative.INSTALLUILEVEL_NONE, IntPtr.Zero);
        IntPtr prevHandler = MsiNative.MsiSetExternalUI(handler,
            MsiNative.INSTALLLOGMODE_PROGRESS | MsiNative.INSTALLLOGMODE_ACTIONSTART, IntPtr.Zero);
        try
        {
            return nativeCall();
        }
        finally
        {
            MsiNative.MsiRestoreExternalUI(prevHandler, prevHandler == IntPtr.Zero ? 0u : 0xFFFFFFFFu, IntPtr.Zero);
            MsiNative.MsiSetInternalUI(prevUi, IntPtr.Zero);
            GC.KeepAlive(handler); // delegate must outlive the native registration
        }
    }
}
