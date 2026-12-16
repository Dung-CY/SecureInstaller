using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using Installer.App.Converters;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Repository;
using Installer.App.ViewModels;
using Installer.Core.Licensing;
using Installer.Core.Notices;
using Installer.Core.Logging;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App;

/// <summary>Creates the real (non-test) objects and wires navigation between ViewModels.</summary>
public sealed class AppServices
{
    public MainViewModel Main { get; } = new();

    private readonly string _root;

    // ---------- Server mode: on when server.json sits next to the exe ----------
    private readonly bool _serverMode;
    /// <summary>Null in server mode when server.json is broken or incomplete: the login screen says so (never portable mode).</summary>
    private readonly ServerConfig? _cfg;
    private ServerClient? _client;
    private readonly Func<ServerConfig, ServerClient> _connect;
    /// <summary>Folder of client-state.dat (null = %ProgramData%\SecureInstaller; tests pass their own).</summary>
    private readonly string? _stateDir;
    /// <summary>Bumped when a session ends: closures built for an older session do nothing.</summary>
    private int _gen;
    /// <summary>Ends the update check of this start before a password is sent (StartupViewModel.FinishCheckAsync); null = none runs.</summary>
    private readonly Func<Task<bool>>? _updateFirst;

    /// <summary>Bound on every non-download server call (ServerClient itself has no overall timeout).</summary>
    internal static readonly TimeSpan ServerCallTimeout = TimeSpan.FromSeconds(30);

    public AppServices() : this(AppContext.BaseDirectory, guestFirst: true) { }

    /// <summary>The program opens in guest mode, and "Đăng xuất" goes back to it, while the admin allows guests.</summary>
    private readonly bool _guestFirst;

    internal AppServices(string root, Func<ServerConfig, ServerClient>? connect = null, string? stateDir = null, Func<Task<bool>>? updateFirst = null, bool guestFirst = false)
    {
        _root = root;
        _guestFirst = guestFirst;
        Main.EndSession = Logout;
        Main.OpenLogin = OpenLogin;
        (_stateDir, _updateFirst) = (stateDir, updateFirst);
        _connect = connect ?? ServerClient.Connect;
        _serverMode = File.Exists(Path.Combine(root, ServerConfig.FileName));
        if (_serverMode && ServerConfig.TryLoad(root) is { IsUsable: true } c) _cfg = c;
        ShowLogin();
    }

    /// <param name="message">Why the form is back; with one the form stays, else the program goes on as a guest.</param>
    private void ShowLogin(string? message = null, VaultSession? unlocked = null, (ServerClient Client, Func<ClientSession> Open)? signedIn = null)
    {
        ClearSession();
        var guest = _guestFirst && message is null && unlocked is null && signedIn is null;
        if (!_serverMode)
        {
            Main.NavigateTo(new LoginViewModel(() => VaultStore.Open(_root), v => EnterAsync(() => OpenFolder(v)), TimeProvider.System, Admit, message, guest, unlocked));
            return;
        }
        // the guest button always shows: only the server knows its guest switch, and it refuses a guest while that is off
        if (signedIn is { } s) _client = s.Client;
        Main.NavigateTo(new LoginViewModel(SignIn, GuestSignIn, OnServerLoggedIn, ConnectError, _updateFirst, message, guest,
            signedIn is { } i ? accountOk => Admitting(() => { accountOk(); return i.Open(); }) : null));
    }

    internal Func<object, bool> ShowDialog { get; set; } = Views.DialogWindow.Show;

    /// <summary>"Đăng nhập" over the guest's screen. The password is checked on a connection of its own, so a wrong one leaves the guest where it is.</summary>
    internal void OpenLogin()
    {
        var gen = _gen;
        var box = new SignInViewModel(_serverMode ? CheckOnServer : CheckInFolder);
        if (ShowDialog(box) && box.Accepted is { } ok && gen == _gen) ok.Enter();
        else box.Abandon();
    }

    private SignInViewModel.SignedIn CheckInFolder(string user, string password)
    {
        var session = VaultStore.Open(_root).Unlock(user, password, DateTimeOffset.UtcNow);
        return new(() => { EndSession(); ShowLogin(unlocked: session); }, () => { });
    }

    private SignInViewModel.SignedIn CheckOnServer(string user, string password)
    {
        if (_cfg is null) throw new ServerUnreachableException(Strings.ServerConfigBroken);
        var client = _connect(_cfg);
        try
        {
            var (host, id) = Machine();
            var r = Bounded(ct => client.LoginAsync(user, password, host, id, ct), ServerCallTimeout);
            return new(() => { EndSession(); ShowLogin(signedIn: (client, () => OpenServer(user, password, r))); },
                () => _ = End(null, null, client, null));
        }
        catch { client.Dispose(); throw; }
    }

    /// <summary>Nothing of the old session stays behind the login screen.</summary>
    private void ClearSession()
    {
        _beat?.Dispose(); _beat = null;
        _gen++;
        Interlocked.Exchange(ref _serverAdmin, null)?.Dispose();
        DropClient();       // the next connection check really probes the server again (and may fail over)
        _counting = null; _pendingCount = null; _scanFigures = null; _ongoingRepairs = null; _repairsAsked = false;   // the next login counts both badges again
        Main.Devices?.End(); Main.Devices = null; _seenDevices = null;
        Main.Notices = null;
        Main.BackgroundQueue = null;   // a finished queue's corner card belongs to the old session too
        Main.VaultInfo = Main.ReadOnlyNotice = null;
        Main.Home = null;   // after a lost session the old side panel must not show over the next login's screens
    }

    /// <summary>Folder vault: the log and the repository over the vault on disk.</summary>
    private ClientSession OpenFolder(VaultSession session)
    {
        var log = new EncryptedLog(_root, session.Store.Meta.VaultId, session.VaultKey, session.Store.IsReadOnly);
        log.SyncFallbackIntoVault();
        // a guest gets it too: its scans go to the sổ máy quét as before; the machine screens stay closed to it (ShowPackages)
        return ClientSession.FromVault(session, new PortableRepositorySource(session, log)) with
        {
            Data = new FileMachineData(session, _root, Path.Combine(_root, "logs"), EncryptedLog.DefaultFallbackDir()),
        };
    }

    /// <summary>The connection check behind the login screen (background thread): null when connected, else the message.</summary>
    private string? ConnectError()
    {
        if (_cfg is null) return Strings.ServerConfigBroken;
        if (_client is not null) return null;
        try { _client = _connect(_cfg); return null; }
        catch (ServerUnreachableException ex) { return ex.Message; }
    }

    private void DropClient() => Interlocked.Exchange(ref _client, null)?.Dispose();

