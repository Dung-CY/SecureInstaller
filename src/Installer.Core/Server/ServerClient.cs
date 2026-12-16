using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Installer.Core.Logging;
using Installer.Core.Notices;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>Talks to the LAN server over HTTPS pinned to the configured certificate. The wire format is the server's web-default JSON.</summary>
public sealed class ServerClient : IDisposable
{
    public HttpClient Http { get; }
    public string? Token { get; private set; }
    /// <summary>The account of the last password login (null before one).</summary>
    public string? User { get; private set; }

    internal ServerClient(HttpClient http) => Http = http;

    public static ServerClient Connect(ServerConfig cfg)
    {
        var mismatch = false;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                var ok = cert is not null && CertificatePin.Matches(new(cert), cfg.PinSha256B64);
                if (!ok) mismatch = true;
                return ok;
            }
        };
        return Connect(cfg, handler, () => mismatch);
    }

    /// <summary>Probes with a throw-away client: an HttpClient refuses a BaseAddress once it has sent a request.</summary>
    internal static ServerClient Connect(ServerConfig cfg, HttpMessageHandler handler, Func<bool> mismatch)
    {
        string Uri(string a) => $"https://{a}:{cfg.Port}/";
        string? chosen;
        using (var probe = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan })
            chosen = FirstAnswering(cfg.Addresses, a => Ping(probe, Uri(a), TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
        if (chosen is null)
        {
            handler.Dispose();
            throw new ServerUnreachableException(mismatch() ? Strings.ServerCertMismatch : Strings.ServerUnreachable);
        }
        return new ServerClient(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan, BaseAddress = new Uri(Uri(chosen)) });
    }

    /// <summary>False for an address that does not answer or does not even form a URL (skipped, never thrown).</summary>
    internal static async Task<bool> Ping(HttpClient http, string baseUrl, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try { return (await http.GetAsync(baseUrl + "api/ping", cts.Token).ConfigureAwait(false)).IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or UriFormatException or InvalidOperationException) { return false; }
    }

    internal static async Task<string?> FirstAnswering(IEnumerable<string> addresses, Func<string, Task<bool>> probe)
    {
        foreach (var a in addresses) if (await probe(a).ConfigureAwait(false)) return a;
        return null;
    }

    public async Task<LoginResponse> LoginAsync(string username, string password, string machine, string machineId, CancellationToken ct = default)
    {
        var r = await Login("api/login", new LoginRequest(username, password, machine, machineId), ct).ConfigureAwait(false);
        User = username;
        return r;
    }

    public async Task<LoginResponse> GuestLoginAsync(string machine, string machineId, CancellationToken ct = default)
    {
        var r = await Login("api/login/guest", new GuestLoginRequest(machine, machineId), ct).ConfigureAwait(false);
        User = null;
        return r;
    }

    async Task<LoginResponse> Login<T>(string path, T body, CancellationToken ct)
    {
        using var r = await Send(() => Http.PostAsJsonAsync(path, body, ct)).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.Forbidden)
            throw path.EndsWith("guest") ? new GuestDisabledException() : new UnauthorizedAccessException();
        if (!r.IsSuccessStatusCode)
        {
            LoginRefusal? f = null;
            try { f = await r.Content.ReadFromJsonAsync<LoginRefusal>(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException) { }
            throw f?.Code switch
            {
                "locked" => new AccountLockedException(f.Until ?? DateTimeOffset.Now),
                "busy" => new SessionBusyException(f.Message),
                "unit" => new Errors.UserMessageException(f.Message),
                "bad" => new BadCredentialsException(Strings.BadCredentials),
                _ => new HttpRequestException($"HTTP {(int)r.StatusCode}"),
            };
        }
        var resp = (await r.Content.ReadFromJsonAsync<LoginResponse>(ct).ConfigureAwait(false))!;
        Token = resp.Token;
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return resp;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try { (await Send(() => Http.PostAsync("api/logout", null, ct)).ConfigureAwait(false)).Dispose(); }
        finally { Token = null; Http.DefaultRequestHeaders.Authorization = null; }
    }

    public Task HeartbeatAsync(CancellationToken ct = default) => Ok(() => Http.PostAsync("api/heartbeat", null, ct));

    /// <summary>A refused change (400: wrong current password or unacceptable new one) becomes BadCredentialsException.</summary>
    public async Task ChangePasswordAsync(string current, string next, CancellationToken ct = default)
    {
        using var r = await Send(() => Http.PostAsJsonAsync("api/password", new ChangePasswordRequest(current, next), ct)).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.BadRequest) throw new BadCredentialsException(Strings.BadCredentials);
        await Check(r, ct).ConfigureAwait(false);
    }

    public async Task<CatalogView> GetCatalogAsync(CancellationToken ct = default) => (await Get<CatalogView>("api/catalog", ct).ConfigureAwait(false))!;

    public Task<string> GetKeyAsync(string id, string version, CancellationToken ct = default) => Key(Pkg(id, version) + "/key", ct);

    public Task<string> GetDocsKeyAsync(string id, string version, CancellationToken ct = default) => Key(Pkg(id, version) + "/docskey", ct);

    /// <summary>Downloads a documentation file into <paramref name="to"/> (still encrypted with the docs key).</summary>
    public Task OpenDocAsync(string id, string version, string name, Stream to, CancellationToken ct = default) =>
        Download($"{Pkg(id, version)}/docs/{Uri.EscapeDataString(name)}", to, ct);

    public async Task<string[]> GetDataFilesAsync(string id, string? unit, CancellationToken ct = default) =>
        (await Bounded(t => Get<string[]>($"api/packages/{Uri.EscapeDataString(id)}/data/files?unit={Uri.EscapeDataString(unit ?? "")}", t), ct).ConfigureAwait(false))!;

    public Task DownloadDataFileAsync(string id, string path, string? unit, Stream to, CancellationToken ct = default) =>
        Download($"api/packages/{Uri.EscapeDataString(id)}/data/file?path={Uri.EscapeDataString(path)}&unit={Uri.EscapeDataString(unit ?? "")}", to, ct);

    /// <summary>The signed server list, not checked yet; null when none is published.</summary>
    public Task<SignedJson?> GetServerListAsync() => GetOr404<SignedJson>("api/server-config");

    /// <summary>The signed manifest of the newest SecureInstaller release, not checked yet; null when none is published. Needs no login.</summary>
    public Task<SignedJson?> GetAppLatestAsync(CancellationToken ct) => OrNull<SignedJson>("api/app/latest", ct);

    /// <summary>Admin. A refused list (400, 409) throws HttpRequestException with its status.</summary>
    public Task PutServerListAsync(SignedJson list) => Bounded(ct => Ok(() => Http.PutAsJsonAsync("api/admin/server-config", list, ct), ct));

    /// <summary>Admin: uploads a release zip with its signed manifest. A refusal (400, 409, 413) throws UserMessageException naming the reason.</summary>
    public async Task PutAppAsync(SignedJson manifest, HttpContent zip, CancellationToken ct)
    {
        using var m = new HttpRequestMessage(HttpMethod.Put, "api/admin/app") { Content = zip };
        m.Headers.Add(AppRelease.ManifestHeader, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(manifest.Json)));
        m.Headers.Add(AppRelease.SignatureHeader, manifest.SigB64);
        m.Headers.ExpectContinue = true;   // a refusal arrives before the 90 MB body, instead of as a broken connection
        using var r = await Send(() => Http.SendAsync(m, ct)).ConfigureAwait(false);
        var why = r.StatusCode switch
        {
            HttpStatusCode.BadRequest => Strings.ReleaseRefused,
            HttpStatusCode.Conflict => Strings.ReleaseConflict,
            HttpStatusCode.RequestEntityTooLarge => Strings.ReleaseTooBig,
            _ => null,
        };
        if (why is not null) throw new Errors.UserMessageException(why);
        await Check(r, ct).ConfigureAwait(false);
    }

    public Task SendLogsAsync(LogUpload[] logs, CancellationToken ct = default) => Ok(() => Http.PostAsJsonAsync("api/logs", logs, ct));

    public async Task<(bool HasCatalog, Guid? VaultId)> GetAdminStateAsync(CancellationToken ct = default)
    {
        var r = (await Get<AdminState>("api/admin/state", ct).ConfigureAwait(false))!;
        return (r.HasCatalog, r.VaultId);
    }

    sealed record AdminState(bool HasCatalog, Guid? VaultId);

    /// <summary>400 (bad header) and 409 (not newer) come back as InvalidDataException carrying the server's text.</summary>
    public async Task PushCatalogAsync(CatalogPush push, CancellationToken ct = default)
    {
        using var r = await Send(() => Http.PutAsJsonAsync("api/admin/catalog", push, ct)).ConfigureAwait(false);
        if (r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new InvalidDataException($"Máy chủ từ chối danh mục (HTTP {(int)r.StatusCode}): {await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false)}");
        await Check(r, ct).ConfigureAwait(false);
    }

    public Task UploadBlobAsync(string blobFile, string sha256Hex, Stream data, CancellationToken ct = default) =>
        Put($"api/admin/blobs/{Uri.EscapeDataString(blobFile)}?sha256={sha256Hex}", data, ct);

    /// <summary>Docs are stored per build (blob file), so a repack's docs never replace the live ones before its catalog is pushed.</summary>
    public Task UploadDocAsync(string blobFile, string name, Stream data, CancellationToken ct = default) =>
        Put($"api/admin/docs/{Uri.EscapeDataString(blobFile)}/{Uri.EscapeDataString(name)}", data, ct);

    public Task UploadDataFileAsync(string id, string relativePath, Stream data, CancellationToken ct = default) =>
        Put($"api/admin/data/{Uri.EscapeDataString(id)}/" + string.Join('/', relativePath.Split('\\', '/').Select(Uri.EscapeDataString)), data, ct);

    public Task PushAccountAsync(AccountPush account, CancellationToken ct = default) =>
        Ok(() => Http.PostAsJsonAsync("api/admin/accounts", account, ct));

    async Task Put(string path, Stream data, CancellationToken ct)
    {
        using var content = new StreamContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var r = await Send(() => Http.PutAsync(path, content, ct)).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidDataException($"Máy chủ từ chối tệp {path.Split('?')[0]}.");
        await Check(r, ct).ConfigureAwait(false);
    }

    // ---- Machine data (Plan 2b). Each call is bounded by 30 s so the synchronous IMachineData members cannot hang the UI. ----

    public sealed record MasterBackupInfoReply(DateTimeOffset SavedAt, int Count);

    static async Task<T> Bounded<T>(Func<CancellationToken, Task<T>> call, CancellationToken outer = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await call(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !outer.IsCancellationRequested) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    static Task Bounded(Func<CancellationToken, Task> call, CancellationToken outer = default) =>
        Bounded<object?>(async ct => { await call(ct).ConfigureAwait(false); return null; }, outer);

    Task<T[]> List<T>(string path) => Bounded(async ct => (await Get<T[]>(path, ct).ConfigureAwait(false))!);

    Task PostJson<T>(string path, T body) => Bounded(ct => Ok(() => Http.PostAsJsonAsync(path, body, ct), ct));

    public Task SendPresenceAsync(PresenceReport r) => PostJson("api/presence", r);
    public Task<PresenceRow[]> GetPresenceAsync() => List<PresenceRow>("api/machines/presence");
    public Task<PendingDto[]> GetPendingAsync() => List<PendingDto>("api/machines/pending");
    public Task AddPendingAsync(PendingDto[] add) => PostJson("api/machines/pending", add);
    public Task RemovePendingAsync(string[] ids) => PostJson("api/machines/pending/remove", ids);
    public Task<IgnoredDto[]> GetIgnoredAsync() => List<IgnoredDto>("api/machines/ignored");
    public Task AppendIgnoredAsync(IgnoredDto[] add) => PostJson("api/machines/ignored", add);
    public Task<RemovedDto[]> GetRemovedAsync() => List<RemovedDto>("api/machines/removed");
    public Task AppendRemovedAsync(RemovedDto[] add) => PostJson("api/machines/removed", add);
    public Task<Installer.Core.Scanning.RepairRecord[]> GetRepairsAsync() => List<Installer.Core.Scanning.RepairRecord>("api/repairs");
    public Task UpsertRepairAsync(Installer.Core.Scanning.RepairRecord r) =>
        Bounded(ct => Ok(() => Http.PutAsJsonAsync($"api/repairs/{Uri.EscapeDataString(r.Id)}", r, ct), ct));
    public Task DeleteRepairAsync(string id) =>
        Bounded(ct => Ok(() => Http.DeleteAsync($"api/repairs/{Uri.EscapeDataString(id)}", ct), ct));
    public Task<Installer.Core.Scanning.ScanBookEntry[]> GetScanBookAsync() => List<Installer.Core.Scanning.ScanBookEntry>("api/scanbook");
    public Task AppendScanBookAsync(Installer.Core.Scanning.ScanBookEntry e) => PostJson("api/scanbook", e);

    // ---- Notices (plan 3h). An old server answers 404 to every one of them. ----
    public Task<Notice[]> GetNoticesAsync(string? unit, string ids, int days, CancellationToken ct = default) => Bounded(async t =>
        await OrNull<Notice[]>($"api/notices?unit={Uri.EscapeDataString(unit ?? "")}&ids={Uri.EscapeDataString(ids)}&days={days}", t).ConfigureAwait(false) ?? [], ct);
    public Task SendNoticeReadAsync(NoticeRead r) => PostJson("api/notices/read", r);
    public Task<NoticeAdminRow[]> ListNoticesAsync() => List<NoticeAdminRow>("api/admin/notices");
    public Task<Notice> SendNoticeAsync(NoticeDraft d) => Bounded(async ct =>
    {
        using var r = await Send(() => Http.PostAsJsonAsync("api/admin/notices", d, ct)).ConfigureAwait(false);
        await Check(r, ct).ConfigureAwait(false);
        return (await r.Content.ReadFromJsonAsync<Notice>(ct).ConfigureAwait(false))!;
    });
    public Task RevokeNoticeAsync(string id) =>
        Bounded(ct => Ok(() => Http.DeleteAsync($"api/admin/notices/{Uri.EscapeDataString(id)}", ct), ct));

    /// <summary>null when the server holds no Dữ liệu tổng yet (404).</summary>
    public Task<MasterBlob?> GetMasterAsync() => GetOr404<MasterBlob>("api/master");
    public Task PutMasterAsync(MasterBlob b) => Bounded(ct => Ok(() => Http.PutAsJsonAsync("api/master", b, ct), ct));
    public Task<MasterBackupInfoReply?> GetMasterBackupInfoAsync() => GetOr404<MasterBackupInfoReply>("api/master/backup-info");
    public Task RestoreMasterAsync() => Bounded(ct => Ok(() => Http.PostAsync("api/master/restore", null, ct), ct));

    // ---- Admin over the server (Plan 2c). A non-Admin session gets 403, which Check maps to UnauthorizedAccessException. ----

    public Task<AccountInfo[]> ListAccountsAsync() => List<AccountInfo>("api/admin/accounts");

    /// <summary>An unacceptable account (400: second Admin, self-demotion, unit not listed…) throws HttpRequestException.</summary>
    public Task SaveAccountAsync(AccountPush a) => PostJson("api/admin/accounts", a);

    public Task DeleteAccountAsync(string username) =>
        Bounded(ct => Ok(() => Http.DeleteAsync($"api/admin/accounts/{Uri.EscapeDataString(username)}", ct), ct));

    /// <summary>The names of the accounts created (units without one yet).</summary>
    public Task<string[]> CreateUnitAccountsAsync(string password) => Bounded(async ct =>
    {
        using var r = await Send(() => Http.PostAsJsonAsync("api/admin/accounts/units", new UnitAccountsRequest(password), ct)).ConfigureAwait(false);
        await Check(r, ct).ConfigureAwait(false);
        return (await r.Content.ReadFromJsonAsync<UnitAccountsResult>(ct).ConfigureAwait(false))!.Created;
    });

    public Task PutSigningKeyAsync(string user, string wrappedB64, string saltB64, CancellationToken ct = default) => Bounded(async bounded =>
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, bounded);
        await Ok(() => Http.PutAsJsonAsync($"api/admin/accounts/{Uri.EscapeDataString(user)}/signing-key", new SigningKeyPush(wrappedB64, saltB64), both.Token), both.Token).ConfigureAwait(false);
    });

    public Task ReleaseSessionAsync(string user) =>
        Bounded(ct => Ok(() => Http.PostAsync($"api/admin/sessions/{Uri.EscapeDataString(user)}/release", null, ct), ct));

    // ---- Importing a folder vault (Plan 2e), admin only. A refused batch (400) throws HttpRequestException with that status. ----

    /// <summary>How many machines Dữ liệu tổng and how many records Sổ sửa chữa hold on the server.</summary>
    public sealed record ImportLive(int Master, int Repairs);
    public Task<ImportLive> GetImportLiveAsync(CancellationToken ct = default) =>
        Bounded(async t => (await Get<ImportLive>("api/admin/import/live", t).ConfigureAwait(false))!, ct);
    /// <summary>Entries keep their own user names; an id already stored is ignored.</summary>
    public Task ImportLogsAsync(LogUpload[] batch, CancellationToken ct = default) =>
        Bounded(t => Ok(() => Http.PostAsJsonAsync("api/admin/import/logs", batch, t), t), ct);
    /// <summary>Lines keep their own user names; a line already stored is ignored.</summary>
    public Task ImportScanBookAsync(Installer.Core.Scanning.ScanBookEntry[] batch, CancellationToken ct = default) =>
        Bounded(t => Ok(() => Http.PostAsJsonAsync("api/admin/import/scanbook", batch, t), t), ct);

    public Task<bool> GetGuestAsync() => Bounded(async ct => (await Get<GuestSetting>("api/admin/settings/guest", ct).ConfigureAwait(false))!.Enabled);

    public Task SetGuestAsync(bool enabled) => Bounded(ct => Ok(() => Http.PutAsJsonAsync("api/admin/settings/guest", new GuestSetting(enabled), ct), ct));

    public Task<LogEntry[]> ReadLogsAsync(LogQuery q)
    {
        var args = new List<string>();
        void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) args.Add($"{k}={Uri.EscapeDataString(v)}"); }
        Add("from", q.From?.ToString("o")); Add("to", q.To?.ToString("o"));
        Add("action", q.Action); Add("user", q.User); Add("host", q.Host);
        args.Add($"skip={q.Skip}"); args.Add($"take={q.Take}");
        return List<LogEntry>("api/admin/logs?" + string.Join('&', args));
    }

    /// <summary>true = removed, false = already gone; 409 (the stored catalog still lists it) throws InvalidOperationException.</summary>
    public Task<bool> DeleteBlobAsync(string blobFile) => Bounded(async ct =>
    {
        using var r = await Send(() => Http.DeleteAsync($"api/admin/blobs/{Uri.EscapeDataString(blobFile)}", ct)).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) return false;
        if (r.StatusCode == HttpStatusCode.Conflict) throw new InvalidOperationException(string.Format(Strings.BlobInUse, blobFile));
        await Check(r, ct).ConfigureAwait(false);
        return true;
    });

    Task<T?> GetOr404<T>(string path) where T : class => Bounded(ct => OrNull<T>(path, ct));

    async Task<T?> OrNull<T>(string path, CancellationToken ct) where T : class
    {
        using var r = await Send(() => Http.GetAsync(path, ct)).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        await Check(r, ct).ConfigureAwait(false);
        return await r.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false);
    }

    static string Pkg(string id, string version) => $"api/packages/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(version)}";

    sealed record KeyReply(string KeyB64);
    async Task<string> Key(string path, CancellationToken ct) => (await Bounded(t => Get<KeyReply>(path, t), ct).ConfigureAwait(false))!.KeyB64;

    async Task<T?> Get<T>(string path, CancellationToken ct)
    {
        using var r = await Send(() => Http.GetAsync(path, ct)).ConfigureAwait(false);
        await Check(r, ct).ConfigureAwait(false);
        return await r.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false);
    }

    /// <summary>A body that breaks off or stays silent for 30 s is "server unreachable" too, never a wait without end.</summary>
    async Task Download(string path, Stream to, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var silence = TimeSpan.FromSeconds(30);
        try
        {
            timer.CancelAfter(silence);
            using var r = await Send(() => Http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, timer.Token)).ConfigureAwait(false);
            await Check(r, timer.Token).ConfigureAwait(false);
            await using var body = await r.Content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
            var buf = new byte[81920];
            while (true)
            {
                int n;
                try { n = await body.ReadAsync(buf, timer.Token).ConfigureAwait(false); }
                catch (IOException) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
                if (n == 0) return;
                timer.CancelAfter(silence);
                await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    async Task Ok(Func<Task<HttpResponseMessage>> call, CancellationToken ct = default) { using var r = await Send(call).ConfigureAwait(false); await Check(r, ct).ConfigureAwait(false); }

    /// <summary>A connection failure is "server unreachable" whatever the call.</summary>
    static async Task<HttpResponseMessage> Send(Func<Task<HttpResponseMessage>> call)
    {
        try { var r = await call().ConfigureAwait(false); Platform.Clock.Learn(r.Headers.Date); return r; }
        catch (HttpRequestException) { throw new ServerUnreachableException(Strings.ServerUnreachable); }
    }

    /// <summary>403 {code:"must_change"} = temporary password not yet changed; 422 carries the server's Vietnamese DuLieu error.</summary>
    static async Task Check(HttpResponseMessage r, CancellationToken ct)
    {
        if (r.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        if (r.StatusCode == HttpStatusCode.Forbidden)
        {
            var body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw body.Contains("\"must_change\"", StringComparison.Ordinal) ? new Errors.MustChangePasswordException() : new UnauthorizedAccessException();
        }
        if (r.StatusCode == HttpStatusCode.UnprocessableEntity)
            throw new InvalidDataException(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        r.EnsureSuccessStatusCode();
    }

    public void Dispose() => Http.Dispose();
}
