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

    /// <summary>"Dùng bản hiện tại".</summary>
    [RelayCommand]
    private void UseCurrent() => _login(c => Interlocked.Exchange(ref _connecting, null)?.GetAwaiter().GetResult() ?? _connect(c));

    /// <param name="manual">"Thử lại": also starts a staged update whose automatic attempts are used up.</param>
    internal async Task RunAsync(bool manual = false)
    {
        var installed = ClientInstall.IsInstalledCopy(_exeDir, _host.InstallDir);
        try { await (installed ? UpdateAsync(manual) : InstallAsync()); }
        catch (Exception ex)
        {
            _host.Log?.Invoke(ex);
            Fail(installed ? Strings.UpdateFailed : Strings.InstallFailed, ex is PackageCorruptException ? Strings.UpdateBadPackage : ErrorText.ForUser(ex));
        }
    }

    private async Task InstallAsync()
    {
        Show(Strings.Installing, string.Format(Strings.InstallingNote, _host.InstallDir));
        Exception? failed = null;
        var progress = new Progress<double>(f => Percent = f * 100);
        if (await Task.Run(() => ClientInstall.InstallIfNeeded(_exeDir, _host.InstallDir, _desktopDir, _startMenuDir,
                ex => { failed = ex; _host.Log?.Invoke(ex); }, _host.Version, _host.LockName, progress: progress)))
        {
            var psi = new ProcessStartInfo(_host.InstalledExe) { UseShellExecute = false, WorkingDirectory = _host.InstallDir };
            foreach (var a in _args) psi.ArgumentList.Add(a);
            _host.Start(psi);
            _exit();
        }
        else if (failed is null) UseCurrent();
        else Fail(Strings.InstallFailed, ErrorText.ForUser(failed));
    }

    private async Task UpdateAsync(bool manual)
    {
        // Started again by an apply that could not replace the files: the card at once, whatever else is open; a later start tries again.
        if (!manual && _args.Contains(SelfUpdate.FailedArg)) { Fail(Strings.UpdateFailed, Strings.UpdateNotApplied); return; }
        Show("SecureInstaller", waiting: true);
        // Another window may be installing software: it is never stopped, the update waits for a start that is alone.
        if (await Task.Run(_host.OtherInstance)) { NotNow(manual); return; }
        SelfUpdate.Pending? pending;
        try { pending = await Task.Run(() => SelfUpdate.FindPending(_host)); }
        catch (TimeoutException ex) { _host.Log?.Invoke(ex); NotNow(manual); return; }

        if (!manual && pending?.Attempts < SelfUpdate.MaxAttempts) { await ApplyAsync(pending); return; }

        var (client, release) = await CheckAsync();
        if (pending != null && (release is null || ClientInstall.CompareVersions(release.Version, pending.Version) <= 0))
        {
            if (manual) await ApplyAsync(pending);
            else Fail(Strings.UpdateFailed, Strings.UpdateNotApplied);
            return;
        }
        if (release is null) { UseCurrent(); return; }

        Show(string.Format(Strings.Updating, release.Version));
        var progress = new Progress<long>(n =>
        {
            if (IsFailed) return;
            Percent = 100.0 * n / release.Size;
            Note = string.Format(Strings.UpdateDownloaded, n >> 20, release.Size >> 20);
        });
        await Task.Run(() => SelfUpdate.StageAsync(client!.Http, release, _host, progress, default));
        if (await Task.Run(_host.OtherInstance)) { NotNow(manual); return; }   // opened during the download; the next start applies it
        if (await Task.Run(() => SelfUpdate.FindPending(_host)) is { } staged) await ApplyAsync(staged);
        else UseCurrent();
    }

    private void NotNow(bool manual)
    {
        if (manual) Fail(Strings.UpdateFailed, Strings.UpdateNotApplied);
        else UseCurrent();
    }

    private async Task ApplyAsync(SelfUpdate.Pending p)
    {
        Show(string.Format(Strings.Updating, p.Version), waiting: true);
        await Task.Run(() => SelfUpdate.StartApply(p, _host));
        _exit();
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