    /// <summary>A server call bounded by <paramref name="timeout"/>; running out of time counts as "server unreachable".</summary>
    internal static T Bounded<T>(Func<CancellationToken, Task<T>> call, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try { return call(cts.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    private T Call<T>(Func<ServerClient, CancellationToken, Task<T>> call)
    {
        var client = _client ?? throw new ServerUnreachableException(Strings.ServerUnreachable);
        return Bounded(ct => call(client, ct), ServerCallTimeout);
    }

    private void Call(Func<ServerClient, CancellationToken, Task> call) =>
        Call<bool>(async (c, ct) => { await call(c, ct).ConfigureAwait(false); return true; });

    /// <summary>Frees the account's lock on the server at once (bounded wait, the client has no overall timeout).</summary>
    private void EndServerSession() => EndServerSession(_client);

    private static void EndServerSession(ServerClient? c)
    {
        if (c is { Token: not null } client)
            try { Bounded(async ct => { await client.LogoutAsync(ct).ConfigureAwait(false); return true; }, TimeSpan.FromSeconds(3)); } catch (Exception) { }
    }

    /// <summary>Login-phase calls: a login that fails after the server let it in (an older catalog…) leaves no session there;
    /// a lost connection drops the client so "Thử lại" reconnects for real.</summary>
    private ClientSession Admitting(Func<ClientSession> login)
    {
        try { return login(); }
        catch (Exception ex)
        {
            EndServerSession();
            if (ex is ServerUnreachableException) DropClient();
            throw;
        }
    }

    /// <param name="accountOk">Told once the server let the account in, before its catalog is read (same thread).</param>
    internal ClientSession SignIn(string user, string password, Action accountOk) => Admitting(() =>
    {
        var (host, id) = Machine();
        var r = Call((c, ct) => c.LoginAsync(user, password, host, id, ct));
        accountOk();
        return OpenServer(user, password, r);
    });

    internal ClientSession GuestSignIn(Action accountOk) => Admitting(() =>
    {
        var (host, id) = Machine();
        var r = Call((c, ct) => c.GuestLoginAsync(host, id, ct));
        accountOk();
        return OpenServer(Strings.GuestName, null, r);
    });

    /// <summary>After the server let the account in: its catalog, checked against the signing key of server.json.</summary>
    private ClientSession OpenServer(string user, string? password, LoginResponse r)
    {
        // A temporary password opens only the password change on the server (403 must_change): the catalog comes after it.
        var catalog = r.MustChangePassword ? Installer.Core.Model.Catalog.Empty() : ServerCatalog();
        var pub = Convert.FromBase64String(_cfg!.SigningPublicKeyB64);
        // Admin = the login unwrapped the signing key; an Admin account without one (before the first push) gets the notice page
        var key = r.Role == AccountRole.Admin && password is not null ? AdminKey.Unwrap(r.WrappedSigningKeyB64, r.SigningSaltB64, password, pub) : null;
        if (key is not null)
            Interlocked.Exchange(ref _serverAdmin, new ServerAdminBackend(_client!, _cfg.VaultId, _cfg.SigningPublicKeyB64, key, p => Installer.Core.Platform.IconExtractor.FromInstaller(p),
                open: CatalogCheck, published: v => State().RaiseCatalog(v, LogError),
                installed: () => ServerConfig.TryLoadList(Path.Combine(_root, ServerConfig.FileName))))?.Dispose();   // an earlier login's backend (staging, key) goes
        // Centre reads and writes the machine books through it; a unit or guest session only appends its scans to the sổ máy quét
        return new ClientSession(r.Role == AccountRole.Guest ? Strings.GuestName : user, r.Role, r.Unit, r.MustChangePassword, catalog,
            _cfg.VaultId, NewServerRepo(catalog), null)
        {
            Data = new ServerMachineData(_client!, pub, key),
            Admin = key is null ? null : _serverAdmin,
        };
    }

    /// <summary>This login's Quản trị over the server (its staging folder is removed when the session ends).</summary>
    private ServerAdminBackend? _serverAdmin;

    private static readonly string DownloadDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "download");

    private Installer.Core.Model.Catalog ServerCatalog() =>
        CatalogCheck()(Call((c, ct) => c.GetCatalogAsync(ct)));

    internal ServerRepositorySource? Repo;

    private ServerRepositorySource NewServerRepo(Installer.Core.Model.Catalog catalog) =>
        new(_client!, catalog, DownloadDir, State()) { Log = m => LogError(new IOException(m)) };

    /// <summary>Read afresh for each check or raise: another SecureInstaller on this machine may have raised a floor since the last one.</summary>
    private ClientState State() => ClientState.Load(Convert.FromBase64String(_cfg!.SigningPublicKeyB64), _stateDir);

    private static void LogError(Exception ex) => CrashLog.Append(ex);

    /// <summary>The check for every catalog read from the server: signed by the key of server.json and not older than one this machine
    /// had seen when the fetch began. Taken before the fetch: a floor another window raises meanwhile is no false alarm.</summary>
    private Func<CatalogView, Installer.Core.Model.Catalog> CatalogCheck()
    {
        var state = State();
        return v => state.OpenCatalog(v, LogError);
    }

    /// <summary>The server list fetch started by the last login (tests wait on it; the app does not).</summary>
    internal Task ServerListUpdate { get; private set; } = Task.CompletedTask;

    /// <summary>Takes a newer signed server list into server.json, off the UI thread and best effort. The running session keeps its
    /// connection; the new addresses are used from the next start.</summary>
    internal Task UpdateServerListAsync() => Task.Run(async () =>
    {
        try
        {
            if (_client is not { } client || await client.GetServerListAsync().ConfigureAwait(false) is not { } l) return;
            ServerConfig.TryReplace(_root, l.Json, l.SigB64, Convert.FromBase64String(_cfg!.SigningPublicKeyB64), State(), LogError);
        }
        catch (Exception) { }   // not reached or logged out meanwhile: the next login asks again
    });

    /// <summary>After the forced change: a server session now fetches the catalog it could not read before.</summary>
    private async Task AfterForcedChangeAsync(ClientSession s, CardViewModel card)
    {
        if (!_serverMode) { await OnLoggedIn(s with { MustChangePassword = false }); return; }
        var (gen, client) = (_gen, _client);
        Installer.Core.Model.Catalog catalog; ServerRepositorySource repo;
        try { (catalog, repo) = await Task.Run(() => { var c = ServerCatalog(); return (c, NewServerRepo(c)); }); }   // the server call and the saved floor stay off the UI thread
        catch (Exception ex)
        {
            if (gen != _gen) return;   // the session was lost meanwhile: _client may already serve the next login
            await Task.Run(() => EndServerSession(client));
            if (gen == _gen) ShowLogin(Installer.Core.Errors.ErrorText.ForUser(ex));
            return;
        }
        if (gen != _gen) return;   // the session was lost meanwhile
        card.ShowSteps(ChangedSteps, 1);
        await OnLoggedIn(s with { MustChangePassword = false, Catalog = catalog, Repo = repo });
    }

    private Task OnServerLoggedIn(ClientSession s)
    {
        _beat?.Dispose();
        var lost = Live(LoseSession);   // found out after a logout, it must not touch the next login
        _beat = new System.Threading.Timer(_ => Beat(lost), null, SessionLocks.BeatEvery, SessionLocks.BeatEvery);
        ServerListUpdate = UpdateServerListAsync();
        return EnterAsync(() => s);
    }

    /// <summary>What follows the login card's last step; when it fails, no session or lock stays behind the login screen.</summary>
    /// <param name="open">Runs off the UI thread.</param>
    private async Task EnterAsync(Func<ClientSession> open)
    {
        var gen = _gen;
        try
        {
            var s = await Task.Run(open);
            if (gen == _gen) await OnLoggedIn(s);
        }
        catch (Exception ex) when (gen == _gen)   // else it was lost meanwhile, and a next login may be running
        {
            EndSession();
            if (Main.Current is not LoginViewModel) { ShowLogin(LoginViewModel.Describe(ex)); return; }   // the main screen was already up
            ClearSession();
            throw;   // told on the login screen
        }
    }

    /// <summary>Server heartbeat (timer thread). A lost lock or token sends the user back to the login screen.</summary>
    internal void Beat(Action lost)
    {
        if (SessionGone()) System.Windows.Application.Current?.Dispatcher.BeginInvoke(lost);   // LoseSession stops the heartbeat
    }

    /// <summary>Asks the server (not on the UI thread); unreachable for a while is not gone: the next beat tells whether the session survived.</summary>
    private bool SessionGone()
    {
        if (_client is null) return false;
        try
        {
            Call((c, ct) => c.HeartbeatAsync(ct));
            _ = Repo?.FlushAsync();   // the server answers again: what waited goes now
            return false;
        }
        catch (SessionExpiredException) { return true; }
        catch (Exception) { return false; }
    }

    /// <summary>The server ended the session (UI thread): stop any install queue, drop its corner card, back to login.</summary>
    internal void LoseSession()
    {
        var guest = Main.Home is { IsGuest: true };
        foreach (var q in new[] { Main.BackgroundQueue, Main.Current as QueueInstallViewModel })
            if (q is { IsDone: false } && q.CancelCommand.CanExecute(null)) q.CancelCommand.Execute(null);
        Main.Current = null;   // else NavigateTo would minimise a running queue into the corner card again
        ShowLogin(guest && _guestFirst ? null : Strings.SessionLost);   // a guest has nothing to sign in again: it just goes on
    }

    /// <summary>For closures kept by screens: runs <paramref name="go"/> only while the session that built it is the live one.</summary>
    internal Action Live(Action go)
    {
        var gen = _gen;
        return () => { if (gen == _gen) go(); };
    }

    private Action<T> Live<T>(Action<T> go)
    {
        var gen = _gen;
        return x => { if (gen == _gen) go(x); };
    }

    /// <summary>A server admin changes its own password through its backend, which re-wraps the signing key with the new password.</summary>
    private string? ChangeOnServer(ClientSession s, string current, string next)
    {
        try
        {
            if (s.Admin is ServerAdminBackend admin) admin.ChangeOwnPassword(current, next);
            else Call((c, ct) => c.ChangePasswordAsync(current, next, ct));
            return null;
        }
        catch (BadCredentialsException) { return "Mật khẩu hiện tại không đúng"; }
        catch (ServerUnreachableException ex) { return ex.Message; }
        catch (Exception ex) { return Installer.Core.Errors.ErrorText.ForUser(ex); }
    }

    private static readonly string[] ChangedSteps = { Strings.StepCatalog, Strings.StepMachine };

    /// <summary>The account must change its password before anything else; leaving without a change returns to the login screen.</summary>
    private void ForceChange(ClientSession s)
    {
        bool changed = false, leaving = false;
        ChangePasswordViewModel screen = null!;
        screen = new ChangePasswordViewModel(s.Username,
            (current, next) =>
            {
                var err = ChangeOnServer(s, current, next);
                changed |= err is null;
                return err;
            },
            Live(async () =>
            {
                if (leaving) return;   // a second click while the catalog is on its way
                if (!changed) { Logout(); return; }
                leaving = true;
                var gen = _gen;
                var card = new CardViewModel { Title = Strings.Entering };
                card.ShowSteps(ChangedSteps, 0);
                Main.NavigateTo(card);
                try { await AfterForcedChangeAsync(s, card); }
                catch
                {
                    if (gen == _gen) { Main.Home = null; Main.NavigateTo(screen); leaving = false; }   // the button works again
                    throw;   // reported by the app
                }
            }), forced: true);
        Main.NavigateTo(screen);
    }

    /// <summary>This machine's name and id for the session lock: the BIOS serial, else the host name.</summary>
    private static (string Host, string Id) Machine()
    {
        var sys = new SystemInfo();
        string? serial = null;
        try { serial = new HardwareScanner(new Wmi(), sys).BiosSerial(); } catch (Exception) { }
        return (sys.Hostname, string.IsNullOrWhiteSpace(serial) ? sys.Hostname : serial.Trim());
    }

    // ---------- Session lock: one account open on one machine at a time ----------
    /// <summary>Frees the lock this login took; null when it took none (guest, server mode).</summary>
    private Action? _release;
    private System.Threading.Timer? _beat;

    /// <summary>After a correct password (background thread): refuse when the account is live on another machine, else take its lock.</summary>
    internal string? Admit(VaultSession session)
    {
        if (session.IsGuest) return null;   // no account, nothing to lock
        Ending.Wait();   // a logout still freeing its lock would delete the one taken here
        var (host, machineId) = Machine();
        var locks = new SessionLocks(session.Store.Root);
        if (locks.TryAcquire(session.Username, host, machineId, DateTimeOffset.UtcNow) is { } holder)
            return string.Format(Strings.SessionBusy, session.Username, holder.Machine, holder.Since.ToLocalTime());
        _release = () => locks.Release(session.Username, machineId);
        _beat = new System.Threading.Timer(_ => locks.Beat(session.Username, machineId, DateTimeOffset.UtcNow), null, SessionLocks.BeatEvery, SessionLocks.BeatEvery);
        return null;
    }

    /// <summary>The end of the last session (heartbeat, lock, server logout), running off the UI thread; never faults.</summary>
    internal Task Ending { get; private set; } = Task.CompletedTask;

    /// <summary>Takes the session's heartbeat, lock and server client away at once and ends them in the background, bounded on a slow server.</summary>
    private void EndSession()
    {
        var (beat, release, client, repo) = (Interlocked.Exchange(ref _beat, null), Interlocked.Exchange(ref _release, null), Interlocked.Exchange(ref _client, null), Repo);
        Repo = null;
        CrashLog.Errors?.Attach(null);
        Ending = Task.WhenAll(Ending, CrashLog.Errors?.Last ?? Task.CompletedTask, End(beat, release, client, repo));
    }

    /// <summary>The slow part of <see cref="EndSession"/>; a server's logout does not wait for a heartbeat still on its way (up to 30 s).</summary>
    internal static Task End(System.Threading.Timer? beat, Action? release, ServerClient? client, ServerRepositorySource? repo) => Task.Run(async () =>
    {
        if (release is null) beat?.Dispose();
        else
        {
            if (beat != null) await beat.DisposeAsync();   // a beat still writing would bring the released lock back
            release();
        }
        repo?.WaitIdle(TimeSpan.FromSeconds(3));       // a log being sent is on disk already; this only saves a re-send
        EndServerSession(client);
        client?.Dispose();
    });

    /// <summary>App exit: free this login's lock so the account can be used elsewhere at once.</summary>
    public void Shutdown()
    {
        EndSession();
        Ending.Wait(TimeSpan.FromSeconds(10));
    }

    /// <summary>"Đăng xuất": the login screen at once; the session ends behind it on its own client.</summary>
    internal void Logout()
    {
        EndSession();
        ShowLogin();
    }

    /// <summary>The scan cache: under the vault key in folder mode, under this machine's DPAPI key in server mode.</summary>
    private static LastScanCache Cache(ClientSession s) => new(s.VaultId, s.Vault?.VaultKey ?? MachineKey.Get());

    /// <summary>What the background start will need of this catalog.</summary>
    private static void KeepForBackground(ClientSession s, string? dir)
    {
        try { new BackgroundSettings(s.VaultId, MachineKey.Get(dir), dir).Save(s.Catalog); }
        catch (Exception ex) { LogError(ex); }
    }

    /// <summary>A server Admin account whose login could not unwrap the signing key (none pushed yet).</summary>
    internal static bool WaitsForKey(ClientSession s) => s.Vault is null && s.Role == AccountRole.Admin && s.Admin is null;

    /// <summary>What the last login step reads and sets on this machine; tests replace it.</summary>
    internal Func<ClientSession, Prepared> Prepare { get; set; } = PrepareMachine;

    internal sealed record Prepared(LastScanCache Cache, string? Serial, ScanReport? Cached, BitLockerResult? BitLocker, Ipv6Result? Ipv6, bool SecureBootPending);

    private static Prepared PrepareMachine(ClientSession session)
    {
        var cache = Cache(session);
        string? serial = null;
        try { serial = new HardwareScanner(new Wmi(), new SystemInfo()).BiosSerial(); } catch (Exception) { }
        // The auto-fixes run on every login; their result is shown only when the setup screen is shown.
        return new(cache, serial, cache.Load(serial, new SystemInfo().Hostname),
            session.Catalog.DisableBitLocker ? new BitLockerControl().DisableAll() : null,
            session.Catalog.DisableIpv6 ? new Ipv6Control().Disable() : null,
            session.Catalog.SecureBoot is { Require: true } && new SecureBootInfo().Enabled == true);
    }

    internal async Task OnLoggedIn(ClientSession session)
    {
        if (session.MustChangePassword) { ForceChange(session); return; }
        // an Admin account whose login could not unwrap the signing key (none pushed yet) only sees this notice
        if (_serverMode && WaitsForKey(session)) { Main.NavigateTo(new NoticeViewModel(Strings.ServerAdminLater, Logout)); return; }
        Repo = session.Repo as ServerRepositorySource;
        _ = Repo?.FlushAsync();   // logs written offline go now, off the UI thread
        if (_serverMode) _ = Task.Run(() => KeepForBackground(session, _stateDir));
        if (CrashLog.Errors is { } errors)
        {
            errors.Screen = () => ErrorQueue.ScreenName(Main.Current);
            errors.Attach(w => session.Repo.WriteLog(Installer.Core.Errors.ErrorReports.ToLog(w.Error, w.At, session.Username, Environment.MachineName) with { AppVersion = w.App, Windows = w.Windows }));
        }

        var gen = _gen;
        var since = Main.PreparingSince = Environment.TickCount64;
        Prepared prepared;
        try { prepared = await Task.Run(() => Prepare(session)); }
        finally { if (Main.PreparingSince == since) Main.PreparingSince = null; }
        var (cache, serial, cached, bitLocker, ipv6, secureBootPending) = prepared;
        _cache = cache;
        if (gen != _gen) return;   // the session was lost meanwhile
        var units = session.Catalog.Units;
        // "Thông tin máy cài đặt" is asked only the first time on this machine: afterwards the stored unit is reused,
        // unless it is no longer in the official unit list or Secure Boot still has to be turned off.
        var cachedUnit = cached?.Unit is { Length: > 0 } u ? (units is { Count: > 0 } ? UnitList.Match(units, u) : u) : null;
        var knownUnit = session.LockedUnit ?? cachedUnit;
        // a unit account on a machine of another unit (mockup 23): moved for good, or only helping that unit
        if (cached != null && !secureBootPending && session.LockedUnit is { } own && cachedUnit != null
            && !string.Equals(own, cachedUnit, StringComparison.OrdinalIgnoreCase) && !AskMoveMachine(cachedUnit, own))
            knownUnit = cachedUnit;
        if (cached != null && knownUnit != null && !secureBootPending)
        {
            var info = new SessionInfo(knownUnit, ComputerName.PendingName());
            var report = cached with { Unit = knownUnit };
            // the machine moved: a new history line (Duyệt máy shows the move) and the cache keeps the new unit
            if (!string.Equals(cached.Unit, knownUnit, StringComparison.OrdinalIgnoreCase)) { _ = LogScan(session, report); cache.Save(report); }
            await Task.Run(() => Propose(session, report, knownUnit));
            if (gen != _gen) return;
            _info = info;
            Main.SetVault(session.Catalog, session.Vault?.Store.IsReadOnly == true);
            _landing = Task.CompletedTask;
            Enter(session, report);
            await _landing;
            return;
        }
        Main.SetVault(session.Catalog, session.Vault?.Store.IsReadOnly == true);
        ShowSetup(session, cache, cached, serial, bitLocker, ipv6);
    }

    /// <summary>"Thông tin máy cài đặt": first login on a machine, Secure Boot still to turn off, or the unit left the list.</summary>
    private void ShowSetup(ClientSession session, LastScanCache cache, ScanReport? cached, string? serial, BitLockerResult? bitLocker = null, Ipv6Result? ipv6 = null)
    {
        var sys = new SystemInfo();
        Main.NavigateTo(new SessionSetupViewModel(sys.Hostname, ComputerName.PendingName(), sys.IsDomainJoined, cached?.Unit,
            Rename(session, sys.Hostname, serial),
            info =>
            {
                _info = info;
                if (cached == null) { Scan(session, cache); return; }
                // Same machine already scanned: reuse it; only a different unit is worth a new history line.
                var report = cached with { Unit = info.Unit };
                // A different unit or a rename just made is worth a new history line (the admin compares the newest scan).
                if (cached.Unit != info.Unit || Named(report).Hardware.Hostname != report.Hardware.Hostname) { _ = LogScan(session, report); cache.Save(report); }
                EnterInstall(session, report);
            },
            bitLocker is { } b ? () => b : null,
            ipv6 is { } i ? () => i : null,
            session.Catalog.Units, session.IsAdmin, NameCheckFor(session, cached), session.LockedUnit) { SignIn = session.IsGuest ? () => Main.LoginCommand.Execute(null) : null });
    }

    /// <summary>Renames the computer (after the next restart) and logs it.</summary>
    private static Action<string> Rename(ClientSession session, string host, string? serial) => name =>
    {
        ComputerName.Rename(name);
        Task.Run(() => session.Repo.WriteLog(new LogEntry(Clock.Now, session.Username, host, serial, "rename", null, null, "ok", null,
            $"Đổi tên máy {host} → {name} (có hiệu lực sau khi khởi động lại)")));
    };

    /// <summary>Mockup 23: true = the machine moves to the account's unit, false = only helping its unit.</summary>
    internal Func<string, string, bool> AskMoveMachine { get; set; } = (machineUnit, own) => Views.AskBox.Ask(
        $"Máy này đang thuộc đơn vị {machineUnit}.\n\nBạn đăng nhập bằng tài khoản của đơn vị {own}. Máy này đã chuyển sang {own}, hay bạn chỉ đang hỗ trợ cài đặt cho {machineUnit}?\n\n"
        + $"Chuyển: máy ghi đơn vị {own} ngay, quản trị duyệt để đổi trong Dữ liệu tổng.\nChỉ hỗ trợ: máy vẫn thuộc {machineUnit}, kể cả khi bấm Quét lại.",
        yes: $"Chuyển sang {own}", no: $"Chỉ hỗ trợ, giữ {machineUnit}");

    /// <summary>"Đổi đơn vị…" (mockup 22): the machine takes the new unit at once; Dữ liệu tổng waits for an admin.</summary>
    private void ChangeUnit(ClientSession session, ScanReport report)
    {
        var sys = new SystemInfo();
        var dlg = new ChangeUnitViewModel(_info?.Unit ?? report.Unit ?? "", sys.Hostname, MachineSystemCompare.Maker(report.Hardware.Manufacturer, report.Hardware.Model),
            session.Catalog.Units, session.IsAdmin, session.LockedUnit, sys.IsDomainJoined, Rename(session, sys.Hostname, report.Hardware.BiosSerial), NameCheckFor(session, report));
        if (!ShowDialog(dlg) || dlg.Result is not { } r) return;
        _info = new SessionInfo(r.Unit, r.NewName ?? _info?.PendingComputerName);
        var next = report with { Unit = r.Unit };
        if (!string.Equals(report.Unit, r.Unit, StringComparison.OrdinalIgnoreCase)) { _ = LogScan(session, next); (_cache ?? Cache(session)).Save(next); }
        else if (r.NewName != null) _ = LogScan(session, next);   // the admin compares the newest scan: it carries the new name
        Task.Run(() => Propose(session, next, r.Unit));
        ShowPackages(session, next);
    }

    /// <summary>On a server only Cán bộ trung tâm and the admin read Dữ liệu tổng; Unit and Guest sessions get no check (no server call).</summary>
    internal static Func<string, IReadOnlyList<SystemMachine>>? NameCheckFor(ClientSession session, ScanReport? cached) =>
        session.Data is { } d && (session.Vault != null || session.Role == AccountRole.Centre || session.Admin != null) ? NameCheck(d, cached) : null;

    /// <summary>For the rename box: machines of Dữ liệu tổng already named so (this machine excluded); read once.</summary>
    private static Func<string, IReadOnlyList<SystemMachine>> NameCheck(IMachineData data, ScanReport? cached)
    {
        List<SystemMachine>? master = null;
        var self = cached is null ? null : MachineSystemCompare.PositionalIds(cached.Hardware);
        return name =>
        {
            if (master is null) try { master = data.ReadMaster(); } catch (Exception) { master = new(); }
            return MachineSystemCompare.NameTakenBy(master, name, self);
        };
    }

    private SessionInfo? _info;
    /// <summary>This login's scan cache (from Prepare).</summary>
    private LastScanCache? _cache;

    private void Scan(ClientSession session, LastScanCache cache)
    {
        var scanner = MachineScanner.ForThisPc();
        var vm = new ScanReportViewModel(
            (progress, ct) => ScanAndKeep(session, () => scanner.ScanAsync(session.Catalog, progress, ct), cache.Save),
            report => EnterInstall(session, report));
        Main.NavigateTo(vm);
        _ = vm.ScanCommand.ExecuteAsync(null);
    }

    /// <summary>A scan, then its log and this machine's cache. When the session ended meanwhile nothing is kept: its scan-book line could
    /// not be sent any more, and the cache may already hold the next login's unit.</summary>
    internal async Task<ScanReport> ScanAndKeep(ClientSession session, Func<Task<ScanReport>> scan, Action<ScanReport> save)
    {
        var gen = _gen;
        var report = await scan() with { Unit = _info?.Unit };
        if (gen != _gen) throw new OperationCanceledException();   // shown on the old session's screen only
        _ = LogScan(session, report);
        save(report);
        return report;
    }

    private string MachineText(ScanReport r)
    {
        var parts = new List<string>();
        if (r.Unit is { Length: > 0 } u) parts.Add("Đơn vị: " + u);
        var host = "Máy: " + r.Hardware.Hostname;
        if (_info?.PendingComputerName is { } next) host += $" (→ {next} sau khi khởi động lại)";
        parts.Add(host);
        parts.Add("Quét lúc " + r.ScannedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
        return string.Join(" · ", parts);
    }

    private void EnterInstall(ClientSession session, ScanReport report)
    {
        Propose(session, report, _info?.Unit ?? report.Unit);
        Enter(session, report);
    }

    /// <summary>Reads Dữ liệu tổng (a file or the server); needs no UI thread.</summary>
    private static void Propose(ClientSession session, ScanReport report, string? machineUnit)
    {
        // Anything this login knows that the machine's Dữ liệu tổng row lacks waits in Chờ duyệt for the admin.
        // (on a server only Cán bộ trung tâm and the admin read Dữ liệu tổng, so only their logins propose)
        if (session.Data is { } data && (session.Vault != null || session.Role == AccountRole.Centre || session.Admin != null) && machineUnit is { Length: > 0 } unit)
        {
            List<SystemMachine> master;
            try { master = data.ReadMaster(); } catch (Exception) { master = new(); }
            MasterStore.ProposeFromLogin(master, data,
                new SystemMachine(unit, Named(report).Hardware.Hostname, MachineSystemCompare.PositionalIds(report.Hardware), MachineSystemCompare.Maker(report.Hardware.Manufacturer, report.Hardware.Model)));
        }
    }

    /// <summary>Secure Boot gate before the install list; passes straight through when the check is off or Secure Boot is off/legacy.</summary>
    private void Enter(ClientSession session, ScanReport report)
    {
        _ = ReportDrivers(session, report);
        if (session.Catalog.SecureBoot is { Require: true } p && new SecureBootInfo().Enabled == true)
        {
            Main.NavigateTo(new SecureBootBlockViewModel(
                string.IsNullOrWhiteSpace(p.Message) ? Strings.SecureBootDefaultMessage : p.Message!,
                SecureBootGuide.For(report.Hardware.Manufacturer),
                () => new SecureBootInfo().Enabled,
                Restart, () => System.Windows.Application.Current.Shutdown(),
                () => ShowPackages(session, report)));
            return;
        }
        ShowPackages(session, report);
    }

    /// <summary>A driver from the queue: installed for the plugged-in USB device it fits (DriverMatcher.DeviceFor);
    /// on success its scan app (newest version in the catalog, hidden or not) joins the queue when not installed yet.</summary>
    private async Task<InstallOutcome> InstallDriverAsync(ClientSession session, ScanReport report, DriverInstaller drivers, Installer.Core.Model.PackageEntry pkg,
        IProgress<InstallProgress> progress, CancellationToken ct, Func<string, Installer.Core.Model.PackageEntry?> scanApp, Action<Installer.Core.Model.PackageEntry> enqueue)
    {
        var drv = session.Catalog.Drivers!.First(d => d.PackageId == pkg.Id);
        progress.Report(new InstallProgress(null, "Đang tìm thiết bị"));
        var device = await Task.Run(() => DriverMatcher.DeviceFor(pkg.Id, UsbDevices.Scan(Tools.Wmi), session.Catalog.Drivers), ct);
        if (device is null)
        {
            var none = new InstallOutcome(InstallStatus.Failed, null, Strings.DriverNoDevice);
            _ = Task.Run(() => session.Repo.WriteLog(new LogEntry(Clock.Now, session.Username, report.Hardware.Hostname, report.Hardware.BiosSerial,
                DriverReports.InstallAction, pkg.Id, pkg.Version, none.Status.ToString(), null, none.Message)));
            return none;
        }
        var outcome = await drivers.InstallAsync(pkg, drv, device, session.Username, report.Hardware, _info?.Unit ?? report.Unit, progress, ct);
        if (outcome.Message is Strings.DriverNotTaken or Strings.DriverInstallFailed && !ct.IsCancellationRequested)
        {
            progress.Report(new InstallProgress(null, "Đang ghi lỗi cho quản trị…"));
            var noDriver = new[] { new DeviceProblem(ProblemKind.NoDriver, device.Kind) };
            var sent = await SendProblem(session, report, new(device.DeviceId, device, new[] { device.DeviceId }, null, noDriver, false),
                new(new[] { new RepairStep(Strings.RepairDriver, outcome.Message, false) }, false, null, Found: noDriver));
            return outcome with { Note = sent switch { true => Strings.ProblemSent, false => Strings.ProblemWaits, null => null } };
        }
        if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired && drv.ScanAppId is { } appId && scanApp(appId) is { } app)
            enqueue(app);
        return outcome;
    }

    /// <summary>What "Máy in, máy scan" reads and changes on this PC; tests put fakes here.</summary>
    internal sealed record DeviceTools(IWmi Wmi, DeviceHealth Health, IDeviceRepairPlatform Repair, IDriverPlatform Driver, ITestPage TestPage,
        Func<TempWorkspace> Workspace, string ReportFile);

    internal DeviceTools Tools { get; set; } = new(new Wmi(), new DeviceHealth(new Wmi(), new RegistryReader(), new EventLogReader()), new WindowsDeviceRepairPlatform(),
        new WindowsDriverPlatform(new Wmi()), new WindowsTestPage(), () => TempWorkspace.Create(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", DriverReports.StateFile));

    private readonly object _reporting = new();

    /// <summary>After every scan/login and every look at the USB devices (<paramref name="found"/>, else scanned here): those the vault has
    /// no driver for go to the log (once a day per device), off the UI thread. True = the admin has them all, the ones of earlier today too.</summary>
    internal Task<bool> ReportDrivers(ClientSession session, ScanReport r, IReadOnlyList<UsbDevice>? found = null)
    {
        var unit = _info?.Unit ?? r.Unit;
        return Task.Run(async () =>
        {
            try
            {
                found ??= UsbDevices.Scan(Tools.Wmi);
                lock (_reporting)   // the login and the page report at the same time: one of them reads the other's state file, and its entries must be written by then
                    foreach (var e in DriverReports.ToLog(found, session.Catalog, session.Username, r.Hardware.Hostname, unit, Clock.Now, Tools.ReportFile))
                        session.Repo.WriteLog(e with { BiosSerial = r.Hardware.BiosSerial });
                return await Delivered(session, DriverReports.MissingAction);
            }
            catch (Exception) { return false; }
        });
    }

    /// <summary>A device this PC had reported works again: its row at the admin's goes. Never throws.</summary>
    private Task ReportFixed(ClientSession session, ScanReport report, IReadOnlyList<DeviceState> states, string? repaired = null) => Task.Run(() =>
    {
        try
        {
            lock (_reporting)
                if (DriverReports.ToFixedLog(states, session.Username, report.Hardware.Hostname, Clock.Now, Tools.ReportFile, repaired) is { } e)
                    session.Repo.WriteLog(e with { BiosSerial = report.Hardware.BiosSerial });
        }
        catch (Exception) { }
    });

    /// <summary>Whether the admin can read these entries by now; a slow server counts as no.</summary>
    private static async Task<bool> Delivered(ClientSession session, string action)
    {
        try { return await session.Repo.DeliveredAsync(action).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception) { return false; }
    }

    /// <summary>An unfixed device for "Thiết bị cần xử lý", once a day per fault; never throws. True = the admin has it, false = it waits on this PC, null = nothing new.</summary>
    private async Task<bool?> SendProblem(ClientSession session, ScanReport report, DeviceState state, RepairResult result)
    {
        var unit = _info?.Unit ?? report.Unit;
        try
        {
            return await Task.Run<bool?>(async () =>
            {
                lock (_reporting)
                {
                    if (DriverReports.ToProblemLog(state, result, session.Username, report.Hardware.Hostname, unit, Clock.Now, Tools.ReportFile) is not { } e) return null;
                    session.Repo.WriteLog(e with { BiosSerial = report.Hardware.BiosSerial });
                }
                return await Delivered(session, DriverReports.ProblemAction);
            });
        }
        catch (Exception) { return null; }
    }

    /// <summary>Every device entry the page has read this session; null before its first read.</summary>
    private HashSet<string>? _seenDevices;

    private DevicesViewModel WireDevices(ClientSession session, ScanReport report, PackageListViewModel list, DriverInstaller drivers, DeviceRepair repair, bool serverAdmin)
    {
        var page = Main.Devices ??= new DevicesViewModel();
        var unit = _info?.Unit ?? report.Unit;
        page.Locked = () => list.IsInstalling;
        page.BusyChanged = list.LockChanged;
        page.Install = pkg => list.InstallDriver(pkg, Main.Current is DevicesViewModel ? page : list);
        (page.PickFolder, page.PickSaveAs, page.Confirm, page.ShowDialog) = (() => PickFolder("Chọn USB hoặc thư mục để lưu driver"), PickSaveAs, ConfirmDelete, Views.DialogWindow.Show);
        page.OpenFolder = path => Process.Start(ExplorerFor(path));
        page.Print = Tools.TestPage.Print;
        page.Read = serverAdmin ? null : Tools.Health.Read;
        page.Report = states =>
        {
            // The read above has no driver versions: a working device plugged in after the login needs the full scan of its own (driver-seen).
            var working = states.Where(s => s.Device.ErrorCode == 0).SelectMany(s => s.DeviceIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plugged = _seenDevices != null && !working.IsSubsetOf(_seenDevices);
            (_seenDevices ??= new(StringComparer.OrdinalIgnoreCase)).UnionWith(working);
            _ = ReportFixed(session, report, states);
            return ReportDrivers(session, report, plugged ? null : states.Select(s => s.Device).ToList());
        };
        page.Repair = async (state, ask, progress, ct) =>
        {
            var driver = DriverMatcher.Best(state.Device, session.Catalog.Drivers);
            var pkg = driver is null ? null : session.Catalog.Packages.FirstOrDefault(p => p.Id == driver.PackageId);
            var result = await repair.RepairAsync(state, pkg is null ? null : new(drivers, pkg, driver!, session.Username, report.Hardware, unit), ask, progress, ct);
            if (result is { Fixed: true, After: { } after }) _ = ReportFixed(session, report, new[] { after }, after.Id);
            return result;
        };
        page.Send = (state, result) => SendProblem(session, report, state, result);
        page.Export = async (ids, target, withScanApp, progress, ct) =>
        {
            var gen = _gen;
            var results = await Task.Run(() =>
            {
                var repo = session.Repo;
                // the admin changed the catalog since the login
                if (repo is ServerRepositorySource r && !ReferenceEquals(r.Catalog, session.Catalog)) { var fresh = NewServerRepo(session.Catalog); fresh.Waiting = page.SetWaiting; repo = fresh; }
                return new DriverExport(repo, Tools.Workspace, new[] { AppContext.BaseDirectory, _root, Path.Combine(_root, "vault") })
                    { WithScanApp = withScanApp, DataRoot = Path.Combine(_root, DataCopier.FolderName), Unit = unit }
                    .ExportAsync(ids, target, session.Username, report.Hardware, progress, ct);
            });
            if (!_serverMode || results.All(r => r.State != DriverExportState.Failed) || !await Task.Run(SessionGone)) return results;
            if (gen == _gen) LoseSession();
            return null;
        };
        page.Use(session.Catalog);
        _ = page.RefreshAsync();
        return page;
    }

    /// <summary>"Mở thư mục". Windows' own Explorer by full path with the folder as its argument: ShellExecute on the folder's name could start "Driver may in.exe" lying beside it.</summary>
    internal static ProcessStartInfo ExplorerFor(string folder) => Directory.Exists(folder)
        ? new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{folder}\"") { UseShellExecute = false }
        : throw new Installer.Core.Errors.UserMessageException(Strings.DriverExportGone);   // Explorer would open Documents instead

    private void Restart()
    {
        if (!ConfirmYesNo("Khởi động lại máy ngay bây giờ?")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"), "/r /t 0")
            { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { Views.Dim.While(() => System.Windows.MessageBox.Show("Không khởi động lại được: " + ex.Message, "SecureInstaller")); }
    }

    internal void ShowPackages(ClientSession session, ScanReport report)
    {
        // an open queue belongs to the list that started it: a new list would not know it and could install beside it
        if (Main.Home is { IsInstalling: true } open) { Main.NavigateTo(open); return; }
        Main.SetVault(session.Catalog, session.Vault?.Store.IsReadOnly == true);
        // the machine books and repair book go through session.Data: every non-guest in folder mode, Cán bộ trung tâm on a
        // server, and a server admin holding the key (a unit or guest session has Data only for the sổ máy quét)
        var vault = session.Vault;
        var books = session.Data != null && (vault != null ? !session.IsGuest : session.Role == AccountRole.Centre || session.Admin != null);
        var serverAdmin = vault is null && session.Admin != null;
        // One marker over the real HKLM registry: InstallService writes it, the scanner reads it as a fallback,
        // UninstallService removes it.
        var marker = new InstallMarker(new RegistryReader(), new RegistryWriter());
        var apps = new InstalledAppsScanner(new RegistryReader(), marker);
        var installService = new InstallService(session.Repo, new InstallerRunnerFactory(), marker: marker, scanner: apps)
        {
            DataRoot = Path.Combine(_root, DataCopier.FolderName),
            Unit = () => _info?.Unit,
        };
        var uninstallService = new UninstallService(session.Repo, marker, new InstallerRunnerFactory().For, apps.KeyExists);
        var runner = new UpgradeRunner(rule => rule == null ? Array.Empty<InstalledApp>() : apps.Find(rule),
            (pkg, progress, ct) => installService.InstallAsync(pkg, session.Username, report.Hardware, progress, ct),
            (pkg, row, progress, ct) => uninstallService.RemoveEntryAsync(pkg, row, session.Username, report.Hardware, progress, ct),
            (pkg, text) => session.Repo.WriteLog(new LogEntry(Clock.Now, session.Username, report.Hardware.Hostname,
                report.Hardware.BiosSerial, "update-check", pkg.Id, pkg.Version, "note", null, text)));
        var repair = new DeviceRepair(Tools.Repair, Tools.Health);
        var drivers = new DriverInstaller(session.Repo, Tools.Driver, Tools.Workspace, repair);
        PackageListViewModel list = null!;
        list = new PackageListViewModel(session.Catalog, report,
            pkg => apps.FindForPackage(pkg),
            (pkg, progress, ct) => DriverIds.IsDriver(session.Catalog, pkg.Id)
                ? InstallDriverAsync(session, report, drivers, pkg, progress, ct,
                    appId => DriverIds.Newest(session.Catalog, appId) is { } app && apps.FindForPackage(app).Count == 0 ? app : null,
                    app => list.Current?.Append(app))
                : runner.RunAsync(pkg, session.Catalog.Packages, progress, ct),
            (pkg, doc, ct) => installService.ExtractDocAsync(pkg, doc, ct),
            ConfirmYesNo,
            path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }),
            Live<object>(Main.NavigateTo),
            // `matches` is FindForPackage(pkg) for this package only (captured by the row).
            (pkg, matches, progress, ct) => uninstallService.UninstallAsync(pkg, matches, session.Username, report.Hardware, progress, ct),
            apps.ListVisible,
            (row, progress, ct) => uninstallService.RemoveProgramAsync(row, session.Username, report.Hardware, progress, ct),
            session.IsAdmin ? () => ShowAdmin(session, report) : null,
            MachineText(report),
            () => Scan(session, Cache(session)),
            books ? () => ShowRepair(session, report) : null,
            session.IsGuest ? null : session.Username,
            session.IsGuest ? null : () => Main.NavigateTo(new ChangePasswordViewModel(session.Username,
                vault is null ? (current, next) => ChangeOnServer(session, current, next) : (current, next) =>
                {
                    try { vault.Store.ChangeOwnPassword(vault, current, next, DateTimeOffset.UtcNow); return null; }
                    catch (BadCredentialsException) { return "Mật khẩu hiện tại không đúng"; }
                    catch (AccountLockedException ex) { return string.Format(Strings.AccountLocked, ex.Until.ToLocalTime()); }
                    catch (Exception ex) { return Installer.Core.Errors.ErrorText.ForUser(ex); }
                },
                Live(() => ShowPackages(session, report)))),
            books ? () => ShowMachines(session, report, false) : null,
            books ? () => ShowMachines(session, report, true) : null);
        list.PendingName = _info?.PendingComputerName;
        list.ChangeUnit = () => ChangeUnit(session, report);
        if (_serverMode) list.ServerRoleText = session.Role switch
        {
            AccountRole.Admin => "Quản trị", AccountRole.Centre => "Cán bộ trung tâm", AccountRole.Unit => "Cán bộ đơn vị", _ => "Khách",
        };
        list.CanUninstall = uninstallService.CanUninstall;
        if (session.Data is { } data && (session.IsAdmin || (vault is null && books)))
            list.OpenDashboard = () => _ = ShowDashboard(data, list, session.IsAdmin ? AdminBackend(session) : null);
        list.DevicesPage = WireDevices(session, report, list, drivers, repair, serverAdmin);
        if (_serverMode && _client is { } noticeClient)
            list.Notices = WireNotices(_info?.Unit ?? report.Unit, MachineSystemCompare.PositionalIds(report.Hardware), noticeClient.GetNoticesAsync, noticeClient.SendNoticeReadAsync,
                NoticeFile.DefaultDir, serverAdmin, serverAdmin ? () => NewNoticeAdmin(session) : null).Banners;
        list.CanInstall = !serverAdmin;                          // a server admin never installs ("Cài phần mềm" hidden)
        Main.Home = list;                                        // the side panel follows this session's list
        if (session.Repo is ServerRepositorySource sr) sr.Waiting = w => { list.Current?.SetWaiting(w); list.DevicesPage.SetWaiting(w); };   // "Chờ mạng…" on the queue step
        list.ShowInBackground = q => Main.BackgroundQueue = q;   // "Thu nhỏ": the corner card
        list.ShowDialog = Views.DialogWindow.Show;               // "Thêm phần mềm…" while installing
        if (!serverAdmin) Main.NavigateTo(list);
        // an admin opens on "Tổng quan" once per login; every later return lands on the software list, which a server
        // admin does not have: it returns to Tổng quan every time
        object? login = (object?)vault ?? session.Admin;
        if (session.IsAdmin && session.Data is { } d && (serverAdmin || !ReferenceEquals(_dashboardShownFor, login)))
        {
            _dashboardShownFor = login;
            var dashboard = ShowDashboard(d, list, AdminBackend(session));
            if (serverAdmin) _landing = dashboard;
        }
        if (Main.OpenNoticesAfterLogin && Main.Notices != null) { Main.OpenNoticesAfterLogin = false; Main.OpenNoticesCommand.Execute(null); }
        if (!books) return;
        list.PendingBadge = Badge(_pendingCount);
        list.RepairBadge = Badge(_ongoingRepairs);
        // a shared folder's book is cheap to read again; a server is asked once per login (then the repair screen keeps the figure)
        if (vault != null || !_repairsAsked) { _repairsAsked = true; _ = CountRepairsAsync(session); }
        _ = CountPendingAsync(session);
    }

    /// <summary>"--thong-bao" came from the corner box: the first login of this run lands on the page. Folder mode ignores it.</summary>
    private static bool _noticesAsked = Environment.GetCommandLineArgs().Contains("--thong-bao");

    /// <summary>"Thông báo" of the session (kept while the user is on other screens, like the devices page); the first call fetches in the background.</summary>
    internal NoticesViewModel WireNotices(string? unit, string ids, Func<string?, string, int, CancellationToken, Task<Notice[]>> get, Func<NoticeRead, Task> send, string dir, bool serverAdmin, Func<AdminViewModel>? admin = null)
    {
        // "Đổi đơn vị" shows the list again with another unit: its notices are not the old unit's
        if (Main.Notices is { } have && string.Equals(have.Unit, unit, StringComparison.OrdinalIgnoreCase)) return have;
        var gen = _gen;
        var page = new NoticesViewModel(unit, async days => await get(unit, ids, days, default).ConfigureAwait(false), () => NoticeFile.ReadMarks(dir),
            async n =>
            {
                // the app runs elevated; a mark that cannot be written must not stop the send, and a failed send leaves the mark for the background run
                try { await Task.Run(() => { NoticeFile.EnsureMarksDir(dir); if (NoticeFile.MarksDirTrusted(Path.Combine(dir, NoticeFile.MarksDir)) && NoticeFile.MarkPath(dir, n.Id, ".doc") is { } mark) File.WriteAllText(mark, ""); }).ConfigureAwait(false); }
                catch (Exception) { }
                await send(new(ids, new List<string> { n.Id })).ConfigureAwait(false);
            }) { IsAdminPage = serverAdmin, CreateAdmin = admin, Stale = () => gen != _gen };
        Main.Notices = page;
        if (_noticesAsked) { _noticesAsked = false; Main.OpenNoticesAfterLogin = true; }
        if (!Main.OpenNoticesAfterLogin && !serverAdmin) _ = page.LoadAsync();   // else "Thông báo" opens next and loads (the admin's list loads when its page opens)
        return page;
    }

    /// <summary>The server Admin's Thông báo page: the same screen model as Quản trị, kept for the session; Back is never shown.</summary>
    private AdminViewModel NewNoticeAdmin(ClientSession s) =>
        new(AdminBackend(s)!, PickFolder, PickSavePath, ConfirmYesNo, () => { }, noticesOnly: true) { ShowDialog = Views.DialogWindow.Show };

    /// <summary>A server admin has no list to land on: the login card stays until Tổng quan is read.</summary>
    private Task _landing = Task.CompletedTask;

    /// <summary>The login (folder vault or server admin backend) that already landed on Tổng quan.</summary>
    private object? _dashboardShownFor;
    /// <summary>Figures of the last loaded machine list (pending sources, scanned machines by status) for "Tổng quan".</summary>
    private (List<string> Sources, int On, int Incomplete, int Not, IReadOnlyList<DateTime> First, IReadOnlyList<int>? Activity)? _scanFigures;

    private void Remember(MachinesViewModel vm)
    {
        if (!vm.IsLoaded) return;
        _pendingCount = vm.PendingImport.Count;
        if (Main.Home is { } home) home.PendingBadge = Badge(_pendingCount);
        _scanFigures = (vm.PendingImport.Select(r => r.Source).ToList(), vm.MachineRows.Count(r => r.Status == SystemStatus.OnSystem),
            vm.MachineRows.Count(r => r.Status == SystemStatus.IncompleteInfo), vm.MachineRows.Count(r => r.Status == SystemStatus.NotOnSystem), vm.FirstScans, vm.ActivityCounts);
        if (Main.Current is DashboardViewModel d) ShowScan(d);
    }

    private void ShowScan(DashboardViewModel d)
    {
        if (_scanFigures is not { } s) return;
        d.SetFirstScans(s.First);
        if (s.Activity != null) d.SetActivity(s.Activity);
        d.SetScan(s.Sources, s.On, s.Incomplete, s.Not);
    }

    /// <summary>"Tổng quan" (admins): Dữ liệu tổng, the repair book and the software list are read at once; the scan-book
    /// figures come from the background count.</summary>
    private async Task ShowDashboard(IMachineData data, PackageListViewModel list, IAdminBackend? admin)
    {
        var from = Main.Current;
        // read off the UI thread: a slow server never freezes the window
        var (master, repairs) = await Task.Run(() =>
        {
            List<SystemMachine> m; try { m = data.ReadMaster(); } catch (Exception) { m = new(); }
            List<RepairRecord> r; try { r = data.ReadRepairs(); } catch (Exception) { r = new(); }
            return (m, r);
        });
        if (!ReferenceEquals(Main.Current, from)) return;   // the user went elsewhere meanwhile
        Main.CloseFinishedQueue();   // first: the figures below count what it installed
        var d = new DashboardViewModel(master, repairs, Clock.Today, list.Rows.Count, list.CountNotInstalled, list.CountOlder)
        {
            ShowActivity = data.HasAttendance,
            OpenMachinesCommand = list.OpenMachinesCommand, OpenApprovalCommand = list.OpenApprovalCommand, OpenRepairCommand = list.OpenRepairCommand,
            OpenInstallCommand = list.CanInstall ? Main.GoHomeCommand : list.OpenAdminCommand, OpenAdminCommand = list.OpenAdminCommand,
            OpenDriversCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
            {
                list.OpenAdminCommand.Execute(null);
                if (Main.Current is AdminViewModel a) a.SelectedTabIndex = AdminViewModel.DriverTabIndex;
            }, () => list.OpenAdminCommand.CanExecute(null)),
        };
        ShowScan(d);
        if (admin != null) { _ = d.LoadDriversAsync(admin); _ = d.LoadInstallsAsync(admin); }   // read in the background like the scan-book figures
        Main.NavigateTo(d);
    }

    private int? _pendingCount;

    /// <summary>The "Duyệt máy" badge: counted once per session in the background (the scan history must be decrypted),
    /// then kept up to date by the machine screens.</summary>
    private async Task CountPendingAsync(ClientSession session)
    {
        // one try per login: a count that failed (server down) is not retried on every return home
        if (_pendingCount is null) { _counting ??= CountAsync(session); await _counting; }
    }

    private static string? Badge(int? n) => n > 0 ? n.ToString() : null;

    private int? _ongoingRepairs;
    private bool _repairsAsked;
    private void ShowRepairs(int n) { _ongoingRepairs = n; if (Main.Home is { } home) home.RepairBadge = Badge(n); }

    /// <summary>The "Sửa chữa, cài đặt" badge: machines still being repaired, read off the UI thread (the book may be on a server).</summary>
    private async Task CountRepairsAsync(ClientSession session)
    {
        var gen = _gen;
        try
        {
            var n = await Task.Run(() => session.Data!.ReadRepairs().Count(r => !r.Done));
            if (gen == _gen) ShowRepairs(n);
        }
        catch (Exception) { }   // unreadable now: keep the last figure
    }

    private Task? _counting;

    private async Task CountAsync(ClientSession session)
    {
        var gen = _gen;
        var vm = NewMachines(session, () => { });
        try { await vm.LoadCommand.ExecuteAsync(null); } catch (Exception) { return; }   // the reads run off the UI thread
        // a count outliving its session never reaches the next one; a machine screen loaded meanwhile knows better
        if (gen == _gen && _pendingCount is null) Remember(vm);
    }

    private MachinesViewModel NewMachines(ClientSession session, Action onBack, bool approval = false) =>
        new(session.Data!, session.Username, session.IsAdmin, session.Catalog.Units ?? new List<string>(), UnitUpdater(session),
            PickFile, PickSaveAs, ConfirmYesNo, onBack, Views.DialogWindow.Show, deferMasterRead: session.Vault is null) { IsApprovalPage = approval };

    /// <summary>"Thêm đơn vị" of Duyệt máy: a folder-vault admin saves the unit list into the catalog; nobody else can.</summary>
    private static Func<List<string>, string?>? UnitUpdater(ClientSession session) => session.Vault is { IsAdmin: true } v
        ? units => { try { new VaultAdmin(v).UpdateUnits(units); return null; } catch (Exception ex) { return Installer.Core.Errors.ErrorText.ForUser(ex); } }
        : null;

    /// <summary>"Danh sách máy" (the list loads on demand) or "Duyệt máy" (loads at once).</summary>
    private void ShowMachines(ClientSession session, ScanReport report, bool approval)
    {
        MachinesViewModel? vm = null;
        vm = NewMachines(session, () => ShowPackages(session, report), approval);
        // every load, approval, import or drop rebuilds the list: the badge follows at once
        var gen = _gen;
        vm.PropertyChanged += (_, e) => { if (gen == _gen && e.PropertyName == nameof(MachinesViewModel.PendingCountText)) Remember(vm); };
        vm.RepairsAdded = Live(() => _ = CountRepairsAsync(session));
        Main.NavigateTo(vm);
        _ = vm.LoadCommand.ExecuteAsync(null);   // both screens load at once (the scan book makes it quick)
    }

    /// <summary>Sổ sửa chữa máy: files next to the exe (central when run from the server share); this machine is offered first.</summary>
    private void ShowRepair(ClientSession s, ScanReport report)
    {
        var hw = Named(report).Hardware;
        var me = new SystemMachine(_info?.Unit ?? report.Unit, hw.Hostname, MachineSystemCompare.PositionalIds(hw), MachineSystemCompare.Maker(hw.Manufacturer, hw.Model));
        var vm = new RepairViewModel(s.Data!, s.Username, me, () => Clock.Today, PickSaveAs, ConfirmYesNo, () => ShowPackages(s, report),
            s.Catalog.Units, deferLoad: true);
        var gen = _gen;
        vm.Reloaded = () => { if (gen == _gen) ShowRepairs(vm.Ongoing); };
        vm.MachinesQueued = () => { if (gen != _gen) return; _pendingCount = null; _counting = null; _ = CountPendingAsync(s); };
        Main.NavigateTo(vm);
        _ = vm.LoadAsync();   // read off the UI thread; saves, returns and deletes run off the UI thread too (RepairViewModel.IsBusy)
    }

    private void ShowAdmin(ClientSession s, ScanReport report)
    {
        // Back rebuilds the package list from the current catalog, which the admin may have changed
        // (a server backend's catalog is a cached read; a screen that never loaded keeps the session's catalog).
        var backend = AdminBackend(s)!;
        AdminViewModel? vm = null;
        Main.NavigateTo(vm = new AdminViewModel(backend,
            PickFolder, PickSavePath, ConfirmYesNo, () => ShowPackages(s.Vault is null && vm!.IsLoaded ? s with { Catalog = backend.Catalog } : s, report),
            Main.NavigateTo, PickFile, PickFiles, pickSaveAs: PickSaveAs,
            masterDir: _root, deferLoad: s.Vault is null) {
                ShowDialog = Views.DialogWindow.Show, PickUpdateFiles = PickUpdateFiles, PickInstallerFile = PickInstallerFile, PickDriverSource = PickDriverSource,
                PickDriverListFolder = () => PickFolder("Chọn thư mục lưu danh sách driver"),
                Log = (action, pkg, detail) => Task.Run(() => s.Repo.WriteLog(new LogEntry(Clock.Now, s.Username, report.Hardware.Hostname,
                    report.Hardware.BiosSerial, action, pkg.Id, pkg.Version, "ok", null, detail))),
            });
        var gen = _gen;
        vm.PropertyChanged += (_, e) =>   // "Kho phiên bản" of the side panel follows every save
        {
            if (e.PropertyName is nameof(AdminViewModel.IsBusy) or nameof(AdminViewModel.Status) && !vm.IsBusy && vm.IsLoaded && gen == _gen) Main.SetVault(backend.Catalog, s.Vault?.Store.IsReadOnly == true);
        };
    }

    /// <summary>Quản trị over the server, else over the folder vault (null when neither: a server account that is not admin).</summary>
    private IAdminBackend? AdminBackend(ClientSession s) => s.Admin ?? (s.Vault is { } v
        ? new FolderAdminBackend(v, p => Installer.Core.Platform.IconExtractor.FromInstaller(p), Path.Combine(_root, "logs"), EncryptedLog.DefaultFallbackDir()) : null);

    /// <summary>"Thêm driver…": an .inf stands for its whole folder; .zip / .cab are unpacked.</summary>
    private static string? PickDriverSource()
    {
        var dlg = new OpenFileDialog { Title = "Chọn driver (tệp .inf trong thư mục driver, hoặc .zip / .cab)", Filter = "Driver (*.inf;*.zip;*.cab)|*.inf;*.zip;*.cab" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static string? PickInstallerFile()
    {
        var dlg = new OpenFileDialog { Title = "Chọn tệp cài của hãng", Filter = "File cài (*.exe;*.msi)|*.exe;*.msi" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static string? PickFile()
    {
        var dlg = new OpenFileDialog { Title = "Chọn file", Filter = "Tất cả các file (*.*)|*.*" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static IReadOnlyList<string> PickFiles()
    {
        var dlg = new OpenFileDialog { Title = "Chọn file", Filter = "Tất cả các file (*.*)|*.*", Multiselect = true };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileNames : Array.Empty<string>();
    }

    private static IReadOnlyList<string> PickUpdateFiles()
    {
        var dlg = new OpenFileDialog { Title = "Chọn gói cập nhật hoặc file cài", Filter = "Gói cập nhật và file cài (*.zip;*.exe;*.msi)|*.zip;*.exe;*.msi", Multiselect = true };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileNames : Array.Empty<string>();
    }

    private static string? PickFolder() => PickFolder("Chọn thư mục phần mềm");

    private static string? PickFolder(string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FolderName : null;
    }

    private static string? PickSaveAs(string fileName)
    {
        var filter = Path.GetExtension(fileName).ToLowerInvariant() switch { ".txt" => "Văn bản (*.txt)|*.txt", ".zip" => "Tệp nén (*.zip)|*.zip", _ => "CSV (*.csv)|*.csv" };
        var dlg = new SaveFileDialog { Filter = filter, FileName = fileName };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static string? PickSavePath()
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "log.csv" };
        return Views.Dim.While(() => dlg.ShowDialog()) == true ? dlg.FileName : null;
    }

    private static bool ConfirmYesNo(string msg) => Views.AskBox.Ask(msg);

    /// <summary>For what cannot be undone: Enter means No.</summary>
    private static bool ConfirmDelete(string msg) => Views.AskBox.Ask(msg, careful: true);

    /// <summary>
    /// The report under the name the machine will have after the pending rename (done on the setup screen, effective
    /// after a restart), else its current name: Dữ liệu tổng and the scan history keep the new name.
    /// The scan cache keeps the real name (it is matched against the current name).
    /// </summary>
    private static ScanReport Named(ScanReport r) =>
        ComputerName.PendingName() is { Length: > 0 } n ? r with { Hardware = r.Hardware with { Hostname = n } } : r;

    /// <returns>The sổ máy quét append, running off the UI thread (tests wait on it; the app does not).</returns>
    internal Task LogScan(ClientSession session, ScanReport r)
    {
        r = Named(r);
        // The short line the machine screens read (sổ máy quét); the full report goes to the log below.
        // A book that cannot be written (server unreachable) never fails or holds up the scan: the line goes with the queued logs.
        var entry = ScanBookEntry.From(Clock.Now, session.Username, r);
        var book = Task.Run(() =>
        {
            try { session.Data?.AppendScanBook(entry); }
            catch (Exception)
            {
                session.Repo.WriteLog(new LogEntry(entry.Ts, session.Username, r.Hardware.Hostname, r.Hardware.BiosSerial,
                    ScanBookEntry.LogAction, null, null, "failed", null, System.Text.Json.JsonSerializer.Serialize(entry, Installer.Core.Model.Json.Options)));
            }
        });
        var full = Task.Run(() => session.Repo.WriteLog(new LogEntry(Clock.Now, session.Username, r.Hardware.Hostname, r.Hardware.BiosSerial,
            "scan", null, null, "ok", null,
            DisplayText.Of(r),
            System.Text.Json.JsonSerializer.Serialize(r, Installer.Core.Model.Json.Options))));   // a server write is a file save: off the UI thread
        return Task.WhenAll(book, full);
    }
}
