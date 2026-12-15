using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Platform;

/// <summary>The folders and Windows calls of the self-update (tests pass their own and start nothing).</summary>
/// <param name="OtherInstance">Does another SecureInstaller run from the install folder? It may be installing software, so it is never stopped.</param>
/// <param name="WaitExit">Waits for a process id at most that long: true once it is gone.</param>
public sealed record UpdateHost(string InstallDir, string UpdateRoot, Action<ProcessStartInfo> Start,
    Func<bool> OtherInstance, Func<int, TimeSpan, bool> WaitExit)
{
    public Func<string, string?> Version { get; init; } = ClientInstall.FileVersion;
    public string? LockName { get; init; }
    public TimeSpan ExitWait { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long locked files (an antivirus scan, a window about to close) are tried again.</summary>
    public TimeSpan RetryFor { get; init; } = TimeSpan.FromSeconds(20);
    public Action<Exception>? Log { get; init; }

    /// <summary>Does a program run from the update folder, that is, is an update being applied right now?</summary>
    public Func<bool> UpdaterRuns { get; init; } = () => false;

    /// <summary>How long a second click shows "Đang cập nhật…" before it closes; well under RetryFor, because its own running exe blocks the updater.</summary>
    public TimeSpan UpdaterWait { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Runs a program and waits: its exit code, or null when it did not end in time (it is then stopped).</summary>
    public Func<ProcessStartInfo, TimeSpan, int?> RunAndWait { get; init; } = DefaultRunAndWait;

    public static int? DefaultRunAndWait(ProcessStartInfo psi, TimeSpan wait)
    {
        using var p = Process.Start(psi)!;
        if (p.WaitForExit((int)wait.TotalMilliseconds)) return p.ExitCode;
        try { p.Kill(true); } catch (Exception) { }
        return null;
    }

    public string InstalledExe => Path.Combine(InstallDir, ClientInstall.ExeName);

    public static UpdateHost Real(Action<Exception> log)
    {
        var dir = ClientInstall.DefaultInstallDir;
        var exe = Path.Combine(dir, ClientInstall.ExeName);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "update");
        return new(dir, root,
            psi => { using var _ = Process.Start(psi); },
            () => AnyRuns(f => string.Equals(f, exe, StringComparison.OrdinalIgnoreCase)),
            (pid, wait) =>
            {
                try { using var p = Process.GetProcessById(pid); return p.WaitForExit((int)wait.TotalMilliseconds); }
                catch (Exception) { return true; }   // gone; one that cannot be opened is still found by OtherInstance
            })
        {
            Log = log,
            UpdaterRuns = () => AnyRuns(f => f.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
        };
    }

    static bool AnyRuns(Func<string, bool> match)
    {
        var all = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ClientInstall.ExeName));
        try { return AnyPath(all.Select(p => p.Id).Where(id => id != Environment.ProcessId), ImagePath, match); }
        finally { foreach (var p in all) p.Dispose(); }
    }

    /// <summary>Any account can start a program of our name: only the real path of its exe counts, an unreadable one is not ours.</summary>
    internal static bool AnyPath(IEnumerable<int> pids, Func<int, string?> pathOf, Func<string, bool> match) =>
        pids.Any(id => pathOf(id) is { } f && match(f));

    /// <summary>The exe a process runs, as the kernel knows it (Process.MainModule reads the other process's own memory, which it can
    /// forge); null when it is gone or cannot be opened.</summary>
    internal static string? ImagePath(int pid)
    {
        const int QueryLimitedInformation = 0x1000;
        var h = OpenProcess(QueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[32768];
            var n = buf.Length;
            return QueryFullProcessImageNameW(h, 0, buf, ref n) ? new string(buf, 0, n) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}

/// <summary>Server mode: the installed program takes a newer signed release before the login.
/// update\&lt;version&gt; holds the unpacked release and, once it is complete and on the disk, the marker "pending" (version, number of
/// starts, signing key of its server, size and SHA-256 of every file), which stays until every file is in place. The staged exe itself
/// replaces the installed files one by one (the exe last), so tools\BCU, server.json and files outside the release stay. Any start that finds the marker goes on with it.</summary>
public static class SelfUpdate
{
    public const string ApplyArg = "--apply-update", FailedArg = "--update-failed", SelfCheckArg = "--self-check", QuietArg = "--quiet", Marker = "pending";
    const string RefusedFile = "refused";
    static readonly TimeSpan SelfCheckWait = TimeSpan.FromSeconds(60);
    // With 5 retries a dead network gives up after 6 x 10 s of silence + 17 s of waits.
    static readonly TimeSpan Stall = TimeSpan.FromSeconds(10);
    static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(1 << attempt, 5));
    /// <summary>Automatic starts of one staged version; after them only "Thử lại" starts it, so a release that cannot be applied never loops.</summary>
    public const int MaxAttempts = 2;

    public sealed record StagedFile(string Path, long Size, string Sha256);

    /// <param name="Key">The signing key of server.json when it was staged: another server's program never takes over.</param>
    /// <param name="Replacing">Set right before the first program file is moved: the installed program may be half old, half new.</param>
    public sealed record Pending([property: System.Text.Json.Serialization.JsonIgnore] string Dir, string Version, int Attempts, string Key, List<StagedFile> Files,
        bool Replacing = false)
    {
        /// <summary>Goes on without asking: always once files were being replaced, else while automatic attempts remain.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool Automatic => Replacing || Attempts < MaxAttempts;
    }

    /// <summary>The folder of the unpacked zip that holds the program: its top folder "SecureInstaller", or the root.</summary>
    public static string ProgramDir(string stagedDir)
    {
        var top = Path.Combine(stagedDir, "SecureInstaller");
        return File.Exists(Path.Combine(top, ClientInstall.ExeName)) ? top : stagedDir;
    }

    /// <summary>The server's release when it is newer than this program, signed by the pinned key and not older than one this machine has
    /// seen (then it raises that floor). Null for everything else, an unreachable server included. Never throws.</summary>
    public static async Task<AppRelease?> CheckAsync(ServerClient anonymous, string currentVersion, byte[] signingPublicSpki, ClientState state,
        CancellationToken ct, Action<Exception>? log = null)
    {
        try
        {
            if (await anonymous.GetAppLatestAsync(ct).ConfigureAwait(false) is not { } signed) return null;
            if (AppRelease.Open(signed.Json, signed.SigB64, signingPublicSpki) is not { } r)
                throw new InvalidDataException("app release: not signed by the admin key, ignored.");
            if (state.AppVersion is { } floor && ClientInstall.CompareVersions(r.Version, floor) < 0)
                throw new InvalidDataException($"app release {r.Version}: older than {floor} already seen, ignored.");
            if (state.AppVersion is null || ClientInstall.CompareVersions(r.Version, state.AppVersion) > 0)
            {
                state.AppVersion = r.Version;
                state.Save(log);
            }
            return ClientInstall.CompareVersions(r.Version, currentVersion) > 0 ? r : null;
        }
        catch (InvalidDataException ex) { try { log?.Invoke(ex); } catch { } return null; }
        catch (Exception) { return null; }   // not reached in time or no sensible answer: the login tells
    }

    /// <summary>Why this very zip was refused earlier (it is not downloaded again by itself), or null.</summary>
    public static string? WhyRefused(AppRelease r, UpdateHost host)
    {
        try
        {
            if (!SecureDirectory.VerifyChain(host.UpdateRoot, SecureDirectory.IsElevated())) return null;
            var l = File.ReadAllLines(Path.Combine(host.UpdateRoot, RefusedFile));
            return string.Equals(l[0], r.Sha256, StringComparison.OrdinalIgnoreCase) ? l[1] : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Downloads (resumable), checks SHA-256 and size, and only then unpacks into update\&lt;version&gt;, flushes every file to the disk
    /// and writes the marker. A zip that fails its checks is remembered (<see cref="WhyRefused"/>).
    /// Throws ServerUnreachableException when the network goes away (text ServerBusy when the server only has no free slot).</summary>
    public static async Task<string> StageAsync(HttpClient http, AppRelease r, UpdateHost host, IProgress<long>? progress, CancellationToken ct,
        Func<int, TimeSpan>? backoff = null)
    {
        if (!r.IsWellFormed) throw new PackageCorruptException(Strings.PackageCorrupt);
        var root = host.UpdateRoot;
        SecureDirectory.CreateProtected(root, SecureDirectory.IsElevated());
        foreach (var old in Directory.GetFiles(root).Where(f => !Path.GetFileName(f).StartsWith(r.Sha256, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(old); } catch { }   // the partial download of an earlier release, an old refusal
        try { return Unpack(await FetchAsync(http, r, root, progress, backoff ?? Backoff, ct).ConfigureAwait(false), r, host, ct); }
        catch (Exception ex) when (ex is PackageCorruptException or UserMessageException)
        {
            var why = ex is UserMessageException ? ex.Message : Strings.UpdateBadPackage;
            foreach (var f in Directory.GetFiles(root)) try { File.Delete(f); } catch { }
            try { AtomicCopy.Write(Path.Combine(root, RefusedFile), System.Text.Encoding.UTF8.GetBytes(r.Sha256 + "\n" + why)); } catch { }
            throw;
        }
    }

    static async Task<string> FetchAsync(HttpClient http, AppRelease r, string root, IProgress<long>? progress, Func<int, TimeSpan> backoff, CancellationToken ct)
    {
        Task<string> Fetch() => ResumableDownload.FetchAsync(http, "api/app/package/" + r.Version, root, r.Sha256, r.Size, progress, ct, backoff, Stall);
        // a partial file that a power cut damaged must not condemn a good zip: from the start, once
        var resumed = File.Exists(Path.Combine(root, r.Sha256.ToLowerInvariant() + ".part"));
        try
        {
            try { return await Fetch().ConfigureAwait(false); }
            catch (PackageCorruptException) when (resumed) { return await Fetch().ConfigureAwait(false); }
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException && (ex.HResult & 0xFFFF) != 112)   // 112 = disk full
        {
            throw new ServerUnreachableException(Strings.ServerUnreachable);
        }
    }

    static string Unpack(string zip, AppRelease r, UpdateHost host, CancellationToken ct)
    {
        if (new FileInfo(zip).Length != r.Size) throw new PackageCorruptException(Strings.PackageCorrupt);
        var staged = Path.Combine(host.UpdateRoot, r.Version);
        if (Directory.Exists(staged)) Directory.Delete(staged, true);
        SecureDirectory.CreateProtected(staged, SecureDirectory.IsElevated());
        try
        {
            try { InstallService.ExtractZip(zip, staged, ct); }
            catch (InvalidDataException ex) { throw new PackageCorruptException(Strings.PackageCorrupt, ex); }
            var dir = ProgramDir(staged);
            var exe = Path.Combine(dir, ClientInstall.ExeName);
            // a program of another version would be offered again after every update
            if (!File.Exists(exe) || host.Version(exe) is not { } v || ClientInstall.CompareVersions(v, r.Version) != 0)
                throw new UserMessageException(string.Format(Strings.UpdateWrongVersion, r.Version));
            // a release without the native DLLs uses the installed ones; the staged exe must open by itself for --self-check
            foreach (var f in ClientInstall.RequiredFiles.Where(f => !File.Exists(Path.Combine(dir, f))))
                File.Copy(Path.Combine(host.InstallDir, f), Path.Combine(dir, f));
            WriteMarker(new(staged, r.Version, 0, KeyOf(host) ?? "", FilesOf(staged, flush: true)));
        }
        catch
        {
            try { Directory.Delete(staged, true); } catch { }
            throw;
        }
        try { File.Delete(zip); } catch { }
        return staged;
    }

    // What a portable folder keeps next to the exe. The release zip is downloaded without a login, so none of it may be in there.
    static readonly string[] DataDirs = { "vault", "logs", "sessions", "DuLieu" }, DataFiles = { "*.csv", "*.enc", "vault.meta" };

    /// <summary>For the admin who publishes: unpacks the zip into <paramref name="dir"/> as a client does and returns the version of its exe
    /// (without "+commit", nothing is started). UserMessageException for a zip the clients could not use or that carries vault data.</summary>
    internal static string ReadRelease(string zip, string dir)
    {
        try { InstallService.ExtractZip(zip, dir, default); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException
                                   || ex is IOException && (ex.HResult & 0xFFFF) != 112)   // 112 = disk full
        {
            throw new UserMessageException(Strings.ReleaseBadZip);
        }
        var program = ProgramDir(dir);
        var exe = Path.Combine(program, ClientInstall.ExeName);
        if (!File.Exists(exe)) throw new UserMessageException(Strings.ReleaseNoExe);
        if (ClientInstall.RequiredFiles.FirstOrDefault(f => !File.Exists(Path.Combine(program, f))) is { } missing)
            throw new UserMessageException(string.Format(Strings.ReleaseMissingFile, missing));
        if (new[] { dir, program }.SelectMany(d => DataDirs.Select(n => Path.Combine(d, n)).Where(Directory.Exists)
                .Concat(DataFiles.SelectMany(f => Directory.GetFiles(d, f)))).FirstOrDefault() is { } data)
            throw new UserMessageException(string.Format(Strings.ReleaseHasData, Path.GetFileName(data)));
        var version = ClientInstall.StripCommit(ClientInstall.FileVersion(exe) ?? "");
        return AppRelease.IsValidVersion(version) ? version : throw new UserMessageException(Strings.ReleaseBadVersion);
    }

    /// <summary>Runs "&lt;programDir&gt;\SecureInstaller.exe --self-check" (60 s, no error box) and returns its exit code, null when it did not end in time.</summary>
    internal static int? RunSelfCheck(string programDir, Func<ProcessStartInfo, TimeSpan, int?> runAndWait)
    {
        var psi = new ProcessStartInfo(Path.Combine(programDir, ClientInstall.ExeName)) { UseShellExecute = false, WorkingDirectory = programDir };
        psi.ArgumentList.Add(SelfCheckArg);
        psi.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";   // no error box waiting for a click
        return runAndWait(psi, SelfCheckWait);
    }

    static string? KeyOf(UpdateHost host) => ServerConfig.TryLoad(host.InstallDir)?.SigningPublicKeyB64;

    static List<StagedFile> FilesOf(string staged, bool flush)
    {
        var l = new List<StagedFile>();
        foreach (var f in Directory.GetFiles(staged, "*", SearchOption.AllDirectories)
                     .Where(f => f != Path.Combine(staged, Marker) && f != Path.Combine(staged, Marker + AtomicCopy.Suffix)).Order(StringComparer.Ordinal))
        {
            if (flush) File.SetAttributes(f, FileAttributes.Normal);
            using var s = new FileStream(f, FileMode.Open, flush ? FileAccess.ReadWrite : FileAccess.Read, FileShare.Read);
            if (flush) s.Flush(true);   // unpacking leaves the content in the write cache: a power cut would keep the marker and lose the files
            l.Add(new(Path.GetRelativePath(staged, f), s.Length, Convert.ToHexString(SHA256.HashData(s))));
        }
        return l;
    }

    static void WriteMarker(Pending p) => AtomicCopy.Write(Path.Combine(p.Dir, Marker), JsonSerializer.SerializeToUtf8Bytes(p, Json.Options));

    /// <summary>The marker of a staged folder; null when it does not belong to that folder or the installed server.json has another key.</summary>
    static Pending? ReadMarker(string staged, UpdateHost host)
    {
        try
        {
            var p = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(Path.Combine(staged, Marker)), Json.Options);
            return p is { Version: { } v, Key: { Length: > 0 } key, Files: not null } && AppRelease.IsValidVersion(v) && v == Path.GetFileName(staged) && key == KeyOf(host)
                ? p with { Dir = staged } : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Is every staged file still what was unpacked (none missing, changed or added)?</summary>
    static bool IsIntact(Pending p)
    {
        try { return FilesOf(p.Dir, flush: false).SequenceEqual(p.Files); }
        catch (Exception) { return false; }
    }

    /// <summary>The update waiting to be applied. Removes staged folders that are damaged, without a marker, of another server's key or not
    /// newer than the installed program, and downloads no longer needed; with nothing pending, also the "*.new" leftovers of the
    /// install folder. A folder others can write to is ignored.
    /// Throws TimeoutException while another process installs or applies: its files are left alone.</summary>
    public static Pending? FindPending(UpdateHost host)
    {
        using var held = AtomicCopy.AcquireLock(host.LockName, TimeSpan.Zero) ?? throw new TimeoutException("the install lock is busy.");
        var elevated = SecureDirectory.IsElevated();
        var trusted = SecureDirectory.VerifyChain(host.UpdateRoot, elevated);
        var dirs = trusted ? Directory.GetDirectories(host.UpdateRoot) : Array.Empty<string>();
        Pending? found = null;
        var done = false;   // a staged release is installed already
        foreach (var d in dirs)
        {
            if (!SecureDirectory.VerifyChain(d, elevated) || ReadMarker(d, host) is not { } p) continue;
            if (!IsIntact(p)) Log(host, new InvalidDataException($"update {p.Version}: damaged staged files, thrown away."));
            else if (!IsNewer(d, host)) done = true;
            else if (found is null || ClientInstall.CompareVersions(p.Version, found.Version) > 0) found = p;
        }
        foreach (var d in dirs.Where(d => d != found?.Dir)) Discard(d);
        // the zip is not needed any more once its release is staged or installed (a power cut may have kept it)
        if (trusted && (done || found != null))
            foreach (var f in Directory.GetFiles(host.UpdateRoot).Where(f => Path.GetExtension(f) is ".done" or ".part"))
                try { File.Delete(f); } catch { }
        if (found is null) AtomicCopy.DeleteLeftovers(host.InstallDir);
        return found;
    }

    /// <summary>Is there a staged update with its marker in the trusted folder? Takes no lock: an updater at work holds it.</summary>
    public static bool HasMarker(UpdateHost host)
    {
        try
        {
            var elevated = SecureDirectory.IsElevated();
            return SecureDirectory.VerifyChain(host.UpdateRoot, elevated)
                && Directory.GetDirectories(host.UpdateRoot).Any(d => SecureDirectory.VerifyChain(d, elevated) && ReadMarker(d, host) != null);
        }
        catch (Exception) { return false; }
    }

    public static void Discard(string staged)
    {
        RemoveMarker(staged);
        try { Directory.Delete(staged, true); } catch { }   // the staged exe may still be closing: the next start gets it
    }

    static bool IsNewer(string staged, UpdateHost host)
    {
        var exe = Path.Combine(ProgramDir(staged), ClientInstall.ExeName);
        return File.Exists(exe) && !ClientInstall.InstalledIsSameOrNewer(exe, host.InstallDir, host.Version);
    }

    /// <summary>Counts the attempt, then starts the staged exe; the caller must exit at once.</summary>
    /// <param name="quiet">Nobody is at the program (background start): the updater opens nothing afterwards.</param>
    public static void StartApply(Pending p, UpdateHost host, bool quiet = false)
    {
        WriteMarker(p with { Attempts = p.Attempts + 1 });
        var dir = ProgramDir(p.Dir);
        var psi = new ProcessStartInfo(Path.Combine(dir, ClientInstall.ExeName)) { UseShellExecute = false, WorkingDirectory = dir };
        foreach (var a in new[] { ApplyArg, p.Dir, host.InstallDir, Environment.ProcessId.ToString() }) psi.ArgumentList.Add(a);
        if (quiet) psi.ArgumentList.Add(QuietArg);
        host.Start(psi);
    }

    /// <summary>Before WPF loads: a replace that had begun may have been cut off between the DLLs and the exe, and then this exe cannot
    /// open a window any more. Starts the apply again, however often it was tried, and returns true (exit at once). An update that moved
    /// nothing yet is left to the card. A failed apply starts the exe with FailedArg, which never resumes, so this cannot loop. Never throws.</summary>
    public static bool ResumeBeforeWindow(string exeDir, string[] args, UpdateHost host)
    {
        try
        {
            if (!ClientInstall.IsInstalledCopy(exeDir, host.InstallDir) || ServerConfig.TryLoad(exeDir) is not { IsUsable: true }) return false;
            if (args.Contains(FailedArg) || host.UpdaterRuns() || host.OtherInstance()) return false;   // the card decides and logs
            if (FindPending(host) is not { Replacing: true } p) return false;
            StartApply(p, host);
            return true;
        }
        catch (Exception ex) { Log(host, ex); return false; }
    }

    /// <summary>The whole "--apply-update stagedDir installDir pid [--quiet]" process (elevated, no window). It only ever writes to the real install
    /// folder, from a marked folder of the real update folder that holds this very exe, and only a newer version; anything else is
    /// refused without touching or starting a thing. Exit code 0 = the installed program is up to date and started (never started with --quiet).</summary>
    public static int RunApply(string[] args, string selfExe, UpdateHost host)
    {
        try
        {
            if (Validate(args, selfExe, host) is not { } p) throw new InvalidDataException("--apply-update: arguments refused.");
            bool ok;
            try { ok = WaitAndApply(p, int.Parse(args[3]), host); }
            catch (Exception ex) { Log(host, ex); ok = false; }
            if (ok) Clean(p.Dir);
            if (args.Length == 5) return ok ? 0 : 1;
            var psi = new ProcessStartInfo(host.InstalledExe) { UseShellExecute = false, WorkingDirectory = host.InstallDir };
            if (!ok) psi.ArgumentList.Add(FailedArg);
            host.Start(psi);
            return ok ? 0 : 1;
        }
        catch (Exception ex) { Log(host, ex); return 2; }
    }

    static void Log(UpdateHost host, Exception ex) { try { host.Log?.Invoke(ex); } catch { } }

    static Pending? Validate(string[] args, string selfExe, UpdateHost host)
    {
        if (args.Length != 4 && !(args.Length == 5 && args[4] == QuietArg) || args[0] != ApplyArg || !int.TryParse(args[3], out var pid) || pid <= 0) return null;
        if (!ClientInstall.IsInstalledCopy(args[2], host.InstallDir)) return null;
        SafePath.EnsureNoReparseAncestors(host.InstallDir);
        var staged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
        if (Path.GetDirectoryName(staged) is not { } parent || !ClientInstall.IsInstalledCopy(parent, host.UpdateRoot)) return null;
        if (!SecureDirectory.VerifyChain(staged, SecureDirectory.IsElevated())) return null;
        if (!string.Equals(Path.GetFullPath(selfExe), Path.Combine(ProgramDir(staged), ClientInstall.ExeName), StringComparison.OrdinalIgnoreCase)) return null;
        return ReadMarker(staged, host);
    }

    static bool WaitAndApply(Pending p, int pid, UpdateHost host)
    {
        if (!host.WaitExit(pid, host.ExitWait)) throw new TimeoutException("update: the old program did not exit.");
        if (!IsIntact(p))   // before the version is read: a damaged exe has none
        {
            RemoveMarker(p.Dir);   // the next start throws the folder away and downloads again
            throw new InvalidDataException($"update {p.Version}: damaged staged files.");
        }
        if (!p.Replacing && IsNewer(p.Dir, host)) SelfCheck(p, host);   // it passed before the replace began: a slow machine must not block the healing
        using var held = AtomicCopy.AcquireLock(host.LockName, host.ExitWait) ?? throw new TimeoutException("update: the install lock is busy.");
        for (var sw = Stopwatch.StartNew(); ; Thread.Sleep(200))
        {
            if (!IsNewer(p.Dir, host))   // another start finished it, or a newer copy came from a USB stick
            {
                RemoveMarker(p.Dir);
                return true;
            }
            try
            {
                Apply(p, host);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && sw.Elapsed < host.RetryFor) { }
        }
    }

    /// <summary>A release whose window cannot even be built would lock every client out, so it must prove itself before anything is replaced.</summary>
    static void SelfCheck(Pending p, UpdateHost host)
    {
        var code = RunSelfCheck(ProgramDir(p.Dir), host.RunAndWait);
        if (code != 0) throw new InvalidOperationException($"update {p.Version}: the new program failed its self-check ({code?.ToString() ?? "no answer"}), nothing was replaced.");
    }

    /// <summary>Replaces the program files (the allow-list of ClientInstall) one by one, then removes the marker. The exe and its DLLs are all
    /// or nothing, the exe last: they are tested for writing, and other windows looked for, at the start and again right before the first
    /// move. The other files (guide, templates, scripts, tools) come first; one in use is skipped and logged.
    /// Throws on failure, the marker stays.</summary>
    static void Apply(Pending p, UpdateHost host)
    {
        var files = ClientInstall.ProgramFiles(ProgramDir(p.Dir), host.InstallDir, serverJson: false);
        var required = ClientInstall.RequiredFiles.Select(f => Path.Combine(host.InstallDir, f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var program = files.Where(f => required.Contains(f.Target)).ToList();
        if (program.Count != required.Count) throw new FileNotFoundException("Incomplete program, not updated.");
        void EnsureFree()
        {
            if (host.OtherInstance()) throw new IOException("update: another SecureInstaller window is open.");
            foreach (var (_, target) in program.Where(f => File.Exists(f.Target)))
            {
                File.SetAttributes(target, FileAttributes.Normal);
                using var _ = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
        }
        EnsureFree();
        foreach (var f in files.Where(f => !required.Contains(f.Target)))
            try { AtomicCopy.Replace(new[] { f }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(host, new IOException("update: skipped a file in use: " + f.Target, ex)); }
        AtomicCopy.Replace(program, beforeMoves: () => { EnsureFree(); WriteMarker(p with { Replacing = true }); });
        RemoveMarker(p.Dir);
    }

    /// <summary>Removes the installed release (about 300 MB) right away. This process runs from it, so what it holds open is deleted by Windows
    /// at the next restart; without a marker the next start drops anything left as well.</summary>
    static void Clean(string staged)
    {
        try { Directory.Delete(staged, true); return; } catch { }
        try
        {
            foreach (var f in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).ToList())
                try { File.Delete(f); } catch { MoveFileEx(f, null, DelayUntilReboot); }
            foreach (var d in Directory.EnumerateDirectories(staged, "*", SearchOption.AllDirectories).Reverse().Append(staged).ToList())
                try { Directory.Delete(d); } catch { MoveFileEx(d, null, DelayUntilReboot); }
        }
        catch { }
    }

    const int DelayUntilReboot = 4;
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string from, string? to, int flags);

    /// <summary>Best effort: a marker that stays is not newer than the installed program, so the next start drops it.</summary>
    static void RemoveMarker(string staged) { try { File.Delete(Path.Combine(staged, Marker)); } catch { } }
}
