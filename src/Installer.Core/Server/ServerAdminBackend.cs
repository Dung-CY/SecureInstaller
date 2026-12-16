using System.Net;
using System.Security.Cryptography;
using Installer.Core.Crypto;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>Quản trị over the server. A catalog change runs VaultAdmin on a scratch vault inside a protected workspace, uploads the
/// new blobs, docs and staged DuLieu files, and pushes the catalog signed on this PC as the last step, so a failure before it leaves the
/// old catalog valid. The signing key never leaves this PC in clear. Members block on async calls (all ConfigureAwait(false));
/// the App calls them off the UI thread.</summary>
public sealed class ServerAdminBackend : IAdminBackend, IDisposable
{
    static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);
    const int LogPage = 200;   // scan entries hold a whole report (tens of KB): a page must fit the 30 s bound on a slow link
    const int DriverLogPage = 1000;   // driver entries are short: the server's cap

    readonly ServerClient _client;
    readonly Guid _vaultId;
    readonly string _pubB64;
    readonly byte[] _pub, _key;
    readonly Func<string, byte[]?>? _iconFromExe;
    readonly Func<TempWorkspace> _workspace;
    readonly Func<Func<CatalogView, Catalog>> _open;
    readonly Action<int>? _published;
    readonly Func<ServerList?>? _installed;
    readonly Func<System.Diagnostics.ProcessStartInfo, TimeSpan, int?> _runAndWait;
    // Not thread-safe: the App runs admin commands one at a time.
    Catalog? _catalog;
    bool _hasKeys;
    /// <summary>A push failed (its reply may have been lost): reads keep the last good catalog, the next change reads the server's again.</summary>
    bool _stale;
    TempWorkspace? _stage;
    volatile bool _writing;

    /// <param name="workspace">Where scratch vaults and staged DuLieu files go; default %ProgramData%\SecureInstaller\work\&lt;guid&gt;.</param>
    /// <param name="open">Called before each catalog fetch, gives the check for the fetched view (the App takes ClientState's floor there, so a
    /// floor another window raises meanwhile is no false alarm); default: the signature only.</param>
    /// <param name="published">Called with the version of every catalog published here.</param>
    /// <param name="runAndWait">Runs the release's exe for its --self-check before a publish; default the self-update's runner.</param>
    /// <param name="installed">The server.json of this PC, read afresh: the pin, vault and key of every address list saved here.</param>
    public ServerAdminBackend(ServerClient client, Guid vaultId, string signingPublicKeyB64, byte[] signingPrivateKey,
        Func<string, byte[]?>? iconFromExe, Func<TempWorkspace>? workspace = null,
        Func<Func<CatalogView, Catalog>>? open = null, Action<int>? published = null,
        Func<ServerList?>? installed = null, Func<System.Diagnostics.ProcessStartInfo, TimeSpan, int?>? runAndWait = null)
    {
        _client = client; _vaultId = vaultId; _pubB64 = signingPublicKeyB64; _pub = Convert.FromBase64String(signingPublicKeyB64);
        _key = signingPrivateKey; _iconFromExe = iconFromExe; _workspace = workspace ?? (() => TempWorkspace.Create());
        _open = open ?? (() => v => CatalogHeader.Open(v, _pub)); _published = published; _installed = installed;
        _runAndWait = runAndWait ?? UpdateHost.DefaultRunAndWait;
    }

    public string Username => _client.User ?? "";
    /// <summary>The published catalog, checked against the signing key. Read from the server only the first time; after that a cache
    /// read (a failed publish marks it stale, and the next change, which runs off the UI thread, reads the server again).</summary>
    public Catalog Catalog => _catalog ??= _open()(Run(Call(ct => _client.GetCatalogAsync(ct))));
    public bool IsServer => true;
    public bool IsReadOnly => false;
    public string Fingerprint => VaultStore.Fingerprint(_pubB64);
    public bool GuestEnabled => Run(_client.GetGuestAsync());
    public List<SystemMachine> ReadMaster() => new ServerMachineData(_client, _pub, null).ReadMaster();

    // ---- Catalog ----

    public PackageEntry AddPackage(string sourceFolder) => Write((a, _) => Task.FromResult(a.AddPackage(sourceFolder)));
    public PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null) =>
        Write((a, _) => Task.FromResult(a.UpdatePackage(id, sourceFolder, keepOld, replaceVersion)));
    public PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated) =>
        Write((a, _) => Task.FromResult(a.UpdatePackageInfo(id, version, updated)));
    public void RemovePackage(string id, string? version) => Write((a, _) => { a.RemovePackage(id, version); return Done; });
    public int SetSigner(string id, string signer) => Write((a, _) => Task.FromResult(a.SetSigner(id, signer)));
    public int SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest)
    {
        var list = rows.ToList();
        return Write((a, _) => Task.FromResult(a.SetVisibility(list, forUnit, forGuest)));
    }
    public Drivers.DriverInfo AddDriver(string folder) => Write((a, _) => Task.FromResult(a.AddDriver(folder)));
    public void RemoveDriver(string packageId) => Write((a, _) => { a.RemoveDriver(packageId); return Done; });
    public void SetScanApp(string packageId, string? appId) => Write((a, _) => { a.SetScanApp(packageId, appId); return Done; });
    public void UpdateUnits(List<string> units) => Write((a, _) => { a.UpdateUnits(units); return Done; });
    public void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures,
        bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6) =>
        Write((a, _) => { a.UpdateSettings(keywordScan, signatures, disableBitLocker, secureBoot, disableIpv6); return Done; });
    public bool HasBundle(string id) => Catalog.Bundles?.Any(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)) == true;
    public Bundle AddBundle(Bundle b) => Write((a, _) => Task.FromResult(a.AddBundle(b)));
    public Bundle UpdateBundle(Bundle b) => Write((a, _) => Task.FromResult(a.UpdateBundle(b)));
    public void RemoveBundle(string id) => Write((a, _) => { a.RemoveBundle(id); return Done; });

    /// <summary>The stored blob and the kept docs are downloaded into the scratch vault first; VaultAdmin then repacks as in folder mode.</summary>
    public Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct = default) =>
        WriteAsync(async (a, s) =>
        {
            if (d.Edit is { } edit && s.Catalog.Packages.FirstOrDefault(p => Same(p.Id, edit.Existing.Id) && Same(p.Version, edit.Existing.Version)) is { } ex)
            {
                await FetchBlobAsync(ex, s.Store.Root, ct).ConfigureAwait(false);
                foreach (var name in edit.Kept.Docs.Where(VaultStore.IsSafeFileName))
                {
                    var file = PackageBuilder.DocFileFor(ex, s.Store.Root, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    await Call(async c2 =>
                    {
                        using var f = new FileStream(file, FileMode.Create, FileAccess.Write);
                        await _client.OpenDocAsync(ex.Id, ex.Version, name, f, c2).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
            }
            return await a.UpdatePackageFilesAsync(d, keepOld, workspaceFactory, ct).ConfigureAwait(false);
        });

    public int FillMissingIcons(Func<TempWorkspace> workspaceFactory, CancellationToken ct = default)
    {
        if (_iconFromExe is null || !Catalog.Packages.Any(p => VaultAdmin.NeedsIcon(Catalog, p))) return 0;
        return Write(async (a, s) =>
        {
            foreach (var p in s.Catalog.Packages.Where(p => VaultAdmin.NeedsIcon(s.Catalog, p)))
                try { await FetchBlobAsync(p, s.Store.Root, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is not OperationCanceledException) { }   // as in folder mode: a package that cannot be read keeps the default icon
            return a.FillMissingIcons(workspaceFactory, ct);
        });
    }

    static readonly Task<bool> Done = Task.FromResult(true);

    T Write<T>(Func<VaultAdmin, VaultSession, Task<T>> change) => Run(WriteAsync(change));

    async Task<T> WriteAsync<T>(Func<VaultAdmin, VaultSession, Task<T>> change)
    {
        _writing = true;
        try { return await PublishAsync(change).ConfigureAwait(false); }
        finally { _writing = false; }
    }

    async Task<T> PublishAsync<T>(Func<VaultAdmin, VaultSession, Task<T>> change)
    {
        var before = await FullAsync().ConfigureAwait(false);
        using var ws = _workspace();
        var s = new VaultSession(Username, true, KeyDerivation.NewKey(), _key, before, VaultStore.Scratch(ws.Path, _vaultId, _pubB64));
        var result = await change(new VaultAdmin(s, _iconFromExe), s).ConfigureAwait(false);
        var after = s.Catalog;
        if (ReferenceEquals(after, before)) return result;   // nothing changed (no icon found)

        var had = before.Packages.Select(p => p.BlobFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in after.Packages.Where(p => !had.Contains(p.BlobFile)))
        {
            await UploadAsync(Path.Combine(ws.Path, "vault", "packages", e.BlobFile),
                (f, ct) => _client.UploadBlobAsync(e.BlobFile, e.Sha256.ToLowerInvariant(), f, ct)).ConfigureAwait(false);
            foreach (var name in e.Docs)
            {
                var file = PackageBuilder.DocFileFor(e, ws.Path, name);
                if (File.Exists(file)) await UploadAsync(file, (f, ct) => _client.UploadDocAsync(e.BlobFile, name, f, ct)).ConfigureAwait(false);
            }
        }
        if (_stage is not null)
            foreach (var dir in Directory.GetDirectories(_stage.Path))
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    await UploadAsync(file, (f, ct) => _client.UploadDataFileAsync(Path.GetFileName(dir), Path.GetRelativePath(dir, file), f, ct)).ConfigureAwait(false);

        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(after, _vaultId), _key);
        try { await Call(ct => _client.PushCatalogAsync(new CatalogPush(json, sig, _pubB64, after), ct)).ConfigureAwait(false); }
        catch
        {
            // The push may still have landed (lost reply): the next change reads the server's catalog again; reads keep the old one.
            _stale = true; _hasKeys = false;
            throw;
        }
        _catalog = after;
        _published?.Invoke(after.Version);

        if (_stage is not null)
            foreach (var dir in Directory.GetDirectories(_stage.Path))
                try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var kept = after.Packages.Select(p => p.BlobFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var blob in had.Where(b => !kept.Contains(b)))
            try { await _client.DeleteBlobAsync(blob).ConfigureAwait(false); }
            catch (Exception) { }   // an unreferenced blob left behind costs disk only; the change itself is published
        return result;
    }

    /// <summary>The catalog with every package key (admins get every key); the server hands them out one by one.</summary>
    async Task<Catalog> FullAsync()
    {
        if (_hasKeys && !_stale) return _catalog!;
        var c = _catalog is null || _stale ? _open()(await Call(ct => _client.GetCatalogAsync(ct)).ConfigureAwait(false)) : _catalog;
        var pkgs = new List<PackageEntry>();
        foreach (var p in c.Packages)
        {
            var key = await Call(ct => _client.GetKeyAsync(p.Id, p.Version, ct)).ConfigureAwait(false);
            // The server answers DocsKeyB64 ?? KeyB64; the entry hash ignores keys, so null for "same as the package key" is exact.
            var docs = p.Docs.Count == 0 ? null : await Call(ct => _client.GetDocsKeyAsync(p.Id, p.Version, ct)).ConfigureAwait(false);
            pkgs.Add(p with { KeyB64 = key, DocsKeyB64 = docs == key ? null : docs });
        }
        _catalog = c with { Packages = pkgs };
        _hasKeys = true; _stale = false;
        return _catalog;
    }

    async Task FetchBlobAsync(PackageEntry e, string vaultRoot, CancellationToken ct)
    {
        // Bounded by ResumableDownload's stall timeout and retries rather than a fixed total: installers run to several GB.
        var done = await ResumableDownload.FetchAsync(_client.Http, $"api/packages/{Uri.EscapeDataString(e.Id)}/{Uri.EscapeDataString(e.Version)}/blob",
            Path.Combine(vaultRoot, "part"), e.Sha256, e.BlobSize, null, ct).ConfigureAwait(false);
        File.Move(done, Path.Combine(vaultRoot, "vault", "packages", e.BlobFile), true);
    }

    Task UploadAsync(string file, Func<Stream, CancellationToken, Task> put) => Call(async ct =>
    {
        using var f = File.OpenRead(file);
        await put(f, ct).ConfigureAwait(false);
    }, new FileInfo(file).Length);

    // ---- Users, sessions, guest ----

    public IReadOnlyList<AdminUser> Users() =>
        Run(_client.ListAccountsAsync()).Select(a => new AdminUser(a.Username, a.Role, a.Unit, a.MustChange, a.Session)).ToList();

    /// <summary>A new or reset password always has to be changed at the next login.</summary>
    public void SaveUser(string username, AccountRole role, string? unit, string? newPassword)
    {
        // Exactly one Admin (user decision 2026-11-30): it is never created, promoted, demoted or reset here.
        if (role == AccountRole.Admin) throw new UserMessageException(Strings.OneAdminOnly);
        if (string.IsNullOrEmpty(newPassword)) throw new UserMessageException("Mật khẩu mới không được để trống");
        Refused(() => Run(_client.SaveAccountAsync(new AccountPush(username, role, unit, newPassword, true))), Strings.AccountRefused);
    }

    public IReadOnlyList<string> CreateUnitAccounts(string password) => Run(_client.CreateUnitAccountsAsync(password));

    /// <summary>A staging folder: its files are uploaded with the next catalog change and removed once it is published.</summary>
    public string DuLieuDir(string packageId) => Path.Combine((_stage ??= _workspace()).Path, packageId);

    volatile bool _held;
    public void HoldDuLieu(bool on) => _held = on;

    /// <summary>Not while a package is being saved or published: it needs these files and removes them itself.</summary>
    public void DiscardDuLieu()
    {
        if (_writing || _held) return;
        _stage?.Dispose();
        _stage = null;
    }

    public void RemoveUser(string username) => Refused(() => Run(_client.DeleteAccountAsync(username)), Strings.OneAdminOnly);
    public void ReleaseSession(string username) => Run(_client.ReleaseSessionAsync(username));
    public void SetGuest(bool enabled) => Run(_client.SetGuestAsync(enabled));

    /// <summary>The admin changes its own password and the signing key is re-wrapped with it. Order: password first (a wrong current
    /// password changes nothing), then the key, retried once; if the key still cannot be stored the old password is put back, because
    /// the stored wrap opens only with it; a lost upload reply leaves the stored wrap unknown, so it is then stored again for the old
    /// password. Wrong current password: BadCredentialsException.</summary>
    public void ChangeOwnPassword(string current, string next) => Run(ChangeOwnPasswordAsync(current, next));

    async Task ChangeOwnPasswordAsync(string current, string next)
    {
        try { await Call(ct => _client.ChangePasswordAsync(current, next, ct)).ConfigureAwait(false); }
        catch (ServerUnreachableException)
        {
            // The change may have landed with its reply lost: ask the server whether the new password is now the password.
            switch (await AppliedAsync(next).ConfigureAwait(false))
            {
                case false: throw;   // not applied: nothing changed
                case null: throw new UserMessageException(Strings.PasswordChangeUnknown);
            }
        }
        var (w, salt) = AdminKey.Wrap(_key, next);
        var lost = false;   // an upload without an answer may have landed
        if (await TwiceAsync(async () =>
            {
                try { await _client.PutSigningKeyAsync(Username, w, salt).ConfigureAwait(false); }
                catch (ServerUnreachableException) { lost = true; throw; }
            }).ConfigureAwait(false)) return;
        // the revert's own reply may be lost too: its retry is then refused, so ask which password holds
        if (!await TwiceAsync(() => Call(ct => _client.ChangePasswordAsync(next, current, ct))).ConfigureAwait(false)
            && await AppliedAsync(current).ConfigureAwait(false) != true)
            throw new UserMessageException(Strings.SigningKeyMismatch);
        if (lost)
        {
            var (oldWrap, oldSalt) = AdminKey.Wrap(_key, current);
            if (!await TwiceAsync(() => _client.PutSigningKeyAsync(Username, oldWrap, oldSalt)).ConfigureAwait(false))
                throw new UserMessageException(Strings.SigningKeyUnsure);
        }
        throw new UserMessageException(Strings.SigningKeyNotSaved);
    }

    /// <summary>true = the password is <paramref name="next"/> (setting it to itself succeeded), false = it is not, null = no answer.</summary>
    async Task<bool?> AppliedAsync(string next)
    {
        for (var i = 0; i < 2; i++)
            try { await Call(ct => _client.ChangePasswordAsync(next, next, ct)).ConfigureAwait(false); return true; }
            catch (BadCredentialsException) { return false; }
            // 401/5xx say nothing about the password: no answer, so the caller still reports the state of the key
            catch (Exception e) when (e is ServerUnreachableException or HttpRequestException or SessionExpiredException or UnauthorizedAccessException) { }
        return null;
    }

    static async Task<bool> TwiceAsync(Func<Task> call)
    {
        for (var i = 0; i < 2; i++)
            try { await call().ConfigureAwait(false); return true; }
            catch (Exception e) when (e is HttpRequestException or ServerUnreachableException or SessionExpiredException
                                          or BadCredentialsException or UnauthorizedAccessException) { }
        return false;
    }

    // ---- Logs ----

    public IReadOnlyList<LogEntry> ReadLogs(LogQuery q)
    {
        var all = new List<LogEntry>();
        var size = q.Action?.StartsWith("driver-", StringComparison.Ordinal) == true ? DriverLogPage : LogPage;
        while (all.Count < q.Take)
        {
            var take = Math.Min(size, q.Take - all.Count);
            var page = Run(_client.ReadLogsAsync(q with { Skip = q.Skip + all.Count, Take = take }));
            all.AddRange(page);
            if (page.Length < Math.Min(take, LogPage)) break;   // a server capping pages lower than asked is not at its end yet
        }
        return all;
    }

    public void WriteLog(LogEntry entry) => Run(Call(ct => _client.SendLogsAsync([new LogUpload(Guid.NewGuid().ToString("N"), entry)], ct)));

    // ---- Máy chủ: app releases and the address list ----

    /// <summary>An upload that moves no byte for this long has failed; there is no total limit, so a slow line only takes longer.</summary>
    static readonly TimeSpan UploadStall = TimeSpan.FromSeconds(60);

    public Uri? ServerAddress => _client.Http.BaseAddress;

    public AppRelease? ReadAppRelease() => Run(Call(ct => _client.GetAppLatestAsync(ct))) is not { } s ? null
        : AppRelease.Open(s.Json, s.SigB64, _pub) ?? throw new VaultTamperedException(Strings.VaultTampered);

    public string ReadReleaseVersion(string zipPath)
    {
        using var ws = _workspace();
        return SelfUpdate.ReadRelease(zipPath, Path.Combine(ws.Path, "zip"));
    }

    public AppRelease PublishAppRelease(string zipPath, string version, IProgress<long>? progress = null)
    {
        if (!AppRelease.IsValidVersion(version)) throw new UserMessageException(Strings.ReleaseBadVersion);
        using var f = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);   // held: what was checked is what is sent
        using (var ws = _workspace())
        {
            var dir = Path.Combine(ws.Path, "zip");
            var exe = SelfUpdate.ReadRelease(zipPath, dir);
            if (ClientInstall.CompareVersions(exe, version) != 0) throw new UserMessageException(string.Format(Strings.ReleaseOtherVersion, exe, version));
            // a release whose window cannot be built would lock every client out once they take it
            if (SelfUpdate.RunSelfCheck(SelfUpdate.ProgramDir(dir), _runAndWait) != 0) throw new UserMessageException(Strings.ReleaseSelfCheckFailed);
        }
        if (ReadAppRelease() is { } latest && ClientInstall.CompareVersions(version, latest.Version) is not > 0)
            throw new UserMessageException(string.Format(Strings.ReleaseNotNewer, version, latest.Version));
        var r = new AppRelease(version, Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant(), f.Length, DateTimeOffset.UtcNow);
        f.Position = 0;
        var (json, sig) = AppRelease.Sign(r, _key);
        try { Run(UploadReleaseAsync(new(json, sig), f, progress)); }
        catch (ServerUnreachableException)
        {
            // only the reply may have been lost: the release is then on the server
            AppRelease? now = null;
            try { now = ReadAppRelease(); } catch (Exception) { }
            if (now != r) throw;
        }
        return r;
    }

    async Task UploadReleaseAsync(SignedJson manifest, Stream zip, IProgress<long>? progress)
    {
        using var cts = new CancellationTokenSource(UploadStall);
        var body = new UploadContent(zip, sent => { cts.CancelAfter(UploadStall); progress?.Report(sent); });
        try { await _client.PutAppAsync(manifest, body, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    /// <summary>Streams a file and tells the bytes sent so far after each chunk.</summary>
    sealed class UploadContent(Stream from, Action<long> sent) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream to, TransportContext? context) => SerializeToStreamAsync(to, context, default);
        protected override async Task SerializeToStreamAsync(Stream to, TransportContext? context, CancellationToken ct)
        {
            var buf = new byte[81920];
            int n;
            while ((n = await from.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                sent(from.Position);
            }
        }
        protected override bool TryComputeLength(out long length) { length = from.Length; return true; }
    }

    /// <summary>The server's signed list; null when there is none that this vault's key signed.</summary>
    ServerList? PublishedList() => Run(_client.GetServerListAsync()) is { } s ? ServerList.Open(s.Json, s.SigB64, _pub) : null;

    ServerList InstalledList() => _installed?.Invoke() ?? throw new UserMessageException(Strings.ServerConfigBroken);

    public ServerConfig ReadServerConfig() => (PublishedList() ?? InstalledList()).Config;

    public void SaveServerConfig(List<string> addresses, int port)
    {
        var mine = InstalledList();
        var list = new ServerList(mine.Config with { Addresses = addresses, Port = port }, Math.Max(PublishedList()?.Version ?? 0, mine.Version) + 1);
        if (list.Problem() is not null) throw new UserMessageException(Strings.ServerListBad);
        var (json, sig) = ServerList.Sign(list, _key);
        try { Run(_client.PutServerListAsync(new(json, sig))); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.BadRequest) { throw new UserMessageException(Strings.ServerListRefused); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict) { throw new UserMessageException(Strings.ServerListConflict); }
    }

    public IReadOnlyList<NoticeAdminRow> ListNotices() => Run(_client.ListNoticesAsync());
    public Notice SendNotice(NoticeDraft d) => Run(_client.SendNoticeAsync(d));
    public void RevokeNotice(string id) => Run(_client.RevokeNoticeAsync(id));

    public void Dispose() { _stage?.Dispose(); CryptographicOperations.ZeroMemory(_key); }

    // ---- helpers ----

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static T Run<T>(Task<T> t) => t.GetAwaiter().GetResult();
    static void Run(Task t) => t.GetAwaiter().GetResult();

    /// <summary>The server refuses an account change with 400 (one Admin, self-demotion, unit not listed): shown as <paramref name="message"/>.</summary>
    static void Refused(Action call, string message)
    {
        try { call(); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.BadRequest) { throw new UserMessageException(message); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { throw new UserMessageException("Không tìm thấy người dùng"); }
    }

    /// <summary>Every server call ends: 30 s, plus one second per MB sent.</summary>
    // shortcut: assumes uploads run at 1 MB/s or faster; raise the allowance if admins publish over slow links.
    static async Task<T> Call<T>(Func<CancellationToken, Task<T>> call, long bytes = 0)
    {
        using var cts = new CancellationTokenSource(Bound + TimeSpan.FromSeconds(bytes / 1_000_000));
        try { return await call(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    static Task Call(Func<CancellationToken, Task> call, long bytes = 0) =>
        Call<bool>(async ct => { await call(ct).ConfigureAwait(false); return true; }, bytes);
}
