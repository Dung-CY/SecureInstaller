using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Platform;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App.ViewModels;

/// <summary>The card before the login, server mode only: the first run copies the program to Program Files and hands over to it; the
/// installed program finishes a pending update or takes a newer signed release. Everything slow runs off the UI thread.</summary>
public sealed partial class StartupViewModel : ObservableObject
{
    private readonly string _exeDir;
    private readonly string[] _args;
    private readonly ServerConfig _cfg;
    private readonly UpdateHost _host;
    private readonly Func<ServerConfig, ServerClient> _connect;
    private readonly Action _exit;
    private readonly Action<Func<ServerConfig, ServerClient>> _login;
    private readonly string? _stateDir, _desktopDir, _startMenuDir;
    private readonly TimeSpan _checkWait;
    /// <summary>Waits between download retries (tests shorten them).</summary>
    internal Func<int, TimeSpan>? Backoff { get; set; }
    /// <summary>The one connection attempt of this start, shared by the update check and the login screen.</summary>
    private Task<ServerClient>? _connecting;

    private StartupViewModel(string exeDir, string[] args, ServerConfig cfg, UpdateHost host, Func<ServerConfig, ServerClient> connect, Action exit,
        Action<Func<ServerConfig, ServerClient>> login, string? stateDir, TimeSpan checkWait, string? desktopDir, string? startMenuDir)
    {
        (_exeDir, _args, _cfg, _host, _connect, _exit, _login) = (exeDir, args, cfg, host, connect, exit, login);
        (_stateDir, _checkWait, _desktopDir, _startMenuDir) = (stateDir, checkWait, desktopDir, startMenuDir);
    }

    /// <summary>Null in folder mode and with a broken server.json: the login screen opens as before.</summary>
    /// <param name="exit">Another copy of the program takes over: close this one.</param>
    /// <param name="login">Go on to the login, connecting to the server with the given function.</param>
    /// <param name="checkWait">The longest wait for the server before the login opens. Default 12 s: one dead address (5 s) and a slow answer of the next.</param>
    public static StartupViewModel? For(string exeDir, string[] args, UpdateHost host, Func<ServerConfig, ServerClient> connect, Action exit,
        Action<Func<ServerConfig, ServerClient>> login, string? stateDir = null, TimeSpan? checkWait = null, string? desktopDir = null, string? startMenuDir = null) =>
        ServerConfig.TryLoad(exeDir) is { IsUsable: true } cfg
            ? new(exeDir, args, cfg, host, connect, exit, login, stateDir, checkWait ?? TimeSpan.FromSeconds(12), desktopDir, startMenuDir) : null;

    [ObservableProperty] private string _title = "SecureInstaller";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private double _percent;
    /// <summary>Nothing to measure yet: the bar only moves.</summary>
    [ObservableProperty] private bool _isWaiting = true;
    [ObservableProperty] private bool _isFailed;

    private void Show(string title, string? note = null, bool waiting = false) =>
        (Title, Note, Percent, IsWaiting, IsFailed) = (title, note, 0, waiting, false);

    /// <param name="text">A failure text "title: what happened. what to do".</param>
    private void Fail(string text, string reason)
    {
        text = string.Format(text, reason.TrimEnd('.'));
        var colon = text.IndexOf(": ", StringComparison.Ordinal);
        (Title, Note, IsFailed) = (text[..colon], text[(colon + 2)..], true);
    }

    [RelayCommand] private Task RetryAsync() => RunAsync(manual: true);

    /// <summary>"Dùng bản hiện tại". The card may have been open for long: a failed connection attempt is not reused.</summary>
    [RelayCommand]
    private void UseCurrent()
    {
        if (_connecting is { IsFaulted: true }) _connecting = null;
        Login();
    }

    private void Login() => _login(c => Interlocked.Exchange(ref _connecting, null)?.GetAwaiter().GetResult() ?? _connect(c));

    /// <param name="manual">"Thử lại": also starts a staged update whose automatic attempts are used up.</param>
    internal async Task RunAsync(bool manual = false)
    {
        var installed = ClientInstall.IsInstalledCopy(_exeDir, _host.InstallDir);
        var login = false;
        try { login = await (installed ? UpdateAsync(manual) : InstallAsync()); }
        catch (Exception ex)
        {
            _host.Log?.Invoke(ex);
            Fail(installed ? Strings.UpdateFailed : Strings.InstallFailed, ex is PackageCorruptException ? Strings.UpdateBadPackage : ErrorText.ForUser(ex));
        }
        if (!login) return;
        try { Login(); }   // an error of the login screen is not an update failure: it goes to the app's error box
        catch { Show("SecureInstaller"); IsFailed = true; throw; }   // and the card keeps its two buttons
    }

    /// <returns>Like UpdateAsync: true = go on to the login.</returns>
    private async Task<bool> InstallAsync()
    {
        Show(Strings.Installing, Strings.InstallingNote);
        Exception? failed = null;
        var progress = new Progress<double>(f => Percent = f * 100);
        if (await Task.Run(() => ClientInstall.InstallIfNeeded(_exeDir, _host.InstallDir, _desktopDir, _startMenuDir,
                ex => { failed = ex; _host.Log?.Invoke(ex); }, _host.Version, _host.LockName, progress: progress)))
        {
            var psi = new ProcessStartInfo(_host.InstalledExe) { UseShellExecute = false, WorkingDirectory = _host.InstallDir };
            foreach (var a in _args) psi.ArgumentList.Add(a);
            _host.Start(psi);
            _exit();
            return false;
        }
        if (failed is null) return true;
        Fail(Strings.InstallFailed, ErrorText.ForUser(failed));
        return false;
    }

    /// <returns>True = go on to the login; false = the failure card shows or another process takes over.</returns>
    private async Task<bool> UpdateAsync(bool manual)
    {
        // Started again by an apply that could not replace the files: the card at once, whatever else is open; a later start tries again.
        if (!manual && _args.Contains(SelfUpdate.FailedArg)) return Failed(Strings.UpdateNotApplied);
        Show("SecureInstaller", waiting: true);
        bool Applying() => _host.UpdaterRuns() && SelfUpdate.HasMarker(_host);
        if (await Task.Run(Applying))
        {
            // A second click while files are replaced. This process runs from the very exe the updater replaces, so it cannot wait for the
            // end: it shows what is going on, then closes, and the updater opens the program. An updater that is only closing lets it go on.
            Show(Strings.UpdatingNow, waiting: true);
            for (var sw = Stopwatch.StartNew(); await Task.Run(Applying); await Task.Delay(100))
                if (sw.Elapsed > _host.UpdaterWait) { Log("an update is being applied, this start closes."); _exit(); return false; }
        }
        // Another window may be installing software: it is never stopped, the update waits for a start that is alone.
        if (await Task.Run(_host.OtherInstance)) return NotNow(manual, OtherWindow);
        SelfUpdate.Pending? pending;
        try { pending = await Task.Run(() => SelfUpdate.FindPending(_host)); }
        catch (TimeoutException ex) { return NotNow(manual, ex.Message); }

        if (pending is { Automatic: true }) return await ApplyAsync(pending);

        var (client, release) = await CheckAsync();
        // Its attempts are used up: "Thử lại" downloads it again (staging replaces the old folder), a newer release gets in by itself.
        if (manual && pending != null && release is null && client != null && await AnswersAsync(client))
        {
            await Task.Run(() => SelfUpdate.Discard(pending.Dir));   // withdrawn: nothing left to try
            return true;
        }
        if (pending != null && (release is null || !manual && ClientInstall.CompareVersions(release.Version, pending.Version) <= 0))
            return Failed(manual ? Strings.ServerUnreachable : Strings.UpdateNotApplied);
        if (release is null) return true;
        if (!manual && await Task.Run(() => SelfUpdate.WhyRefused(release, _host)) is { } why) return Failed(why);

        Show(string.Format(Strings.Updating, release.Version), waiting: true);
        var progress = new Progress<long>(n =>
        {
            if (IsFailed) return;
            IsWaiting = n >= release.Size;   // all there: checking and unpacking have nothing to measure
            Percent = 100.0 * n / release.Size;
            Note = IsWaiting ? null : string.Format(Strings.UpdateDownloaded, n >> 20, release.Size >> 20);
        });
        try
        {
            await Task.Run(() => SelfUpdate.StageAsync(client!.Http, release, _host, progress, default, Backoff));
            if (await Task.Run(_host.OtherInstance)) return NotNow(manual, OtherWindow);   // opened during the download; the next start applies it
            return await Task.Run(() => SelfUpdate.FindPending(_host)) is not { } staged || await ApplyAsync(staged);
        }
        catch (ServerUnreachableException ex) when (ex.Message == Strings.ServerBusy) { Log(ex.Message); return true; }
        catch (TimeoutException ex) { return NotNow(manual, ex.Message); }
    }

    private const string OtherWindow = "another SecureInstaller window is open.";

    private void Log(string why) => _host.Log?.Invoke(new InvalidOperationException("update skipped: " + why));

    private bool Failed(string reason) { Fail(Strings.UpdateFailed, reason); return false; }

    private bool NotNow(bool manual, string why)
    {
        Log(why);
        return !manual || Failed(Strings.UpdateNotApplied);
    }

    private async Task<bool> ApplyAsync(SelfUpdate.Pending p)
    {
        Show(string.Format(Strings.Updating, p.Version), waiting: true);
        await Task.Run(() => SelfUpdate.StartApply(p, _host));
        _exit();
        return false;
    }

    private async Task<bool> AnswersAsync(ServerClient client)
    {
        using var cts = new CancellationTokenSource(_checkWait);
        try { await Task.Run(() => client.GetAppLatestAsync(cts.Token)); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>The newer release, or null once the wait is over, the server cannot be reached or has nothing newer.</summary>
    private async Task<(ServerClient? Client, AppRelease? Release)> CheckAsync()
    {
        if (_connecting is null or { IsFaulted: true }) _connecting = Task.Run(() => _connect(_cfg));
        using var cts = new CancellationTokenSource(_checkWait);
        try
        {
            var client = await _connecting.WaitAsync(cts.Token);
            return (client, await Task.Run(() =>
            {
                var key = Convert.FromBase64String(_cfg.SigningPublicKeyB64);
                return SelfUpdate.CheckAsync(client, _host.Version(_host.InstalledExe) ?? "", key, ClientState.Load(key, _stateDir), cts.Token, _host.Log);
            }));
        }
        catch (Exception) { return (null, null); }   // the login waits for this same attempt and tells
    }
}
